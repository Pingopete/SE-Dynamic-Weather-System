# Offline check of `/ws perf frame` and `/ws perf watch` (FrameTest.cs, FrameSums.cs, FrameWatch.cs, FrameLimits.cs, PerfTrace.Frame.cs).
# Needs no game and no graphics card: nothing here draws. Needs Node.js for the made-up recordings (tools\frame-test-flight.js).
#
#   1. The schedule: full and trial holds in turn, each trial twice, the second time in the opposite order, under 76 seconds.
#   2. A test run by the clock in this process: each hold leaves out what it says and nothing else, and everything is back
#      after a stop, a hot reload, a closed world, a shader reload, a part stopping on an error, the schedule running out with
#      nobody to end it, and a stop from another thread in the middle of a frame.
#   3. The sums: made-up tests whose answer is known, worked out by the build (FrameSums) and by tools\perf-report.js. The two
#      must agree to the last figure, find the savings put in, and call nothing a saving that is within its noise. Each part is
#      judged by the card's time where it works: small parts are still found when the whole frame sways from hold to hold, and
#      at a frame cap. Less work for the drawing thread is found beside it.
#   4. The watch's rule over made-up recordings: a state that lasts is said once; hitches, short spells, small steps,
#      frames that only alternate, a view that cost as much before and a card that only waits are not. With -Flight, a real
#      recording is run through it too and what it says is shown.
#   5. A watch run for half a minute in real time: what it says, the one file it saves, and that it puts timing back as it was.
#   6. What limits a frame: the game's methods the hooks go on are there, and the two clock reads round Present come out as a row.
#   7. What a row costs the thread that makes it, for PERFORMANCE.md.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\frame-test-check.ps1 [-Flight <flight.tsv>] [-SkipLive]
# The last line is FRAME TEST CHECK PASSED or an error.
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$Flight = "",
    [switch]$SkipLive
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
$rule = $plugin.GetType('WeatherSurfaces.FrameWatch')
$limits = $plugin.GetType('WeatherSurfaces.FrameLimits')
$perf = $plugin.GetType('WeatherSurfaces.Perf')
$installer = $plugin.GetType('WeatherSurfaces.ShaderInstaller')
$feed = $plugin.GetType('WeatherSurfaces.ShelterFeed')
$faults = $plugin.GetType('WeatherSurfaces.Faults')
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
function Skips([int]$bit) { [bool](Run $test 'Skips' @($bit)) }
function Skipped { [int](Read-Static $test '_skip') }
function On { [bool]$trace.GetProperty('On', $all).GetValue($null) }
function Timing { [bool](Read-Static $perf 'Enabled') }
function Quiet { [bool](Read-Static $perf 'Quiet') }
function Said { $lines = @(); while ($true) { $one = Run $trace 'NextSaid'; if ($null -eq $one) { break }; $lines += [string]$one }; ,$lines }
function Near([double]$a, [double]$b, [double]$within = 1e-6) { ([double]::IsNaN($a) -and [double]::IsNaN($b)) -or [Math]::Abs($a - $b) -le $within }
function Close-Enough($mine, $theirs) { if ($null -eq $theirs) { [double]::IsNaN([double]$mine) } else { Near ([double]$mine) ([double]$theirs) 1e-6 } }

