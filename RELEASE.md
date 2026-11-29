# Release runbook

Homelab Control ships as four files on this repository's GitHub Releases, built and published from a local checkout
(there is no CI release):

| File | What | Built by |
|---|---|---|
| `HomelabCtl-X.Y.Z-setup.exe` | The Windows app, per user | `package.ps1` |
| `HomelabCtl-Agent-X.Y.Z-setup.exe` | The agent for Windows PCs, a service (administrator) | `package-agent.ps1` |
| `HomelabCtl-Agent-X.Y.Z-qnap-arm64.tar.gz` | The agent for QNAP NAS on ARM64, with its own C runtime | `package-agent.ps1` |
| `HomelabCtl-X.Y.Z-android.apk` | The Android app, signed with the app's own key | `package-android.ps1` |

The setups aren't signed; the APK is ([Android](#android)).

## How it fits together

- **`VERSION`** is the only version (`X.Y.Z`, one line). `Directory.Build.props` reads it, and the scripts pass it to
  the setups, so the exes, the APK, the NAS bundle and the tag can't disagree.
- **`installer\HomelabCtl.iss`** and **`installer\HomelabCtl.Agent.iss`** are the [Inno Setup 6](https://jrsoftware.org/isinfo.php)
  scripts. Their headers have the details.
- **`package.ps1`** runs every test suite (they fail below 100 % coverage), builds the framework-dependent single-file
  `HomelabCtl.exe`, and compiles its setup.
- **`package-agent.ps1`** runs the Core and agent tests, then builds a self-contained `HomelabCtl.Agent.exe` and its
  setup, and the NAS bundle: the agent for `linux-musl-arm64`, its loader pointed at `/tmp/.hlc/ld`
  (`tools\set-interpreter.cs`), Alpine's musl loader, C++ runtime and OpenSSL, pinned by version and SHA-256 at the
  top of the script, and `agent\qnap`'s scripts.
- **`package-android.ps1`** runs the tests, and builds the APK, trimmed and signed with the app's key.
- **`publish.ps1`** checks that the release can go out, runs the three, creates the release with all four files with
  `gh release create` (which creates the tag on GitHub), and confirms that GitHub's SHA-256 of each asset is the file
  it built.

Building needs the .NET 10 SDK, the GitHub CLI (`gh`), Inno Setup 6 (`winget install JRSoftware.InnoSetup`; a per-user
install is enough), `tar.exe` (Windows 10 and later have it), and for the APK the android workload, a JDK, the Android
SDK and the signing key.

### The runtime

The agent's setup and NAS bundle and the APK carry the .NET runtime of the SDK that builds them, so a release built on
an outdated SDK ships an outdated runtime. `tools\runtime-check.ps1` refuses to package with a runtime older than the
last one that fixed a security vulnerability (10.0.14: CVE-2026-111497, the Brotli decoder); raise `$MinimumRuntime`
there with each .NET security release, and update the SDK first (`winget upgrade Microsoft.DotNet.SDK.10`, and
`dotnet workload update` for Android). `-AllowOutdatedRuntime` packages anyway, for a local try only. The Windows app is
framework-dependent: Microsoft Update patches the runtime it runs on.

### Alpine's packages

Alpine's mirrors keep only the latest revision of each package, so a pinned one disappears when Alpine updates it;
`package-agent.ps1` then says so. Take the new version from `https://dl-cdn.alpinelinux.org/alpine/v3.22/main/aarch64/`,
pin it with its SHA-256, and try the bundle on the NAS before releasing it (`hlc-agent.sh cli --show`, then a few
minutes of the app reading it).

## What the setups do

- **The app's** installs into `%LOCALAPPDATA%\Programs\HomelabCtl` without administrator rights, with a *Homelab Control*
  Start menu shortcut, and warns (offering the download page) when the .NET 10 Runtime (x64) is missing. A running app
  is closed first and opened again afterwards. The settings in `%APPDATA%\HomelabCtl` are the user's: neither an
  update nor an uninstall touches them.
- **The agent's** installs into `C:\Program Files\Homelab Control Agent` as administrator, sets the homelab code it
  asks for (through a file, never the command line; empty on an update keeps the code), registers the
  `HomelabCtlAgent` service (automatic start, LocalSystem, restarted when it fails) and its firewall rules (TCP 47872
  and UDP 47871, private and domain networks), and starts it; an update stops the service first. Uninstalling runs
  `HomelabCtl.Agent.exe --uninstall` (the service and the rules); `%ProgramData%\HomelabCtl` (the configuration, the
  log) stays.
- **The NAS bundle's** `install.sh`: see the README ([QNAP NAS](README.md#qnap-nas)).

Inno Setup's standard switches work: `/SILENT` or `/VERYSILENT` for an unattended install, `/LOG=<file>` for a log;
the agent's setup also takes `/CODE=XXXX-XXXX-XXXX-XXXX`.

## Cutting a release

1. Make sure `main` has everything to ship and the tests pass: `dotnet test`.
2. Pick `X.Y.Z` and write it into `VERSION`.
3. Write the notes at `docs\release-notes\vX.Y.Z.md` (see below).
4. Commit and push `main`.
5. Publish:
   ```powershell
   powershell -File publish.ps1
   ```
   It refuses, before building anything, on a dirty tree (untracked files included), a HEAD not on `origin/main`, a
   `VERSION` that disagrees, missing notes, an existing release or tag of that version, or an outdated runtime.
6. Update the devices: the app's and the agent's setups on the PCs, `install.sh` on the NAS, the APK on the phone.

To try a build without publishing it: `package.ps1 -SkipTests`, `package-agent.ps1 -SkipTests` (`-Only windows` or
`-Only qnap`), `package-android.ps1 -SkipTests -Install`.

### Release notes

Write them for someone deciding whether to update now: what changed for them and what they need to do about it
(usually nothing). Say plainly when a change needs the agents updated too (a protocol change), or affects what a power
action does.

## Android

The APK is signed with the app's own key, `~/.homelabctl-android/release.keystore`, whose password is in
`~/.homelabctl-android/keystore-password`, both outside this repository (as UPS Tools' key is in
`~/.upstools-android`). The Release build signs with them and fails without them.

chezmoi syncs them from the private configs repo, as UPS Tools' (`chezmoi update` on a new PC). **Never lose or
replace the key**: Android installs an APK over the installed app only if it is signed with the same key, settings
kept; one signed with another key can't update it. The key's certificate (alias `homelabctl`, made 2026-11-29) has
SHA-256 `CC:06:6F:EF:2D:F4:DA:8D:F5:7C:9B:60:0C:6E:9D:82:EC:9C:77:C8:EB:17:7F:01:FB:0A:69:76:91:E5:20:10`;
`apksigner verify --print-certs <apk>` shows it.

To put a build on the phone without releasing it: `powershell -File package-android.ps1 -Install`, over USB debugging
or Wireless debugging (see the top of the script).

## Installing for the first time

1. On each PC to control: the agent's setup, with the homelab code (the app's Settings make one: *New code*).
2. On the NAS: the bundle's `install.sh`, with the same code.
3. On the PCs and phones to control from: the app (and the [.NET 10 Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)
   on Windows), then Settings → *Homelab code*, Devices → *Add*.

The setups aren't signed, so Windows SmartScreen may say *Windows protected your PC*: choose *More info* → *Run anyway*.
