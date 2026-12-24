# 3D snow as the game will draw it, outside the game (SnowDeepDrawCheck.cs): the drawing part itself over the trial's made-up ground, beside the painted snow of today. Run after building.
#   -What pictures   each view by each sky at each depth, one PNG each. Depths in metres; 0 = the painted snow.
#   -What times      what each part takes on the card (alone, through card.ps1).
#   -What walk       a walk along the track, one PNG a frame ($env:WS_DEEP_FRAMES).
#   -What steady     each place held against itself in the picture before, as snow-light-check.ps1 does.
#   -What change     the frame of measure laid anew under a camera that stands still: how much the picture changes.
# Views: eye, prints, rims, wall, ship, crate, end, far. Skies: morning, noon, low-sun-ahead, low-sun-behind, evening, dusk, overcast, moonlight, lamp and the others of OverlayCheck.Snow.cs.
# $env:WS_SNOW_OWN (cm on the planet's own snow, with WS_SNOW_REAL=1; its border: views own-along, own-10, own-30, own-above, by -Depths 0.0001 on bare ground), WS_DEEP_BRIGHT (as "brought to the eye by").
# $env:WS_DEEP_WIND (0 to 1), WS_DEEP_WAY (degrees, where to), WS_DEEP_THROUGH (light through snow), WS_DEEP_FAR (the distance dial), WS_DEEP_FADE (how far the sheet has come up).
# With $env:WS_SNOW_REAL=1: WS_SNOW_WEATHER (1 calm fall; 2 then an hour at 12 m/s and a calm day; 3 new snow on that; 4 a thaw and a day of frost in its place; 5 half a day at 17 m/s), WS_SNOW_RELIEF (the dial). The open surface: views open, open10, open60.
# The walls of prints: views print15, print30, print60 (from so far, in decimetres). $env:WS_DEEP_EYE (metres the eye is taken to be too high), WS_DEEP_NEAR (1: no pixel put on the heights, 2: all near by),
# WS_DEEP_GAMECORNERS=1 (corners darkened by the depth alone, about as the game does it over the sheet).
# $env:WS_DEEP_BLOCKS=1, WS_SNOW_REAL=1: four blocks of the game in the snow (view blocks). With them WS_DEEP_GONE=1: two of them taken away, and then 5 and 80 mm of new snow; WS_DEEP_BARE=0: the painted snow stays where the 3D snow is cleared, as it was.
# -Hardware only through docs-research/tools/night/card.ps1.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$What = "pictures",
    [string]$Views = "eye",
    [string]$Skies = "noon",
    [string]$Depths = "0,0.05,0.2,0.5",
    [string]$Size = "1920x1080",
    [string]$Settings = (Join-Path $PSScriptRoot "..\presets\baseline-2026-12-05.txt"),
    [switch]$Hardware,
    [string]$Folder = (Join-Path ([IO.Path]::GetTempPath()) "ws-snow3d-draw")
)
$ErrorActionPreference = "Stop"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
$driver = @'
using System; using System.Collections.Generic; using System.IO; using System.Reflection; using System.Runtime.InteropServices; using System.Threading;
public static class WsSnow3dDrawCheck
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
                string content = Path.Combine(Path.GetDirectoryName(_bin.TrimEnd('\\')), "Content");
                var ok = (bool)plugin.GetType("WeatherSurfaces.OverlayCheck", true).GetMethod("Snow3D", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] {
                    File.ReadAllText(Path.Combine(args[2], "OverlayStub.hlsl")), File.ReadAllText(Path.Combine(args[2], "SnowDeep.hlsl")) + File.ReadAllText(Path.Combine(args[2], "Snow3dSheetTest.hlsl")), File.ReadAllText(Path.Combine(args[2], "Overlay.hlsli")), File.ReadAllText(args[3]), content,
                    args[4], args[5], args[6], args[7], int.Parse(args[8].Split('x')[0]), int.Parse(args[8].Split('x')[1]), args[9] == "1", args[10], say });
                code = ok ? 0 : 1;
            }
            catch (Exception x) { Console.Out.WriteLine("FAILED: " + (x.InnerException ?? x)); }
        }, 64 << 20);
        t.Start();
        t.Join();
        Console.Out.WriteLine(code == 0 ? "SNOW 3D DRAW CHECK PASSED" : "SNOW 3D DRAW CHECK FAILED");
        return code;
    }
}
'@
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-snow3d-draw-check-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work, $Folder | Out-Null
$program = Join-Path $work "snow3d-draw-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
& $program (Resolve-Path $PluginDll).Path $GameBin (Resolve-Path (Join-Path $PSScriptRoot "..\Shaders")).Path (Resolve-Path $Settings).Path $What $Views $Skies $Depths $Size $(if ($Hardware) { "1" } else { "0" }) (Resolve-Path $Folder).Path
$code = $LASTEXITCODE
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
exit $code