# ---- 1. the schedule ------------------------------------------------------------------------------------------------
$trials = Read-Static $test 'Trials'
$holds = Read-Static $test 'Holds'
$count = $trials.Length - 1
$holdMs = $test.GetField('HoldMs', $all).GetRawConstantValue()
$firstMs = $test.GetField('FirstMs', $all).GetRawConstantValue()
$lastMs = $test.GetField('LastMs', $all).GetRawConstantValue()
$duration = [double](Read-Static $test 'DurationMs')
Must ($count -eq 14 -and $holds.Length -eq 4 * $count + 1) "there are to be 14 trials and 57 holds, not $count and $($holds.Length)"
Must ($duration -le 76000) "the test lasts $duration ms: over 76 seconds"
$plan = @()
$at = 0.0
$before = 0
$seen = New-Object 'int[]' ($count + 1)
for ($n = 0; $n -lt $holds.Length; $n++) {
    $hold = $holds[$n]
    $mode = [int](Read-Own $hold 'Mode'); $start = [double](Read-Own $hold 'Start'); $length = [double](Read-Own $hold 'Length'); $first = [double](Read-Own $hold 'First')
    $expected = if ($n % 2 -eq 0) { 0 } elseif ($n -lt 2 * $count) { ($n + 1) / 2 } else { 2 * $count - [Math]::Floor($n / 2) }
    $more = [int](Read-Own $trials[$before] 'CatchUpMs')
    Must ($mode -eq $expected) "hold $n is trial $mode, not $expected"
    Must ($start -eq $at -and $length -eq $holdMs + $more -and $first -eq $firstMs + $more) "hold $n does not begin where the one before it ends, or does not allow for the catch-up of the trial before it"
    Must ($length - $first - $lastMs -ge 600) "hold $n keeps under 600 ms"
    foreach ($offset in 0.0, ($length - 0.001)) {
        Must ([int](Run $test 'At' @([double]($start + $offset))) -eq $n) "At does not find hold $n"
    }
    $seen[$mode]++
    $plan += [pscustomobject]@{ start = $start; length = $length; first = $first; mode = $mode; name = [string](Read-Own $trials[$mode] 'Name') }
    $at += $length
    $before = $mode
}
for ($mode = 1; $mode -le $count; $mode++) { Must ($seen[$mode] -eq 2) "trial $mode is held $($seen[$mode]) times, not twice" }
Must ((Read-Own $holds[2 * $count - 1] 'Mode') -eq $count -and (Read-Own $holds[2 * $count + 1] 'Mode') -eq $count) 'the order does not turn round in the middle'
foreach ($outside in -1.0, $at, ($at + 5000.0), [double]::NaN) { Must ([int](Run $test 'At' @([double]$outside)) -eq -1) "At finds a hold at $outside" }
$everything = [int](Read-Own $trials[$count] 'Skip')
# The parts of the frame each trial is judged by: the report has the same list, and only the last trial goes by the whole frame.
$theirCard = & $node -e "const r=require(process.argv[1]);console.log(JSON.stringify([...r.cardParts].map(([name,parts])=>({name,card:parts.reduce((a,k)=>a|1<<k,0),whole:r.wholeTrials.has(name)}))))" $report | ConvertFrom-Json
Must ($theirCard.Count -eq $count) "tools\perf-report.js names the parts of the frame for $($theirCard.Count) trials, not $count"
for ($mode = 1; $mode -le $count; $mode++) {
    $card = [int](Read-Own $trials[$mode] 'Card'); $whole = [bool](Read-Own $trials[$mode] 'Whole')
    $other = $theirCard | Where-Object { $_.name -eq [string](Read-Own $trials[$mode] 'Name') }
    Must ($card -gt 0 -and $card -lt 2048 -and $whole -eq ($mode -eq $count)) "trial $mode has no part of the frame to be judged by, or is judged by the whole frame when it is not the last"
    Must ($null -ne $other -and $other.card -eq $card -and $other.whole -eq $whole) "tools\perf-report.js judges trial $mode by other parts of the frame"
}
for ($mode = 1; $mode -le $count; $mode++) {
    $skip = [int](Read-Own $trials[$mode] 'Skip')
    Must ($skip -ne 0 -and ($skip -band $everything) -eq $skip) "trial $mode leaves out nothing, or something that everything of ours does not"
}
Must ($everything -eq $test.GetField('Everything', $all).GetRawConstantValue()) 'the last trial is not everything'
# (The made-up recordings go by a list of their own: it is to be this one.)
$theirs = & $node $maker plan | ConvertFrom-Json
Must ($theirs.Count -eq $plan.Count) 'tools\frame-test-flight.js has another number of holds'
for ($n = 0; $n -lt $plan.Count; $n++) {
    Must ($theirs[$n].start -eq $plan[$n].start -and $theirs[$n].length -eq $plan[$n].length -and $theirs[$n].first -eq $plan[$n].first -and $theirs[$n].mode -eq $plan[$n].mode -and $theirs[$n].name -eq $plan[$n].name) "tools\frame-test-flight.js has hold $n otherwise"
}
$planFile = Join-Path $dir 'plan.json'
[IO.File]::WriteAllText($planFile, ($plan | ConvertTo-Json -Compress))
Write-Host "1. Schedule: $count trials in $($holds.Length) holds, $([Math]::Round($duration / 1000, 2)) s with the wait for the card's last answers; each trial twice, the order turned round; $($holdMs - $firstMs - $lastMs) ms of each hold kept"

# ---- 2. a test by the clock, and everything back -----------------------------------------------------------------------
$installer.GetField('<Active>k__BackingField', $all).SetValue($null, $true)
$installer.GetField('<Fingerprint>k__BackingField', $all).SetValue($null, 'offline')
[void](Run $installer 'NoteLoaded')
$feed.GetField('<Ready>k__BackingField', $all).SetValue($null, $true)
$bits = @(); for ($bit = 1; $bit -le $everything; $bit *= 2) { $bits += $bit }
$material = @{ 1 = 1; 2 = 6; 4 = 7 }      # the overlay's own switch for objects, terrain and panes (MaterialTest.Names)
function Begin-Test {
    Must (-not (On)) 'a recording is still running'
    $said = Run $trace 'BeginFrameTest' @([string]$dir)
    Must ($said -match 'Frame test started') "the test did not start: $said"
    [void](Run $trace 'Next' @([long]1, [long]0, [long]0))
    Read-Static $trace '_active'
}
function Move-To($session, [double]$ms) {
    # (As if it had begun so long ago: nobody waits out the minute.)
    $session.GetType().GetField('Started', $own).SetValue($session, [long]([Diagnostics.Stopwatch]::GetTimestamp() - $ms / 1000.0 * $tick))
    [void](Run $trace 'Next' @([long]1, [long]0, [long]0))
    [void](Run $trace 'BeginFrame')
}
function All-Back([string]$after) {
    Must ((Skipped) -eq 0) "something is still left out after $after"
    Must ([int](Run $trace 'MaterialMode') -eq 16) "the overlay is still switched after $after"
    Must (-not (On)) "the recording still runs after $after"
    Must (-not (Timing) -and -not (Quiet)) "timing was not put back after $after"
    [void](Run $trace 'BeginFrame')
    Must ((Skipped) -eq 0) "a frame after $after leaves something out again"
}
Must ((Skipped) -eq 0 -and [int](Run $trace 'MaterialMode') -eq 16) 'something is left out before any test'
[void](Run $trace 'BeginFrame')
Must ((Skipped) -eq 0) 'a frame with no test leaves something out'

