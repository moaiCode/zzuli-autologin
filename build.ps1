# Build ZZULI AutoLogin single-file GUI exe (C# .NET Framework, offline)
# ASCII-only script body.
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
Set-Location $here

$cscCandidates = @(
  "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
  "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) { throw "csc.exe not found (.NET Framework 4.x is required)" }

$src = Join-Path $here "src"
$assets = Join-Path $here "assets"
$outExe = Join-Path $here "ZzuliAutoLogin.exe"

# The icon is stored as base64 text in git; decode it to app.ico on first build.
$ico = Join-Path $assets "app.ico"
$icoB64 = Join-Path $assets "app.ico.b64"
if (-not (Test-Path $ico) -and (Test-Path $icoB64)) {
  $b64 = (Get-Content -Raw -LiteralPath $icoB64) -replace "\s", ""
  [IO.File]::WriteAllBytes($ico, [Convert]::FromBase64String($b64))
}

$cs = Get-ChildItem $src -Filter *.cs | ForEach-Object { $_.FullName }

$refs = @(
  "/r:System.dll",
  "/r:System.Windows.Forms.dll",
  "/r:System.Drawing.dll",
  "/r:System.Net.Http.dll",
  "/r:System.Management.dll",
  "/r:System.Web.Extensions.dll"
)

$common = @("/nologo", "/target:winexe", "/platform:x64", "/codepage:65001", "/out:$outExe") + $refs

if (Test-Path $ico) {
  & $csc @common ("/win32icon:" + $ico) ("/resource:" + $ico + ",ZzuliApp.app.ico") $cs
} else {
  & $csc @common $cs
}

if ($LASTEXITCODE -eq 0 -and (Test-Path $outExe)) {
  Write-Host ("Build OK: " + $outExe)
} else {
  throw "build failed"
}