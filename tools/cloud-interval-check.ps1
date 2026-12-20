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
