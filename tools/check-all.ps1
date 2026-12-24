# Runs the whole list of offline checks, several at once: those for the processor alone beside those that draw, which go to the graphics card (through card.ps1, as pictures do) if it is open.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\check-all.ps1 [-Only menu,settings,light*] [-Kind cpu|draw|long] [-List]
#        -PluginDll <other build>    -Out <folder>     what each check said lies there, one file each; without it in a folder under the temp folder, which is named at the end
#        -Jobs 4                     so many at once on the processor        -CardJobs 2     so many turns on the card at once, each works through what draws
#        -Limit 30                   minutes: a check that takes longer is ended and has failed
#        -Software                   nothing on the card: what draws does so in software, two at a time (each then takes up to 30 threads)
#        -OneByOne                   one after the other, in this window's order, as if typed one at a time: to hold the verdicts of the two ways against each other
#        -Ground <EarthLike.ground>  for the checks that need a real planet's ground (controls, marks); without it they are left out, and it says so
#
# Each check is a process of its own, started just as by hand, with a temp folder of its own and the build as it was at the beginning (a copy: a new build meanwhile changes nothing).
# The longest go first, so that no long one is left over at the end. Before each start it waits until there is memory for it.
# A check has failed if it hands back anything but 0 or says FAILED in its last lines. The last line here is ALL CHECKS PASSED or CHECKS FAILED with their names.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$Only = "", [string]$Kind = "", [string]$Out = "", [string]$Ground = "",
    [int]$Jobs = 4, [int]$CardJobs = 2, [int]$Limit = 30, [switch]$Software, [switch]$OneByOne, [switch]$List,
    [string]$Worker = ""          # (used by the script itself)
)
$ErrorActionPreference = "Stop"

