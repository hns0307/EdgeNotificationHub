#ifndef Version
  #error Missing Version
#endif
[Setup]
AppId={{A46C101B-DDF8-4F1C-B7BA-182B7E2B6476}
AppName=Edge Notification Hub (Desktop)
AppVersion={#Version}
VersionInfoVersion={#Version}.0
DefaultDirName={localappdata}\Programs\EdgeNotificationHub
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
DisableProgramGroupPage=yes
DisableDirPage=yes
UninstallDisplayIcon={app}\EdgeNotificationHub.exe
OutputDir={#Destination}
OutputBaseFilename=EdgeNotificationHub-{#Version}-Setup-x64
WizardStyle=modern
#ifdef Baseline
Compression=zip
SolidCompression=no
#else
Compression=lzma2/ultra
SolidCompression=yes
#endif
CloseApplications=no
RestartApplications=no
[Languages]
Name: "zh"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked
[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
[Icons]
Name: "{userprograms}\Edge Notification Hub (Desktop)"; Filename: "{app}\EdgeNotificationHub.exe"; WorkingDir: "{app}"
Tasks: desktopicon; Name: "{userdesktop}\Edge Notification Hub (Desktop)"; Filename: "{app}\EdgeNotificationHub.exe"; WorkingDir: "{app}"
[Run]
Filename: "{app}\EdgeNotificationHub.exe"; Description: "{cm:LaunchProgram,Edge Notification Hub}"; Flags: nowait postinstall skipifsilent unchecked

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Entry: String;
begin
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run',
        'EdgeNotificationHub.Desktop.A46C101B', Entry) then
      if Entry = '"' + ExpandConstant('{app}\EdgeNotificationHub.exe') + '" --startup' then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'EdgeNotificationHub.Desktop.A46C101B');
end;
