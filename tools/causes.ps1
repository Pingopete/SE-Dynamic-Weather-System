# Runs of the weather model alone (Causes.cs), with counters and trial numbers: docs-research/refactor/globe/causes. Three at a time at the most, lowest priority. Test code.
#   causes.ps1 -Out <folder> -File runs.txt [-Days 21] [-Atonce 3]       a line a run:  name | asked (name=value;...) | settings (AirRules.X=1, wind=2 ...)
param([string]$Out, [string]$File = "", [double]$Days = 21, [int]$Atonce = 3, [string]$One = "", [string]$Dll = "", [string]$Asked = "", [string]$Set = "")
$ErrorActionPreference = "Stop"
$inv = [Globalization.CultureInfo]::InvariantCulture
$night = Join-Path $PSScriptRoot "..\.."
$ground = (Resolve-Path (Join-Path $night "scratch\model\ground\EarthLike.ground")).Path
$bin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64"
if ($One) {
    (Get-Process -Id $PID).PriorityClass = "BelowNormal"
    Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsTestResolver { public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => { string name = new AssemblyName(e.Name).Name; Assembly a; lock (Cache) { if (Cache.TryGetValue(name, out a)) return a; Cache[name] = null; string p = Path.Combine(Bin, name + ".dll"); if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; } return a; } }; } }
"@
    [WsTestResolver]::Bin = $bin; [WsTestResolver]::Install()
    foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") { [Reflection.Assembly]::LoadFrom((Join-Path $bin "$name.dll")) | Out-Null }
    $plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Dll)); $all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
    $plugin.GetType("WeatherSurfaces.Sky").GetField("TestGround", $all).SetValue($null, $ground)
    $plugin.GetType("WeatherSurfaces.ShaderBin").GetField("_folder", $all).SetValue($null, (Resolve-Path (Join-Path $PSScriptRoot "..\obj\test-shaders")).Path)
    $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
    $apply.Invoke($null, @("newWeatherTrial", "1")) | Out-Null      # (newWeatherTrial=0 among the settings: the weather from before it)
    foreach ($pair in ($Set -split "," | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
        $n, $v = $pair -split "\s*=\s*"
        if ($n -like "AirRules.*") { $f = $plugin.GetType("WeatherSurfaces.AirRules").GetField($n.Substring(9), $all); if (-not $f) { throw "no $n" }; $f.SetValue($null, [single]::Parse($v, $inv)) }
        else { $apply.Invoke($null, @([string]$n, [string]$v)) | Out-Null }
    }
    Write-Output ([string]$plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("Causes", $all).Invoke($null, @([string]"into=$One;days=$($Days.ToString($inv));$Asked")))
    exit 0
}
New-Item -ItemType Directory -Force $Out | Out-Null; $Out = (Resolve-Path $Out).Path
$used = Join-Path $Out ("plugin-" + (Get-Date).ToString("MMdd-HHmmss") + ".dll"); Copy-Item (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll") $used
$queue = New-Object Collections.Generic.Queue[string]; foreach ($l in Get-Content $File) { $l = ($l -replace "#.*$", "").Trim(); if ($l) { $queue.Enqueue($l) } }
$going = @{}
while ($queue.Count -or $going.Count) {
    while ($queue.Count -and $going.Count -lt $Atonce) {
        $n, $a, $s = $queue.Dequeue() -split "\|" | ForEach-Object { $_.Trim() }
        $into = Join-Path $Out $n; if (Test-Path (Join-Path $into "say.txt")) { continue }
        New-Item -ItemType Directory -Force $into | Out-Null; Set-Content (Join-Path $into "run.txt") "$n | $a | $s | $(Split-Path $used -Leaf)"
        $p = Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -One `"$into`" -Dll `"$used`" -Days $($Days.ToString($inv)) -Asked `"$a`" -Set `"$s`"" -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $into "log.txt") -RedirectStandardError (Join-Path $into "errors.txt"); [void]$p.Handle; $going[$n] = $p
    }
    Start-Sleep -Milliseconds 700
    foreach ($n in @($going.Keys)) { if ($going[$n].HasExited) { $into = Join-Path $Out $n; if (Test-Path (Join-Path $into "say.txt")) { Write-Output "$n ok $((Get-Content (Join-Path $into 'say.txt') | Select-Object -Index 1,4) -join ', ')" } else { Write-Output "$n FAILED $((Get-Content (Join-Path $into 'errors.txt') | Select-Object -First 5) -join ' ')" }; $going.Remove($n) } }
}
