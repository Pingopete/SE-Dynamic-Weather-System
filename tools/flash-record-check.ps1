# Check of "/ws perf flash" (FlashGrid.cs) outside the game, on the processor: the light of a made-up picture, brighter in every other frame, must come back in the recording as it was drawn,
# frame for frame, and tools\flash-report.py must find it and what went back and forth with it. The last line is FLASH RECORD CHECK PASSED or FAILED.
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters
$ErrorActionPreference = 'Stop'
foreach ($name in 'SharpDX','SharpDX.DXGI','SharpDX.Mathematics','SharpDX.D3DCompiler','SharpDX.Direct3D11','VRage.Math','VRage.Library','VRage','VRage.Render') {
    $at = Join-Path $GameBin "$name.dll"; if (Test-Path $at) { [Reflection.Assembly]::LoadFrom($at) | Out-Null }
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]'Public,NonPublic,Static'
$dir = Join-Path $env:TEMP ("ws-flash-check-" + [Guid]::NewGuid().ToString('N'))
$device = New-Object SharpDX.Direct3D11.Device $(if ($Hardware) { [SharpDX.Direct3D.DriverType]::Hardware } else { [SharpDX.Direct3D.DriverType]::Warp })
$bad = 0
try {
    $plugin.GetType('WeatherSurfaces.WeatherState').GetField('PerfAir',$all).SetValue($null,3)      # (the recording is to say how the PERFORMANCE page stood)
    $said = $plugin.GetType('WeatherSurfaces.FlashGrid').GetMethod('Check',$all).Invoke($null,@($device.PSObject.BaseObject,[string]$dir,[int]80))
    Write-Host "  $said"
    if ($said -match 'FAULT') { $bad++ }
    $file = Get-ChildItem -LiteralPath $dir | Select-Object -First 1
    for ($i=0; $i -lt 100; $i++) { if ((Get-Content -LiteralPath $file.FullName -Tail 1) -match 'end\tstop\t') { break }; Start-Sleep -Milliseconds 20 }
    $rows = Import-Csv -Delimiter ([char]9) -LiteralPath $file.FullName
    if (@($rows | Where-Object { $_.kind -eq 'mark' -and $_.name -eq 'PERFORMANCE page: Air and haze every 4th' }).Count -ne 1) { Write-Host '  FAULT  the recording does not say how the PERFORMANCE page stood'; $bad++ } else { Write-Host '  ok     the recording says how the PERFORMANCE page stood' }
    $first = ($rows | Where-Object kind -eq 'shadow_maps' | Select-Object -First 1).frame
    $parts = @($rows | Where-Object kind -eq 'flash'); $whole = @($rows | Where-Object kind -eq 'flash_whole')
    $wrong = 0
    foreach ($p in $parts) {
        $want = if (([long]$p.frame - [long]$first) % 2 -eq 0) { 500 } else { 400 }
        foreach ($c in 'a','b','c','d','e','f') { if ([Math]::Abs([double]$p.$c - $want) -gt 8) { $wrong++ } }
    }
    if ($whole.Count -lt 60 -or $parts.Count -ne 24*$whole.Count) { Write-Host "  FAULT  $($whole.Count) frames, $($parts.Count) rows"; $bad++ } else { Write-Host "  ok     $($whole.Count) of 80 frames came back, each of 144 parts" }
    if ($wrong) { Write-Host "  FAULT  $wrong parts have another light than was drawn"; $bad++ } else { Write-Host "  ok     every part has the light that was drawn in its own frame" }
    $report = @(python -I (Join-Path $PSScriptRoot 'flash-report.py') $file.FullName)
    $report | ForEach-Object { Write-Host "    $_" }
    if (($report -join "`n") -notmatch 'over 2 % in more than a tenth of the frames: 144 of 144' -or ($report -join "`n") -notmatch '1\.00 with\s+shadow_maps good_by_game') { Write-Host '  FAULT  the report does not find it'; $bad++ } else { Write-Host '  ok     the report finds the flash and what goes with it' }
} finally { $device.Dispose(); Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue }
if ($bad) { Write-Output 'FLASH RECORD CHECK FAILED'; exit 1 } else { Write-Output 'FLASH RECORD CHECK PASSED' }
