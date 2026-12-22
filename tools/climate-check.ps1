# Counts what kinds of days the weather gives (ClimateCheck.cs), without the game and without drawing the weather: the
# weather model is run on for so many of a planet's days, as fast as it will go, and at some five thousand places spread
# evenly over the planet every hour and every day is sorted into one of twelve kinds: clear, scattered cloud, broken
# cloud, overcast but dry, fog, drizzle, steady rain, showers, sparse thunder, frequent thunder, snow, dust. Run after building.
#
# It prints the limits it sorts by (WeatherKinds.cs has them in one table), and then for each kind of climate on the planet
# (temperate, equatorial, subtropical, desert, polar or ice, high mountain, thin air; ClimateKinds.cs)
#   what share of all hours and of all days was what, against what would be right for such country on the Earth,
#   how long fair, dry and wet spells and thunder last, and how often it begins to fall,
#   how the wind, the cloud and the warmth are spread,
# and for the planet how many lows and highs there are, how wide, how strong and how long they live.
# Beside that it writes climate<Tag>-mix.png (counted against wanted), climate<Tag>-maps.png (flat maps) and climate<Tag>.tsv.
#
# What is wanted is a yardstick and no setting: no rule of the weather may read it. A figure outside it shows which rule to look at.
#
#   -Model    which weather model is counted: new (the weather system's, by the long steps it takes when its clock runs fast; new-short: by its ordinary ones)
#   -Ground   mixed (a made-up planet with wet and dry country, the standard), desert (sand all over), ice (ice all over), or a
#             file with the ground of a real planet as it was surveyed (tools\survey-list.ps1 -Save <folder> writes one for each)
#   -Days     how many of the planet's days; -Seed: what chance begins from
#   -Radius   metres (a real planet's ground is laid on that size, its hills so many times as high); -Mountains: how high those of the made-up planet rise, metres (0.117 of the radius if not given, 15 km at the most)
#   -DayHours how long the planet's day is; 0: the sun stands still (then an hour is 5 minutes, as on a planet with a day of two hours)
#   -Air      how thick the air is at the ground, next to the stock planet's; -Gravity: in g
#   -Speed    how fast the weather's clock runs next to the world's (the setting's value if not given)
#   -Against  the .tsv of an earlier count: what has moved since is told at the end (by half a point or more, or in or out of what is wanted)
#   -NoPictures  only the figures (the .tsv) are written, and no pictures
#   -Words    only says the made-up scenes in words and tries the sorting. The last line is then WEATHER WORDS PASSED or FAILED.
#
# It runs on several threads but on no graphics card. 100 days of two hours on a planet of 60 km take some two minutes.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\climate-check.ps1 [-Days 100] [-Seed 1] [-Radius 60000] [-DayHours 2] [-Ground mixed] [-SettingsFile <file>] [-Set "ModelWind=1.5"] [-Out docs-storm] [-Tag _b] [-Against docs-storm\climate.tsv] [-NoPictures]
# The last line is CLIMATE COUNTED (with how many of the figures are inside what is wanted) or CLIMATE CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Model = "new",        # which weather model (ClimateCheck.Begin): the weather's own; new-short by its ordinary steps
    [double]$Days = 100,
    [int]$Seed = 1,
    [string]$Ground = "mixed",
    [string]$Radius = "",
    [string]$Mountains = "",
    [string]$DayHours = "",
    [string]$Air = "",
    [string]$Gravity = "",
    [string]$Speed = "",
    [string]$Out = "docs-storm",
    [string]$Tag = "",
    [string]$Set = "",
    [string]$SettingsFile = "",    # the settings to run with (a copy of settings.txt); the built-in ones if not given. It is only read.
    [string]$Against = "",
    [switch]$NoPictures,
    [switch]$Words
)

$ErrorActionPreference = "Stop"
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
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$type = $plugin.GetType("WeatherSurfaces.ClimateCheck")
if ($type -eq $null) { Write-Output "CLIMATE CHECK FAILED: this build has no ClimateCheck."; exit 1 }

if ($SettingsFile) {
    $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
    foreach ($line in Get-Content $SettingsFile) {
        $at = $line.IndexOf("=")
        if ($at -gt 0) { $apply.Invoke($null, @($line.Substring(0, $at).Trim(), $line.Substring($at + 1).Trim())) | Out-Null }
    }
    Write-Output "Settings: $SettingsFile"
} else {
    Write-Output "Settings: the built-in ones"
}
foreach ($pair in ($Set -split "," | Where-Object { $_ })) {
    $name, $value = $pair.Split("=")
    if ($name.StartsWith("AirRules.")) { $plugin.GetType("WeatherSurfaces.AirRules").GetField($name.Substring(9), $all).SetValue($null, [float]$value) }
    elseif ($name.StartsWith("Sky.")) { $plugin.GetType("WeatherSurfaces.Sky").GetField($name.Substring(4), $all).SetValue($null, [float]$value) }
    else { $plugin.GetType("WeatherSurfaces.WeatherState").GetField($name, $all).SetValue($null, [float]$value) }
}

