# Offline check of the one record of which planet the plugin is on (Planets.cs). Run after building; the game is not
# needed, nothing is drawn and no shader is compiled.
#
# It prints and checks four things:
#   - the made-up planet's record at four sizes (the record the offline pictures are drawn from: tools\storm-check.ps1),
#     whose figures at 60 km must be the ones the pictures have always used;
#   - what a planet makes of the settings (PlanetFactors in Resolved.cs): how deep its weather is at sizes from 10 km to
#     the Earth's; exactly 1 on the stock planet, and on one hardly different from it; a figure for the planet's air that
#     is wild or missing held, and said to be; the owner's Weather depth; and every setting as used being the setting as
#     it is set times the one factor its mark names, no more and no less, at four sizes;
#   - how far the planet's average radius is from its low ground, over it or UNDER it (which says how far the game draws
#     far ground from where it stands, and which way): in the status line, and as the weather model hands it to the sky;
#   - the two roles (the planet whose sky is drawn, the body the camera stands on) as the rule gives them for a camera
#     taken through a list of places about a made-up planet with air and an airless moon beside it: on the ground,
#     20 km and 100 km up, on the moon, 5, 5.5 and 7 radii out, and back on the ground;
#   - no air, no weather (NoAirCheck.cs): a table of made-up places with the answer expected at each - the stock planet, its
#     airless moon at several distances, a moon with air of its own, Triton, planets whose definitions leave fields out, deep
#     space - and at every one of them what each part that lets something fall, land, lie, blow, flash or sound makes of the
#     hardest weather set by hand; and how much air there is over a planet's ground against the stock planet;
#   - planets seen from far off (FarPlanetsCheck.cs): how much of the sky planet's air and cloud is ours and how much the game's
#     at 4 to 20 radii; flights out and from one planet to another, a frame at a time, with no jump in either share; which of the
#     game's atmospheres is the sky planet's with two in view; the game's cloud layers thinned and put back; a fault in the part;
#   - that nothing in the sources has gone back to asking the game's own air, or the strength as it is set, where it should
#     be asking whether there is air here for weather.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\planet-check.ps1
# The last line is PLANET CHECK PASSED or PLANET CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64"
)

$ErrorActionPreference = "Stop"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The game's assemblies are found by compiled code, not by a script block (see tools\storm-check.ps1 for why).
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsTestResolver {
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        if (Cache.TryGetValue(name, out a)) return a;
        Cache[name] = null;
        string p = Path.Combine(Bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
        return a; }; }
}
"@
[WsTestResolver]::Bin = $GameBin
[WsTestResolver]::Install()
[Reflection.Assembly]::LoadFrom((Join-Path $GameBin "VRage.Math.dll")) | Out-Null
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$planets = $plugin.GetType("WeatherSurfaces.Planets")
$sky = $plugin.GetType("WeatherSurfaces.Sky")
if ($planets -eq $null) { Write-Output "PLANET CHECK FAILED: this build has no Planets."; exit 1 }

$faults = 0
function Must([bool]$holds, [string]$what) {
    if ($holds) { Write-Output "  ok     $what" } else { $script:faults++; Write-Output "  FAULT  $what" }
}

Write-Output "The made-up planet's record:"
$inv = [Globalization.CultureInfo]::InvariantCulture
foreach ($radius in 10000, 60000, 250000, 1000000) {
    $sky.GetField("TestRadius", $all).SetValue($null, [float]$radius)
    $frame = $planets.GetMethod("MadeUp", $all).Invoke($null, $null)
    $line = $planets.GetMethod("Line", $all).Invoke($null, $null)
    Write-Output "  $line"
    $facts = $frame.GetType().GetField("Sky", $all).GetValue($frame)
    $get = { param($o, $n) $o.GetType().GetField($n, $all).GetValue($o) }
    $low = & $get $frame "LowGround"; $span = & $get $facts "Span"; $limit = & $get $facts "AirLimit"; $min = & $get $facts "MinRadius"; $avg = & $get $facts "Radius"
    Write-Output ("    low ground {0}, lowest {1}, average {2}, relief {3}, air ends {4} m up, air halfway up {5}, gravity at the ground {6} g" -f $low.ToString("R", $inv), $min.ToString("R", $inv), $avg.ToString("R", $inv), $span.ToString("R", $inv), $limit.ToString("R", $inv),
        $facts.GetType().GetMethod("DensityAt", $all).Invoke($facts, @([double]($avg + $limit / 2))).ToString("0.000", $inv), $facts.GetType().GetMethod("GravityAt", $all).Invoke($facts, @([double]$avg)).ToString("0.000", $inv))
    Must ($low -eq [float]$radius -and $min -eq [float]$radius -and $avg -eq [float]$radius) "at $radius m the low ground, the lowest ground and the average radius are all $radius m (what the pictures took from Sky.TestRadius)"
    Must ($span -eq [float]7000) "at $radius m the relief is 7000 m (what the model's check always had)"
    if ($radius -eq 60000) { Must ([Math]::Abs($limit - 14400) -lt 0.01) "at 60 km the air ends 14,400 m up, as the game ends it on its 60 km Earth-like planet" }
}
$sky.GetField("TestRadius", $all).SetValue($null, [float]60000)

