# Offline check of how the new weather keeps time (WeatherMap.Pace.cs). Run after building; the game is not needed, nothing is
# drawn and no shader is compiled.
#
# The sky, the cells, the rain and the lightning go by one clock, the one that is shown (Conditions.cs). At any time speed it has to
# run at just that speed, from the first second after a load, a hot reload, switching the new weather on, a change of speed and a
# pause, and it may never stand while the weather is not held. The model has to be so far ahead of it that the
# weather is known before it is shown, and must never be left with a heap of steps to catch up with.
#
# The real weather, model and conditions are run on a made-up clock, on which a step of the model takes 30 ms (or 120, where the model
# is not to keep up), so that minutes of play take seconds, and it comes out the same on any PC. What is shown is looked at sixty
# times in each of those seconds, and its rate is written out second by second.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\pace-check.ps1 [-Radius 60000] [-Ground <file.ground>] [-All] [-Minutes]
#         -All: every second is written out, not only the first twelve. -Minutes: the steps taken in a minute at 0, 1, 120, 480 and 2,000 as well.
# The last line is PACE CHECK PASSED or PACE CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [float]$Radius = 60000,
    [string]$Ground = "",
    [switch]$All,
    [switch]$Minutes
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
$static = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$map = $plugin.GetType("WeatherSurfaces.WeatherMap")
$sky = $plugin.GetType("WeatherSurfaces.Sky")
$sky.GetField("TestNew", $static).SetValue($null, [single]1)
$sky.GetField("TestRadius", $static).SetValue($null, [single]$Radius)
if ($Ground) { $sky.GetField("TestGround", $static).SetValue($null, (Resolve-Path $Ground).Path) }

$wanted = 30
$said = [string]$map.GetMethod("PaceCheck", $static).Invoke($null, @([bool]$All))
if ($Minutes) { $said += [string]$map.GetMethod("PaceMinutes", $static).Invoke($null, @()); $wanted += 5 }
$lines = @($said -split "`n" | Where-Object { $_ })
$lines | ForEach-Object { Write-Output $_ }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
$passes = @($lines | Where-Object { $_ -match "^\s*ok" }).Count
# (Fewer lines than there are things to look at means that the check stopped part of the way.)
if ($faults -eq 0 -and $passes -ge $wanted) { Write-Output "PACE CHECK PASSED" } else { Write-Output "PACE CHECK FAILED ($faults faults, $passes of $wanted passed)"; exit 1 }
