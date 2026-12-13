<#
.SYNOPSIS
  Publishes RayTuned as a single self-contained 32-bit (win-x86) .exe.

.DESCRIPTION
  Produces one RayTuned.exe that runs on any Windows PC with no .NET install and no setup — copy it
  anywhere (including a thumb drive) and run it. App data (definitions, SUBUDS, rom-features, logs,
  settings) lives in %AppData%\RayTuned by default, or in a RayTuned folder next to the .exe when the
  app is run portable (see -Portable).

  win-x86 is mandatory: RayTuned talks to the Tactrix OpenPort 2.0 through its 32-bit J2534 DLL.

.PARAMETER Output
  Where to write the published .exe. Defaults to the repo's dist\ folder (what the desktop shortcut runs).

.PARAMETER Portable
  Also drop a 'RayTuned.portable' marker next to the .exe, so that copy keeps its data beside itself
  (thumb-drive style) instead of in %AppData%. Use this for the copy you put on a USB stick, not for
  the desktop build.

.EXAMPLE
  pwsh tools\publish.ps1
  pwsh tools\publish.ps1 -Output D:\RayTuned-USB -Portable
#>
[CmdletBinding()]
param(
    [string]$Output,
    [switch]$Portable
)

$ErrorActionPreference = 'Stop'

# Repo root = the folder above tools\.
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Output) { $Output = Join-Path $repo 'dist' }

$proj = Join-Path $repo 'src\RayTuned.App\RayTuned.App.csproj'

# The .exe is locked while RayTuned is open; stop it first or the overwrite fails.
Get-Process RayTuned -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

# Clear the output folder so no stale/mismatched files remain.
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
New-Item -ItemType Directory -Path $Output | Out-Null

Write-Host "Publishing RayTuned (win-x86, self-contained, single file) -> $Output"
dotnet publish $proj -c Release -r win-x86 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $Output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }

if ($Portable) {
    Set-Content -Path (Join-Path $Output 'RayTuned.portable') -Value '' -Encoding ascii
    Write-Host "Portable marker written: this copy keeps its data next to RayTuned.exe."
}

$exe = Join-Path $Output 'RayTuned.exe'
$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "Done. $exe ($size MB)."
