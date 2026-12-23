# Offline check of the shadows by moonlight (MoonShadow.cs, MoonCheck.cs). Run after building; the game is not needed, and no graphics card.
# The game's own code for its shadow maps is run with our hooks in it: the maps must be the sun's again after whatever ends the moon's hold of them.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\moon-check.ps1 [-What break] [-Hardware] [-Software]
#         break: the maps are left with the moon on purpose; the check must then fail.
#         near: the shade of a roof in the air behind it, as our rain, cloud and air ask the game's maps for it (VolumeSun), against the truth. Some seconds on the graphics card, a minute in software.
#         rest-off: the far shadow maps the game leaves out are left as the game has them (RestingMaps.cs); the check must then fail.
#         draw:<folder>: pictures of a made-up scene (MoonCheck.Draw.cs), as bare bytes, in software; draw:<folder>;card (or a run that has the card's turn): on the graphics card, and timed there.
#         move:<folder>[;card][;frames=N][;wide=N][;only=name,name][;save=n,n]: moving pictures of a base at night (MoonCheck.Move.cs), each frame held against the way the shadow was
#             worked out at first, every pixel for itself (tools\moon-shadow-was.hlsl); with card on the graphics card and timed there, the two ways by turns.
#             With sharp=0,0.5,1,2: "Moon shadow sharpness" at those values by turns instead; judge: what changes in motion; film: every frame at half size.
# The last line is MOON CHECK PASSED or MOON CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$What = "",
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); if ($What -eq "near" -or $What -like "draw:*") { $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters } else { $Hardware = $false }     # (nothing else here draws)
if ($What -like "draw:*" -and $Hardware -and $What -notlike "*;card") { $What += ";card" }

$ErrorActionPreference = "Stop"
# The check runs in a small program of its own: the game's file system wants to know where the program that uses it lies on the disk, and nothing of
# the game is loaded into PowerShell. The game's assemblies are found by compiled code, not by a script block (see tools\storm-check.ps1 for why).
$driver = @'
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsMoonCheck {
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
    static string _bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    static Assembly Find(string name) {
        lock (Cache) {
            Assembly a;
            if (Cache.TryGetValue(name, out a)) return a;
            Cache[name] = null;
            string p = Path.Combine(_bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
            return a;
        }
    }
    public static int Main(string[] args) {
        SetErrorMode(0x8003);
        _bin = args[0];
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => Find(new AssemblyName(e.Name).Name);
        foreach (string name in new[] { "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "0Harmony", "VRage.Math", "VRage.Library", "VRage", "VRage.Render", "VRage.Render11", "VRage.Game" })
            Find(name);
        Assembly plugin = Assembly.Load(File.ReadAllBytes(args[1]));
        plugin.GetType("WeatherSurfaces.Sky").GetField("TestHardware", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, Environment.GetEnvironmentVariable("WS_CHECK_CARD") == "1" ? 1f : 0f);
        Type type = plugin.GetType("WeatherSurfaces.MoonCheck");
        if (type == null) { Console.WriteLine("  FAULT  this build has no MoonCheck"); return 1; }
        Console.WriteLine((string)type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { args.Length > 2 ? args[2] : "" }));
        return 0;
    }
}
'@
$env:WS_MOON_WAS = Join-Path $PSScriptRoot "moon-shadow-was.hlsl"
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-moon-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
try {
    $program = Join-Path $work "moon-check.exe"
    Add-Type -TypeDefinition $driver -OutputAssembly $program -OutputType ConsoleApplication
    $lines = @(& $program $GameBin (Resolve-Path $PluginDll).Path $What | Where-Object { $_ })
}
finally { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
$lines | ForEach-Object { Write-Output $_ }
if ($What -like "draw:*" -or $What -like "move:*") { exit 0 }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
$passes = @($lines | Where-Object { $_ -match "^\s*ok" }).Count
if ($faults -eq 0 -and $passes -ge $(if ($What -eq "near") { 6 } else { 30 })) { Write-Output "MOON CHECK PASSED ($passes things looked at)" } else { Write-Output "MOON CHECK FAILED ($faults faults, $passes passed)"; exit 1 }
