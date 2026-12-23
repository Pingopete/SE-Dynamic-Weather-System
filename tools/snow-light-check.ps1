# Light in lying snow (Shaders\SnowLight.hlsli) looked at without the game: a made-up snowfield, half the plugin's own snow and half the planet's, through the real overlay and the
# game's own lighting shader as the plugin puts it in place (OverlayCheck.Snow.cs, Shaders\SnowStub.hlsl). Run after building.
#   -What pictures   each view by each sky at each of the levels, one PNG each; and the shader that can do it, asked for nothing, held bit for bit against the one that cannot.
#   -What times      what the lighting step takes at each level, and with the settings up but no snow in sight.
#   -What steady     the camera goes along, and each place is held against itself in the picture before. $env:WS_SNOW_FRAMES, WS_SNOW_WALK = "east,north,up" metres a frame,
#                    WS_SNOW_TURN radians a frame, WS_SNOW_KEEP = 1 keeps every picture.
# Levels: light in our snow : light in the planet's : sparkle; one number stands for all three. Views: near, wide, prints, block, side-by-side, filled, bare.
# -Hardware only through docs-research/tools/night/card.ps1. The last line is SNOW LIGHT CHECK PASSED or FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$What = "pictures",
    [string]$Views = "near",
    [string]$Skies = "noon",
    [string]$Levels = "0,0.5,1.5",
    [string]$Size = "1920x1080",
    [string]$Settings = (Join-Path $PSScriptRoot "..\presets\baseline-2026-12-05.txt"),
    [switch]$Hardware,
    [string]$Folder = (Join-Path ([IO.Path]::GetTempPath()) "ws-snow-light")
)
$ErrorActionPreference = "Stop"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
$driver = @'
using System; using System.Collections.Generic; using System.IO; using System.Reflection; using System.Runtime.InteropServices; using System.Threading;
public static class WsSnowCheck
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
                var ok = (bool)plugin.GetType("WeatherSurfaces.OverlayCheck", true).GetMethod("Snow", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] {
                    File.ReadAllText(Path.Combine(args[2], "OverlayStub.hlsl")), File.ReadAllText(Path.Combine(args[2], "SnowStub.hlsl")), File.ReadAllText(Path.Combine(args[2], "Overlay.hlsli")), File.ReadAllText(args[3]), content,
                    args[4], args[5], args[6], args[7], int.Parse(args[8].Split('x')[0]), int.Parse(args[8].Split('x')[1]), args[9] == "1", args[10], say });
                code = ok ? 0 : 1;
            }
            catch (Exception x) { Console.Out.WriteLine("FAILED: " + (x.InnerException ?? x)); }
        }, 64 << 20);
        t.Start();
        t.Join();
        Console.Out.WriteLine(code == 0 ? "SNOW LIGHT CHECK PASSED" : "SNOW LIGHT CHECK FAILED");
        return code;
    }
}
'@
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-snow-check-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work, $Folder | Out-Null
$program = Join-Path $work "snow-light-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
& $program (Resolve-Path $PluginDll).Path $GameBin (Resolve-Path (Join-Path $PSScriptRoot "..\Shaders")).Path (Resolve-Path $Settings).Path $What $Views $Skies $Levels $Size $(if ($Hardware) { "1" } else { "0" }) (Resolve-Path $Folder).Path
$code = $LASTEXITCODE
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
exit $code
