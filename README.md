# Homelab Control

<img src="tools/app-icon-preview.png" alt="App icon" height="64">

Watch and control the PCs, the NAS and the UPSes of a homelab from Windows or an Android phone: a dashboard of
widgets that shows whether each device is on and how it is doing (CPU, memory, volumes, temperatures, fans, network
traffic), turns it off, restarts it, puts it to sleep, or wakes it up with Wake-on-LAN, and shows the UPSes that
[UPS Tools](https://github.com/dkozlov-ua/ups-tools) watches.

- **Dashboard**: a grid of small widgets, **one for each value or button** of a device or a UPS, in **groups** (a
  heading each, collapsible) or in none. As many columns as fit (two on a phone held upright); a widget takes 1–4
  columns and 1–3 rows.
  - **A device's**: its *state* (on or off, OS and uptime; off: when it was last seen), *CPU*, *Memory*, each
    *volume* (amber past 80 %, red past 90 %), each *temperature* and each *fan* it reports, each *network card*
    (what it receives and sends, in bits per second: "↓ 312 Mbit/s", "↑ 4.1 Mbit/s"), its *disks* (a NAS:
    *Healthy*; *Degraded* when a RAID volume is without a disk, *Unhealthy* when a disk's SMART check finds
    something, *Rebuilding* with how far it has got, each with the volume or disk it is about); and its buttons, one
    widget each: *Wake up*, *Shut down*, *Restart*, *Sleep*, *Hibernate*, as the device can (a NAS: shut down and
    restart). Each asks first; on a PC, *Close apps even with unsaved work* keeps an app nobody is there to answer
    from holding the shutdown up. The widgets follow what happens: *Waking up…* until the agent answers (up to 5
    minutes), *Shutting down…* until it stops, *Restarting…* until it is back.
  - **A UPS's** (of the UPS Tools mesh): its *state* (on grid or on battery, and the PC it is read through), its
    *battery*, its *load* and the time left on battery, and its *grid*: the voltage coming in (amber more than 10 %
    off 230 V or 120 V) and the power drawn, or *Off* on battery.
  - **Spacers**: empty widgets, to line the others up.
  - **Edit** adds a widget (whose: a device, a UPS or a spacer; which; into which group) or a group, each in a
    dialog; what is added is shown, picked. A tap picks a widget (another tap, or its bar's ✕, lets go of it): a small
    bar under the dashboard moves it (its arrows), resizes or removes it, and under **More** puts it in another group
    and gives its title and second line text of their own, or hides them (the status dot stays). Or drag a widget by
    its handle to move it (onto a group's heading: into that group), and by its corner to resize it, with a mouse, a
    pen or a finger, in any direction; near the top or bottom of the screen the dashboard scrolls along. A finger that
    scrolls the dashboard picks nothing. A button can be half as high: then it shows the button only, and two such
    buttons in a row, as wide as each other, share a cell, one above the other. A group is renamed, moved and removed
    (with its widgets) from its heading. Every change is saved at once. On Android, Back closes the dialog, then lets
    go of the picked widget, then ends editing.
- **Updates**: Settings → **Updates** → *Check for updates* looks for a newer release on GitHub, and *Update to X.Y.Z*
  downloads it, checks it against the SHA-256 GitHub lists for it, and installs it: on Windows its setup closes the
  app, updates it and opens it again; on Android, Android asks to confirm (the first time, to allow Homelab Control
  to install apps). On the Devices tab, **Update agent** has a device's agent do the same for itself (see
  [Updating the agents](#updating-the-agents)). Nothing is checked unless you ask.
- **Devices**: the agents heard on the network show up on their own (**Add** registers one, with a group of its
  widgets on the dashboard: its state, CPU, memory and buttons; its volumes, temperatures, fans, network cards and
  disks join them once it has been read, and its network cards and disks also once its agent is updated to one that
  reports them); rename
  or forget a registered device. A device keeps its MAC address and last address while it is off, for Wake-on-LAN,
  and shows its agent's version. Agents that have another homelab code are named, so that their code can be fixed.
- **UPS Tools**: with the sharing code of your UPS Tools PCs, the app reads their UPSes as they share them with each
  other, as a member of their mesh that **only listens**: it never connects to a UPS over Bluetooth, never announces
  itself, and can't change which PC is connected to a UPS (see [UPS Tools](#ups-tools)).
- **Settings**: the homelab code, the UPS Tools sharing code, the update period (5 s by default), and **Copy settings**
  / **Paste settings** to set up the app on another device as this one is (devices, widgets, both codes).
- **Local network only**: the agents answer only addresses of the local network (10/8, 172.16/12, 192.168/16,
  link-local, IPv6 ULA and link-local) and announce themselves with multicast that routers don't forward; everything
  goes through the homelab code (see [Security](#security)).

![Dashboard](docs/screenshots/dashboard.png)

| Device | Status | Controls | Agent |
|---|---|---|---|
| Windows 10/11 PC | CPU, memory, uptime, fixed drives, network traffic | Shut down, restart, sleep, hibernate (as the PC can), Wake-on-LAN | A Windows service (its own setup) |
| QNAP NAS with QTS on ARM64 (TS-x33: TS-133, TS-233, TS-433) | CPU, memory, uptime, data volumes, CPU/GPU, system and disk temperatures, fans, network traffic, disks' SMART and RAID state | Shut down, restart, Wake-on-LAN | Started by QTS's autorun.sh (see [QNAP NAS](#qnap-nas)) |
| Other Linux | CPU, memory, uptime, filesystems on disks, thermal zones, network traffic, RAID (md) state | Shut down, restart, Wake-on-LAN | Runs as root; no setup yet (see [Development](#development)) |

Windows has no API for temperatures or fans without a kernel driver, so the agent doesn't report them there. Network
traffic is that of the physical cards that are up: not loopback, VPN tunnels, bridges, bonds, or virtual adapters
(Hyper-V's for WSL, VMware's, VirtualBox's, Docker's). Tested
with a QNAP TS-433 (QTS 5.2.11) and Windows 11 Pro 25H2.

## How it fits together

```
 Windows app, Android app          the agents                         UPS Tools PCs
 ┌──────────────────────┐   UDP multicast 239.255.47.71:47871   ┌───────────────────┐
 │ Homelab Control      │◄──── announcements (who, where, MAC) ──│ HomelabCtl.Agent  │  PC: Windows service
 │  dashboard, devices  │───── TCP 47872: status, power, update ►│  vitals, power    │  NAS: autorun.sh, root
 │                      │───── UDP broadcast :9: wake-up ───────►│                   │
 │                      │                                        └───────────────────┘
 │  UPS mesh member     │◄─── UDP multicast 239.255.47.70:47870 ─── UPS Tools announcements
 │  (listens only)      │──── TCP to the PC holding a UPS ──────►  its readings, as another UPS Tools reads them
 └──────────────────────┘
```

- An **agent** runs on each device the apps control. It announces itself every 5 s, sealed with the homelab code,
  with its ID, name, OS, what it can do, and its network cards' MAC and IPv4 addresses; an app that just started asks
  the agents to announce themselves at once. It answers the apps' requests (its vitals, a power action, an update)
  over TCP.
- An **app** listens to the announcements, reads each registered device every few seconds, and sends the wake-up
  packet (to 255.255.255.255 and the device's own network's broadcast, three times) to a device that is off.
- There is no server: each app reads the devices itself, and keeps its own devices and dashboard (copy them to
  another device with Settings → *Copy settings*).

## Security

- The **homelab code** (16 characters of Crockford's base32, 80 bits, e.g. `7KQ2-M9XD-4FTB-R1WE`) is shared by the
  apps and the agents and never goes over the network. The announcements are sealed with a key derived from it
  (AES-GCM; a played-back announcement older than 10 minutes is ignored), and every link to an agent is encrypted and
  authenticated with keys derived from it and both ends' random numbers (HKDF-SHA256, AES-GCM, a frame number as the
  nonce: a frame changed, dropped, reordered or replayed fails), as UPS Tools' links are. An app without the code can't
  read a device or turn it off; an agent refuses it and logs it (once a minute at most).
- The agents answer only the local network's addresses, whatever the firewall lets through, and on Windows their
  firewall rules are for private and domain networks only.
- The agent runs as LocalSystem on Windows and as root on the NAS, which shutting down needs. Its configuration
  (`agent.json`, with the code) is readable by administrators only (Windows: an ACL on `%ProgramData%\HomelabCtl`;
  NAS: `rw-------` for root).
- Anyone with the code, on your network, can turn your devices off: keep it to yourself. *Copy settings* includes it.
- **Updates** come only from this repository's GitHub releases, over HTTPS, and are checked against the SHA-256 GitHub
  lists for each file (`publish.ps1` checks those against the files it built). An app asking an agent to update sends
  nothing but the request: the agent finds the release itself, takes only a newer version than its own, and downloads
  it into the folder of its configuration (administrators or root only), so that nobody else can swap what it runs.

## UPS Tools

Settings → **UPS Tools** takes the sharing code of your UPS Tools PCs (UPS Tools → Configuration → Network sharing).
The app then hears their announcements and, for each UPS, reads it from the PC (or phone) connected to it, over the
same encrypted link another UPS Tools would use, getting each reading as soon as that PC has it. It uses UPS Tools'
own protocol code (`external/ups-tools`, a git submodule), so the two stay in step.

It only listens: it never announces itself, so the mesh doesn't count it as a member (it can't be chosen to connect
to a UPS, or make a PC let go of one), and it never connects to a UPS over Bluetooth. A UPS no PC is connected to
shows as unreachable; one that isn't mentioned any more keeps its widget, as *Not heard*. The PC it reads through logs
it as `<this device> (Homelab Control) connected to watch the shared UPSes`.

## Install

### The apps

- **Windows**: download `HomelabCtl-X.Y.Z-setup.exe` from [Releases](https://github.com/dkozlov-ua/homelab-ctl/releases)
  and run it. It installs into `%LOCALAPPDATA%\Programs\HomelabCtl` without administrator rights, with a *Homelab
  Control* Start menu shortcut, and needs the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
  (x64; the setup offers its download page when it is missing). Windows asks once whether the app may use the network:
  allow it on private networks, or it hears no agent.
- **Android** (8.0 or later): download `HomelabCtl-X.Y.Z-android.apk` on the phone and open it (Android asks once to
  allow installing apps from that source), or build it and install it with `powershell -File package-android.ps1
  -Install`. The phone must be on the homelab's Wi-Fi; the app listens while it is open.
- Then, in the app: Settings → **Homelab code** → *New code* (or paste the one another app has), and install the
  agents with that code.

### Windows PC

Run `HomelabCtl-Agent-X.Y.Z-setup.exe` as administrator and enter the homelab code. It installs into
`C:\Program Files\Homelab Control Agent`, registers and starts the *Homelab Control agent* service (automatic start,
restarted when it fails) and its firewall rules. Running a newer setup updates it in place; leave the code empty to
keep the one it has. For an unattended install: `HomelabCtl-Agent-X.Y.Z-setup.exe /VERYSILENT /CODE=XXXX-XXXX-XXXX-XXXX`.

For Wake-on-LAN, turn it on in the PC's BIOS/UEFI and in the network card's driver settings (*Wake on Magic Packet*),
and turn off Windows' Fast Startup if the PC doesn't wake from a shutdown.

### QNAP NAS

The agent runs natively on QTS (ARM64 models such as the TS-x33). QTS's C library (glibc 2.23) is too old for .NET 10,
so the agent is built for musl and brings its own C runtime and OpenSSL (Alpine Linux's, in `lib/`), which QTS's own
programs never see. As an administrator, over SSH (Control Panel → Network & File Services → Telnet/SSH):

```
tar -xzf HomelabCtl-Agent-X.Y.Z-qnap-arm64.tar.gz
sudo sh homelab-ctl-agent/install.sh
```

It asks for the homelab code (or takes it from a file: `install.sh CODE_FILE`, which it deletes after), installs into `.homelab-ctl` on the default volume (e.g.
`/share/CE_CACHEDEV1_DATA/.homelab-ctl`, which survives restarts and firmware updates), adds itself to `autorun.sh`
on the boot configuration partition (turning on Control Panel → Hardware → General → *Run user defined processes
during startup*), and starts the agent. Running it again updates the agent and keeps its configuration.

- `sudo /share/CE_CACHEDEV1_DATA/.homelab-ctl/hlc-agent.sh start|stop|restart|status`, and `hlc-agent.sh cli --show`
  for what the agent reports; its log is `agent.log` next to it.
- `sudo sh /share/CE_CACHEDEV1_DATA/.homelab-ctl/uninstall.sh` removes it and its line in `autorun.sh`.
- For Wake-on-LAN: Control Panel → Hardware → General → *Enable Wake on LAN (WOL)*.

### Updating the agents

From version 0.2 on, an agent updates itself when an app asks (Devices → **Update agent**): it gets the latest
release's file for its device from GitHub, checks it, answers the app, and installs it. On Windows it runs the setup
silently (`/VERYSILENT`; the code stays), which stops the service, replaces it and starts it again; on the NAS it
unpacks the bundle and runs its `install.sh`, which keeps the configuration. The app shows *Updating the agent…*
until the agent answers as the new version. The setup's log is `setup.log` (NAS: `install.log`) in `update` next to
`agent.json`. `HomelabCtl.Agent --update` (NAS: `sudo .../hlc-agent.sh cli --update`) does the same from the device.

An agent of 0.1 doesn't know this request: update it by hand once, as above.

## Usage

- Settings, in `%APPDATA%\HomelabCtl\settings.json` on Windows and the app's own storage on Android: the codes, the
  update period, the devices (with their last address and MAC) and the dashboard's widgets.
- `HomelabCtl.exe --profile name` (or `HOMELABCTL_PROFILE=name`) runs a separate copy with its own settings
  (`%APPDATA%\HomelabCtl-name`), as UPS Tools' profiles do.
- The agent's command line (as administrator, or root):

  | `HomelabCtl.Agent` | runs in the foreground (Ctrl+C stops it) |
  |---|---|
  | `--set-code CODE`, `--set-code-file FILE` | sets the homelab code (restart the agent or its service after) |
  | `--set-name NAME` | what the apps call the device at first (`""`: its host name) |
  | `--show` | the configuration (not the code) and what the agent reports |
  | `--update` | updates the agent to the latest release, as an app's *Update agent* does |
  | `--install`, `--uninstall` | Windows: the service and its firewall rules (the setup runs them) |
  | `--config PATH` | another `agent.json` than `%ProgramData%\HomelabCtl\agent.json` (Windows) or the one next to the agent |

## Development

```
git submodule update --init                # external/ups-tools: UPS Tools' protocol
dotnet build
dotnet test                                # every suite, with coverage (100 % required)
dotnet run --project src/HomelabCtl.Desktop
dotnet run --project src/HomelabCtl.Agent -- --config %TEMP%\agent.json --set-code XXXX-XXXX-XXXX-XXXX
powershell -File package.ps1               # the app's setup
powershell -File package-agent.ps1         # the agent's setup and the NAS bundle
powershell -File package-android.ps1       # the APK (needs the android workload, a JDK, the Android SDK and the key)
```

The Android app (`src/HomelabCtl.Android`) isn't in `HomelabCtl.slnx`, so building for Windows doesn't need the
android workload (`dotnet workload install android`). The UI is Avalonia (Fluent 2 theme), the same views on both;
the palette is UPS Tools'.

| Path | Contents |
|---|---|
| `src/HomelabCtl.Core` | What the agent and the apps share: the homelab code, the encrypted link (`SecureChannel`), discovery (`DiscoveryMessage`, `AgentAnnouncer`, `AgentDirectory`), Wake-on-LAN, the agent protocol (`AgentServer`, `AgentClient`), updates from GitHub's releases (`Releases`), and the apps' controller without its UI (`Homelab`, `DeviceMonitor`, `SettingsStore`) |
| `src/HomelabCtl.Agent` | The agent: its command line, configuration and log, the Windows service, vitals and power actions for Windows (`Windows/`) and Linux/QNAP (`Linux/`), and updating itself (`AgentUpdater`) |
| `src/HomelabCtl.App` | The apps' UI: view models, views (Avalonia), and the UPS Tools mesh member (`UpsMesh`) |
| `src/HomelabCtl.Desktop` | The Windows app (`HomelabCtl.exe`) |
| `src/HomelabCtl.Android` | The Android app |
| `external/ups-tools` | UPS Tools (submodule): `UpsTools.Core`'s sharing protocol |
| `agent/qnap` | The NAS's start, install and uninstall scripts |
| `installer` | The Inno Setup scripts of the app's and the agent's setups |
| `tests/HomelabCtl.Tests` | Core and the agent: the code, the link against tampering and dropped ends, discovery, the agent protocol over loopback, the monitors' states, the controller, the agent's collectors against `/proc`, `/sys` and `getsysinfo` recorded on a TS-433, Windows' for real, the service installer and the command line |
| `tests/HomelabCtl.App.Tests` | The apps: the UPS mesh member against UPS Tools' own sharing server, the view models over real agents on loopback, the views on Avalonia's headless platform (drag and drop included); `ScreenshotTests` draws every screen into `TestResults/screens` |
| `tools/make-icon.cs` | Regenerates the icon: `dotnet run tools/make-icon.cs` |
| `tools/set-interpreter.cs` | Points the NAS agent at its own C runtime's loader (`package-agent.ps1` runs it) |
| `tools/uncovered.ps1` | Lists what a test run's coverage report leaves uncovered |
| `VERSION` | The only version, `X.Y.Z` |

### Testing

- **Coverage.** Each test project measures it on every run and fails below 100 % of the lines and branches of what
  it tests (`HomelabCtl.Core` and `HomelabCtl.Agent`; `HomelabCtl.App`). `powershell -File tools\uncovered.ps1
  tests\<project>\TestResults\coverage.cobertura.xml` lists what isn't. What only a real device can run is marked
  `[ExcludeFromCodeCoverage]` with the reason: putting the PC to sleep, the Service Control Manager's entry, the
  process's `Main`, the agent's runtime on every network (which Windows Firewall would ask about), a file mode only
  Linux has, and accepting a connection the OS failed. The heads (`HomelabCtl.Desktop`, `HomelabCtl.Android`) are
  a few lines each and aren't measured; the Android app was tried on Android 16 (an emulator) against the NAS.
- **No device of yours is touched.** The tests run agents on loopback, use documentation addresses (`192.0.2.x`)
  for anything that isn't, and fake `shutdown.exe`, `sc.exe`, `netsh.exe`, `poweroff` and the wake-up sender.
- **Screenshots.** `dotnet test tests/HomelabCtl.App.Tests --filter ScreenshotTests -p:CollectCoverage=false` draws the dashboard, its editing,
  the Devices and Settings tabs, a question and the phone layout (a Galaxy S22's 360 × 780, editing included) into `tests/HomelabCtl.App.Tests/TestResults/screens`.
