# Offline check of the second part of the test in the game (FrameTest.cs, FrameSums.cs, FrameLimits.cs), of the recorder's rows and of tools\perf-report.js.
# Needs no game and no graphics card: nothing here draws. Needs Node.js for the made-up recordings (tools\frame-test-flight.js).
# (The test itself, from its first second to its report, is run by tools\one-test-check.ps1.)
#
#   1. The schedule: full and trial holds in turn, each trial twice, the second time in the opposite order, and never longer than there is time for,
#      dry and in rain, with and without rows of the PERFORMANCE page.
#   2. The sums: made-up tests whose answer is known, worked out by the build (FrameSums) and by tools\perf-report.js. The two
#      must agree to the last figure, find the savings put in, and call nothing a saving that is within its noise. Each part is
#      judged by the card's time where it works: small parts are still found when the whole frame sways from hold to hold, and
#      at a frame cap. Less work for the drawing thread is found beside it.
#   3. What limits a frame: the game's methods the hooks go on are there, and the two clock reads round Present come out as a row.
#   4. What a row costs the thread that makes it, for PERFORMANCE.md.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\frame-test-check.ps1
# The last line is FRAME TEST CHECK PASSED or an error.
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll")
)
$ErrorActionPreference = 'Stop'
foreach ($name in 'SharpDX','SharpDX.DXGI','SharpDX.Direct3D11','VRage.Math','VRage.Library','VRage','VRage.Render','0Harmony') {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]'Public,NonPublic,Static'
$own = [Reflection.BindingFlags]'Public,NonPublic,Instance'
$trace = $plugin.GetType('WeatherSurfaces.PerfTrace')
$test = $plugin.GetType('WeatherSurfaces.FrameTest')
$sums = $plugin.GetType('WeatherSurfaces.FrameSums')
$limits = $plugin.GetType('WeatherSurfaces.FrameLimits')
$perf = $plugin.GetType('WeatherSurfaces.Perf')
$tick = [Diagnostics.Stopwatch]::Frequency
$dir = Join-Path $env:TEMP ("ws-frame-check-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$node = (Get-Command node -ErrorAction Stop).Source
$maker = Join-Path $PSScriptRoot 'frame-test-flight.js'
$report = Join-Path $PSScriptRoot 'perf-report.js'

function Fail([string]$why) { throw "FRAME TEST CHECK FAILED: $why" }
function Must($ok, [string]$why) { if (-not $ok) { Fail $why } }
function Run($type, [string]$name, [object[]]$with = @()) { $type.GetMethod($name, $all).Invoke($null, $with) }
function Read-Static($type, [string]$name) { $type.GetField($name, $all).GetValue($null) }
function Read-Own($thing, [string]$name) { $thing.GetType().GetField($name, $own).GetValue($thing) }
function Skipped { [int](Read-Static $test '_skip') }
function On { [bool]$trace.GetProperty('On', $all).GetValue($null) }
function Timing { [bool](Read-Static $perf 'Enabled') }
function Near([double]$a, [double]$b, [double]$within = 1e-6) { ([double]::IsNaN($a) -and [double]::IsNaN($b)) -or [Math]::Abs($a - $b) -le $within }
function Close-Enough($mine, $theirs) { if ($null -eq $theirs) { [double]::IsNaN([double]$mine) } else { Near ([double]$mine) ([double]$theirs) 1e-6 } }

function All-Back([string]$after) {
    Must (-not (On)) "after $after a recording still runs"
    Must ((Skipped) -eq 0) "after $after something is still left out"
    Must (-not (Timing)) "after $after the timers are still on"
}

# ---- 1. the schedule ------------------------------------------------------------------------------------------------
$holdMs = $test.GetField('HoldMs', $all).GetRawConstantValue()
$firstMs = $test.GetField('FirstMs', $all).GetRawConstantValue()
$lastMs = $test.GetField('LastMs', $all).GetRawConstantValue()
$most = [double]$test.GetField('MostMs', $all).GetRawConstantValue()
$everything = [int]$test.GetField('Everything', $all).GetRawConstantValue()
$find = $test.GetNestedType('Course', $all).GetMethod('At', $own)
$page = $plugin.GetType('WeatherSurfaces.PerfPage')
$page.GetField('_folder', $all).SetValue($null, [string]$dir)
$rows = $page.GetMethod('Trials', $all).Invoke($null, @())       # (straight: PowerShell takes a list apart when a function hands it back)
$none = [Activator]::CreateInstance($rows.GetType())
$courses = [ordered]@{ 'all of ours' = (Read-Static $test 'Frame') }
foreach ($wet in $false, $true) {
    $courses["what a test takes, $(if ($wet) { 'in rain' } else { 'dry' })"] = $test.GetMethod('For', $all).Invoke($null, [object[]]@($rows, $wet, $wet, $most))
    $courses["no rows, $(if ($wet) { 'in rain' } else { 'dry' })"] = $test.GetMethod('For', $all).Invoke($null, [object[]]@($none, $wet, $wet, $most))
}
foreach ($which in $courses.Keys) {
    $course = $courses[$which]
    $trials = Read-Own $course 'Trials'; $holds = Read-Own $course 'Holds'; $duration = [double](Read-Own $course 'DurationMs')
    $count = $trials.Length - 1
    Must ($holds.Length -eq 4 * $count + 1) "${which}: $($holds.Length) holds for $count trials"
    if ($which -ne 'all of ours') { Must ($duration -le $most) "${which}: it lasts $duration ms, over $most" }
    $at = 0.0; $before = 0; $seen = New-Object 'int[]' ($count + 1)
    for ($n = 0; $n -lt $holds.Length; $n++) {
        $hold = $holds[$n]
        $mode = [int](Read-Own $hold 'Mode'); $start = [double](Read-Own $hold 'Start'); $length = [double](Read-Own $hold 'Length'); $first = [double](Read-Own $hold 'First')
        $expected = if ($n % 2 -eq 0) { 0 } elseif ($n -lt 2 * $count) { ($n + 1) / 2 } else { 2 * $count - [Math]::Floor($n / 2) }
        $more = [int](Read-Own $trials[$before] 'CatchUpMs')
        Must ($mode -eq $expected) "${which}: hold $n is trial $mode, not $expected"
        Must ($start -eq $at -and $length -eq $holdMs + $more -and $first -eq $firstMs + $more) "${which}: hold $n does not begin where the one before it ends, or does not allow for the catch-up of the trial before it"
        Must ($length - $first - $lastMs -ge 600) "${which}: hold $n keeps under 600 ms"
        foreach ($offset in 0.0, ($length - 0.001)) { Must ([int]$find.Invoke($course, @([double]($start + $offset))) -eq $n) "${which}: At does not find hold $n" }
        $seen[$mode]++
        $at += $length
        $before = $mode
    }
    for ($mode = 1; $mode -le $count; $mode++) { Must ($seen[$mode] -eq 2) "${which}: trial $mode is held $($seen[$mode]) times, not twice" }
    foreach ($outside in -1.0, $at, ($at + 5000.0), [double]::NaN) { Must ([int]$find.Invoke($course, @([double]$outside)) -eq -1) "${which}: At finds a hold at $outside" }
    $names = @{}
    for ($mode = 1; $mode -le $count; $mode++) {
        $trial = $trials[$mode]
        $skip = [int](Read-Own $trial 'Skip'); $held = [int](Read-Own $trial 'Held'); $card = [int](Read-Own $trial 'Card'); $name = [string](Read-Own $trial 'Name')
        Must (($skip -ne 0) -ne ($held -ne 0) -and ($skip -band $everything) -eq $skip) "${which}: $name leaves out nothing, or both a part of ours and a row's quality"
        Must ($card -gt 0 -and $card -lt 2048 -and [bool](Read-Own $trial 'Whole') -eq ($mode -eq $count)) "${which}: $name has no part of the frame to be judged by, or is judged by the whole frame when it is not the last"
        Must (-not $names[$name]) "${which}: $name is there twice"; $names[$name] = $true
        if ($which -match 'dry') { Must ($name -notmatch 'rain|glass drops') "${which}: $name is looked at with nothing falling" }
    }
    Must ([int](Read-Own $trials[$count] 'Skip') -eq $everything) "${which}: the last trial is not everything"
    Write-Host "1. Schedule, ${which}: $count trials ($(@($trials | Where-Object { Read-Own $_ 'Key' }).Count) rows of the page) in $($holds.Length) holds, $([Math]::Round($duration / 1000, 2)) s"
}

# ---- 2. the sums --------------------------------------------------------------------------------------------------------
# (The made-up tests have fourteen trials, those the old `/ws perf frame` had: more of a kind than one course has now. The sums go by the course they are given.)
$kindOf = $plugin.GetType('WeatherSurfaces.FrameTest+Trial')
$made = & $node -e "const m=require(process.argv[1]),r=require(process.argv[2]);console.log(JSON.stringify(m.trialList.map(([name,more])=>({name,more,card:r.cardParts.get(name).reduce((a,k)=>a|1<<k,0),whole:r.wholeTrials.has(name)}))))" $maker $report | ConvertFrom-Json
$list = [Array]::CreateInstance($kindOf, $made.Count + 1)
$ctor = $kindOf.GetConstructors($own)[0]
$list.SetValue($ctor.Invoke([object[]]@('full', 0, 0, 0, '', $false, 0, $null)), 0)
for ($n = 0; $n -lt $made.Count; $n++) { $list.SetValue($ctor.Invoke([object[]]@([string]$made[$n].name, 1, [int]$made[$n].more, [int]$made[$n].card, '', [bool]$made[$n].whole, 0, $null)), $n + 1) }
$count = $made.Count
$arguments = New-Object 'object[]' 1; $arguments[0] = $list
$course = $test.GetNestedType('Course', $all).GetConstructors($own)[0].Invoke($arguments)
$plan = @(Read-Own $course 'Holds' | ForEach-Object { [pscustomobject]@{ start = [double](Read-Own $_ 'Start'); length = [double](Read-Own $_ 'Length'); first = [double](Read-Own $_ 'First'); mode = [int](Read-Own $_ 'Mode'); name = [string](Read-Own $list.GetValue([int](Read-Own $_ 'Mode')) 'Name') } })
$planFile = Join-Path $dir 'plan.json'
[IO.File]::WriteAllText($planFile, ($plan | ConvertTo-Json -Compress))
$truth = (& $node -e "console.log(JSON.stringify(require(process.argv[1]).truth))" $maker | ConvertFrom-Json)
$verdicts = @{ Saves = 'saves'; None = 'none'; Slower = 'slower'; Invalid = 'invalid' }
$cases = @(@('plain', 1), @('plain', 11), @('nothing', 2), @('turned', 2), @('rain', 3), @('refused', 4), @('early', 5), @('cap', 6), @('busy', 7), @('sway', 9), @('idle', 10), @('driver', 12), @('driver all', 13), @('pause', 14), @('beat', 15))
$results = @{}
foreach ($case in $cases) {
    $kind = $case[0]; $seed = $case[1]
    $file = Join-Path $dir "test-$kind-$seed.tsv"
    & $node $maker test $kind $seed $file $planFile
    Must ($LASTEXITCODE -eq 0) "the made-up test $kind could not be written"
    $mine = Run $sums 'FromFile' @([string]$file, $course)
    $json = & $node -e "const r=require(process.argv[1]);const f=require('node:fs');const lines=f.readFileSync(process.argv[2],'utf8').split(/\r?\n/).filter(x=>x);r.analyse(async v=>lines.forEach(v)).then(x=>console.log(JSON.stringify(x.frameTest,(k,v)=>typeof v==='number'&&!Number.isFinite(v)?null:v)))" $report $file
    $js = $json | ConvertFrom-Json
    $rows = Read-Own $mine 'Rows'
    $ledger = Read-Own $mine 'Ledger'
    foreach ($pair in @(@('FullMs', 'fullMs'), @('Null', 'noise'), @('DrawNull', 'drawNoise'), @('Paced', 'paced'), @('Draw', 'draw'), @('Waits', 'waits'), @('Between', 'between'), @('WaitShare', 'waitShare'), @('GameBusy', 'gameBusy'), @('GameEvery', 'gameEvery'), @('Pauses', 'pauses'))) {
        $a = Read-Own $mine $pair[0]; $b = $js.($pair[1])
        Must (Close-Enough $a $b) "$kind`: the build has $($pair[0]) $a, the report $b"
    }
    Must ((Read-Own $mine 'Holds') -eq $js.holds -and (Read-Own $mine 'Hitches') -eq $js.hitches -and (Read-Own $mine 'FullFrames') -eq $js.fullFrames) "$kind`: holds, hitches or frames counted otherwise"
    Must ((Read-Own $mine 'LongKept') -eq $js.longKept) "$kind`: $(Read-Own $mine 'LongKept') long frames kept, the report $($js.longKept)"
    Must ([string](Read-Own $mine 'Limit') -eq $js.limit) "$kind`: the build says '$(Read-Own $mine 'Limit')', the report '$($js.limit)'"
    for ($k = 0; $k -lt $ledger.Length; $k++) { Must (Close-Enough $ledger[$k] $js.ledger[$k]) "$kind`: part $k of the ledger differs" }
    Must ($rows.Count -eq $js.rows.Count) "$kind`: another number of trials"
    for ($n = 0; $n -lt $rows.Count; $n++) {
        $row = $rows[$n]; $other = $js.rows[$n]
        foreach ($pair in @(@('Saved', 'saved'), @('First', 'first'), @('Second', 'second'), @('Noise', 'noise'), @('Ms', 'ms'), @('Waits', 'waits'), @('Card', 'card'), @('CardNoise', 'cardNoise'),
                @('Frame', 'frame'), @('FrameNoise', 'frameNoise'), @('Draw', 'draw'), @('DrawNoise', 'drawNoise'))) {
            $a = Read-Own $row $pair[0]; $b = $other.($pair[1])
            Must (Close-Enough $a $b) "$kind, $($row.Name): $($pair[0]) is $a in the build and $b in the report"
        }
        Must ($verdicts[[string]$row.Says] -eq $other.says -and $row.Good -eq $other.good -and $row.OnCard -eq $other.onCard) "$kind, $($row.Name): the build says $($row.Says), the report $($other.says)"
        Must ([string]$row.HeldBy -eq [string]$other.heldBy -and (-not $row.HeldBy -or ((Close-Enough $row.Idle $other.idle) -and (Close-Enough $row.Reach $other.reach)))) "$kind, $($row.Name): held by '$($row.HeldBy)' in the build and '$($other.heldBy)' in the report, or another idle time"
        Must ($other.says -ne 'invalid' -or [string]$row.Why -eq [string]$other.why) "$kind, $($row.Name): '$($row.Why)' against '$($other.why)'"
        for ($k = 0; $k -lt $ledger.Length; $k++) { Must (Close-Enough $row.Parts[$k] $other.parts[$k]) "$kind, $($row.Name): part $k differs" }
        # Never a difference within its noise called one, never one beyond it left unsaid.
        if ([string]$row.Says -eq 'None') { Must ([Math]::Abs($row.Saved) -le $row.Noise) "$kind, $($row.Name): no clear difference, yet beyond its noise" }
        if ([string]$row.Says -eq 'Saves') { Must ($row.Saved -gt $row.Noise) "$kind, $($row.Name): a saving within its noise" }
        if ([string]$row.Says -eq 'Slower') { Must (-$row.Saved -gt $row.Noise) "$kind, $($row.Name): slower within its noise" }
    }
    $results["$kind-$seed"] = $mine
}
# Against the truth put in.
foreach ($key in 'plain-1', 'plain-11') {
    $mine = $results[$key]
    $rows = Read-Own $mine 'Rows'
    Must (Near (Read-Own $mine 'FullMs') 20.1 0.15) "$key`: the full picture takes $(Read-Own $mine 'FullMs') ms, not 20.1"
    $sum = 0.0; foreach ($x in (Read-Own $mine 'Ledger')) { $sum += $x }
    Must (Near $sum (Read-Own $mine 'FullMs') 0.02) "$key`: the ledger comes to $sum, the frame to $(Read-Own $mine 'FullMs')"
    Must ([string](Read-Own $mine 'Limit') -eq 'the card') "$key`: held up by '$(Read-Own $mine 'Limit')'"
    foreach ($row in $rows) {
        $putIn = [double]$truth[$row.Mode][0]
        Must (Near $row.Saved $putIn 0.45) "$key, $($row.Name): $($row.Saved) saved, $putIn put in"
        if ($putIn -ge 0.5) { Must ([string]$row.Says -eq 'Saves') "$key, $($row.Name): a saving of $putIn is not said" }
        if ([Math]::Abs($putIn) -le 0.05) { Must ([string]$row.Says -eq 'None') "$key, $($row.Name): $putIn is called a difference" }
        if ($putIn -le -0.5) { Must ([string]$row.Says -eq 'Slower') "$key, $($row.Name): slower by $(-$putIn) is not said" }
        Must ($row.OnCard -eq ($row.Mode -ne $count)) "$key, $($row.Name): judged by the wrong one of the card's parts and the whole frame"
        Must (Near $row.Frame $putIn 0.45) "$key, $($row.Name): the whole frame fell by $($row.Frame), $putIn put in"
        if ($row.OnCard) { Must ($row.Noise -lt $row.FrameNoise) "$key, $($row.Name): the card's parts are to be steadier than the whole frame ($($row.Noise) against $($row.FrameNoise))" }
    }
    Must ((Near $rows[12].Draw 1.3 0.15) -and $rows[12].Draw -gt $rows[12].DrawNoise -and (Near $rows[7].Draw 0 0.15) -and [Math]::Abs($rows[7].Draw) -le $rows[7].DrawNoise) "$key`: glass drops are to take 1.3 ms off the drawing thread ($($rows[12].Draw) +/- $($rows[12].DrawNoise)) and cloud drawing nothing ($($rows[7].Draw) +/- $($rows[7].DrawNoise))"
    Must ((Near $rows[7].Parts[9] 4.3 0.3) -and (Near $rows[5].Parts[7] 1.6 0.3)) "$key`: the saving is not found in the part of the frame it came out of"
}
$mine = $results['plain-1']
# Long frames that come again and again are no hitches: they stay in the mean, 14 / 8 = 1.75 ms of it.
$beat = $results['beat-15']
Must ((Read-Own $beat 'LongKept') -gt 150 -and (Near (Read-Own $beat 'FullMs') 21.85 0.2) -and [Math]::Abs((Read-Own $beat 'AllMs') - (Read-Own $beat 'FullMs')) -lt 0.4) "beat: $(Read-Own $beat 'LongKept') long frames kept, $(Read-Own $beat 'FullMs') ms"
# The frame's time swaying by 0.7 ms from hold to hold, as real recordings do: small parts are lost in the whole frame and found on the card.
$rows = Read-Own $results['sway-9'] 'Rows'
foreach ($n in 2, 3, 4, 5, 9, 11) {
    Must ([string]$rows[$n].Says -eq 'Saves' -and $rows[$n].OnCard -and (Near $rows[$n].Saved ([double]$truth[$rows[$n].Mode][0]) 0.2) -and $rows[$n].Noise -lt 0.3) "sway, $($rows[$n].Name): $($rows[$n].Saved) +/- $($rows[$n].Noise) on the card, $($truth[$rows[$n].Mode][0]) put in"
}
Must ((Read-Own $results['sway-9'] 'Null') -gt 0.8 -and @($rows | Where-Object { $_.OnCard -and [Math]::Abs($_.Frame) -le $_.FrameNoise }).Count -ge 6) 'sway: the whole frame was to lose most parts in its noise'
# Held to the frame cap with the card not the limit: what the card saves is said as that, and nothing is said to cost nothing because the frame did not move.
$idle = $results['idle-10']
$rows = Read-Own $idle 'Rows'
Must ([string](Read-Own $idle 'Limit') -eq "the game's frame cap of 60" -and [string]$rows[7].Says -eq 'Saves' -and (Near $rows[7].Saved 4.3 0.2) -and [Math]::Abs($rows[7].Frame) -le $rows[7].FrameNoise) "idle: cloud drawing is to save 4.3 ms on the card and nothing of the frame: $($rows[7].Saved), $($rows[7].Frame)"

# The graphics driver holds every frame to 13 ms, of which the game knows nothing (the owner's 117 FPS): with everything off the card stands idle at the end of the frame,
# and the drawing thread in Present as if it waited for the card. The cap is not to be given out as what everything of ours costs.
$driver = $results['driver-12']
$rows = Read-Own $driver 'Rows'
$all14 = $rows[13]
Must ([string](Read-Own $driver 'Limit') -eq 'the card' -and (Near $all14.Saved 9.0 0.45) -and (Near $all14.Frame 7.0 0.45) -and (Near $all14.Idle 1.9 0.4) -and (Near $all14.Reach 11.1 0.4) -and $all14.HeldBy -match '^a frame cap outside the game \(the graphics driver''s\), at about 7[5-9] FPS$') "driver: everything of ours is to save 9.0 with 1.9 of it idle time: $($all14.Saved), $($all14.Frame), $($all14.Idle), held by '$($all14.HeldBy)'"
Must (@($rows | Where-Object { $_.HeldBy }).Count -eq 1 -and @($results.Keys | Where-Object { $_ -notmatch '^driver' -and @((Read-Own $results[$_] 'Rows') | Where-Object { $_.HeldBy }).Count -gt 0 }).Count -eq 0) 'driver: a cap is seen where there is none'
# And where the driver holds the full picture up too (22 ms), it is not called the card.
$driver = $results['driver all-13']
$rows = Read-Own $driver 'Rows'
Must ([string](Read-Own $driver 'Limit') -match '^a frame cap outside the game .* 45 FPS$' -and (Near $rows[7].Saved 4.3 0.3)) "driver all: held up by '$(Read-Own $driver 'Limit')', cloud drawing $($rows[7].Saved)"
# The game stood still for seven minutes between two updates: that is no part of its pace.
$paused = $results['pause-14']
Must ((Near (Read-Own $paused 'GameEvery') 16.67 0.1) -and (Near (Read-Own $paused 'GameBusy') 6 0.2) -and (Read-Own $paused 'Pauses') -eq 1) "pause: every $(Read-Own $paused 'GameEvery'), busy $(Read-Own $paused 'GameBusy')"

$rows = Read-Own $results['nothing-2'] 'Rows'
Must (@($rows | Where-Object { [string]$_.Says -ne 'None' }).Count -eq 0) 'with nothing saved, a trial is called a difference'
$rows = Read-Own $results['turned-2'] 'Rows'
Must ($rows[2].Good -eq 1 -and $rows[2].Why -eq 'the view turned' -and [string]$rows[3].Says -eq 'Invalid' -and $rows[3].Why -eq 'the view turned' -and $rows[4].Good -eq 2) 'a turned view is to cost the trial it was in, and no other'
$rows = Read-Own $results['rain-3'] 'Rows'
Must ([string]$rows[4].Says -eq 'Invalid' -and $rows[4].Why -eq 'the weather changed') 'changed weather is not caught'
$rows = Read-Own $results['refused-4'] 'Rows'
Must ([string]$rows[8].Says -eq 'Invalid' -and $rows[8].Why -eq 'it could not be switched off here') 'a part that could not rest is counted'
$mine = $results['early-5']
$rows = Read-Own $mine 'Rows'
Must ($rows[0].Good -eq 1 -and [string]$rows[0].Says -eq 'Saves' -and [string]$rows[13].Says -eq 'Invalid') 'a test stopped early is to say what it measured and no more'
Must ([string](Read-Own $results['cap-6'] 'Limit') -eq "the game's frame cap of 60" -and [string](Read-Own $results['busy-7'] 'Limit') -eq 'the drawing thread') 'the frame cap or the drawing thread is not found'
foreach ($case in @(@(20, 14, 6, 0.3, 16.7, 0, 0, $false, 'the card'), @(20, 14, 6, 0.3, 16.7, 0, 1, $false, "the card, or the screen's refresh (VSync is on)"),
        @(16.7, 10, 0.1, 6, 16.7, 60, 0, $false, "the game's frame cap of 60"), @(33.3, 10, 0.2, 23, 33.3, 0, 0, $true, 'the game thread: frames wait for its updates'),
        @(20, 10, 0.2, 9, 16.7, 0, 0, $false, 'a wait between frames that is neither the card nor drawing'), @(20, 19.5, 0.2, 0.3, 16.7, 0, 0, $false, 'the drawing thread'),
        @(20, [double]::NaN, [double]::NaN, [double]::NaN, 16.7, 0, 0, $false, 'not known: the waits were not measured'))) {
    $said = Run $sums 'Limits' @([double]$case[0], [double]$case[1], [double]$case[2], [double]$case[3], [double]$case[4], [double]$case[5], [double]$case[6], [bool]$case[7])
    Must ($said -eq $case[8]) "what holds a frame up: '$said', not '$($case[8])'"
}
# With nothing saved, how often a trial is called a difference all the same: twenty tests.
$wrongly = 0; $nothing = 0
foreach ($seed in 21..40) {
    $file = Join-Path $dir "nothing-$seed.tsv"
    & $node $maker test nothing $seed $file $planFile
    foreach ($row in (Read-Own (Run $sums 'FromFile' @([string]$file, $course)) 'Rows')) { $nothing++; if ([string]$row.Says -ne 'None') { $wrongly++ } }
    Remove-Item -LiteralPath $file
}
Must ($wrongly * 20 -le $nothing) "with nothing saved, $wrongly of $nothing trials are called a difference: over one in twenty"
Write-Host "2. The sums: the build and tools\perf-report.js agree on $($cases.Count) made-up tests; savings found within 0.45 ms of what was put in; none within its noise called a saving; with nothing saved $wrongly of $nothing trials called a difference; a turned view, changed weather, a part that could not rest and an early stop cost only their own trials; a cap of the graphics driver that everything of ours off comes up against is taken out of its figure, one that holds the whole test is told from the card, and a pause of the game is left out of its pace"

# ---- 3. what limits a frame ----------------------------------------------------------------------------------------------
$render = [Reflection.Assembly]::LoadFrom((Join-Path $GameBin 'VRage.Render11.dll')).GetType('VRageRender.MyDX11Render')
$span = [Reflection.Assembly]::LoadFrom((Join-Path $GameBin 'VRage.Library.dll')).GetType('VRage.Library.Utils.MyTimeSpan')
Must ($null -ne $render) 'the game has no VRageRender.MyDX11Render'
$declared = [Reflection.BindingFlags]'Public,NonPublic,Instance,DeclaredOnly'
Must ($null -ne $render.GetMethod('Present', $declared, $null, [Type]::EmptyTypes, $null)) 'the game has no MyDX11Render.Present()'
Must ($null -ne $render.GetMethod('SetTimings', $declared, $null, [Type[]]@($span, $span), $null)) 'the game has no MyDX11Render.SetTimings(MyTimeSpan, MyTimeSpan)'
$hooked = 'not tried'
try {
    $harmony = New-Object HarmonyLib.Harmony 'ws.frame.check'
    [void](Run $limits 'Apply' @($harmony.PSObject.BaseObject))
    $hooked = if ([bool]$limits.GetProperty('Hooked', $all).GetValue($null)) { 'put on here, outside the game' } else { 'NOT put on here' }
    $harmony.UnpatchAll('ws.frame.check')
} catch { $hooked = "not tried here ($($_.Exception.InnerException.Message))" }
Must ($hooked -cnotmatch 'NOT') 'the hooks round Present could not be put on'
# The hooks themselves, called as the game would call them: off, then two frames of a recording.
foreach ($name in 'BeforePresent', 'AfterPresent') { [void](Run $limits $name) }
[void](Run $limits 'Timed' @($span.GetMethod('FromMilliseconds').Invoke($null, @([double]3)), $span.GetMethod('FromMilliseconds').Invoke($null, @([double]9))))
[void](Run $trace 'Start' @([string]$dir, $false))
[void](Run $trace 'Next' @([long]1, [long]0, [long]0))
$session = Read-Static $trace '_active'
foreach ($frame in 1, 2) {
    [void](Run $limits 'BeforePresent')
    Start-Sleep -Milliseconds $(if ($frame -eq 1) { 30 } else { 5 })
    [void](Run $limits 'AfterPresent')
    [void](Run $limits 'Timed' @($span.GetMethod('FromMilliseconds').Invoke($null, @([double]7.5)), $span.GetMethod('FromMilliseconds').Invoke($null, @([double]90))))
}
[void](Run $limits 'Update' @([double]16.7))
[void](Run $trace 'Stop' @('stop'))
$file = Join-Path $dir ([string](Read-Own $session 'Name'))
for ($i = 0; $i -lt 100; $i++) { if ((Get-Content -LiteralPath $file -Tail 1) -match "end`tstop`t") { break }; Start-Sleep -Milliseconds 20 }
$rows = Import-Csv -Delimiter ([char]9) -LiteralPath $file
$limit = @($rows | Where-Object kind -eq 'limits')
Must ($limit.Count -eq 1) "two frames of a recording are to give one row of limits (the first has no Present before it), not $($limit.Count)"
Must ([double]$limit[0].a -eq 7.5 -and [double]$limit[0].b -ge 29 -and [double]$limit[0].b -le 85 -and [Math]::Abs([double]$limit[0].b + [double]$limit[0].c + [double]$limit[0].d - 90) -lt 0.001) "the row of limits: draw $($limit[0].a), present $($limit[0].b), stall $($limit[0].c), between $($limit[0].d)"
Must (@($rows | Where-Object kind -eq 'game').Count -eq 1 -and [double](@($rows | Where-Object kind -eq 'game')[0].a) -eq 16.7) 'the game thread row is missing'
All-Back 'a recording with the hooks called'
Write-Host "3. What limits a frame: MyDX11Render.Present() and SetTimings(MyTimeSpan, MyTimeSpan) are in the game's VRage.Render11.dll; the hooks were $hooked; called as the game calls them they give draw 7.5, Present $([Math]::Round([double]$limit[0].b, 1)) and the rest of a 90 ms wait"

# ---- 4. what a row costs ---------------------------------------------------------------------------------------------------
Add-Type -ReferencedAssemblies 'System.dll' -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
public static class WsFrameCheck
{
    public delegate void Put(string kind, string name, double a, double b, double c, double d, double e, double f, long frame);
    // Nanoseconds a row: `rows` at a time, with a rest between for the writer to take them away.
    public static double Cost(MethodInfo put, int rows, int times)
    {
        Put call = (Put)Delegate.CreateDelegate(typeof(Put), put);
        long spent = 0;
        for (int n = 0; n < times; n++)
        {
            long from = Stopwatch.GetTimestamp();
            for (int i = 0; i < rows; i++) call("stage", "game lighting", 3.7, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, -1);
            spent += Stopwatch.GetTimestamp() - from;
            Thread.Sleep(450);
        }
        return spent * 1e9 / Stopwatch.Frequency / ((double)rows * times);
    }
}
'@
$put = $trace.GetMethod('Put', $all)
$off = [WsFrameCheck]::Cost($put, 4000, 2)
[void](Run $trace 'Start' @([string]$dir, $false))
[void](Run $trace 'Next' @([long]1, [long]0, [long]0))
$recording = [WsFrameCheck]::Cost($put, 4000, 6)
[void](Run $trace 'Stop' @('stop'))
All-Back 'the costing'
Write-Host ("4. A row costs the thread that makes it {0:0} ns while recording (on this processor, here); with nothing running a call is {1:0} ns" -f $recording, $off)

Start-Sleep -Milliseconds 400
Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
Write-Host 'FRAME TEST CHECK PASSED'