Write-Output "What a planet makes of the settings:"
$factorsOf = $plugin.GetType("WeatherSurfaces.PlanetFactors"); $frameType = $plugin.GetType("WeatherSurfaces.PlanetFrame")
$resolved = $plugin.GetType("WeatherSurfaces.Resolved"); $settings = $plugin.GetType("WeatherSurfaces.Settings"); $state = $plugin.GetType("WeatherSurfaces.WeatherState")
$nowField = $planets.GetField("_now", $all)
# A planet of the radius asked for, made as the stock one is, with whatever is said of it changed.
function Planet([double]$radius, [hashtable]$but = @{}) {
    $facts = $planets.GetMethod("MadeUpFacts", $all).Invoke($null, @([float]$radius, [float]7000, [float]1, [float]1))
    foreach ($name in $but.Keys) { $f = $facts.GetType().GetField($name, $all); $f.SetValue($facts, [Convert]::ChangeType($but[$name], $f.FieldType, $inv)) }
    $frame = [Activator]::CreateInstance($frameType, $true)
    $frameType.GetField("Sky", $all).SetValue($frame, $facts)
    return $frame
}
function Factors($frame, [double]$wished = 1) { return $factorsOf.GetMethod("For", $all).Invoke($null, @($frame, [float]$wished)) }
function Part($factors, [string]$name) { return $factorsOf.GetField($name, $all).GetValue($factors) }
# What the menu says of it, with the planet put in place as the one the plugin is on.
function Says($frame) { $nowField.SetValue($null, $frame); $resolved.GetMethod("Fresh", $all).Invoke($null, $null) | Out-Null; return [string]$factorsOf.GetMethod("Line", $all).Invoke($null, $null) }

$kept = $nowField.GetValue($null)
foreach ($pair in @(@(10000, 0.206349), @(30000, 0.565217), @(60000, 1.0), @(120000, 1.625), @(250000, 2.407407), @(500000, 3.095238), @(1000000, 3.611111), @(6371000, 4.201))) {
    $radius = $pair[0]; $wanted = $pair[1]
    $f = Factors (Planet $radius)
    $own = Part $f "Own"; $depth = Part $f "AirDepth"; $less = Part $f "AirDepthLess"; $per = Part $f "PerMetre"
    Must ([Math]::Abs($own - $wanted) -lt 0.0005 -and $depth -eq $own -and $less -eq [Math]::Min($depth, [float]1) -and [Math]::Abs($per * $depth - 1) -lt 1e-6) (
        "at {0} km the weather is {1} times as deep as on the stock planet (finest sizes x{2}, cloud and haze for each metre x{3})" -f ($radius / 1000), $own.ToString("0.000", $inv), $less.ToString("0.000", $inv), $per.ToString("0.000", $inv))
}
$same = "AirDepth", "AirDepthLess", "PerMetre", "Own", "Horizon", "Relief", "Fall"
function AllOne($f) { foreach ($name in $same) { if ((Part $f $name) -ne [float]1) { return $false } }; return $true }
Must (AllOne (Factors (Planet 60000))) "on the stock planet every factor of a setting is exactly 1"
Must (AllOne (Factors (Planet 60000 @{ SurfaceGravity = 0.9; Level = "Freeze" }))) "and on one like the game's Mars (as large, 0.9 g, freezing)"
Must (AllOne (Factors (Planet 60000 @{ SurfaceGravity = 1.1 }))) "and on one like the game's Alien planet (as large, 1.1 g)"
Must (AllOne (Factors ([Activator]::CreateInstance($frameType, $true)))) "and with no planet with air near"
$f = Factors (Planet 60000) 2
Must ((Part $f "AirDepth") -eq [float]2 -and (Part $f "AirDepthLess") -eq [float]1 -and (Part $f "PerMetre") -eq [float]0.5 -and (Part $f "Own") -eq [float]1) "the owner's Weather depth at 2 makes the stock planet's weather twice as deep, and is not taken for the planet's own"
Must ((Part (Factors (Planet 60000) 0) "AirDepth") -eq [float]0.05) "at 0 there is still a twentieth of it, and nothing is divided by nothing"

