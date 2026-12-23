# Offline check that the whole of a planet's weather is in its one state object (WeatherMap.cs), and that the state
# comes through being copied out to plain bytes and put back. Run after building; the game is not needed, nothing is
# drawn and no shader is compiled.
#
# The model is run on its made-up planet for -First steps, its state is copied out to bytes (WeatherMap.Pack: the form
# it crosses a hot reload in, and what the world's save is to be made of later), a new object is made from the bytes
# (WeatherMap.Unpack), and that is run -Then steps more. What comes of it must be the same, bit for bit, as the same
# weather run First + Then steps without a break: every kept field, the pressure systems, the clock, the chance, and
# the map as the drawing would be given it. If anything the weather depends on were kept outside the state, the two
# would differ.
#
# The check is then checked: the same is done again with one thing spoiled in the copy each time (the chance, the
# clock, a pressure system, the ground's heat, one cell's humidity), and each must show as a
# difference. Last, bytes of another layout and bytes cut short must be refused.
#
# The weather is the new one (always, now; -New is still taken): the same for it (WeatherMap.New.cs; AirModel*.cs), by WeatherMap.StateCheckNew, and some things only it
# has: that it comes out the same on one thread and on four, when it is copied out part of the way to a finer reading of
# the ground or in the middle of its quick start, and pressed as the weather of a planet that has been left is; that a
# state of the old weather system is refused; and that a finer reading of the ground makes nothing jump as it is taken up.
# And then the weather is run on its own thread, as in the game (WeatherMap.SwitchCheck): begun, stepped by the clock, an
# error in the model, and a planet left and come back to. (How the new weather keeps time is tools\pace-check.ps1's to look at.)
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\state-check.ps1 [-New] [-First 400 (401 with -New)] [-Then 400] [-SettingsFile <file>]
#         -Ground <file.ground>: with -New, on a real planet's ground (tools\survey-list.ps1 -Save) in place of the made-up planet's.
# The last line is STATE CHECK PASSED or STATE CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [int]$First = 400,
    [int]$Then = 400,
    [switch]$New,
    [switch]$Threads,              # with -New: only the last part, the weather on its own thread
    [string]$Ground = "",
    [string]$SettingsFile = ""     # the settings to run with (a copy of settings.txt); the built-in ones if not given. It is only read.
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
[Reflection.Assembly]::LoadFrom((Join-Path $GameBin "VRage.Math.dll")) | Out-Null
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$map = $plugin.GetType("WeatherSurfaces.WeatherMap")
$check = if ($map -ne $null) { $map.GetMethod("StateCheck", $all) } else { $null }
if ($check -eq $null) { Write-Output "STATE CHECK FAILED: this build has no WeatherMap.StateCheck."; exit 1 }

if ($SettingsFile) {
    $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
    foreach ($line in Get-Content $SettingsFile) {
        $at = $line.IndexOf("=")
        if ($line -cmatch "^AirRules\.(\w+)=(.*)$") { $plugin.GetType("WeatherSurfaces.AirRules").GetField($Matches[1], $all).SetValue($null, [single]::Parse($Matches[2], [Globalization.CultureInfo]::InvariantCulture)); continue }      # (a trial's number)
        if ($at -gt 0) { $apply.Invoke($null, @($line.Substring(0, $at).Trim(), $line.Substring($at + 1).Trim())) | Out-Null }
    }
    Write-Output "Settings: $SettingsFile"
} else {
    Write-Output "Settings: the built-in ones"
}

# (There is one weather: the new one is always the one checked. -New is still taken, and does nothing more.)
$New = $true
$wanted = 13
if ($New) {
    $sky = $plugin.GetType("WeatherSurfaces.Sky")
    if ($Ground) { $sky.GetField("TestGround", $all).SetValue($null, (Resolve-Path $Ground).Path) }
    # (The new weather keeps its carried fields every second step. Copied out just after that it has nothing put in since, and the check could not see that forgotten: so one step more, if it is not told how many.)
    if (-not $PSBoundParameters.ContainsKey("First")) { $First++ }
    # Includes the ground humidity, valley mist and dust checks.
    $wanted = 46
    Write-Output "The NEW weather."
}

Write-Output "The made-up planet's weather, $First steps, copied out and put back, then $Then steps more:"
if ($Threads) { $wanted = 13; $said = "" } else { $said = [string]$check.Invoke($null, @([int]$First, [int]$Then)) }
if ($New) { $said += "The weather run on its own thread, stopped by an error and begun again, and a planet left and come back to:`n" + [string]$map.GetMethod("SwitchCheck", $all).Invoke($null, @()) }
$lines = @($said -split "`n" | Where-Object { $_ })
$lines | ForEach-Object { Write-Output $_ }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
$passes = @($lines | Where-Object { $_ -match "^\s*ok" }).Count
# Reject a run that stopped before all expected checks reported.
if ($faults -eq 0 -and $passes -ge $wanted) { Write-Output "STATE CHECK PASSED" } else { Write-Output "STATE CHECK FAILED ($faults faults, $passes of $wanted passed)"; exit 1 }
