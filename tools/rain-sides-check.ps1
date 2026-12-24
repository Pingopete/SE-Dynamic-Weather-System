# Offline check of the rain sound's direction (RainSides.cs). Run after building; the game is not needed, nothing is drawn on the card.
#
#   1. Nothing at all is moved with the setting, the gusts or the rain gust sheets at 0, or no rain at the head.
#   2. The side found is the side on which the rain that is drawn is heavier (Sky.RainAt all round 1500 places, near and far), and
#      stays so while the gusts' sheets and pockets pass: how far behind them it is, how often it changes sides, how quickly.
#   3. Turning round changes right and left; the whole is as loud as before; the louder side keeps under the sound guard's ceiling.
#   4. With the indoor rain by distance: the side of an opening holds, and the sheets keep off it.
#   5. How far it moves in ten minutes on foot, and what it costs on the processor.
#   6. A walk through passing sheets, turning round on the way, as a table, a plot and WAV files made from the plugin's own loop
#      (today, new, new at setting 2).
#   7. With -Engine: the game's kind of bus with 2, 6 and 8 speakers in the real sound engine, its master at volume 0, and what
#      comes out on each speaker. Needs a sound device; nothing is heard.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\rain-sides-check.ps1 [-Out <folder>] [-Engine]
# The last line is RAIN SIDES CHECK PASSED or RAIN SIDES CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Out = (Join-Path $PSScriptRoot "..\obj\rain-sides"),
    [switch]$Engine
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
$type = $plugin.GetType("WeatherSurfaces.RainSidesCheck")
if ($type -eq $null) { Write-Output "RAIN SIDES CHECK FAILED: this build has no RainSidesCheck."; exit 1 }
$said = [string]$type.GetMethod("Run", $all).Invoke($null, @([string]$Out, [bool]$Engine))
$lines = @($said -split "`n" | Where-Object { $_ })
$lines | ForEach-Object { Write-Output $_ }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
if ($faults -gt 0 -or $lines.Count -eq 0) { Write-Output "RAIN SIDES CHECK FAILED: $faults"; exit 1 }
Write-Output "RAIN SIDES CHECK PASSED"
exit 0
