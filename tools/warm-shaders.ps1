# Builds every shader the plugin has that is not already kept (ShaderBin.WarmAll), so the game finds them ready.
# Run by the build, before the new plugin is put where the game reads it.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64"
)

$ErrorActionPreference = "Stop"
$resolver = [ResolveEventHandler] {
    param($sender, $e)
    $name = (New-Object Reflection.AssemblyName $e.Name).Name
    $path = Join-Path $GameBin "$name.dll"
    if (Test-Path $path) { return [Reflection.Assembly]::LoadFrom($path) }
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
# Everything the plugin may ask for is loaded here, first. The shaders are built on other threads, and the handler above
# cannot run on those (it is a script, and a thread that is not PowerShell's own has nowhere to run one: the attempt
# fails, which asks for an assembly, which runs the handler again, until the stack is gone and the whole process with it).
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math", "VRage.Library", "VRage", "VRage.Game", "VRage.Render", "VRage.Input", "Sandbox.Common", "Sandbox.Graphics", "Sandbox.Game", "SpaceEngineers.Game", "0Harmony") {
    try { [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null } catch { }
}
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
Write-Host ($plugin.GetType("WeatherSurfaces.ShaderBin").GetMethod("WarmAll", $all).Invoke($null, @()))
