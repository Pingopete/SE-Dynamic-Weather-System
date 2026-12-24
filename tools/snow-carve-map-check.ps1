# 3D snow, carving, outside the game: the carved map itself (SnowDeepCarveMapCheck.cs; docs-research/refactor/snow3d/CARVE.md). Run after building. About a minute.
#   -What map     the trail, its walls and banks, away and back, a new frame of measure, new snow, ships
#   -What hulls   the ships alone
#   -What turns   what a trail loses in sharpness when two rovers take turns at 5, 15 and 30 m/s
#   -What time    what it takes on the card (alone, through docs-research/tools/night/card.ps1, with -Hardware)
#   -What steps   each step of the carving by itself, one rover and ten (the same; WS_CARVE_FRAMES: how many frames, 150)
#   -Folder       pictures of numbers (1024 x 1024 floats, metres over the ground) go there
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$What = "map",
    [string]$Folder = "",
    [switch]$Hardware
)
$ErrorActionPreference = "Stop"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
$driver = @'
using System; using System.Collections.Generic; using System.IO; using System.Reflection; using System.Runtime.InteropServices; using System.Threading;
public static class WsSnowCarveMapCheck
{
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
    static string _bin;
    static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();
    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        Assembly a;
        lock (Found)
        {
            if (Found.TryGetValue(name, out a)) return a;
            Found[name] = null;
            string p = Path.Combine(_bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Found[name] = a; }
            return a;
        }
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
                System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
                Action<string> say = l => { Console.Out.WriteLine(l); Console.Out.Flush(); };
                var ok = (bool)plugin.GetType("WeatherSurfaces.SnowDeepCarveMapCheck", true).GetMethod("Run", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { args[2] == "1", args[3], args[4] == "-" ? "" : args[4], say });
                code = ok ? 0 : 1;
            }
            catch (Exception x) { Console.Out.WriteLine("FAILED: " + (x.InnerException ?? x)); }
        }, 64 << 20);
        t.Start();
        t.Join();
        Console.Out.WriteLine(code == 0 ? "SNOW CARVE MAP CHECK PASSED" : "SNOW CARVE MAP CHECK FAILED");
        return code;
    }
}
'@
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-snow-carve-map-check-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
$program = Join-Path $work "snow-carve-map-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
& $program (Resolve-Path $PluginDll).Path $GameBin $(if ($Hardware) { "1" } else { "0" }) $What $(if ($Folder) { New-Item -ItemType Directory -Force $Folder | Out-Null; (Resolve-Path $Folder).Path } else { "-" })
$code = $LASTEXITCODE
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
exit $code
