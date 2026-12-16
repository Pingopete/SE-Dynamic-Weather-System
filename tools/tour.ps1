# The tour: lets the new weather model run in on a planet, finds the places that matter in the weather it has made, and draws them all on one sheet with a line under each.
#   low      the deepest low the sun shines on, from 40 km up          equator  heaps in the afternoon near the equator
#   cold     along its cold front, 2 km away at the cloud's height      high     high land with cloud about it
#   warm     along its warm front, the same                             fog      fog in the morning, from over it
#   rain     under its rain                                             plain    a fair day on a plain, from the ground
#   planet   the whole planet from far, with the low in the middle      desert, pole, infog, hollow   (only when asked for by name)
# A place that this weather has not got is left out, and the list says so. The ground is the model's own, in plain colours.
#
#   tour.ps1                                           the made-up planet after 600 steps of the old model's length (two and a half days of the stock planet)
#   tour.ps1 -Ground EarthLike.ground                  an installed planet, by its ground as tools\survey-list.ps1 -Only EarthLike -Save <folder> writes it
#   tour.ps1 -Places rain,fog -Steps 900 -Tag -b       some of them only, after a longer time
#   tour.ps1 -List                                     says which places there are and draws nothing
#   tour.ps1 -Places rain -Vary "RainVolume=0;AirMist=0,Sky.TestScreen=0"     each place once as it is, and once more for each set of settings between the semicolons (by their names as -Set has them)
#   tour.ps1 -Gather -Tag -b                           draws nothing: puts the pictures that are there already, from several runs with the same tag, on one sheet
#   tour.ps1 -Ask Line -With "600,0"                   one of the questions in Tour.cs in place of the tour: what the model says along a line, what the maps hold, where the walk would go through cloud
#
# Every picture has the exposure the game would give it and its way of bringing light down to the screen (Sky.TestScreen; plain light, as the other tools write it, with -Set "Sky.TestScreen=0").
# Drawn as the settings say (cloudScale 8, one frame: how the owner plays) unless -Scale says otherwise. On the graphics card (through card.ps1) 1920 x 1080 each, as large as a screen, for with a
# draw scale of 8 the cloud of a smaller picture is that much coarser; on the processor 640 x 360, half a minute or so each. -Big 1, 2 or 3: so many times 640 x 360.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$Ground = "",
    [int]$Steps = 600,
    [string]$Places = "low,cold,warm,rain,equator,high,fog,plain,planet",
    [int]$Scale = 8,
    [int]$Big = 0,
    [string]$SettingsFile = "",
    [string[]]$Set = @(),
    [string]$Out = "docs-storm",
    [string]$Tag = "",
    [string]$Sheet = "tour",
    [switch]$List,
    [string]$Vary = "",
    [switch]$Gather,
    [string]$Ask = "",
    [string]$With = ""
)

$ErrorActionPreference = "Stop"
# (No pop-up from Windows if this process dies, and the game's assemblies found by compiled code and not by a script block: see storm-check.ps1.)
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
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
$state = $plugin.GetType("WeatherSurfaces.WeatherState"); $sky = $plugin.GetType("WeatherSurfaces.Sky"); $tour = $plugin.GetType("WeatherSurfaces.Tour")
$apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
if ($SettingsFile) {
    foreach ($line in Get-Content $SettingsFile) {
        $at = $line.IndexOf("=")
        if ($at -gt 0) { $apply.Invoke($null, @($line.Substring(0, $at).Trim(), $line.Substring($at + 1).Trim())) | Out-Null }
    }
}
$apply.Invoke($null, @("cloudScale", "$Scale")) | Out-Null
$apply.Invoke($null, @("cloudFrames", "1")) | Out-Null
$sky.GetField("TestNew", $all).SetValue($null, [float]1)
$sky.GetField("TestTrue", $all).SetValue($null, [float]1)
$sky.GetField("TestScreen", $all).SetValue($null, [float]1)
if ($Ground) { $sky.GetField("TestGround", $all).SetValue($null, [string](Resolve-Path $Ground).Path) }
# (The real card only where card.ps1 has started this and holds the card's turn: that is the one place that knows whether the card may be used at all. Otherwise the processor draws, whatever -Set says.)
$card = $env:WS_CARD -eq 'held'
# Sets what is named, and gives back what it was before, so that it can be put back.
function Set-Named([string]$list) {
    foreach ($pair in ($list -split "," | Where-Object { $_ })) {
        $name, $value = $pair.Trim().Split("=")
        if ($name -eq "Sky.TestHardware") { continue }
        if ($name.StartsWith("TourMaps.")) { $field = $plugin.GetType("WeatherSurfaces.TourMaps").GetField($name.Substring(9), $all) }
        elseif ($name.StartsWith("Sky.")) { $field = $sky.GetField($name.Substring(4), $all) }
        else { $field = $state.GetField($name, $all) }
        if (-not $field) { throw "there is nothing called $name" }
        "{0}={1}" -f $name, [Convert]::ToString($field.GetValue($null), [Globalization.CultureInfo]::InvariantCulture)
        $kind = $field.FieldType
        $field.SetValue($null, $(if ($kind -eq [bool]) { $value -eq "True" -or $value -match "^[0-9.]+$" -and [float]$value -gt 0.5 } else { [Convert]::ChangeType($value, $kind, [Globalization.CultureInfo]::InvariantCulture) }))
    }
}
Set-Named ($Set -join ",") | Out-Null

