# Offline check of the new weather's controls (menu: GLOBAL, under "New weather system"; WeatherState.Model.cs, AirControls.cs).
# Run after building; the game is not needed, nothing is drawn and no shader is compiled.
#
# Each control is set where the menu sets it and comes into the model by the game's own way (WeatherMap.ControlsCheck.cs).
#
#   1. Each control at 0, at a half and at 2, on the stock planet's ground: 600 steps of a minute from the beginning, the first
#      240 not counted. What is counted (clear sky, cloud, wind, showers, thunder, steady rain, drizzle, fog, warmth, lows, how hard
#      it falls, dust) has to be what the menu's help says of the control. The promises stand below in numbers. They are what the
#      design has each control do (build-model.md, section 9), as much of it as the weather has had since it was tuned (stage M6).
#      So when it is tuned again, this says which help text (WsMenu.cs) has to be put right with it.
#   2. A control moved and put back leaves no trace: at once, not a bit; after it stood at 0 or at 3 for two crossings, none
#      within ten crossings (cloud over the planet within two hundredths of the sky, the mean of the last third of them). What is still
#      there then has to be gone in the five crossings after. (Sun's heat at 3 is such a one: 52 degrees, and seven times the water in
#      the air. When that has rained out the ground is soaked, and it is cloudier until it has dried, some twelve crossings after.)
#   3. With controls off 1: the sums done eight at a time and one at a time are the same; a weather copied out and put back goes
#      on the same; and with all of them at 0, at 3 and at random nothing breaks.
#   4. At time speed 1, the four that work on the carried state (Moisture, Sun's heat, How many lows, Planet's spin) each moved to 2:
#      two thirds of what it changes is shown within 5 s of letting go (WeatherMap.Turn.cs brings the weather round to it), the same
#      cells stand round a stormy place before and after, and the clock that is shown runs at 1 all through. (A step of the model is
#      taken to be 30 ms there; in the game a hundred quick steps took 2.1 to 2.4 s.)
#
# (The model as the design had it was held against the design's own table first, every control at 0, 0.5 and 2, and against the
# design's own program, bit for bit: both on 15 December 2026, before the tuning.)
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\controls-check.ps1 -Ground <EarthLike.ground> [-Part 1,2,3] [-Only Moisture,Wind] [-Values 0,2]
#         (-Only goes for the first two parts; the whole takes a quarter of an hour and more. -Threads: how many weathers the second part follows at a time.)
#         (tools\survey-list.ps1 -Save <folder> writes the ground files.)
#         -From <file>: the first part goes by the numbers in the output of an earlier run and runs nothing: for when only the help
#         texts, and the promises with them, have been changed.
#         -Left: what is left of the controls of -Only that stood at -Values for a while and were put back, every hundred steps after it,
#         beside the same weather never touched: for when the second part finds a trace, to see in what it lies and how long it lasts.
#         -AtSpeed: the time speed of the fourth part (1, the owner's, unless asked).
#         -Soon: how soon some of the controls (or those of them that -Only names) show after they are moved; -Words: the lines under the switch at some places of a real run
#         (one of them in a file is what menu-check.ps1 -Says wants). None of the three is a check.
# The last line is CONTROLS CHECK PASSED or CONTROLS CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Ground = "",
    [string]$Part = "1,2,3,4",
    [string]$Only = "",
    [string]$Values = "0,0.5,2",
    [int]$Steps = 600,
    [int]$Skip = 240,
    [string]$From = "",
    [int]$Threads = 4,
    [single]$AtSpeed = 1,
    [switch]$Soon,
    [switch]$Left,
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

