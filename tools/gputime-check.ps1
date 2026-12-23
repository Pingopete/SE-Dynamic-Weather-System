# Tries the graphics card timer (GpuTime.cs) on a Direct3D device without the game: thirty frames with one part marked in
# each, and how many of them could be read back. The processor stands in for a card, or with -Hardware it is the card itself.
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters

$ErrorActionPreference = "Stop"
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math", "VRage.Library", "VRage") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}

$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static"
$device = New-Object SharpDX.Direct3D11.Device $(if ($Hardware) { [SharpDX.Direct3D.DriverType]::Hardware } else { [SharpDX.Direct3D.DriverType]::Warp })
$result = $plugin.GetType("WeatherSurfaces.GpuTime").GetMethod("SelfCheck", $all).Invoke($null, [object[]]@($device.PSObject.BaseObject))
Write-Host $result
if ($result -match "frames read: (\d+)" -and [int]$Matches[1] -ge 10) { Write-Host "GPU TIMER CHECK PASSED" -ForegroundColor Green } else { Write-Host "GPU TIMER CHECK FAILED" -ForegroundColor Red; exit 1 }
