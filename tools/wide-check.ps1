# Offline check that the quick form of the weather's step (AirModel.Wide.cs, AirModel.WideGround.cs: eight cells at a time) makes the same weather as the plain one (AirModel.Step.cs), which is written to be read. Run it
# after a change of either; the game is not needed, nothing is drawn.
#
# The same weather is stepped in both forms, the quick one on one, two and four threads, and after each number of steps of -After the whole state and everything that is told of it is compared, bit for bit (rounding
# is the same too: every sum stands in the same order in both). Nine steps in ten are quick ones of some minutes, so 600 steps are about two days of the stock planet's weather.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\wide-check.ps1 -PluginDll <dll> [-Ground <file.ground>[,<file.ground>...]] [-After 1,20,200,600] [-Set "modelRain=1.3,modelLid=0.7"] [-Radius 120000]
# Without -Ground: the made-up planet. The last line is WIDE CHECK PASSED or WIDE CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string[]]$Ground = @(""),
    [string]$After = "1,20,200,600",
    [string]$Set = "",
    [float]$Radius = 0          # of the planet, metres (60,000 if not given)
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
$check = $plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("WideCheck", $all)
if ($check -eq $null) { Write-Output "WIDE CHECK FAILED: this build has no WeatherMap.WideCheck."; exit 1 }
$apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
foreach ($pair in ($Set -split "," | Where-Object { $_ })) { $key, $value = $pair.Trim() -split "="; $apply.Invoke($null, @([string]$key, [string]$value)) | Out-Null }
if ($Radius -gt 0) { $plugin.GetType("WeatherSurfaces.Sky").GetField("TestRadius", $all).SetValue($null, $Radius) }
$steps = [int[]]($After -split ",")
$faults = 0; $passes = 0
foreach ($file in ($Ground | ForEach-Object { $_ -split "," })) {
    Write-Output $(if ($file) { "The ground of $([IO.Path]::GetFileNameWithoutExtension($file)):" } else { "The made-up planet:" })
    $plugin.GetType("WeatherSurfaces.Sky").GetField("TestGround", $all).SetValue($null, $(if ($file) { (Resolve-Path $file).Path } else { "" }))
    $lines = @([string]$check.Invoke($null, @(, $steps)) -split "`n" | Where-Object { $_ })
    $lines | ForEach-Object { Write-Output $_ }
    $faults += @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
    $passes += @($lines | Where-Object { $_ -match "^\s*(ok|none)" }).Count
}
if ($faults -eq 0 -and $passes -gt 0) { Write-Output "WIDE CHECK PASSED" } else { Write-Output "WIDE CHECK FAILED ($faults faults)"; exit 1 }
