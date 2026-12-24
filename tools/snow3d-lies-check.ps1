# 3D snow, the depth outside the game (SnowDeepLiesCheck.cs; GroundRecord.Deep.cs, SnowDeepLies.cs). Run after building.
#   -What rule   one place under made-up weather (a second);   own   the layer on the planet's own snow, its border;   card   the map, over made-up ground (ten seconds);   blocks   something set into the snow, taken away, landing and leaving, and how bare the painted snow is there (ten seconds);   days   the real weather over the EarthLike planet for -Days, and what comes to lie where (some minutes)
# -Hardware only through docs-research/tools/night/card.ps1.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$What = "rule,card",
    [double]$Days = 4,
    [string]$Asked = "",          # for days: into=<folder>;bare=1;seed=5;every=6;threads=4
    [string]$Set = "",            # settings, name=value with commas between
    [switch]$Hardware
)
$ErrorActionPreference = "Stop"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
$driver = @'
using System; using System.Collections.Generic; using System.IO; using System.Reflection; using System.Runtime.InteropServices; using System.Threading;
public static class WsSnow3dLiesCheck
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
                BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                plugin.GetType("WeatherSurfaces.Sky", true).GetField("TestGround", any).SetValue(null, args[5]);
                foreach (string one in args[6].Trim().Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    plugin.GetType("WeatherSurfaces.Settings", true).GetMethod("Apply", any).Invoke(null, new object[] { one.Split('=')[0].Trim(), one.Split('=')[1].Trim() });
                var ok = (bool)plugin.GetType("WeatherSurfaces.SnowDeepLiesCheck", true).GetMethod("Run", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { args[3], args[4], args[2] == "1", say });
                code = ok ? 0 : 1;
            }
            catch (Exception x) { Console.Out.WriteLine("FAILED: " + (x.InnerException ?? x)); }
        }, 64 << 20);
        t.Start();
        t.Join();
        Console.Out.WriteLine(code == 0 ? "SNOW 3D DEPTH CHECK PASSED" : "SNOW 3D DEPTH CHECK FAILED");
        return code;
    }
}
'@
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-snow3d-lies-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
$program = Join-Path $work "snow3d-lies-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
& $program (Resolve-Path $PluginDll).Path $GameBin $(if ($Hardware) { "1" } else { "0" }) $What ("days=" + $Days.ToString([Globalization.CultureInfo]::InvariantCulture) + ";" + $Asked) (Join-Path $PSScriptRoot "..\..\scratch\model\ground\EarthLike.ground") " $Set"
$code = $LASTEXITCODE
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
exit $code
