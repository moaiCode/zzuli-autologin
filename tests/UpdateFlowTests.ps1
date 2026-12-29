# Integration tests for ZzuliUpdater.exe using temporary directories, synthetic
# installer/main executables, and an isolated checklist task name. No real user
# configuration, install directory, or production scheduled task is touched.
param(
  [Parameter(Mandatory = $true)][string]$UpdaterExe
)
$ErrorActionPreference = "Stop"
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw "Compiler missing: $csc" }
if (-not (Test-Path -LiteralPath $UpdaterExe)) { throw "Updater exe missing: $UpdaterExe" }
$version = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot "..\VERSION")).Trim()
$refs = @("/r:System.dll", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll")
$root = Join-Path ([IO.Path]::GetTempPath()) ("ZzuliUpdateTest-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $root -Force | Out-Null
$script:passed = 0

function Require([bool]$condition, [string]$name) {
  if (-not $condition) { throw "FAIL: $name" }
  $script:passed++
  Write-Host ("PASS: " + $name)
}

function Compile-Exe([string]$sourceText, [string]$outPath, [string]$exeVersion) {
  $src = Join-Path $root ("src-" + [Guid]::NewGuid().ToString("N") + ".cs")
  $ver = Join-Path $root ("ver-" + [Guid]::NewGuid().ToString("N") + ".cs")
  [IO.File]::WriteAllText($src, $sourceText, (New-Object Text.UTF8Encoding($false)))
  [IO.File]::WriteAllText($ver, @"
using System.Reflection;
[assembly: AssemblyVersion("$exeVersion.0")]
[assembly: AssemblyFileVersion("$exeVersion.0")]
[assembly: AssemblyInformationalVersion("$exeVersion")]
"@, (New-Object Text.UTF8Encoding($false)))
  & $csc /nologo /warn:4 /warnaserror+ /target:winexe /platform:x64 /optimize+ "/out:$outPath" $refs $src $ver
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $outPath)) { throw "Fixture compilation failed: $outPath" }
  Remove-Item -LiteralPath $src, $ver -Force
}

function Get-TestMainProcesses([string]$exePath) {
  $full = [IO.Path]::GetFullPath($exePath)
  $result = @()
  foreach ($p in Get-Process) {
    try {
      if ($p.Path -and [IO.Path]::GetFullPath($p.Path) -eq $full) { $result += $p }
    } catch { }
  }
  return $result
}

function Stop-TestMain([string]$exePath) {
  foreach ($p in Get-TestMainProcesses $exePath) {
    try { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } catch { }
  }
  Start-Sleep -Milliseconds 300
}

function Get-Sha256([string]$path) {
  return (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash
}

function Invoke-UpdaterCase([string]$name, [string]$mode) {
  $caseRoot = Join-Path $root $name
  $appDir = Join-Path $caseRoot "app"
  $runDir = Join-Path $caseRoot "run"
  $stageDir = Join-Path $caseRoot "stage"
  $payloadDir = Join-Path $stageDir "payload"
  New-Item -ItemType Directory -Path $appDir, $runDir, $payloadDir -Force | Out-Null

  $mainExe = Join-Path $appDir "ZzuliAutoLogin.exe"
  $installedUpdater = Join-Path $appDir "ZzuliUpdater.exe"
  $dummyMainSource = "using System.Threading; class Program { static int Main(string[] args) { Thread.Sleep(60000); return 0; } }"
  $crashMainSource = "class Program { static int Main(string[] args) { return 0; } }"
  $installerSource = @'
using System;
using System.IO;
using System.Reflection;
class Program {
  static int Main(string[] args) {
    string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
    string scenario = "success";
    string sf = Path.Combine(dir, "scenario.txt");
    if (File.Exists(sf)) scenario = File.ReadAllText(sf).Trim();
    if (scenario == "fail") return 1;
    string target = "";
    foreach (string a in args) {
      if (a.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase)) {
        target = a.Substring(5).Trim().Trim('"');
      }
    }
    if (target.Length == 0) return 2;
    string payload = Path.Combine(dir, "payload");
    Directory.CreateDirectory(target);
    foreach (string f in Directory.GetFiles(payload)) {
      File.Copy(f, Path.Combine(target, Path.GetFileName(f)), true);
    }
    return 0;
  }
}
'@

  Compile-Exe $dummyMainSource $mainExe "1.0.0"
  $oldHash = Get-Sha256 $mainExe
  Copy-Item -LiteralPath $UpdaterExe -Destination $installedUpdater -Force
  Compile-Exe $dummyMainSource (Join-Path $payloadDir "ZzuliAutoLogin.exe") $version
  if ($mode -eq "startupfail") {
    Remove-Item -LiteralPath (Join-Path $payloadDir "ZzuliAutoLogin.exe") -Force
    Compile-Exe $crashMainSource (Join-Path $payloadDir "ZzuliAutoLogin.exe") $version
  }
  Copy-Item -LiteralPath $UpdaterExe -Destination (Join-Path $payloadDir "ZzuliUpdater.exe") -Force
  $installerPath = Join-Path $stageDir ("ZzuliAutoLogin-v" + $version + "-Setup-x64.exe")
  Compile-Exe $installerSource $installerPath $version
  if ($mode -eq "installerfail") {
    [IO.File]::WriteAllText((Join-Path $stageDir "scenario.txt"), "fail", (New-Object Text.UTF8Encoding($false)))
  }

  Copy-Item -LiteralPath $UpdaterExe -Destination (Join-Path $runDir "ZzuliUpdater.exe") -Force
  $log = Join-Path $caseRoot "update.log"
  $lock = Join-Path $caseRoot "update.lock"
  $result = Join-Path $caseRoot "update-result.txt"
  $journal = Join-Path $caseRoot "update.journal"
  $taskName = "ZzuliAutoLoginTest_" + [Guid]::NewGuid().ToString("N").Substring(0, 8)
  $waitPid = 0
  $oldProc = $null
  $updaterProc = $null
  try {
    if ($mode -eq "success") {
      $oldProc = Start-Process -FilePath $mainExe -PassThru
      Start-Sleep -Milliseconds 400
      $waitPid = $oldProc.Id
    }
    $argString = '--installer "' + $installerPath + '" --target-version ' + $version +
      ' --app-dir "' + $appDir + '" --main-exe "' + $mainExe + '" --wait-pid ' + $waitPid +
      ' --log "' + $log + '" --lock "' + $lock + '" --result "' + $result + '" --journal "' + $journal +
      ' --watchdog-task ' + $taskName
    $updaterProc = Start-Process -FilePath (Join-Path $runDir "ZzuliUpdater.exe") -ArgumentList $argString -PassThru
    if ($mode -eq "success") {
      $lockSeen = $false
      for ($i = 0; $i -lt 50; $i++) {
        if (Test-Path -LiteralPath $lock) {
          $lockText = (Get-Content -Raw -LiteralPath $lock).Trim()
          if ($lockText -eq [string]$updaterProc.Id) { $lockSeen = $true; break }
        }
        Start-Sleep -Milliseconds 100
      }
      Require $lockSeen "updater writes active lock with its own PID"
      if ($lockSeen) {
        Require ((Get-Content -Raw -LiteralPath $lock).Trim() -eq [string]$updaterProc.Id) "active lock remains readable during update"
      }
    }
    $exited = $updaterProc.WaitForExit(70000)
    if (-not $exited) { try { $updaterProc.Kill() } catch { }; throw "FAIL: updater timed out ($name)" }
    $code = $updaterProc.ExitCode
    $logText = ""
    if (Test-Path -LiteralPath $log) { $logText = Get-Content -Raw -LiteralPath $log }
    if ($mode -eq "success") {
      Require ($code -eq 0) "updater success exit code"
      Require (-not (Test-Path -LiteralPath $lock)) "updater removes lock on success"
      Require (-not (Test-Path -LiteralPath $journal)) "updater removes journal on success"
      Require (-not (Test-Path -LiteralPath $result)) "updater leaves no failure result on success"
      Require ($logText -match "update completed successfully") "updater logs success"
      $newMainVersion = (Get-Item -LiteralPath $mainExe).VersionInfo.FileVersion
      Require ($newMainVersion -eq "$version.0") "new main version installed"
      Require ((Get-Item -LiteralPath $installedUpdater).VersionInfo.FileVersion -eq "$version.0") "new updater installed"
      if ($oldProc -ne $null) { Require $oldProc.HasExited "stuck old main was terminated" }
      $started = @(Get-TestMainProcesses $mainExe)
      Require ($started.Count -ge 1) "new main is running after update"
      Start-Sleep -Milliseconds 300
      $still = @(Get-TestMainProcesses $mainExe)
      Require ($still.Count -ge 1) "new main stays alive after verification"
    } else {
      Require ($code -eq 1) "updater failure exit code ($name)"
      Require (Test-Path -LiteralPath $result) "updater writes failure result ($name)"
      if (Test-Path -LiteralPath $result) {
        $resultText = Get-Content -Raw -LiteralPath $result
        Require ($resultText -match "更新失败，已恢复旧版本") "failure result describes rollback ($name)"
      }
      Require (-not (Test-Path -LiteralPath $lock)) "updater removes lock on failure ($name)"
      Require (-not (Test-Path -LiteralPath $journal)) "updater removes journal on failure ($name)"
      Require ((Get-Sha256 $mainExe) -eq $oldHash) "old main binary restored ($name)"
      Require ($logText -match "rollback result: restored=True") "updater logs rollback ($name)"
      if ($mode -eq "startupfail") {
        Require ($logText -match "新版本启动后立即退出") "startup failure detected"
      }
      $restarted = @(Get-TestMainProcesses $mainExe)
      Require ($restarted.Count -ge 1) "old main restarted after rollback ($name)"
    }
  } finally {
    if ($updaterProc -ne $null) { try { if (-not $updaterProc.HasExited) { $updaterProc.Kill() } } catch { } }
    Stop-TestMain $mainExe
    if ($mode -eq "success" -and -not (Test-Path -LiteralPath $lock)) { }
    Start-Sleep -Seconds 2
  }
}

try {
  Invoke-UpdaterCase "success" "success"
  Invoke-UpdaterCase "installer-fail" "installerfail"
  Invoke-UpdaterCase "startup-fail" "startupfail"
  Write-Host ("All updater integration tests passed: " + $script:passed + " checks.")
} finally {
  try { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}