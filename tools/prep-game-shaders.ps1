# Does ahead, when the plugin is built, what the game otherwise does after loading the new plugin while the player waits
# (ShaderPrep.cs): the check of a changed overlay, and the game's own shaders built against it and put into the game's
# shader cache. Run by the build (target PrepGameShaders) before the new plugin is put where the game reads it, and only
# by a build that puts it there.
#
# The game may be running. So this runs at idle priority on a few cores (-Cores), puts each file into the game's cache by
# a rename, never writes the folder the game compiles from, and builds with the game's own shader compiler, not Windows'
# one: what is built here is what the game would have built.
#
# What another run has built already, in another copy or into another cache, is read and not built again (share-shaders.ps1); not with -PlanOnly, -Programs or -Compiler.
#
# -PlanOnly says what would be done and does none of it. The other switches are for tools\prep-check.ps1, which runs all
# of this against folders of its own.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$DataDir = (Join-Path $env:APPDATA "SpaceEngineers\WeatherSurfaces"),
    [string]$CacheDir = (Join-Path $env:APPDATA "SpaceEngineers\ShaderCache2"),
    [int]$Cores = 4,
    [string]$Overlay,
    [string]$List,
    [string]$ShadersBase,
    [string]$Programs,
    [string]$Compiler,
    [switch]$PlanOnly
)

$ErrorActionPreference = "Stop"
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class WsPrepHost {
    [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr LoadLibraryW(string path);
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
[WsPrepHost]::SetErrorMode(0x8003) | Out-Null

# Out of the game's way: the lowest priority, and only the last few of the processor's cores.
$me = [Diagnostics.Process]::GetCurrentProcess()
$me.PriorityClass = "Idle"
$count = [Environment]::ProcessorCount
$Cores = [Math]::Max(1, [Math]::Min($Cores, $count))
try {
    [long]$mask = 0
    for ($n = $count - $Cores; $n -lt $count -and $n -lt 63; $n++) { $mask = $mask -bor ([long]1 -shl $n) }
    [long]$allowed = $me.ProcessorAffinity.ToInt64()
    if (($mask -band $allowed) -ne 0) { $me.ProcessorAffinity = [IntPtr]($mask -band $allowed) }   # (within whatever this process is already held to)
} catch { }

# The game's own compiler, before anything asks for one by name. (.NET finds it for SharpDX anyway, beside SharpDX's own file; this makes sure.)
if ([WsPrepHost]::LoadLibraryW((Join-Path $GameBin "d3dcompiler_47.dll")) -eq [IntPtr]::Zero) { Write-Host "prep: the game's shader compiler could not be loaded; nothing prepared"; exit 0 }
[WsPrepHost]::Bin = $GameBin
[WsPrepHost]::Install()
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math", "VRage.Library", "VRage", "VRage.Game", "VRage.Render", "VRage.Render11", "VRage.Input", "Sandbox.Common", "Sandbox.Graphics", "Sandbox.Game", "SpaceEngineers.Game", "0Harmony") {
    try { [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null } catch { }
}
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
if ($Programs) { $plugin.GetType("WeatherSurfaces.ShaderPass").GetField("ProgramsForTest", $all).SetValue($null, $Programs) }
if ($Compiler) { $plugin.GetType("WeatherSurfaces.ShaderPass").GetField("CompilerForTest", $all).SetValue($null, $Compiler) }
$prep = $plugin.GetType("WeatherSurfaces.ShaderPrep")
if (-not $prep) { Write-Host "prep: this build has no ShaderPrep"; exit 0 }
if (-not $PlanOnly -and -not $Programs -and -not $Compiler -and (Test-Path (Join-Path $PSScriptRoot "share-shaders.ps1"))) {
    . (Join-Path $PSScriptRoot "share-shaders.ps1")
    Share-Shaders $plugin $GameBin -CacheDir $CacheDir -LiveCacheDir (Join-Path $env:APPDATA "SpaceEngineers\ShaderCache2")
}
function Arg($value) { if ($value) { [string]$value } else { $null } }
$report = $prep.GetMethod("Run", $all).Invoke($null, [object[]]@([string]$GameBin, [string]$DataDir, [string]$CacheDir, (Arg $Overlay), (Arg $List), (Arg $ShadersBase), [int]$Cores, [bool]$PlanOnly))
Write-Host ("game shaders prepared ahead: " + $report)
if ($Shared) { Write-Host (Told-Shared) }
if ($report -like "FAILED*") { exit 1 }