# name | script | arguments | kind: cpu (nothing drawn), draw, long (nothing drawn, many minutes: only when named in -Only or with -Kind long; prep keeps every other preparation of the game's shaders on this PC waiting) | seconds by itself (measured on 22 December 2026; the order goes by it) | GB of memory it may take
# {out} the check's own folder, {ground} -Ground.
$table = @'
# --- nothing drawn
overrides        | check.ps1                |  | cpu | 67 | 3
hotreload        | hotreload-check.ps1      |  | cpu | 12 | 2
settings         | settings-check.ps1       |  | cpu | 2 | 1
menu             | menu-check.ps1           |  | cpu | 4 | 2
state            | state-check.ps1          |  | cpu | 115 | 2
store            | store-check.ps1          |  | cpu | 97 | 2
pace             | pace-check.ps1           |  | cpu | 54 | 2
sun              | sun-check.ps1            |  | cpu | 180 | 2
planet           | planet-check.ps1         |  | cpu | 17 | 1
notice           | notice-check.ps1         |  | cpu | 1 | 1
frame-test       | frame-test-check.ps1     |  | cpu | 71 | 1
perf-page        | perf-page-check.ps1      |  | cpu | 5 | 1
gametest         | gametest-check.ps1       |  | cpu | 157 | 1
map-plan         | map-plan-check.ps1       |  | cpu | 16 | 1
cloud-drift      | cloud-drift-check.ps1    |  | cpu | 17 | 1
cloud-interval   | cloud-interval-check.ps1 |  | cpu | 3 | 1
rain-sound       | rain-sound-check.ps1     |  | cpu | 2 | 1
snow             | snow-check.ps1           |  | cpu | 3 | 1
sound-guard      | sound-guard-check.ps1    |  | cpu | 3 | 1
window           | window-check.ps1         |  | cpu | 137 | 1
moon             | moon-check.ps1           |  | cpu | 6 | 1
falls-ground     | falls-check.ps1          | -Parts map,ground,flashes | cpu | 270 | 2
falls-order      | falls-check.ps1          | -Parts often,order,mixed,heard,gusts | cpu | 190 | 2
falls-maps       | falls-check.ps1          | -Parts maps | cpu | 5 | 1
falls-shown      | falls-check.ps1          | -Parts shown | cpu | 20 | 1
ground-sums      | ground-check.ps1         | -Sums | cpu | 280 | 2
gpu-memory       | gpu-memory-check.ps1     |  | cpu | 23 | 1
memory-test      | memory-test-check.ps1    |  | cpu | 600 | 2
prep             | prep-check.ps1           | -Quick | long | 200 | 2
controls         | controls-check.ps1       | -Ground {ground} | long | 600 | 2
marks            | marks-check.ps1          | -Ground {ground} | long | 300 | 2
# --- drawn: on the graphics card, or in software
cloud-draw       | cloud-draw-check.ps1     |  | draw | 2 | 1
cloud-opacity    | cloud-opacity-check.ps1  |  | draw | 2 | 1
cloud-sheet      | cloud-sheet-check.ps1    |  | draw | 2 | 1
powder           | powder-check.ps1         |  | draw | 2 | 1
weather-hdr      | weather-hdr-check.ps1    |  | draw | 2 | 1
rain-pixels      | rain-pixels-check.ps1    |  | draw | 2 | 1
bloom-guard      | bloom-guard-check.ps1    |  | draw | 3 | 1
camera-readback  | camera-readback-check.ps1 |  | draw | 2 | 1
perf-trace       | perf-trace-check.ps1     |  | draw | 2 | 1
flash-record     | flash-record-check.ps1   |  | draw | 3 | 1
water-idle       | water-idle-check.ps1     |  | draw | 2 | 1
gputime          | gputime-check.ps1        |  | draw | 1 | 1
horizon          | horizon-check.ps1        |  | draw | 3 | 1
moon-near        | moon-check.ps1           | -What near | draw | 10 | 1
light-record     | light-record-check.ps1   |  | draw | 18 | 2
meets            | meets-check.ps1          |  | draw | 30 | 2
sim              | sim-check.ps1            |  | draw | 30 | 2
falls-drawn      | falls-check.ps1          | -Parts card,pacing,forecast,resize | draw | 60 | 2
falls-rims       | falls-check.ps1          | -Parts rims -SettingsFile tools\cloud-edges-wide.settings.txt | draw | 20 | 2
splash           | splash-check.ps1         | -Out {out} | draw | 57 | 3
ground-drawn     | ground-check.ps1         | -Drawn | draw | 20 | 3
shelter          | shelter-check.ps1        |  | draw | 129 | 3
wet              | wet-check.ps1            |  | draw | 29 | 3
overlay          | overlay-check.ps1        | -NoGame | draw | 109 | 6
conditions       | conditions-check.ps1     | -NoPictures -Out {out} | draw | 28 | 2
light-points     | light-check.ps1          | -What points | draw | 8 | 2
light-swap       | light-check.ps1          | -What swap | draw | 10 | 2
light-moves      | light-check.ps1          | -What moves | draw | 4 | 2
light-same       | light-check.ps1          | -What same | draw | 8 | 2
light-cubes      | light-check.ps1          | -What cubes | draw | 100 | 2
near-far-flight  | near-far-flight-check.ps1 |  | draw | 173 | 4
# Not here, each by hand through card.ps1: light-check -What few and -What lean (about a quarter of an hour each on the card, WS_CARD_SHARE=1);
# light-check -What pace and -What links (they hold real times of the card against each other: the card alone, without WS_CARD_SHARE; links needs WS_LIGHT_WAS_LINKS);
# light-check -What draw (its cost and pictures, long); pack-check and dome-compare (they hold two builds against each other).
light-often      | light-check.ps1          | -What often | draw | 40 | 2
fault            | fault-check.ps1          |  | draw | 136 | 4
'@
$all = @($table -split "`r?`n" | Where-Object { $_.Trim() -and $_ -notmatch '^\s*#' } | ForEach-Object { $p = @($_ -split '\|' | ForEach-Object { $_.Trim() })
    [pscustomobject]@{ Name = $p[0]; Script = $p[1]; Arguments = $p[2]; Kind = $p[3]; Seconds = [double]$p[4]; Memory = [double]$p[5] } })
