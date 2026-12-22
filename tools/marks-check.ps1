# Holds the thin marks beside the weather sliders' handles (SliderMarks.cs) against the weather model: at a few values of each slider the
# model is run and counted (tools\marks-count.ps1), and the marks must stand where the counted outcomes lie, and the middle outcome where the
# slider says. Run after building; the game is not needed and nothing is drawn. About five minutes on three threads.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\marks-check.ps1 -Ground <EarthLike.ground> [-Hours 60] [-Threads 3]
# The last line is MARKS CHECK PASSED or MARKS CHECK FAILED.
param(
    [string]$PluginDll = "",
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [Parameter(Mandatory = $true)][string]$Ground,
    [double]$Hours = 60,
    [int]$Threads = 3
)

$ErrorActionPreference = "Stop"
# (Not given above: run with powershell -File, the script does not know its own folder yet while it takes its arguments.)
if (-not $PluginDll) { $PluginDll = Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll" }
$plain = [Globalization.CultureInfo]::InvariantCulture
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$table = $plugin.GetType("WeatherSurfaces.SliderMarks")
$at = $table.GetMethod("At", $all)
$curves = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("CurveOf", $all)
$faults = 0
# What is counted for each slider; how far the middle and a mark may be off, as a share (fewer hours than the table was made from scatter more, and the rare outcomes most).
foreach ($one in @(
    @("LowsLikely", "lows at a time", "0.5,1,2", 0.12, 0.25),
    @("LowsSize", "a low's size", "0.5,1,2", 0.25, 0.35),
    @("LowsStrength", "a low's strongest", "0.5,1,2", 0.15, 0.35),
    @("Wind", "wind at a place", "0.5,1,2", 0.05, 0.15))) {
    $said = & (Join-Path $PSScriptRoot "marks-count.ps1") -PluginDll $PluginDll -GameBin $GameBin -Control $one[0] -Values $one[2] -Hours $Hours -Threads $Threads -Ground $Ground
    $rows = @($said | Where-Object { $_ -like "*`t$($one[1])`t*" } | ForEach-Object { , ($_ -split "`t") })
    $unit = [double]::Parse((($rows | Where-Object { $_[1] -eq "1" })[7]), $plain)
    foreach ($row in $rows) {
        # (The tables are of what the model is given, which is what the slider's curve makes of its place.)
        $curve = $curves.Invoke($null, @([string]("Model" + $one[0])))
        $value = [double]$curve.Used([single][double]::Parse($row[1], $plain))
        $want = [object[]]@([single]$value, [single]0, [single]0, [single]0, [single]0)
        [void]$at.Invoke($table.GetField($one[0], $all).GetValue($null), $want)
        $has = 5, 6, 8, 9 | ForEach-Object { [double]::Parse($row[$_], $plain) / $unit }
        $middle = [double]::Parse($row[7], $plain) / $unit
        $off = 0.0
        # (Against the slider's value: a mark near 0 would be out by a large share of itself and by nothing anybody could see.)
        for ($n = 0; $n -lt 4; $n++) { $off = [Math]::Max($off, [Math]::Abs($has[$n] - $want[$n + 1]) / [Math]::Max($want[$n + 1], $value)) }
        $good = [Math]::Abs($middle / $value - 1) -le $one[3] -and $off -le $one[4]
        if (-not $good) { $faults++ }
        Write-Output (("  {0}  {1} at {2}: the middle comes to {3:0.00}; counted {4}, marked {5} (at most {6:0}% off)" -f $(if ($good) { "ok   " } else { "FAULT" }), $one[0], $row[1], $middle,
            (($has | ForEach-Object { $_.ToString("0.00", $plain) }) -join " "), (($want[1..4] | ForEach-Object { ([double]$_).ToString("0.00", $plain) }) -join " "), (100 * $off)))
    }
}
Write-Output $(if ($faults -eq 0) { "MARKS CHECK PASSED" } else { "MARKS CHECK FAILED ($faults faults)" })
exit $(if ($faults -eq 0) { 0 } else { 1 })
