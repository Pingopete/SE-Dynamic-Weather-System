# Offline check of the test in the game, `/ws test` (OneTest*.cs, PerfRows.cs, PerfTrace.cs, FrameTest.cs, FrameSums.cs). The game is not started and no card is used.
#
# The whole course is run on a made-up clock with made-up frames whose answer is known: every eighth of them long, as the cloud maps make them. By the
# plugin's own code (OneTest.Check.cs):
#   0. With no test on, 500 frames ask the card nothing, write nothing and make no memory (counted).
#   1. The whole course: no longer than two and a half minutes; the speed, the beat of the long frames, their cause and what each part saves come out as they
#      were made; the clean parts ask no card timer, write no row and make no memory (counted); the report made again from the file is the same.
#   2. With the weather's clock standing still and the game getting slower: said loudly. What changed in the settings. In rain: what falls is looked at too,
#      and the rows of the PERFORMANCE page that had no time in the first test.
#   3. Ended in the middle in every way there is: everything back on, the file and the report written, and why it ended said.
#   4. The newest ten are kept, and nothing is let go that the test did not write.
# -Show: where to put the report of the whole course, to be read. -Real: a data file or an old recording from the game to make a report of, and nothing else (-RealShow: where to put it).
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$Show, [string]$Real, [string]$RealShow
)
$ErrorActionPreference = "Stop"
# (Found by compiled code and not by a script block: one asked in the middle of another's search can call itself until the stack is gone. See tools\warm-shaders.ps1.)
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsTestResolver {
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        lock (Cache) {
            if (Cache.TryGetValue(name, out a)) return a;
            Cache[name] = null;
            string p = Path.Combine(Bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
            return a; } }; }
}
"@
[WsTestResolver]::Bin = $GameBin
[WsTestResolver]::Install()
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math", "VRage.Library", "VRage", "VRage.Game", "VRage.Render", "Sandbox.Common", "Sandbox.Graphics", "Sandbox.Game", "0Harmony") {
    $file = Join-Path $GameBin "$name.dll"
    if (Test-Path $file) { [Reflection.Assembly]::LoadFrom($file) | Out-Null }
}
$harmony = Join-Path (Split-Path (Resolve-Path $PluginDll).Path) "0Harmony.dll"
if (Test-Path $harmony) { [Reflection.Assembly]::LoadFrom($harmony) | Out-Null }
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$plugin.GetType("WeatherSurfaces.ShaderBin").GetField("_folder", $all).SetValue($null, [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot "..\obj\test-shaders")).FullName)
if ($Real) {
    $report = $plugin.GetType("WeatherSurfaces.OneTestReport").GetMethod("FromFile", $all).Invoke($null, [object[]]@([string]$Real))
    $text = $report.GetType().GetMethod("Text", $all).Invoke($report, $null)
    Write-Host ($report.GetType().GetProperty("Chat", $all).GetValue($report))
    if ($RealShow) { [IO.File]::WriteAllText($RealShow, $text) } else { Write-Host $text }
    exit 0
}
$folder = Join-Path ([IO.Path]::GetTempPath()) ("ws-one-test-" + [Guid]::NewGuid().ToString("N"))
[IO.Directory]::CreateDirectory($folder) | Out-Null
$told = if ($Show) { $Show } else { "$folder.txt" }
$device = New-Object SharpDX.Direct3D11.Device ([SharpDX.Direct3D.DriverType]::Warp)
$watch = [Diagnostics.Stopwatch]::StartNew()
try {
    $arguments = [object[]]@($device.PSObject.BaseObject, [string]$folder, [string]$told)
    $said = $plugin.GetType("WeatherSurfaces.OneTest").GetMethod("Check", $all).Invoke($null, $arguments)
}
catch {
    $why = $_.Exception
    while ($why.InnerException) { $why = $why.InnerException }
    Write-Host $why.ToString()
    Write-Host "ONE TEST CHECK FAILED" -ForegroundColor Red
    exit 1
}
finally { if ($folder -like "*ws-one-test-*") { Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue } }
$faults = @($said | Where-Object { -not $_.StartsWith("+") })
# The long report of tools\perf-report.js, from the same file: the same trials, each by the card's parts the file names.
$node = (Get-Command node -ErrorAction SilentlyContinue).Source
if ($node -and (Test-Path "$told.tsv.gz")) {
    $long = (& $node (Join-Path $PSScriptRoot 'perf-report.js') "$told.tsv.gz") -join "`n"
    $lines = @($long -split "`n" | Where-Object { $_ -match '^ +[+-]?\d+\.\d\d .*  (card|frame|uncap) .*  (cloud maps refresh|surface effects|everything of ours)$' })
    if ($LASTEXITCODE -ne 0 -or $long -notmatch 'FRAME TEST' -or $lines.Count -ne 3) { $faults += 'perf-report'; Write-Host "tools\perf-report.js does not read the test's file as it should ($($lines.Count) of 3 lines): $($long.Substring(0, [Math]::Min(1500, $long.Length)))" }
    else { Write-Host '+ tools\perf-report.js reads the packed file:'; $lines | ForEach-Object { Write-Host "    $_" } }
}
if ($told -like "$folder*") { Remove-Item "$folder.txt*" -Force -ErrorAction SilentlyContinue } else { Remove-Item "$told.tsv.gz" -Force -ErrorAction SilentlyContinue }
Write-Host ("{0:0.0} s" -f $watch.Elapsed.TotalSeconds)
if ($faults.Count) { Write-Host "ONE TEST CHECK FAILED: $($faults.Count) faults" -ForegroundColor Red; exit 1 }
Write-Host "ONE TEST CHECK PASSED" -ForegroundColor Green
