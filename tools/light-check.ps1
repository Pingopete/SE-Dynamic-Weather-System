# The check of the light from all round (LightLattice.cs; docs-research/refactor/light). Needs no game.
# "points": a made-up place, a base with a hangar, a room with a window and a closed one, and a ship, is given to the lattices as the game gives them its own. What the game's
# lighting would get from them at some two hundred places is held against the truth, light followed path by path on the processor by a tracer that shares nothing with the shaders.
# "draw": the game's own lighting shader, patched as the plugin patches it, draws that place: how it looks and what it costs.
#          With $env:WS_LIGHT_WAS_CODE = the same shader as an earlier build compiled it (a .bin file), both draw each picture of the same lattices and every pixel is held against the other; $env:WS_LIGHT_SKY, WS_LIGHT_VIEW, WS_LIGHT_TRUTH and WS_LIGHT_TIMES narrow what is drawn.
# "moves": a camera that goes along while the lattices are first asked: every lattice must still come to be used.
# "swap": a ship goes from among the nearest grids, comes back, drives and comes to rest: only the points near it may ask again, and the light must be as right as asked from nothing.
# "pace": work that can wait keeps to its share of the card's time, by made-up answers of the card and on the lattices themselves; with no clock it is one count of points; new work has the whole count.
# "same": the reading of the light gives, bit for bit, what the reading of the installed build c493ca6 gave (tools\light-read-was.hlsli), asked some hundreds of thousands of things in every state the lattices can be in; and how many readings of pictures a surface costs, then and now.
# "cubes": the same question asked of everything, whoever sees it: every cube of every lattice and every face of every thing and of the land, old reading against new in one shader, in states "same" has not (hilly ground, thin walls, posts, a doorway, six things, a hall whose lattice goes along, the lattices asked while the camera has gone on since the grids were placed). With $env:WS_LIGHT_OLD = Shaders\LightRead.hlsli as git keeps it for c493ca6 the old reading is taken from that; without it from tools\light-read-was.hlsli.
#          (Both with $env:WS_LIGHT_LEAN = 1: the same of the reading this plugin's own lighting shader asks with, Shaders\LightLean.hlsli.)
# "pictures": needs $env:WS_LIGHT_WAS_CODE (as "draw"). The hard place of "cubes" drawn by both shaders from the same lattices, inside, through a doorway and outside, in five states of the lattices; $env:WS_LIGHT_STATE (1 to 5) and WS_LIGHT_VIEW narrow it.
# "few": the PERFORMANCE page's "Bounce and sky light" (LightCheck.Few.cs): every pixel by the shader of our own against the game's own shader, bit for bit, by the camera's sky and as over a planet, and what both cost; then the hard place at 3840 x 2160 with hills, railings, a grating, bumps and puddles in the picture, lit with every pixel asking, half and a quarter: cost, how many pixels are off and by how much, and pictures of what is off. WS_LIGHT_VIEW, WS_LIGHT_SKY and WS_LIGHT_TIMES narrow it; WS_LIGHT_WAS_CODE holds the first step against an earlier build's shader; $env:WS_LIGHT_SWAY = 6 turns the camera a third of a pixel a frame for so many frames.  WS_LIGHT_FLIPS = 9 moves the step up and down in flight for so many frames and looks for anything left over from a frame before; WS_LIGHT_GRASS = 1 makes every surface as rough as grass, the dearest there can be (WS_LIGHT_SHARE = 0.2: a fifth of them only); 2 stands real grass on the ground, and with WS_LIGHT_SWAY and WS_LIGHT_WIND = 1 the camera stands still and the wind moves it, WS_LIGHT_WALK = 0.08 so many metres on in each frame. By name alone there are more views: "mostly sky", "nothing but sky", "high over the land", "low in the grass", "down at the grass", "along the wall", "below the ship". WS_LIGHT_DUMP = a folder writes down all the lighting shader reads, and the shaders themselves beside the pictures, for trying them by themselves.
# "lean": its first step held against the game's own shader bit for bit in every state of the lattices (first begun, fading in, blocks and ground changed, a ship under way, the camera going on), under six skies, by the camera's sky and as over a planet, with what the frame test leaves out; and the lower steps while the picture changes its size (LightCheck.Lean.cs). WS_LIGHT_VIEW, WS_LIGHT_STATE, WS_LIGHT_SKY and WS_LIGHT_BRIEF = 1 narrow it; WS_LIGHT_RAW = 1 says of each picture how many pixels are a last bit apart before the picture rounds them; WS_LIGHT_FAULT = 1 puts a fault in, which it must find.
# "links": what a frame of the lattices costs while things change, against an earlier build's LightLattice.hlsl ($env:WS_LIGHT_WAS_LINKS = that file). Alone on the card.
# "often": its "Bounce light updates" (LightCheck.Often.cs): the light brought up to date every frame, every second, fourth and eighth, while the sky changes, the camera goes along, lightning strikes, a ship turns and a wall goes; and what each step costs.
# "bolt": lightning on the world (LightCheck.Bolt.cs): the shadows of a bolt held against lines followed, a flash in its cloud pixel for pixel against the shader of every other frame, a storm under the horizon,
#          and with -Hardware the cost. $env:WS_LIGHT_VIEW = some of base-300m,base-1500m,ship-300m,hangar,hill-between,hills,cloud-between,in-cloud,horizon-28km,six-grids.
# "edges", "edgesteady", "edgecost" (LightCheck.Edges.cs, the place is tools\puddle-edge-check.hlsl): the edge of puddles, the wet ground round them and the wind on them, on grounds of the game's own (tools\puddle-grounds.py makes them ready;
#          $env:WS_EDGE_GROUNDS = where they are): pictures of what a list asks for ($env:WS_EDGE_SHOTS = that file, tools\puddle-edge-shots.txt for one), and how much it flickers from frame to frame. $env:WS_EDGE_SHORE = another Shaders\PuddleShore.hlsli, for trying.
# "mirror", "puddles", "puddlecost" (LightCheck.Puddles.cs, the place is tools\puddle-check.hlsl): what puddles mirror while the head turns, one walks, a ship goes by, held against a mirror that is never late; pictures of the rings
#          rain makes in them ($env:WS_PUDDLE_PICTURES = "stills,roof,moving", WS_PUDDLE_STRONG); and what both cost at 3840 x 2160, beside the lighting with an earlier Shaders\SurfaceSky.hlsli ($env:WS_MIRROR_WAS = that file).
#          WS_PUDDLE_SETTINGS = a copy of a settings.txt: water mirrors as it is set there. WS_PUDDLE_GOES = a part of the name of one way the camera goes; WS_PUDDLE_RAIN = 0.6: with rings meanwhile. WS_PUDDLE_DOWN = 0.1: less water in the
#          view that is timed. To try another text of the lighting beside ours: WS_MIRROR_WAS = that text, WS_PUDDLE_WAS = 1 (pictures by it), WS_PUDDLE_BOTH = 1 (timed in the rain too).
# "ringcopy" (there too): when the small copy of the picture for puddles in the rain is made (RingMirror.cs), and that nothing of it is left at a hot reload. WS_RING_SMALL = 0: the others without it.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\light-check.ps1 [-What points,draw,moves,swap,pace,same,cubes,pictures,few,lean,links,often,bolt,edges,edgesteady,edgecost,mirror,puddles,puddlecost,ringcopy] [-Hardware] [-Pictures <folder for the pictures>] [-Paths 1500]
# -Hardware only through docs-research/tools/night/card.ps1. The last line is LIGHT CHECK PASSED or LIGHT CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$What = "points",
    [switch]$Hardware, [switch]$Software,
    [string]$Pictures = "",
    [int]$Paths = 1500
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

