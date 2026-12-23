# The books of the weather's water (AirBooks.cs): a run for each line of settings, written to <Out>\<name>\books.bin. Test code. Lines and names as for satellite.ps1.
param([string]$Out, [string]$Runs = "", [string]$File = "", [string]$Seeds = "5", [double]$Days = 21, [int]$Atonce = 3, [switch]$Again, [string]$One = "", [int]$Seed = 5, [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"))
$ErrorActionPreference = "Stop"
$inv = [Globalization.CultureInfo]::InvariantCulture
if ($One) {
    (Get-Process -Id $PID).PriorityClass = "BelowNormal"
    # (the plugin is opened as satellite.ps1 opens it)
    $text = [IO.File]::ReadAllText((Join-Path $PSScriptRoot "satellite.ps1"))
    $a = $text.IndexOf("function Open-Plugin"); $b = $text.IndexOf("# ---- one run")
    $GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64"; $Ground = Join-Path $PSScriptRoot "..\..\scratch\model\ground\EarthLike.ground"
    Invoke-Expression ($text.Substring($a, $b - $a).Replace('$PSScriptRoot', "'$PSScriptRoot'"))
    Open-Plugin
    Use-Settings (Join-Path $One "settings.txt")
    Write-Output ([string]$map.GetMethod("Books", $all).Invoke($null, @([string]"into=$One;days=$($Days.ToString($inv));seed=$Seed")))
    exit 0
}
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$short = @{ new = "newWeatherTrial"; moisture = "modelMoisture"; rain = "modelRain"; wind = "modelWind"; heat = "modelHeat"; high = "modelHigh"; dust = "modelDust"; spin = "modelSpin"; rising = "modelRising"; instability = "modelInstability"; lid = "modelLid"
    lows = "modelLowsLikely"; lowsize = "modelLowsSize"; lowstrength = "modelLowsStrength"; size = "wxCellSize"; life = "wxCellLife"; depth = "weatherDepth" }
$lines = @(); if ($File) { $lines += Get-Content $File }; if ($Runs) { $lines += $Runs -split ";" }
$used = Join-Path $Out ("plugin-" + (Get-Date).ToString("MMdd-HHmmss") + ".dll"); Copy-Item $PluginDll $used
$queue = New-Object Collections.Generic.Queue[object]
foreach ($line in $lines) {
    $line = ($line -replace "#.*$", "").Trim(); if (-not $line) { continue }
    $name, $what = $line -split ":", 2; $name = $name.Trim()
    $set = @("# $line", "newWeatherTrial=1"); foreach ($pair in ("$what" -split "," | ForEach-Object { $_.Trim() } | Where-Object { $_ })) { $k, $v = $pair -split "\s*=\s*"; $key = if ($short.ContainsKey($k)) { $short[$k] } else { $k }; $set += "$key=$v" }
    foreach ($n in ($Seeds -split ",")) {
        $into = Join-Path $Out "$name.s$n"
        if ((Test-Path (Join-Path $into "books.txt")) -and -not $Again) { continue }
        New-Item -ItemType Directory -Force $into | Out-Null
        Remove-Item (Join-Path $into "books.txt") -ErrorAction SilentlyContinue
        [IO.File]::WriteAllLines((Join-Path $into "settings.txt"), [string[]]$set)
        $queue.Enqueue(@($into, $n))
    }
}
$going = @{}
while ($queue.Count -or $going.Count) {
    while ($queue.Count -and $going.Count -lt $Atonce) {
        $into, $n = $queue.Dequeue()
        $going[$into] = Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -One `"$into`" -Days $($Days.ToString($inv)) -Seed $n -PluginDll `"$used`"" -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $into "log.txt") -RedirectStandardError (Join-Path $into "errors.txt")
        [void]$going[$into].Handle
    }
    Start-Sleep -Milliseconds 300
    foreach ($into in @($going.Keys)) { if ($going[$into].HasExited) { $going.Remove($into); Write-Output "$(Split-Path $into -Leaf): $((Get-Content (Join-Path $into 'log.txt')) -join ' ') $((Get-Content (Join-Path $into 'errors.txt') | Select-Object -First 6) -join ' ')" } }
}
