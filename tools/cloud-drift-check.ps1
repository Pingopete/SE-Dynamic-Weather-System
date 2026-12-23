# CPU-only regression for large clouds that travel rapidly upwind, or much faster than the wind that carries them.
# Run in a fresh Windows PowerShell process with a staged -PluginDll.
# Every large cell within 60 km of the stormiest place is followed for five minutes, ten seconds at a time, as long as it lives.
# (Until 22 December 2026 it followed one cell of this seed, a young dry storm that the climate since then does not grow.)
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll'),
    [string]$GameBin = 'H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64',
    # Six weathers and not one: at the stormiest place of a single weather it hangs on whether a front stands there. The build of 22 December 2026 that passed with the first of these failed with four of the other five.
    [string[]]$Seeds = @('5638544561464412840', '1111111111111111', '987654321987654321', '4242424242424242424', '777777777777', '31415926535897932')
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
    $allMoves = $allUpwind = 0; $twentieth = $hundredth = 0.0; $worst = 0.0
    foreach ($one in $Seeds) {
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
    $seed = [uint64]::Parse($one)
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
    $last = @{}
    $pairs = $upwind = 0
    $peak = 0.0
    $off = New-Object Collections.Generic.List[double]
    for ($i = 1; $i -le 87; $i++) {
        $null = $advance.Invoke($model, @([double]10))
        if ($i -lt 57) { continue }
        $view = $take.Invoke($null, @())
        try { $field.Make($view, $view.Clock) } finally { $view.Dispose() }
        $rule.Find($field, $centre, [float[]]@(0, 0, 60000), $area)
        $now = @{}
        $dt = $field.Clock - $clock
        for ($n = 0; $n -lt $area.Count[2]; $n++) {
            $cell = $area.Cells[2][$n]
            if ($cell.Radius -lt 200) { continue }
            $now[$cell.Patch] = $cell
            $was = $last[$cell.Patch]
            if (-not $was -or $was.Round -ne $cell.Round -or $was.Born -ne $cell.Born) { continue }
            if (!($dt -gt 9 -and $dt -lt 11) -or $cell.Age -le $was.Age) { throw "Unexpected time or age at $i" }
            $velocity = ($cell.Way - $was.Way) * [float]($field.LowGround / $dt)
            $wind = $field.Wind($cell.Way)
            $speed = [double]$velocity.Length()
            $along = [VRageMath.Vector3]::Dot($velocity, $wind) / [Math]::Max(1e-6, [double]$wind.Length())
            if ([double]::IsNaN($speed) -or [double]::IsInfinity($speed)) { throw "Invalid movement at $i" }
            $pairs++
            $peak = [Math]::Max($peak, $speed)
            $off.Add([double]($velocity - $wind).Length())
            if ($along -lt -1 - 2 * $wind.Length()) { $upwind++ }
        }
        $last = $now
        $clock = $field.Clock
    }
    $off.Sort()
    $at = { param($share) $off[[int][Math]::Floor($share * ($off.Count - 1))] }
    $text = 'Large cells followed: {0} moves of 10 s. Off the wind in m/s: the middling one {1:F1}, 1 in 20 over {2:F1}, 1 in 100 over {3:F1}, the most {4:F1}. Fastest {5:F1}; more than twice the wind against the wind: {6}'
    if ($pairs -lt 500) { throw "Only $pairs moves seen" }
    Write-Output ($text -f $pairs, (& $at 0.5), (& $at 0.95), (& $at 0.99), (& $at 1), $peak, $upwind)
    $allMoves += $pairs; $allUpwind += $upwind; $twentieth += (& $at 0.95) / $Seeds.Count; $hundredth += (& $at 0.99) / $Seeds.Count; $worst = [Math]::Max($worst, (& $at 1))
    }
    Write-Output ('All {0} weathers: 1 in 20 over {1:F1} and 1 in 100 over {2:F1} on the mean, the most {3:F1}, against the wind {4} of {5} moves' -f $Seeds.Count, $twentieth, $hundredth, $worst, $allUpwind, $allMoves)
    # Measured over the six on 22 December: 10.2, 16.7, 42.8 and 30 of 11,968 before the sky between heaps opened. The most of all is one move of one cloud and says little: two builds alike but for two numbers gave 23.8 and 46.7. So the
    # 1 in 100 is what counts, and the most only stops what is absurd (a trial with patches of air drawn by lot had 117.5).
    if ($twentieth -gt 11 -or $hundredth -gt 19 -or $worst -gt 60 -or $allUpwind -gt 0.004 * $allMoves) { throw 'Clouds leave the wind that carries them' }
    Write-Output 'CLOUD DRIFT CHECK PASSED'
} finally {
    $env:APPDATA = $original
    Remove-Item -LiteralPath $scratch -Force
}
