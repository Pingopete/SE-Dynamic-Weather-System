# Compare matching storm-check.ps1 sequences (Sky.TestKeep=1).
# Pass their paths without -000.png. Use identical weather, camera, exposure and phases.
# Use a 1x1 reference. TestOldBlend=1 with CloudFrames=1 takes the current cloud ray.
#   .\tools\cloud-motion-error.ps1 -Reference obj\storm-now -Candidate obj\storm-8 -Frames 64
# The difference signal includes lost detail, lag and sampling noise. It cannot prove flicker.
[CmdletBinding(DefaultParameterSetName='Measure')]
param(
    [Parameter(Mandatory,ParameterSetName='Measure')][string]$Reference,
    [Parameter(Mandatory,ParameterSetName='Measure')][string]$Candidate,
    [Parameter(Mandatory,ParameterSetName='Measure')][ValidateRange(3,10000)][int]$Frames,
    [Parameter(Mandatory,ParameterSetName='Test')][switch]$SelfTest
)
$ErrorActionPreference = 'Stop'
if (-not ('CloudMotionError' -as [type])) {
Add-Type -ReferencedAssemblies System.Drawing,System.Core -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

// Weighted RGB in tenths of a level, so a change of exactly four never counts as more than four.
public sealed class CloudMotionError
{
    public int Width, Height, Frames;
    public long ReversalSites, ReferenceReversals, CandidateReversals, ResidualReversals, EdgePairs;
    public double MeanError, MeanStepError, PeakMeanStep, EdgeError;
    public int[] ResidualByMiddleFrame;

    static int[] Read(string prefix, int frame, ref int width, ref int height)
    {
        string path = prefix + "-" + frame.ToString("000") + ".png";
        if (!File.Exists(path)) throw new FileNotFoundException(path);
        using (var image = new Bitmap(path))
        {
            if (width == 0) { width = image.Width; height = image.Height; }
            if (width != image.Width || height != image.Height)
                throw new ArgumentException("Different frame size at " + path);

            var values = new int[width * height];
            var row = new byte[width * 4];
            var bits = image.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                    for (int x = 0; x < width; x++)
                        values[y*width+x] = 3*row[x*4+2] + 5*row[x*4+1] + 2*row[x*4];
                }
            }
            finally { image.UnlockBits(bits); }
            return values;
        }
    }

    static bool Reversed(int previous, int current)
    {
        return (previous > 40 && current < -40) || (previous < -40 && current > 40);
    }

    // Evaluate signed contrast on edges chosen by the reference alone. A blurred or reversed
    // edge costs more even when the candidate has fewer temporal reversals.
    void Edge(int reference, int candidate)
    {
        if (Math.Abs(reference) < 100) return;
        EdgePairs++;
        EdgeError += Math.Abs(reference - candidate);
    }

    public static CloudMotionError Measure(string reference, string candidate, int frames)
    {
        var result = new CloudMotionError { Frames = frames, ResidualByMiddleFrame = new int[frames-2] };
        int[] prevR = null, prevC = null, lastR = null, lastC = null;
        for (int f = 0; f < frames; f++)
        {
            int[] r = Read(reference, f, ref result.Width, ref result.Height);
            int[] c = Read(candidate, f, ref result.Width, ref result.Height);
            if (f == 0) { lastR = new int[r.Length]; lastC = new int[r.Length]; }
            long totalStep = 0;
            for (int p = 0; p < r.Length; p++)
            {
                result.MeanError += Math.Abs(c[p] - r[p]);
                if (p % result.Width != 0) result.Edge(r[p]-r[p-1], c[p]-c[p-1]);
                if (p >= result.Width) result.Edge(r[p]-r[p-result.Width], c[p]-c[p-result.Width]);
                if (f == 0) continue;
                int dr = r[p] - prevR[p], dc = c[p] - prevC[p];
                totalStep += dc;
                result.MeanStepError += Math.Abs(dc - dr);
                if (Reversed(lastR[p], dr)) result.ReferenceReversals++;
                if (Reversed(lastC[p], dc)) result.CandidateReversals++;
                if (Reversed(lastC[p]-lastR[p], dc-dr))
                {
                    result.ResidualReversals++;
                    result.ResidualByMiddleFrame[f-2]++;
                }
                lastR[p] = dr;
                lastC[p] = dc;
            }
            result.PeakMeanStep = Math.Max(result.PeakMeanStep, Math.Abs(totalStep)/(10.0*r.Length));
            prevR = r;
            prevC = c;
        }
        long pixels = (long)result.Width * result.Height;
        result.ReversalSites = pixels * (frames-2);
        result.MeanError /= 10.0 * pixels * frames;
        result.MeanStepError /= 10.0 * pixels * (frames-1);
        result.EdgeError = result.EdgePairs == 0 ? double.NaN : result.EdgeError / (10.0 * result.EdgePairs);
        return result;
    }
}
'@
}

