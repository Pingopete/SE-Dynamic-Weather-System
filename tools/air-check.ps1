# Puts our own sky beside the game's, planet by planet: every planet with air in the game's files and in the Workshop
# items installed here, by day from the ground, with the sun low, after it has set, and from orbit. On the left of each
# pair is the sky the game's own shader gives for that planet's definition (worked out in tools\AirStock.cs, line for
# line from the game's shader); on the right is ours, drawn by the plugin itself with the planet's settings as it reads
# them in the game (PlanetAir.cs). Both go through the game's own exposure and tone curve. The colours of a patch of high
# sky, of low sky and of the ground are written out as well, so a change can be judged by figures.
#
# First of all, without a picture (-Views "" stops there): the game's Earth-like planet must give exactly the figures our
# air was made with, every planet must with the menu's "Planet's own sky" at 0, and settings no author would write must
# still give figures that can be drawn with. Says AIR CHECK PASSED if so.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\air-check.ps1 -Out <folder> [-Planets "Mars,Alien"] [-Views "day,low,dusk,orbit"]
#             [-Tune "PlanetSky=0.5"] [-Size <km of radius>] [-SettingsFile <file>] [-Name air] [-NoStock]
# -Planets: "Mars" is every planet of that name, "Mars@" the game's own, "Mars@2794826879" that Workshop item's.
# -Size: every planet is drawn 60 km in radius, as the one our air was made on; another number for another size, or -1 for
# each planet's own. The game's half of a pair is the same at any size; ours goes by the planet's depth of weather too.
# Views: day, sunward, low (sun 4 degrees up), dusk (2 down), away (low, looking the other way), limb, orbit. And, of ours
# alone, with cloud: storm (a storm from the side), under (from the ground near it), stormlow and underlow (the same with
# the sun nearly down).
param(
    [string]$PluginDll = "",
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$Workshop = "C:\Program Files (x86)\Steam\steamapps\workshop\content\244850",
    [string]$Out = "",
    [string]$SettingsFile = "",
    [string]$Planets = "",
    [string]$Views = "day,low,dusk,orbit",
    [string]$Tune = "",
    [string]$Name = "air",
    [int]$Rows = 6,
    [double]$Size = 0,
    [switch]$NoStock
)

$ErrorActionPreference = "Stop"
if (-not $Out -and $Views) { throw "Give -Out, the folder the sheets are written to (or -Views """" for the figures alone)." }
if (-not $Out) { $Out = [IO.Path]::GetTempPath() }
if (-not $PluginDll) { $PluginDll = Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll" }
# (As tools\storm-check.ps1 does it: no pop-up if the process dies shutting down, and the game's assemblies found by
# compiled code, never by a script block. The work itself is done on a thread with a deep stack: AirCheck.Run.)
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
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
foreach ($assembly in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$assembly.dll")) | Out-Null
}
Add-Type -Path (Join-Path $PSScriptRoot "AirStock.cs"), (Join-Path $PSScriptRoot "AirCheck.cs") -ReferencedAssemblies "System.Drawing", "System.Xml", "System.Core"
New-Item -ItemType Directory -Force $Out | Out-Null
$a = New-Object WsAir.AirCheck+Asked
$a.PluginDll = (Resolve-Path $PluginDll).Path
if (-not $SettingsFile) { $SettingsFile = Join-Path $PSScriptRoot "..\presets\baseline-2026-12-05.txt" }
$a.SettingsFile = (Resolve-Path $SettingsFile).Path
$a.Out = (Resolve-Path $Out).Path
$a.Planets = $Planets; $a.Views = $Views; $a.Tune = $Tune; $a.Name = $Name; $a.Rows = $Rows; $a.Size = $Size; $a.NoStock = [bool]$NoStock
$a.Roots = @((Join-Path $GameBin "..\Content\Data"), $Workshop)
[WsAir.AirCheck]::Run($a)
Write-Output ([WsAir.AirCheck]::Said)
