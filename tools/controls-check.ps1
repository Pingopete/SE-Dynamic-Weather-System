# Offline check of the new weather's controls (menu: GLOBAL, under "New weather system"; WeatherState.Model.cs, AirControls.cs).
# Run after building; the game is not needed, nothing is drawn and no shader is compiled.
#
# Each control is set where the menu sets it and comes into the model by the game's own way (WeatherMap.ControlsCheck.cs).
#
#   1. Each control at 0, at a half and at 2, on the stock planet's ground: 600 steps of a minute from the beginning, the first
#      240 not counted. What is counted (clear sky, cloud, wind, showers, thunder, steady rain, drizzle, fog, warmth, lows) has to
#      be what the design says it does (build-model.md, section 9, and the numbers it was taken from, which are below). The design
#      counted some minutes before its last rules, and the weather is tuned after it: so "what it says" is its number itself, or
#      so many times what this build has with every control at 1 as the design had, or anything between the two; and within a fifth
#      of that, or what chance moves it by. How hard it falls and the dust, which the design did not count, have to go with theirs.
#   2. A control moved and put back leaves no trace: at once, not a bit; after it stood at 0 or at 3 for two crossings, none
#      within ten crossings (cloud over the planet within two hundredths of the sky).
#   3. With controls off 1: the sums done eight at a time and one at a time are the same; a weather copied out and put back goes
#      on the same; and with all of them at 0, at 3 and at random nothing breaks.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\controls-check.ps1 -Ground <EarthLike.ground> [-Part 1,2,3] [-Only Moisture,Wind] [-Values 0,2]
#         (tools\survey-list.ps1 -Save <folder> writes the ground files.)
#         -Soon: how soon a control shows after it is moved; -Words: the lines under the switch at some places of a real run
#         (one of them in a file is what menu-check.ps1 -Says wants). Neither is a check.
# The last line is CONTROLS CHECK PASSED or CONTROLS CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$Ground = "",
    [string]$Part = "1,2,3",
    [string]$Only = "",
    [string]$Values = "0,0.5,2",
    [int]$Steps = 600,
    [int]$Skip = 240,
    [switch]$Soon,
    [switch]$Words
)

$ErrorActionPreference = "Stop"
if (-not $Ground) { Write-Host "CONTROLS CHECK FAILED: it needs the stock planet's ground (-Ground <EarthLike.ground>; tools\survey-list.ps1 -Save <folder> writes it)."; exit 1 }
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
# The game's assemblies are found by compiled code, not by a script block (see tools\storm-check.ps1 for why).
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
[Reflection.Assembly]::LoadFrom((Join-Path $GameBin "VRage.Math.dll")) | Out-Null
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$map = $plugin.GetType("WeatherSurfaces.WeatherMap")
$sky = $plugin.GetType("WeatherSurfaces.Sky")
$sky.GetField("TestNew", $all).SetValue($null, [single]1)
$sky.GetField("TestGround", $all).SetValue($null, (Resolve-Path $Ground).Path)

$script:faults = 0
function Show-Line([bool]$holds, [string]$what) {
    if ($holds) { Write-Host ("  ok     " + $what) } else { $script:faults++; Write-Host ("  FAULT  " + $what) }
}
function Show-Lines([string]$text) {
    foreach ($line in ($text -split "`n")) {
        if ($line -match "^\s*FAULT") { $script:faults++ }
        if ($line) { Write-Host $line }
    }
}