$sky.GetField("TestHardware", $all).SetValue($null, [float]$(if ($card) { 1 } else { 0 }))
if ($Big -lt 1) { $Big = if ($card) { 3 } else { 1 } }
$sky.GetField("TestBig", $all).SetValue($null, [float]$Big)

if ($Ask) {
    $m = $tour.GetMethod($Ask, $all)
    $given = @($With -split "," | Where-Object { $_ -ne "" })
    $p = $m.GetParameters()
    $a = New-Object object[] $p.Length
    for ($n = 0; $n -lt $p.Length; $n++) { $a[$n] = [Convert]::ChangeType($given[$n], $p[$n].ParameterType, [Globalization.CultureInfo]::InvariantCulture) }
    Write-Output $m.Invoke($null, $a)
    exit 0
}

$found = $tour.GetMethod("Find", $all).Invoke($null, @([int]$Steps))
Write-Output $found
if ($List) { exit 0 }
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$lines = @{}
foreach ($line in ($found -split "`r?`n" | Where-Object { $_ })) { $at = $line.IndexOf(":"); $lines[$line.Substring(0, $at)] = $line.Substring($at + 2) }
$tour.GetField("Rounds", $all).SetValue($null, [int][Math]::Min($Scale * $Scale + 3, 80))
# (Only two such jobs at a time on one PC, whoever runs them. On the card the turn is card.ps1's.)
[Threading.WaitHandle[]]$turns = @('WeatherSurfacesCard2', 'WeatherSurfacesCard' | ForEach-Object { New-Object Threading.Mutex($false, $_) })
$mine = -1
if (-not $card -and -not $Gather) {
try { $mine = [Threading.WaitHandle]::WaitAny($turns, [TimeSpan]::FromMinutes(40)) }
catch [Threading.AbandonedMutexException] { $e = $_.Exception; while ($e -and $e -isnot [Threading.AbandonedMutexException]) { $e = $e.InnerException }; $mine = [Math]::Max($e.MutexIndex, 0) }
if ($mine -eq 258) { Write-Output "NOT RUN: no turn for 40 minutes"; exit 9 }
}
if ($Gather) { $Big = 3 } else { Write-Output $(if ($card) { "(drawn on the graphics card)" } else { "(drawn by the processor; no timing of this run means anything)" }) }
$paths = @(); $says = @()
foreach ($name in ($Places -split "," | Where-Object { $_ })) {
    if (-not $lines.ContainsKey($name)) { Write-Output "${name}: there is none in this weather"; continue }
    $path = Join-Path $Out ("tour-" + $name + $Tag + ".png")
    $told = Join-Path $Out ("tour-" + $name + "-told" + $Tag + ".png")
    if ($Gather) {
        if (Test-Path $path) { $paths += $path; $says += $lines[$name] } else { Write-Output "${name}: there is no picture of it" }
        if (Test-Path $told) { $paths += $told; $says += "The same as the model tells it: the ground, low cloud white by how much of the sky it fills, blue where steady rain or snow falls, the high sheet a grey veil." }
        continue
    }
    $block = $sky.GetField("TestBlock", $all)
    if ($name -eq "planet") { $block.SetValue($null, [float][Math]::Min($Scale, 2)) }      # (from far it is the fine detail that counts, and there it costs little)
    $began = Get-Date
    $said = $tour.GetMethod("Draw", $all).Invoke($null, @([string]$name, [string]$path))
    Write-Output ("{0}: {1} ({2:0} s)" -f $name, (($said -split "`n" | Where-Object { $_ -match "^ok|as the game shows|the walk:|^[a-z]" } | ForEach-Object { $_.Trim() }) -join "; "), ((Get-Date) - $began).TotalSeconds)
    $paths += $path; $says += $lines[$name]
    $n = 0
    foreach ($other in ($Vary -split ";" | Where-Object { $_ })) {
        $n++
        $path = Join-Path $Out ("tour-" + $name + $Tag + "-v$n.png")
        $was = @(Set-Named $other)
        $said = $tour.GetMethod("Draw", $all).Invoke($null, @([string]$name, [string]$path))
        Set-Named ($was -join ",") | Out-Null
        Write-Output ("{0} with {1}: {2}" -f $name, $other, (($said -split "`n" | Where-Object { $_ -match "^ok|as the game shows|the walk:|^[a-z]" } | ForEach-Object { $_.Trim() }) -join "; "))
        $paths += $path; $says += "The same with $other."
    }
    $block.SetValue($null, [float]0)
    if ($name -eq "planet" -or $name -eq "low") {
        $tour.GetMethod("Told", $all).Invoke($null, @([string]$name, [string]$told)) | Out-Null
        $paths += $told; $says += "The same as the model tells it: the ground, low cloud white by how much of the sky it fills, blue where steady rain or snow falls, the high sheet a grey veil."
    }
}
if ($mine -ge 0) { $turns[$mine].ReleaseMutex() }
if ($paths.Count -gt 0) {
    $into = Join-Path $Out ($Sheet + $Tag + ".png")
    $planet = if ($Ground) { [IO.Path]::GetFileNameWithoutExtension($Ground) } else { "the made-up planet" }
    $tour.GetMethod("Sheet", $all).Invoke($null, @([string[]]$paths, [string[]]$says, "Tour of $planet after $Steps steps, draw scale $Scale (the planet from far: $([Math]::Min($Scale, 2))), $((Get-Date).ToString('yyyy-MM-dd HH:mm'))", [string]$into, [int]$(if ($Big -gt 1) { 960 } else { 640 }))) | Out-Null
    Write-Output "the sheet: $into"
}
