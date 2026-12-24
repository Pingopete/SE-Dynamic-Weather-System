# How the clouds in the sky move and change at the ordinary speed of the clock, against the wind that carries them (MotionCheck.cs). CPU only, no game. For each size of cell: middling, 1 in 20, 1 in 100, the most.
#   motion-check.ps1 -PluginDll <dll> [-Asked "wxCellLife=3.09, AirRules.CellsHome=0"] [-Seeds a,b] [-Minutes 30]
param([string]$Asked = "", [string[]]$Seeds = @("5638544561464412840", "1111111111111111", "987654321987654321", "4242424242424242424"), [double]$Minutes = 30,
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"), [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64")
$ErrorActionPreference = "Stop"
$inv = [Globalization.CultureInfo]::InvariantCulture
    (Get-Process -Id $PID).PriorityClass = "Idle"
    Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsTestResolver {
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        lock (Cache) { if (Cache.TryGetValue(name, out a)) return a; Cache[name] = null; string p = Path.Combine(Bin, name + ".dll"); if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; } return a; } }; }
}
"@
    [WsTestResolver]::Bin = $GameBin; [WsTestResolver]::Install()
    foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") { [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null }
    $plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($PluginDll))
    $any = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
    $plugin.GetType("WeatherSurfaces.Sky").GetField("TestRadius", $any).SetValue($null, [single]60000)
    $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $any)
    foreach ($pair in ($Asked -split "," | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
        $k, $v = $pair -split "\s*=\s*", 2
        if ($k -like "AirRules.*") { $f = $plugin.GetType("WeatherSurfaces.AirRules").GetField($k.Substring(9), $any); if (-not $f) { throw "there is nothing called $k" }; $f.SetValue($null, [single]::Parse($v, $inv)) }
        else { $apply.Invoke($null, @($k, $v)) | Out-Null }
    }
    foreach ($seed in $Seeds) {
        Write-Output "weather $seed $Asked"
        Write-Output ([string]$plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("Motion", $any).Invoke($null, @([string]"seed=$seed;minutes=$($Minutes.ToString($inv))")))
    }