$asked = @("model=$Model", ("days=" + $Days.ToString([Globalization.CultureInfo]::InvariantCulture)), "seed=$Seed", "radius=$Radius", "mountains=$Mountains", "dayhours=$DayHours", "air=$Air", "gravity=$Gravity", "speed=$Speed")
if ($Ground -notin "mixed", "desert", "ice") {
    $Ground = (Resolve-Path $Ground).Path
    # How low and how high a planet's ground can be, its gravity, its air and its class of temperature go by its definition, which a survey does not hold: the game's own are read here.
    $hills = @()
    foreach ($file in Get-ChildItem (Join-Path $GameBin "..\Content\Data") -Filter "*Planet*Definitions*.sbc" | Where-Object { $_.Name -notlike "*ModExamples*" }) {
        $text = [IO.File]::ReadAllText($file.FullName)
        foreach ($one in [regex]::Split($text, '(?=<SubtypeId>)')) {
            $named = [regex]::Match($one, '^<SubtypeId>([^<]+)</SubtypeId>'); $range = [regex]::Match($one, '<HillParams\s+Min\s*=\s*"([^"]+)"\s+Max\s*=\s*"([^"]+)"')
            if (-not $named.Success -or -not $range.Success) { continue }
            $pull = [regex]::Match($one, '<SurfaceGravity>([^<]+)<'); $thick = [regex]::Match($one, '<Density>([^<]+)<'); $warmth = [regex]::Match($one, '<DefaultSurfaceTemperature>([^<]+)<')
            $hills += ($named.Groups[1].Value, $range.Groups[1].Value, $range.Groups[2].Value, $(if ($pull.Success) { $pull.Groups[1].Value } else { "1" }), $(if ($thick.Success) { $thick.Groups[1].Value } else { "1" }), $(if ($warmth.Success) { $warmth.Groups[1].Value } else { "Cozy" })) -join ":"
        }
    }
    $asked += "hills=" + ($hills -join "|")
}
$asked += "ground=$Ground"
if ($NoPictures) { $asked += "pictures=no" }

$folder = ""
if (-not $Words) {
    New-Item -ItemType Directory -Force $Out | Out-Null
    $folder = (Resolve-Path $Out).Path
}
$said = [string]$type.GetMethod("Run", $all).Invoke($null, @([string]($asked -join "`n"), [string]$folder, [string]$Tag, [bool]$Words))
$lines = @($said -split "`n")
$lines | ForEach-Object { Write-Output $_ }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
if ($Words) {
    $passes = @($lines | Where-Object { $_ -match "^\s*ok" }).Count
    # (Some thirty things are looked at. Fewer lines than that means the check stopped part of the way.)
    if ($faults -eq 0 -and $passes -ge 30) { Write-Output "WEATHER WORDS PASSED ($passes things looked at)" } else { Write-Output "WEATHER WORDS FAILED ($faults faults, $passes passed)"; exit 1 }
    exit 0
}
if ($Against -and $folder) {
    $was = @{}
    Import-Csv -Delimiter "`t" $Against | ForEach-Object { $was["$($_.climate), $($_.of), $($_.what)"] = $_ }
    $number = { param($text) [double]::Parse($text, [Globalization.CultureInfo]::InvariantCulture) }
    Write-Output "What has moved since $(Split-Path $Against -Leaf):"
    foreach ($now in Import-Csv -Delimiter "`t" (Join-Path $folder "climate$Tag.tsv") | Where-Object { $_.holds }) {
        $name = "$($now.climate), $($now.of), $($now.what)"; $then = $was[$name]
        if ($then -eq $null) { Write-Output "  $name`: new, $($now.counted)"; continue }
        $a = & $number $then.counted; $b = & $number $now.counted
        if ([Math]::Abs($b - $a) -ge 0.5 -or $then.holds -ne $now.holds) {
            $says = if ($now.holds -eq "yes") { if ($then.holds -eq "yes") { "" } else { "now inside" } } else { "$($now.holds) than the $($now.least) to $($now.most) wanted" }
            Write-Output ("  {0,-48} {1,7:0.00} -> {2,7:0.00}  {3}" -f $name, $a, $b, $says)
        }
    }
}
$inside = @($lines | Where-Object { $_ -match "^INSIDE WHAT IS WANTED" })
if ($faults -eq 0 -and $inside.Count -eq 1) { Write-Output ("CLIMATE COUNTED: " + $inside[0].Substring(23)) } else { Write-Output "CLIMATE CHECK FAILED ($faults faults)"; exit 1 }
