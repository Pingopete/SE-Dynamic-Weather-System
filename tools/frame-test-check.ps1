# Offline check of `/ws perf frame` and `/ws perf watch` (FrameTest.cs, FrameSums.cs, FrameWatch.cs, FrameLimits.cs, PerfTrace.Frame.cs).
# Needs no game and no graphics card: nothing here draws. Needs Node.js for the made-up recordings (tools\frame-test-flight.js).
#
#   1. The schedule: full and trial holds in turn, each trial twice, the second time in the opposite order, under 76 seconds.
#   2. A test run by the clock in this process: each hold leaves out what it says and nothing else, and everything is back
#      after a stop, a hot reload, a closed world, a shader reload, a part stopping on an error, the schedule running out with
#      nobody to end it, and a stop from another thread in the middle of a frame.
#   3. The sums: made-up tests whose answer is known, worked out by the build (FrameSums) and by tools\perf-report.js. The two
#      must agree to the last figure, find the savings put in, and call nothing a saving that is within its noise.
#   4. The watch's rule over made-up recordings: a state that lasts is said once; hitches, short spells, small steps and
#      frames that only alternate are not. With -Flight, a real recording is run through it too and what it says is shown.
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
$cases = @(@('plain', 1), @('plain', 11), @('nothing', 2), @('turned', 2), @('rain', 3), @('refused', 4), @('early', 5), @('cap', 6), @('busy', 7))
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
    foreach ($pair in @(@('FullMs', 'fullMs'), @('Null', 'noise'), @('Draw', 'draw'), @('Waits', 'waits'), @('Between', 'between'), @('WaitShare', 'waitShare'), @('GameBusy', 'gameBusy'), @('GameEvery', 'gameEvery'))) {
        $a = Read-Own $mine $pair[0]; $b = $js.($pair[1])
        Must (Close-Enough $a $b) "$kind`: the build has $($pair[0]) $a, the report $b"
    }
    Must ((Read-Own $mine 'Holds') -eq $js.holds -and (Read-Own $mine 'Hitches') -eq $js.hitches -and (Read-Own $mine 'FullFrames') -eq $js.fullFrames) "$kind`: holds, hitches or frames counted otherwise"
    Must ([string](Read-Own $mine 'Limit') -eq $js.limit) "$kind`: the build says '$(Read-Own $mine 'Limit')', the report '$($js.limit)'"
    for ($k = 0; $k -lt $ledger.Length; $k++) { Must (Close-Enough $ledger[$k] $js.ledger[$k]) "$kind`: part $k of the ledger differs" }
    Must ($rows.Count -eq $js.rows.Count) "$kind`: another number of trials"
    for ($n = 0; $n -lt $rows.Count; $n++) {
        $row = $rows[$n]; $other = $js.rows[$n]
        foreach ($pair in @(@('Saved', 'saved'), @('First', 'first'), @('Second', 'second'), @('Noise', 'noise'), @('Ms', 'ms'), @('Waits', 'waits'))) {
            $a = Read-Own $row $pair[0]; $b = $other.($pair[1])
            Must (Close-Enough $a $b) "$kind, $($row.Name): $($pair[0]) is $a in the build and $b in the report"
        }
        Must ($verdicts[[string]$row.Says] -eq $other.says -and $row.Good -eq $other.good) "$kind, $($row.Name): the build says $($row.Says), the report $($other.says)"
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
    }
    Must ((Near $rows[7].Parts[9] 4.3 0.3) -and (Near $rows[5].Parts[7] 1.6 0.3)) "$key`: the saving is not found in the part of the frame it came out of"
}
$mine = $results['plain-1']
$chat = $mine.GetType().GetMethod('Chat', $own).Invoke($mine, @('flight-made-up.txt', 'frame complete'))
$text = [string]$mine.GetType().GetMethod('Table', $own).Invoke($mine, @('flight-made-up.tsv', 'frame complete'))
Must ($chat[0] -match '^Frame test: 20\.\d ms a frame, 50 FPS\.$' -and $chat[1] -match '^Held up by the card\.') "the chat begins: $($chat[0]) | $($chat[1])"
Must ($chat[2] -match '^Everything of ours off saves (\d+\.\d\d) \+/- (\d+\.\d\d) ms \((\d+) FPS\)\.$') "the chat's third line: $($chat[2])"
$last = [double]::MaxValue; $told = 0
foreach ($line in $chat) {
    if ($line -match '^  (-?\d+\.\d\d) \+/- (\d+\.\d\d) ms  (.+)$') {
        $told++
        Must ([double]$Matches[1] -gt [double]$Matches[2]) "the chat calls $($Matches[1]) +/- $($Matches[2]) a saving"
        Must ([double]$Matches[1] -le $last) 'the chat does not have the largest saving first'
        $last = [double]$Matches[1]
    }
}
Must ($told -eq 5 -and ($chat -join "`n") -match 'and 4 smaller, in the file' -and $chat.Count -le 12) "the chat has $told savings in $($chat.Count) lines"
Must (($chat -join "`n") -match 'No clear difference: [^\n]*bounce light refresh' -and ($chat -join "`n") -match 'Slower with it off: glass drops') 'the chat leaves out what made no difference or was slower'
Must ($text -match 'bounce light refresh: no clear difference' -and $text -match 'WHAT WAS LEFT OUT' -and $text -match 'Still running with everything of ours off' -and $text -match 'from: our sky \+4\.\d\d') 'the table is not whole'
$rows = Read-Own $results['nothing-2'] 'Rows'
Must (@($rows | Where-Object { [string]$_.Says -ne 'None' }).Count -eq 0) 'with nothing saved, a trial is called a difference'
$rows = Read-Own $results['turned-2'] 'Rows'
Must ($rows[2].Good -eq 1 -and $rows[2].Why -eq 'the view turned' -and [string]$rows[3].Says -eq 'Invalid' -and $rows[3].Why -eq 'the view turned' -and $rows[4].Good -eq 2) 'a turned view is to cost the trial it was in, and no other'
$chat = $results['turned-2'].GetType().GetMethod('Chat', $own).Invoke($results['turned-2'], @('x.txt', 'frame complete'))
Must (($chat -join "`n") -match 'Not counted: lighting: sky light by place \(the view turned\)' -and ($chat -join "`n") -match 'lighting: sun colour by place \(one trial only\)|No clear difference: [^\n]*lighting: sun colour by place') 'the chat does not say what was not counted'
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
Write-Host "3. The sums: the build and tools\perf-report.js agree on $($cases.Count) made-up tests; savings found within 0.45 ms of what was put in; none within its noise called a saving; with nothing saved $wrongly of $nothing trials called a difference; a turned view, changed weather, a part that could not rest and an early stop cost only their own trials"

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
}
$said = Watch-Over 'state' 1
Must ($said.Count -eq 1) "a state that lasts is said $($said.Count) times, not once"
$found = $said[0].Value
Must ($found.Part -eq 'older objects and terrain' -and (Near $found.Was 2.63 0.2) -and (Near $found.Is 9 0.3)) "the watch says: $($found.Says())"
Must ($said[0].Key -ge 42000 -and $said[0].Key -le 44200) "a state that began at 40 s is said at $($said[0].Key / 1000) s"
Must ((Near $found.FrameWas 20.1 0.4) -and (Near $found.FrameIs 26.5 0.6) -and $found.Says() -match 'The view did not change\.$') "the watch says: $($found.Says())"
$stateSays = $found.Says(); $stateAt = $said[0].Key
$said = Watch-Over 'turned' 1
Must ($said.Count -eq 1 -and (Near $said[0].Value.Turned 40 3) -and $said[0].Value.Moved -gt 2 -and $said[0].Value.Says() -match 'The view turned 4\d degrees and moved \d+ m, which may be why\.$') "a turn of the view is not said with it: $($said[0].Value.Says())"
$said = Watch-Over 'two' 1
Must ($said.Count -eq 1 -and $said[0].Value.Part -eq 'our sky' -and $said[0].Value.Also.Count -eq 1 -and $said[0].Value.Also[0] -match '^older objects and terrain 2\.\d to 9\.\d$') "two parts slower at once: $($said | ForEach-Object { $_.Value.Says() })"
$said = Watch-Over 'busy' 1
Must ($said.Count -eq 1 -and $said[0].Value.Part -eq "the drawing thread's own work" -and (Near $said[0].Value.Is 14 0.5)) "the drawing thread's own work: $($said | ForEach-Object { $_.Value.Says() })"
Write-Host "4. The watch's rule: a part up from 2.6 to 9 ms is said once, $([Math]::Round(($stateAt - 40000) / 1000, 1)) s after it began ('$stateSays'); a spell of 1.5 s, one frame in eight, every other frame, a step of 1.5 times and a step under 2 ms are not; a turned view and a second slow part are said with it"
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
