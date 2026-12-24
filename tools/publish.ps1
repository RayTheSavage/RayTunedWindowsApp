<#
.SYNOPSIS
  Publishes RayTuned as one self-contained 32-bit (win-x86) RayTuned.exe.

.DESCRIPTION
  The .exe runs on any 64- or 32-bit Windows 10/11 PC with nothing to install. Its data (definitions, logs, backups,
  settings) lives in %AppData%\RayTuned, or in a RayTuned folder beside the .exe when it's portable.

  win-x86 is mandatory: RayTuned talks to the Tactrix OpenPort 2.0 through its 32-bit J2534 DLL.

  Only RayTuned.exe is replaced. Anything else in the output folder, such as a portable copy's logs and backups, is left
  alone. The .exe it replaces is kept as RayTuned.previous.exe.

.PARAMETER Output
  Where RayTuned.exe goes. Defaults to the repo's dist\ folder (what the desktop shortcut runs).

.PARAMETER Portable
  Also puts a RayTuned.portable marker beside the .exe, so that copy keeps its data beside itself. For a thumb drive, not
  for the desktop build.

.PARAMETER Zip
  Also makes RayTuned-<version>-portable.zip in the output folder, ready to hand out.

.EXAMPLE
  tools\publish.ps1
  tools\publish.ps1 -Output D:\RayTuned -Portable
  tools\publish.ps1 -Zip
#>
[CmdletBinding()]
param([string]$Output, [switch]$Portable, [switch]$Zip)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Output) { $Output = Join-Path $repo 'dist' }
$proj = Join-Path $repo 'src\RayTuned.App\RayTuned.App.csproj'
$exe = Join-Path $Output 'RayTuned.exe'

# Never stop a running copy: it may hold an unsaved tune or be writing to an ECU.
$running = Get-Process RayTuned -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
if ($running) { throw "RayTuned is open from $Output. Save your work, close it, and run this again. If no window is open, an AI app such as Antigravity is using it: close that too." }

$build = Join-Path ([IO.Path]::GetTempPath()) "raytuned-publish-$PID"
try {
    Write-Host "Publishing RayTuned (win-x86, self-contained, one file)"
    dotnet publish $proj -c Release -r win-x86 --self-contained true -v q --nologo `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $build
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }
    $new = Join-Path $build 'RayTuned.exe'

    New-Item -ItemType Directory -Force $Output | Out-Null
    if (Test-Path $exe) { Copy-Item $exe (Join-Path $Output 'RayTuned.previous.exe') -Force }
    Copy-Item $new $exe -Force
    if ($Portable) { Set-Content (Join-Path $Output 'RayTuned.portable') '' -Encoding ascii }

    if ($Zip) {
        $version = (Get-Item $new).VersionInfo.ProductVersion -replace '\+.*', ''
        $pack = Join-Path $build 'zip\RayTuned'
        New-Item -ItemType Directory -Force $pack | Out-Null
        Copy-Item $new, (Join-Path $repo 'LICENSE'), (Join-Path $repo 'THIRD-PARTY-NOTICES.txt') $pack
        Set-Content (Join-Path $pack 'RayTuned.portable') '' -Encoding ascii
        (Get-Content (Join-Path $PSScriptRoot 'Read me first.txt') -Raw).Replace('{version}', $version) | Set-Content (Join-Path $pack 'Read me first.txt') -Encoding ascii -NoNewline
        $file = Join-Path $Output "RayTuned-$version-portable.zip"
        Compress-Archive $pack $file -Force
        Write-Host "Made $file"
    }
    Write-Host ("Done. {0} ({1:0.0} MB)" -f $exe, ((Get-Item $exe).Length / 1MB))
}
finally { if (Test-Path $build) { Remove-Item $build -Recurse -Force } }
