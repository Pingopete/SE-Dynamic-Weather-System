# CPU only. Compare the active records sent to the cloud renderer after reusing an
# interval with a fresh interval for each case. No renderer or game session is started.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll'),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64',
    [switch]$Measure
)
$ErrorActionPreference = 'Stop'

# Dome and Swell are sequential, blittable records. Compare their actual bits, including
# all motion and growth fields. The unused tail of each buffer is deliberately ignored.
function Get-CloudBytes([Array]$records, [int]$count) {
    if ($count -lt 0 -or $count -gt $records.Length) { throw "Invalid record count $count" }
    if (!$count) { return ,([byte[]]::new(0)) }
    $stride = [Runtime.InteropServices.Marshal]::SizeOf($records.GetValue(0))
    $bytes = [byte[]]::new($count * $stride)
    $pin = [Runtime.InteropServices.GCHandle]::Alloc($records, 'Pinned')
    try {
        [Runtime.InteropServices.Marshal]::Copy($pin.AddrOfPinnedObject(), $bytes, 0, $bytes.Length)
    } finally { $pin.Free() }
    return ,$bytes
}

function New-CloudField([int]$scene, [double]$clock) {
    $weather = $scenes.GetMethod('Make').Invoke($null, @($scene, $foot, $right, $radius, $depth))
    if ($null -eq $weather) { throw "Missing weather scene $scene" }
    # The synthetic view was never checked out from the conditions pool.
    $view = $viewConstructor.Invoke(@($weather, $weather, [float]0, $clock, [double]1))
    $field = [Activator]::CreateInstance($fieldType)
    $field.Make($view, $clock)
    return $field
}

function Test-CloudInterval([string]$name, $first, $last, [float[]]$reach, [float]$above) {
    $fresh = [Activator]::CreateInstance($intervalType)
    $fresh.Make($rule, $first, $last, $foot, $reach, $above)
    $reused.Make($rule, $first, $last, $foot, $reach, $above)
    # The prefiltered list must match a fresh scan and preserve tie order.
    $charged = $intervalType.GetField('Charged', [Reflection.BindingFlags]'NonPublic,Instance').GetValue($reused)
    foreach ($k in 1,2) {
        $cursor = 0
        $cellsA = $reused.A.Cells[$k]
        $cellsB = $reused.B.Cells[$k]
        $n = [Math]::Min($reused.A.Count[$k], $reused.B.Count[$k])
        for ($j = 0; $j -lt $n; $j++) {
            if ([Math]::Max($cellsA[$j].Charge, $cellsB[$j].Charge) -lt [float]0.03) { continue }
            if ($cursor -ge $charged[$k].Count -or $charged[$k][$cursor] -ne $j) { throw "$name storm order changed at $k/$j" }
            $cursor++
        }
        if ($cursor -ne $charged[$k].Count) { throw "$name stale storm candidates" }
    }
    foreach ($kind in 'Dome', 'Swell', 'Anvil') {
        $count = $kind + 'Count'
        $buffer = $kind + 's'
        if ($fresh.$count -ne $reused.$count) {
            throw "$name $count changed from $($fresh.$count) to $($reused.$count)"
        }
        $expected = Get-CloudBytes $fresh.$buffer $fresh.$count
        $actual = Get-CloudBytes $reused.$buffer $reused.$count
        if (![Linq.Enumerable]::SequenceEqual($expected, $actual)) { throw "$name $buffer differ" }
        if ($Measure) { Write-Host "$name $kind $([BitConverter]::ToString($sha.ComputeHash($actual)))" }
    }
    Write-Host "$name  domes $($reused.DomeCount)  swells $($reused.SwellCount)  anvils $($reused.AnvilCount)"
}