if (!$SelfTest) {
    [CloudMotionError]::Measure($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Reference),
        $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Candidate), $Frames)
    return
}

# Three frames. Shared motion at the first pixel cancels. Only the second pixel flickers
# independently. The third pixel is exactly at the threshold.
$dir = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
try {
    $a = Join-Path $dir.FullName 'a'
    $b = Join-Path $dir.FullName 'b'
    for ($i=0; $i -lt 3; $i++) {
        $image = [Drawing.Bitmap]::new(3,1)
        try {
            if ($i -eq 1) { $image.SetPixel(0,0,[Drawing.Color]::White) }
            $image.Save(('{0}-{1:000}.png' -f $a,$i),[Drawing.Imaging.ImageFormat]::Png)
            if ($i -eq 1) {
                $image.SetPixel(1,0,[Drawing.Color]::FromArgb(9,9,9))
                $image.SetPixel(2,0,[Drawing.Color]::FromArgb(4,4,4))
            }
            $image.Save(('{0}-{1:000}.png' -f $b,$i),[Drawing.Imaging.ImageFormat]::Png)
        } finally { $image.Dispose() }
    }
    $same = [CloudMotionError]::Measure($a,$a,3)
    $test = [CloudMotionError]::Measure($a,$b,3)
    if ($same.ResidualReversals -or $same.MeanStepError -or $same.MeanError -or $same.EdgeError -or
        $test.ReferenceReversals -ne 1 -or $test.CandidateReversals -ne 2 -or $test.ResidualReversals -ne 1 -or
        $test.ResidualByMiddleFrame[0] -ne 1 -or $test.ReversalSites -ne 3 -or $test.EdgePairs -ne 1 -or
        $test.EdgeError -ne 9 -or $test.MeanStepError -ne (13/3) -or $test.MeanError -ne (13/9)) {
        throw 'Unexpected synthetic motion measurements.'
    }
    $missing = $false
    try { [CloudMotionError]::Measure($a,$b,4) | Out-Null } catch [IO.FileNotFoundException] { $missing = $true }
    if (!$missing) { throw 'Accepted a missing frame.' }
    $other = [Drawing.Bitmap]::new(1,3)
    try { $other.Save("$b-002.png",[Drawing.Imaging.ImageFormat]::Png) } finally { $other.Dispose() }
    $mismatch = $false
    try { [CloudMotionError]::Measure($a,$b,3) | Out-Null } catch [ArgumentException] { $mismatch = $true }
    if (!$mismatch) { throw 'Accepted a mismatched frame.' }
    Write-Output 'Cloud motion checks passed.'
} finally {
    foreach ($prefix in $a,$b) {
        foreach ($i in 0..2) { [IO.File]::Delete(('{0}-{1:000}.png' -f $prefix,$i)) }
    }
    [IO.Directory]::Delete($dir.FullName)
}
