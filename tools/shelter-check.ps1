# Offline check of what keeps the falling drops off. Run after building; the game is not needed.
#
#   The ground   RainTops.cs on a made-up ground (a hill with a closed cave in it, an overhang, a pit, a tunnel that leads off
#                its bottom, a bridge of rock over a cutting, and a flat stone that is a body of its own), in straight rain and in
#                rain slanting three ways, with the voxels turned some other way each time; then with the cave dug open
#   The storage  the same out of a storage of voxels of the game's own (Sandbox.Game.dll, no game running): its samples, the map
#                made of them, read while another thread digs in it, and closed while it is read
#   The shapes   which parts of a cell a cube, half a cube, a slope, each of the game's own shapes of armour, a thin ceiling and a rail
#                fill (RainStops.cs)
#   The blocks   the sky's own RainStopped on made-up grids: a hall with a roof of panels that is open along one side, a bridge sixty
#                metres up, a small ship's wings, and a ship going past overhead at a hundred metres a second
#
#   Upright      rain dead straight on a grid that stands exactly upright, right on the borders of the parts of its cells
#
# Every answer is held against the plain truth: from the place, up the way the rain came, in small steps.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\shelter-check.ps1 [-Hardware]
#         -Hardware: the shader on the graphics card, and what a question costs there (a few seconds of it).
# The last line is SHELTER CHECK PASSED or SHELTER CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PreviousPaths = "",  # optional previous Shaders/FallLeft.hlsl for a full comparison
    [string]$Only = "",           # upright: that part alone (some seconds)
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters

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
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "0Harmony", "VRage.Math", "VRage.Library", "VRage") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$type = $plugin.GetType("WeatherSurfaces.ShelterCheck")
if ($type -eq $null) { Write-Output "SHELTER CHECK FAILED: this build has no ShelterCheck."; exit 1 }

$previous = if ($PreviousPaths) { [IO.File]::ReadAllText((Resolve-Path $PreviousPaths).Path) } else { $null }
$said = [string]$type.GetMethod("Run", $all).Invoke($null, @([bool]$Hardware, $previous, $Only))
$lines = @($said -split "`n" | Where-Object { $_ })
$lines | ForEach-Object { Write-Output $_ }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
$passes = @($lines | Where-Object { $_ -match "^\s*ok" }).Count
# (Forty things or so are looked at. Fewer lines than that means the check stopped part of the way.)
if ($faults -eq 0 -and $passes -ge $(if ($Only) { 1 } else { 28 })) { Write-Output "SHELTER CHECK PASSED ($passes things looked at)" } else { Write-Output "SHELTER CHECK FAILED ($faults faults, $passes passed)"; exit 1 }
