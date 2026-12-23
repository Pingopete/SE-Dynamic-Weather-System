# Draws storm cloud from the side, outside the game, to look at while its shape is worked on.
#   storm.png        a made-up storm on its own: a round patch of deep cloud with rain at its middle, wind from the west
#   storm-model.png  the rainiest place of the weather model after -Steps steps, from the side
#   storm-under.png  the made-up storm from the ground near by
#   far-shadow.png   (place 8) four small clouds in a row away from the camera over made-up ground, with their shadows: see Sky.TestTerrain and Sky.TestShadow
# Settings can be given as name=value pairs of WeatherState fields: -Set "WxCellSize=2,ModelRain=1.5"
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Out = "docs-storm",
    [int]$Steps = 600,
    [string[]]$Set = @(),
    [string]$Tag = "",
    [string]$Places = "5,6,7",
    [switch]$Live,      # start from the settings saved by the game (settings.txt), not the built-in ones
    [switch]$PrivateCache, # isolate offline shader compiles under obj
    [string]$SettingsFile = ""     # with -Live: read this copy of settings.txt instead (the game changes its own as it is played)
)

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

New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$modelArgs = New-Object object[] 2
$modelArgs[0] = [int]$Steps
$modelArgs[1] = [string]""
$cells = $plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("SelfCheck", $all).Invoke($null, $modelArgs)
# (Places 0 to 4 are the views of the model's own planet that sim-check.ps1 -Clouds draws: named here as well, so every place can be asked for.)
$names = @{ 0 = "orbit"; 1 = "ground"; 2 = "above"; 3 = "under"; 4 = "dusk"; 5 = "storm"; 6 = "storm-model"; 7 = "storm-under"; 8 = "far-shadow" }
foreach ($n in ($Places -split "," | ForEach-Object { [int]$_ })) {
    $a = New-Object object[] 3
    $a[0] = [byte[]]$cells; $a[1] = [string](Join-Path $Out ($names[$n] + $Tag + ".png")); $a[2] = [int]$n
    Write-Host ("{0}" -f $plugin.GetType("WeatherSurfaces.Sky").GetMethod("Picture", $all).Invoke($null, $a))
}
# (Every shader the game can ask for is to be in the list the build warms, in both positions of the switch "New weather system": after a build this must say that none was built.)
$bin = $plugin.GetType("WeatherSurfaces.ShaderBin")
Write-Host ("shaders: {0} built in this run, {1} read from those kept" -f $bin.GetField("_built", $all).GetValue($null), $bin.GetField("_read", $all).GetValue($null))
