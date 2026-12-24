# Offline check of everything on the processor that goes by the new clouds (CloudAsk.cs, CloudFalls.cs, CloudShowers.cs, and
# the lightning, the gusts and the ground record that ask them). Run after building; the game is not needed.
#
#   pacing    a deferred context, complete vs split maps, camera motion, fallback and debug transitions
#   forecast  a heavy frame is announced to the light from all round when, and only when, domes of a fine square are drawn in it
#   maps      how the drawing of the cloud maps is shared out over the frames, for a minute at several frame rates and time speeds, before 23 December 2026 and now (nothing is drawn)
#   rims      the maps with the domes' wide rim out of a coarse drawing against the same drawn whole, spot by spot; give the settings to try (-SettingsFile), with the built-in ones there is one rim only
#   resize    over a small planet: all squares change their size at once, the innermost drawn a frame ahead
#   shown     what every reader of the weather gets at one spot, frame by frame, at several frame rates and time speeds, with a hitch, a stall and a jump of the camera: no step, nothing past the truth
#             (and that no source reads round the door: AsShown.cs)
#   card      the processor finds the same rain as the shaders draw, at 200 places in each of six made-up weathers, out of the
#             cloud and near the ground; and the showers stand where they are drawn
#   map       the showers of the whole planet come to what the day count reckons of them, in three weathers
#   ground    what lies on the ground is the same to the byte wherever the camera is, and wet where the showers are
#   flashes   how often it flashes in nine kinds of weather at time speed 1 and 120
#   often     and how often at places taken anywhere under the model's own weather
#   order     what comes first at a place in a storm's way: the gusts, the rain, the flashes overhead, the still air behind
#   mixed     nothing of the new weather while the old one runs, nothing without air, no storm that is not there
#   gusts     local wind, camera motion, weather time, grass coordinates, snow slopes and visual rain controls
#   heard     how large the drops are and how loud the rain sounds under drizzle, steady rain and showers
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\falls-check.ps1 [-Parts card,map,...] [-SettingsFile <file>] [-Hardware]
#         card, pacing, forecast, rims and resize draw: on the graphics card inside a turn on it (tools\on-card.ps1) or with -Hardware, otherwise in software, as with -Software.
# The last line is FALLS CHECK PASSED or FALLS CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Parts = "map,ground,flashes,often,order,mixed,heard,card,gusts",
    [string]$SettingsFile = "",     # the settings to run with (a copy of settings.txt); the built-in ones if not given. It is only read.
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); if ($Parts -match "card|pacing|forecast|rims|resize") { $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters }     # (the other parts draw nothing)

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
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "0Harmony", "VRage.Math", "VRage.Library", "VRage") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$type = $plugin.GetType("WeatherSurfaces.FallsCheck")
if ($type -eq $null) { Write-Output "FALLS CHECK FAILED: this build has no FallsCheck."; exit 1 }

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

$plugin.GetType("WeatherSurfaces.Sky").GetField("TestHardware", $all).SetValue($null, [single]$(if ($Hardware) { 1 } else { 0 }))
$said = [string]$type.GetMethod("Run", $all).Invoke($null, @([string]$Parts))
$lines = @($said -split "`n" | Where-Object { $_ })
$lines | ForEach-Object { Write-Output $_ }
if ($Parts -match "shown") {
    # Whoever draws reads the weather at the frame's moment, and what was told last on its way to the next: never the model's newest step, the newest answer, or a time of his own (AsShown.cs).
    $round = [ordered]@{
        "HereWind"                    = "^(WeatherMap|WeatherState)\."
        "\bNewestHere\b|\b_newHere\b" = "^(SkyNew|WeatherState)\."
        "Conditions\.Take\(\s*[^)\s]" = "^(Conditions|CloudCells|WeatherMap)\."          # (the cells are made ahead of the clock, and the model keeps its own)
        "Conditions\.Stands\("        = "^(Conditions|WeatherMap)\."
    }
    $scanned = @(Get-ChildItem (Join-Path $PSScriptRoot "..") -Filter *.cs -File | Where-Object { $_.Name -notmatch "Check|Test|^AsShown|^NoAir" })
    $found = @(foreach ($what in $round.Keys) {
        $scanned | Where-Object { $_.Name -notmatch $round[$what] } | Select-String -Pattern $what | Where-Object { $_.Line -notmatch "^\s*//" } | ForEach-Object { "$($_.Filename):$($_.LineNumber) $($_.Line.Trim())" }
    })
    $lines += if ($found.Count -or $scanned.Count -lt 50) { @("  FAULT  read round the door (AsShown.cs), in $($scanned.Count) sources:") + $found } else { "  ok     none of $($scanned.Count) sources reads the weather round the door" }
    $lines[-(1 + $found.Count)..-1] | ForEach-Object { Write-Output $_ }
}
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
if ($faults -gt 0 -or $lines.Count -eq 0) { Write-Output "FALLS CHECK FAILED: $faults"; exit 1 }
Write-Output "FALLS CHECK PASSED"
exit 0
