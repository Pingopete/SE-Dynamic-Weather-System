# 3D snow, prints and drifts, outside the game (SnowDeepPrintsCheck.cs). Run after building.
#   -What steps      feet and wheels as numbers alone, no card (a second)
#   -What models     the game's own body, steps, wheels and landing gear, read from its files
#   -What numbers    prints and drifts over made-up ground: depth, rims, heights
#   -What pictures   the same with pictures, into -Folder
#   -What times      what they take (alone, through card.ps1)
#   -What film       200 pictures into -Folder\frames
# -Hardware only through docs-research/tools/night/card.ps1.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$What = "steps,numbers",
    [string]$Folder = (Join-Path ([IO.Path]::GetTempPath()) "ws-snow-prints"),
    [switch]$Hardware
)
$ErrorActionPreference = "Stop"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
$driver = @'
using System; using System.Collections.Generic; using System.IO; using System.Reflection; using System.Runtime.InteropServices; using System.Threading;
public static class WsSnowPrintsCheck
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
                var ok = (bool)plugin.GetType("WeatherSurfaces.SnowDeepPrintsCheck", true).GetMethod("Run", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { args[2] == "1", args[3], args[4], say });
                code = ok ? 0 : 1;
            }
            catch (Exception x) { Console.Out.WriteLine("FAILED: " + (x.InnerException ?? x)); }
        }, 64 << 20);
        t.Start();
        t.Join();
        Console.Out.WriteLine(code == 0 ? "SNOW PRINTS CHECK PASSED" : "SNOW PRINTS CHECK FAILED");
        return code;
    }
}
'@
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-snow-prints-check-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
$program = Join-Path $work "snow-prints-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
& $program (Resolve-Path $PluginDll).Path $GameBin $(if ($Hardware) { "1" } else { "0" }) $What $Folder
$code = $LASTEXITCODE
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
exit $code
