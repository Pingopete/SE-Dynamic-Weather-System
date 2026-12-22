# The near rays of the new drawing of the cloud while the wind carries the cloud and the camera stands (21 December 2026).
#
# The near rays stand at the corners of squares on the screen, and the squares go along with the cloud, so that each ray meets the same piece of cloud frame after frame and
# what it leaves out is left out in the same place every time (NearRays.Ride). They went along with the camera's own way alone. With the weather's clock going and wind
# blowing, cloud overhead slid under squares that stood still on the screen, and the outlines and small pieces of near cloud were drawn from other rays in every frame: they
# flickered. Level cloud is far off and hardly moves on the screen; cloud straight overhead is the nearest there is. Now the squares go along with the wind as well (Sky.NearDrift).
#
# The scene: fair heaps seen from the ground, looking up 75 degrees with the sun among them, the camera standing, the weather's clock at 1. 1920 x 1080 with the lens at 2, which
# is the angle to a pixel of 3840 x 2160. Counted over 24 frames: pixels whose light goes one way by more than 16 steps of 255 and straight back by more than 16 in the next
# frame (a pixel that only brightens or darkens as the cloud passes is not counted), to a thousand of the picture, a frame on the average.
#   Measured on the processor, 21 December, with this check's settings: squares that ride with the camera alone 0.144, with the wind as well 0.078.
#   (With the owner's whole settings of that day: 0.28 and 0.11; at 3840 x 2160 on the card, alone: 0.12. With the clock standing the picture is the same to the last pixel either way.)
#
# It draws on the processor, a minute or two for each run. -Hardware draws on the graphics card instead (through docs-research\tools\night\card.ps1 while others work on the PC).
# -Before also runs the squares without the wind (Sky.TestNearWind=0) and says the figure, which must be OVER the limit: the fault is there to be found.
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\near-steady-check.ps1 [-Before] [-Hardware]
# The last line is NEAR STEADY CHECK PASSED or NEAR STEADY CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [double]$Most = 0.11,       # pixels to a thousand that may go by more than 16 steps and straight back, a frame
    [switch]$Before,
    [switch]$Hardware,
    [string]$Keep = ""          # a folder for the pictures (else they are thrown away)
)

$ErrorActionPreference = "Stop"
$PluginDll = (Resolve-Path $PluginDll).Path
$work = if ($Keep) { $Keep } else { Join-Path ([IO.Path]::GetTempPath()) ("ws-near-steady-" + [Guid]::NewGuid().ToString("N")) }
New-Item -ItemType Directory -Force $work | Out-Null
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices;
public static class WsNearSteady
{
    static float[] Light(string path)
    {
        using (var b = new Bitmap(path))
        {
            BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var raw = new byte[d.Stride * b.Height]; Marshal.Copy(d.Scan0, raw, 0, raw.Length); b.UnlockBits(d);
            var l = new float[b.Width * b.Height];
            for (int y = 0; y < b.Height; y++) for (int x = 0; x < b.Width; x++) { int i = y * d.Stride + x * 4; l[x + y * b.Width] = raw[i + 2] * 0.3f + raw[i + 1] * 0.6f + raw[i] * 0.1f; }
            return l;
        }
    }
    // Pixels to a thousand that go one way by more than `by` steps and straight back by more than that, a frame on the average.
    public static double Reversing(string prefix, int frames, float by)
    {
        float[] a = Light(prefix + "-000.png"), b = Light(prefix + "-001.png"); double sum = 0; int counted = 0;
        for (int f = 2; f < frames; f++)
        {
            float[] c = Light(prefix + "-" + f.ToString("000") + ".png"); long n = 0;
            for (int i = 0; i < a.Length; i++) { float one = b[i] - a[i], two = c[i] - b[i]; if (one * two < 0 && Math.Min(Math.Abs(one), Math.Abs(two)) > by) n++; }
            sum += 1000.0 * n / a.Length; counted++; a = b; b = c;
        }
        return sum / Math.Max(counted, 1);
    }
}
'@
$bad = 0
try {
    # (The owner's sun and silver lining, at the top of their sliders: bright rims are where it shows most.)
    $kept = Get-Content (Join-Path $PSScriptRoot "near-far-flight.settings.txt") | Where-Object { $_ -notmatch '^(cloudDrawNew|cloudScale|drawDetail|drawSlide|drawFixed|drawShow|silverLining|sunBrightness|sunGlare)=' }
    Set-Content -Encoding ascii (Join-Path $work "new.txt") ($kept + "cloudDrawNew=1" + "cloudScale=8" + "drawDetail=1" + "drawSlide=1" + "drawFixed=0" + "drawShow=0" + "silverLining=12" + "sunBrightness=4" + "sunGlare=2")
    $card = if ($Hardware) { 1 } else { 0 }
    $runs = @(, @("now", ""))
    if ($Before) { $runs += , @("before", ",Sky.TestNearWind=0") }
    foreach ($run in $runs) {
        $set = "Sky.TestHardware=$card,Sky.TestTrue=1,Sky.TestBig=2,Sky.TestLens=2,Sky.TestScreen=1,Sky.TestFlicker=24,Sky.TestKeep=1,Sky.TestClockRate=1,Sky.TestAway=0,Sky.TestWarm=8,Sky.TestDrawWarm=120,Sky.TestTime=0,Sky.TestDrawWaits=0," +
            "Sky.TestFlight=5,Sky.TestScene=2,Sky.TestHeight=30,Sky.TestPitch=75,Sky.TestSunUp=75,Sky.TestSunAside=0" + $run[1]
        # (In a process of its own: storm-check.ps1 sets the plugin's test fields.)
        $said = (& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "storm-check.ps1") -PluginDll $PluginDll -GameBin $GameBin -Live -SettingsFile (Join-Path $work "new.txt") -Tag "-$($run[0])" -Places 5 -Out $work -Steps 600 -Set $set | Out-String -Width 4000)
        $prefix = Join-Path $work "storm-$($run[0])"
        if (-not (Test-Path "$prefix-023.png")) { $said | Write-Output; throw "no pictures were drawn ($($run[0]))" }
        $share = [WsNearSteady]::Reversing($prefix, 24, 16)
        if ($run[0] -eq "now") {
            $ok = $share -le $Most
            if (-not $ok) { $bad++ }
            Write-Output ("{0} near cloud overhead in the wind, the camera standing: {1:0.000} pixels to a thousand flicker by more than 16 steps a frame (at most {2})" -f $(if ($ok) { "  ok    " } else { "  FAULT " }), $share, $Most)
        }
        else {
            $ok = $share -gt $Most
            if (-not $ok) { $bad++ }
            Write-Output ("{0} the same with squares that ride with the camera alone: {1:0.000} (the fault: must be over {2})" -f $(if ($ok) { "  ok    " } else { "  FAULT " }), $share, $Most)
        }
    }
}
catch { Write-Output ("failed: " + $_.Exception.Message); $bad++ }
finally { if (-not $Keep) { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue } }
if ($bad -eq 0) { Write-Output "NEAR STEADY CHECK PASSED"; exit 0 }
Write-Output "NEAR STEADY CHECK FAILED ($bad)"
exit 1