$kind_ = $Kind
$wanted = @($all | Where-Object { $n = $_.Name; (-not $Only -or @($Only -split ',' | Where-Object { $n -like $_.Trim() }).Count) -and $(if ($kind_) { $_.Kind -eq $kind_ } else { $_.Kind -ne 'long' -or ($Only -split ',' | ForEach-Object { $_.Trim() }) -contains $n }) })

function Get-FreeMemory { try { (Get-CimInstance -Query 'SELECT FreeVirtualMemory FROM Win32_OperatingSystem').FreeVirtualMemory / 1MB } catch { 99 } }

# One check, to its end. What it says goes into <name>.txt; <name>.done holds the exit code, the seconds and where it was drawn.
function Start-One($one, [string]$where) {
    $own = Join-Path $Out $one.Name; $temp = Join-Path $own "temp"
    [IO.Directory]::CreateDirectory($temp) | Out-Null
    $text = Join-Path $Out ($one.Name + ".txt")
    $line = $one.Arguments.Replace("{out}", '"' + $own + '"').Replace("{ground}", '"' + $Ground + '"')
    $line = "-NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $PSScriptRoot $one.Script)`" -PluginDll `"$PluginDll`" $line"
    if ($where -eq 'software') { $line += " -Software" }
    $end = (Get-Date).AddMinutes(30); while ((Get-FreeMemory) -lt $one.Memory + 5 -and (Get-Date) -lt $end) { Start-Sleep -Seconds 4 }
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = "cmd.exe"; $info.UseShellExecute = $false; $info.CreateNoWindow = $true; $info.WorkingDirectory = (Split-Path $PSScriptRoot -Parent)
    $info.Arguments = "/d /s /c `"powershell $line > `"$text`" 2>&1`""
    foreach ($v in "TEMP", "TMP") { $info.EnvironmentVariables[$v] = $temp }
    if ($where -ne 'card') { foreach ($v in "WS_CARD", "WS_CARD_BY") { $info.EnvironmentVariables.Remove($v) } }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($info); $inTime = $p.WaitForExit($Limit * 60000)
    if (-not $inTime) { & taskkill.exe /PID $p.Id /T /F 2>$null | Out-Null; $p.WaitForExit(); Start-Sleep -Milliseconds 300; [IO.File]::AppendAllText($text, "`r`nCHECK FAILED: it was not done after $Limit minutes and was ended`r`n") }
    [IO.File]::WriteAllText((Join-Path $Out ($one.Name + ".done")), ("{0}|{1}|{2}" -f $p.ExitCode, [Math]::Round($clock.Elapsed.TotalSeconds, 1).ToString([Globalization.CultureInfo]::InvariantCulture), $where))
    try { [IO.Directory]::Delete($temp, $true) } catch { }
}
# Takes a check for this worker: whoever makes the file has it.
function Take-One($one) { try { (New-Object IO.FileStream((Join-Path $Out ($one.Name + ".taken")), [IO.FileMode]::CreateNew)).Dispose(); $true } catch { $false } }

if ($Worker) {
    # A worker goes through the list, longest first, and does what nobody else has taken: cpu what does not draw, card and software what does.
    # One on the card gives its turn back after four minutes (the parent asks for a new one), so that a timing somebody else is waiting for gets in.
    $began = Get-Date
    $names = @(Get-Content (Join-Path $Out "wanted.list"))
    foreach ($one in @($all | Where-Object { $names -contains $_.Name -and ($Worker -eq 'cpu') -eq ($_.Kind -ne 'draw') } | Sort-Object Seconds -Descending)) {
        if ($Worker -eq 'card' -and ((Get-Date) - $began).TotalMinutes -gt 4) { break }
        if (Take-One $one) { Start-One $one $Worker }
    }
    exit 0
}

