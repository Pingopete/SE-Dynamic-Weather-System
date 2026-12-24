# Offline check of the weather's sun at a fast clock (WeatherMap.Beside). Run after building; the game is not needed, nothing is drawn and no shader is compiled.
#
# At time speed 1 and under it the weather's sun is the world's. Over it the weather's goes round by the weather's own clock, and when the speed is 1 again it goes back to the world's without a jump.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\sun-check.ps1 [-Only same,back,clock,real] [-Ground <file.ground>] [-Day 7200]
#           same: at 1 and 0.5 all is as before, to the last bit. back: from 2,000 to 1, and a weather saved on the way. clock: whether 2,000 is reached, by what a step and a hand-over take (-Takes 20/15,120/250, ms).
#           real: what those take on this PC.
#         -Days 10 [-Held] [-Into <folder>]: so many days of weather at 2,000, and how much the maps change from day to day; -Held: with the world's sun, which all but stands still then, as it was up to 23 December 2026.
# The last line is SUN CHECK PASSED or SUN CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [float]$Radius = 60000,
    [string]$Ground = "",
    [string[]]$Only = @(),
    [string]$Takes = "20/15,60/100,120/250",
    [float]$Day = 0,                    # seconds of the world's clock; 0: two hours, and with -Days the owner's 502 minutes
    [int]$Days = 0,
    [float]$First = 2,                  # days before those, which are not counted
    [int]$Threads = 2,
    [switch]$Held,
    [string]$Into = ""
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
$sky.GetField("TestRadius", $static).SetValue($null, [single]$Radius)
if ($Ground) { $sky.GetField("TestGround", $static).SetValue($null, (Resolve-Path $Ground).Path) }

if ($Day -le 0) { $Day = if ($Days) { 30120 } else { 7200 } }
$sky.GetField("TestDay", $static).SetValue($null, [single]$Day)

if ($Days) {
    if ($Into) { New-Item -ItemType Directory -Force $Into | Out-Null; $Into = (Resolve-Path $Into).Path }
    $said = [string]$map.GetMethod("SunDays", $static).Invoke($null, @("held=$([int][bool]$Held);days=$Days;first=$First;threads=$Threads;into=$Into"))
    Write-Output ("THE SUN " + $(if ($Held) { "OF THE WORLD, as it was" } else { "OF THE WEATHER'S OWN, as it is" }))
    Write-Output $said.TrimEnd()
    exit 0
}

$wanted = 1
$said = [string]$map.GetMethod("SunClocks", $static).Invoke($null, @("only=$(($Only -split ',') -join '+');takes=$Takes"))
$lines = @($said -split "`n" | Where-Object { $_ })
$lines | ForEach-Object { Write-Output $_ }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
$passes = @($lines | Where-Object { $_ -match "^\s*ok" }).Count
# (Fewer lines than there are things to look at means that the check stopped part of the way.)
if ($faults -eq 0 -and $passes -ge $wanted) { Write-Output "SUN CHECK PASSED" } else { Write-Output "SUN CHECK FAILED ($faults faults, $passes of $wanted passed)"; exit 1 }
