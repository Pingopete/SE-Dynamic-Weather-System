# What stands still in the sky, and what holds it there: the weather of the EarthLike planet for a week or so with the ground or the sun turned round, the model's own maps written out (StillCheck.cs). Test code.
#   still-check.ps1 -Out <folder> -Runs "plain; ground: ground=128; sun: sun=1800; seed6: seed=6; mine: set=<a settings file>, AirRules.SheetFrom=0.7"
# ground: columns of the map (512 go round); sun: seconds of a day of 7,200; even=1: flat ground, the same everywhere; days, every (minutes), seed. Names of settings as in settings.txt, or AirRules.<number of the model>.
# In each run's folder: ground.f32, mean.f32, hours.f32, low.u8, names.txt, beside.txt. The pictures and the numbers from them: still_look.py (needs Pillow).
param([string]$Out, [string]$Runs = "plain", [double]$Days = 7, [int]$Atonce = 4, [string]$One = "", [string]$Asked = "",
    [string]$Ground = (Join-Path $PSScriptRoot "..\..\scratch\model\ground\EarthLike.ground"), [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"), [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64")
$ErrorActionPreference = "Stop"
$inv = [Globalization.CultureInfo]::InvariantCulture
if ($One) {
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
    $plugin.GetType("WeatherSurfaces.Sky").GetField("TestGround", $any).SetValue($null, (Resolve-Path $Ground).Path)
    $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $any)
    $words = @("into=$One")
    $apply.Invoke($null, @("newWeatherTrial", "1")) | Out-Null      # (newWeatherTrial=0 among the names: the weather from before it)
    foreach ($pair in ($Asked -split "," | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
        $k, $v = $pair -split "\s*=\s*", 2
        if ($k -eq "set") { foreach ($line in Get-Content $v) { $at = $line.IndexOf("="); if ($at -gt 0 -and -not $line.StartsWith("#")) { $apply.Invoke($null, @($line.Substring(0, $at).Trim(), $line.Substring($at + 1).Trim())) | Out-Null } } }
        elseif ($k -like "AirRules.*") { $f = $plugin.GetType("WeatherSurfaces.AirRules").GetField($k.Substring(9), $any); if (-not $f) { throw "there is nothing called $k" }; $f.SetValue($null, [single]::Parse($v, $inv)) }
        elseif ($k -cmatch "^(model[A-Z]|newWeatherTrial$)") { $apply.Invoke($null, @($k, $v)) | Out-Null }
        else { $words += "$k=$v" }
    }
    if (-not ($words -match "^days=")) { $words += "days=$($Days.ToString($inv))" }
    Write-Output ([string]$plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("Still", $any).Invoke($null, @([string]($words -join ";"))))
    exit 0
}
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$used = Join-Path $Out ("plugin-" + (Get-Date).ToString("MMdd-HHmmss") + ".dll")
Copy-Item $PluginDll $used
$queue = New-Object Collections.Generic.Queue[string] (, [string[]]@($Runs -split ";" | ForEach-Object { $_.Trim() } | Where-Object { $_ }))
$going = @{}
while ($queue.Count -or $going.Count) {
    while ($queue.Count -and $going.Count -lt $Atonce) {
        $name, $what = $queue.Dequeue() -split ":", 2
        $into = Join-Path $Out $name.Trim()
        New-Item -ItemType Directory -Force $into | Out-Null
        $p = Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -One `"$into`" -Asked `"$("$what".Trim())`" -Days $($Days.ToString($inv)) -Ground `"$Ground`" -PluginDll `"$used`" -GameBin `"$GameBin`"" -WindowStyle Hidden -PassThru -RedirectStandardOutput "$into\log.txt" -RedirectStandardError "$into\errors.txt"
        [void]$p.Handle; $going[$into] = @{ P = $p; At = Get-Date }
    }
    Start-Sleep -Milliseconds 500
    foreach ($into in @($going.Keys)) {
        $p = $going[$into].P; $minutes = ((Get-Date) - $going[$into].At).TotalMinutes
        if (-not $p.HasExited -and $minutes -gt 40) { $p.Kill() }
        if (-not $p.HasExited) { continue }
        $going.Remove($into)
        Write-Output ("{0}: {1} ({2:0.0} minutes) {3}" -f (Split-Path $into -Leaf), ((Get-Content "$into\log.txt") -join " "), $minutes, ((Get-Content "$into\errors.txt" | Select-Object -First 4) -join " "))
    }
}
