# Runs the rain drop simulation (DropSim.cs) on a Direct3D device without the game, and writes one of its water maps to a
# picture so the drops and their trails can be looked at. The processor stands in for a graphics card, or with -Hardware it
# is the card itself.
#
# The run: rain on a wall in still air for a while, then a side wind that rises and swings,
# so trails laid before, during and after the change are all in the picture.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\sim-check.ps1 [-Out picture.png] [-Hardware]

param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$Out = "",
    [float]$StillSeconds = 8,
    [float]$WindSeconds = 4,
    [float]$Wind = 16,
    [float]$Swing = 0.7,
    [int]$Crop = 900,
    [float]$Pressure = 1,
    [float]$Rate = 1,
    [string]$Wear = "",
    [string]$Ice = "",
    [string]$Sky = "",
    [int]$SkySteps = 1500,
    [string]$Clouds = "",
    [switch]$Hardware, [switch]$Software       # the graphics card itself; without it the processor stands in for one
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters

$ErrorActionPreference = "Stop"
# No pop-up from Windows if this process dies (a stack overflow in it has put an error box on the screen before now, which
# waits to be clicked).
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The game's assemblies are found by compiled code (the same as tools\hotreload-check.ps1 uses), not by a script block.
# A script block can only run on PowerShell's own thread, and even there it can ask for an assembly itself and so call
# itself until the stack is gone; the shaders are compiled on other threads, where it cannot run at all.
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsTestResolver {
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        if (Cache.TryGetValue(name, out a)) return a;
        Cache[name] = null;
        string p = Path.Combine(Bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
        return a; }; }
}
"@
[WsTestResolver]::Bin = $GameBin
[WsTestResolver]::Install()

foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"

$sim = $plugin.GetType("WeatherSurfaces.DropSim")
$step = $sim.GetMethod("StepFor", $all)

$plugin.GetType("WeatherSurfaces.WeatherState").GetField("AirPressure", $all).SetValue($null, [float]$Pressure)
$device = New-Object SharpDX.Direct3D11.Device $(if ($Hardware) { [SharpDX.Direct3D.DriverType]::Hardware } else { [SharpDX.Direct3D.DriverType]::Warp })
Write-Host ("device: feature level {0}" -f $device.FeatureLevel)


$frames = [int](($StillSeconds + $WindSeconds) * 60)
$watch = [Diagnostics.Stopwatch]::StartNew()
$ok = $true
for ($i = 0; $i -lt $frames; $i++) {
    $t = $i / 60.0
    $air = New-Object VRageMath.Vector3 0, 0, 0
    if ($t -gt $StillSeconds) {
        # The wind comes up over a second, then swings from level to 40 degrees upward.
        $rise = [Math]::Min(1.0, ($t - $StillSeconds))
        $swing = [Math]::Max(0.0, ($t - $StillSeconds - 1.5) / [Math]::Max(0.1, $WindSeconds - 1.5)) * $Swing
        $air = New-Object VRageMath.Vector3 0, ([float]($Wind * $rise * [Math]::Sin($swing))), ([float]($Wind * $rise * [Math]::Cos($swing)))
    }

    $call = New-Object object[] 8
    $call[0] = $device.PSObject.BaseObject
    $call[1] = [long]42
    $call[2] = (New-Object VRageMath.Vector3 10.3, 5.1, -2.7).PSObject.BaseObject
    $call[3] = (New-Object VRageMath.Vector3 0, 1, 0).PSObject.BaseObject
    $call[4] = $air.PSObject.BaseObject
    $call[5] = [float](1 / 60.0)
    $call[6] = [float]1
    $call[7] = [float]$Rate
    $ok = $step.Invoke($null, $call)
    if (-not $ok) { break }
}
$device.ImmediateContext.Flush()
$watch.Stop()

$count = $sim.GetProperty("DropCount", $all).GetValue($null)
$movingNow = $sim.GetProperty("MovingCount", $all).GetValue($null)
Write-Host ("{0} of them moving" -f $movingNow)
Write-Host ("{0} frames in {1:0.0} s ({2:0.00} ms a frame, simulation and drawing), {3} drops alive" -f $frames, $watch.Elapsed.TotalSeconds, ($watch.Elapsed.TotalMilliseconds / $frames), $count)

if (-not $ok) { Write-Host "SIMULATION FAILED (see the message above)" -ForegroundColor Red; exit 1 }