$session = Begin-Test
Must (Timing) 'the test did not turn timing on'
for ($n = 0; $n -lt $holds.Length; $n++) {
    foreach ($share in 0.02, 0.5, 0.98) {
        Move-To $session ($plan[$n].start + $share * $plan[$n].length)
        $skip = [int](Read-Own $trials[$plan[$n].mode] 'Skip')
        Must ((Skipped) -eq $skip) "hold $n ($($plan[$n].name)) leaves out $(Skipped), not $skip"
        foreach ($bit in $bits) { Must ((Skips $bit) -eq (($skip -band $bit) -ne 0)) "hold $n answers wrongly for part $bit" }
        $switch = if (($skip -band 7) -eq 7) { 8 } elseif ($skip -band 1) { 1 } elseif ($skip -band 2) { 6 } elseif ($skip -band 4) { 7 } else { 0 }
        Must ([int](Run $trace 'MaterialMode') -eq (16 -bor $switch)) "hold $n sends the overlay $(Run $trace 'MaterialMode'), not $(16 -bor $switch)"
    }
}
Move-To $session ($at + 400)        # (the card's last answers are waited for with the whole picture)
Must ((Skipped) -eq 0 -and $null -eq (Run $trace 'CheckMaterialTest')) 'the wait at the end is not the whole picture, or the test ended in it'
Move-To $session ($duration + 50)
$ended = Run $trace 'CheckMaterialTest'
Must ($ended -match 'Recording stopped') "the test did not end by itself: $ended"
All-Back 'the test ran out'
$name = [string](Read-Own $session 'Name')
$table = Join-Path $dir ([IO.Path]::GetFileNameWithoutExtension($name) + '.txt')
for ($i = 0; $i -lt 200 -and -not (Test-Path -LiteralPath $table); $i++) { Start-Sleep -Milliseconds 20 }
Must (Test-Path -LiteralPath $table) 'no table was saved beside the recording'
Start-Sleep -Milliseconds 100
$chat = Said
Must ($chat.Count -ge 1 -and ($chat -join ' ') -match 'too few frames') "a test of a handful of frames is to say that it has too few: $($chat -join ' | ')"
Must ((Get-Content -LiteralPath (Join-Path $dir $name) -Tail 1) -match "end`tframe complete`t") 'the recording has no end row'

$session = Begin-Test
Move-To $session ($plan[1].start + 600)
Must (Skips 1) 'objects are not left out in their hold'
Must ((Run $trace 'Stop' @('stop')) -match 'Recording stopped') 'stop did not stop'
All-Back 'a stop by hand'

$session = Begin-Test
Move-To $session ($plan[2 * $count - 1].start + 600)
Must ((Skipped) -eq $everything) 'everything is not left out in its hold'
[void](Run $trace 'Stop' @('hot reload'))     # (what Plugin.Dispose calls, for a hot reload and for an unload alike)
All-Back 'a hot reload'

$session = Begin-Test
Move-To $session ($plan[2 * $count - 1].start + 600)
Must ((Run $trace 'LeftWorld') -match 'Recording stopped') 'a closed world did not end the test'
All-Back 'the world closing'
Must ($null -eq (Run $trace 'LeftWorld')) 'a closed world ended something with no test running'

$session = Begin-Test
Move-To $session ($plan[15].start + 600)
Must ((Skipped) -ne 0) 'nothing is left out in hold 15'
$installer.GetField('<Active>k__BackingField', $all).SetValue($null, $false)
Must ((Run $trace 'CheckMaterialTest') -match 'Recording stopped') 'a shader reload did not end the test'
All-Back 'a shader reload'
Must ((Run $trace 'Command' @('frame', [string[]]@('perf', 'frame'))) -match '^Wait for') 'a test was begun while the shaders were not ready'
Must (-not (On)) 'a refused test left a recording running'
$installer.GetField('<Active>k__BackingField', $all).SetValue($null, $true)

$session = Begin-Test
Move-To $session ($plan[17].start + 600)
$part = Read-Static $faults 'AirGrid'
$faults.GetMethod('Stop', $all, $null, [Type[]]@($part.GetType(), [string]), $null).Invoke($null, @($part, 'made up by the check')) | Out-Null
Must ((Run $trace 'CheckMaterialTest') -match 'Recording stopped') 'a part stopping on an error did not end the test'
All-Back 'a part stopping on an error'
$part.GetType().GetField('Stopped').SetValue($part, $false)
$part.GetType().GetField('Times').SetValue($part, 0)

# (The game thread held up, or gone: the drawing thread lets go by itself when the schedule has run out.)
$session = Begin-Test
Move-To $session ($plan[2 * $count - 1].start + 600)
Must ((Skipped) -eq $everything) 'everything is not left out in its hold'
Move-To $session ($at + 10)
Must ((Skipped) -eq 0) 'the drawing thread goes on leaving parts out after the schedule has run out'
[void](Run $trace 'Stop' @('stop'))
All-Back 'the schedule running out with nobody to end it'

# A recording that is not a test leaves nothing out, whatever the clock says.
[void](Run $trace 'Start' @([string]$dir))
[void](Run $trace 'Next' @([long]1, [long]0, [long]0))
$session = Read-Static $trace '_active'
Move-To $session ($plan[2 * $count - 1].start + 600)
Must ((Skipped) -eq 0 -and [int](Run $trace 'MaterialMode') -eq 16) 'an ordinary recording leaves something out'
Must ((Run $trace 'Command' @('frame', [string[]]@('perf', 'frame'))) -match 'Already recording') 'a test was begun over a recording'
[void](Run $trace 'Stop' @('stop'))
All-Back 'an ordinary recording'

