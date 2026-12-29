# Builds the per-user Inno Setup installer from already-built ZzuliAutoLogin.exe
# and ZzuliUpdater.exe, verifies its embedded version, and writes SHA256SUMS.txt.
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$versionFile = Join-Path $here "VERSION"
if (-not (Test-Path -LiteralPath $versionFile)) { throw "VERSION file missing: $versionFile" }
$version = (Get-Content -Raw -LiteralPath $versionFile).Trim()
if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
  throw "Invalid VERSION: '$version' (expected x.y.z)"
}
foreach ($name in @("ZzuliAutoLogin.exe", "ZzuliUpdater.exe", "README.md")) {
  $p = Join-Path $here $name
  if (-not (Test-Path -LiteralPath $p)) { throw "Required build input missing: $p (run build.ps1 first)" }
}
$iscc = $env:ISCC_PATH
if ([string]::IsNullOrWhiteSpace($iscc)) {
  $candidates = @(
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
  )
  foreach ($c in $candidates) {
    if ($c -and (Test-Path -LiteralPath $c)) { $iscc = $c; break }
  }
}
if ([string]::IsNullOrWhiteSpace($iscc) -or -not (Test-Path -LiteralPath $iscc)) {
  throw "ISCC.exe not found. Install Inno Setup 6 or set ISCC_PATH."
}
$dist = Join-Path $here "dist"
if (-not (Test-Path -LiteralPath $dist)) { New-Item -ItemType Directory -Path $dist -Force | Out-Null }
$setup = Join-Path $dist "ZzuliAutoLogin-v$version-Setup-x64.exe"
$sumFile = Join-Path $dist "SHA256SUMS.txt"
foreach ($p in @($setup, $sumFile)) { if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force } }
$iss = Join-Path $here "installer\setup.iss"
& $iscc "/DAppVersion=$version" $iss
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $setup)) {
  throw "Inno Setup compilation failed (exit code $LASTEXITCODE)."
}
$vi = (Get-Item -LiteralPath $setup).VersionInfo
$fileVersion = "$($vi.FileVersion)".Trim()
$productVersion = "$($vi.ProductVersion)".Trim()
$stampPattern = '^' + [regex]::Escape($version) + '(\.0)?$'
if ($fileVersion -notmatch $stampPattern) {
  throw "Setup FileVersion '$fileVersion' does not match $version"
}
if ($productVersion -and ($productVersion -notmatch $stampPattern)) {
  throw "Setup ProductVersion '$productVersion' does not match $version"
}
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash
[IO.File]::WriteAllText($sumFile, "$hash  " + (Split-Path -Leaf $setup) + "`r`n", (New-Object Text.ASCIIEncoding))
Write-Host "Installer OK: $setup"
Write-Host "Version: $fileVersion / $productVersion"
Write-Host "SHA256: $hash"