# The helmet visor: its drawing shaders must build and its own water must run.
$visor = $plugin.GetType("WeatherSurfaces.Visor").GetMethod("SelfCheck", $all).Invoke($null, [object[]]@($device.PSObject.BaseObject))
Write-Host ("visor: {0}" -f $visor)
if ($visor -notlike "ok:*") { Write-Host "VISOR CHECK FAILED" -ForegroundColor Red; exit 1 }

# Map 0 looks along the grid's X axis: a wall. Across the picture is Z, down the picture is -Y.
$res = $sim.GetField("Resolution", $all).GetValue($null)
$map = $sim.GetMethod("ReadMap", $all).Invoke($null, [object[]]@(0))
$wet = 0
for ($i = 0; $i -lt $map.Length; $i += 4) { if ($map[$i] -gt 8 -or $map[$i + 2] -gt 8 -or $map[$i + 3] -gt 8) { $wet++ } }
Write-Host ("wall map: {0:0.0}% of the square under water" -f (100.0 * $wet / ($res * $res)))
if ($count -lt 100 -or $wet -lt 1000) { Write-Host "SIMULATION CHECK FAILED: nothing was drawn" -ForegroundColor Red; exit 1 }

# The wider levels (maps 3 and 6 are their wall maps) must hold water too.
foreach ($slice in 3, 6) {
    $outer = $sim.GetMethod("ReadMap", $all).Invoke($null, [object[]]@($slice))
    $outerWet = 0
    for ($i = 0; $i -lt $outer.Length; $i += 4) { if ($outer[$i] -gt 8 -or $outer[$i + 2] -gt 8 -or $outer[$i + 3] -gt 8) { $outerWet++ } }
    Write-Host ("wall map of level {0}: {1:0.0}% of the square under water" -f ($slice / 3), (100.0 * $outerWet / ($res * $res)))
    if ($outerWet -lt 1000) { Write-Host "SIMULATION CHECK FAILED: nothing was drawn on an outer level" -ForegroundColor Red; exit 1 }
}

