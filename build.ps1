# Windows 10/11 x64, built-in .NET Framework compiler. No package downloads.
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw ".NET Framework compiler not found: $csc" }
$src = Join-Path $here "src"
$assets = Join-Path $here "assets"
$outExe = Join-Path $here "ZzuliAutoLogin.exe"
$tmpExe = Join-Path $here "ZzuliAutoLogin.building.exe"
$cs = @(Get-ChildItem -LiteralPath $src -Filter *.cs | ForEach-Object { $_.FullName })
$refs = @("/r:System.dll", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll",
          "/r:System.Net.Http.dll", "/r:System.Management.dll", "/r:System.Web.Extensions.dll",
          "/r:System.Security.dll")
$ico = Join-Path $assets "app.ico"
$icoB64 = Join-Path $assets "app.ico.b64"
if (-not (Test-Path -LiteralPath $ico) -and (Test-Path -LiteralPath $icoB64)) {
  $b64 = (Get-Content -Raw -LiteralPath $icoB64) -replace "\s", ""
  [IO.File]::WriteAllBytes($ico, [Convert]::FromBase64String($b64))
}
if (-not (Test-Path -LiteralPath $ico)) { throw "app icon not found: $ico" }
$iconArgs = @("/codepage:65001", "/win32icon:$ico", "/resource:$ico,ZzuliApp.app.ico")
if (Test-Path -LiteralPath $tmpExe) { Remove-Item -LiteralPath $tmpExe -Force }
try {
  & $csc /nologo /target:winexe /platform:x64 /optimize+ @iconArgs "/out:$tmpExe" $refs $cs
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $tmpExe)) { throw "Compilation failed (exit code $LASTEXITCODE). Old exe was not replaced." }
  if (Test-Path -LiteralPath $outExe) {
    $bakExe = $outExe + ".old"
    if (Test-Path -LiteralPath $bakExe) { Remove-Item -LiteralPath $bakExe -Force }
    [System.IO.File]::Replace($tmpExe, $outExe, $bakExe, $true)
    if (Test-Path -LiteralPath $bakExe) { Remove-Item -LiteralPath $bakExe -Force }
  } else {
    [System.IO.File]::Move($tmpExe, $outExe)
  }
  Write-Host ("Build OK: " + $outExe)
  Get-FileHash -Algorithm SHA256 -LiteralPath $outExe
} finally {
  if (Test-Path -LiteralPath $tmpExe) { Remove-Item -LiteralPath $tmpExe -Force }
}
