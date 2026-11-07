; FluentSend Windows local QA installer.
; Pass the directory of a fresh, self-contained win-x64 Release publish with /DBuildDir.

#ifndef BuildDir
  #error "Pass /DBuildDir=<fresh self-contained win-x64 Release publish directory>."
#endif
#define MyAppName "FluentSend"
#define MyAppExeName "FluentSend.exe"
#define PublishDir AddBackslash(BuildDir)
#define BuildExe PublishDir + MyAppExeName
#if !FileExists(BuildExe) || !FileExists(PublishDir + "coreclr.dll")
  #error "BuildDir must contain FluentSend.exe and its self-contained Windows runtime."
#endif
#define MyFileVersion GetVersionNumbersString(BuildExe)
#define MyAppBuild GetFileProductVersionString(BuildExe)
#define BuildSuffix Pos("+", MyAppBuild)
#define MyAppVersion BuildSuffix ? Copy(MyAppBuild, 1, BuildSuffix - 1) : MyAppBuild

[Setup]
; Keep the legacy install identity, directory, and uninstall log.
AppId=Voxora.Windows.Test
AppMutex=Local\VoxoraWindows_SingleInstance_Mutex
SetupMutex=Local\FluentSendWindows_Test_Setup
AppName={#MyAppName}
AppPublisher={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} Windows (Test)
DefaultDirName={localappdata}\Programs\FluentSend
DefaultGroupName=FluentSend
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
OutputDir=..\artifacts\installer
OutputBaseFilename=FluentSend-Windows-Test-Setup
SetupIconFile=..\src\FluentSend.Desktop\Assets\FluentSend-App-Icon.ico
VersionInfoVersion={#MyFileVersion}
VersionInfoTextVersion={#MyAppVersion}
VersionInfoDescription=FluentSend Windows Test Setup
VersionInfoProductName={#MyAppName}
VersionInfoProductTextVersion={#MyAppBuild}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
CloseApplications=yes
RestartApplications=no

[Messages]
SetupAppRunningError=%1 is running.%n%nChoose Quit FluentSend or Exit from its Windows tray icon, then click OK to continue Setup.
UninstallAppRunningError=%1 is running.%n%nChoose Quit FluentSend or Exit from its Windows tray icon, then click OK to continue uninstalling.

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "{#PublishDir}appsettings.json"; DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "{#PublishDir}*"; Excludes: "appsettings.json"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
Type: files; Name: "{autoprograms}\Voxora.lnk"
Type: files; Name: "{userdesktop}\Voxora.lnk"
Type: files; Name: "{userdesktop}\FluentSend.lnk"; Check: DesktopShortcutDisabled

[Icons]
Name: "{autoprograms}\FluentSend"; Filename: "{app}\{#MyAppExeName}"
Name: "{userdesktop}\FluentSend"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch FluentSend"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent unchecked

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  StartupApprovalKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';
  CurrentStartupName = 'FluentSend';
  LegacyStartupName = 'Voxora';

function DesktopShortcutDisabled: Boolean;
begin
  Result := not WizardIsTaskSelected('desktopicon');
end;

function InstalledStartupCommand: String;
begin
  Result := '"' + ExpandConstant('{app}\{#MyAppExeName}') + '" --background';
end;

procedure MigrateStartupEntry;
var
  CurrentExists, LegacyExists: Boolean;
  LegacyApproval: AnsiString;
begin
  CurrentExists := RegValueExists(HKCU, RunKey, CurrentStartupName);
  LegacyExists := RegValueExists(HKCU, RunKey, LegacyStartupName);
  if not (CurrentExists or LegacyExists) then
    Exit;

  if not CurrentExists then
  begin
    if RegQueryBinaryValue(HKCU, StartupApprovalKey, LegacyStartupName, LegacyApproval) then
    begin
      if not RegWriteBinaryValue(HKCU, StartupApprovalKey, CurrentStartupName, LegacyApproval) then
      begin
        Log('Could not migrate the Windows startup approval.');
        Exit;
      end;
    end
    else
      RegDeleteValue(HKCU, StartupApprovalKey, CurrentStartupName);
  end;

  if not RegWriteStringValue(HKCU, RunKey, CurrentStartupName, InstalledStartupCommand) then
  begin
    Log('Could not update the FluentSend startup entry.');
    Exit;
  end;

  if LegacyExists and RegDeleteValue(HKCU, RunKey, LegacyStartupName) then
    RegDeleteValue(HKCU, StartupApprovalKey, LegacyStartupName);
end;

procedure RemoveInstalledStartupEntry(const Name: String);
var
  Command: String;
begin
  if RegQueryStringValue(HKCU, RunKey, Name, Command) and
    (CompareText(Command, InstalledStartupCommand) = 0) and
    RegDeleteValue(HKCU, RunKey, Name) then
    RegDeleteValue(HKCU, StartupApprovalKey, Name);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    MigrateStartupEntry;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RemoveInstalledStartupEntry(CurrentStartupName);
    RemoveInstalledStartupEntry(LegacyStartupName);
  end;
end;
