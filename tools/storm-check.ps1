# Draws storm cloud from the side, outside the game, to look at while its shape is worked on.
#   storm.png        a made-up storm on its own: a round patch of deep cloud with rain at its middle, wind from the west
#   storm-model.png  the rainiest place of the weather model after -Steps steps, from the side
#   storm-under.png  the made-up storm from the ground near by
# Settings can be given as name=value pairs of WeatherState fields: -Set "ConvectionAmount=0.8,CloudRise=3"
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$Out = "docs-storm",
    [int]$Steps = 600,
    [string[]]$Set = @(),
    [string]$Tag = "",
    [string]$Places = "5,6,7",
    [switch]$Live,      # start from the settings saved by the game (settings.txt), not the built-in ones
    [string]$SettingsFile = ""     # with -Live: read this copy of settings.txt instead (the game changes its own as it is played)
)

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies as it shuts down (it has done, with a stack overflow in the .NET runtime's
# own shutting down, after the pictures are written: a box on the screen for every picture asked for).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
$resolver = [ResolveEventHandler] {
    param($sender, $e)
    $name = (New-Object Reflection.AssemblyName $e.Name).Name
    $path = Join-Path $GameBin "$name.dll"
    if (Test-Path $path) { return [Reflection.Assembly]::LoadFrom($path) }
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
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
    if ($name.StartsWith("Sky.")) { $plugin.GetType("WeatherSurfaces.Sky").GetField($name.Substring(4), $all).SetValue($null, [float]$value) }
    else { $state.GetField($name, $all).SetValue($null, [float]$value) }
}

New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$modelArgs = New-Object object[] 2
$modelArgs[0] = [int]$Steps
$modelArgs[1] = [string]""
$cells = $plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("SelfCheck", $all).Invoke($null, $modelArgs)
$names = @{ 5 = "storm"; 6 = "storm-model"; 7 = "storm-under" }
foreach ($n in ($Places -split "," | ForEach-Object { [int]$_ })) {
    $a = New-Object object[] 3
    $a[0] = [byte[]]$cells; $a[1] = [string](Join-Path $Out ($names[$n] + $Tag + ".png")); $a[2] = [int]$n
    Write-Host ("{0}" -f $plugin.GetType("WeatherSurfaces.Sky").GetMethod("Picture", $all).Invoke($null, $a))
}
[AppDomain]::CurrentDomain.remove_AssemblyResolve($resolver)