# What the design's own runs gave (the same planet, seed and steps): clear % of the planet, cloud, high cloud, wind on the ground
# m/s, gale %, showers %, thunder %, steady rain %, drizzle %, fog %, degrees, lows, the strongest wind m/s. (Two of them, no wind
# and lows twice as wide, came out otherwise than in the design's table. Its prototype, with the last rules in it, was run again for
# these two and gives to the bit what the plugin gives; their numbers are from there.)
$table = @{}
foreach ($row in @'
none 1 28.8 0.33 0.08 4.3 0.5 0.94 0.10 4.0 1.9 0.7 11.7 24.6 27
Moisture 0 100.0 0.00 0.00 4.4 0.6 0.00 0.00 0.0 0.0 0.0 12.2 22.3 23
Moisture 0.5 96.6 0.01 0.01 4.4 0.6 0.02 0.00 0.2 0.0 0.0 12.3 22.0 25
Moisture 2 3.8 0.74 0.21 4.3 0.6 1.49 0.18 10.1 17.4 4.7 11.3 25.5 28
Rising 0 35.3 0.33 0.03 4.3 0.5 0.00 0.00 3.0 4.2 1.2 11.9 23.7 27
Rising 0.5 29.9 0.33 0.06 4.3 0.5 0.24 0.02 3.8 2.9 0.8 11.8 24.7 28
Rising 2 28.0 0.33 0.10 4.3 0.5 1.66 0.19 4.7 1.4 0.6 11.6 24.5 28
Lid 0 31.5 0.31 0.05 4.3 0.5 3.20 0.35 4.0 0.4 0.8 11.4 25.4 28
Lid 0.5 28.4 0.34 0.08 4.3 0.4 1.05 0.11 4.3 2.0 0.8 11.7 25.5 27
Lid 2 28.8 0.33 0.08 4.3 0.5 0.88 0.10 3.9 2.1 0.7 11.7 24.0 28
Instability 0 27.4 0.36 0.05 4.3 0.4 0.00 0.00 4.4 3.1 0.7 11.8 24.1 28
Instability 0.5 28.2 0.34 0.07 4.3 0.4 0.63 0.05 4.0 2.4 0.7 11.8 23.9 29
Instability 2 29.7 0.32 0.09 4.3 0.5 1.20 0.16 4.1 1.7 0.7 11.7 24.0 28
Wind 0 16.1 0.26 0.00 0.0 0.0 0.62 0.05 0.0 0.0 0.0 11.7 15.7 0
Wind 0.5 31.1 0.30 0.02 2.2 0.0 0.74 0.07 1.4 1.1 1.4 11.7 22.3 11
Wind 2 28.2 0.38 0.20 8.4 4.4 1.07 0.13 14.3 3.0 0.5 11.8 20.3 63
Spin 0 20.1 0.34 0.20 6.5 0.3 1.80 0.28 5.3 0.1 0.2 13.0 19.2 26
Spin 0.5 29.0 0.33 0.10 4.3 0.4 0.96 0.12 4.9 2.0 0.7 12.1 24.8 27
Spin 2 29.8 0.34 0.07 4.2 0.4 0.92 0.09 3.9 2.6 0.6 11.6 20.2 21
LowsLikely 0 30.8 0.31 0.06 3.9 0.0 0.80 0.08 1.4 2.0 0.4 11.7 0.0 10
LowsLikely 0.5 29.7 0.33 0.07 4.2 0.4 0.88 0.10 3.2 2.0 0.5 11.7 12.4 15
LowsLikely 2 28.7 0.34 0.10 4.5 1.2 1.03 0.12 5.8 2.1 0.8 11.7 38.3 28
LowsSize 0 30.8 0.31 0.06 3.9 0.0 0.80 0.08 1.4 2.0 0.4 11.7 1.8 10
LowsSize 0.5 30.4 0.32 0.06 4.0 0.0 0.82 0.09 1.9 2.0 0.5 11.7 14.9 27
LowsSize 2 18.8 0.43 0.12 5.0 2.5 1.02 0.12 6.8 5.3 3.2 13.2 16.3 23
LowsStrength 0 30.3 0.32 0.05 3.8 0.0 0.81 0.09 1.3 1.9 0.6 11.7 20.7 10
LowsStrength 0.5 29.4 0.33 0.07 4.1 0.0 0.89 0.10 2.6 2.0 0.7 11.7 23.8 14
LowsStrength 2 28.9 0.35 0.10 4.8 2.3 1.03 0.12 6.2 2.5 0.7 11.9 19.0 50
High 0 28.8 0.33 0.00 4.3 0.4 0.97 0.11 4.3 2.1 0.7 11.7 24.8 31
High 0.5 28.8 0.33 0.04 4.3 0.4 0.97 0.11 4.3 2.1 0.7 11.7 24.0 28
High 2 29.4 0.33 0.16 4.3 0.4 0.92 0.10 4.3 2.1 0.7 11.7 25.2 27
Rain 0 29.3 0.34 0.09 4.3 0.4 1.23 0.14 4.2 2.5 0.6 11.8 24.4 27
Rain 0.5 29.2 0.34 0.08 4.3 0.4 1.09 0.12 4.5 2.4 0.6 11.8 24.7 27
Rain 2 29.3 0.32 0.07 4.3 0.5 0.75 0.08 4.0 1.4 0.8 11.7 25.2 28
Heat 0 48.2 0.23 0.04 3.8 0.0 0.00 0.00 2.0 2.5 0.0 -17.8 0.0 7
Heat 0.5 36.1 0.28 0.04 4.0 0.0 0.12 0.01 1.8 2.8 0.2 -3.0 5.0 12
Heat 2 26.7 0.40 0.23 5.4 2.3 2.10 0.31 15.6 1.6 2.2 41.4 54.3 31
'@ -split "`r?`n") {
    $bits = $row -split " "
    if ($bits.Count -gt 2) { $table["$($bits[0]) $($bits[1])"] = [double[]]($bits[2..($bits.Count - 1)] | ForEach-Object { [double]::Parse($_, [Globalization.CultureInfo]::InvariantCulture) }) }
}
# How far chance alone moves each of them from one run to another (the runs of controls that have nothing to do with it lie so far apart).
$chance = @(2.0, 0.02, 0.015, 0.2, 0.5, 0.10, 0.03, 0.7, 0.6, 0.35, 0.5, 4.0, 9.0)
function Find-Wrong([double[]]$got, [double[]]$want, [double[]]$one, [double[]]$asked) {
    for ($n = 0; $n -lt 13; $n++) {
        # (Warmth is so many degrees more or less, everything else so many times as much.)
        $here = if ($n -eq 10) { $one[$n] + $want[$n] - $asked[$n] } else { $want[$n] * $one[$n] / [Math]::Max($asked[$n], 1e-6) }
        $least = [Math]::Min($here, $want[$n]); $most = [Math]::Max($here, $want[$n])
        if ($got[$n] -lt $least - [Math]::Max(0.2 * [Math]::Abs($least), $chance[$n]) -or $got[$n] -gt $most + [Math]::Max(0.2 * [Math]::Abs($most), $chance[$n])) {
            "$($counted[$n]) is $($got[$n].ToString('0.00', $plain)), and the design has $($want[$n].ToString('0.00', $plain)) (by this build's own weather $($here.ToString('0.00', $plain)))"
        }
    }
}

