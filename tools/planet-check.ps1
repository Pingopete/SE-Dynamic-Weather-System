# Offline check of the one record of which planet the plugin is on (Planets.cs). Run after building; the game is not
# needed, nothing is drawn and no shader is compiled.
#
# It prints and checks two things:
#   - the made-up planet's record at four sizes (the record the offline pictures are drawn from: tools\storm-check.ps1),
#     whose figures at 60 km must be the ones the pictures have always used;
#   - the two roles (the planet whose sky is drawn, the body the camera stands on) as the rule gives them for a camera
#     taken through a list of places about a made-up planet with air and an airless moon beside it: on the ground,
#     20 km and 100 km up, on the moon, 5, 5.5 and 7 radii out, and back on the ground.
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

if ($faults -eq 0) { Write-Output "PLANET CHECK PASSED" } else { Write-Output "PLANET CHECK FAILED ($faults faults)"; exit 1 }