# The tops of the tallest storms stay under where the game's air ends (PlanetFactors.Deepest). Each case: the radius, where the game ends the air, how far the low ground
# is over the average radius (none: not measured yet), the owner's Weather depth, and whether the depth has to be held for it.
$tallest = [double]$resolved.GetMethod("TallestAsSet", $all).Invoke($null, $null)
Write-Output ("  (the tallest storm by the built-in settings stands {0} m high on the stock planet)" -f $tallest.ToString("#,0", $inv))
foreach ($case in @(@(10000, 2400, $null, 1, $false), @(10000, 2400, 118, 1, $false), @(10000, 2400, 118, 2, $true), @(30000, 7200, 350, 1, $false), @(60000, 14400, 710, 1, $false), @(60000, 14400, 710, 2, $false),
        @(1000000, 240000, 12000, 2, $false), @(30000, 1600, -300, 1, $false), @(30000, 1080, 0, 1, $true), @(30000, 1080, 0, 0.5, $false), @(60000, 2160, 0, 1, $true), @(250000, 8750, 0, 1, $true))) {
    $frame = Planet $case[0] @{ AirLimit = $case[1] }
    if ($case[2] -ne $null) { $frameType.GetField("LowGround", $all).SetValue($frame, [float]($case[0] + $case[2])); $frameType.GetField("GroundKnown", $all).SetValue($frame, $true) }
    $f = Factors $frame $case[3]; $depth = [double](Part $f "AirDepth"); $asked = [double](Part $f "Own") * $case[3]
    $tops = $depth * $tallest + $(if ($case[2] -ne $null) { $case[2] } else { 0 })
    Must (($tops -lt $case[1]) -and ($case[4] -eq ($depth -lt $asked - 0.0005)) -and ($case[4] -or [Math]::Abs($depth - $asked) -lt 1e-6)) (
        "{0} km, air to {1} m over the average radius, low ground {2}, Weather depth {3}: storms to {4} m over the average radius, weather x{5}{6}" -f ($case[0] / 1000), $case[1], $(if ($case[2] -ne $null) { "at $($case[2]) m" } else { "not measured yet" }), $case[3],
            $tops.ToString("0", $inv), $depth.ToString("0.000", $inv), $(if ($case[4]) { " and not x" + $asked.ToString("0.000", $inv) } else { "" }))
}
# (The old weather's sliders, the lowest cloud base and the depth of cloud, no longer say how tall the tallest storm is: it is the weather model's own depth.)
$state.GetField("SkyHeight", $all).SetValue($null, [float]12000)
$state.GetField("SkyDepth", $all).SetValue($null, [float]12000)
Must ([double]$resolved.GetMethod("TallestAsSet", $all).Invoke($null, $null) -eq $tallest -and (AllOne (Factors (Planet 60000)))) "the old sliders Lowest cloud base and Cloud depth at 12 km change neither the tallest storm nor any factor of the stock planet"
Must ((Part (Factors (Planet 60000) 1.5) "AirDepth") -eq [float]1.5) "and a Weather depth of 1.5 makes the stock planet's weather 1.5 times as deep, its tops still under the air's end"
$state.GetField("SkyHeight", $all).SetValue($null, [float]2000)
$state.GetField("SkyDepth", $all).SetValue($null, [float]3500)

