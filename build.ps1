# Windows 10/11 x64, built-in .NET Framework compiler. No package downloads.
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw ".NET Framework compiler not found: $csc" }
$versionFile = Join-Path $here "VERSION"
if (-not (Test-Path -LiteralPath $versionFile)) { throw "VERSION file not found: $versionFile" }
$version = (Get-Content -Raw -LiteralPath $versionFile).Trim()
if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
  throw "Invalid VERSION: '$version' (expected x.y.z)"
}
$asmVersion = "$version.0"
$src = Join-Path $here "src"
$assets = Join-Path $here "assets"
$outExe = Join-Path $here "ZzuliAutoLogin.exe"
$tmpExe = Join-Path $here "ZzuliAutoLogin.building.exe"
$outUpdater = Join-Path $here "ZzuliUpdater.exe"
$tmpUpdater = Join-Path $here "ZzuliUpdater.building.exe"
$versionSource = Join-Path $here ("VersionInfo.g." + [Guid]::NewGuid().ToString("N") + ".cs")
$mainSources = @(Get-ChildItem -LiteralPath $src -Filter *.cs | Where-Object { $_.Name -ne "UpdaterProgram.cs" } | ForEach-Object { $_.FullName })
$updaterSources = @((Join-Path $src "UpdaterProgram.cs"), (Join-Path $src "UpdateLock.cs"))
if (-not (Test-Path -LiteralPath $updaterSources[0])) { throw "Updater source not found: $($updaterSources[0])" }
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
foreach ($p in @($tmpExe, $tmpUpdater)) { if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force } }
[IO.File]::WriteAllText($versionSource, @"
using System.Reflection;
[assembly: AssemblyVersion("$asmVersion")]
[assembly: AssemblyFileVersion("$asmVersion")]
[assembly: AssemblyInformationalVersion("$version")]
"@, (New-Object System.Text.UTF8Encoding($false)))

function Replace-Output([string]$tmp, [string]$out) {
  if (Test-Path -LiteralPath $out) {
    $bak = $out + ".old"
    if (Test-Path -LiteralPath $bak) { Remove-Item -LiteralPath $bak -Force }
    [System.IO.File]::Replace($tmp, $out, $bak, $true)
    if (Test-Path -LiteralPath $bak) { Remove-Item -LiteralPath $bak -Force }
  } else {
    [System.IO.File]::Move($tmp, $out)
  }
}

try {
  $mainSources += $versionSource
  $updaterSources += $versionSource

  & $csc /nologo /warn:4 /warnaserror+ /target:winexe /platform:x64 /optimize+ @iconArgs "/out:$tmpExe" $refs $mainSources
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $tmpExe)) {
    throw "Main compilation failed (exit code $LASTEXITCODE). Existing binaries were not replaced."
  }
  & $csc /nologo /warn:4 /warnaserror+ /target:winexe /platform:x64 /optimize+ @iconArgs "/out:$tmpUpdater" $refs $updaterSources
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $tmpUpdater)) {
    throw "Updater compilation failed (exit code $LASTEXITCODE). Existing binaries were not replaced."
  }

  foreach ($pair in @(@($tmpExe, $outExe, "main"), @($tmpUpdater, $outUpdater, "updater"))) {
    $vi = (Get-Item -LiteralPath $pair[0]).VersionInfo
    if ($vi.FileVersion -ne $asmVersion) {
      throw "Version stamp mismatch for $($pair[2]): expected $asmVersion, got '$($vi.FileVersion)'"
    }
  }

  Replace-Output $tmpExe $outExe
  Replace-Output $tmpUpdater $outUpdater

  Write-Host ("Build OK: " + $outExe + " (v" + $version + ")")
  Get-FileHash -Algorithm SHA256 -LiteralPath $outExe
  Write-Host ("Build OK: " + $outUpdater + " (v" + $version + ")")
  Get-FileHash -Algorithm SHA256 -LiteralPath $outUpdater
} finally {
  foreach ($p in @($tmpExe, $tmpUpdater, $versionSource)) {
    if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force }
  }
}
