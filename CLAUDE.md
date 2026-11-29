# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Homelab Control: a Windows and Android app (Avalonia, .NET 10) that watches and controls homelab PCs and a QNAP NAS
through an agent running on each device, and shows the UPSes of the UPS Tools mesh. `README.md` covers the features,
protocol and security in detail. `RELEASE.md` is the release runbook.

## Commands

```
git submodule update --init                     # external/ups-tools is needed to build HomelabCtl.App
dotnet build                                    # HomelabCtl.slnx; warnings are errors (Directory.Build.props)
dotnet test                                     # both suites; each fails below 100 % line AND branch coverage
dotnet test tests/HomelabCtl.Tests --filter "FullyQualifiedName~WakeOnLan" -p:CollectCoverage=false
dotnet test tests/HomelabCtl.App.Tests --filter ScreenshotTests -p:CollectCoverage=false   # every screen, to TestResults/screens
powershell -File tools\uncovered.ps1 tests\<project>\TestResults\coverage.cobertura.xml   # what a run left uncovered
dotnet run --project src/HomelabCtl.Desktop     # --profile name: separate settings in %APPDATA%\HomelabCtl-name
dotnet run --project src/HomelabCtl.Agent -- --config %TEMP%\agent.json --set-code XXXX-XXXX-XXXX-XXXX
```

- **A filtered test run must pass `-p:CollectCoverage=false`.** Otherwise coverlet's 100 % threshold fails it,
  because the filter only covers a fraction of the code. Run the full `dotnet test` before you call a change done.
- Code that only a real device can run gets `[ExcludeFromCodeCoverage]` with a comment giving the reason, such as
  putting the PC to sleep, the SCM entry, or `Main`. Everything else needs tests that cover every branch.
- The tests run on Windows only (`[assembly: SupportedOSPlatform("windows")]`). The Linux/QNAP collectors are tested
  against recorded `/proc`, `/sys` and `getsysinfo` output. Tests must never touch real devices: they run agents on
  loopback on a free port (an installed agent may hold 47872), use `192.0.2.x` for any other address, and fake
  `shutdown.exe`, `sc.exe`, `netsh.exe`, `poweroff` and the wake-up sender.
- `src/HomelabCtl.Android` is not in the solution. Building it needs `dotnet workload install android`, a JDK, the
  Android SDK and the signing key in `~/.homelabctl-android`. Use `package-android.ps1 -SkipTests -Install` to put a
  build on the phone. Never replace or regenerate that key: an APK signed with another key can't update the
  installed app.
- Packaging and releasing: `package.ps1`, `package-agent.ps1` (`-Only windows|qnap`), `package-android.ps1`
  (`-SkipTests` for a local try), and `publish.ps1`, which cuts a GitHub release. Follow `RELEASE.md`. Every `.ps1`
  is read by Windows PowerShell 5.1 in the ANSI codepage, so keep them ASCII.
- `VERSION` holds the only version number. `Directory.Build.props` and the package scripts read it.

## Architecture

There are three kinds of process: **agents** (one per device), **apps** (Windows and Android, the same UI), and the
**UPS Tools** PCs, which belong to another project. There is no server.

- **Discovery**: agents announce themselves every 5 s by UDP multicast (239.255.47.71:47871), sealed with AES-GCM
  under a key derived from the homelab code (`DiscoveryMessage`, `AgentAnnouncer`). Apps collect the announcements
  in an `AgentDirectory`.
- **Agent protocol**: TCP 47872. Each connection is a `SecureChannel` (HKDF from the code and both sides' nonces,
  AES-GCM, with the frame number as the nonce). It carries JSON `AgentRequest`/`AgentResponse` messages with the ops
  `hello`, `status`, `power` and `update` (`AgentJson`, served by `AgentServer` and called by `AgentClient`). The JSON uses
  source-generated `JsonSerializerContext`s (`AgentJsonContext`, `SettingsJsonContext`, `AgentConfigJson`) because
  the NAS agent and Android are trimmed builds. Add new wire or settings types to those contexts, not reflection
  serialization. A wire change means the agents must be updated too, and the release notes must say so.
- **Agent** (`src/HomelabCtl.Agent`): `AgentCli` handles the command line and `AgentRuntime` runs the server and
  announcer. `DeviceHost` implements `IAgentHost` by picking the platform's vitals and power code (`Windows/`, or
  `Linux/` plus `QnapSysInfo`). Shell-outs go through `ICommandRunner`, which is how the tests fake them.
  `AgentUpdater` updates the agent from GitHub's releases when an app asks: the Windows setup, or the NAS bundle's
  `install.sh`. On the NAS
  it is a self-contained `linux-musl-arm64` build carrying its own musl and OpenSSL, because QTS's glibc 2.23 is too
  old (`package-agent.ps1`, `tools/set-interpreter.cs`, `agent/qnap/`).
