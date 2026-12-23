# Builds every shader the plugin has that is not already kept (ShaderBin.WarmAll), so the game finds them ready.
# Run by the build, before the new plugin is put where the game reads it.
# Two builds at the same time, in different copies, do not build the same shader twice (share-shaders.ps1). -Folder: keep them there and not where the game reads them (for trying this script).
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Folder = ""
)

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies (a stack overflow in it has put an error box on the screen before now, which
# waits to be clicked).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The game's assemblies are found by compiled code (the same as tools\hotreload-check.ps1 uses), not by a script block.
# A script block can only run on PowerShell's own thread, and even there it can ask for an assembly itself and so call
# itself until the stack is gone; the shaders are compiled on other threads, where it cannot run at all.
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
# Everything the plugin may ask for is loaded here, first, so the shader threads seldom have to ask at all.
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math", "VRage.Library", "VRage", "VRage.Game", "VRage.Render", "VRage.Input", "Sandbox.Common", "Sandbox.Graphics", "Sandbox.Game", "SpaceEngineers.Game", "0Harmony") {
    try { [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null } catch { }
}
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
if ($Folder) { $plugin.GetType("WeatherSurfaces.ShaderBin").GetField("_folder", $all).SetValue($null, [IO.Directory]::CreateDirectory($Folder).FullName) }
if (Test-Path (Join-Path $PSScriptRoot "share-shaders.ps1")) { . (Join-Path $PSScriptRoot "share-shaders.ps1"); Share-Shaders $plugin $GameBin }
Write-Host ($plugin.GetType("WeatherSurfaces.ShaderBin").GetMethod("WarmAll", $all).Invoke($null, @()))
if ($Shared) { Write-Host (Told-Shared) }