if ($Out) {
    $period = $sim.GetField("Period", $all).GetValue($null)
    # Where the camera is in the repeating map.
    $cu = (5.1 / $period); $cu = ($cu - [Math]::Floor($cu)) * $res
    $cv = (-2.7 / $period); $cv = ($cv - [Math]::Floor($cv)) * $res
    $bmp = New-Object Drawing.Bitmap $Crop, $Crop, ([Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $data = $bmp.LockBits((New-Object Drawing.Rectangle 0, 0, $Crop, $Crop), [Drawing.Imaging.ImageLockMode]::WriteOnly, $bmp.PixelFormat)
    $bytes = New-Object byte[] ($data.Stride * $Crop)
    for ($y = 0; $y -lt $Crop; $y++) {
        # picture row y, top = higher up the wall (larger Y)
        $my = ([int]($cu + $Crop / 2 - $y) % $res + $res) % $res
        for ($x = 0; $x -lt $Crop; $x++) {
            $mx = ([int]($cv - $Crop / 2 + $x) % $res + $res) % $res
            # the map's U runs along Y and its V along Z
            $at = ($mx * $res + $my) * 4
            $water = [Math]::Min(225, [int]([Math]::Max([Math]::Max($map[$at], $map[$at + 2]), $map[$at + 3]) * 1.6))
            $wiped = [int]($map[$at + 1] * 0.25)
            $o = $y * $data.Stride + $x * 3
            $bytes[$o] = [byte][Math]::Min(255, 30 + $water)          # blue
            $bytes[$o + 1] = [byte][Math]::Min(255, 30 + $water)      # green
            $bytes[$o + 2] = [byte][Math]::Min(255, 30 - [Math]::Min(22, $wiped) + $water)   # red: darker where wiped
        }
    }
    [Runtime.InteropServices.Marshal]::Copy($bytes, 0, $data.Scan0, $bytes.Length)
    $bmp.UnlockBits($data)
    $bmp.Save($Out, [Drawing.Imaging.ImageFormat]::Png)
    Write-Host "written $Out"
}

# Going over to another grid, whose "up" is another axis: its maps must begin as wet as the rain so far has made things (DropSim.Soak.cs), on every level.
$sim.GetField("SoakedFor", $all).SetValue($null, [float]2000)
function Step-Once([long]$grid) {
    $call = New-Object object[] 8
    $call[0] = $device.PSObject.BaseObject
    $call[1] = $grid
    $call[2] = (New-Object VRageMath.Vector3 10.3, 5.1, -2.7).PSObject.BaseObject
    $call[3] = (New-Object VRageMath.Vector3 1, 0, 0).PSObject.BaseObject
    $call[4] = (New-Object VRageMath.Vector3 0, 0, 0).PSObject.BaseObject
    $call[5] = [float](1 / 60.0)
    $call[6] = [float]1      # raining, so nothing dries...
    $call[7] = [float]0      # ...but at a rate of nothing, so nothing lands either
    return $step.Invoke($null, $call)
}
for ($n = 0; $n -lt 40; $n++) {
    if (-not (Step-Once 77)) { Write-Host "SIMULATION FAILED on going over to another grid" -ForegroundColor Red; exit 1 }
}

function Get-Wet([int]$slice) {
    $device.ImmediateContext.Flush()
    $m = $sim.GetMethod("ReadMap", $all).Invoke($null, [object[]]@($slice))
    $w = 0
    for ($i = 0; $i -lt $m.Length; $i += 4) { if ($m[$i] -gt 8 -or $m[$i + 2] -gt 8 -or $m[$i + 3] -gt 8) { $w++ } }
    return $w
}

$onGrid = $sim.GetProperty("DropCount", $all).GetValue($null)
$wall0 = Get-Wet 1      # with "up" along X, maps 1 and 2 are the walls
$wall1 = Get-Wet 4
$wall2 = Get-Wet 7
Write-Host ("over to a grid with another axis up: {0} drops; wall maps under water, by level: {1}, {2}, {3} pixels" -f $onGrid, $wall0, $wall1, $wall2)
if ($onGrid -lt 20000 -or $wall0 -lt 1000 -or $wall1 -lt 1000 -or $wall2 -lt 1000) { Write-Host "SIMULATION CHECK FAILED: a grid coming within reach did not start wet on every level" -ForegroundColor Red; exit 1 }

# An error in the drops stops them alone (Faults.cs), and they come back by themselves, as wet as they were.
$faults = $sim.Assembly.GetType("WeatherSurfaces.Faults")
$skyType = $sim.Assembly.GetType("WeatherSurfaces.Sky")
$glass = $faults.GetField("GlassDrops", $all).GetValue($null)
$skyType.GetField("TestFaultClock", $all).SetValue($null, [float]1000)
$skyType.GetField("TestFault", $all).SetValue($null, [float]$glass.GetType().GetField("Number", $all).GetValue($glass))
$skyType.GetField("TestFaultTimes", $all).SetValue($null, [float]1)
$first = Step-Once 77
$waits = Step-Once 77
$skyType.GetField("TestFaultClock", $all).SetValue($null, [float]1006)
$again = $true
for ($n = 0; $n -lt 40; $n++) { $again = (Step-Once 77) -and $again }
$back = $sim.GetProperty("DropCount", $all).GetValue($null)
Write-Host ("an error in the drops: the step with it {0}, the next {1}, those 6 s on {2}, with {3} drops" -f $first, $waits, $again, $back)
if ($first -or $waits -or -not $again -or $back -lt 20000) { Write-Host "SIMULATION CHECK FAILED: an error in the drops does not stop them for a while and no longer" -ForegroundColor Red; exit 1 }

Write-Host "SIMULATION CHECK PASSED" -ForegroundColor Green

# With -Wear <file.png>: the visor's wear (Visor.BakeSource) as a picture, to look at. Left half: grime.
# Right half: scratches. A 900-pixel crop of each at one texel to a pixel.
if ($Wear) {
    $wearArgs = New-Object object[] 2
    $wearArgs[0] = $device.PSObject.BaseObject
    $wearArgs[1] = [int]0
    $picture = $plugin.GetType("WeatherSurfaces.Visor").GetMethod("WearPicture", $all).Invoke($null, $wearArgs)
    $side = [int]$wearArgs[1]
    $n = 900
    $bmp = New-Object Drawing.Bitmap (2 * $n), $n, ([Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $data = $bmp.LockBits((New-Object Drawing.Rectangle 0, 0, (2 * $n), $n), [Drawing.Imaging.ImageLockMode]::WriteOnly, $bmp.PixelFormat)
    $bytes = New-Object byte[] ($data.Stride * $n)
    for ($y = 0; $y -lt $n; $y++) {
        $row = $y * $data.Stride
        $src = $y * $side * 4
        for ($x = 0; $x -lt $n; $x++) {
            $g = $picture[$src + $x * 4]
            $s = $picture[$src + $x * 4 + 1]
            $o = $row + $x * 3
            $bytes[$o] = $g; $bytes[$o + 1] = $g; $bytes[$o + 2] = $g
            $o = $row + ($n + $x) * 3
            $bytes[$o] = $s; $bytes[$o + 1] = $s; $bytes[$o + 2] = $s
        }
    }
    [Runtime.InteropServices.Marshal]::Copy($bytes, 0, $data.Scan0, $bytes.Length)
    $bmp.UnlockBits($data)
    $bmp.Save($Wear, [Drawing.Imaging.ImageFormat]::Png)
    Write-Host "visor wear written to $Wear"
}

# With -Ice <file.png>: the ice on the visor at three stages of its growth, over a made-up view.
if ($Ice) {
    Write-Host ($plugin.GetType("WeatherSurfaces.Visor").GetMethod("IcePicture", $all).Invoke($null, [object[]]@($device.PSObject.BaseObject, [string]$Ice)))
}

# With -Sky <file.png>: the planet weather model (WeatherMap.cs) run on a made-up planet, as a map
# to look at: north at the top, cloud white, rain blue. Also checks that the layer's shaders build.
if ($Sky) {
    $skyCheck = $plugin.GetType("WeatherSurfaces.Sky").GetMethod("SelfCheck", $all).Invoke($null, @())
    Write-Host ("weather map layer: {0}" -f $skyCheck)
    $modelArgs = New-Object object[] 2
    $modelArgs[0] = [int]$SkySteps
    $modelArgs[1] = [string]""
    $cells = $plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("SelfCheck", $all).Invoke($null, $modelArgs)
    Write-Host ("weather model: {0}" -f $modelArgs[1])
    $w = 128; $h = 64; $k = 7
    $bmp = New-Object Drawing.Bitmap ($w * $k), ($h * $k), ([Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $data = $bmp.LockBits((New-Object Drawing.Rectangle 0, 0, ($w * $k), ($h * $k)), [Drawing.Imaging.ImageLockMode]::WriteOnly, $bmp.PixelFormat)
    $bytes = New-Object byte[] ($data.Stride * $h * $k)
    for ($y = 0; $y -lt $h * $k; $y++) {
        $row = $y * $data.Stride
        $cy = [int][Math]::Floor($y / $k)
        for ($x = 0; $x -lt $w * $k; $x++) {
            $at = ([int][Math]::Floor($x / $k) + $cy * $w) * 2
            $c = $cells[$at]; $r = $cells[$at + 1]
            $o = $row + $x * 3
            $bytes[$o] = [byte][Math]::Min(255, 25 + $c * 0.75 + $r * 0.6)      # blue
            $bytes[$o + 1] = [byte][Math]::Min(255, 25 + $c * 0.75 - $r * 0.2)  # green
            $bytes[$o + 2] = [byte][Math]::Min(255, 25 + $c * 0.75 - $r * 0.4)  # red
        }
    }
    [Runtime.InteropServices.Marshal]::Copy($bytes, 0, $data.Scan0, $bytes.Length)
    $bmp.UnlockBits($data)
    $bmp.Save($Sky, [Drawing.Imaging.ImageFormat]::Png)
    Write-Host "weather map written to $Sky"
}

# With -Clouds <folder>: the clouds of that same made-up planet, drawn by the computer's own
# software drawing from a few set places, to look at: orbit.png, ground.png, above.png, under.png.
if ($Clouds) {
    $modelArgs = New-Object object[] 2
    $modelArgs[0] = [int]$SkySteps
    $modelArgs[1] = [string]""
    $cells = $plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("SelfCheck", $all).Invoke($null, $modelArgs)
    $names = @("orbit", "ground", "above", "under", "dusk")
    for ($n = 0; $n -lt 5; $n++) {
        $a = New-Object object[] 3
        $a[0] = [byte[]]$cells; $a[1] = [string](Join-Path $Clouds ($names[$n] + ".png")); $a[2] = [int]$n
        Write-Host ("clouds: {0}" -f $plugin.GetType("WeatherSurfaces.Sky").GetMethod("Picture", $all).Invoke($null, $a))
    }
}