# What the menu's help promises of each control, in numbers: at a value, each number named lies between the two that follow it, as
# it is or (x) as so many times what it is with every control at 1. (shower% and thunder% are the share of the ground they are over at
# any moment, showers wherever their rain is seen, also its thin edge, so they move less with a control than where they pour; steady%,
# drizzle% and fog% the share that has them; falls: how hard it rains or snows, the mean over the planet.)
# (Set anew on 23 December 2026 for the one weather there is now, from what it does on EarthLike's ground in this check's own ten hours; a slider with SettingCurve in the menu is set where the menu sets it.)
$promises = @{}
foreach ($row in @'
none 1 | clear% 17 28; degrees 10 14; lows 9 18; most 16 30; shower% 1.5 4; thunder% 0.02 0.09
Moisture 0 | clear% 1.6x 2.4x; falls 0.3x 0.65x; shower% 0.25x 0.6x
Moisture 0.5 | clear% 1.2x 1.7x; falls 0.55x 0.9x
Moisture 2 | clear% 0.5x 0.9x; falls 1.1x 1.6x; steady% 1.05x 1.5x
Moisture 3 | clear% 0.3x 0.7x; cloud 1.15x 1.6x; falls 1.25x 2x; steady% 1.15x 1.8x
Rain 0 | falls 0 0; cloud 0.9x 1.15x
Rain 0.5 | falls 0.45x 0.75x
Rain 2 | falls 1.4x 2.2x; thunder% 0.6x 1x
Wind 0 | wind 0.2x 0.4x; steady% 0 0.35x
Wind 0.5 | wind 0.45x 0.7x
Wind 2 | wind 1.15x 1.6x; gale% 1.5 8; steady% 1.1x 1.9x
Wind 3 | wind 1.4x 2.1x; gale% 4 14; steady% 1.4x 2.4x
Heat 0 | degrees 0 6; shower% 0 0.6x; thunder% 0 0.1x
Heat 0.5 | degrees 5 10; shower% 0.4x 0.95x; thunder% 0 0.4x
Heat 2 | degrees 15 21; shower% 1.05x 1.8x; thunder% 1.1x 2.5x
Heat 3 | degrees 21 28; shower% 1.4x 2.5x; thunder% 1.8x 4x
High 0 | high 0 0.001
High 0.5 | high 0.4x 0.6x
High 2 | high 1.6x 2.2x
Dust 0 | dust% 0 0
Dust 0.5 | dust% 0.3x 0.7x
Dust 2 | dust% 1.3x 2.6x
Spin 0 | wind 0.8x 1.3x; cloud 0.85x 1.25x
Spin 0.5 | wind 0.9x 1.1x; cloud 0.9x 1.15x
Spin 2 | wind 0.85x 1.15x; cloud 0.9x 1.15x
Spin 3 | wind 0.9x 1.35x; cloud 0.9x 1.2x
Rising 0 | shower% 0 0; thunder% 0 0
Rising 0.5 | shower% 0.15x 0.5x
Rising 2 | shower% 1.7x 3x; thunder% 1.4x 3x
Rising 3 | shower% 2.4x 4.5x; thunder% 1.8x 4.5x
Instability 0 | shower% 0.5x 1x; thunder% 0x 0.1x
Instability 0.5 | shower% 0.7x 1.05x; thunder% 0.3x 0.85x
Instability 2 | shower% 0.85x 1.3x; thunder% 1x 2.5x
Instability 3 | thunder% 1.3x 4x
Lid 0 | shower% 1.15x 2x; thunder% 1.1x 2.5x
Lid 0.5 | shower% 1.05x 1.5x
Lid 2 | shower% 0.4x 0.85x
Lid 3 | shower% 0.25x 0.7x; thunder% 0.3x 0.8x
LowsLikely 0 | lows 0 0; steady% 0.25x 0.55x
LowsLikely 0.5 | lows 0.75x 1x
LowsLikely 2 | lows 1x 1.4x; steady% 0.95x 1.4x
LowsLikely 3 | lows 1.1x 2.2x; steady% 1.1x 2.2x
LowsSize 0 | steady% 0.35x 0.7x
LowsSize 0.5 | steady% 0.5x 0.85x
LowsSize 2 | cloud 1.05x 1.3x; steady% 1.2x 1.9x
LowsSize 3 | lows 0.35x 0.85x; steady% 1.6x 2.8x
LowsStrength 0 | most 0 16; gale% 0 0.2; steady% 0.55x 0.9x
LowsStrength 0.5 | most 0.4x 0.8x
LowsStrength 2 | most 1.05x 2x; gale% 1 5
LowsStrength 3 | most 1.15x 2.5x; gale% 1.5 7
'@ -split "`r?`n") {
    $two = $row -split "\|"
    if ($two.Count -eq 2) { $promises[$two[0].Trim()] = $two[1].Trim() }
}
function Find-Wrong([string]$promise, [double[]]$got, [double[]]$one) {
    foreach ($bit in ($promise -split ";")) {
        $words = $bit.Trim() -split "\s+"
        if ($words.Count -ne 3) { "the check cannot read its own promise '$bit'"; continue }
        $n = [Array]::IndexOf($short, $words[0])
        if ($n -lt 0) { "the check asks for '$($words[0])', which is not counted"; continue }
        $ends = @($words[1..2] | ForEach-Object { if ($_.EndsWith("x")) { [double]::Parse($_.TrimEnd("x"), $plain) * $one[$n] } else { [double]::Parse($_, $plain) } })
        if ($got[$n] -lt $ends[0] - 1e-6 -or $got[$n] -gt $ends[1] + 1e-6) {
            $times = if ($one[$n] -gt 0) { " ($(($got[$n] / $one[$n]).ToString('0.00', $plain)) times what it is at 1)" } else { "" }
            "$($words[0]) is $($got[$n].ToString('0.###', $plain))$times, and the menu's help promises $($words[1]) to $($words[2])"
        }
    }
}