public static class WsLightCheck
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
                Type plan = plugin.GetType("WeatherSurfaces.LightCheck", true);
                System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
                Action<string> say = l => { Console.Out.WriteLine(l); Console.Out.Flush(); };
                string vanilla = Path.Combine(Path.GetDirectoryName(_bin.TrimEnd('\\')), @"Content\Shaders");
                var ok = (bool)plan.GetMethod("Run", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { args[2], args[3] == "1", vanilla, args[4], int.Parse(args[5]), say });
                code = ok ? 0 : 1;
            }
            catch (Exception x) { Console.Out.WriteLine("LIGHT CHECK FAILED: " + (x.InnerException ?? x)); }
        }, 64 << 20);
        t.Start();
        t.Join();
        return code;
    }
}
'@

if (-not $env:WS_LIGHT_WAS) { $env:WS_LIGHT_WAS = Join-Path $PSScriptRoot "light-read-was.hlsli" }
if (-not $env:WS_EDGE_SHADER) { $env:WS_EDGE_SHADER = Join-Path $PSScriptRoot "puddle-edge-check.hlsl" }
if (-not $env:WS_EDGE_SHOTS) { $env:WS_EDGE_SHOTS = Join-Path $PSScriptRoot "puddle-edge-shots.txt" }
if (-not $env:WS_PUDDLE_SHADER) { $env:WS_PUDDLE_SHADER = Join-Path $PSScriptRoot "puddle-check.hlsl" }
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-light-check-" + [Guid]::NewGuid().ToString("N"))
if ($work.StartsWith($env:APPDATA, [StringComparison]::OrdinalIgnoreCase)) { throw "the scratch folder is inside the game's data: $work" }
New-Item -ItemType Directory -Force $work | Out-Null
$program = Join-Path $work "light-check.exe"
Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
if ($Pictures -eq "") { $Pictures = $work }
$said = @()
& $program (Resolve-Path $PluginDll).Path $GameBin $What $(if ($Hardware) { "1" } else { "0" }) $Pictures $Paths | ForEach-Object { Write-Host $_; $said += $_ }
$passed = $LASTEXITCODE -eq 0 -and $said.Count -gt 0 -and $said[-1] -like "LIGHT CHECK PASSED*"
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
if (-not $passed) {
    if ($said.Count -eq 0 -or $said[-1] -notlike "LIGHT CHECK FAILED*") { Write-Host "LIGHT CHECK FAILED (the check did not finish)" }
    exit 1
}