if ($List) { $wanted | Sort-Object Kind, @{ Expression = "Seconds"; Descending = $true } | Format-Table Name, Kind, Seconds, Memory, Script, Arguments -AutoSize | Out-String -Width 200 | Write-Host; exit 0 }
if (-not $Ground) { $without = @($wanted | Where-Object { $_.Arguments -match '\{ground\}' }); if ($without) { Write-Host ("Left out, for they need -Ground <EarthLike.ground>: " + ($without.Name -join ", ")); $wanted = @($wanted | Where-Object { $_.Arguments -notmatch '\{ground\}' }) } }
if ($wanted.Count -eq 0) { Write-Host "CHECKS FAILED: there is none of that name"; exit 1 }
if (-not $Out) { $Out = Join-Path $env:TEMP ("ws-check-all-" + (Get-Date).ToString("yyyyMMdd-HHmmss")) }
$Out = [IO.Directory]::CreateDirectory($Out).FullName
foreach ($one in $all) { foreach ($kind in ".txt", ".done", ".taken") { Remove-Item (Join-Path $Out ($one.Name + $kind)) -ErrorAction SilentlyContinue } }
$copy = Join-Path ([IO.Directory]::CreateDirectory((Join-Path $Out "build")).FullName) "Weather Surfaces.dll"
Copy-Item (Resolve-Path $PluginDll).Path $copy -Force; $PluginDll = $copy
if ($Ground) { $Ground = (Resolve-Path $Ground).Path }
[IO.File]::WriteAllLines((Join-Path $Out "wanted.list"), [string[]]@($wanted.Name))

function Verdict($one) {
    $done = Join-Path $Out ($one.Name + ".done")
    if (-not (Test-Path $done)) { return [pscustomobject]@{ Name = $one.Name; Verdict = "NOT RUN"; Seconds = 0; Where = "" } }
    $d = [IO.File]::ReadAllText($done) -split '\|'
    $last = @(Get-Content (Join-Path $Out ($one.Name + ".txt")) -ErrorAction SilentlyContinue | Where-Object { $_.Trim() } | Select-Object -Last 4)
    [pscustomobject]@{ Name = $one.Name; Verdict = $(if ($d[0] -ne "0" -or ($last -cmatch 'FAILED')) { "FAILED" } else { "passed" }); Seconds = [double]::Parse($d[1], [Globalization.CultureInfo]::InvariantCulture); Where = $(if ($d[2] -eq 'cpu') { "processor" } else { $d[2] }) }
}
$clock = [Diagnostics.Stopwatch]::StartNew()
$told = @{}
function Tell-New { foreach ($one in $wanted) { if (-not $told[$one.Name] -and (Test-Path (Join-Path $Out ($one.Name + ".done")))) { $told[$one.Name] = $true; $v = Verdict $one; Write-Host ("{0,6:0} s  {1,-20} {2}  ({3:0} s, {4})" -f $clock.Elapsed.TotalSeconds, $v.Name, $v.Verdict, $v.Seconds, $v.Where) } } }

