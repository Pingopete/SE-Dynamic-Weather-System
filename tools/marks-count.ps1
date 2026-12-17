# Counts how unequal the outcomes are at each value of one of the weather's controls (ClimateMarks.cs), for the thin marks beside the
# sliders' handles on the GLOBAL page (SliderMarks.cs): half of what comes out lies between the inner marks, 95 in 100 between the outer.
# Run after building; the game is not needed and nothing is drawn. It only counts: SliderMarks' own table is checked by tools\marks-check.ps1.
#
# The weather model is run for so many hours of a planet's own time at each value, as the day count runs it (tools\climate-check.ps1).
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\marks-count.ps1 [-Control LowsLikely] [-Values 0.5,1,2] [-Hours 200] [-Seeds 2] [-Threads 3] [-Ground <EarthLike.ground>] [-Out file.tsv]
# The last line is MARKS COUNTED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$Control = "LowsLikely",
    [string]$Values = "0.5,1,2",
    [double]$Hours = 200,
    [int]$Seeds = 1,
    [int]$Threads = 3,
    [string]$Ground = "mixed",
    [string]$Out = "",
    [switch]$Cold                  # instead: where on the planet it freezes, low country against high, after -Hours of weather (ClimateCold.cs)
)

$ErrorActionPreference = "Stop"
(Get-Process -Id $PID).PriorityClass = "BelowNormal"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The game's assemblies are found by compiled code, not by a script block (see tools\storm-check.ps1 for why).
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsTestResolver {
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        lock (Cache) {
            if (Cache.TryGetValue(name, out a)) return a;
            Cache[name] = null;
            string p = Path.Combine(Bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
            return a; } }; }
}
"@
[WsTestResolver]::Bin = $GameBin
[WsTestResolver]::Install()
[Reflection.Assembly]::LoadFrom((Join-Path $GameBin "VRage.Math.dll")) | Out-Null
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$asked = @()
if ($Ground -notin "mixed", "desert", "ice") {
    $Ground = (Resolve-Path $Ground).Path
    # (How low and how high the stock planet's ground can be is in its definition, as tools\climate-check.ps1 reads it.)
    $asked += "hills=EarthLike:-0.01:0.12:1:1:Cozy"
}
$asked += "ground=$Ground", "speed=1"
if ($Cold) {
    Write-Output ([string]$plugin.GetType("WeatherSurfaces.ClimateCheck").GetMethod("Cold", $all).Invoke($null, @([string]($asked -join "`n"), [double]$Hours)))
    exit 0
}
$said = [string]$plugin.GetType("WeatherSurfaces.ClimateCheck").GetMethod("Marks", $all).Invoke($null, @([string]($asked -join "`n"), [string]$Control, [string]$Values, [double]$Hours, [int]$Seeds, [int]$Threads))
$head = "control`tvalue`toutcome`tcounted`tmean`tp2.5`tp25`tp50`tp75`tp97.5"
Write-Output $head
$said -split "`n" | Where-Object { $_ } | ForEach-Object { Write-Output $_ }
if ($Out) { [IO.File]::WriteAllText($Out, $head + "`n" + $said) }
Write-Output "MARKS COUNTED"