- **Controller** (`HomelabCtl.Core/Monitoring/Homelab.cs`): the app with no UI. It owns the `SettingsStore`, the
  `AgentDirectory`, one `DeviceMonitor` per registered device, and Wake-on-LAN. `DeviceMonitor` is a state machine
  (`Checking/Online/Offline/WrongCode/NoAgent/Waking/ShuttingDown/Sleeping/Restarting`) that polls the agent and
  follows a power action through to its end. `Homelab` raises `AgentsChanged` and `DeviceChanged` on background
  threads. It serializes settings changes under its `_settings` lock so that a reading saved from a monitor thread
  can't undo a concurrent edit; keep that invariant when you add settings mutations.
- **Settings** (`HomelabCtl.Core/Settings`): `AppSettings` is stored in `settings.json`. `Dashboard` holds the
  widget and group model, and `Dashboard.Migrate` upgrades layouts from older versions when settings load (0.1.0's
  flat widgets become groups). Change the layout format there and keep old settings loading.
- **UI** (`src/HomelabCtl.App`): Avalonia with the Fluent 2 theme and compiled bindings by default. It has
  hand-rolled MVVM: `ObservableObject` and `Command` in `ViewModels/Base.cs`, no MVVM library. `App.Show` builds the
  `Homelab` and the view models, passing a "post to the UI thread" action that the view models use to marshal the
  controller's background events. Each widget kind has a `WidgetViewModel` subclass (`Widgets.cs`), and
  `TilePanel` lays out the dashboard grid. The heads (`HomelabCtl.Desktop`, `HomelabCtl.Android`) only supply an
  `IPlatform` (settings folder, device name, transports, wake sender) and start the app.
- **UPS Tools mesh** (`Services/UpsMesh.cs`, `UpsService.cs`): uses `UpsTools.Core` from the `external/ups-tools`
  submodule as a member that only listens. It must never announce itself, connect to a UPS over Bluetooth, or take
  a UPS away from a PC.
- **Updates** (`HomelabCtl.Core/Updates/Releases.cs`): the latest GitHub release of this repository, and one of its
  files checked against GitHub's SHA-256. The apps use it from Settings → Updates (`UpdateViewModel`; each head's
  `IPlatform` installs: Windows runs the setup with `/RESTARTAPP=yes`, Android hands the APK to its installer). The
  agents use it too (`AgentUpdater`). The tests use `FakeGitHub`; they never reach GitHub. The release file names in
  `Releases` must match what `publish.ps1` uploads.
- **Tests**: `tests/HomelabCtl.Tests` covers Core and the agent. `tests/HomelabCtl.App.Tests` covers the App on
  Avalonia's headless platform with Skia: view models run against real agents on loopback, and views are tested
  including drag and drop. The App tests reuse `tests/HomelabCtl.Tests/Support/Fakes.cs` as a linked file
  (`MemoryNetwork`/`MemoryTransport`, a fake device host). `Support/Scene.cs` runs view-model updates one at a time,
  as the UI thread does. Inject `TimeProvider` (with `FakeTimeProvider` in tests) instead of sleeping.

## Conventions

- **The repository is public** (github.com/dkozlov-ua/homelab-ctl), and so is its history. Never commit a homelab
  code, a UPS Tools sharing code, the Android signing key or its password, or anything copied from a real
  `settings.json` or `agent.json`. In new tests and examples, use made-up device names and MACs and `192.0.2.x`
  addresses. The existing `NAS61BEFB`, `DESKTOP-0MK07NF` and their MACs are real devices, kept on purpose; don't
  spread them further. The example codes (`7KQ2-M9XD-4FTB-R1WE`, `0000-1111-2222-3333`, `ABCD-EFGH-JKMN-PQRS`)
  are not real.
- The README, the doc comments, the UI text and the commit messages share one style: plain words, the user's point
  of view, no jargon ("Shutting down… until it stops"). Match it. Shared UI wording such as verbs, durations and
  byte sizes comes from `Protocol/Words.cs`.
- Commit subject: `Area: what changed, in plain words` (e.g. `Multicast: end the receive loop only where it ends
  anyway`). The body explains why, in bullets for multi-part changes, wrapped at about 76 columns.
- Update the README when a user-visible feature, a supported device or the protocol changes. When the dashboard's
  look changes, refresh `docs/screenshots/dashboard.png` by copying `dashboard-full.png` from the screenshot run.
  Release notes go in `docs/release-notes/vX.Y.Z.md`, written for someone deciding whether to update now.