# (How far up the air goes: usually 0.24 of the radius. Believed from half of that to twice it.)
foreach ($case in @(@(40000, 2256, 4800), @(30000, 237.6, 3600), @(250000, 12600, 30000), @(60000, 144000, 28800), @(60000, 0, 14400), @(60000, [single]::NaN, 14400))) {
    $told = [float](Part (Factors (Planet $case[0] @{ AirLimit = $case[1] })) "Own"); $held = [float](Part (Factors (Planet $case[0] @{ AirLimit = $case[2] })) "Own")
    Must ($told -eq $held -and $told -gt 0.05 -and $told -lt 6) ("a {0} km planet whose air the game ends {1} m up is taken to have {2} m of it: weather x{3}" -f ($case[0] / 1000), $case[1], $case[2], $told.ToString("0.000", $inv))
}
foreach ($case in @(@("the stock planet", @{}, 60000, "all x1"), @("a 10 km planet", @{}, 10000, "x0.206"), @("a planet whose air the game ends 200 m up", @{ AirLimit = 200 }, 30000, "it was held to 3.6 km"),
        @("that planet also", @{ AirLimit = 200 }, 30000, "The depth is x0.05 and not x0.302, the least there is"), @("a planet whose air the game ends 1,080 m up", @{ AirLimit = 1080 }, 30000, ": any deeper, and the tallest storms would stand above where the game's air ends"),
        @("a planet whose air the game ends 100 km up", @{ AirLimit = 100000 }, 60000, "it was held to 28.8 km"), @("a planet the game gives no such figure for", @{ Defaulted = "air limit" }, 60000, "the usual for its size was taken, 14.4 km"))) {
    $line = Says (Planet $case[2] $case[1])
    Must ($line.Contains($case[3])) ("{0} says: {1}" -f $case[0], $line.Replace("`n", " "))
}
Must (-not (Says (Planet 10000)).Contains("held")) "and nothing is said of holding where the figure was simply taken"

# Every setting as used, against the setting as it is set and the factor of its mark.
$table = @($settings.GetField("Table", $all).GetValue($null))
$scaledNames = @()
foreach ($radius in 10000, 60000, 250000, 1000000) {
    $nowField.SetValue($null, (Planet $radius))
    $use = $resolved.GetMethod("Fresh", $all).Invoke($null, $null)
    $f = $resolved.GetField("Planet", $all).GetValue($use)
    $looked = 0; $wrong = @(); $shown = @()
    foreach ($def in $table) {
        $name = $def.GetType().GetField("Field", $all).GetValue($def); $read = $def.GetType().GetField("GetNumber", $all)
        $field = if ($name) { $resolved.GetField($name, $all) } else { $null }
        if ($field -eq $null -or $field.FieldType -ne [float] -or $read.GetValue($def) -eq $null) { continue }
        $rule = $def.GetType().GetField("Rule", $all).GetValue($def)
        $set = [Math]::Min([Math]::Max([float]$read.GetValue($def).Invoke(), $def.GetType().GetField("Min", $all).GetValue($def)), $def.GetType().GetField("Max", $all).GetValue($def))
        $factor = [float]$factorsOf.GetMethod("Of", $all).Invoke($f, @($rule))
        $looked++
        $want = [float]([float]$set * $factor)
        # (The amount of rain counts over 1 as its 0.4th power, after the factor: Resolved.Rains.)
        if ($name -eq "PrecipDensity") { $rains = $resolved.GetMethod("Rains", $all); $want = [float]$rains.Invoke($null, @([float]$want)); $set = [float]$rains.Invoke($null, @([float]$set)) }
        if ([float]$field.GetValue($use) -ne $want) { $wrong += $name }
        if ($radius -eq 60000 -and [float]$field.GetValue($use) -ne [float]$set) { $wrong += "$name (not as set)" }
        if ([bool]$factorsOf.GetMethod("Scales", $all).Invoke($null, @($rule))) { $shown += ("{0} {1}" -f $name, ([float]$field.GetValue($use)).ToString("#,0.##", $inv)); if ($radius -eq 10000) { $scaledNames += $name } }
    }
    Must ($looked -gt 150 -and $wrong.Count -eq 0) ("at {0} km all {1} settings are used as set times their factor{2}" -f ($radius / 1000), $looked, $(if ($wrong.Count) { ", but not: " + ($wrong -join ", ") } else { "" }))
    Write-Output ("         the ones that follow the planet (built-in settings): " + ($shown -join "; "))
}
$follow = "SkyHeight", "SkyOpacity", "SkyDepth", "AirMist", "AirDepth", "AirMistHeight", "Shape1Size", "Shape2Size", "Shape3Size", "Shape4Size", "TopSize", "CellSpacing", "StepNear", "ConvectionSize", "TowerEdgeSize", "TowerEdge2Size"
Must ((($scaledNames | Sort-Object) -join " ") -eq (($follow | Sort-Object) -join " ")) "and the settings that follow the planet are these $($follow.Count) and no others"
$drift = @(foreach ($radius in 10000, 60000, 250000, 1000000) { [float]$factorsOf.GetMethod("DriftBy", $all).Invoke((Factors (Planet $radius)), @([float]$radius)) })
Must ($drift[1] -eq [float]60000 -and (@($drift | Where-Object { [Math]::Abs($_ - 60000) -gt 0.05 }).Count -eq 0)) "the wind carries cloud noise as many metres on a planet of any size"
# How far off the weather is in sight: lightning is looked for that far, and the haze banks are that large. From 10 km to 1,000.
$seen = @(foreach ($radius in 10000, 30000, 60000, 250000, 1000000) { $f = Factors (Planet $radius); $sight = [double]$factorsOf.GetProperty("WeatherSight", $all).GetValue($f)
        [pscustomobject]@{ Radius = $radius; Reach = [double]$factorsOf.GetProperty("LightningReach", $all).GetValue($f); Bank = 1 / [double]$factorsOf.GetProperty("HazeBlocks", $all).GetValue($f)
            Horizon = $radius * [Math]::Acos($radius / ($radius + $tallest * [double](Part $f "AirDepth"))) } })
