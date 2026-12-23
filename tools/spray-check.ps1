# The haze that hard rain throws up along the ground, outside the game (Spray.Test.cs, Spray.Check.cs): a made-up base on made-up country, with a hangar, a ship on her legs, people, grass, trees and hills.
#   -What  off+far+dry+rain+edges+still+ship+leaves+same+time, any of them, joined by + (time1 and time2: half the places each, time3 to time8 one of them, as nobody has the card alone for longer than four minutes).   -Hardware  on the graphics card (never while the game runs; through card.ps1; time by itself, alone on the card).
#   off: at 0, without rain and in snow nothing is run and the picture is the same to the byte.   far: none at the feet, and as much as is not drawn as splashes; hardly any from above.   dry: none in the hangar, under the ship, on walls.
#   rain: with how hard it rains, the two controls, wet snow and the gusts.   edges: none on what stands before it, no rims.   still: nothing jumps as the camera moves.   ship: a deck under way carries hers, and loses it at speed.
#   same: a number for the picture of the haze from each place, to the last bit, to compare two builds by.
#   leaves: nothing left on the stages, an error stops it alone, and how much memory it takes.   time: what it costs, on and off in turns.
#   For pictures of the same country: storm-check.ps1 -Places 7 with Sky.TestSpray=1 to 9 (SprayViews), Sky.TestBig=4, Sky.TestTrue=1, Sky.TestRain=1, Sky.TestDropsTrue=1, Sky.TestShower=-1, Sky.TestScreen=1, Sky.TestAway=600, Sky.TestScene=8, Sky.TestGusts=1.5.
# The last line is SPRAY CHECK PASSED or SPRAY CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Out = "docs-spray",
    [string]$What = "off+far+dry+rain+edges+still+ship+leaves",
    [string[]]$Set = @(),
    [string]$SettingsFile = "",
    [switch]$Hardware
)
$PrivateCache = $true
$Live = $SettingsFile -ne ""

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies as it shuts down (it has done, with a stack overflow in the .NET runtime's
# own shutting down, after the pictures are written: a box on the screen for every picture asked for).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The game's assemblies are found by compiled code (the same as tools\hotreload-check.ps1 uses), not by a script block.
# A script block can only run on PowerShell's own thread, and even there it can ask for an assembly itself and so call
# itself until the stack is gone; the shaders are compiled on other threads, where it cannot run at all.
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
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
if ($PrivateCache) {
    $cache = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '..\obj\test-shaders')).FullName
    $plugin.GetType("WeatherSurfaces.ShaderBin").GetField('_folder', $all).SetValue($null, $cache)
}
$state = $plugin.GetType("WeatherSurfaces.WeatherState")
if ($Live) {
    # (Read here line by line: the plugin finds the file through the game, which is not running.)
    $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
    foreach ($line in Get-Content $(if ($SettingsFile) { $SettingsFile } else { Join-Path $env:APPDATA "SpaceEngineers\WeatherSurfaces\settings.txt" })) {
        $at = $line.IndexOf("=")
        if ($at -gt 0) { $apply.Invoke($null, @($line.Substring(0, $at).Trim(), $line.Substring($at + 1).Trim())) | Out-Null }
    }
}
foreach ($pair in (($Set -join ",") -split "," | Where-Object { $_ })) {
    $name, $value = $pair.Split("=")
    # (The switch between the old weather and the new is gone: there is only the one weather, and command lines that still hold it on run as before.)
    if ($name -eq "Sky.TestNew" -or $name -eq "NewWeather") { Write-Host "$($name): passed over, there is only the one weather now"; continue }
    if ($name -eq "Sky.TestGround") { $plugin.GetType("WeatherSurfaces.Sky").GetField("TestGround", $all).SetValue($null, [string]$value) }
    elseif ($name.StartsWith("Sky.")) { $plugin.GetType("WeatherSurfaces.Sky").GetField($name.Substring(4), $all).SetValue($null, [float]$value) }
    elseif ($name -match "^(\w+)\.(\w+)$") { $plugin.GetType("WeatherSurfaces." + $Matches[1]).GetField($Matches[2], $all).SetValue($null, [float]$value) }     # (another class's test field, as FarPlanets.TestRadii)
    else { $state.GetField($name, $all).SetValue($null, [float]$value) }
}


New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$sky = $plugin.GetType("WeatherSurfaces.Sky")
function Put($name, $value) { $sky.GetField($name, $all).SetValue($null, $value) }
# (The picture the light and the rain come from: the first place of the country, small, under the made-up storm.)
Put "TestSpray" ([float]1); Put "TestSprayOut" $Out; Put "TestSprayWhat" $What; Put "TestDropsTrue" ([float]1); Put "TestScreen" ([float]1)
Put "TestAway" ([float]600); Put "TestScene" ([float]8); Put "TestShower" ([float]-1); Put "TestHardware" ([float]$(if ($Hardware) { 1 } else { 0 }))
if ($sky.GetField("TestRain", $all).GetValue($null) -le 0) { Put "TestRain" ([float]1) }
if ($sky.GetField("TestGusts", $all).GetValue($null) -le 0) { Put "TestGusts" ([float]1.5) }
$modelArgs = New-Object object[] 2
$modelArgs[0] = [int]60; $modelArgs[1] = [string]""
$cells = $plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("SelfCheck", $all).Invoke($null, $modelArgs)
$a = New-Object object[] 3
$a[0] = [byte[]]$cells; $a[1] = [string](Join-Path $Out "sky.png"); $a[2] = [int]7
$said = "{0}" -f $sky.GetMethod("Picture", $all).Invoke($null, $a)
if ($said -match "failed|NOT MADE") { Write-Output $said }
$found = [string]$sky.GetField("TestSpraySaid", $all).GetValue($null)
Write-Output $found
$fault = $plugin.GetType("WeatherSurfaces.Faults").GetField("Spray", $all).GetValue($null)
$stopped = [bool]$fault.Stopped
if ($stopped) { Write-Output ("THE HAZE STOPPED: " + $fault.Message) }
if (-not $found -or $stopped -or $found -match "(?m)^\s*FAULT" -or $said -match "failed") { Write-Output "SPRAY CHECK FAILED"; exit 1 }
Write-Output "SPRAY CHECK PASSED"