$run = $map.GetMethod("ControlsRun", $all)
$names = @($map.GetField("ControlNames", $all).GetValue($null))
$counted = @($map.GetField("ControlsCounted", $all).GetValue($null))
$short = @($counted | ForEach-Object { ($_ -split " ")[0] })
$plain = [Globalization.CultureInfo]::InvariantCulture
$began = Get-Date

if ($Words) { Write-Host ([string]$map.GetMethod("ControlsWords", $all).Invoke($null, @([int]400))) }
if ($Soon) {
    foreach ($pair in @(@("Moisture", 2), @("Moisture", 0), @("Wind", 2), @("Heat", 2), @("Heat", 0), @("LowsLikely", 2), @("LowsLikely", 0), @("Rising", 0))) {
        if ($Only -and ($Only -split ",") -notcontains $pair[0]) { continue }
        Write-Host ([string]$map.GetMethod("ControlsSoon", $all).Invoke($null, @([string]$pair[0], [single]$pair[1], [int]400, [int]25)))
    }
}

if ($Left) {
    foreach ($name in ($Only -split ",")) {
        foreach ($at in ($Values -split "," | ForEach-Object { [single]::Parse($_, $plain) })) {
            Write-Host ([string]$map.GetMethod("ControlsLeft", $all).Invoke($null, @([string]$name, $at, [int]300, [int]200, [int]1600, [int]100)))
        }
    }
}