foreach ($s in $seen) { Write-Output ("         at {0} km lightning is looked for out to {1} km, haze banks are {2} km across; the tops of storms are seen from the ground out to {3} km" -f ($s.Radius / 1000), ($s.Reach / 1000).ToString("0.0", $inv), ($s.Bank / 1000).ToString("0.0", $inv), ($s.Horizon / 1000).ToString("0.0", $inv)) }
Must ($seen[2].Reach -eq 30000 -and [Math]::Abs($seen[2].Bank - 60000) -lt 0.01) "on the stock planet lightning is looked for 30 km round and haze banks are 60 km across, as they always were"
Must (@($seen | Where-Object { $_.Reach -gt 0.6 * $_.Radius -or $_.Reach -gt 1.3 * $_.Horizon }).Count -eq 0) "and nowhere is it looked for more than six tenths of a radius off, or well past where storms are in sight"

Write-Output "The average radius and the low ground:"
$averageUp = $plugin.GetType("WeatherSurfaces.WeatherMap").GetProperty("AverageUp", $all)
foreach ($case in @(@(60000, 60710, -710, "710 m under it"), @(1000000, 1012000, -12000, "12000 m under it"), @(60000, 58000, 2000, "2000 m over it"), @(60000, 60000, 0, "level with it"))) {
    $frame = Planet $case[0]
    $frameType.GetField("LowGround", $all).SetValue($frame, [float]$case[1])
    $frameType.GetField("GroundKnown", $all).SetValue($frame, $false)
    $nowField.SetValue($null, $frame)
    $before = [string]$planets.GetMethod("Line", $all).Invoke($null, $null); $upBefore = [float]$averageUp.GetValue($null)
    $frameType.GetField("GroundKnown", $all).SetValue($frame, $true)
    $line = [string]$planets.GetMethod("Line", $all).Invoke($null, $null); $up = [float]$averageUp.GetValue($null)
    Must ($line.Contains("low ground at " + ($case[1] / 1000).ToString("0.00", $inv) + " km, average radius " + $case[3]) -and $up -eq [float]$case[2]) (
        "average radius {0} m, low ground {1} m: the status line says {2}, and the sky is handed {3} m" -f $case[0], $case[1], $case[3], $up.ToString("0", $inv))
    Must (-not $before.Contains("average radius") -and $upBefore -eq 0) "  and until the low ground is measured nothing is said of it, and nothing is moved"
}
$nowField.SetValue($null, $kept)

