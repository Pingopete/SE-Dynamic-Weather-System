# Offline check of the card's memory gauge, the row "Game texture memory" and `/ws memory test`
# (GpuMemory.cs, CardGauge.cs, GameTextures.cs, GroundArrays.cs, TinyTest.cs, MemoryTest.cs). The game is not started.
#
#   1. The log's rule: over 100 MB for 3 s, once when it is over, never more than a line a minute.
#   2. The game's texture memory: lowered and raised live, the game's own changes seen, put back on unload, only that one number
#      written; and that the game's own field is there and of the shape expected.
#   3. The game's drawing code, every method of VRage.Render11: which fields can hold a view, who writes the ground array's texture
#      and view, who changes its slices. A place that has not been looked at fails the check (the game was updated).
#   4. The test from beginning to end with the game's own array classes, whose slices its own code changes meanwhile: every way it can
#      go, what it says, under 90 s; and cut short in every phase by an error, an unload, a stop, the world left and the game's
#      own renewal of the array. Each time every slice in every size is compared byte for byte with what the game put there.
#      Then harder (MemoryTest.Check.Harder.cs): unloaded while the drawing thread does not answer, another device or a lost card in the middle, a missing
#      call, a gauge that falls silent, and 100 tests with everything at random (WS_MEMORY_TESTS for another number).
#   5. With -Card (half a minute, 14 GB of the card: not while anybody plays): three arrays of the ground's size, the card filled up
#      beside them until something is pushed out. The gauge must show it, the small test must name it, and once there is room for it
#      the array made anew by the plugin's own code must be fast again.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\memory-test-check.ps1 [-Card]     (-Card: on the graphics card, not the processor)
# It stays in software even inside a turn on the card, unless -Card is given: on the card it takes 14 GB of its memory, beside others that draw there.
# The last line is MEMORY TEST CHECK PASSED or FAILED.
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$Work = (Join-Path $env:TEMP ("ws-memory-check-" + [Guid]::NewGuid().ToString("N"))),
    [switch]$Card
)
$ErrorActionPreference = "Stop"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsMemoryResolver {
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
[WsMemoryResolver]::Bin = $GameBin
[WsMemoryResolver]::Install()
foreach ($name in "SharpDX","SharpDX.DXGI","SharpDX.Direct3D11","VRage.Math","VRage.Library","VRage","VRage.Render","VRage.Render11","0Harmony") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
# (From a copy on the disc: the game's file system asks where the code that wakes it lies.)
New-Item -ItemType Directory -Force $Work | Out-Null
$copy = Join-Path $Work "plugin.dll"
Copy-Item (Resolve-Path $PluginDll).Path $copy -Force
$plugin = [Reflection.Assembly]::LoadFrom($copy)
$run = $plugin.GetType("WeatherSurfaces.MemoryTestCheck").GetMethod("Run", [Reflection.BindingFlags]"NonPublic,Static")
$said = $run.Invoke($null, @([bool]$Card, $Work))
Write-Output $said
Remove-Item -Recurse -Force $Work -ErrorAction SilentlyContinue
if ($said -notmatch "MEMORY TEST CHECK PASSED") { exit 1 }
