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
    Write-Host 'CLOUD INTERVAL CHECK PASSED'
} finally {
    if ($sha) { $sha.Dispose() }
    $env:APPDATA = $original
    Remove-Item -LiteralPath $scratch -Force
}