$parts = $Part -split ","
if ($parts -contains "1") {
    Write-Host ("each control by itself: " + $Steps + " steps, the first " + $Skip + " not counted")
    Write-Host ("control         at   " + (($counted | ForEach-Object { "{0,9}" -f $_ }) -join " "))
    # (A row as it was written: the control, its value, and the numbers.)
    $written = @{}
    if ($From) {
        foreach ($line in (Get-Content $From)) {
            $bits = $line.Trim() -split "\s+"
            if ($bits[0] -eq "none" -and $bits.Count -eq $counted.Count + 1) { $written["none 1"] = [double[]]($bits[1..($bits.Count - 1)] | ForEach-Object { [double]::Parse($_, $plain) }) }
            elseif ($names -contains $bits[0] -and $bits.Count -eq $counted.Count + 2) { $written["$($bits[0]) $($bits[1])"] = [double[]]($bits[2..($bits.Count - 1)] | ForEach-Object { [double]::Parse($_, $plain) }) }
        }
        Write-Host "(the numbers are those of $From)"
    }
    function Get-Run([string]$name, [single]$at, [string]$row) {
        if ($From) { return $written[$row] }
        return [double[]][single[]]$run.Invoke($null, @([string]$name, $at, $Steps, $Skip))
    }
    $one = Get-Run "" 1 "none 1"
    $write = { param($name, $at, $numbers) Write-Host (("{0,-13} {1,4} " -f $name, $at) + ((0..($numbers.Count - 1) | ForEach-Object { "{0,9}" -f $numbers[$_].ToString($(if ($_ -ge 13) { "0.0000" } elseif ($_ -eq 5 -or $_ -eq 6) { "0.0000" } else { "0.00" }), $plain) }) -join " ")) }
    & $write "none" "" $one
    $wrong = @(Find-Wrong $promises["none 1"] $one $one)
    Show-Line ($wrong.Count -eq 0) ("with every control at 1" + $(if ($wrong.Count) { ": " + ($wrong -join "; ") } else { ": as the menu's help says" }))
    foreach ($name in $names) {
        if ($Only -and ($Only -split ",") -notcontains $name) { continue }
        $falls = @{}; $dust = @{}
        foreach ($at in ($Values -split "," | ForEach-Object { [single]::Parse($_, $plain) })) {
            $text = $at.ToString("0.#", $plain)
            $got = Get-Run $name $at "$name $text"
            if ($got -eq $null) { continue }
            & $write $name $text $got
            $falls[$text] = $got[13]; $dust[$text] = $got[14]
            $promise = $promises["$name $text"]
            if (-not $promise) { continue }
            $wrong = @(Find-Wrong $promise $got $one)
            Show-Line ($wrong.Count -eq 0) ("$name at $text" + $(if ($wrong.Count) { ": " + ($wrong -join "; ") } else { ": as the menu's help says ($promise)" }))
        }
        if ($name -eq "Rain" -and $falls.ContainsKey("0") -and $falls.ContainsKey("2")) {
            Show-Line ($falls["0"] -eq 0 -and $falls["2"] -gt 1.3 * $one[13]) ("Rain: what falls is " + $falls["0"].ToString("0.0000", $plain) + " at 0, " + $one[13].ToString("0.0000", $plain) + " at 1 and " + $falls["2"].ToString("0.0000", $plain) + " at 2 (a mean over the planet, 1 = as hard as it can)")
        }
        if ($name -eq "Rain" -and -not $From) { Show-Lines ([string]$map.GetMethod("ControlsCells", $all).Invoke($null, @([int]150))) }
        if ($name -eq "Dust" -and $dust.ContainsKey("0") -and $dust.ContainsKey("2")) {
            Show-Line ($dust["0"] -eq 0 -and $dust["2"] -gt 1.3 * $one[14] -and $one[14] -gt 0) ("Dust: lifted is " + $dust["0"].ToString("0.0000", $plain) + " at 0, " + $one[14].ToString("0.0000", $plain) + " at 1 and " + $dust["2"].ToString("0.0000", $plain) + " at 2 (a mean over the planet, in hundredths of the thickest)")
        }
    }
}

if ($parts -contains "2") {
    Write-Host "a control moved and put back:"
    Show-Lines ([string]$map.GetMethod("ControlsTrace", $all).Invoke($null, @([int]300, [int]200, [int]1000, [string]$Only, $Threads)))
}

if ($parts -contains "4") {
    Write-Host "a control moved at time speed 1:"
    Show-Lines ([string]$map.GetMethod("ControlsAtOnce", $all).Invoke($null, @([string]$Only, [single]2, [single]$AtSpeed)))
}

if ($parts -contains "3") {
    Write-Host "with the controls off 1:"
    Show-Lines ([string]$map.GetMethod("ControlsSound", $all).Invoke($null, @([int]250)))
}

Write-Host ("(" + ((Get-Date) - $began).TotalMinutes.ToString("0.0", $plain) + " minutes)")
if ($script:faults -eq 0) { Write-Host "CONTROLS CHECK PASSED" } else { Write-Host "CONTROLS CHECK FAILED ($($script:faults) faults)"; exit 1 }
