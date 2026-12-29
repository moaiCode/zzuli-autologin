# End-to-end Windows installer tests using synthetic local-only data. Requires a
# clean test environment with no pre-existing ZzuliAutoLogin installation; backs up
# and restores any existing user data / Run entry / scheduled task / old portable state.
param(
  [Parameter(Mandatory = $true)][string]$SetupPath,
  [Parameter(Mandatory = $true)][string]$ExpectedVersion
)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw "Compiler missing: $csc" }
$setup = (Resolve-Path -LiteralPath $SetupPath).Path
$defaultDir = Join-Path $env:LOCALAPPDATA "Programs\ZzuliAutoLogin"
$appData = Join-Path $env:APPDATA "ZzuliAutoLogin"
$runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$runName = "ZzuliAutoLogin"
$taskName = "ZzuliAutoLoginWatchdog"
$groupDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\校园网自动登录"
$shortcut = Join-Path $groupDir "校园网自动登录.lnk"
$desktopShortcut = Join-Path ([Environment]::GetFolderPath("Desktop")) "校园网自动登录.lnk"
$root = Join-Path ([IO.Path]::GetTempPath()) ("ZzuliInstallerTest-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $root -Force | Out-Null
$script:checks = 0
$script:restoreRequired = $false

function Assert([bool]$condition, [string]$name) {
  if (-not $condition) { throw "FAIL: $name" }
  $script:checks++
  Write-Host ("PASS: " + $name)
}

function Run-Process([string]$file, [string]$arguments, [int]$timeoutSec) {
  $psi = New-Object Diagnostics.ProcessStartInfo
  $psi.FileName = $file
  $psi.Arguments = $arguments
  $psi.UseShellExecute = $false
  $psi.CreateNoWindow = $true
  $p = [Diagnostics.Process]::Start($psi)
  if ($null -eq $p) { throw "Could not start: $file" }
  if (-not $p.WaitForExit($timeoutSec * 1000)) {
    try { $p.Kill() } catch { }
    throw "Process timed out: $file $arguments"
  }
  return $p.ExitCode
}

function Start-ProcessNoShell([string]$file, [string]$arguments, [string]$workDir) {
  $psi = New-Object Diagnostics.ProcessStartInfo
  $psi.FileName = $file
  $psi.Arguments = $arguments
  $psi.UseShellExecute = $false
  $psi.WorkingDirectory = $workDir
  return [Diagnostics.Process]::Start($psi)
}

function Wait-For([scriptblock]$condition, [int]$seconds) {
  for ($i = 0; $i -lt ($seconds * 5); $i++) {
    if (& $condition) { return $true }
    Start-Sleep -Milliseconds 200
  }
  return $false
}

function Get-Sha256([string]$path) {
  return (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash
}

function Get-RunValue() {
  try {
    $item = Get-ItemProperty -Path $runKeyPath -Name $runName -ErrorAction Stop
    return [string]$item.$runName
  } catch { return $null }
}

function Set-RunValue([string]$value) {
  New-Item -Path $runKeyPath -Force | Out-Null
  Set-ItemProperty -Path $runKeyPath -Name $runName -Value $value
}

function Remove-RunValue() {
  try { Remove-ItemProperty -Path $runKeyPath -Name $runName -ErrorAction Stop } catch { }
}

function Get-TaskXml() {
  $output = & schtasks /Query /TN $taskName /XML 2>$null
  if ($LASTEXITCODE -ne 0) { return $null }
  return ($output -join "`n")
}

function Remove-WatchdogTask() {
  & schtasks /Delete /F /TN $taskName *> $null
}

function Create-WatchdogTask([string]$exePath) {
  $tr = '/Create /F /SC MINUTE /MO 3 /TN "' + $taskName + '" /TR "\"' + $exePath + '\" --watchdog"'
  $code = Run-Process "schtasks.exe" $tr 30
  if ($code -ne 0) { throw "schtasks create failed: $code" }
}

function Get-UninstallEntries() {
  $result = @()
  $base = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall"
  if (-not (Test-Path -LiteralPath $base)) { return $result }
  foreach ($k in Get-ChildItem -LiteralPath $base -ErrorAction SilentlyContinue) {
    $display = ""
    try { $display = [string](Get-ItemProperty -Path $k.PSPath -ErrorAction Stop).DisplayName } catch { }
    if ($k.PSChildName -like "*ZzuliAutoLogin*" -or $display -like "校园网自动登录*") { $result += $k }
  }
  return $result
}

function Get-ZzuliProcesses() {
  return @(Get-Process -Name ZzuliAutoLogin, ZzuliUpdater -ErrorAction SilentlyContinue)
}

function Stop-AllZzuli() {
  foreach ($p in Get-ZzuliProcesses) {
    try { $p.Kill(); $p.WaitForExit(3000) | Out-Null } catch { }
  }
  Start-Sleep -Milliseconds 300
}

function Get-VersionInfoText([string]$path) {
  $vi = (Get-Item -LiteralPath $path).VersionInfo
  return @{ File = "$($vi.FileVersion)".Trim(); Product = "$($vi.ProductVersion)".Trim() }
}

function Get-MainExeVersion([string]$path) {
  if (-not (Test-Path -LiteralPath $path)) { return "" }
  return (Get-VersionInfoText $path).File
}

function Get-ShortcutTarget([string]$path) {
  $shell = New-Object -ComObject WScript.Shell
  return $shell.CreateShortcut($path).TargetPath
}

function Invoke-Setup([string]$setupFile, [string]$logFile) {
  $args = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG="' + $logFile + '"'
  return Run-Process $setupFile $args 180
}

function Get-UninstallerExe() {
  if (-not (Test-Path -LiteralPath $defaultDir)) { return $null }
  $u = Get-ChildItem -LiteralPath $defaultDir -Filter "unins*.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($u) { return $u.FullName }
  return $null
}

function Invoke-Uninstall() {
  $unins = Get-UninstallerExe
  if (-not $unins) { throw "Uninstaller not found in $defaultDir" }
  $code = Run-Process $unins "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART" 120
  Wait-For { -not (Test-Path -LiteralPath (Join-Path $defaultDir "ZzuliAutoLogin.exe")) } 20 | Out-Null
  Start-Sleep -Milliseconds 500
  return $code
}

function Assert-InstalledVersion([string]$version) {
  $main = Join-Path $defaultDir "ZzuliAutoLogin.exe"
  $upd = Join-Path $defaultDir "ZzuliUpdater.exe"
  Assert (Test-Path -LiteralPath $main) "installed main executable exists"
  Assert (Test-Path -LiteralPath $upd) "installed updater exists"
  Assert (Test-Path -LiteralPath (Join-Path $defaultDir "README.md")) "installed README exists"
  $mv = Get-VersionInfoText $main
  $uv = Get-VersionInfoText $upd
  Assert ($mv.File -eq "$version.0" -and $mv.Product -match ('^' + [regex]::Escape($version) + '(\.0)?$')) "installed main version matches $version"
  Assert ($uv.File -eq "$version.0" -and $uv.Product -match ('^' + [regex]::Escape($version) + '(\.0)?$')) "installed updater version matches $version"
}

function Assert-ConfigPreserved([string]$expectedHash) {
  $cfg = Join-Path $appData "config.json"
  Assert (Test-Path -LiteralPath $cfg) "user config preserved"
  Assert ((Get-Sha256 $cfg) -eq $expectedHash) "user config bytes unchanged"
  $code = Run-Process $fixtureExe "verify" 30
  Assert ($code -eq 0) "DPAPI credentials and preferences still decrypt correctly"
}

function Start-InstalledApp([string]$titlePrefix) {
  $exe = Join-Path $defaultDir "ZzuliAutoLogin.exe"
  $p = Start-ProcessNoShell $exe "" $defaultDir
  $script:detectedTitle = ""
  $ok = Wait-For {
    try {
      $p.Refresh()
      if ($p.HasExited) { return $false }
      $script:detectedTitle = $p.MainWindowTitle
      return ($script:detectedTitle -like ($titlePrefix + "*"))
    } catch { return $false }
  } 15
  Assert $ok ("installed app window title shows version: " + $script:detectedTitle)
  return $p
}

function Stop-TestApp($proc, [bool]$removeTask = $true) {
  if ($removeTask) { Remove-WatchdogTask }
  if ($proc -ne $null) {
    try { if (-not $proc.HasExited) { $proc.Kill(); $proc.WaitForExit(3000) | Out-Null } } catch { }
  }
  Start-Sleep -Milliseconds 300
}

# ---- Backup original state ----
$hadDefaultDir = Test-Path -LiteralPath $defaultDir
if ($hadDefaultDir) {
  throw "Refusing to run installer tests: $defaultDir already exists. Uninstall the existing installation first."
}
$existingKeys = @(Get-UninstallEntries)
if ($existingKeys.Count -ne 0) {
  throw "Refusing to run installer tests: an existing ZzuliAutoLogin uninstall entry was found."
}
$hadAppData = Test-Path -LiteralPath $appData
$backupAppData = Join-Path $root "appdata-backup"
if ($hadAppData) { Copy-Item -LiteralPath $appData -Destination $backupAppData -Recurse -Force }
$hadDesktopShortcut = Test-Path -LiteralPath $desktopShortcut
$backupDesktopShortcut = Join-Path $root "desktop-shortcut-backup.lnk"
if ($hadDesktopShortcut) { Copy-Item -LiteralPath $desktopShortcut -Destination $backupDesktopShortcut -Force }
$hadRunValue = $false
$runValue = Get-RunValue
if ($null -ne $runValue) { $hadRunValue = $true }
$backupTaskXml = Get-TaskXml
$hadTask = ($null -ne $backupTaskXml)
$origRunningPaths = @()
foreach ($p in Get-ZzuliProcesses) {
  try { if ($p.ProcessName -eq "ZzuliAutoLogin" -and $p.Path) { $origRunningPaths += $p.Path } } catch { }
}
$origPortablePath = ""
if (Test-Path -LiteralPath "C:\zzuli-auto-login\ZzuliAutoLogin.exe") { $origPortablePath = "C:\zzuli-auto-login\ZzuliAutoLogin.exe" }
$fixtureExe = Join-Path $root "ConfigFixture.exe"
$isoPath = ""
try {
  $script:restoreRequired = $true
  Stop-AllZzuli
  Remove-WatchdogTask
  Remove-RunValue
  if (Test-Path -LiteralPath $appData) { Remove-Item -LiteralPath $appData -Recurse -Force }
  if (Test-Path -LiteralPath $groupDir) { Remove-Item -LiteralPath $groupDir -Recurse -Force }
  if (Test-Path -LiteralPath $desktopShortcut) { Remove-Item -LiteralPath $desktopShortcut -Force }

  # ---- Build test helper and old-version fixture ----
  $versionSource = Join-Path $root "VersionInfo.cs"
  [IO.File]::WriteAllText($versionSource, @"
using System.Reflection;
[assembly: AssemblyVersion("$ExpectedVersion.0")]
[assembly: AssemblyFileVersion("$ExpectedVersion.0")]
[assembly: AssemblyInformationalVersion("$ExpectedVersion")]
"@, (New-Object Text.UTF8Encoding($false)))
  $allSrc = @(Get-ChildItem -LiteralPath (Join-Path $repo "src") -Filter *.cs | ForEach-Object { $_.FullName })
  $allSrc += (Join-Path $repo "tests\ConfigFixture.cs")
  $allSrc += $versionSource
  $refs = @("/r:System.dll", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Net.Http.dll", "/r:System.Management.dll", "/r:System.Web.Extensions.dll", "/r:System.Security.dll")
  & $csc /nologo /warn:4 /warnaserror+ /target:exe /platform:x64 /main:ZzuliApp.ConfigFixture "/out:$fixtureExe" $refs $allSrc
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $fixtureExe)) { throw "Config fixture compilation failed" }

  $oldMain = Join-Path $root "ZzuliAutoLogin.exe"
  $oldSrc = Join-Path $root "old-main.cs"
  $oldVer = Join-Path $root "old-ver.cs"
  [IO.File]::WriteAllText($oldSrc, 'using System; using System.Threading; class Program { static int Main() { bool created; Mutex m = new Mutex(true, "ZzuliAutoLogin-SingleInstance", out created); if (!created) return 0; Thread.Sleep(120000); return 0; } }', (New-Object Text.UTF8Encoding($false)))
  [IO.File]::WriteAllText($oldVer, 'using System.Reflection; [assembly: AssemblyVersion("2.3.4.0")] [assembly: AssemblyFileVersion("2.3.4.0")] [assembly: AssemblyInformationalVersion("2.3.4")]', (New-Object Text.UTF8Encoding($false)))
  & $csc /nologo /target:winexe /platform:x64 "/out:$oldMain" $oldSrc $oldVer
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $oldMain)) { throw "Old version fixture compilation failed" }

  $isoCandidates = @((Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"), (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"), (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"))
  foreach ($c in $isoCandidates) { if ($c -and (Test-Path -LiteralPath $c)) { $isoPath = $c; break } }
  if (-not $isoPath) { throw "ISCC.exe not found for building old-version fixture" }
  $oldIss = Join-Path $root "old.iss"
  $msgFile = (Join-Path $repo "installer\ChineseSimplified.isl") -replace '\\', '/'
  $iconFile = (Join-Path $repo "assets\app.ico") -replace '\\', '/'
  $fixturesDir = ($root -replace '\\', '/')
  [IO.File]::WriteAllText($oldIss, @"
[Setup]
AppId=ZzuliAutoLogin
AppName=校园网自动登录
AppVersion=2.3.4
DefaultDirName={localappdata}\Programs\ZzuliAutoLogin
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=$fixturesDir
OutputBaseFilename=old-setup
Compression=lzma2
SetupIconFile=$iconFile
[Languages]
Name: "chinesesimplified"; MessagesFile: "$msgFile"
[Files]
Source: "ZzuliAutoLogin.exe"; DestDir: "{app}"; Flags: ignoreversion
"@, (New-Object Text.UTF8Encoding($true)))
  $oldSetup = Join-Path $root "old-setup.exe"
  & $isoPath $oldIss
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $oldSetup)) { throw "Old setup fixture compilation failed" }

  # ---- Prepare synthetic config ----
  $code = Run-Process $fixtureExe "create" 30
  Assert ($code -eq 0) "synthetic test config created with DPAPI"
  $cfgPath = Join-Path $appData "config.json"
  $cfgHash = Get-Sha256 $cfgPath
  Assert ((Run-Process $fixtureExe "verify" 30) -eq 0) "synthetic config verifies before install"

  # Check the real installer's embedded version accepted by UpdateClient
  $vi = Get-VersionInfoText $setup
  Assert ($vi.File -match ('^' + [regex]::Escape($ExpectedVersion) + '(\.0)?$')) "setup executable version matches $ExpectedVersion"
  Assert ((Run-Process $fixtureExe ("check-installer `"" + $setup + "`" " + $ExpectedVersion) 30) -eq 0) "UpdateClient accepts official setup metadata"

  # ---- 1. Fresh install ----
  Write-Host "`n=== 1. Fresh install ==="
  $code = Invoke-Setup $setup (Join-Path $root "install-1.log")
  Assert ($code -eq 0) "fresh silent install exits 0"
  Assert-InstalledVersion $ExpectedVersion
  Assert-ConfigPreserved $cfgHash
  Assert (-not (Test-Path -LiteralPath (Join-Path $appData "update.lock"))) "installer removes update lock"
  Assert ($null -eq (Get-RunValue)) "fresh install without old Run entry does not create autostart"
  Assert ($null -eq (Get-TaskXml)) "fresh install leaves no stale watchdog task"
  Assert (Test-Path -LiteralPath $shortcut) "start menu shortcut created"
  Assert (Test-Path -LiteralPath $desktopShortcut) "desktop shortcut created"
  Assert ((Get-ShortcutTarget $desktopShortcut) -eq (Join-Path $defaultDir "ZzuliAutoLogin.exe")) "desktop shortcut targets installed app"
  $keys = @(Get-UninstallEntries)
  Assert ($keys.Count -eq 1) "Windows uninstall entry created"

  $app = Start-InstalledApp ("校园网自动登录 · v" + $ExpectedVersion)
  $runOk = Wait-For { (Get-RunValue) -like ('"' + (Join-Path $defaultDir "ZzuliAutoLogin.exe") + '"*') } 8
  Assert $runOk "app registers Run entry at installed path"
  $taskOk = Wait-For { $xml = Get-TaskXml; return ($null -ne $xml -and $xml -match [regex]::Escape($defaultDir)) } 8
  Assert $taskOk "app registers watchdog task at installed path"
  Remove-WatchdogTask
  Stop-TestApp $app $false

  # ---- 2. Overwrite install while running ----
  Write-Host "`n=== 2. Overwrite install while app running ==="
  $app = Start-InstalledApp ("校园网自动登录 · v" + $ExpectedVersion)
  Start-Sleep -Milliseconds 800
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $code = Invoke-Setup $setup (Join-Path $root "install-2.log")
  $sw.Stop()
  Assert ($code -eq 0) "overwrite install over running app exits 0"
  Assert ($sw.Elapsed.TotalSeconds -lt 25) "overwrite install finished without deadlock"
  $exited = Wait-For { try { $app.Refresh(); return $app.HasExited } catch { return $true } } 8
  Assert $exited "running app exited for installer coordination"
  $logText = ""
  if (Test-Path -LiteralPath (Join-Path $appData "auto-login.log")) { $logText = Get-Content -Raw -LiteralPath (Join-Path $appData "auto-login.log") }
  Assert ($logText -match "active lock detected") "running app detected installer lock and exited gracefully"
  Assert-InstalledVersion $ExpectedVersion
  Assert-ConfigPreserved $cfgHash
  Assert (-not (Test-Path -LiteralPath (Join-Path $appData "update.lock"))) "lock removed after overwrite"
  Remove-WatchdogTask

  # ---- 3. Uninstall while running ----
  Write-Host "`n=== 3. Uninstall while app running ==="
  $app = Start-InstalledApp ("校园网自动登录 · v" + $ExpectedVersion)
  $runOk = Wait-For { $null -ne (Get-RunValue) } 8
  $taskOk = Wait-For { $null -ne (Get-TaskXml) } 8
  Assert ($runOk -and $taskOk) "autostart and watchdog active before uninstall"
  $code = Invoke-Uninstall
  Assert ($code -eq 0) "silent uninstall exits 0"
  $uninsExit = Wait-For { try { $app.Refresh(); return $app.HasExited } catch { return $true } } 8
  Assert $uninsExit "running app exited for uninstaller coordination"
  Assert (-not (Test-Path -LiteralPath (Join-Path $defaultDir "ZzuliAutoLogin.exe"))) "installed main removed by uninstall"
  Assert (-not (Test-Path -LiteralPath (Join-Path $defaultDir "ZzuliUpdater.exe"))) "installed updater removed by uninstall"
  Assert ($null -eq (Get-RunValue)) "uninstall removes Run entry"
  Assert ($null -eq (Get-TaskXml)) "uninstall removes watchdog task"
  Assert (-not (Test-Path -LiteralPath $shortcut)) "uninstall removes start menu shortcut"
  Assert (-not (Test-Path -LiteralPath $desktopShortcut)) "uninstall removes desktop shortcut"
  Assert (@(Get-UninstallEntries).Count -eq 0) "uninstall removes Windows uninstall entry"
  Assert-ConfigPreserved $cfgHash
  Assert (-not (Test-Path -LiteralPath (Join-Path $appData "update.lock"))) "uninstall removes update lock"
  Assert (Test-Path -LiteralPath (Join-Path $appData "auto-login.log")) "uninstall preserves user log"

  # ---- 4. Upgrade from old installed version (legacy app running, ignored update.lock) ----
  Write-Host "`n=== 4. Upgrade from old installed version ==="
  $code = Invoke-Setup $oldSetup (Join-Path $root "old-install.log")
  Assert ($code -eq 0) "old-version fixture installs"
  $oldInstalledActual = Get-MainExeVersion (Join-Path $defaultDir "ZzuliAutoLogin.exe")
  Assert ($oldInstalledActual -eq "2.3.4.0") ("old version 2.3.4 installed (got '" + $oldInstalledActual + "')")
  $oldInstalled = Join-Path $defaultDir "ZzuliAutoLogin.exe"
  Set-RunValue ('"' + $oldInstalled + '"')
  Create-WatchdogTask $oldInstalled
  $oldApp = Start-ProcessNoShell $oldInstalled "" $defaultDir
  Start-Sleep -Milliseconds 600
  Assert (-not $oldApp.HasExited) "legacy app fixture running with single-instance mutex"
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $code = Invoke-Setup $setup (Join-Path $root "upgrade.log")
  $sw.Stop()
  Assert ($code -eq 0) "new installer upgrades old installed version"
  Assert ($sw.Elapsed.TotalSeconds -ge 7) "legacy app not watching lock was force-closed after grace period"
  Assert ($oldApp.HasExited) "legacy running app terminated during upgrade"
  Assert-InstalledVersion $ExpectedVersion
  Assert ((Get-RunValue) -eq ('"' + (Join-Path $defaultDir "ZzuliAutoLogin.exe") + '"')) "upgrade rewrites Run entry to new path"
  $xml = Get-TaskXml
  Assert ($null -ne $xml -and $xml -match [regex]::Escape($defaultDir) -and $xml -match "--watchdog") "upgrade rewrites watchdog task to new path"
  Assert-ConfigPreserved $cfgHash
  Assert (-not (Test-Path -LiteralPath (Join-Path $appData "update.lock"))) "upgrade removes update lock"

  # ---- 5. Portable migration (only when the local legacy portable build exists) ----
  Write-Host "`n=== 5. Portable migration ==="
  $code = Invoke-Uninstall
  Assert ($code -eq 0) "clean uninstall before migration test"
  if ($origPortablePath -ne "") {
    $portableCopy = Join-Path $root "portable-legacy"
    New-Item -ItemType Directory -Path $portableCopy -Force | Out-Null
    Copy-Item -LiteralPath $origPortablePath -Destination (Join-Path $portableCopy "ZzuliAutoLogin.exe") -Force
    $portableExe = Join-Path $portableCopy "ZzuliAutoLogin.exe"
    Set-RunValue ('"' + $portableExe + '"')
    Create-WatchdogTask $portableExe
    $legacy = Start-ProcessNoShell $portableExe "" $portableCopy
    Start-Sleep -Seconds 2
    Assert (-not $legacy.HasExited) "legacy portable app running from old path"
    $hashBeforeMigration = Get-Sha256 $cfgPath
    $code = Invoke-Setup $setup (Join-Path $root "migration.log")
    Assert ($code -eq 0) "installer migrates running portable app"
    $legacyExited = Wait-For { try { $legacy.Refresh(); return $legacy.HasExited } catch { return $true } } 8
    Assert $legacyExited "legacy portable process terminated (no duplicate instance)"
    Assert-InstalledVersion $ExpectedVersion
    Assert ((Get-RunValue) -eq ('"' + (Join-Path $defaultDir "ZzuliAutoLogin.exe") + '"')) "migration rewrites old-path Run entry"
    $xml = Get-TaskXml
    Assert ($null -ne $xml -and $xml -match [regex]::Escape($defaultDir) -and $xml -match "--watchdog") "migration rewrites old-path watchdog task"
    Assert-ConfigPreserved $hashBeforeMigration
    Assert (-not (Test-Path -LiteralPath (Join-Path $appData "update.lock"))) "migration removes update lock"
    Assert (@(Get-ZzuliProcesses | Where-Object { $_.Path -like ($portableCopy + "*") }).Count -eq 0) "no old-path process remains after migration"
  } else {
    Write-Host "SKIP: local legacy portable exe not present on this machine."
  }

  # ---- 6. Reinstall after uninstall ----
  Write-Host "`n=== 6. Reinstall after uninstall ==="
  if (Test-Path -LiteralPath (Join-Path $defaultDir "ZzuliAutoLogin.exe")) {
    $code = Invoke-Uninstall
    Assert ($code -eq 0) "pre-reinstall cleanup uninstall exits 0"
  }
  $code = Invoke-Setup $setup (Join-Path $root "reinstall.log")
  Assert ($code -eq 0) "reinstall after uninstall exits 0"
  Assert-InstalledVersion $ExpectedVersion
  Assert-ConfigPreserved $cfgHash

  # ---- 7. Automatic update end-to-end with real installer and updater ----
  Write-Host "`n=== 7. Automatic update with real installer/updater ==="
  $app = Start-InstalledApp ("校园网自动登录 · v" + $ExpectedVersion)
  Start-Sleep -Milliseconds 1000
  $appPid = $app.Id
  $stage = Join-Path $root "update-stage"
  $runDir = Join-Path $root "update-run"
  New-Item -ItemType Directory -Path $stage, $runDir -Force | Out-Null
  $stagedSetup = Join-Path $stage ("ZzuliAutoLogin-v" + $ExpectedVersion + "-Setup-x64.exe")
  Copy-Item -LiteralPath $setup -Destination $stagedSetup -Force
  $updaterCopy = Join-Path $runDir "ZzuliUpdater.exe"
  Copy-Item -LiteralPath (Join-Path $defaultDir "ZzuliUpdater.exe") -Destination $updaterCopy -Force
  $updArgs = '--installer "' + $stagedSetup + '" --target-version ' + $ExpectedVersion +
    ' --app-dir "' + $defaultDir + '" --main-exe "' + (Join-Path $defaultDir "ZzuliAutoLogin.exe") +
    '" --wait-pid ' + $appPid +
    ' --log "' + (Join-Path $appData "update.log") + '"' +
    ' --lock "' + (Join-Path $appData "update.lock") + '"' +
    ' --result "' + (Join-Path $appData "update-result.txt") + '"' +
    ' --journal "' + (Join-Path $appData "update.journal") + '"' +
    ' --watchdog-task ' + $taskName
  $updCode = Run-Process $updaterCopy $updArgs 90
  Assert ($updCode -eq 0) "real updater + real installer completes silently"
  Assert ($app.HasExited) "old app exited during automatic update"
  Assert-InstalledVersion $ExpectedVersion
  Assert-ConfigPreserved $cfgHash
  Assert (-not (Test-Path -LiteralPath (Join-Path $appData "update.lock"))) "auto update removes lock"
  Assert (-not (Test-Path -LiteralPath (Join-Path $appData "update.journal"))) "auto update removes journal"
  Assert (-not (Test-Path -LiteralPath (Join-Path $appData "update-result.txt"))) "auto update leaves no failure result"
  $updLog = ""
  if (Test-Path -LiteralPath (Join-Path $appData "update.log")) { $updLog = Get-Content -Raw -LiteralPath (Join-Path $appData "update.log") }
  Assert ($updLog -match "update completed successfully") "auto update log records success"
  $newAppOk = Wait-For { @(Get-Process -Name ZzuliAutoLogin -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $defaultDir "ZzuliAutoLogin.exe") }).Count -ge 1 } 8
  Assert $newAppOk "auto update restarts new version"
  $newTitleOk = Wait-For {
    foreach ($p in @(Get-Process -Name ZzuliAutoLogin -ErrorAction SilentlyContinue)) {
      try { $p.Refresh(); if ($p.MainWindowTitle -like ("校园网自动登录 · v" + $ExpectedVersion + "*")) { return $true } } catch { }
    }
    return $false
  } 12
  Assert $newTitleOk "restarted app window shows target version"
  $runOk = Wait-For { (Get-RunValue) -eq ('"' + (Join-Path $defaultDir "ZzuliAutoLogin.exe") + '"') } 8
  Assert $runOk "autostart path preserved after auto update"

  # ---- Final cleanup uninstall ----
  Write-Host "`n=== 8. Final uninstall/cleanup ==="
  Remove-WatchdogTask
  foreach ($p in Get-ZzuliProcesses) { try { $p.Kill(); $p.WaitForExit(3000) | Out-Null } catch { } }
  Start-Sleep -Milliseconds 500
  $code = Invoke-Uninstall
  Assert ($code -eq 0) "final uninstall exits 0"
  Assert (-not (Test-Path -LiteralPath (Join-Path $defaultDir "ZzuliAutoLogin.exe"))) "final uninstall removes program files"
  Assert ($null -eq (Get-RunValue)) "final uninstall removes Run entry"
  Assert ($null -eq (Get-TaskXml)) "final uninstall removes watchdog task"
  Assert-ConfigPreserved $cfgHash

  Write-Host ("All installer tests passed: " + $script:checks + " checks.")
} finally {
  if ($script:restoreRequired) {
    try { Stop-AllZzuli } catch { }
    try { Remove-WatchdogTask } catch { }
    # Ensure test install is removed
    try {
      if (Test-Path -LiteralPath (Join-Path $defaultDir "unins000.exe")) {
        Run-Process (Join-Path $defaultDir "unins000.exe") "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART" 120 | Out-Null
        Start-Sleep -Seconds 1
      }
      if (Test-Path -LiteralPath $defaultDir) { Remove-Item -LiteralPath $defaultDir -Recurse -Force -ErrorAction SilentlyContinue }
    } catch { }
    # Restore user data
    try {
      if (Test-Path -LiteralPath $appData) { Remove-Item -LiteralPath $appData -Recurse -Force }
      if ($hadAppData -and (Test-Path -LiteralPath $backupAppData)) {
        Copy-Item -LiteralPath $backupAppData -Destination $appData -Recurse -Force
      }
    } catch { }
    # Restore Run value
    try {
      if ($hadRunValue) { Set-RunValue $runValue } else { Remove-RunValue }
    } catch { }
    # Restore scheduled task
    try {
      if ($hadTask) {
        $xmlFile = Join-Path $root "task-backup.xml"
        [IO.File]::WriteAllText($xmlFile, $backupTaskXml, (New-Object Text.UTF8Encoding($false)))
        & schtasks /Create /F /TN $taskName /XML $xmlFile *> $null
      } else { Remove-WatchdogTask }
    } catch { }
    # Restore start menu group? Uninstall removes it; original default install didn't exist.
    try {
      if ($hadDesktopShortcut -and (Test-Path -LiteralPath $backupDesktopShortcut)) {
        Copy-Item -LiteralPath $backupDesktopShortcut -Destination $desktopShortcut -Force
      } elseif (Test-Path -LiteralPath $desktopShortcut) {
        Remove-Item -LiteralPath $desktopShortcut -Force -ErrorAction SilentlyContinue
      }
    } catch { }
    try {
      if ($origRunningPaths.Count -gt 0) {
        foreach ($path in $origRunningPaths) {
          if (Test-Path -LiteralPath $path) {
            Start-ProcessNoShell $path "" (Split-Path -Parent $path) | Out-Null
            break
          }
        }
      }
    } catch { }
    Start-Sleep -Milliseconds 500
    try { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue } catch { }
  }
}