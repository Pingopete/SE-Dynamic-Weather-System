# Offline check of the new drawing's contract (CloudDraw.Contract.cs against Shaders/CloudDraw.hlsl; near-far-plan.md 2.2, step W0).
# Needs no game. Ends (S3 and S1, who draws a piece of cloud) and Over (the map's share of the density) are worked out by the
# C# side in doubles and by the shader in floats, on the graphics card, or in software (WARP, taking its turn by the mutex
# WeatherSurfacesCard; tools\on-card.ps1 says which), for 1,000 lines on planets of 10, 60, 1,000 and 6,371 km, from inside the cloud to 1,000 km up,
# at rest and moving. S must agree within 1e-4 of itself, Over within 1e-3.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\cloud-draw-check.ps1 [-Hardware] [-Software]
# The last line is CLOUD DRAW CHECK PASSED or CLOUD DRAW CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters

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

public static class WsCloudDrawCheck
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
                Type plan = plugin.GetType("WeatherSurfaces.CloudDrawCheck", true);
                plugin.GetType("WeatherSurfaces.Sky", true).GetField("TestHardware", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, Environment.GetEnvironmentVariable("WS_CHECK_CARD") == "1" ? 1f : 0f);
                // One thread for the timing: this one, at a priority above the rest of the PC's work.
                Thread.CurrentThread.Priority = ThreadPriority.Highest;
                var lines = (string[])plan.GetMethod("Run", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
                foreach (string l in lines) { Console.Out.WriteLine(l); Console.Out.Flush(); }
                code = lines.Length > 0 && lines[lines.Length - 1].StartsWith("CLOUD DRAW CHECK PASSED") ? 0 : 1;
            }
            catch (Exception x) { Console.Out.WriteLine("CLOUD DRAW CHECK FAILED: " + (x.InnerException ?? x)); }
        }, 64 << 20);
        t.Start();
        t.Join();
        return code;
    }
}
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-cloud-draw-check-" + [Guid]::NewGuid().ToString("N"))
if ($work.StartsWith($env:APPDATA, [StringComparison]::OrdinalIgnoreCase)) { throw "the scratch folder is inside the game's data: $work" }
New-Item -ItemType Directory -Force $work | Out-Null
$program = Join-Path $work "cloud-draw-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
$said = @(& $program (Resolve-Path $PluginDll).Path $GameBin)
$passed = $LASTEXITCODE -eq 0 -and $said.Count -gt 0 -and $said[-1] -like "CLOUD DRAW CHECK PASSED*"
$said | ForEach-Object { Write-Host $_ }
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
if (-not $passed) {
    if ($said.Count -eq 0 -or $said[-1] -notlike "CLOUD DRAW CHECK FAILED*") { Write-Host "CLOUD DRAW CHECK FAILED (the check did not finish)" }
    exit 1
}
