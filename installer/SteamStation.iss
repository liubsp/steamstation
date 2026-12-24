; Built by scripts/build-installer.sh, which passes the version.
#define Name "SteamStation"
#define Program "SteamStation.exe"
#define Engine "SteamStation.Engine.exe"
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
Source: "..\artifacts\payload\{#Engine}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\payload\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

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

// Version 1 consisted of hundreds of other files. Its own uninstaller knows
// them; it also turns off starting at sign-in, which is put back.
function RemoveVersionOne(): Boolean;
var
  Uninstaller, Run: String;
  Approved: AnsiString;
  HasRun, HasApproved: Boolean;
  Code, Waited: Integer;
begin
  Uninstaller := ExpandConstant('{app}\unins000.exe');
  HasRun := RegQueryStringValue(HKCU, '{#RunKey}', '{#Name}', Run);
  HasApproved := RegQueryBinaryValue(HKCU, '{#ApprovedKey}', '{#Name}', Approved);
  // Its uninstaller ends the app too, but deletes at once, while Windows may
  // still hold the files.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#Program}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(2000);
  Result := Exec(Uninstaller, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code);
  // It finishes in a copy of itself and deletes the original last.
  Waited := 0;
  while FileExists(Uninstaller) and (Waited < 120) do
  begin
    Sleep(500);
    Waited := Waited + 1;
  end;
  Result := Result and not FileExists(Uninstaller);
  if HasRun then RegWriteStringValue(HKCU, '{#RunKey}', '{#Name}', Run);
  if HasApproved then RegWriteBinaryValue(HKCU, '{#ApprovedKey}', '{#Name}', Approved);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  if FileExists(ExpandConstant('{app}\SteamStation.pri')) then
  begin
    if not RemoveVersionOne() then
      Result := 'The earlier version could not be removed. Uninstall SteamStation in the Windows settings, then run this setup again. Your settings are kept.';
  end
  else if FileExists(ExpandConstant('{app}\{#Engine}')) then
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
