# Offline check of the indoor rain by distance (RainNear.cs, RainNearSearch.cs). Run after building; no game, no sound device, nothing drawn.
#
#   1. Made-up rooms, standing still: a hangar at several depths, a corridor with a bend, a sealed room, a roof on posts, a room
#      with two doors: how open, how loud, how dull, from which side.
#   2. The slider at 0: today's figures bit for bit.
#   3. A walk through each, a door that opens: no jump over 1 dB in a tenth of a second.
#   4. With Realistic Sound Plus's own muffling as well: the lower of the two, never both.
#   5. What it costs in a base of 100 x 60 x 100 cells.
#   6. A walk out of a hangar as two WAV files, new and today, made from the plugin's own recordings.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\rain-near-check.ps1 [-Out <folder>]
# The last line is RAIN NEAR CHECK PASSED or RAIN NEAR CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Out = (Join-Path $PSScriptRoot "..\obj\rain-near")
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
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "SharpDX.XAudio2", "0Harmony", "VRage.Math", "VRage.Library", "VRage") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$type = $plugin.GetType("WeatherSurfaces.RainNearCheck")
if ($type -eq $null) { Write-Output "RAIN NEAR CHECK FAILED: this build has no RainNearCheck."; exit 1 }
$said = [string]$type.GetMethod("Run", $all).Invoke($null, @([string]$Out))
$lines = @($said -split "`n" | Where-Object { $_ })
$lines | ForEach-Object { Write-Output $_ }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
if ($faults -gt 0 -or $lines.Count -eq 0) { Write-Output "RAIN NEAR CHECK FAILED: $faults"; exit 1 }
Write-Output "RAIN NEAR CHECK PASSED"
exit 0