$night = @("..\..\..\Weather Surfaces\docs-research", "..\docs-research") | ForEach-Object { Join-Path $PSScriptRoot "$_\tools\night\card.ps1" } | Where-Object { Test-Path $_ } | Select-Object -First 1
$draws = @($wanted | Where-Object { $_.Kind -eq 'draw' })
$held = $env:WS_CARD -eq 'held'
$drawOn = if ($Software -or -not ($night -or $held)) { 'software' } else { 'card' }
if ($OneByOne) {
    foreach ($one in $wanted) { Start-One $one $(if ($one.Kind -ne 'draw') { 'cpu' } elseif ($held -and -not $Software) { 'card' } else { 'software' }); Tell-New }
}
else {
    $me = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -PluginDll `"$PluginDll`" -Out `"$Out`"" + $(if ($Ground) { " -Ground `"$Ground`"" }) + " -Limit $Limit -Worker"
    # (In a file: card.ps1 would take an -Out among the words after it for PowerShell's own -OutVariable.)
    [IO.File]::WriteAllText((Join-Path $Out "turn.ps1"), "& powershell $me card`r`nexit `$LASTEXITCODE`r`n")
    $n = 0; $badTurns = 0
    $left = { param($kind) @($wanted | Where-Object { $_.Kind -eq $kind -and -not (Test-Path (Join-Path $Out ($_.Name + ".taken"))) }).Count }
    function Start-Worker([string]$what) {
        $script:n++
        $info = New-Object Diagnostics.ProcessStartInfo; $info.FileName = "cmd.exe"; $info.UseShellExecute = $false; $info.CreateNoWindow = $true
        $run = "powershell $me $what"
        if ($what -eq 'card' -and -not $held) { $info.EnvironmentVariables["WS_CARD_SHARE"] = "1"; $run = "powershell -NoProfile -ExecutionPolicy Bypass -File `"$((Resolve-Path $night).Path)`" powershell -NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $Out "turn.ps1")`"" }
        $info.Arguments = "/d /s /c `"$run > `"$(Join-Path $Out "worker-$($script:n)-$what.log")`" 2>&1`""
        [pscustomobject]@{ What = $what; Left = (& $left 'draw'); Process = [Diagnostics.Process]::Start($info) }
    }
    $workers = @()
    for ($i = 0; $i -lt [Math]::Min($Jobs, @($wanted | Where-Object { $_.Kind -ne 'draw' }).Count); $i++) { $workers += Start-Worker 'cpu' }
    $lanes = if ($drawOn -eq 'card') { $CardJobs } else { 2 }
    for ($i = 0; $i -lt [Math]::Min($lanes, $draws.Count); $i++) { $workers += Start-Worker $drawOn }
    try {
        while ($workers.Count) {
            Start-Sleep -Milliseconds 700
            Tell-New
            # (All done: one that still waits for a turn on the card is not needed; whoever is just giving a turn back has five seconds for it.)
            if ($told.Count -ge $wanted.Count) { $until = (Get-Date).AddSeconds(5); foreach ($w in $workers) { [void]$w.Process.WaitForExit([Math]::Max(0, [int]($until - (Get-Date)).TotalMilliseconds)) }; break }
            $workers = @(foreach ($w in $workers) {
                if (-not $w.Process.HasExited) { $w; continue }
                if ($w.What -eq 'cpu' -or -not (& $left 'draw')) { continue }
                # (One that ended badly, or with nothing done: three of them and it is drawn in software; three more and it is given up, so that nothing is ever asked for without end.)
                if ($w.Process.ExitCode -ne 0 -or (& $left 'draw') -ge $w.Left) {
                    $badTurns++; Write-Host "(a worker for what draws ended with $($w.Process.ExitCode) and got nothing or not all done, see worker-*.log)"
                    if ($badTurns -ge 6) { continue }
                    if ($drawOn -eq 'card' -and ($w.Process.ExitCode -eq 9 -or $badTurns -ge 3)) { $drawOn = 'software'; $badTurns = 3; Write-Host "(the graphics card is not to be had now: the rest is drawn in software)" }
                }
                Start-Worker $drawOn
            })
        }
    }
    finally { foreach ($w in $workers) { if (-not $w.Process.HasExited) { & taskkill.exe /PID $w.Process.Id /T /F 2>$null | Out-Null } } }      # (stopped by hand: nothing is left running)
}
Tell-New
$results = @($wanted | ForEach-Object { Verdict $_ })
$results | Sort-Object @{ Expression = { $_.Verdict -eq 'passed' } }, @{ Expression = "Seconds"; Descending = $true } | Format-Table Name, Verdict, @{ Label = "Seconds"; Expression = { "{0:0.0}" -f $_.Seconds }; Align = "Right" }, Where -AutoSize | Out-String | Write-Host
Write-Host ("{0} checks in {1:0} s; one after the other they would have taken {2:0} s. What each said: {3}" -f $results.Count, $clock.Elapsed.TotalSeconds, ($results | Measure-Object Seconds -Sum).Sum, $Out)
$bad = @($results | Where-Object { $_.Verdict -ne 'passed' })
if ($bad) { Write-Host ("CHECKS FAILED: " + ($bad.Name -join ", ")) -ForegroundColor Red; exit 1 }
Write-Host "ALL CHECKS PASSED" -ForegroundColor Green
exit 0
