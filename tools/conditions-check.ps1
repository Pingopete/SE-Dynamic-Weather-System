# Offline check and pictures of the conditions (Conditions.cs): what the weather is like at every place, which the
# cloud, the rain and everything else of the new weather are worked out from. Run after building; the game is not needed.
#
#   Read     what is written comes back where it was written: between cells, over the poles and the date line, with no jump anywhere
#   In time  nothing read jumps when the weather moves on a step, whether steps come evenly, late or in a burst
#   Crowd    many threads can read while steps are given out, and nothing held is written over
#   Content  no number is not a number, every one is inside what it can be, and the numbers of a place belong together
#   Card     the graphics card reads what the processor reads, and nothing is sent to it until somebody asks
# and it says how long one fill, one sending to the card and one reading take.
#
# With pictures: <Out>\conditions<Tag>-map.png, a sheet with every field over the whole planet, in the colours of the menu's
# views (GLOBAL, Show); for a scene also conditions<Tag>-near.png, the country round its middle as the offline camera sees
# it. With -Each, every field as a labelled picture of its own beside them.
#
#   -Scene 0        the weather model after as much time as -Steps steps of 120 s (the standard). There is one weather: the check
#                   always runs it (Sky.TestNew=1, until the switch is taken out of the plugin). With Sky.TestGround=<file> in it on a real planet's ground (tools\survey-list.ps1 -Save), Sky.TestDay=<seconds>
#                   (0: the sun stands still), Sky.TestAir=<1 is the stock planet's> and Sky.TestRadius=<metres>
#   -Scene 1 to 14  a made-up scene (ConditionScenes.cs): 1 clear, 2 fair heaps, 3 tall heaps, 4 overcast sheet, 5 closed cells, 6 open cells, 7 rows,
#                   8 deep rain deck, 9 front with towers in it, 10 scattered thunderstorms, 11 one great storm, 12 high sheet over heaps, 13 fog, 14 mixed
#   -Scene all      all of them, one after another, each in a process of its own
#
# The weather itself is drawn from a scene by tools\storm-check.ps1 with -Set "Sky.TestScene=9" (once something draws
# from the conditions), and a view of them on the planet in false colour with -Set "Sky.TestShow=7" (ConditionViews.cs has the numbers).
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\conditions-check.ps1 [-Scene 14] [-Steps 600] [-Out docs-storm] [-NoPictures] [-Hardware] [-SettingsFile <file>] [-Set "SkyDepth=9000"]
# The last line is CONDITIONS CHECK PASSED or CONDITIONS CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$Scene = "0",
    [int]$Steps = 600,
    [string]$Out = "docs-storm",
    [string]$Tag = "",
    [string]$Set = "",
    [string]$SettingsFile = "",    # the settings to run with (a copy of settings.txt); the built-in ones if not given. It is only read.
    [switch]$NoPictures,
    [switch]$Each,
    [switch]$Hardware              # the graphics card itself; without it the processor stands in for one
)

$ErrorActionPreference = "Stop"
if ($Scene -eq "all") {
    $failed = @()
    foreach ($n in 0..14) {
        $more = @()
        if ($SettingsFile) { $more += @("-SettingsFile", $SettingsFile) }
        if ($Set) { $more += @("-Set", $Set) }
        if ($NoPictures) { $more += "-NoPictures" }
        if ($Each) { $more += "-Each" }
        if ($Hardware) { $more += "-Hardware" }
        $said = @(& powershell -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -PluginDll $PluginDll -GameBin $GameBin -Scene $n -Steps $Steps -Out $Out -Tag ("$Tag-{0:00}" -f $n) @more)
        $said | Where-Object { $_ -match "What is in it|FAULT|one fill|pictures|CHECK" } | ForEach-Object { Write-Output $_ }
        if (-not ($said[-1] -like "CONDITIONS CHECK PASSED*")) { $failed += $n }
    }
    if ($failed.Count -eq 0) { Write-Output "CONDITIONS CHECK PASSED (the weather model and all 14 scenes)" } else { Write-Output "CONDITIONS CHECK FAILED (scenes $($failed -join ', '))"; exit 1 }
    exit 0
}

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
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$type = $plugin.GetType("WeatherSurfaces.ConditionsCheck")
if ($type -eq $null) { Write-Output "CONDITIONS CHECK FAILED: this build has no ConditionsCheck."; exit 1 }

if ($SettingsFile) {
    $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
    foreach ($line in Get-Content $SettingsFile) {
        $at = $line.IndexOf("=")
        if ($at -gt 0) { $apply.Invoke($null, @($line.Substring(0, $at).Trim(), $line.Substring($at + 1).Trim())) | Out-Null }
    }
    Write-Output "Settings: $SettingsFile"
} else {
    Write-Output "Settings: the built-in ones"
}
# (One weather: the model that runs is the weather's own, whatever the switch in a settings file says.)
$plugin.GetType("WeatherSurfaces.Sky").GetField("TestNew", $all).SetValue($null, [float]1)
foreach ($pair in ($Set -split "," | Where-Object { $_ })) {
    $name, $value = $pair.Split("=")
    if ($name -eq "Sky.TestGround") { $plugin.GetType("WeatherSurfaces.Sky").GetField("TestGround", $all).SetValue($null, [string]$value) }
    elseif ($name.StartsWith("Sky.")) { $plugin.GetType("WeatherSurfaces.Sky").GetField($name.Substring(4), $all).SetValue($null, [float]$value) }
    else { $plugin.GetType("WeatherSurfaces.WeatherState").GetField($name, $all).SetValue($null, [float]$value) }
}
if ($Hardware) { $plugin.GetType("WeatherSurfaces.Sky").GetField("TestHardware", $all).SetValue($null, [float]1) }

$folder = ""
if (-not $NoPictures) {
    New-Item -ItemType Directory -Force $Out | Out-Null
    $folder = (Resolve-Path $Out).Path
}
$said = [string]$type.GetMethod("Run", $all).Invoke($null, @([int]$Scene, [int]$Steps, [string]$folder, [string]$Tag, [bool]$Each))
$lines = @($said -split "`n" | Where-Object { $_ })
$lines | ForEach-Object { Write-Output $_ }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
$passes = @($lines | Where-Object { $_ -match "^\s*ok" }).Count
# (Forty things are looked at. Fewer lines than that means the check stopped part of the way.)
if ($faults -eq 0 -and $passes -ge 40) { Write-Output "CONDITIONS CHECK PASSED ($passes things looked at)" } else { Write-Output "CONDITIONS CHECK FAILED ($faults faults, $passes passed)"; exit 1 }
