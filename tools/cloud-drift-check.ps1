# CPU-only regression for a young dry storm that can travel rapidly upwind.
# Run in a fresh Windows PowerShell process with a staged -PluginDll.
# Log the entire lifetime window, including zero-radius centres. The checks
# cover both the unfiltered path and the intervals above the radius cutoff.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll'),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64'
)
$ErrorActionPreference = 'Stop'
$original = $env:APPDATA
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('ws-drift-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $scratch
try {
    $env:APPDATA = $scratch
    foreach ($name in 'VRage.Math','VRage.Library','VRage','VRage.Game','VRage.Render','VRage.Render11',
        'Sandbox.Common','Sandbox.Game','SpaceEngineers.Game','SharpDX','SharpDX.DXGI','SharpDX.Direct3D11') {
        $null = [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll"))
    }
    $plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $PluginDll).Path))
    $map = $plugin.GetType('WeatherSurfaces.WeatherMap', $true)
    $static = [Reflection.BindingFlags]'Static,Public,NonPublic'
    $instance = [Reflection.BindingFlags]'Instance,Public,NonPublic'
    # Follow WeatherMap.PaceCheck's made-up clock and planet. Select the
    # fourth seed directly so no earlier region or local settings are needed.
    $plugin.GetType('WeatherSurfaces.Sky').GetField('TestRadius').SetValue($null, [float]60000)
    $null = $map.GetMethod('TurnBack', $static).Invoke($null, @())
    $plugin.GetType('WeatherSurfaces.WeatherState').GetField('SkySpeed').SetValue($null, [float]1)
    # This one storm and its bounds were found under the plain full sky. With arms and broken tops another
    # cell stands there: this one no longer drowns in the full sky as it goes, and can be seen all the way.
    foreach ($name in 'ModelArms','ModelBreaks') {
        $look = $plugin.GetType('WeatherSurfaces.WeatherState').GetField($name)
        if ($look) { $look.SetValue($null, [float]0) }
    }
    $null = $plugin.GetType('WeatherSurfaces.Resolved').GetMethod('Fresh').Invoke($null, @())
    $null = $plugin.GetType('WeatherSurfaces.Conditions').GetMethod('Clear').Invoke($null, @())
    $time = [Activator]::CreateInstance($map.GetNestedType('MadeUpTime', 'NonPublic'))
    $model = $map.GetMethod('Unbegun', $static).Invoke($null, @($time))
    $seed = [uint64]::Parse('5638544561464412840')
    $model.GetType().GetField('_seed', $instance).SetValue($model, $seed)
    $time.Seed = $seed
    $map.GetField('_now', $static).SetValue($null, $model)
    $generation = $map.GetField('_generation', $static).GetValue($null)
    if (!$map.GetMethod('Prepared', $instance).Invoke($model, @($generation))) { throw 'Weather preparation failed' }
    $advance = $map.GetMethod('Passes', $instance)
    $take = $map.GetMethod('TestView', $static)
    $null = $advance.Invoke($model, @([double]20))
    $centre = $map.GetMethod('TestStormiest', $static).Invoke($null, @())
    $ruleType = $plugin.GetType('WeatherSurfaces.CellRule', $true)
    $field = [Activator]::CreateInstance($plugin.GetType('WeatherSurfaces.CellField', $true))
    $setType = $plugin.GetType('WeatherSurfaces.CellSet', $true)
    $area = [Activator]::CreateInstance($setType)
    $local = [Activator]::CreateInstance($setType)
    $view = $take.Invoke($null, @())
    try {
        if ($view.Seed -ne $seed) { throw 'Wrong seed' }
        $key = [uint32](($seed -bxor ($seed -shr 32)) -band [uint32]::MaxValue)
        $rule = [Activator]::CreateInstance($ruleType, @($view.LowGround, $view.Depth, $key, [float]1, [float]1))
        $plain = $ruleType.GetMethod('Raining')
        if ($plain.GetParameters().Count -eq 2) { $rule = $plain.Invoke($rule, @([float]1, [float]0)) }
    } finally { $view.Dispose() }

    # Find places the large cells first. The smaller two kinds cannot affect them.
    $anchor = $ruleType.GetMethod('Lattice', $static).Invoke($null, @(31, $rule.Patches(2)))
    $peak = $visible = $both = 0.0
    $worst = $incomingAlong = $bothAlong = [double]::PositiveInfinity
    $pairs = 0
    $fastUpwind = 0
    $previous = $null
    Write-Output 'Step Round Age Radius Rain Wind Speed Along'
    for ($i = 1; $i -le 87; $i++) {
        $null = $advance.Invoke($model, @([double]10))
        if ($i -lt 55) { continue }
        $view = $take.Invoke($null, @())
        try { $field.Make($view, $view.Clock) } finally { $view.Dispose() }
        $rule.Find($field, $centre, [float[]]@(0, 0, 60000), $area)
        $rule.Find($field, $anchor, [float[]]@(0, 0, 100), $local)
        $n = 0
        while ($n -lt $area.Count[2] -and $area.Cells[2][$n].Patch -ne 31) { $n++ }
        if ($n -eq $area.Count[2] -or $local.Count[2] -ne 1) { throw "Missing patch at $i" }
        $cell = $area.Cells[2][$n]
        $check = $local.Cells[2][0]
        if ($check.Patch -ne 31 -or $check.Draw -ne $cell.Draw -or $cell.Way -ne $check.Way) {
            throw "Centre depends on camera or reach at $i"
        }
        $round = if ($i -lt 58) { 5 } else { 6 }
        if ($cell.Round -ne $round -or !($cell.Radius -ge 0) -or !($cell.Age -ge 0 -and $cell.Age -lt 1)) {
            throw "Unexpected lifetime or shape at $i"
        }
        $draw = if ($round -eq 5) { 1501096002 } else { 2513736260L }
        if ($cell.Draw -ne $draw -or !($cell.Rain -ge 0 -and $cell.Rain -lt 0.1)) {
            throw "Expected the original dry patch at $i"
        }
        $wind = $field.Wind($cell.Way)
        $rate = 'handover'
        if ($previous) {
            $dt = $field.Clock - $clock
            if (!($dt -gt 9 -and $dt -lt 11)) { throw "Unexpected elapsed time at $i" }
        }
        if ($i -eq 58 -and !($clock -lt $cell.Born -and $cell.Born -le $field.Clock)) {
            throw "Handover outside the expected interval"
        }
        if ($previous -and $cell.Round -eq $previous.Round) {
            if ($cell.Age -le $previous.Age -or $cell.Draw -ne $previous.Draw -or $cell.Born -ne $previous.Born) {
                throw "Unexpected change within the same lifetime at $i"
            }
            $velocity = ($cell.Way - $previous.Way) * [float]($field.LowGround / $dt)
            $speed = [double]$velocity.Length()
            $along = [VRageMath.Vector3]::Dot($velocity, $wind) / [Math]::Max(1e-6, [double]$wind.Length())
            if ([double]::IsInfinity($speed) -or !([Math]::Abs($along) -le $speed + 0.001)) { throw "Invalid movement at $i" }
            $rate = '{0:F3} {1:F3}' -f $speed, $along
            if ($round -eq 6) {
                $pairs++
                $peak = [Math]::Max($peak, $speed)
                $worst = [Math]::Min($worst, $along)
                if ($cell.Radius -ge 200) {
                    if ($along -lt -2 * $wind.Length()) { $fastUpwind++ }
                    $visible = [Math]::Max($visible, $speed)
                    $incomingAlong = [Math]::Min($incomingAlong, $along)
                    if ($previous.Radius -ge 200) {
                        $both = [Math]::Max($both, $speed)
                        $bothAlong = [Math]::Min($bothAlong, $along)
                    }
                }
            }
        }
        if ($i -ge 56) {
            Write-Output ('{0} {1} {2:F5} {3:F3} {4:F3} {5:F3} {6}' -f $i, $round, $cell.Age, $cell.Radius, $cell.Rain, $wind.Length(), $rate)
        }
        $previous = $cell
        $clock = $field.Clock
    }
    Write-Output ('Round 6 peaks in m/s, all {0:F3}, incoming >=200 m {1:F3}, both >=200 m {2:F3}, minimum along {3:F3}' -f $peak, $visible, $both, $worst)
    Write-Output ('Minimum component along point wind in m/s, incoming >=200 m {0:F3}, both >=200 m {1:F3}' -f $incomingAlong, $bothAlong)
    if ($pairs -ne 29) { throw "Missing same-lifetime intervals" }
    if ($both -le 0) { throw 'No moving pair with both radii at least 200 m' }
    Write-Output "Incoming radius >=200 m with upwind component over twice point wind, $fastUpwind of $pairs unfiltered intervals"
    # Former peaks 172.6 / 135.1 / 119.8 m/s. The wider storm footprint
    # gives 40.4 / 38.9 / 37.3 here. These bounds apply only to this seed.
    if ($fastUpwind -or $peak -gt 45 -or $visible -gt 42 -or $both -gt 41 -or
        $worst -lt -42 -or $incomingAlong -lt -16 -or $bothAlong -lt -16) {
        throw 'Dry motion regressed'
    }
    Write-Output 'CLOUD DRIFT CHECK PASSED'
} finally {
    $env:APPDATA = $original
    Remove-Item -LiteralPath $scratch -Force
}
