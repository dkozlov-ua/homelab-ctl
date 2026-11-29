; Homelab Control agent installer (Inno Setup 6). package-agent.ps1 compiles it:
;
;   ISCC.exe /DVersion=X.Y.Z /DAgentExe=<published HomelabCtl.Agent.exe> /O<output dir> installer\HomelabCtl.Agent.iss
;
; It installs for the whole PC, as administrator (a service is the PC's, not a user's), into
; C:\Program Files\Homelab Control Agent, and then:
;   - sets the homelab code it asks for (the apps' Settings > Homelab code), through a file only this setup can
;     read, never the command line; on an update it can be left empty to keep the code the agent has;
;   - runs "HomelabCtl.Agent.exe --install": the HomelabCtlAgent service (automatic, LocalSystem, restarted when it
;     fails) and its Windows Firewall rules (TCP 47872 and UDP 47871, private and domain networks), and starts it.
; Running a newer setup stops the service, replaces the exe and starts it again. The setup's /CODE=XXXX-XXXX-XXXX-XXXX
; switch gives the code for a /SILENT install.
;
; The uninstaller runs "HomelabCtl.Agent.exe --uninstall" (the service and the firewall rules) before deleting the
; files. %ProgramData%\HomelabCtl (agent.json: the agent's ID and the code; agent.log) stays: delete it to remove
; every trace.
;
; Keep this file ASCII.

#ifndef Version
  #error Pass the version: /DVersion=X.Y.Z
#endif
#ifndef AgentExe
  #error Pass the published exe: /DAgentExe=<path to HomelabCtl.Agent.exe>
#endif

#define RepoUrl "https://github.com/dkozlov-ua/homelab-ctl"

[Setup]
; Identifies the installation across versions: never change it.
AppId={{B8E3D9A2-17C4-4F6E-8D25-9C0A4E3F7B12}
AppName=Homelab Control agent
AppVersion={#Version}
AppVerName=Homelab Control agent {#Version}
AppPublisher=Dmytro Kozlov
AppCopyright=Copyright (c) Dmytro Kozlov
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#Version}
VersionInfoProductName=Homelab Control agent

PrivilegesRequired=admin
DefaultDirName={autopf}\Homelab Control Agent
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

; The service is stopped by [Code] below, as services are, rather than by Restart Manager.
CloseApplications=no
RestartApplications=no

WizardStyle=modern
SetupIconFile=..\src\HomelabCtl.App\Assets\app.ico
UninstallDisplayIcon={app}\HomelabCtl.Agent.exe
UninstallDisplayName=Homelab Control agent
OutputBaseFilename=HomelabCtl-Agent-{#Version}-setup
Compression=lzma2/max
SolidCompression=yes

[Files]
Source: "{#AgentExe}"; DestDir: "{app}"; Flags: ignoreversion

[UninstallRun]
Filename: "{app}\HomelabCtl.Agent.exe"; Parameters: "--uninstall"; RunOnceId: "RemoveService"; Flags: runhidden waituntilterminated

[Code]
var
  CodePage: TInputQueryWizardPage;

procedure InitializeWizard;
begin
  CodePage := CreateInputQueryPage(wpReady - 1, 'Homelab code',
    'The code the Homelab Control apps show in Settings > Homelab code.',
    'The agent does nothing for anyone without this code. On an update, leave it empty to keep the code the agent has.');
  CodePage.Add('Homelab code:', False);
  CodePage.Values[0] := ExpandConstant('{param:CODE|}');
end;

{ Stops the running service, so that its exe can be replaced (an update), and waits for it (up to 30 s). }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop HomelabCtlAgent', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -Command "$s = Get-Service HomelabCtlAgent -ErrorAction SilentlyContinue; if ($s) { $s.WaitForStatus(''Stopped'', ''00:00:30'') }"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function RunAgent(Parameters: String; var Output: Integer): Boolean;
begin
  Result := Exec(ExpandConstant('{app}\HomelabCtl.Agent.exe'), Parameters, '', SW_HIDE, ewWaitUntilTerminated, Output) and (Output = 0);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  CodeFile: String;
  Code: Integer;
begin
  if CurStep <> ssPostInstall then Exit;

  if Trim(CodePage.Values[0]) <> '' then
  begin
    { Through a file in the setup's own temporary folder, which it deletes: a command line can be seen by anyone. }
    CodeFile := ExpandConstant('{tmp}\code.txt');
    SaveStringToFile(CodeFile, Trim(CodePage.Values[0]), False);
    if not RunAgent('--set-code-file "' + CodeFile + '"', Code) then
      SuppressibleMsgBox('That isn''t a homelab code (16 letters and digits, e.g. 7KQ2-M9XD-4FTB-R1WE). ' +
        'Set it later, as administrator: "' + ExpandConstant('{app}') + '\HomelabCtl.Agent.exe" --set-code CODE, then restart the service.',
        mbError, MB_OK, IDOK);
    DeleteFile(CodeFile);
  end;

  if not RunAgent('--install', Code) then
    SuppressibleMsgBox('The agent service could not be set up (' + IntToStr(Code) + '). Its log: ' +
      ExpandConstant('{commonappdata}') + '\HomelabCtl\agent.log', mbError, MB_OK, IDOK);
end;
