# Builds the checks, then runs their independent groups at the same time. Exits 1 if anything failed.
$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot 'RayTuned.Check'
dotnet build $proj -c Release -v q --nologo
if ($LASTEXITCODE -ne 0) { exit 1 }
$dll = Join-Path $proj 'bin\Release\net8.0\RayTuned.Check.dll'
$out = Join-Path ([IO.Path]::GetTempPath()) "raytuned-checks-$PID"
New-Item -ItemType Directory -Force $out | Out-Null
$runs = foreach ($part in 'flash', 'flash2', 'brz', 'brz2', 'cars', 'cars15', 'cars40', 'files', 'defs', 'roms', 'maps', 'others', 'others2', 'others3', 'others4', 'light', 'pops', 'cvt', 'na', 'logging', 'features', 'ai', 'rest') {
    $p = Start-Process dotnet -ArgumentList "`"$dll`"", '--part', $part -NoNewWindow -PassThru -RedirectStandardOutput "$out\$part.txt" -RedirectStandardError "$out\$part.err"
    $null = $p.Handle   # keeps the exit code readable after it ends
    [pscustomobject]@{ Part = $part; Process = $p }
}
$bad = $false; $total = 0
foreach ($r in $runs) {
    $r.Process.WaitForExit()
    $text = Get-Content "$out\$($r.Part).txt"
    $text | Where-Object { $_ -match '^(FAIL|SKIP)' }
    Get-Content "$out\$($r.Part).err"
    $sum = $text | Where-Object { $_ -match '^(\d+) passed, (\d+) failed' } | Select-Object -Last 1
    if ($sum -match '^(\d+) passed') { $total += [int]$Matches[1] }
    if ($r.Process.ExitCode -ne 0 -or -not $sum) { $bad = $true }
    '{0,-8} {1} ({2:0} s)' -f $r.Part, $sum, ($r.Process.ExitTime - $r.Process.StartTime).TotalSeconds
}
Remove-Item $out -Recurse -Force
"$total passed$(if ($bad) { ', WITH FAILURES' })"
exit [int]$bad
