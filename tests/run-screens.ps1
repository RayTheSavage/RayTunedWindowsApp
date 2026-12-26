# Runs the real app off screen on the simulator, in independent parts at the same time, and saves a picture of
# every screen. Each part runs from its own copy with its own data folder, so your settings, logs and ROMs aren't touched.
#   tests\run-screens.ps1 -Rom stock.bin -Defs <definitions folder> [-Log pull.csv] [-Out <pictures folder>]
#     [-BrzRom ZA1....bin -BrzDefs <folder>]   also runs an FR-S / BRZ / 86 from opening its ROM to writing a tune
#     [-OldRom LF75300H.bin]   also sets the features up on a 2015-2018 WRX ROM, which has two maps instead of four, and has the note about an ECU nobody has written yet
#     -Parts docs -Scale 1.5 -Out docs\screenshots   retakes the pictures in the documentation, and nothing else
param([Parameter(Mandatory)][string]$Rom, [Parameter(Mandatory)][string]$Defs, [string]$Log, [string]$Out = (Join-Path ([IO.Path]::GetTempPath()) 'raytuned-screens'),
      [string[]]$Parts = @('edit', 'live', 'logs', 'history', 'flash', 'small', 'ai', 'chat', 'beta', 'maps', 'launch', 'rolling', 'gears', 'flex'), [string]$BrzRom, [string]$BrzDefs, [string]$OldRom, [double]$Scale = 1)
if ($BrzRom -and $BrzDefs -and $Parts -notcontains 'brz') { $Parts += 'brz' }
if ($OldRom -and $Parts -notcontains 'old') { $Parts += 'old' }
$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot 'RayTuned.Screens'
dotnet build $proj -c Release -v q --nologo
if ($LASTEXITCODE -ne 0) { exit 1 }
New-Item -ItemType Directory -Force $Out | Out-Null
$work = Join-Path ([IO.Path]::GetTempPath()) "raytuned-screens-run-$PID"
$runs = foreach ($part in $Parts) {
    $dir = Join-Path $work $part
    New-Item -ItemType Directory -Force $dir | Out-Null
    Copy-Item (Join-Path $proj 'bin\Release\net8.0-windows\*') $dir -Recurse -Exclude RayTuned, shots
    $r = if ($part -eq 'brz') { $BrzRom, $BrzDefs } elseif ($part -eq 'old') { $OldRom, $Defs } else { $Rom, $Defs }
    $a = "--part=$part", "`"--rom=$($r[0])`"", "`"--defs=$($r[1])`"", "`"--out=$Out`""
    if ($Scale -ne 1) { $a += "--scale=$($Scale.ToString([cultureinfo]::InvariantCulture))" }
    if ($Log) { $a += "`"--log=$Log`"" }
    if ($part -eq 'small') { $a += '--size=1080x620' }
    if ($part -eq 'docs') { $a += '--size=1320x820' }
    $p = Start-Process (Join-Path $dir 'RayTuned.Screens.exe') -ArgumentList $a -NoNewWindow -PassThru -RedirectStandardOutput "$dir\out.txt" -RedirectStandardError "$dir\err.txt"
    $null = $p.Handle   # keeps the exit code readable after it ends
    [pscustomobject]@{ Part = $part; Process = $p; Dir = $dir }
}
$bad = $false; $end = (Get-Date).AddMinutes(4)
foreach ($r in $runs) {
    if (-not $r.Process.WaitForExit([Math]::Max(1, [int]($end - (Get-Date)).TotalMilliseconds))) { $r.Process.Kill(); $r.Process.WaitForExit(); "FAIL  $($r.Part) didn't finish in 4 minutes"; $bad = $true }
    $text = Get-Content "$($r.Dir)\out.txt"
    $text | Where-Object { $_ -match '^FAIL' }
    Get-Content "$($r.Dir)\err.txt"
    $sum = $text | Where-Object { $_ -match '^\d+ passed' } | Select-Object -Last 1
    if ($r.Process.ExitCode -ne 0 -or -not $sum) { $bad = $true }
    '{0,-6} {1} ({2:0} s)' -f $r.Part, $sum, ($r.Process.ExitTime - $r.Process.StartTime).TotalSeconds
}
Remove-Item $work -Recurse -Force
exit [int]$bad
