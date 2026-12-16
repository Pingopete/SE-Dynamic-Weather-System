# Offline check of the planet's map as it is planned on the processor (CloudDrawMapPlan.cs; near-far-plan.md, the map's M0).
# Needs no game and no graphics card. It asks the build's own MapPlan.SelfCheck:
#   - place to point and back, in single floats as the shaders do it, against doubles: within 0.0003 of a place on planets of
#     10, 60, 1,000 and 6,371 km, from 6, 35 and 200 km up;
#   - the plan of one frame (the leaves in view, which photograph each is drawn with, the sorted list of what is photographed,
#     the records relative to the camera) in 0.3 ms or less on one thread, at 5, 9 and 34 km over the stock planet at 300 m/s;
#   - no leaf asked for twice in a frame, no two leaves of their own on one tile of the store.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\map-plan-check.ps1
# The last line is MAP PLAN CHECK PASSED or MAP PLAN CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64"
)

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies (the same as tools\storm-check.ps1).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The check is compiled here into a small program of its own and run as a separate process, on a thread with a large stack
# (see tools\fault-check.ps1 for why); the game's assemblies are found by compiled code, never by a script block.
$driver = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

public static class WsMapPlanCheck
{
    [DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    static string _bin;
    static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        Assembly a;
        if (Found.TryGetValue(name, out a)) return a;
        Found[name] = null;
        string p = Path.Combine(_bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Found[name] = a; }
        return a;
    }

    public static int Main(string[] args)
    {
        SetErrorMode(0x8003);
        _bin = args[1];
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        int code = 1;
        var t = new Thread(() =>
        {
            try
            {
                Assembly plugin = Assembly.LoadFrom(args[0]);
                Type plan = plugin.GetType("WeatherSurfaces.MapPlan", true);
                // One thread for the timing: this one, at a priority above the rest of the PC's work.
                Thread.CurrentThread.Priority = ThreadPriority.Highest;
                var lines = (string[])plan.GetMethod("SelfCheck", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
                foreach (string l in lines) { Console.Out.WriteLine(l); Console.Out.Flush(); }
                code = lines.Length > 0 && lines[lines.Length - 1].StartsWith("MAP PLAN CHECK PASSED") ? 0 : 1;
            }
            catch (Exception x) { Console.Out.WriteLine("MAP PLAN CHECK FAILED: " + (x.InnerException ?? x)); }
        }, 64 << 20);
        t.Start();
        t.Join();
        return code;
    }
}
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-map-plan-check-" + [Guid]::NewGuid().ToString("N"))
if ($work.StartsWith($env:APPDATA, [StringComparison]::OrdinalIgnoreCase)) { throw "the scratch folder is inside the game's data: $work" }
New-Item -ItemType Directory -Force $work | Out-Null
$program = Join-Path $work "map-plan-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
$said = @(& $program (Resolve-Path $PluginDll).Path $GameBin)
$passed = $LASTEXITCODE -eq 0 -and $said.Count -gt 0 -and $said[-1] -like "MAP PLAN CHECK PASSED*"
$said | ForEach-Object { Write-Host $_ }
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
if (-not $passed) {
    if ($said.Count -eq 0 -or $said[-1] -notlike "MAP PLAN CHECK FAILED*") { Write-Host "MAP PLAN CHECK FAILED (the check did not finish)" }
    exit 1
}
