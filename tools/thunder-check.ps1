# Thunder, made outside the game for listening to: a handful of flashes at different distances, written as WAV files.
# Listen on headphones (the "speakers" ones are for loudspeakers).
#
#   tools\thunder-check.ps1                  the usual set, into docs-thunder
#   tools\thunder-check.ps1 -Seed 7          the same places, other bolts
#   tools\thunder-check.ps1 -Crack 2 -Peals 2 -Width 0.5 -OutDir docs-thunder\try    with other settings
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),      # (never the installed one: Windows Defender took that away on 22 December 2026 when this script had loaded it)
    [string]$OutDir = (Join-Path (Split-Path $PSScriptRoot -Parent) "docs-thunder"),
    [int]$Seed = 1,
    [double]$Crack = 1,
    [double]$Peals = 1,
    [double]$Width = 1
)

$ErrorActionPreference = "Stop"
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static"
$synth = $plugin.GetType("WeatherSurfaces.ThunderSynth")
$render = $synth.GetMethod("Render", $all)
$write = $synth.GetMethod("WriteWav", $all)
$measure = $synth.GetMethod("Measure", $all)
New-Item -ItemType Directory -Force $OutDir | Out-Null

# name, metres off, degrees round to the right, height of its top, to the ground, strokes, headphones, indoors
$set = @(
    @("1-close-300m",            300.0,   40.0, 2500.0, $true,  3, $true,  0.0),
    @("2-near-1km",             1000.0,  -60.0, 2500.0, $true,  2, $true,  0.0),
    @("3-middling-3km",         3000.0,   20.0, 3000.0, $true,  4, $true,  0.0),
    @("4-far-8km",              8000.0, -110.0, 3000.0, $true,  2, $true,  0.0),
    @("5-in-cloud-overhead",     500.0,    0.0, 3000.0, $false, 1, $true,  0.0),
    @("6-in-cloud-5km",         5000.0,   90.0, 3500.0, $false, 1, $true,  0.0),
    @("7-near-1km-indoors",     1000.0,  -60.0, 2500.0, $true,  2, $true,  1.0),
    @("8-near-1km-speakers",    1000.0,  -60.0, 2500.0, $true,  2, $false, 0.0)
)

$n = 0
foreach ($one in $set) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $call = [object[]]@([double]$one[1], [double]$one[2], [double]$one[3], [bool]$one[4], [int]$one[5], [int]($Seed * 100 + $n), [bool]$one[6], [double]$one[7], $Crack, $Peals, $Width)
    $samples = $render.Invoke($null, $call)
    $watch.Stop()
    $path = Join-Path $OutDir ($one[0] + ".wav")
    $write.Invoke($null, [object[]]@([string]$path, $samples.PSObject.BaseObject)) | Out-Null
    $note = $synth.GetField("LastNote", $all).GetValue($null)
    $heard = $measure.Invoke($null, [object[]]@(, $samples.PSObject.BaseObject))
    Write-Host ("{0}: {1}; {2}; made in {3:0.00} s" -f $one[0], $note, $heard, $watch.Elapsed.TotalSeconds)
    $n++
}

Write-Host "written to $OutDir"
