# Offline check of the PERFORMANCE page (PerfPage.cs, PerfPage.Use.cs) and of what `/ws test` measures of its rows (FrameTest.cs, FrameSums.cs).
# Needs no game and no graphics card: nothing here draws. Needs Node.js for the made-up recordings (tools\frame-test-flight.js).
#
#   1. As built: a row whose control is not there yet reads as 0 whatever a settings file says, and "Quality against speed" leaves it alone.
#   2. Every row at every step, with all controls taken as there: At and Value, values out of range, and the steps noted once a frame.
#   3. "Quality against speed": what it sets, "own mix", the owner's own steps back at the top, right-click, all through a preset and back.
#   4. What a test takes of the rows: those not at their lowest, those that have waited longest first, as many as there is time for.
#   5. A row held at its lowest: it and no other, from one frame to the next, no setting written, and back when it is let go.
#   6. The sums over made-up recordings, and the figures beside the rows, saved and read back.
#
# The menu's side of it (layout, names, hidden rows) is in tools\menu-check.ps1, the settings' in tools\settings-check.ps1; the test itself is run in tools\one-test-check.ps1.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\perf-page-check.ps1
# The last line is PERFORMANCE PAGE CHECK PASSED, or an error.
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
$page = $plugin.GetType('WeatherSurfaces.PerfPage')
$state = $plugin.GetType('WeatherSurfaces.WeatherState')
$settings = $plugin.GetType('WeatherSurfaces.Settings')
$trace = $plugin.GetType('WeatherSurfaces.PerfTrace')
$sums = $plugin.GetType('WeatherSurfaces.FrameSums')
$test = $plugin.GetType('WeatherSurfaces.FrameTest')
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
Must (@(Run $page 'Trials').Count -eq 0) 'with no control there, a test is to measure rows'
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

# ---- 4. what a test takes of the rows ------------------------------------------------------------------------------------------
function Trials { ,@(Run $page 'Trials') }
function Course-Of([bool]$falling, [double]$most) {      # (told in one breath: PowerShell takes a list apart when a function hands it back)
    $test.GetMethod('For', $all).Invoke($null, [object[]]@($page.GetMethod('Trials', $all).Invoke($null, @()), $falling, $falling, $most))
}
$trials = Trials
Must ($trials.Count -eq $rows.Count) "there are $($trials.Count) rows to measure of $($rows.Count)"
for ($n = 0; $n -lt $rows.Count; $n++) {
    Must ((Read-Own $trials[$n] 'Key') -eq $names[$n] -and (Read-Own $trials[$n] 'Skip') -eq 0 -and (Read-Own $trials[$n] 'Held') -eq $n + 1 -and (Read-Own $trials[$n] 'Card') -eq (Read-Own $rows[$n] 'Card')) "trial $($n + 1) is not about $($names[$n])"
}
$most = [double]$test.GetField('MostMs', $all).GetRawConstantValue()
$course = Course-Of $false $most
$first = @(Read-Own $course 'Trials' | Where-Object { Read-Own $_ 'Key' })
Must ($first.Count -ge 4 -and $first.Count -le $rows.Count -and [double](Read-Own $course 'DurationMs') -le $most) "a test takes $($first.Count) rows in $(Read-Own $course 'DurationMs') ms"
# Rows at their lowest already are not measured.
foreach ($name in $names) { Set-Step $name $steps[$name] }
Must (@(Run $page 'Trials').Count -eq 0) 'with everything at its lowest a row is measured'
$near = $steps['perfWetFar'] - 1; Set-Step 'perfWetFar' $near
$short = Trials
Must ($short.Count -eq 1 -and (Read-Own $short[0] 'Key') -eq 'perfWetFar' -and ([string](Read-Own $short[0] 'Says')).StartsWith(('At "{0}" in place of "{1}". ' -f (Name 'perfWetFar' ($near + 1)), (Name 'perfWetFar' $near)))) 'the one row not at its lowest is not what is measured'
Run $page 'AllFull' | Out-Null
# With the classic clouds, only the rows that act on them.
Write-Static $state 'CloudDrawNew' $false
Must (@(Run $page 'Trials').Count -eq $rows.Count - @($rows | Where-Object { Read-Own $_ 'NearFarOnly' }).Count) 'rows of the near and far clouds are tested with the classic ones'
Write-Static $state 'CloudDrawNew' $true
Write-Host "4. What a test takes: $($first.Count) of $($rows.Count) rows in a dry test of $([Math]::Round([double](Read-Own $course 'DurationMs') / 1000, 1)) s; rows at their lowest are left out"

