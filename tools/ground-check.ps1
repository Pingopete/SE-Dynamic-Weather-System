# Offline check and pictures of the ground record (GroundRecord.cs): what lies on the ground of the whole planet, which the
# terrain is drawn from and anything else that asks reads. Run after building; the game is not needed.
#
#   One place      snow builds, melts by how warm it is, rain soaks and washes, wet dries, dust settles and blows off
#   By hand        weather set by hand wets the ground round the camera with the weather model off
#   Reading        what is read between the cells is right everywhere, over the poles and the date line too
#   Weather        half a day of today's weather model on its made-up planet: what lies where is sensible, the same twice over, the
#                  same when made into bytes and back, and it dries and keeps as it should over a time away. How long a pass takes.
#   Rain           the ground is told what is drawn coming down on it
#   Finer squares  the small cells round the camera: they come and go with it and change nothing by that; a shower leaves a sharp track
#                  in them, and as much on the planet's cells as it would with nobody there; nothing steps where one level goes over into another
#   The shader     the real overlay (Shaders\Overlay.hlsli) finds at each place what the processor does, on planets of 10 to 1,000 km
#
# With -Out, pictures: ground-map.png and ground-map-falling.png, the planet laid out flat; ground-planets.png, whole planets
# of three sizes with the real overlay on their ground; ground-views.png, the ground fault views (/ws ground 1 to 5); ground-near.png, the
# finer squares under a made-up snow shower.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\ground-check.ps1 [-New] [-Drawn | -Sums] [-Out folder] [-Hardware] [-SettingsFile <file>]
#         There is one weather: the check always runs it (-New is still taken, and does nothing more).
# The last line is GROUND CHECK PASSED or GROUND CHECK FAILED.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Out = "",
    [string]$SettingsFile = "",    # the settings to run with (a copy of settings.txt); the built-in ones if not given. It is only read.
    [switch]$New,                  # (taken for old command lines: the weather's own model is always the one that runs)
    [switch]$Drawn,                # only what is drawn (the shader and the pictures): for -Hardware, so that the card is not held for the rest
    [switch]$Sums,                 # everything but what is drawn: the other half of -Drawn, for the processor alone
    [switch]$Hardware, [switch]$Software,             # the graphics card itself; without it the processor stands in for one
    [string]$Only = ""             # only these parts, by name, with commas between (Rule, ByHand, Reading, Weather, Falls, NearFalls, Nearby, Kept, NoNumbers, ModelOff, Card); the check then cannot pass as a whole
)
if ($Sums) { $Only = "Rule,ByHand,Reading,Weather,Falls,NearFalls,Nearby,Kept,NoNumbers,ModelOff"; $Drawn = $false }
if (-not $Only -or $Only -match "Card") { . (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters }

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
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "0Harmony", "VRage.Math", "VRage.Library", "VRage", "VRage.Render", "VRage.Render11") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$type = $plugin.GetType("WeatherSurfaces.GroundCheck")
if ($type -eq $null) { Write-Output "GROUND CHECK FAILED: this build has no GroundCheck."; exit 1 }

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

$type.GetField("OnlyDrawn", $all).SetValue($null, [bool]$Drawn)
$type.GetField("Only", $all).SetValue($null, [string]$Only)

$folder = ""
if ($Out) {
    New-Item -ItemType Directory -Force $Out | Out-Null
    $folder = (Resolve-Path $Out).Path
}
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$stub = [IO.File]::ReadAllText((Join-Path $root "Shaders\OverlayStub.hlsl"))
$overlay = [IO.File]::ReadAllText((Join-Path $root "Shaders\Overlay.hlsli"))
$said = [string]$type.GetMethod("Run", $all).Invoke($null, @([string]$stub, [string]$overlay, [string]$folder, [bool]$Hardware))
$lines = @($said -split "`n" | Where-Object { $_ })
$lines | ForEach-Object { Write-Output $_ }
$faults = @($lines | Where-Object { $_ -match "^\s*FAULT" }).Count
$passes = @($lines | Where-Object { $_ -match "^\s*ok" }).Count
# (Fifty things are looked at, and four where only the drawn is. Fewer lines than that means the check stopped part of the way.)
$least = if ($Drawn) { 4 } elseif ($Sums) { 46 } elseif ($Only) { 1 } else { 50 }
if ($faults -eq 0 -and $passes -ge $least) { Write-Output "GROUND CHECK PASSED ($passes things looked at)" } else { Write-Output "GROUND CHECK FAILED ($faults faults, $passes passed)"; exit 1 }
