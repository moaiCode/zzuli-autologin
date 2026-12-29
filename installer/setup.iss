#ifndef AppVersion
  #error AppVersion required
#endif
[Setup]
AppId=ZzuliAutoLogin
AppName=ZzuliAutoLogin
AppVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\ZzuliAutoLogin
DefaultGroupName=ZzuliAutoLogin
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=ZzuliAutoLogin-v{#AppVersion}-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
AppMutex=ZzuliAutoLogin-SingleInstance
UninstallDisplayIcon={app}\ZzuliAutoLogin.exe
[Files]
Source: "..\ZzuliAutoLogin.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{group}\ZzuliAutoLogin"; Filename: "{app}\ZzuliAutoLogin.exe"
[Run]
Filename: "{app}\ZzuliAutoLogin.exe"; Description: "Launch ZzuliAutoLogin"; Flags: nowait postinstall skipifsilent
[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ZzuliAutoLoginWatchdog"; Flags: runhidden waituntilterminated
[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "ZzuliAutoLogin"; Flags: uninsdeletevalue