# ---- 5. held, and let go ------------------------------------------------------------------------------------------------------
Set-Step 'perfAir' 1; Set-Step 'perfSkyLight' $steps['perfSkyLight']      # (one row part of the way down, one at its lowest)
$before = Snapshot
$normal = As-Set
$stamp = [int[]](Run $page 'Steps')
function Same { [bool]$page.GetMethod('Same', $all).Invoke($null, [object[]]@(,$stamp)) }
Must ((Same)) 'the page is not as it was a moment ago'
Run $page 'NextFrame' | Out-Null
foreach ($trial in (Trials)) {
    $key_ = Read-Own $trial 'Key'
    Run $page 'LetGo' | Out-Null
    Run $page 'NextFrame' | Out-Null
    Run $page 'Hold' @([int](Read-Own $trial 'Held')) | Out-Null
    Must ((Works) -eq $normal) "$key_ is held in the middle of a frame"
    Run $page 'NextFrame' | Out-Null
    foreach ($name in $names) {
        $expected = if ($key_ -eq $name) { $steps[$name] } else { Get-Step $name }
        Must ((At $name) -eq $expected) "with $key_ held, $name works at $(At $name), not $expected"
    }
    Must ((Snapshot) -eq $before -and (Same)) "holding $key_ wrote a setting"
}
Run $page 'LetGo' | Out-Null
Run $page 'NextFrame' | Out-Null
Must ((Works) -eq $normal -and [int](Read-Static $page '_held') -eq 0) 'a row is still held after it was let go'
Set-Step 'perfAir' 0
Must (-not (Same)) 'a row that was moved is not noticed'
Set-Step 'perfAir' 1
Write-Static $state 'CloudDrawNew' $false
Must (-not (Same)) 'other clouds are not noticed'
Write-Static $state 'CloudDrawNew' $true
Clear-Frame
Write-Host "5. Held: each row by itself, from one frame to the next, no setting written; all back when it is let go; a row moved by hand is noticed"