Write-Output "The two roles, for a camera taken through these places in turn:"
$roles = [string]$planets.GetMethod("Roles", $all).Invoke($null, $null)
$got = @($roles -split "`n" | Where-Object { $_ })
$got | ForEach-Object { Write-Output "  $_" }
$want = @(
    "on the planet's ground: sky=planet ground=planet onSky=yes presence=1.00 groundLayerRadius=68340 air=1.000 pull=1.000",
    "20 km over it: sky=planet ground=planet onSky=no presence=1.00 groundLayerRadius=68340 air=0.000 pull=0.289",
    "100 km over it: sky=planet ground=none onSky=no presence=1.00 groundLayerRadius=68340 air=0.000 pull=0.000",
    "on the moon's ground: sky=planet ground=moon onSky=no presence=1.00 groundLayerRadius=68340 air=0.000 pull=0.250",
    "5 radii from the planet: sky=planet ground=none onSky=no presence=1.00 groundLayerRadius=68340 air=0.000 pull=0.000",
    "5.5 radii from the planet: sky=planet ground=none onSky=no presence=0.50 groundLayerRadius=68340 air=0.000 pull=0.000",
    "7 radii from the planet: sky=none ground=none onSky=no presence=0.00 groundLayerRadius=0 air=0.000 pull=0.000",
    "back on the planet's ground: sky=planet ground=planet onSky=yes presence=1.00 groundLayerRadius=68340 air=1.000 pull=1.000"
)
Must ($got.Count -eq $want.Count) "there are $($want.Count) places"
for ($n = 0; $n -lt [Math]::Min($got.Count, $want.Count); $n++) {
    Must ($got[$n] -eq $want[$n]) ("as expected: " + $want[$n].Split(":")[0])
}

Write-Output "No air, no weather:"
$noAir = $plugin.GetType("WeatherSurfaces.NoAirCheck")
if ($noAir -eq $null) { Must $false "this build has no NoAirCheck" }
else {
    $lines = @(([string]$noAir.GetMethod("Run", $all).Invoke($null, $null)) -split "`n")
    $lines | ForEach-Object { Write-Output $_ }
    $faults += @($lines | Where-Object { $_ -match "^  FAULT" }).Count
    Must (@($lines | Where-Object { $_ -match "^  ok" }).Count -ge 80) "the table was gone through to its end"
}

# The one answer is Planets.AirHere, and what falls, lands, blows or sounds goes by StrengthHere, StormHere, WeatherAir and
# WeatherDensity, which have it in them. The raw three (the strength as it is set, and the air as the game has it) are for
# the places that set them, work them out or say them, which are these.
Write-Output "Planets seen from far off (FarPlanetsCheck.cs):"
$far = $plugin.GetType("WeatherSurfaces.FarPlanetsCheck")
if ($far -eq $null) { Must $false "this build has no FarPlanetsCheck" }
else {
    $lines = @(([string]$far.GetMethod("Run", $all).Invoke($null, $null)) -split "`n")
    $lines | ForEach-Object { Write-Output $_ }
    $faults += @($lines | Where-Object { $_ -match "^  FAULT" }).Count
    Must (@($lines | Where-Object { $_ -match "^  ok" }).Count -ge 30) "the far planets were gone through to the end"
}

Write-Output "Who reads the strength as it is set and the air as the game has it:"
$may = @{
    "WeatherState.cs" = "works them out"; "Commands.cs" = "sets the strength, and says it"; "WsMenu.cs" = "its sliders, and what it says"
    "SettingsTable.cs" = "keeps the strength set by hand"; "Sky.cs" = "a made-up day to take the constants of (DumpGame)"
    "OverlayCheck.cs" = "a check"; "NoAirCheck.cs" = "a check"; "ConditionsCheck.cs" = "a check"; "GroundCheck.Snow.cs" = "a check"; "ShelterCheck.Shadow.cs" = "a check"; "WindowCheck.cs" = "a check"
}
$root = Join-Path $PSScriptRoot ".."
foreach ($file in (Get-ChildItem $root -Filter *.cs | Sort-Object Name)) {
    $found = @(Select-String -LiteralPath $file.FullName -Pattern "\bWeatherState\.(Intensity|AirPressure|AirDensity)\b" | Where-Object { $_.Line.TrimStart() -notmatch "^//" })
    if ($found.Count -eq 0) { continue }
    $why = $may[$file.Name]
    $where = ($found | ForEach-Object { $_.LineNumber }) -join ", "
    Must ($why -ne $null) $(if ($why) { "$($file.Name): $($found.Count) ($why)" } else { "$($file.Name) reads them, at line $where : it should go by StrengthHere, StormHere, WeatherAir or WeatherDensity" })
}

if ($faults -eq 0) { Write-Output "PLANET CHECK PASSED" } else { Write-Output "PLANET CHECK FAILED ($faults faults)"; exit 1 }
