#ifndef AppVersion
  #error AppVersion required
#endif
#define AppName "校园网自动登录"
#define AppExeName "ZzuliAutoLogin.exe"

[Setup]
AppId=ZzuliAutoLogin
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=moaiCode
AppPublisherURL=https://github.com/moaiCode/zzuli-autologin
AppSupportURL=https://github.com/moaiCode/zzuli-autologin/issues
AppUpdatesURL=https://github.com/moaiCode/zzuli-autologin/releases/latest
VersionInfoCompany=moaiCode
VersionInfoDescription={#AppName} 安装程序
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoTextVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\ZzuliAutoLogin
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=ZzuliAutoLogin-v{#AppVersion}-Setup-x64
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName} {#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupLogging=yes
CloseApplications=no
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"

[Files]
Source: "..\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\ZzuliUpdater.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "启动 {#AppName}"; Flags: nowait postinstall skipifsilent

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "ZzuliAutoLogin"; Flags: uninsdeletevalue

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""ZzuliAutoLoginWatchdog"""; Flags: runhidden waituntilterminated; RunOnceId: "RemoveWatchdogTask"

[Code]
const
  AppMutexName = 'ZzuliAutoLogin-SingleInstance';
  WatchdogTaskName = 'ZzuliAutoLoginWatchdog';

var
  LockWrittenBySetup: Boolean;
  UninstallLockPath: String;

function GetCurrentProcessId(): DWORD;
  external 'GetCurrentProcessId@kernel32.dll stdcall';

function UpdateLockPath(): String;
begin
  Result := ExpandConstant('{userappdata}\ZzuliAutoLogin\update.lock');
end;

function RunTool(const ExeName, Params: String): Integer;
var
  Code: Integer;
begin
  if not Exec(ExeName, Params, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Result := -1
  else
    Result := Code;
end;

function WaitForMainExit(MaxSeconds: Integer; AllowForceKill: Boolean): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to MaxSeconds do
  begin
    if not CheckForMutexes(AppMutexName) then
    begin
      Result := True;
      Exit;
    end;
    Sleep(1000);
  end;
  if AllowForceKill then
  begin
    // Legacy portable builds (v2.3.x and earlier) do not poll update.lock.
    // Ending that single-user process does not touch its config or DPAPI data.
    RunTool('taskkill.exe', '/F /IM ZzuliAutoLogin.exe');
    for I := 1 to 10 do
    begin
      if not CheckForMutexes(AppMutexName) then
      begin
        Result := True;
        Exit;
      end;
      Sleep(500);
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  LockPath: String;
begin
  Result := '';
  NeedsRestart := False;
  LockPath := UpdateLockPath();
  if not ForceDirectories(ExtractFileDir(LockPath)) then
  begin
    Result := '无法创建用户数据目录：' + ExtractFileDir(LockPath);
    Exit;
  end;
  if not SaveStringToFile(LockPath, IntToStr(GetCurrentProcessId()), False) then
  begin
    Result := '无法写入更新协调文件，请检查目录权限：' + ExtractFileDir(LockPath);
    Exit;
  end;
  LockWrittenBySetup := True;
  if not WaitForMainExit(8, True) then
  begin
    Result := '正在运行的主程序未能在规定时间内退出，请手动退出后重试安装。';
    Exit;
  end;
end;

procedure RefreshAutoStartPath();
var
  ExePath: String;
  RunValue: String;
  TrParams: String;
begin
  ExePath := ExpandConstant('{app}\{#AppExeName}');
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ZzuliAutoLogin', RunValue) then
  begin
    // Preserve the user's existing auto-start choice, but point it at the new
    // install path so a portable/old-path instance cannot remain registered.
    RegWriteStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ZzuliAutoLogin', '"' + ExePath + '"');
    TrParams := '/Create /F /SC MINUTE /MO 3 /TN "' + WatchdogTaskName + '" /TR "\"' + ExePath + '\" --watchdog"';
    RunTool('schtasks.exe', TrParams);
  end
  else
  begin
    // No startup entry means auto-start is not enabled; avoid leaving a
    // watchdog task from an old portable location behind.
    RunTool('schtasks.exe', '/Delete /F /TN "' + WatchdogTaskName + '"');
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  UninstallLockPath := UpdateLockPath();
  ForceDirectories(ExtractFileDir(UninstallLockPath));
  // The uninstaller process name starts with "unins", which UpdateLock
  // recognizes, so v2.4+ exits gracefully before its files are removed.
  SaveStringToFile(UninstallLockPath, IntToStr(GetCurrentProcessId()), False);
  if not WaitForMainExit(8, True) then
  begin
    MsgBox('请先退出正在运行的校园网自动登录，然后重试卸载。', mbError, MB_OK);
    Result := False;
    Exit;
  end;
  RunTool('schtasks.exe', '/Delete /F /TN "' + WatchdogTaskName + '"');
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ZzuliAutoLogin');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    RefreshAutoStartPath();
    DeleteFile(UpdateLockPath());
    LockWrittenBySetup := False;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    DeleteFile(UninstallLockPath);
end;

procedure DeinitializeSetup();
begin
  if LockWrittenBySetup then
  begin
    DeleteFile(UpdateLockPath());
    LockWrittenBySetup := False;
  end;
end;

procedure DeinitializeUninstall();
begin
  if UninstallLockPath <> '' then
    DeleteFile(UninstallLockPath);
end;