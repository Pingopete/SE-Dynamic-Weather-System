# The splashes of rain, outside the game (Splashes.Test.cs): a made-up yard with a wall, a slope, a roof on posts, a room with windows and a slab of rock on level ground;
# and (grass) a meadow round it, with bushes, trees and a patch of bare soil (Splashes.Meadow.cs).
#   -What  count+place+maps+still+panes+leaves+angles+grass+vary+gusts+numbers+time+cost+pictures+look+facing+spread+waves+field, any of them, joined by +.   -Hardware  on the graphics card (never while the game runs; through card.ps1).
#   angles: how much of each splash is left by the angle its surface is seen at, against what the controls say.  facing: the same splashes at several settings of brightness, opacity and angle fade.
#   vary: opacity and size variation keep the mean and stay the same through a life.  gusts: the splashes go by the gusts of Gusts.cs and are as many in all.  numbers: births and pictures as numbers, to hold against another text's.
#   spread, waves (a film; Sky.TestSplashWay 0, 1, 2 for one of the three), field: pictures of those.  cost: what they take on the card, and the falling drops with it.
#   -Text <file>  another text of Splashes.hlsl in place of the build's own, to hold two of them side by side
#   -What same -Old <file>  the very same splashes drawn by another text of Splashes.hlsl and by the build's own, with the controls so that they change nothing: not one value may differ
#   -Only yard+deck  only those pictures; -Wide pixels; -Tag on the end of their names; -Shown  how bright the picture is made (0: as bright as the day needs)
# The last line is SPLASH CHECK PASSED or SPLASH CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Out = "docs-splash",
    [string]$What = "count+place+maps+still+panes+leaves+angles+grass+vary+gusts",
    [string]$Only = "",
    [string]$Tag = "",
    [float]$Wide = 1920,
    [float]$Shown = 0,
    [float]$Times = 60,
    [string[]]$Set = @(),
    [string]$SettingsFile = "",
    [string]$Text = "",
    [string]$Old = "",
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


if ($Old) { $plugin.GetType("WeatherSurfaces.Sky").GetField("TestSplashOld", $all).SetValue($null, [IO.File]::ReadAllText((Resolve-Path $Old).Path)) }
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
if ($Text) {
    $read = $plugin.GetType("WeatherSurfaces.ShaderText").GetField("Read", $all).GetValue($null)
    $read["`nSplashes.hlsl"] = [IO.File]::ReadAllText((Resolve-Path $Text).Path)
}
$sky = $plugin.GetType("WeatherSurfaces.Sky")
function Put($name, $value) { $sky.GetField($name, $all).SetValue($null, $value) }
if ($sky.GetField("TestRain", $all).GetValue($null) -le 0) { Put "TestRain" ([float]1) }
# (The picture the light comes from: from the ground, under the made-up storm, small and quickly built up. The drops as the settings have them.)
Put "TestSplash" ([float]1); Put "TestDropsTrue" ([float]1); Put "TestSplashOut" $Out; Put "TestSplashWhat" $What; Put "TestSplashOnly" $Only; Put "TestSplashTag" $Tag
Put "TestSplashWide" $Wide; Put "TestSplashShown" $Shown; Put "TestTime" ([float]$Times); Put "TestHardware" ([float]$(if ($Hardware) { 1 } else { 0 }))
$modelArgs = New-Object object[] 2
$modelArgs[0] = [int]60; $modelArgs[1] = [string]""
$cells = $plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("SelfCheck", $all).Invoke($null, $modelArgs)
$a = New-Object object[] 3
$a[0] = [byte[]]$cells; $a[1] = [string](Join-Path $Out "sky$Tag.png"); $a[2] = [int]7
$said = "{0}" -f $sky.GetMethod("Picture", $all).Invoke($null, $a)
if ($said -match "failed|STOPPED|NOT MADE") { Write-Output $said }
$found = [string]$sky.GetField("TestSplashSaid", $all).GetValue($null)
Write-Output $found
$fault = $plugin.GetType("WeatherSurfaces.Faults").GetField("Splashes", $all).GetValue($null)
$stopped = [bool]$fault.Stopped
if ($stopped) { Write-Output ("THE SPLASHES STOPPED: " + $fault.Message) }
$bin = $plugin.GetType("WeatherSurfaces.ShaderBin")
Write-Output ("shaders: {0} built in this run, {1} read from those kept" -f $bin.GetField("_built", $all).GetValue($null), $bin.GetField("_read", $all).GetValue($null))
if (-not $found -or $stopped -or $found -match "(?m)^\s*FAULT") { Write-Output "SPLASH CHECK FAILED"; exit 1 }
Write-Output "SPLASH CHECK PASSED"