$original = $env:APPDATA
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('ws-cloud-interval-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
try {
    $env:APPDATA = $scratch
    $sha = $null
    if ($Measure) {
        # Run in a fresh Windows PowerShell process for each DLL. These counts include all worker threads.
        [AppDomain]::MonitoringIsEnabled = $true
        $sha = [Security.Cryptography.SHA256]::Create()
    }
    # ConditionScenes references Sky.TestSceneClock, so the CLR also needs the SharpDX types.
    foreach ($assembly in 'VRage.Math', 'SharpDX', 'SharpDX.DXGI', 'SharpDX.Direct3D11') {
        [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$assembly.dll")) | Out-Null
    }
    $plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $PluginDll).Path))
    $scenes = $plugin.GetType('WeatherSurfaces.ConditionScenes', $true)
    $viewConstructor = $plugin.GetType('WeatherSurfaces.ConditionsView', $true).GetConstructors('Instance,NonPublic')[0]
    $fieldType = $plugin.GetType('WeatherSurfaces.CellField', $true)
    $intervalType = $plugin.GetType('WeatherSurfaces.CloudInterval', $true)
    $ruleType = $plugin.GetType('WeatherSurfaces.CellRule', $true)
    $foot = [VRageMath.Vector3]::UnitZ
    $right = [VRageMath.Vector3]::UnitX
    $radius = [float]60000
    $depth = [float]5700
    $rule = [Activator]::CreateInstance($ruleType, @($radius, $depth, [uint32]20261219, [float]1, [float]1))
    $reused = [Activator]::CreateInstance($intervalType)
    $wide = [float[]]@(8000, 20000, 40000)
    # Built-in scenes 10 (thunderstorms) and 1 (clear). Include changing weather
    # within one interval, a case with no nearby patches, and a return to full load.
    $storm = New-CloudField 10 100000
    $later = New-CloudField 10 100060
    $clear = New-CloudField 1 100120
    # One 740 m gust affects a small heap much more than a 6 km storm.
    # A sustained flow over the whole region should still move all three.
    $weather = $scenes.GetMethod('Make').Invoke($null, @([int]10, $foot, $right, $radius, $depth))
    $conditions = $plugin.GetType('WeatherSurfaces.Conditions', $true)
    $width = $conditions.GetField('Wide').GetValue($null)
    $x = [int]($width * 3 / 4)
    $y = [int]($width / 4)
    $point = $conditions.GetMethod('Way').Invoke($null, @($x, $y))
    $testField = [Activator]::CreateInstance($fieldType)
    $cells = $weather.Cells
    [Array]::Clear($cells, 0, $cells.Length)
    $i = $x + $y * $width
    $one = $cells[$i]
    $one.WindE = 16
    $cells[$i] = $one
    # Reuse the field across planets, including both the raw and reduced grids.
    foreach ($low in 60000, 120000, 180000, 600000, 12000, 60000) {
        $weather.LowGround = $low
        $view = $viewConstructor.Invoke(@($weather, $weather, [float]0, [double]100000, [double]1))
        $testField.Make($view, 100000)
        $local = $testField.Wind($point)
        $small = $testField.Transport($point, 0)
        $medium = $testField.Transport($point, 1)
        $large = $testField.Transport($point, 2)
        if ($small -ne $local -or [Math]::Abs($local.Length() - 9) -gt 0.001) { throw 'Local wind changed' }
        if (!($large.Length() -gt 0 -and $large.Length() -le $medium.Length() -and $medium.Length() -le $small.Length())) {
            throw "Wrong transport scale for $low"
        }
        if ($low -eq 600000 -and ($medium -ne $small -or $large -ne $small)) { throw 'Coarse planet retained a previous grid' }
        if ($low -eq 60000 -and !($large.Length() -gt 0 -and $large.Length() -lt 0.12 -and
            $medium.Length() -gt $large.Length() -and $medium.Length() -lt 0.6)) { throw 'Local gust moved a whole storm' }
    }
    $one.WindE = -16
    for ($j = $y - 16; $j -lt $y + 16; $j++) {
        for ($k = -16; $k -lt 16; $k++) {
            $cells[$j * $width + $x + $k] = $one
            $cells[$j * $width + (($width + $k) % $width)] = $one
        }
    }
    $testField.Make($view, 100000)
    for ($kind = 0; $kind -lt 3; $kind++) {
        if (!($testField.Transport($point, $kind).X -gt 15.9)) { throw 'Lost the regional wind reversal' }
        $east = $testField.Transport([VRageMath.Vector3]::new(-1, 0, 0.000001), $kind)
        $west = $testField.Transport([VRageMath.Vector3]::new(-1, 0, -0.000001), $kind)
        if (!($east.Z -gt 15.9 -and ($east - $west).Length() -lt 0.001)) { throw 'Wind jumps at date line' }
    }
    Write-Host 'Transport wind passed local gust, planet size, date line and regional reversal checks'
    # A narrow band of wind crossing each pole must give the same storm
    # vector from any longitude, even after averaging into 8 x 8 blocks.
    [Array]::Clear($cells, 0, $cells.Length)
    $height = [int]($cells.Length / $width)
    for ($j = 0; $j -lt 8; $j++) {
        for ($k = -4; $k -lt 4; $k++) {
            $one.WindE = -16
            $cells[$j * $width + $x + $k] = $one
            $one.WindE = 16
            $cells[($height - 1 - $j) * $width + $x + $k] = $one
        }
    }
    $testField.Make($view, 100000)
    foreach ($sign in -1, 1) {
        $a = $testField.Transport([VRageMath.Vector3]::new(0, $sign, 0.000001), 2)
        $b = $testField.Transport([VRageMath.Vector3]::new(0, $sign, -0.000001), 2)
        if (!(($a - $b).Length() -lt 0.001 -and [Math]::Abs($a.X * $sign - 128.0 / $width) -lt 0.001)) {
            throw "Inconsistent storm wind at pole $sign"
        }
    }

    # On a compressed row a single coarse column reaches across the date
    # line. At the equator the same gust stays inside the original footprint.
    [Array]::Clear($cells, 0, $cells.Length)
    $one.WindE = -16
    for ($j = 0; $j -lt $height; $j++) {
        for ($k = 0; $k -lt 8; $k++) { $cells[$j * $width + $k] = $one }
    }
    $testField.Make($view, 100000)
    $high = $conditions.GetMethod('Way').Invoke($null, @(($width - 12), 20))
    $low = $conditions.GetMethod('Way').Invoke($null, @(($width - 12), $y))
    if (!($testField.Transport($high, 2).Z -gt 0.5 -and $testField.Transport($low, 2).Length() -eq 0 -and
        $testField.Wind($high).Length() -eq 0 -and $testField.Transport($high, 1).Length() -eq 0)) {
        throw 'Unexpected reach of storm wind across the date line'
    }
    Write-Host 'Storm wind passed pole and high-latitude footprint checks'
    # Keep the east-west gradient fixed. Weak lift should have the same
    # pull below the cell sizing floor, without changing the sampled rise.
    [Array]::Clear($cells, 0, $cells.Length)
    $one = $cells[0]
    for ($j = $y - 1; $j -le $y + 1; $j++) {
        for ($k = 2; $k -le 10; $k++) {
            $one.Rising = 1
            $cells[$j * $width + $x + $k] = $one
        }
    }
    foreach ($rise in 0.0, 0.2, 0.7) {
        $one.Rising = [float]$rise
        for ($j = $y - 1; $j -le $y + 1; $j++) {
            for ($k = -1; $k -le 1; $k++) { $cells[$j * $width + $x + $k] = $one }
        }
        $testField.Make($view, 100000)
        $sample = $cells[0]
        $pullE = $pullN = [float]0
        $testField.At($point, [ref]$sample, [ref]$pullE, [ref]$pullN)
        if (!([Math]::Abs($sample.Rising - $rise) -lt 0.00001 -and $pullE -gt 0)) { throw 'Invalid lift sample' }
        if ($rise -eq 0) { $weak = $pullE }
        if ($rise -eq 0.2 -and [Math]::Abs($pullE / $weak - 1) -gt 0.001) { throw 'Weak lift amplified the pull' }
        if ($rise -eq 0.7 -and !($pullE -lt $weak)) { throw 'Lost the response to stronger lift' }
    }
    Write-Host 'Lift passed weak and strong updraft checks'
    Test-CloudInterval 'storm' $storm $later $wide 1900
    if (!$reused.DomeCount -or !$reused.SwellCount -or !$reused.AnvilCount) { throw 'Storm did not exercise all three buffers' }
    # At a handover the replacement can be far from its predecessor. Check
    # that the same lookup used by rain finds it, and that both parts move.
    $births = 0
    $moving = 0
    $near = [int[]]::new(512)
    for ($kind = 0; $kind -lt 3; $kind++) {
        $index = $reused.A.Of($kind)
        for ($i = 0; $i -lt $reused.A.Count[$kind]; $i++) {
            $a = $reused.A.Cells[$kind][$i]
            $b = $reused.B.Cells[$kind][$i]
            if ($a.Round -eq $b.Round) { continue }
            $births++
            $got = $index.Near($b.Way, $near)
            if ([Array]::IndexOf($near, $i, 0, $got) -lt 0) { throw "Birth missing from lookup $kind / $i" }
            foreach ($node in $a, $b) {
                $old = $node.Round -eq $a.Round
                $at = if ($old) { $reused.From } else { $reused.To }
                $source = if ($old) { $storm } else { $later }
                $wind = $source.Transport($node.Way, $kind)
                if (($node.Drift * $radius - $wind).Length() -gt 1e-5) { throw 'Handover wind differs from transport' }
                $mid = ($a.Ends + $at) / 2.0
                $sample = $reused.At($kind, $i, $mid)
                if ($sample.Round -ne $node.Round) { throw 'Wrong cell at midpoint' }
                $expected = [VRageMath.Vector3]::Normalize($node.Way + $node.Drift * [float]($mid - $at))
                if (($sample.Way - $expected).Length() -gt 1e-6) { throw 'Midpoint motion differs' }
                if (($node.Way - $expected).Length() -gt 1e-5) { $moving++ }
            }
        }
    }
    if (!$births -or !$moving) { throw 'Scene did not exercise lifetime handovers' }
    Write-Host "Found $births replacement cells, verified $moving moving half intervals"
    Test-CloudInterval 'clearing' $later $clear @(2500, 5000, 10000) 30000
    Test-CloudInterval 'empty' $storm $later @(0, 0, 0) 1900
    if ($reused.DomeCount -or $reused.SwellCount -or $reused.AnvilCount) { throw 'Expected no patches' }
    Test-CloudInterval 'storm again' $storm $later $wide 1900
    if ($Measure) {
        for ($i = 0; $i -lt 4; $i++) { $reused.Make($rule, $storm, $later, $foot, $wide, 1900) }
        $domain = [AppDomain]::CurrentDomain
        $start = $domain.MonitoringTotalAllocatedMemorySize
        for ($i = 0; $i -lt 20; $i++) { $reused.Make($rule, $storm, $later, $foot, $wide, 1900) }
        $size = ($domain.MonitoringTotalAllocatedMemorySize - $start) / 20
        Write-Host "Managed bytes per interval over 20 warmed runs $size"
    }
    # Stress the visible response with a full change of weather inside ten
    # seconds. Keep the patch identifiers and weather clock across rebuilds.
    $following = $intervalType.GetMethod('MakeFollowing', [Reflection.BindingFlags]'NonPublic,Instance')
    $first = [Activator]::CreateInstance($intervalType)
    $next = [Activator]::CreateInstance($intervalType)
    $range = [float[]]@(0, 0, 40000)
    $storm.Clock = 100000
    $clear.Clock = 100010
    $first.Make($rule, $storm, $clear, $foot, $range, 1800)
    $before = $first.A.Cells[2]
    $after = $first.B.Cells[2]
    $towers = $caps = 0
    $example = -1
    $drawAnvil = $rule.GetType().GetMethod('DrawAnvil', [Reflection.BindingFlags]'NonPublic,Instance')
    $attached = 0
    $largestMove = 0
    for ($i = 0; $i -lt $first.A.Count[2]; $i++) {
        $a = $before[$i]
        $b = $after[$i]
        if ($a.Round -ne $b.Round) {continue}
        if ($a.Height -gt 2500 -and $a.Radius -gt 700 -and ($a.Way - $foot).Length() * $radius -lt 22000) {
            $towers++
            if ($example -lt 0 -or $a.Height -gt $before[$example].Height) {$example = $i}
            if ($b.Height -lt $a.Height - 381 -or $b.Radius -lt $a.Radius - 177) {throw 'Sudden tower loss'}
        }
        if ($a.OwnAnvil.Amount -gt 0.3) {
            $caps++
            if ($drawAnvil) {
                $cap = $drawAnvil.Invoke($rule,@($a))
                $move = ($cap.Way - $a.OwnAnvil.Way).Length() * $radius
                if ($cap.Radius -ne $a.OwnAnvil.Radius -or $cap.Top -ne $a.OwnAnvil.Top -or
                    $cap.Amount -ne $a.OwnAnvil.Amount -or $cap.Stretch -ne $a.OwnAnvil.Stretch) {throw 'Changed the broad cap or tail'}
                if ($cap.Core -gt 0) {
                    if ($cap.Core -gt 0.561 * $a.Radius -or $move -gt 1.13 * $a.Radius) {throw 'Shoulder exceeds the supporting column'}
                    $attached++
                    $largestMove = [Math]::Max([double]$move,[double]$largestMove)
                    $collapsed = $before.GetValue($i)
                    $collapsed.Height = 0
                    $old = $drawAnvil.Invoke($rule,@($collapsed))
                    if ($old.Core -ne 0 -or $old.Amount -ne $cap.Amount) {throw 'Detached cap did not keep its ice and lose its shoulder'}
                }
            }
            if ($b.OwnAnvil.Amount -lt $a.OwnAnvil.Amount - 0.067) {throw 'Sudden anvil loss'}
        }
    }
    if (!$towers -or !$caps) {throw 'No mature cells to measure'}
    if ($drawAnvil) {
        if (!$attached -or $largestMove -lt 1) {throw 'No attached anvil with a measurable lean correction'}
        Write-Host ("{0} shoulders attached, largest alignment correction {1:F1} m. All {2} caps kept radius, altitude, amount and stretch." -f $attached,$largestMove,$caps)
    }
    Write-Host ("10 s clearing, {0} towers and {1} anvils. Tallest {2:F0} -> {3:F0} m, radius {4:F0} -> {5:F0} m" -f $towers,$caps,$before[$example].Height,$after[$example].Height,$before[$example].Radius,$after[$example].Radius)
    # The same clearing over the small and the medium clouds: held to the pace of rising air as a rule, there at once while a moved control is being shown.
    $keeps = [Activator]::CreateInstance($intervalType)
    $loose = [Activator]::CreateInstance($intervalType)
    $null = $following.Invoke($keeps, @($rule,$storm,$clear,$foot,$wide,[float]1900,$null,$false))
    $null = $following.Invoke($loose, @($rule,$storm,$clear,$foot,$wide,[float]1900,$null,$true))
    foreach ($kind in 0,1) {
        $were = $keeps.A.Cells[$kind]; $held = $keeps.B.Cells[$kind]; $free = $loose.B.Cells[$kind]; $stood = $still = $gone = 0
        for ($i = 0; $i -lt $keeps.A.Count[$kind]; $i++) {
            if ($were[$i].Round -ne $held[$i].Round -or $were[$i].Radius -lt 150 -or $were[$i].Age -gt 0.7) {continue}
            $stood++
            if ($held[$i].Radius -gt 0.5 * $were[$i].Radius) {$still++}
            if ($free[$i].Radius -lt 0.5 * $were[$i].Radius) {$gone++}
        }
        Write-Host ("Kind {0}: of {1} clouds {2} still stand as the air clears, and {3} have gone where a control was moved" -f $kind,$stood,$still,$gone)
        if ($stood -lt 5 -or $still -lt 0.9 * $stood -or $gone -lt 0.5 * $stood) {throw 'The smaller clouds are not held to their pace, or are when a control was moved'}
    }
    $moved = [VRageMath.Vector3]::Normalize($foot + $right * [float]0.02)
    $clear.Clock = 100006
    $dry = New-CloudField 1 100016
    $null = $following.Invoke($next, @($rule,$clear,$dry,$moved,$range,[float]8000,$first,$false))
    $wanted = $first.At(2,$example,100006)
    $got = $next.A.Cells[2] | Select-Object -First $next.A.Count[2] | Where-Object {$_.Patch -eq $wanted.Patch} | Select-Object -First 1
    if (!$got -or $got.Round -ne $wanted.Round -or [Math]::Abs($got.Height-$wanted.Height) -gt 0.01 -or [Math]::Abs($got.Radius-$wanted.Radius) -gt 0.01) {throw 'Storm changed across camera move'}
    $null = $following.Invoke($first, @($rule,$clear,$dry,$moved,$range,[float]8000,$next,$false))
    $gotIndex = [Array]::IndexOf($next.A.Cells[2],$got)
    if ($first.A.Cells[2][$gotIndex].Height -ne $got.Height) {throw 'Paused time still changed the storm'}
    # Reuse the same buffers until the storm has genuinely cleared.
    foreach ($tick in 1..32) {
        $clear.Clock = 100006 + $tick * 10
        $dry.Clock = $clear.Clock + 10
        $null = $following.Invoke($next, @($rule,$clear,$dry,$moved,$range,[float]8000,$first,$false))
        $first,$next = $next,$first
    }
    if ($first.DomeCount -or $first.AnvilCount) {throw 'Residual storm after sustained clearing'}
    $clear.Clock = $dry.Clock
    $storm.Clock = $clear.Clock + 10
    $null = $following.Invoke($next, @($rule,$clear,$storm,$moved,$range,[float]8000,$first,$false))
    $highest = 0.0
    for ($i = 0; $i -lt $next.B.Count[2]; $i++) {
        $a=$next.A.Cells[2][$i]
        $b=$next.B.Cells[2][$i]
        if ($a.Round -eq $b.Round) {
            $highest = [Math]::Max([double]$b.Height,$highest)
            if ($b.Height -gt 381 -or $b.Radius -gt 177 -or $b.OwnAnvil.Amount -gt 0.067) {throw 'Sudden storm birth'}
        }
    }
    if ($highest -lt 1) {throw 'Storm did not start growing'}
    Write-Host ("Moved and paused handovers preserved the tracked tower. Cleared fully by 320 s. Ten seconds of regrowth reached {0:F0} m." -f $highest)
    # A jumped or rewound clock must start at the new atmosphere immediately.
    $clear.Clock -= 1000
    $dry.Clock = $clear.Clock + 10
    $null = $following.Invoke($first, @($rule,$clear,$dry,$moved,$range,[float]8000,$next,$false))
    if ($first.DomeCount -or $first.AnvilCount) {throw 'Rewind leaked a storm'}
    $ice = $plugin.GetType('WeatherSurfaces.WeatherMap').GetMethod('AdvanceCirrus',[Reflection.BindingFlags]'NonPublic,Static')
    $air = [Array]::CreateInstance($plugin.GetType('WeatherSurfaces.Condition'),1)
    $history = [VRageMath.Vector3[]]::new(1)
    $c = $air[0]
    $c.Top=9000; $c.HighBase=6500; $c.HighDeep=300; $c.High=0; $c.Low=0.25
    $air[0]=$c
    $null = $ice.Invoke($null,@($air,$history,[double]::NaN))
    $c.High=1; $c.HighDeep=1400; $c.HighBase=7300
    foreach ($seconds in 0,10,140) {
        $air[0]=$c
        $null = $ice.Invoke($null,@($air,$history,[double]$seconds))
        $amount=$air[0].High
        if ($air[0].Low -ne 0.25 -or ($seconds -eq 0 -and $amount -ne 0) -or ($seconds -eq 10 -and ($amount -le 0 -or $amount -gt 0.067))) {throw 'Cirrus timing or low cover changed'}
        Write-Host ("Cirrus after +{0} s, cover {1:P2}, base {2:F1} m, depth {3:F1} m" -f $seconds,$amount,$air[0].HighBase,$air[0].HighDeep)
    }
    if ([Math]::Abs($amount - (1-[Math]::Exp(-1))) -gt 0.0001) {throw 'Time-step dependent response'}
    $c.High=0; $air[0]=$c
    $null = $ice.Invoke($null,@($air,$history,[double]10))
    if ($air[0].High -lt 0.58 -or $air[0].High -ge $amount) {throw 'Cirrus vanished or stayed fixed'}
    Write-Host ("Ten more seconds with a clear target, cover {0:P2}" -f $air[0].High)
    Write-Host 'CLOUD INTERVAL CHECK PASSED'
} finally {
    if ($sha) { $sha.Dispose() }
    $env:APPDATA = $original
    Remove-Item -LiteralPath $scratch -Force
}
