; Homelab Control installer (Inno Setup 6). package.ps1 compiles it:
;
;   ISCC.exe /DVersion=X.Y.Z /DAppExe=<published HomelabCtl.exe> /O<output dir> installer\HomelabCtl.iss
;
; It installs per user, without administrator rights, into %LOCALAPPDATA%\Programs\HomelabCtl and adds a
; "Homelab Control" Start menu shortcut and an entry in Settings > Apps > Installed apps. Running a newer setup
; updates that folder in place, so the shortcut and a taskbar pin keep working. A running app is closed first
; (Restart Manager) and opened again afterwards.
;
; The app's own update button (Settings > Updates) runs this setup silently and closes itself:
;
;   HomelabCtl-X.Y.Z-setup.exe /SILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTAPP=yes /LOG=<file>
;
; /RESTARTAPP=yes opens the app again once it is updated.
;
; The settings in %APPDATA%\HomelabCtl are the user's: neither an update nor an uninstall touches them.
;
; The agent, which runs on the devices the app controls, has a setup of its own: installer\HomelabCtl.Agent.iss.
;
; Keep this file ASCII.

#ifndef Version
  #error Pass the version: /DVersion=X.Y.Z
#endif
#ifndef AppExe
  #error Pass the published exe: /DAppExe=<path to HomelabCtl.exe>
#endif

#define RepoUrl "https://github.com/dkozlov-ua/homelab-ctl"

[Setup]
; Identifies the installation across versions: never change it.
AppId={{6F1C2B7A-4D5E-4C8B-9A3F-2E7D1B0C5A61}
AppName=Homelab Control
AppVersion={#Version}
AppVerName=Homelab Control {#Version}
AppPublisher=Dmytro Kozlov
AppCopyright=Copyright (c) Dmytro Kozlov
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#Version}
VersionInfoProductName=Homelab Control

PrivilegesRequired=lowest
DefaultDirName={autopf}\HomelabCtl
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

CloseApplications=yes
RestartApplications=yes

WizardStyle=modern
SetupIconFile=..\src\HomelabCtl.App\Assets\app.ico
UninstallDisplayIcon={app}\HomelabCtl.exe
UninstallDisplayName=Homelab Control
OutputBaseFilename=HomelabCtl-{#Version}-setup
Compression=lzma2/max
SolidCompression=yes

[Files]
Source: "{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Homelab Control"; Filename: "{app}\HomelabCtl.exe"; Comment: "Watches and controls your homelab's PCs, NAS and UPSes"

[Run]
Filename: "{app}\HomelabCtl.exe"; Description: "Open Homelab Control"; Flags: nowait postinstall skipifsilent
Filename: "{app}\HomelabCtl.exe"; Flags: nowait; Check: RestartApp

[Code]
const
  RuntimeUrl = 'https://dotnet.microsoft.com/download/dotnet/10.0';

{ The app's update button ran this setup, and closed itself for it. }
function RestartApp: Boolean;
begin
  Result := CompareText(ExpandConstant('{param:RESTARTAPP|no}'), 'yes') = 0;
end;

{ The exe is framework-dependent: it needs the .NET 10 Runtime (x64), which Microsoft Update keeps patched. }
function HasRuntime: Boolean;
var
  Find: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.NETCore.App\10.*'), Find);
  if Result then FindClose(Find);
end;

function InitializeSetup: Boolean;
var
  Code: Integer;
begin
  Result := True;
  if not HasRuntime then
    if SuppressibleMsgBox('Homelab Control needs the .NET 10 Runtime (x64), which is not installed.' + #13#10#13#10 +
         'Open its download page? You can install it before or after Homelab Control.',
         mbConfirmation, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', RuntimeUrl, '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;
