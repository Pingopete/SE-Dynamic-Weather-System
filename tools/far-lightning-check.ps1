# Distant lightning outside the game (FarLightningCheck.cs): the storms in view from a place and what the search for them costs, pictures of several moments, and what the flashes cost on the card.
#   far-lightning-check.ps1 -Asked "state=...;from=1.5;path=...;moments=none,0.1,0.2" [-Settings file] [-Look "name=value,name=value"] [-Set "TestBig=6,..."] [-Warp]
# Several with | between them are done one after another by the one process. On the real card it is started through card.ps1 (one job at a time, never while the game runs); with -Warp, or without a path, it needs no card.
param(
    [Parameter(Mandatory = $true)][string]$Asked,
    [string]$Settings = "",
    [string]$Look = "",
    [string]$Set = "",
    [int]$Rounds = 24,
    [switch]$Warp,
    [string]$PluginDll = "",
    [string]$Ground = "",
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64"
)
$ErrorActionPreference = "Stop"
$inv = [Globalization.CultureInfo]::InvariantCulture
if (-not $PluginDll) { $PluginDll = Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll" }
if (-not $Ground) { $Ground = Join-Path $PSScriptRoot "..\..\scratch\model\ground\EarthLike.ground" }
(Get-Process -Id $PID).PriorityClass = "BelowNormal"
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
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
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") { [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null }
Add-Type -AssemblyName System.Drawing
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$sky = $plugin.GetType("WeatherSurfaces.Sky")
$sky.GetField("TestGround", $all).SetValue($null, (Resolve-Path $Ground).Path)
$plugin.GetType("WeatherSurfaces.ShaderBin").GetField("_folder", $all).SetValue($null, [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot "..\obj\test-shaders")).FullName)
$apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
if ($Settings) {
    foreach ($line in Get-Content $Settings) {
        $at = $line.IndexOf("=")
        if ($at -gt 0 -and -not $line.StartsWith("#")) { $apply.Invoke($null, @($line.Substring(0, $at).Trim(), $line.Substring($at + 1).Trim())) | Out-Null }
    }
}
foreach ($pair in @("thunderVolume=0", "cloudFrames=1") + @($Look -split "," | Where-Object { $_ })) { $n, $v = $pair.Trim().Split("="); $apply.Invoke($null, @($n, $v)) | Out-Null }
foreach ($pair in @("TestTrue=1", "TestScreen=1", "TestBig=4", "TestHardware=$(if ($Warp) { 0 } else { 1 })") + @($Set -split "," | Where-Object { $_ })) {
    $n, $v = $pair.Trim().Split("="); $f = $sky.GetField($n, $all)
    if (-not $f) { throw "there is nothing called Sky.$n" }
    $f.SetValue($null, [Convert]::ChangeType($v, $f.FieldType, $inv))
}
$plugin.GetType("WeatherSurfaces.Tour").GetField("Rounds", $all).SetValue($null, [int]$Rounds)
$do = $plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("FarLightning", $all)
foreach ($one in $Asked -split "\|") {
    $began = Get-Date
    Write-Output "== $($one.Trim())"
    try { Write-Output ([string]$do.Invoke($null, @([string]$one.Trim()))) } catch { Write-Output "FAILED: $($_.Exception.InnerException)" }
    Write-Output ("   ({0:0} s)" -f ((Get-Date) - $began).TotalSeconds)
}
exit 0
