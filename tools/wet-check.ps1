# What the PERFORMANCE page's rows for wetness on blocks do (Wetness and rain shelter, Detailed wetness distance, Grids with own light), without the game: ShelterCheck.Wet.cs.
# A base and five ships drawn as the game draws blocks, by the real overlay with the real maps of the fall.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\wet-check.ps1 [-Pictures <folder>] [-Was <an Overlay.hlsli to compare full quality with>] [-Time -Hardware] [-Only quarter]
#         Without -Time: every step's picture against full quality (and full quality against -Was, byte for byte: -Was is given with its includes put in).
#         With -Time: what each step costs. Only with -Hardware does that say anything. -Hardware only through docs-research/tools/night/card.ps1.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Settings = (Join-Path $PSScriptRoot "..\presets\heavy-rain.txt"),
    [string]$Overlay = (Join-Path $PSScriptRoot "..\Shaders\Overlay.hlsli"), [string]$Was = "", [string]$Pictures = "", [string]$Only = "",
    [int]$Wide = 0, [int]$High = 0, [int]$Triangles = 6,
    [switch]$Hardware, [switch]$Software, [switch]$Time
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters
$ErrorActionPreference = "Stop"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic; using System.Threading;
public static class WsWetHost {
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        lock (Cache) {
            if (Cache.TryGetValue(name, out a)) return a;
            Cache[name] = null;
            string p = Path.Combine(Bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
            return a; } }; }
    public static string Run(Assembly plugin, object[] args) {
        string said = null;
        var t = new Thread(() => { try { said = (string)plugin.GetType("WeatherSurfaces.ShelterCheck").GetMethod("Wet", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, args); } catch (Exception e) { said = "  FAULT  " + e; } }, 64 * 1024 * 1024);
        t.Start(); t.Join(); return said; }
}
"@
[WsWetHost]::Bin = $GameBin
[WsWetHost]::Install()
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "0Harmony", "VRage.Math", "VRage.Library", "VRage", "VRage.Render", "VRage.Render11") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$shaders = Join-Path $PSScriptRoot "..\Shaders"
if ($Wide -eq 0) { $Wide = $(if ($Time) { 3840 } else { 1280 }); $High = $(if ($Time) { 2160 } else { 720 }) }
$old = $(if ($Was) { [IO.File]::ReadAllText((Resolve-Path $Was).Path) } else { $null })
$folder = $null
if ($Pictures) { New-Item -ItemType Directory -Force $Pictures | Out-Null; $folder = (Resolve-Path $Pictures).Path }
$arguments = [object[]]@([IO.File]::ReadAllText("$shaders\OverlayStub.hlsl"), [IO.File]::ReadAllText((Resolve-Path $Overlay).Path), $old, [IO.File]::ReadAllText((Resolve-Path $Settings).Path), $folder, [bool]$Hardware, $Wide, $High, $Triangles, [bool]$Time, $Only)
$said = [WsWetHost]::Run($plugin, $arguments)
Write-Output $said
if ($said -match "FAULT") { Write-Output "WET CHECK FAILED"; exit 1 } else { Write-Output "WET CHECK PASSED" }
