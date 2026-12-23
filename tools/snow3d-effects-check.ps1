# What goes by the height of the 3D snow, outside the game (SnowDeepStands.cs, SnowDeepStands.Test.cs): the real sheet over the trial's ground, with its wall, ship and track, and the sky's own walk through blown snow over it,
# by the survey's height as it was and by the snow's own.
#   -What  pictures (without, before, now), told (what the walk takes for its ground at what is seen, and what the processor is told), times (at 3840 x 2160's share of rays), film, filmbefore
#   -Views, -Skies, -Depths, -Size  as in snow3d-draw-check.ps1.   -Hardware  on the graphics card (through card.ps1)
#   -Tried <file>  other texts of the walk to be timed beside it (SnowDeepStands.Test.cs)
# The last line is SNOW EFFECTS CHECK PASSED or SNOW EFFECTS CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Folder = (Join-Path ([IO.Path]::GetTempPath()) "ws-snow3d-effects"),
    [string]$What = "pictures",
    [string]$Views = "wall",
    [string]$Skies = "low-sun-ahead",
    [string]$Depths = "0.05,0.2,0.5",
    [string]$Size = "1920x1080",
    [string]$Settings = (Join-Path $PSScriptRoot "..\presets\baseline-2026-12-05.txt"),
    [string]$SettingsFile = "",
    [string]$Tried = "",
    [string[]]$Set = @(),
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters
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
# (Several pictures at once on a new shader text, or two copies: each shader is built by one of them, the others wait for it.)
if (Test-Path (Join-Path $PSScriptRoot "share-shaders.ps1")) { . (Join-Path $PSScriptRoot "share-shaders.ps1"); Share-Shaders $plugin $GameBin }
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


New-Item -ItemType Directory -Force $Folder | Out-Null
$sky = $plugin.GetType("WeatherSurfaces.Sky")
function Put($name, $value) { $sky.GetField($name, $all).SetValue($null, $value) }
if ($sky.GetField("TestRain", $all).GetValue($null) -le 0) { Put "TestRain" ([float]1) }
Put "TestStandsOn" ([float]1); Put "TestDropsTrue" ([float]1); Put "TestSplashOut" ([string](Resolve-Path $Folder).Path); Put "TestHardware" ([float]$(if ($Hardware) { 1 } else { 0 }))
if ($Tried) { Put "TestStandsTried" ([IO.File]::ReadAllText((Resolve-Path $Tried).Path).Replace("`r`n", "`n").Trim()) }
Put "TestStandsWhat" $What; Put "TestStandsViews" $Views; Put "TestStandsSkies" $Skies; Put "TestStandsDepths" $Depths; Put "TestStandsSize" $Size
Put "TestStandsShaders" ([string](Resolve-Path (Join-Path $PSScriptRoot "..\Shaders")).Path); Put "TestStandsSettings" ([IO.File]::ReadAllText((Resolve-Path $Settings).Path))
Put "TestStandsContent" ([string](Join-Path (Split-Path $GameBin) "Content"))
$modelArgs = New-Object object[] 2
$modelArgs[0] = [int]60; $modelArgs[1] = [string]""
$cells = $plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("SelfCheck", $all).Invoke($null, $modelArgs)
$a = New-Object object[] 3
$a[0] = [byte[]]$cells; $a[1] = [string](Join-Path (Resolve-Path $Folder).Path "sky.png"); $a[2] = [int]7
$said = "{0}" -f $sky.GetMethod("Picture", $all).Invoke($null, $a)
if ($said -match "failed|STOPPED|NOT MADE") { Write-Output $said }
$found = [string]$sky.GetField("TestSplashSaid", $all).GetValue($null)
Write-Output $found
if ($found -notmatch "STANDS RIGHT" -or $found -match "FAULT") { Write-Output "SNOW EFFECTS CHECK FAILED"; exit 1 }
Write-Output "SNOW EFFECTS CHECK PASSED"
