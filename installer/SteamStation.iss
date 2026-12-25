; Built by scripts/build-installer.sh, which passes the version.
#define Name "SteamStation"
#define Program "SteamStation.exe"
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"
#define ApprovedKey "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"

[Setup]
AppId={{85CA7064-38DC-4E85-B818-E68565631F9E}
AppName={#Name}
AppVersion={#Version}
AppPublisher={#Name}
DefaultDirName={localappdata}\Programs\{#Name}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\installer
OutputBaseFilename=SteamStation-{#Version}-windows-x64-setup
SetupIconFile=..\app\assets\AppIcon.ico
UninstallDisplayIcon={app}\{#Program}
UninstallDisplayName={#Name}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; PrepareToInstall does it, through the app itself.
CloseApplications=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
; Afterwards the switch in Settings decides, which an update must not undo.
Name: "startup"; Description: "Start SteamStation when I sign in"; Flags: unchecked; Check: not IsUpdate

[Files]
Source: "..\artifacts\payload\{#Program}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\payload\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; Up to version 2.0.0 the switching was a program of its own.
Type: files; Name: "{app}\SteamStation.Engine.exe"

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\{#Program}"
Name: "{autodesktop}\{#Name}"; Filename: "{app}\{#Program}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "{#Name}"; ValueData: """{app}\{#Program}"" --startup"; Tasks: startup

[Run]
Filename: "{app}\{#Program}"; Description: "Launch {#Name}"; Flags: nowait postinstall skipifsilent
; A silent update puts the app it stopped back.
Filename: "{app}\{#Program}"; Parameters: "--startup"; Flags: nowait; Check: IsUpdate and WizardSilent

[UninstallRun]
Filename: "{app}\{#Program}"; Parameters: "--exit"; Flags: runhidden; RunOnceId: "Exit"

[Code]
var
  Update: Boolean;

function InitializeSetup(): Boolean;
begin
  Update := RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{85CA7064-38DC-4E85-B818-E68565631F9E}_is1');
  Result := True;
end;

function IsUpdate(): Boolean;
begin
  Result := Update;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  if FileExists(ExpandConstant('{app}\{#Program}')) then
    Exec(ExpandConstant('{app}\{#Program}'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, '{#RunKey}', '{#Name}');
    RegDeleteValue(HKCU, '{#ApprovedKey}', '{#Name}');
  end;
end;
