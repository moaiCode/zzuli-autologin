# Offline smoke tests: Windows x64, built-in .NET Framework compiler.
$ErrorActionPreference = "Stop"
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw "Compiler missing: $csc" }
$versionFile = Join-Path $PSScriptRoot "VERSION"
if (-not (Test-Path -LiteralPath $versionFile)) { throw "VERSION file missing: $versionFile" }
$version = (Get-Content -Raw -LiteralPath $versionFile).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid VERSION: '$version' (expected x.y.z)" }
$files = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot "src") -Filter *.cs | ForEach-Object { $_.FullName })
$files += Join-Path $PSScriptRoot "tests\SmokeTests.cs"
$refs = @("/r:System.dll", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Net.Http.dll", "/r:System.Management.dll", "/r:System.Web.Extensions.dll", "/r:System.Security.dll")
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("ZzuliSmoke-" + [Guid]::NewGuid().ToString("N") + ".exe")
try {
  & $csc /nologo /target:exe /platform:x64 /main:ZzuliApp.SmokeTests "/out:$tmp" $refs $files
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $tmp)) { throw "Smoke test compilation failed." }
  & $tmp
  if ($LASTEXITCODE -ne 0) { throw "Smoke tests failed." }
} finally {
  if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
}
