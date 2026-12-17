# The near/far drawing of the cloud (cloudDrawNew) in flight, picture after picture, against a ray for every pixel (CloudDraw.Flight.cs).
# The camera moves as the game moves it: sixty steps a second, drawn at an uneven pace of its own, from rest to 100 m/s in two seconds and to rest again in one; the wind blows and
# the weather's clock goes on. Two kinds of fault are counted in squares of 16 pixels: those that JUMP (what is wrong there changes by more than 4 steps of 255 from one picture to
# the next) and those that STAND APART (more than 5 steps off the squares round them, though the true picture is even there): the outlined blocks and the map that came and went, which
# the owner saw in the game on 16 December 2026 and no picture of a camera at rest, or of one that moves evenly, had shown.
#
# Measured that night at this size, squares to a thousand a picture:     tall cloud under a high sheet      over a closed deck
#   the build the owner flew (a6612d5), jump / apart                        %REF9%                               %REF8%
#   as cured                                                                %NEW9%                               %NEW8%
#
# It draws on the graphics card, a minute in all: through docs-research\tools\night\card.ps1 while others work on the PC. -Flight 1 to 6 and -Scenes ask for others; the limits are for flight 1.
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\near-far-flight-check.ps1
# The last line is NEAR FAR FLIGHT CHECK PASSED or NEAR FAR FLIGHT CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [int]$Flight = 1,
    [int[]]$Scenes = @(9, 8),
    [int]$Wide = 1368,
    [double]$MostJump = 4.0,
    [double]$MostApart = 5.0,
    [switch]$Lines,         # every picture's own numbers
    [string]$Keep = ""      # a folder for the pictures and the files of what was seen (else they are thrown away)
)

$ErrorActionPreference = "Stop"
$PluginDll = (Resolve-Path $PluginDll).Path
$work = if ($Keep) { $Keep } else { Join-Path ([IO.Path]::GetTempPath()) ("ws-near-far-flight-" + [Guid]::NewGuid().ToString("N")) }
New-Item -ItemType Directory -Force $work | Out-Null
$bad = 0
try {
    # The same settings twice: the new drawing, and the plain walk with a ray for every pixel.
    $lines = Get-Content (Join-Path $PSScriptRoot "near-far-flight.settings.txt") | Where-Object { $_ -notmatch '^(cloudDrawNew|cloudScale|drawDetail|drawSlide|drawFixed|drawShow)=' }
    Set-Content -Encoding ascii (Join-Path $work "new.txt") ($lines + "cloudDrawNew=1" + "cloudScale=8" + "drawDetail=1" + "drawSlide=1" + "drawFixed=0" + "drawShow=0")
    Set-Content -Encoding ascii (Join-Path $work "true.txt") ($lines + "cloudDrawNew=0" + "cloudScale=1")
    foreach ($scene in $Scenes) {
        $place = if ($scene -eq 8) { "Sky.TestAway=0,Sky.TestHeight=3200,Sky.TestPitch=-8" } else { "Sky.TestAway=0,Sky.TestHeight=2500,Sky.TestPitch=3" }
        foreach ($one in "true", "new") {
            $block = if ($one -eq "true") { 1 } else { 0 }
            $warm = if ($one -eq "true") { 0 } else { 60 }
            $set = "Sky.TestHardware=1,Sky.TestTrue=1,Sky.TestWide=$Wide,Sky.TestBlock=$block,Sky.TestFlicker=245,Sky.TestFlight=$Flight,Sky.TestFlightSeen=1,Sky.TestKeep=0,Sky.TestScene=$scene,Sky.TestClockRate=1,$place,Sky.TestWarm=8,Sky.TestDrawWarm=$warm,Sky.TestTime=0,Sky.TestDrawWaits=0"
            # (Each in a process of its own: storm-check.ps1 sets the plugin's test fields, and a second picture in the same process would begin with the first one's photographs.)
            $said = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "storm-check.ps1") -PluginDll $PluginDll -GameBin $GameBin -Live -SettingsFile (Join-Path $work "$one.txt") -Tag "-$scene-$one" -Places 5 -Out $work -Steps 600 -Set $set
            if (-not (Test-Path (Join-Path $work "storm-$scene-$one.seen"))) { $said | Write-Output; throw "no picture was drawn (scene $scene, $one)" }
        }
    }

    # (The files are compared by the build's own FlightCompare, on a thread of a small program, as the other checks do.)
    $driver = @'
using System; using System.Collections.Generic; using System.IO; using System.Reflection; using System.Runtime.InteropServices; using System.Threading;
public static class WsFlightCheck
{
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
    static string _bin;
    static readonly Dictionary<string, Assembly> Found = new Dictionary<string, Assembly>();
    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name; Assembly a;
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
                MethodInfo of = Assembly.LoadFrom(args[0]).GetType("WeatherSurfaces.Sky", true).GetMethod("FlightCompare", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                Console.Out.WriteLine((string)of.Invoke(null, new object[] { args[2], args[3], args[4] == "1" }));
                code = 0;
            }
            catch (Exception x) { Console.Out.WriteLine("failed: " + (x.InnerException ?? x)); }
        }, 64 << 20);
        t.Start(); t.Join();
        return code;
    }
}
'@
    $program = Join-Path $work "flight-check.exe"
    if (Test-Path $program) { Remove-Item $program }
    Add-Type -OutputType ConsoleApplication -OutputAssembly $program -ReferencedAssemblies @("System", "System.Core") -TypeDefinition $driver
    foreach ($scene in $Scenes) {
        $said = & $program $PluginDll $GameBin (Join-Path $work "storm-$scene-true.seen") (Join-Path $work "storm-$scene-new.seen") $(if ($Lines) { "1" } else { "0" }) | Out-String
        $said = $said.TrimEnd()
        $jump = if ($said -match 'JUMP ([\d.]+) of') { [double]$Matches[1] } else { 1e9 }
        $apart = if ($said -match 'STAND APART ([\d.]+) of') { [double]$Matches[1] } else { 1e9 }
        $ok = $jump -le $MostJump -and $apart -le $MostApart
        if (-not $ok) { $bad++ }
        Write-Output ("{0} scene {1}: {2}" -f $(if ($ok) { "  ok    " } else { "  FAULT " }), $scene, $said)
        if (-not $ok) { Write-Output "          (at most $MostJump may jump and $MostApart stand apart)" }
    }
}
catch { Write-Output ("failed: " + $_.Exception.Message); $bad++ }
finally { if (-not $Keep) { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue } }
if ($bad -eq 0) { Write-Output "NEAR FAR FLIGHT CHECK PASSED"; exit 0 }
Write-Output "NEAR FAR FLIGHT CHECK FAILED ($bad)"
exit 1