$run = $map.GetMethod("ControlsRun", $all)
$names = @($map.GetField("ControlNames", $all).GetValue($null))
$counted = @($map.GetField("ControlsCounted", $all).GetValue($null))
$plain = [Globalization.CultureInfo]::InvariantCulture
$began = Get-Date

if ($Words) { Write-Host ([string]$map.GetMethod("ControlsWords", $all).Invoke($null, @([int]400))) }
if ($Soon) {
    foreach ($pair in @(@("Moisture", 2), @("Moisture", 0), @("Wind", 2), @("Heat", 2), @("Heat", 0), @("LowsLikely", 2), @("LowsLikely", 0), @("Rising", 0))) {
        Write-Host ([string]$map.GetMethod("ControlsSoon", $all).Invoke($null, @([string]$pair[0], [single]$pair[1], [int]400, [int]25)))
    }
}

$parts = $Part -split ","
if ($parts -contains "1") {
    Write-Host ("each control by itself: " + $Steps + " steps, the first " + $Skip + " not counted")
    Write-Host ("control         at   " + (($counted | ForEach-Object { "{0,9}" -f $_ }) -join " "))
    $one = [single[]]$run.Invoke($null, @([string]"", [single]1, $Steps, $Skip))
    $write = { param($name, $at, $numbers) Write-Host (("{0,-13} {1,4} " -f $name, $at) + ((0..($numbers.Count - 1) | ForEach-Object { "{0,9}" -f $numbers[$_].ToString($(if ($_ -lt 13) { "0.00" } else { "0.0000" }), $plain) }) -join " ")) }
    & $write "none" "" $one
    $asked = $table["none 1"]
    Write-Host ("the design's       " + (($asked | ForEach-Object { "{0,9}" -f $_.ToString("0.00", $plain) }) -join " "))
    foreach ($name in $names) {
        if ($Only -and ($Only -split ",") -notcontains $name) { continue }
        $falls = @{}; $dust = @{}
        foreach ($at in ($Values -split "," | ForEach-Object { [single]::Parse($_, $plain) })) {
            $got = [single[]]$run.Invoke($null, @([string]$name, [single]$at, $Steps, $Skip))
            $text = $at.ToString("0.#", $plain)
            & $write $name $text $got
            $falls[$text] = $got[13]; $dust[$text] = $got[14]
            $want = $table["$name $text"]
            if ($want -eq $null) { continue }
            $wrong = @(Find-Wrong $got $want $one $asked)
            Show-Line ($wrong.Count -eq 0) ("$name at $text" + $(if ($wrong.Count) { ": " + ($wrong -join "; ") } else { ": as the design has it, all thirteen numbers" }))
        }
        if ($name -eq "Rain" -and $falls.ContainsKey("0") -and $falls.ContainsKey("2")) {
            Show-Line ($falls["0"] -eq 0 -and $falls["2"] -gt 1.3 * $one[13]) ("Rain: what falls is " + $falls["0"].ToString("0.0000", $plain) + " at 0, " + $one[13].ToString("0.0000", $plain) + " at 1 and " + $falls["2"].ToString("0.0000", $plain) + " at 2 (a mean over the planet, 1 = as hard as it can)")
        }
        if ($name -eq "Rain") { Show-Lines ([string]$map.GetMethod("ControlsCells", $all).Invoke($null, @([int]150))) }
        if ($name -eq "Dust" -and $dust.ContainsKey("0") -and $dust.ContainsKey("2")) {
            Show-Line ($dust["0"] -eq 0 -and $dust["2"] -gt 1.3 * $one[14] -and $one[14] -gt 0) ("Dust: lifted is " + $dust["0"].ToString("0.0000", $plain) + " at 0, " + $one[14].ToString("0.0000", $plain) + " at 1 and " + $dust["2"].ToString("0.0000", $plain) + " at 2 (a mean over the planet, in hundredths of the thickest)")
        }
    }
}

if ($parts -contains "2") {
    Write-Host "a control moved and put back:"
    Show-Lines ([string]$map.GetMethod("ControlsTrace", $all).Invoke($null, @([int]300, [int]200, [int]1000)))
}

if ($parts -contains "3") {
    Write-Host "with the controls off 1:"
    Show-Lines ([string]$map.GetMethod("ControlsSound", $all).Invoke($null, @([int]250)))
}

Write-Host ("(" + ((Get-Date) - $began).TotalMinutes.ToString("0.0", $plain) + " minutes)")
if ($script:faults -eq 0) { Write-Host "CONTROLS CHECK PASSED" } else { Write-Host "CONTROLS CHECK FAILED ($($script:faults) faults)"; exit 1 }