# ---- 6. the sums, what is said, and the figures beside the rows ------------------------------------------------------------------------
Run $page 'AllFull' | Out-Null
$course = Course-Of $true ([double]1e9)      # (every row in one course, longer than a test has time for)
$whole = @(Read-Own $course 'Trials')
$list = [Array]::CreateInstance($whole[0].GetType(), $rows.Count + 2)
$list.SetValue($whole[0], 0); $n = 1
foreach ($trial in $whole) { if (Read-Own $trial 'Key') { $list.SetValue($trial, $n++) } }
$list.SetValue($whole[-1], $n)
$arguments = New-Object 'object[]' 1; $arguments[0] = $list
$course = $course.GetType().GetConstructors($own)[0].Invoke($arguments)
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
    & $node -e "const m=require(process.argv[1]),f=require('node:fs'),j=n=>JSON.parse(f.readFileSync(n,'utf8'));f.writeFileSync(process.argv[4],m.frameTest(process.argv[5],+process.argv[6],j(process.argv[2]),j(process.argv[3])).join('\r\n')+'\r\n')" $maker $planFile $otherFile $file $kind $seed
    Must ($LASTEXITCODE -eq 0) 'the made-up test could not be written'
    $file
}
$mine = Run $sums 'FromFile' @([string](Make 'plain' 3), $course)
$got = @(Read-Own $mine 'Rows')
Must ($got.Count -eq $rows.Count + 1 -and [string](Read-Own $mine 'Limit') -eq 'the card') 'the sums have another number of rows, or another limit'
for ($n = 0; $n -lt $rows.Count; $n++) {
    Must ((Near $got[$n].Saved $put[$n] 0.25) -and $got[$n].Key -eq $names[$n]) "$($names[$n]): $($got[$n].Saved) saved, $($put[$n]) put in"
    $say = if ($put[$n] -ge 0.3) { 'Saves' } elseif ($put[$n] -eq 0) { 'None' } else { 'Slower' }
    Must ([string]$got[$n].Says -eq $say) "$($names[$n]): $($got[$n].Says), not $say"
}
Must ((Near $got[-1].Saved 4.2 0.4) -and -not $got[-1].OnCard) "all rows together: $($got[-1].Saved), 4.2 put in"
# Beside the rows, and saved.
function Beside([string]$name) { [string](Run $page 'Beside' @($key[$name])) }
Must ((Beside 'perfRain') -eq '' -and [string](Run $page 'Measured' @($key['perfRain'])) -match '^Not measured yet') 'a row has a figure before any test'
Must ($null -eq (Run $page 'Keep' @($mine))) 'the figures could not be saved'
Must ((Beside $names[0]) -match '^saves 0\.[89] ms$' -and (Beside $names[2]) -eq 'no clear gain' -and (Beside $names[5]) -match '^adds 0\.[345] ms$') "beside the rows: $(($names | ForEach-Object { Beside $_ }) -join '; ')"
$shown = ($names | ForEach-Object { (Beside $_) + (Run $page 'Measured' @($key[$_])) }) -join '|'
$page.GetField('_figures', $all).SetValue($null, $null)
Must ((($names | ForEach-Object { (Beside $_) + (Run $page 'Measured' @($key[$_])) }) -join '|') -eq $shown) 'the figures do not come back from the file'
# Measured rows wait behind those that were not; among the measured the oldest comes first.
$file = Join-Path $dir 'levels-last.txt'
$kept = [IO.File]::ReadAllText($file)
$lines = @($kept -split "`r?`n" | Where-Object { $_ })
$third = $lines[2].Split("`t"); $third[5] = '1 Jan 2026, 00:00'; $lines[2] = $third -join "`t"
[IO.File]::WriteAllText($file, (($lines | Where-Object { $_ -ne $lines[4] }) -join "`r`n") + "`r`n")
$page.GetField('_figures', $all).SetValue($null, $null)
$sorted = Trials
Must ((Read-Own $sorted[0] 'Key') -eq $lines[4].Split("`t")[0] -and (Read-Own $sorted[1] 'Key') -eq $third[0]) "the rows that have waited longest do not come first: $(Read-Own $sorted[0] 'Key'), $(Read-Own $sorted[1] 'Key')"
[IO.File]::WriteAllText($file, $kept)
$page.GetField('_figures', $all).SetValue($null, $null)
# A test in which a row could not be told keeps the figure it had; one stopped at once keeps them all.
$early = Run $sums 'FromFile' @([string](Make 'early' 4), $course)
Must (@(Read-Own $early 'Rows' | Where-Object { [string]$_.Says -eq 'Invalid' }).Count -gt 0) 'the test stopped early lost nothing'
[void](Run $page 'Keep' @($early))
Must (@($names | Where-Object { (Beside $_) -eq '' }).Count -eq 0) 'a test stopped early took a figure away'
Run $page 'AllFull' | Out-Null
Remove-Item -LiteralPath $dir -Recurse -Force
Write-Host "6. The sums: each row's saving found within 0.25 ms, all together within 0.4; those that have waited longest are measured first; the figures stand beside the rows and come back from the file"
Write-Host 'PERFORMANCE PAGE CHECK PASSED'
