# Offline smoke tests: Windows x64, built-in .NET Framework compiler.
$ErrorActionPreference = "Stop"
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw "Compiler missing: $csc" }
$versionFile = Join-Path $PSScriptRoot "VERSION"
if (-not (Test-Path -LiteralPath $versionFile)) { throw "VERSION file missing: $versionFile" }
$version = (Get-Content -Raw -LiteralPath $versionFile).Trim()
if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') { throw "Invalid VERSION: '$version' (expected x.y.z)" }
$files = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot "src") -Filter *.cs | ForEach-Object { $_.FullName })
$files += Join-Path $PSScriptRoot "tests\SmokeTests.cs"
$versionSource = Join-Path ([System.IO.Path]::GetTempPath()) ("ZzuliTestVersion-" + [Guid]::NewGuid().ToString("N") + ".cs")
[System.IO.File]::WriteAllText($versionSource, @"
using System.Reflection;
[assembly: AssemblyVersion("$version.0")]
[assembly: AssemblyFileVersion("$version.0")]
[assembly: AssemblyInformationalVersion("$version")]
"@, (New-Object System.Text.UTF8Encoding($false)))
$files += $versionSource
$refs = @("/r:System.dll", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Net.Http.dll", "/r:System.Management.dll", "/r:System.Web.Extensions.dll", "/r:System.Security.dll")
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("ZzuliSmoke-" + [Guid]::NewGuid().ToString("N") + ".exe")
$updDir = Join-Path ([System.IO.Path]::GetTempPath()) ("ZzuliUpdaterBuild-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $updDir -Force | Out-Null
$updTmp = Join-Path $updDir "ZzuliUpdater.exe"
try {
  & $csc /nologo /warn:4 /warnaserror+ /target:exe /platform:x64 /main:ZzuliApp.SmokeTests "/out:$tmp" $refs $files
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $tmp)) { throw "Smoke test compilation failed." }
  $env:ZZULI_EXPECTED_VERSION = $version
  & $tmp
  if ($LASTEXITCODE -ne 0) { throw "Smoke tests failed." }
  $updSources = @((Join-Path $PSScriptRoot "src\UpdaterProgram.cs"), (Join-Path $PSScriptRoot "src\UpdateLock.cs"), $versionSource)
  & $csc /nologo /warn:4 /warnaserror+ /target:winexe /platform:x64 /optimize+ "/out:$updTmp" $refs $updSources
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $updTmp)) { throw "Updater test compilation failed." }
  & (Join-Path $PSScriptRoot "tests\UpdateFlowTests.ps1") -UpdaterExe $updTmp
} finally {
  Remove-Item Env:\ZZULI_EXPECTED_VERSION -ErrorAction SilentlyContinue
  foreach ($p in @($tmp, $versionSource)) { if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force } }
  if (Test-Path -LiteralPath $updDir) { Remove-Item -LiteralPath $updDir -Recurse -Force -ErrorAction SilentlyContinue }
}
