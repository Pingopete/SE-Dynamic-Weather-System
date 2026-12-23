# Offline check of the rain on windows. Run after building; the game is not needed, and no graphics card.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\window-check.ps1 [-What measure|blocks|shadow]
#         measure: rain run through beside rain only added up, in figures.   blocks: every block of the game with glass, and whether it counts as a pane.
#         list:<file>: every drop on a wall half under an overhang, in four winds, for a picture of it.
#         shadow: the rain shadow on windows alone (it is in the whole check too).
#         gusts: what the gusts bring in what lands on glass alone (in the whole check too); gusts:<file>: with tables of a minute beside a window, and the times of the drops' steps.
# The last line is WINDOW CHECK PASSED or WINDOW CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$What = ""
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
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "0Harmony", "VRage.Math", "VRage.Library", "VRage", "VRage.Render", "VRage.Game") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$type = $plugin.GetType("WeatherSurfaces.WindowCheck")
if ($type -eq $null) { Write-Output "WINDOW CHECK FAILED: this build has no WindowCheck."; exit 1 }

$said = [string]$type.GetMethod("Run", $all).Invoke($null, @([string]$What))
$lines = @($said -split "`n" | Where-Object { $_ })
$lines | ForEach-Object { Write-Output $_ }
if ($What) { exit 0 }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
$passes = @($lines | Where-Object { $_ -match "^\s*ok" }).Count
if ($faults -eq 0 -and $passes -ge 40) { Write-Output "WINDOW CHECK PASSED ($passes things looked at)" } else { Write-Output "WINDOW CHECK FAILED ($faults faults, $passes passed)"; exit 1 }