# Ended from another thread while the drawing thread is in the middle of saying what a frame goes without, 300 times over.
Add-Type -ReferencedAssemblies 'System.dll' -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
public static class WsFrameCheck
{
    private static volatile bool _run;
    private static Thread _thread;
    public static long Calls;
    public static void Spin(MethodInfo each)
    {
        Action call = (Action)Delegate.CreateDelegate(typeof(Action), each);
        _run = true;
        Calls = 0;
        _thread = new Thread(() => { while (_run) { call(); Calls++; } }) { IsBackground = true };
        _thread.Start();
    }
    public static void Rest() { _run = false; _thread.Join(); }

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
$started = $null
$rounds = 300
$spun = 0
for ($round = 0; $round -lt $rounds; $round++) {
    $said = Run $trace 'BeginFrameTest' @([string]$dir)
    $session = Read-Static $trace '_active'
    if ($null -eq $started) { $started = $session.GetType().GetField('Started', $own) }
    [void](Run $trace 'Next' @([long]1, [long]0, [long]0))
    $started.SetValue($session, [long]([Diagnostics.Stopwatch]::GetTimestamp() - ($plan[2 * $count - 1].start + 600) / 1000.0 * $tick))
    [WsFrameCheck]::Spin($trace.GetMethod('BeginFrame', $all))
    while ([WsFrameCheck]::Calls -lt 50) { }
    [void](Run $trace 'Stop' @('stop'))
    $left = Skipped         # (the thread may be in the middle of a frame: it lets go before that frame is through)
    [WsFrameCheck]::Rest()
    $spun += [WsFrameCheck]::Calls
    Must ((Skipped) -eq 0) "round $($round): a stop from another thread left $(Skipped) out for good"
}
All-Back 'stops from another thread'
Said | Out-Null
Get-ChildItem -LiteralPath $dir -Filter 'flight-*' | Remove-Item -Force
Write-Host "2. A test by the clock: every hold leaves out its own parts and no others; everything is back after it runs out, a stop, a hot reload, a closed world, a shader reload, a stopped part, a schedule with nobody to end it, and $rounds stops from another thread ($spun frames begun meanwhile)"

# ---- 3. the sums --------------------------------------------------------------------------------------------------------
$truth = (& $node -e "console.log(JSON.stringify(require(process.argv[1]).truth))" $maker | ConvertFrom-Json)
$verdicts = @{ Saves = 'saves'; None = 'none'; Slower = 'slower'; Invalid = 'invalid' }
$cases = @(@('plain', 1), @('plain', 11), @('nothing', 2), @('turned', 2), @('rain', 3), @('refused', 4), @('early', 5), @('cap', 6), @('busy', 7), @('sway', 9), @('idle', 10), @('driver', 12), @('driver all', 13), @('pause', 14))
$results = @{}
foreach ($case in $cases) {
    $kind = $case[0]; $seed = $case[1]
    $file = Join-Path $dir "test-$kind-$seed.tsv"
    & $node $maker test $kind $seed $file $planFile
    Must ($LASTEXITCODE -eq 0) "the made-up test $kind could not be written"
    $mine = Run $sums 'FromFile' @([string]$file)
    $json = & $node -e "const r=require(process.argv[1]);const f=require('node:fs');const lines=f.readFileSync(process.argv[2],'utf8').split(/\r?\n/).filter(x=>x);r.analyse(async v=>lines.forEach(v)).then(x=>console.log(JSON.stringify(x.frameTest,(k,v)=>typeof v==='number'&&!Number.isFinite(v)?null:v)))" $report $file
    $js = $json | ConvertFrom-Json
    $rows = Read-Own $mine 'Rows'
    $ledger = Read-Own $mine 'Ledger'
    foreach ($pair in @(@('FullMs', 'fullMs'), @('Null', 'noise'), @('DrawNull', 'drawNoise'), @('Paced', 'paced'), @('Draw', 'draw'), @('Waits', 'waits'), @('Between', 'between'), @('WaitShare', 'waitShare'), @('GameBusy', 'gameBusy'), @('GameEvery', 'gameEvery'), @('Pauses', 'pauses'))) {
        $a = Read-Own $mine $pair[0]; $b = $js.($pair[1])
        Must (Close-Enough $a $b) "$kind`: the build has $($pair[0]) $a, the report $b"
    }
    Must ((Read-Own $mine 'Holds') -eq $js.holds -and (Read-Own $mine 'Hitches') -eq $js.hitches -and (Read-Own $mine 'FullFrames') -eq $js.fullFrames) "$kind`: holds, hitches or frames counted otherwise"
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
$chat = $mine.GetType().GetMethod('Chat', $own).Invoke($mine, @('flight-made-up.txt', 'frame complete'))
$text = [string]$mine.GetType().GetMethod('Table', $own).Invoke($mine, @('flight-made-up.tsv', 'frame complete'))
Must ($chat[0] -match '^Frame test: 20\.\d ms a frame, 50 FPS\.$' -and $chat[1] -match '^Held up by the card\.') "the chat begins: $($chat[0]) | $($chat[1])"
Must ($chat[2] -match '^Everything of ours off saves (\d+\.\d\d) \+/- (\d+\.\d\d) ms a frame \((\d+) FPS\)\.$' -and $chat[3] -eq "Each part, by the card's time where it works:") "the chat's third and fourth lines: $($chat[2]) | $($chat[3])"
$last = [double]::MaxValue; $told = 0
foreach ($line in $chat) {
    if ($line -match '^  (-?\d+\.\d\d) \+/- (\d+\.\d\d) ms  (.+)$') {
        $told++
        Must ([double]$Matches[1] -gt [double]$Matches[2]) "the chat calls $($Matches[1]) +/- $($Matches[2]) a saving"
        Must ([double]$Matches[1] -le $last) 'the chat does not have the largest saving first'
        $last = [double]$Matches[1]
    }
}
Must ($told -eq 5 -and ($chat -join "`n") -match 'and \d smaller, in the file' -and $chat.Count -le 14) "the chat has $told savings in $($chat.Count) lines"
Must (($chat -join "`n") -match 'Less work for the drawing thread, hidden while the card holds the frame up: [^\n]*glass drops 1\.\d\d \+/- 0\.\d\d ms') "the chat does not say what glass drops take off the drawing thread: $($chat -join ' | ')"
Must ($text -match 'Check of that: drawing \d+\.\d\d \+ waiting for the card \d+\.\d\d \+ other waits \d+\.\d\d = \d+\.\d\d ms, and the frames themselves took \d+\.\d\d\. With everything of ours off' -and $text -notmatch 'DO NOT AGREE') 'the table does not check the waits against the frame'
Must ($text -match '(?m)^ +[+-]?\d+\.\d\d +\d+\.\d\d +\S+ +\S+  card +\S+ +\S+ +\S+ +\S+ +\S+ +\S+  cloud drawing\r?$' -and $text -match '(?m)  frame +\S+ +\S+ +\S+ +\S+ +\S+ +\S+  everything of ours\r?$') 'the table does not say what each part was judged by'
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
$idleChat = $idle.GetType().GetMethod('Chat', $own).Invoke($idle, @('x.txt', 'frame complete'))
$idleJoined = $idleChat -join "`n"
Must ($idleJoined -match 'Everything of ours off saves \d\.\d\d \+/- \d\.\d\d ms on the card\. The frame does not show it here\.' -and $idleJoined -match "The frame cannot show these while the card is not what holds it up:" -and $idleJoined -notmatch 'No clear difference: [^\n]*everything of ours') "idle: the chat is to say that the card's savings cannot show: $($idleChat -join ' | ')"
$idleText = [string]$idle.GetType().GetMethod('Table', $own).Invoke($idle, @('x.tsv', 'frame complete'))
Must ($idleText -match 'read the savings as time on the card, not as frame rate') 'idle: the table does not say that the savings are time on the card'

# The graphics driver holds every frame to 13 ms, of which the game knows nothing (the owner's 117 FPS): with everything off the card stands idle at the end of the frame,
# and the drawing thread in Present as if it waited for the card. The cap is not to be given out as what everything of ours costs.
$driver = $results['driver-12']
$rows = Read-Own $driver 'Rows'
$all14 = $rows[13]
Must ([string](Read-Own $driver 'Limit') -eq 'the card' -and (Near $all14.Saved 9.0 0.45) -and (Near $all14.Frame 7.0 0.45) -and (Near $all14.Idle 1.9 0.4) -and (Near $all14.Reach 11.1 0.4) -and $all14.HeldBy -match '^a frame cap outside the game \(the graphics driver''s\), at about 7[5-9] FPS$') "driver: everything of ours is to save 9.0 with 1.9 of it idle time: $($all14.Saved), $($all14.Frame), $($all14.Idle), held by '$($all14.HeldBy)'"
Must (@($rows | Where-Object { $_.HeldBy }).Count -eq 1 -and @($results.Keys | Where-Object { $_ -notmatch '^driver' -and @((Read-Own $results[$_] 'Rows') | Where-Object { $_.HeldBy }).Count -gt 0 }).Count -eq 0) 'driver: a cap is seen where there is none'
$driverChat = $driver.GetType().GetMethod('Chat', $own).Invoke($driver, @('x.txt', 'frame complete'))
Must (($driverChat -join "`n") -match 'Everything of ours off saves [89]\.\d\d \+/- \d\.\d\d ms a frame \(to 1[01]\.\d ms\)\. The frame only came down to 1[23]\.\d ms: a frame cap outside the game') "driver: the chat gives the cap as the answer: $($driverChat[2])"
$driverText = [string]$driver.GetType().GetMethod('Table', $own).Invoke($driver, @('x.tsv', 'frame complete'))
Must ($driverText -match '(?m)  uncap +\S+ +\S+ +\S+ +\S+ +\S+ +\S+  everything of ours\r?$' -and $driverText -match 'which is counted as saved\. Without the cap') 'driver: the table does not say what the cap did'
# And where the driver holds the full picture up too (22 ms), it is not called the card.
$driver = $results['driver all-13']
$rows = Read-Own $driver 'Rows'
Must ([string](Read-Own $driver 'Limit') -match '^a frame cap outside the game .* 45 FPS$' -and (Near $rows[7].Saved 4.3 0.3)) "driver all: held up by '$(Read-Own $driver 'Limit')', cloud drawing $($rows[7].Saved)"
Must ((($driver.GetType().GetMethod('Chat', $own).Invoke($driver, @('x.txt', 'frame complete'))) -join "`n") -match 'Everything of ours off saves \d\.\d\d \+/- \d\.\d\d ms on the card\. The frame does not show it here\.') 'driver all: the chat does not say that the frame cannot show it'
# The game stood still for seven minutes between two updates: that is no part of its pace.
$paused = $results['pause-14']
Must ((Near (Read-Own $paused 'GameEvery') 16.67 0.1) -and (Near (Read-Own $paused 'GameBusy') 6 0.2) -and (Read-Own $paused 'Pauses') -eq 1 -and ($paused.GetType().GetMethod('Chat', $own).Invoke($paused, @('x.txt', 'frame complete')))[1] -match 'The game thread takes \d\.\d ms of each 16\.7, with 1 pause left out\.$') "a pause spoils the game thread's pace: $(Read-Own $paused 'GameEvery')"

Must (($chat -join "`n") -match 'No clear difference: [^\n]*bounce light refresh' -and ($chat -join "`n") -match 'Slower with it off: glass drops') "the chat leaves out what made no difference or was slower: $($chat -join ' | ')"
Must ($text -match 'bounce light refresh: no clear difference' -and $text -match 'WHAT WAS LEFT OUT' -and $text -match 'Still running with everything of ours off' -and $text -match 'from: our sky \+4\.\d\d') 'the table is not whole'
$rows = Read-Own $results['nothing-2'] 'Rows'
Must (@($rows | Where-Object { [string]$_.Says -ne 'None' }).Count -eq 0) 'with nothing saved, a trial is called a difference'
$rows = Read-Own $results['turned-2'] 'Rows'
Must ($rows[2].Good -eq 1 -and $rows[2].Why -eq 'the view turned' -and [string]$rows[3].Says -eq 'Invalid' -and $rows[3].Why -eq 'the view turned' -and $rows[4].Good -eq 2) 'a turned view is to cost the trial it was in, and no other'
$chat = $results['turned-2'].GetType().GetMethod('Chat', $own).Invoke($results['turned-2'], @('x.txt', 'frame complete'))
Must (($chat -join "`n") -match 'Not counted: lighting: sky light by place \(the view turned\)') "the chat does not say what was not counted: $($chat -join ' | ')"
$rows = Read-Own $results['rain-3'] 'Rows'
Must ([string]$rows[4].Says -eq 'Invalid' -and $rows[4].Why -eq 'the weather changed') 'changed weather is not caught'
$rows = Read-Own $results['refused-4'] 'Rows'
Must ([string]$rows[8].Says -eq 'Invalid' -and $rows[8].Why -eq 'it could not be switched off here') 'a part that could not rest is counted'
$mine = $results['early-5']
$rows = Read-Own $mine 'Rows'
Must ($rows[0].Good -eq 1 -and [string]$rows[0].Says -eq 'Saves' -and [string]$rows[13].Says -eq 'Invalid') 'a test stopped early is to say what it measured and no more'
$chat = $mine.GetType().GetMethod('Chat', $own).Invoke($mine, @('x.txt', 'stop'))
Must ($chat[0] -match 'stopped early: stop' -and ($chat -join "`n") -match 'Not counted: [^\n]*everything of ours \(too few frames\)') "the chat of a test stopped early: $($chat[0])"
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
    foreach ($row in (Read-Own (Run $sums 'FromFile' @([string]$file)) 'Rows')) { $nothing++; if ([string]$row.Says -ne 'None') { $wrongly++ } }
    Remove-Item -LiteralPath $file
}
Must ($wrongly * 20 -le $nothing) "with nothing saved, $wrongly of $nothing trials are called a difference: over one in twenty"
Write-Host "3. The sums: the build and tools\perf-report.js agree on $($cases.Count) made-up tests; savings found within 0.45 ms of what was put in; none within its noise called a saving; with nothing saved $wrongly of $nothing trials called a difference; a turned view, changed weather, a part that could not rest and an early stop cost only their own trials; a cap of the graphics driver that everything of ours off comes up against is taken out of its figure, one that holds the whole test is told from the card, and a pause of the game is left out of its pace"

# ---- 4. the watch's rule ----------------------------------------------------------------------------------------------
function Watch-Over([string]$kind, [int]$seed) {
    $file = Join-Path $dir "watch-$kind.tsv"
    & $node $maker watch $kind $seed $file
    Must ($LASTEXITCODE -eq 0) "the made-up recording $kind could not be written"
    $said = Run $rule 'FromFile' @([string]$file)
    Remove-Item -LiteralPath $file
    ,@($said)
}
foreach ($kind in 'steady', 'short', 'hitches', 'half', 'small', 'cheap') {
    $said = Watch-Over $kind 1
    if ($said.Count -ne 0) { Fail "the watch speaks of '$kind': $($said[0].Value.Says())" }
    Must ([int](Read-Static $rule 'FileByView') -eq 0) "the watch lays '$kind' to the view"
}
$said = Watch-Over 'state' 1
Must ($said.Count -eq 1) "a state that lasts is said $($said.Count) times, not once"
$found = $said[0].Value
Must ($found.Part -eq 'older objects and terrain' -and (Near $found.Was 2.63 0.2) -and (Near $found.Is 9 0.3)) "the watch says: $($found.Says())"
Must ($said[0].Key -ge 42000 -and $said[0].Key -le 44200) "a state that began at 40 s is said at $($said[0].Key / 1000) s"
Must ((Near $found.FrameWas 20.1 0.4) -and (Near $found.FrameIs 26.5 0.6) -and $found.Says() -match 'The view did not change\.$') "the watch says: $($found.Says())"
$stateSays = $found.Says(); $stateAt = $said[0].Key
$said = Watch-Over 'turned' 1
Must ($said.Count -eq 1 -and (Near $said[0].Value.Turned 40 3) -and $said[0].Value.Moved -gt 2 -and $said[0].Value.Says() -match 'The view turned 4\d degrees and moved \d+ m, to a view it has not had lately, which may be why\.$') "a turn of the view is not said with it: $($said[0].Value.Says())"
# Like against like: turned back to a view that was cheap before, it is not the turn; a view that cost as much before is no state at all.
$said = Watch-Over 'back' 1
Must ($said.Count -eq 1 -and $said[0].Value.Part -eq 'older objects and terrain' -and (Near $said[0].Value.SeenWas 2.63 0.2) -and (Near $said[0].Value.SeenAgo 34 3) -and $said[0].Value.Says() -match 'The view turned 6\d degrees and moved \d+ m\. It last pointed this way 3\d s and \d+ m ago, and the part took 2\.\d ms then, so the turn is not why\.$') "a turn back to a view that was cheap: $($said | ForEach-Object { $_.Value.Says() })"
$backSays = $said[0].Value.Says()
$said = Watch-Over 'seen' 1
Must ($said.Count -eq 0 -and [int](Read-Static $rule 'FileByView') -ge 1) "a view that cost as much the last time is spoken of: $($said | ForEach-Object { $_.Value.Says() })"
# The card's idle time: a slower drawing thread is said as that and not as a longer end of the frame; the card's own work there is said.
$said = Watch-Over 'waiting' 1
Must ($said.Count -eq 1 -and $said[0].Value.Part -eq "the drawing thread's own work" -and $said[0].Value.Also.Count -eq 0 -and $said[0].Value.Says() -match 'The card only waits for it meanwhile') "a slower drawing thread: $($said | ForEach-Object { $_.Value.Says() })"
$said = Watch-Over 'end' 1
Must ($said.Count -eq 1 -and $said[0].Value.Part -eq 'end of the frame' -and (Near $said[0].Value.Is 7.45 0.4)) "the card's own work at the end of the frame: $($said | ForEach-Object { $_.Value.Says() })"

$said = Watch-Over 'two' 1
Must ($said.Count -eq 1 -and $said[0].Value.Part -eq 'our sky' -and $said[0].Value.Also.Count -eq 1 -and $said[0].Value.Also[0] -match '^older objects and terrain 2\.\d to 9\.\d$') "two parts slower at once: $($said | ForEach-Object { $_.Value.Says() })"
$said = Watch-Over 'busy' 1
Must ($said.Count -eq 1 -and $said[0].Value.Part -eq "the drawing thread's own work" -and (Near $said[0].Value.Is 14 0.5)) "the drawing thread's own work: $($said | ForEach-Object { $_.Value.Says() })"
Write-Host "4. The watch's rule: a part up from 2.6 to 9 ms is said once, $([Math]::Round(($stateAt - 40000) / 1000, 1)) s after it began ('$stateSays'); a spell of 1.5 s, one frame in eight, every other frame, a step of 1.5 times and a step under 2 ms are not; a turned view and a second slow part are said with it; a view that was cheap before clears the turn ('$backSays'); a view that cost as much before is not spoken of; a slower drawing thread is not called a longer end of the frame"
if ($Flight) {
    $said = @(Run $rule 'FromFile' @([string](Resolve-Path -LiteralPath $Flight).Path))
    Write-Host "   Over $([IO.Path]::GetFileName($Flight)) it would have spoken $($said.Count) time(s):"
    foreach ($one in $said) { Write-Host ("     at {0,7:0.0} s  {1}" -f ($one.Key / 1000), $one.Value.Says()) }
}

# ---- 5. a watch in real time -------------------------------------------------------------------------------------------
$put = $trace.GetMethod('Put', $all)
$nan = [double]::NaN
function Row([string]$kind, [string]$name, [double]$a, [double]$b = [double]::NaN, [double]$c = [double]::NaN) { [void]$put.Invoke($null, @($kind, $name, $a, $b, $c, $nan, $nan, $nan, [long]-1)) }
if (-not $SkipLive) {
    Must ((Run $trace 'Command' @('watch', [string[]]@('perf', 'watch', 'off'))) -eq 'The watch is not on.') 'a watch that is not on was ended'
    Must ((Run $trace 'BeginWatching' @([string]$dir)) -match '^Watching\.') 'the watch did not begin'
    Must ((On) -and (Timing) -and (Quiet)) 'a watch is to turn timing on and keep it out of the log'
    Must ((Run $trace 'Command' @('watch', [string[]]@('perf', 'watch', 'on'))) -eq 'Already watching.' -and (Run $trace 'Command' @('status', [string[]]@('perf', 'status'))) -match '^Watching for') 'a second watch, or the status'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $heard = @()
    $previous = [Diagnostics.Stopwatch]::GetTimestamp()
    while ($clock.Elapsed.TotalSeconds -lt 31.5) {
        $s = $clock.Elapsed.TotalSeconds
        $now = [Diagnostics.Stopwatch]::GetTimestamp()
        [void](Run $trace 'Next' @([long]$now, [long]$previous, [long]0))
        $previous = $now
        Row 'stage' 'legacy geometry and materials' $(if ($s -ge 12) { 9.0 } else { 2.6 })
        Row 'stage' 'instanced geometry and materials' $(if ($s -ge 26.5) { 8.0 } else { 2.8 })
        Row 'window' 'sky start to sky end' $(if ($s -ge 16.5) { 16.0 } else { 7.9 })
        Row 'view' 'v' 12 60000 0.01
        Row 'direction' 'd' 1 0 0
        foreach ($line in (Said)) { $heard += [pscustomobject]@{ At = $s; Line = $line }; Write-Host ("   {0,5:0.0} s  {1}" -f $s, $line) }
        Start-Sleep -Milliseconds 8
    }
    $first = @($heard | Where-Object { $_.Line -match '^Watch: older objects and terrain got slower, 2\.6 to 9\.0 ms a frame' })
    Must ($first.Count -eq 1 -and $first[0].At -ge 14 -and $first[0].At -le 16.2 -and $first[0].Line -match 'The view did not change\. Saving the last 20 seconds and the next 10\.$') "a part slower from 12 s on: $($heard.Line -join ' | ')"
    $second = @($heard | Where-Object { $_.Line -match '^Watch: our sky got slower, 7\.9 to 16\.0' })
    Must ($second.Count -eq 1 -and $second[0].Line -match 'It is in the file being saved\.$') "a second part while the file is being saved: $($heard.Line -join ' | ')"
    $saved = @($heard | Where-Object { $_.Line -match '^Watch: saved in perf\\flight-' })
    Must ($saved.Count -eq 1 -and $saved[0].At -ge $first[0].At + 9.5 -and $saved[0].At -le $first[0].At + 11.5) "the file is to be saved ten seconds after the first word: $($heard.Line -join ' | ')"
    $third = @($heard | Where-Object { $_.Line -match '^Watch: newer objects got slower' })
    Must ($third.Count -eq 1 -and $third[0].Line -match 'Not saved: a file was, less than two minutes ago\.$') "a third part after the file: $($heard.Line -join ' | ')"
    Must ($heard.Count -eq 4) "the watch said $($heard.Count) things, not four"
    Must ((Run $trace 'Command' @('watch', [string[]]@('perf', 'watch'))) -eq 'The watch has ended.') 'the watch did not end'
    All-Back 'a watch'
    # Leaving the world ends it: it is not to go on timing every frame of the next world unasked.
    [void](Run $trace 'BeginWatching' @([string]$dir))
    Must ((Run $trace 'LeftWorld') -eq 'The watch has ended.') 'a closed world did not end the watch'
    All-Back 'a watch ended by the world closing'
    $files = @(Get-ChildItem -LiteralPath $dir -Filter 'flight-*.tsv')
    Must ($files.Count -eq 1) "the watch saved $($files.Count) files, not one"
    $rows = Import-Csv -Delimiter ([char]9) -LiteralPath $files[0].FullName
    Must ($rows[0].kind -eq 'start' -and $rows[1].kind -eq 'watch' -and $rows[1].name -eq 'older objects and terrain' -and $rows[-1].kind -eq 'end' -and $rows[-1].name -eq 'watch') 'the saved file does not begin with start and watch and end with end'
    $span = [double]$rows[-1].elapsed_ms
    $told = [double]$rows[1].elapsed_ms
    Must ($told -ge 13500 -and $told -le 16500 -and $span -ge $told + 9500 -and $span -le $told + 10800) "the file holds $([Math]::Round($told / 1000, 1)) s before the word and $([Math]::Round(($span - $told) / 1000, 1)) s after it"
    $legacy = @($rows | Where-Object { $_.kind -eq 'stage' -and $_.name -eq 'legacy geometry and materials' })
    Must (@($legacy | Where-Object { [double]$_.a -lt 3 }).Count -gt 300 -and @($legacy | Where-Object { [double]$_.a -gt 8 }).Count -gt 300) 'the file does not hold the part before and after it got slower'
    $again = & $node $report $files[0].FullName
    Must (($again -join "`n") -match 'Saved by the watch: older objects and terrain got slower, 2\.6 to 9\.0 ms') 'the report does not say why the watch saved the file'
    # Timing asked for in so many words stays on when the watch ends, and a recording asked for ends the watch.
    $perf.GetField('Enabled', $all).SetValue($null, $true)
    [void](Run $trace 'BeginWatching' @([string]$dir))
    Must ((Timing) -and -not (Quiet)) 'a watch begun with timing on is to leave the log as it was'
    [void](Run $trace 'Stop' @('hot reload'))
    Must ((Timing) -and -not (On)) 'timing that was on before the watch is to be on after it'
    $perf.GetField('Enabled', $all).SetValue($null, $false)
    [void](Run $trace 'BeginWatching' @([string]$dir))
    [void](Run $trace 'Aloud')
    Must (-not (Quiet)) '/ws perf on during a watch is to bring the log back'
    [void](Run $trace 'Stop' @('stop'))
    Must ((Timing) -and -not (On)) '/ws perf on during a watch is to outlast it'
    $perf.GetField('Enabled', $all).SetValue($null, $false)
    [void](Run $trace 'BeginWatching' @([string]$dir))
    $installer.GetField('<Active>k__BackingField', $all).SetValue($null, $false)
    Must ((Run $trace 'Command' @('materials', [string[]]@('perf', 'materials'))) -match '^The watch has ended\. Wait for') 'a recording asked for is to end the watch first'
    $installer.GetField('<Active>k__BackingField', $all).SetValue($null, $true)
    All-Back 'a watch ended by a recording'
    Start-Sleep -Milliseconds 400
    Said | Out-Null
    Write-Host "5. A watch in real time: spoke once of each of three parts ($([Math]::Round($first[0].At - 12, 1)) s after the first began), saved one file with $([Math]::Round($told / 1000, 1)) s before and $([Math]::Round(($span - $told) / 1000, 1)) s after, refused a second file inside two minutes, and put timing back"
}

# ---- 6. what limits a frame ----------------------------------------------------------------------------------------------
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
[void](Run $trace 'Start' @([string]$dir))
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
Write-Host "6. What limits a frame: MyDX11Render.Present() and SetTimings(MyTimeSpan, MyTimeSpan) are in the game's VRage.Render11.dll; the hooks were $hooked; called as the game calls them they give draw 7.5, Present $([Math]::Round([double]$limit[0].b, 1)) and the rest of a 90 ms wait"

# ---- 7. what a row costs ---------------------------------------------------------------------------------------------------
$off = [WsFrameCheck]::Cost($put, 4000, 2)
[void](Run $trace 'BeginWatching' @([string]$dir))
[void](Run $trace 'Next' @([long]1, [long]0, [long]0))
$watching = [WsFrameCheck]::Cost($put, 4000, 6)
$session = Read-Static $trace '_active'
$dropped = [int](Read-Own $session 'Dropped')
[void](Run $trace 'Stop' @('stop'))
[void](Run $trace 'Start' @([string]$dir))
[void](Run $trace 'Next' @([long]1, [long]0, [long]0))
$recording = [WsFrameCheck]::Cost($put, 4000, 6)
[void](Run $trace 'Stop' @('stop'))
All-Back 'the costing'
Must ($dropped -eq 0) "the watch dropped $dropped rows while it was costed"
Write-Host ("7. A row costs the thread that makes it {0:0} ns while watching and {1:0} ns while recording (on this processor, here); with nothing running a call is {2:0} ns" -f $watching, $recording, $off)

Start-Sleep -Milliseconds 400
Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
Write-Host 'FRAME TEST CHECK PASSED'
