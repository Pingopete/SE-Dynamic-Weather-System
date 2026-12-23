# Offline check of the video memory readings (GpuMemory.cs) and of what the hang recorder (Diag.cs) writes about them.
# Compiles gpu-memory-check.cs.txt (a .txt so that the plugin's own build leaves it out), makes a WARP device (it stays with software, for it is
# the counting that is looked at: no drawing, nothing on the card, no time to be won), notes four textures and buffers through GpuMemory.Made, checks their sizes, lets the
# watchdog see a 7-second spell, and checks that the hang file has the readings at the start, now and the highest before
# it, with the plugin's own largest; then that a disposed texture leaves the count.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\gpu-memory-check.ps1        (prints GPU MEMORY TEST PASSED)
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$Work = (Join-Path $env:TEMP "ws-gpu-memory-check")
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force $Work | Out-Null
$src = Join-Path $Work "GpuMemoryCheck.cs"
Copy-Item (Join-Path $PSScriptRoot "gpu-memory-check.cs.txt") $src -Force
$facade = "C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\Facades\System.Runtime.dll"
$exe = Join-Path $Work "GpuMemoryCheck.exe"
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" -nologo -nowarn:1701,1702 -platform:x64 "-out:$exe" "-r:$GameBin\SharpDX.dll" "-r:$GameBin\SharpDX.DXGI.dll" "-r:$GameBin\SharpDX.Direct3D11.dll" "-r:$facade" $src
if ($LASTEXITCODE -ne 0) { Write-Output "GPU MEMORY TEST FAILED (did not compile)"; exit 1 }
& $exe (Resolve-Path $PluginDll).Path (Join-Path $Work "hangs")
exit $LASTEXITCODE
