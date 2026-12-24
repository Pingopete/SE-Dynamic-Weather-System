# Offline integration check. The device (on the graphics card inside a turn on it or with -Hardware, otherwise in software (tools\on-card.ps1)) runs the same deferred-query ring as the game.
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [switch]$Hardware, [switch]$Software
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters
$ErrorActionPreference = 'Stop'
foreach ($name in 'SharpDX','SharpDX.DXGI','SharpDX.Direct3D11','VRage.Math','VRage.Library','VRage','VRage.Render') {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]'Public,NonPublic,Static'
$trace = $plugin.GetType('WeatherSurfaces.PerfTrace')
$timer = $plugin.GetType('WeatherSurfaces.GpuTime')
$perf = $plugin.GetType('WeatherSurfaces.Perf')
$dir = Join-Path $env:TEMP ("ws-perf-check-" + [Guid]::NewGuid().ToString('N'))
$device = New-Object SharpDX.Direct3D11.Device $(if ($Hardware) { [SharpDX.Direct3D.DriverType]::Hardware } else { [SharpDX.Direct3D.DriverType]::Warp })
try {
    foreach ($run in 1,2) {
        $base = $trace.GetProperty('Frame',$all).GetValue($null)
        $trace.GetMethod('Start',$all).Invoke($null,@([string]$dir,$false)) | Out-Null
        $timer.GetMethod('SelfCheck',$all).Invoke($null,@($device.PSObject.BaseObject))
        $perf.GetMethod('Took',$all).Invoke($null,@('draw: test',[long][Diagnostics.Stopwatch]::GetTimestamp(),[double]500))
        $trace.GetMethod('Stop',$all).Invoke($null,@('stop'))
        if ($perf.GetField('Enabled',$all).GetValue($null)) { throw 'Timing state not restored' }
        $file = Get-ChildItem -LiteralPath $dir | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        for ($i=0; $i -lt 100; $i++) {
            if ((Get-Content -LiteralPath $file.FullName -Tail 1) -match 'end\tstop\t') { break }
            Start-Sleep -Milliseconds 20
        }
        $rows = Import-Csv -Delimiter ([char]9) -LiteralPath $file.FullName
        $gpu = @($rows | Where-Object kind -eq 'gpu')
        $detail = @($rows | Where-Object kind -eq 'detail')
        if ($rows[-1].kind -ne 'end' -or $rows[-1].a -ne '0') { throw 'Incomplete recording' }
        if ($gpu.Count -lt 10 -or $detail.Count -ne 2*$gpu.Count) { throw 'Missing timing data' }
        if (@($rows | Where-Object kind -eq 'cpu').Count -ne 1) { throw 'Missing CPU row' }
        foreach ($g in $gpu) {
            $pass = @($rows | Where-Object { $_.kind -eq 'pass' -and $_.frame -eq $g.frame })
            if ($pass.Count -ne 1 -or $pass[0].name -ne 'instance surfaces' -or [double]$pass[0].a -lt 0) { throw 'Pass attribution mismatch' }
            $stage = @($rows | Where-Object { $_.kind -eq 'stage' -and $_.frame -eq $g.frame })
            if (($stage.name -join '|') -ne 'setup and wait for geometry|legacy geometry and materials') { throw 'Stage order mismatch' }
            $parts = @($detail | Where-Object frame -eq $g.frame)
            $windows = @($rows | Where-Object { $_.kind -eq 'window' -and $_.frame -eq $g.frame })
            $expected = if (([long]$g.frame - $base - 1) % 5 -eq 0) {
                'frame start to before test|before test to after test|after test to next frame'
            } else { 'frame start to after test|after test to next frame' }
            if (($windows.name -join '|') -ne $expected) { throw "Wrong GPU window attribution at $($g.frame)" }
            if ([long]$g.frame -le $base -or [long]$g.frame -gt ($base + 24)) { throw 'Wrong GPU source frame' }
            if ($parts.Count -ne 2 -or [Math]::Abs([double]$g.a - [double]$parts[0].a - [double]$parts[1].a) -gt 0.0002) { throw 'Subpass totals disagree' }
        }
        Write-Host "Run $run matched $($gpu.Count) GPU frames and $($detail.Count) subpasses"
    }
    # What the overlay leaves out in normal play and in a recording: nothing. (What a test leaves out is looked at in tools\one-test-check.ps1.)
    $mode = $trace.GetMethod('MaterialMode',$all)
    if ($mode.Invoke($null,@()) -ne 16) { throw 'Normal play must use wind projection' }
    $set = $plugin.GetType('WeatherSurfaces.FrameTest').GetMethod('Set',$all)
    foreach ($pair in @(1,17),@(2,22),@(4,23),@(7,24),@(0,16)) {
        $set.Invoke($null,@([int]$pair[0])) | Out-Null
        if ($mode.Invoke($null,@()) -ne $pair[1]) { throw "Leaving out $($pair[0]) gives the overlay $($mode.Invoke($null,@())), not $($pair[1])" }
    }
    Write-Host 'What the overlay is told to leave out, and wind projection kept, passed'
} finally {
    $timer.GetMethod('Release',$all).Invoke($null,@())
    $device.Dispose()
}
Write-Host 'PERF TRACE CHECK PASSED'
