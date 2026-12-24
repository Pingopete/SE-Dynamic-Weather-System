# Offline check of the PERFORMANCE page (PerfPage.cs, PerfPage.Use.cs) and of `/ws perf levels` (PerfTrace.Frame.cs, FrameSums.cs).
# Needs no game and no graphics card: nothing here draws. Needs Node.js for the made-up recordings (tools\frame-test-flight.js).
#
#   1. As built: a row whose control is not there yet reads as 0 whatever a settings file says, and "Quality against speed" leaves it alone.
#   2. Every row at every step, with all controls taken as there: At and Value, values out of range, and the steps noted once a frame.
#   3. "Quality against speed": what it sets, "own mix", the owner's own steps back at the top, right-click, all through a preset and back.
#   4. The course of the test: a trial for each row not at its lowest and one for all together, twice each; what is said when there is nothing to test.
#   5. A test run by the clock: each hold holds down its own row and no other, no setting is written, and everything is back after it
#      runs out, a stop, a hot reload, a closed world, a shader reload, a stopped part, a row moved, and stops from another thread.
#   6. The sums over made-up recordings, what the chat and the table say, and the figures beside the rows, saved and read back.
#
# The menu's side of it (layout, names, hidden rows) is in tools\menu-check.ps1, the settings' in tools\settings-check.ps1.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\perf-page-check.ps1 [-Show]
# The last line is PERFORMANCE PAGE CHECK PASSED, or an error.
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [switch]$Show       # also print what the chat and the table say of the made-up test
)
$ErrorActionPreference = 'Stop'
foreach ($name in 'SharpDX','SharpDX.DXGI','SharpDX.Direct3D11','VRage.Math','VRage.Library','VRage','VRage.Render','0Harmony') {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]'Public,NonPublic,Static'
$own = [Reflection.BindingFlags]'Public,NonPublic,Instance'
$page = $plugin.GetType('WeatherSurfaces.PerfPage')
$state = $plugin.GetType('WeatherSurfaces.WeatherState')
$settings = $plugin.GetType('WeatherSurfaces.Settings')
$trace = $plugin.GetType('WeatherSurfaces.PerfTrace')
$sums = $plugin.GetType('WeatherSurfaces.FrameSums')
$test = $plugin.GetType('WeatherSurfaces.FrameTest')
$installer = $plugin.GetType('WeatherSurfaces.ShaderInstaller')
$feed = $plugin.GetType('WeatherSurfaces.ShelterFeed')
$faults = $plugin.GetType('WeatherSurfaces.Faults')
$tick = [Diagnostics.Stopwatch]::Frequency
$dir = Join-Path $env:TEMP ("ws-perf-page-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$node = (Get-Command node -ErrorAction Stop).Source
$maker = Join-Path $PSScriptRoot 'frame-test-flight.js'

function Fail([string]$why) { throw "PERFORMANCE PAGE CHECK FAILED: $why" }
function Must($ok, [string]$why) { if (-not $ok) { Fail $why } }
function Run($type, [string]$name, [object[]]$with = @()) { $type.GetMethod($name, $all).Invoke($null, $with) }
function Read-Static($type, [string]$name) { $type.GetField($name, $all).GetValue($null) }
function Write-Static($type, [string]$name, $value) { $type.GetField($name, $all).SetValue($null, $value) }
function Read-Own($thing, [string]$name) { $thing.GetType().GetField($name, $own).GetValue($thing) }
function Said { $lines = @(); while ($true) { $one = Run $trace 'NextSaid'; if ($null -eq $one) { break }; $lines += [string]$one }; ,$lines }
function Near([double]$a, [double]$b, [double]$within) { [Math]::Abs($a - $b) -le $within }

# The page keeps its figures in this check's own folder, never in the player's.
Write-Static $page '_folder' ([string]$dir)
$rows = @(Read-Static $page 'All')
$levels = @(Read-Static $page 'LevelNames')
$key = @{}; $steps = @{}; $built = @{}
foreach ($row in $rows) { $name = [string](Read-Own $row 'Key'); $key[$name] = $row; $steps[$name] = (Read-Own $row 'Names').Length - 1; $built[$name] = [bool](Read-Own $row 'On') }
$names = @($rows | ForEach-Object { [string](Read-Own $_ 'Key') })
function Set-Step([string]$name, [int]$to) { Write-Static $state (Read-Own $key[$name] 'Field') $to }
function Get-Step([string]$name) { [int](Read-Static $state (Read-Own $key[$name] 'Field')) }
function At([string]$name) { [int](Run $page 'At' @($key[$name])) }
function Turn-On([bool]$to) { foreach ($name in $names) { $key[$name].GetType().GetField('On', $own).SetValue($key[$name], $to) } }
function As-Set { ($names | ForEach-Object { Get-Step $_ }) -join ',' }
function Works { ($names | ForEach-Object { At $_ }) -join ',' }
function Name([string]$name, [int]$step) { [string](Read-Own $key[$name] 'Names')[$step] }
function Quality { [int](Read-Static $state 'PerfQuality') }
function Says { [string]$page.GetProperty('LevelSaid', $all).GetValue($null) }
function Snapshot { [string](Run $settings 'Snapshot') }
function Clear-Frame { Write-Static $page '_frame' $null }

# ---- 1. as built ------------------------------------------------------------------------------------------------------
$zeros = ($names | ForEach-Object { 0 }) -join ','
Must ((As-Set) -eq $zeros -and (Quality) -eq 0 -and (Works) -eq $zeros) 'something is not at full quality from the start'
Turn-On $false
foreach ($name in $names) { Set-Step $name 1 }
Must ((Works) -eq $zeros) 'a control that is not there is told of a step'
foreach ($name in $names) { Set-Step $name 0 }
Run $page 'SetLevel' @([int]($levels.Length - 1)) | Out-Null
Must ((As-Set) -eq $zeros -and (Works) -eq $zeros) 'the slider set a row whose control is not there'
Run $page 'AllFull' | Out-Null
Must ((Run $trace 'BeginLevelsTest' @([string]$dir)) -match 'no controls to test in this build') 'with no control there, a test is begun'
Write-Host "1. As built: $(@($built.Values | Where-Object { $_ }).Count) of $($rows.Count) controls are there; without its control a row reads 0 and is left alone"

# ---- 2. every row at every step ------------------------------------------------------------------------------------------
Turn-On $true
Write-Static $state 'CloudDrawNew' $true
$looked = 0
foreach ($name in $names) {
    $values = @(Read-Own $key[$name] 'Values')
    Must ($values.Length -eq $steps[$name] + 1) "$name has another number of values than of names"
    for ($step = 0; $step -le $steps[$name]; $step++) {
        Set-Step $name $step
        Must ((At $name) -eq $step -and [single](Run $page 'Value' @($key[$name])) -eq [single]$values[$step]) "$name at step $step reads $(At $name)"
        $looked++
    }
    Set-Step $name 99; Must ((At $name) -eq $steps[$name]) "$name past its end is not held to it"
    Set-Step $name -5; Must ((At $name) -eq 0) "$name under nought is not nought"
    Set-Step $name 0
}
# Once frames begin, a step changes from one frame to the next and never within one.
Run $page 'NextFrame' | Out-Null
$first = $page.GetField('_frame', $all).GetValue($null)
Run $page 'NextFrame' | Out-Null
Must ([object]::ReferenceEquals($first, $page.GetField('_frame', $all).GetValue($null))) 'a frame with the same steps makes a new list of them'
Set-Step $names[0] 1
Must ((At $names[0]) -eq 0) 'a step changed in the middle of a frame'
Run $page 'NextFrame' | Out-Null
Must ((At $names[0]) -eq 1) 'the next frame does not have the new step'
Set-Step $names[0] 0
Clear-Frame
Write-Host "2. $($rows.Count) rows, $looked steps: each reads as set, held to its range, and changes only between frames"

# ---- 3. the slider over them all -------------------------------------------------------------------------------------------
$last = $levels.Length - 1
Must ((Says) -eq $levels[0]) "at the top with nothing changed it says $(Says)"
for ($level = 1; $level -le $last; $level++) {
    Run $page 'SetLevel' @([int]$level) | Out-Null
    foreach ($name in $names) { Must ((Get-Step $name) -eq (Read-Own $key[$name] 'Quality')[$level]) "at $($levels[$level]) $name stands at $(Get-Step $name)" }
    Must ((Says) -eq $levels[$level]) "at $($levels[$level]) it says $(Says)"
}
# (Far cloud refresh cut far clouds off in steps by day until it was mended on 23 December 2026: the slider still leaves it at full, and it alone.)
foreach ($name in $names) { foreach ($to in (Read-Own $key[$name] 'Quality')) { if ($name -eq 'perfCloudRefresh') { Must ($to -eq 0) 'the slider moves Far cloud refresh' } } }
Must (@($names | Where-Object { (Get-Step $_) -ne $(if ($_ -eq 'perfCloudRefresh') { 0 } else { $steps[$_] }) }).Count -eq 0) 'at the fastest a row other than Far cloud refresh is not at its lowest'
Run $page 'SetLevel' @(0) | Out-Null
Must ((As-Set) -eq $zeros -and (Says) -eq $levels[0]) 'back at the top the rows are not full'
# The owner's own steps, away and back, by one jump or through every stop on the way.
$rainAt = [Math]::Min(2, $steps['perfRain']); $gridsAt = [Math]::Min(3, $steps['perfGrids'])
Set-Step 'perfRain' $rainAt; Set-Step 'perfGrids' $gridsAt
$mine = As-Set
Must ((Says) -eq 'own mix') "with rows set by hand it says $(Says)"
foreach ($way in @(@($last, 0), @(1, 2, 3, 2, 1, 0), @(3, 3, 5, 0))) {
    foreach ($to in $way) { Run $page 'SetLevel' @([int]$to) | Out-Null }
    Must ((As-Set) -eq $mine -and (Quality) -eq 0 -and (Says) -eq 'own mix') "the owner's own steps did not come back: $(As-Set), not $mine"
}
# A row changed by hand further down: own mix there, and at the top what was there before.
Run $page 'SetLevel' @(3) | Out-Null
Set-Step 'perfAir' 0
Must ((Says) -eq 'own mix') 'a row changed under the slider does not show'
$text = Snapshot
Must ($text -match "(?m)^perfQuality=3$" -and $text -match "(?m)^perfOwn=perfRain:$rainAt perfGrids:$gridsAt$") 'the slider and what it keeps are not in the settings'
Run $page 'AllFull' | Out-Null
Must ((As-Set) -eq $zeros -and (Quality) -eq 0 -and (Read-Static $state 'PerfOwn') -eq '' -and (Says) -eq $levels[0]) 'a right-click does not put everything to full'
Run $settings 'Restore' @([string]$text) | Out-Null
Must ((Quality) -eq 3 -and (Says) -eq 'own mix' -and (Get-Step 'perfAir') -eq 0) 'a preset does not bring the slider and the rows back'
Run $page 'SetLevel' @(0) | Out-Null
Must ((As-Set) -eq $mine) 'after a preset the owner''s own steps do not come back'
# Nonsense in the file for what it keeps.
foreach ($bad in 'x', 'perfRain:', ':3', 'perfRain:99 perfAir:-4 unknown:2 perfGrids:two') {
    Run $page 'SetLevel' @(2) | Out-Null
    Write-Static $state 'PerfOwn' $bad
    Run $page 'SetLevel' @(0) | Out-Null
    foreach ($name in $names) { Must ((Get-Step $name) -ge 0 -and (Get-Step $name) -le $steps[$name]) "'$bad' put $name at $(Get-Step $name)" }
}
Run $page 'AllFull' | Out-Null
Must (@(Run $page 'Faults').Count -eq 0) "the list of rows: $((Run $page 'Faults') -join '; ')"
Write-Host "3. Quality against speed: $($levels -join ', '); own mix shown; the owner's own steps come back at the top, also after a preset; right-click is full quality"

# ---- 4. the course of a test ---------------------------------------------------------------------------------------------------
function Course { $with = [object[]]@($null); $got = $page.GetMethod('Course', $all).Invoke($null, $with); $script:reason = [string]$with[0]; $got }
$course = Course
$trials = @(Read-Own $course 'Trials'); $holds = @(Read-Own $course 'Holds'); $duration = [double](Read-Own $course 'DurationMs')
Must ($trials.Count -eq $rows.Count + 2 -and $holds.Count -eq 4 * ($trials.Count - 1) + 1 -and (Read-Own $course 'Levels')) "there are $($trials.Count) trials in $($holds.Count) holds"
Must ($duration -le 80000) "the test lasts $duration ms"      # (thirteen rows and all of them together, twice over)
$held = @{}
foreach ($hold in $holds) { $mode = [int](Read-Own $hold 'Mode'); $held[$mode] = 1 + [int]$held[$mode] }
for ($n = 1; $n -lt $trials.Count; $n++) { Must ($held[$n] -eq 2) "trial $n is held $($held[$n]) times" }
for ($n = 0; $n -lt $rows.Count; $n++) {
    Must ((Read-Own $trials[$n + 1] 'Key') -eq $names[$n] -and (Read-Own $trials[$n + 1] 'Skip') -eq 0 -and (Read-Own $trials[$n + 1] 'Card') -eq (Read-Own $rows[$n] 'Card')) "trial $($n + 1) is not about $($names[$n])"
}
Must ((Read-Own $trials[-1] 'Whole') -and $null -eq (Read-Own $trials[-1] 'Key')) 'the last trial is not all rows together'
$seconds = $duration / 1000
# Rows at their lowest already are not held; under four trials it is made up with holds in which nothing changes.
foreach ($name in $names) { Set-Step $name $steps[$name] }
Must ($null -eq (Course) -and $script:reason -match 'at its lowest already') "with everything at its lowest: $script:reason"
$near = $steps['perfWetFar'] - 1; Set-Step 'perfWetFar' $near
$short = @(Read-Own (Course) 'Trials')
Must ($short.Count -eq 5 -and (Read-Own $short[1] 'Key') -eq 'perfWetFar' -and (Read-Own $short[2] 'Name') -eq 'nothing changed' -and ([string](Read-Own $short[1] 'Says')).StartsWith(('At "{0}" in place of "{1}". ' -f (Name 'perfWetFar' ($near + 1)), (Name 'perfWetFar' $near)))) "one row to test gives $($short.Count - 1) trials"
Run $page 'AllFull' | Out-Null
# With the classic clouds, only the rows that act on them.
Write-Static $state 'CloudDrawNew' $false
$classic = @(Read-Own (Course) 'Trials')
Must ($classic.Count -eq $trials.Count - @($rows | Where-Object { Read-Own $_ 'NearFarOnly' }).Count) 'rows of the near and far clouds are tested with the classic ones'
Write-Static $state 'CloudDrawNew' $true
Write-Host "4. The course: $($trials.Count - 1) trials in $($holds.Count) holds, $([Math]::Round($seconds, 1)) s with every row; rows at their lowest are left out"

# ---- 5. by the clock, and everything back ---------------------------------------------------------------------------------------
$installer.GetField('<Active>k__BackingField', $all).SetValue($null, $true)
$installer.GetField('<Fingerprint>k__BackingField', $all).SetValue($null, 'offline')
[void](Run $installer 'NoteLoaded')
$feed.GetField('<Ready>k__BackingField', $all).SetValue($null, $true)
Set-Step 'perfAir' 1; Set-Step 'perfSkyLight' $steps['perfSkyLight']      # (one row part of the way down, one at its lowest: that one is not tested)
$before = Snapshot
$normal = As-Set
$course = Course
$trials = @(Read-Own $course 'Trials'); $holds = @(Read-Own $course 'Holds'); $duration = [double](Read-Own $course 'DurationMs')
function On { [bool]$trace.GetProperty('On', $all).GetValue($null) }
function Begin-Test {
    Must (-not (On)) 'a recording is still running'
    $said = Run $trace 'BeginLevelsTest' @([string]$dir)
    Must ($said -match '^Performance levels started\. Hold this view for \d+ seconds\.') "the test did not start: $said"
    [void](Run $trace 'Next' @([long]1, [long]0, [long]0))
    Read-Static $trace '_active'
}
function Move-To($session, [double]$ms) {
    $session.GetType().GetField('Started', $own).SetValue($session, [long]([Diagnostics.Stopwatch]::GetTimestamp() - $ms / 1000.0 * $tick))
    [void](Run $trace 'Next' @([long]1, [long]0, [long]0))
    [void](Run $trace 'BeginFrame')
}
function Mid([int]$n) { [double](Read-Own $holds[$n] 'Start') + 600 }
function All-Back([string]$after) {
    Must (-not (On)) "the recording still runs after $after"
    [void](Run $trace 'BeginFrame')
    Must ((Works) -eq $normal -and [int](Read-Static $page '_held') -eq 0) "after $after the rows work at $(Works), not $normal"
    Must ([int](Read-Static $test '_skip') -eq 0) "something is left out after $after"
}
$session = Begin-Test
$biggest = 2 * ($trials.Count - 1) - 1
for ($n = 0; $n -lt $holds.Count; $n++) {
    $trial = $trials[[int](Read-Own $holds[$n] 'Mode')]
    foreach ($share in 0.02, 0.5, 0.98) {
        Move-To $session ([double](Read-Own $holds[$n] 'Start') + $share * [double](Read-Own $holds[$n] 'Length'))
        foreach ($name in $names) {
            $expected = if ((Read-Own $trial 'Key') -eq $name -or (Read-Own $trial 'Whole')) { $steps[$name] } else { Get-Step $name }
            Must ((At $name) -eq $expected) "hold $n ($(Read-Own $trial 'Name')): $name works at $(At $name), not $expected"
        }
    }
    Must ([int](Read-Static $test '_skip') -eq 0 -and [int](Run $trace 'MaterialMode') -eq 16) "hold $n leaves something out"
}
Must ((Snapshot) -eq $before) 'the test wrote a setting'
Move-To $session ($duration + 50)
Must ((Works) -eq $normal) 'past the last hold a row is still held down'
Must ((Run $trace 'CheckMaterialTest') -match 'Recording stopped') 'the test did not end by itself'
All-Back 'the test ran out'

$session = Begin-Test; Move-To $session (Mid 1); Must ((Works) -ne $normal) 'nothing is held down in the first trial'
Must ((Run $trace 'Stop' @('stop')) -match 'Recording stopped') 'stop did not stop'; All-Back 'a stop by hand'
$session = Begin-Test; Move-To $session (Mid $biggest); [void](Run $trace 'Stop' @('hot reload')); All-Back 'a hot reload'
$session = Begin-Test; Move-To $session (Mid $biggest)
Must ((Run $trace 'LeftWorld') -match 'Recording stopped') 'a closed world did not end the test'; All-Back 'the world closing'
$session = Begin-Test; Move-To $session (Mid 3)
$installer.GetField('<Active>k__BackingField', $all).SetValue($null, $false)
Must ((Run $trace 'CheckMaterialTest') -match 'Recording stopped') 'a shader reload did not end the test'; All-Back 'a shader reload'
Must ((Run $trace 'Command' @('levels', [string[]]@('perf', 'levels'))) -match '^Wait for') 'a test was begun while the shaders were not ready'
$installer.GetField('<Active>k__BackingField', $all).SetValue($null, $true)
$session = Begin-Test; Move-To $session (Mid 5)
$part = Read-Static $faults 'AirGrid'
$faults.GetMethod('Stop', $all, $null, [Type[]]@($part.GetType(), [string]), $null).Invoke($null, @($part, 'made up by the check')) | Out-Null
Must ((Run $trace 'CheckMaterialTest') -match 'Recording stopped') 'a part stopping on an error did not end the test'; All-Back 'a part stopping on an error'
$part.GetType().GetField('Stopped').SetValue($part, $false); $part.GetType().GetField('Times').SetValue($part, 0)
$session = Begin-Test; Move-To $session (Mid $biggest)
Must ($null -eq (Run $trace 'CheckMaterialTest')) 'the test ended by itself in the middle'
Set-Step 'perfAir' 0
Must ((Run $trace 'CheckMaterialTest') -match 'Recording stopped') 'a row moved under the test did not end it'
Set-Step 'perfAir' 1; All-Back 'a row being moved'
$session = Begin-Test; Move-To $session (Mid $biggest)
[void](Run $trace 'Command' @('frame', [string[]]@('perf', 'frame')))
Must ([object]::ReferenceEquals($session, (Read-Static $trace '_active'))) 'another test took this one''s place'
[void](Run $trace 'Stop' @('stop')); All-Back 'a stop after a second command'
# The frame test holds no row down.
[void](Run $trace 'BeginFrameTest' @([string]$dir)); $session = Read-Static $trace '_active'
Move-To $session 1800; Must ((Works) -eq $normal -and [int](Read-Static $test '_skip') -ne 0) 'the frame test holds a row down, or leaves nothing out'
[void](Run $trace 'Stop' @('stop')); All-Back 'a frame test'
Add-Type -TypeDefinition @'
using System; using System.Reflection; using System.Threading;
public static class WsPageCheck {
    private static volatile bool _run; private static Thread _thread; public static long Calls;
    public static void Spin(MethodInfo each) {
        var call = (Action)Delegate.CreateDelegate(typeof(Action), each); _run = true; Calls = 0;
        _thread = new Thread(() => { while (_run) { call(); Calls++; } }) { IsBackground = true }; _thread.Start();
    }
    public static void Rest() { _run = false; _thread.Join(); }
}
'@
$rounds = 200
for ($round = 0; $round -lt $rounds; $round++) {
    [void](Run $trace 'BeginLevelsTest' @([string]$dir)); $session = Read-Static $trace '_active'
    [void](Run $trace 'Next' @([long]1, [long]0, [long]0))
    $session.GetType().GetField('Started', $own).SetValue($session, [long]([Diagnostics.Stopwatch]::GetTimestamp() - (Mid $biggest) / 1000.0 * $tick))
    [WsPageCheck]::Spin($trace.GetMethod('BeginFrame', $all))
    while ([WsPageCheck]::Calls -lt 50) { }
    [void](Run $trace 'Stop' @('stop'))
    [WsPageCheck]::Rest()
    Must ([int](Read-Static $page '_held') -eq 0) "round $($round): a stop from another thread left a row held down"
}
All-Back 'stops from another thread'
Must ((Snapshot) -eq $before) 'a test wrote a setting'
Start-Sleep -Milliseconds 200; Said | Out-Null
Get-ChildItem -LiteralPath $dir -Filter 'flight-*' | Remove-Item -Force
Write-Host "5. By the clock: each hold holds down its own row and no other, no setting is written; everything is back after the end, a stop, a hot reload, a closed world, a shader reload, a stopped part, a moved row and $rounds stops from another thread"

# ---- 6. the sums, what is said, and the figures beside the rows ------------------------------------------------------------------------
Run $page 'AllFull' | Out-Null
$course = Course
$trials = @(Read-Own $course 'Trials'); $holds = @(Read-Own $course 'Holds')
$plan = $holds | ForEach-Object { [pscustomobject]@{ start = (Read-Own $_ 'Start'); length = (Read-Own $_ 'Length'); first = (Read-Own $_ 'First'); mode = (Read-Own $_ 'Mode'); name = (Read-Own $trials[[int](Read-Own $_ 'Mode')] 'Name') } }
$planFile = Join-Path $dir 'plan.json'
[IO.File]::WriteAllText($planFile, ($plan | ConvertTo-Json -Compress))
# What each row saves, out of the first part of the frame it is judged by. The third saves nothing, the sixth costs a little.
$put = @(0.9, 0.7, 0.0, 0.35, 0.45, -0.4, 1.0, 0.5, 0.3, 0.4, 0.6, 0.55, 0.75, 0.8, 0.65, 0.5)
Must ($put.Count -ge $rows.Count) 'the check has made-up savings for sixteen rows; give it more'
$other = @{}
for ($n = 0; $n -lt $rows.Count; $n++) {
    $card = [int](Read-Own $rows[$n] 'Card'); $part = 0
    while (($card -band (1 -shl $part)) -eq 0) { $part++ }
    $other[[string]($n + 1)] = @($put[$n], $part)
}
$other[[string]($rows.Count + 1)] = @(4.2, 9)
$otherFile = Join-Path $dir 'other.json'
[IO.File]::WriteAllText($otherFile, ($other | ConvertTo-Json -Compress))
function Make([string]$kind, [int]$seed) {
    $file = Join-Path $dir "levels-$kind-$seed.tsv"
    & $node -e "const m=require(process.argv[1]),f=require('node:fs'),j=n=>JSON.parse(f.readFileSync(n,'utf8'));f.writeFileSync(process.argv[4],m.frameTest(process.argv[5],+process.argv[6],j(process.argv[2]),j(process.argv[3]),'levels_test').join('\r\n')+'\r\n')" $maker $planFile $otherFile $file $kind $seed
    Must ($LASTEXITCODE -eq 0) 'the made-up test could not be written'
    $file
}
$mine = Run $sums 'FromCourse' @([string](Make 'plain' 3), $course)
$got = @(Read-Own $mine 'Rows')
Must ($got.Count -eq $rows.Count + 1 -and [string](Read-Own $mine 'Limit') -eq 'the card') 'the sums have another number of rows, or another limit'
for ($n = 0; $n -lt $rows.Count; $n++) {
    Must ((Near $got[$n].Saved $put[$n] 0.25) -and $got[$n].Key -eq $names[$n]) "$($names[$n]): $($got[$n].Saved) saved, $($put[$n]) put in"
    $say = if ($put[$n] -ge 0.3) { 'Saves' } elseif ($put[$n] -eq 0) { 'None' } else { 'Slower' }
    Must ([string]$got[$n].Says -eq $say) "$($names[$n]): $($got[$n].Says), not $say"
}
Must ((Near $got[-1].Saved 4.2 0.4) -and -not $got[-1].OnCard) "all rows together: $($got[-1].Saved), 4.2 put in"
$chat = $mine.GetType().GetMethod('Chat', $own).Invoke($mine, @('x.txt', 'levels complete'))
$joined = $chat -join "`n"
Must ($chat[0] -match '^Performance levels: 20\.\d ms a frame, 50 FPS as set now\.$' -and $chat[2] -match '^All rows at their lowest save 4\.\d\d \+/- \d\.\d\d ms a frame \(\d+ FPS\)\.$' -and $joined -match "Each row at its lowest, by the card's time where it works:" -and $joined -match '\n  0\.\d\d \+/- 0\.\d\d ms  ' -and $joined.Contains(('ms  {0}: {1}' -f (Read-Own $key['perfRain'] 'Label'), (Name 'perfRain' $steps['perfRain']))) -and $joined -match 'The figures now stand beside the rows' -and $joined -notmatch 'nothing changed|of ours') "the chat: $($chat -join ' | ')"
Must (@($chat | Where-Object { $_ -match '^  ' }).Count -eq @($put[0..($rows.Count - 1)] | Where-Object { $_ -ge 0.3 }).Count) "the chat does not give every row's saving: $($chat -join ' | ')"
if ($Show) { $chat; '' }
$table = [string]$mine.GetType().GetMethod('Table', $own).Invoke($mine, @('x.tsv', 'levels complete'))
if ($Show) { $table }
Must ($table -match '^Performance levels of x\.tsv' -and $table -match 'WHAT EACH ROW SAVES AT ITS LOWEST' -and $table -match 'WHAT WAS HELD' -and $table.Contains(('in place of "{0}"' -f (Name 'perfRain' 0))) -and $table -cnotmatch 'Still running|LEFT OUT|Left out|with it off|part off|of ours off') 'the table still speaks of parts left out'
# Beside the rows, and saved.
function Beside([string]$name) { [string](Run $page 'Beside' @($key[$name])) }
Must ((Beside 'perfRain') -eq '' -and [string](Run $page 'Measured' @($key['perfRain'])) -match '^Not measured yet') 'a row has a figure before any test'
Must ($null -eq (Run $page 'Keep' @($mine))) 'the figures could not be saved'
Must ((Beside $names[0]) -match '^saves 0\.[89] ms$' -and (Beside $names[2]) -eq 'no clear gain' -and (Beside $names[5]) -match '^adds 0\.[345] ms$') "beside the rows: $(($names | ForEach-Object { Beside $_ }) -join '; ')"
$shown = ($names | ForEach-Object { (Beside $_) + (Run $page 'Measured' @($key[$_])) }) -join '|'
$page.GetField('_figures', $all).SetValue($null, $null)
Must ((($names | ForEach-Object { (Beside $_) + (Run $page 'Measured' @($key[$_])) }) -join '|') -eq $shown) 'the figures do not come back from the file'
# A test in which a row could not be told keeps the figure it had; one stopped at once keeps them all.
$early = Run $sums 'FromCourse' @([string](Make 'early' 4), $course)
Must (@(Read-Own $early 'Rows' | Where-Object { [string]$_.Says -eq 'Invalid' }).Count -gt 0) 'the test stopped early lost nothing'
[void](Run $page 'Keep' @($early))
Must (@($names | Where-Object { (Beside $_) -eq '' }).Count -eq 0) 'a test stopped early took a figure away'
# With the rows near to nothing, the noise is told all the same.
foreach ($name in $names) { Set-Step $name $steps[$name] }
Set-Step 'perfAir' 0
$course = Course
Must (@(Read-Own $course 'Trials').Count -eq 5) 'one row is not made up to four trials'
Run $page 'AllFull' | Out-Null
Remove-Item -LiteralPath $dir -Recurse -Force
Write-Host "6. The sums: each row's saving found within 0.25 ms, all together within 0.4; the chat gives every row; the figures stand beside the rows and come back from the file"
Write-Host 'PERFORMANCE PAGE CHECK PASSED'
