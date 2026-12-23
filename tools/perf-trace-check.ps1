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
        $trace.GetMethod('Start',$all).Invoke($null,@([string]$dir))
        $trace.GetMethod('Command',$all).Invoke($null,@('mark',[string[]]@('perf','mark',"check`tmarker"))) | Out-Null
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
        if (@($rows | Where-Object kind -eq 'cpu').Count -ne 1 -or @($rows | Where-Object kind -eq 'mark').Count -ne 1) { throw 'Missing CPU or marker' }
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
    $test = $plugin.GetType('WeatherSurfaces.MaterialTest')
    $hold = $test.GetField('HoldMs',$all).GetRawConstantValue()
    $at = $test.GetMethod('At',$all)
    $sequence = @(0,1,0,2,0,3,0,4,0,5,0,6,0,7,0,8,0,8,0,7,0,6,0,5,0,4,0,3,0,2,0,1,0,0)
    for ($i=0; $i -lt $sequence.Length; $i++) {
        foreach ($offset in 0,($hold-1)) {
            $params = @([double]($i*$hold+$offset),[int]0)
            if ($at.Invoke($null,$params) -ne $sequence[$i] -or $params[1] -ne $i) { throw "Bad material phase $i" }
        }
    }
    # Simulate a running test inside this isolated process, without a game or waiting a minute.
    $flags = [Reflection.BindingFlags]'NonPublic,Public,Instance'
    $mode = $trace.GetMethod('MaterialMode',$all)
    if ($mode.Invoke($null,@()) -ne 16) { throw 'Normal play must use wind projection' }
    $trace.GetMethod('Begin',$all).Invoke($null,@([string]$dir,$true,$false,$false,$false,$false)) | Out-Null
    $trace.GetMethod('Next',$all).Invoke($null,@([long]1,[long]0,[long]0))
    $session = $trace.GetField('_active',$all).GetValue($null)
    $started = $session.GetType().GetField('Started',$flags)
    $started.SetValue($session,[long]([Diagnostics.Stopwatch]::GetTimestamp()-2*[Diagnostics.Stopwatch]::Frequency))
    if ($mode.Invoke($null,@()) -ne 17) { throw 'Bypass must retain wind projection' }
    $trace.GetMethod('Stop',$all).Invoke($null,@('stop')) | Out-Null
    if ($mode.Invoke($null,@()) -ne 16) { throw 'Stop left a material bypass active' }
    $trace.GetMethod('Start',$all).Invoke($null,@([string]$dir)) | Out-Null
    if ($mode.Invoke($null,@()) -ne 16) { throw 'Normal recording changed the picture' }
    $trace.GetMethod('Stop',$all).Invoke($null,@('stop')) | Out-Null
    $installer = $plugin.GetType('WeatherSurfaces.ShaderInstaller')
    $installer.GetField('<Active>k__BackingField',$all).SetValue($null,$true)
    $installer.GetField('<Fingerprint>k__BackingField',$all).SetValue($null,'offline')
    $installer.GetMethod('NoteLoaded',$all).Invoke($null,@())
    $plugin.GetType('WeatherSurfaces.ShelterFeed').GetField('<Ready>k__BackingField',$all).SetValue($null,$true)
    $trace.GetMethod('Begin',$all).Invoke($null,@([string]$dir,$true,$false,$false,$false,$false)) | Out-Null
    $session = $trace.GetField('_active',$all).GetValue($null)
    $update = $trace.GetMethod('CheckMaterialTest',$all)
    if ($null -ne $update.Invoke($null,@())) { throw 'Comparison ended too soon' }
    $started.SetValue($session,[long]([Diagnostics.Stopwatch]::GetTimestamp()-60*[Diagnostics.Stopwatch]::Frequency))
    if ($update.Invoke($null,@()) -notmatch 'Recording stopped' -or $trace.GetProperty('On',$all).GetValue($null) -or
        $perf.GetField('Enabled',$all).GetValue($null)) { throw 'Timed stop failed' }
    $trace.GetMethod('Begin',$all).Invoke($null,@([string]$dir,$true,$true,$false,$false,$false)) | Out-Null
    $session = $trace.GetField('_active',$all).GetValue($null)
    $trace.GetMethod('Next',$all).Invoke($null,@([long]1,[long]0,[long]0))
    $selectors = @(0,9,10,11,12,13,14,2,8)
    for ($i=0; $i -lt 33; $i++) {
        $seconds = ($i+0.5)*$hold/1000
        $started.SetValue($session,[long]([Diagnostics.Stopwatch]::GetTimestamp()-$seconds*[Diagnostics.Stopwatch]::Frequency))
        if ($mode.Invoke($null,@()) -ne $selectors[$sequence[$i]]) { throw "Bad shelter phase $i" }
    }
    $trace.GetMethod('Stop',$all).Invoke($null,@('stop')) | Out-Null
    if ($mode.Invoke($null,@()) -ne 16 -or $trace.GetProperty('TestingShelter',$all).GetValue($null)) { throw 'Shelter test did not restore normal play' }
    Write-Host 'Shelter selectors and reset passed'
    $trace.GetMethod('Begin',$all).Invoke($null,@([string]$dir,$true,$false,$false,$false,$true)) | Out-Null
    $session = $trace.GetField('_active',$all).GetValue($null)
    $trace.GetMethod('Next',$all).Invoke($null,@([long]1,[long]0,[long]0))
    for ($i=0; $i -lt 33; $i++) {
        $seconds = ($i+0.5)*$hold/1000
        $started.SetValue($session,[long]([Diagnostics.Stopwatch]::GetTimestamp()-$seconds*[Diagnostics.Stopwatch]::Frequency))
        if ($mode.Invoke($null,@()) -ne 16*($i%2)) { throw "Bad projection phase $i" }
    }
    $started.SetValue($session,[long]([Diagnostics.Stopwatch]::GetTimestamp()-60*[Diagnostics.Stopwatch]::Frequency))
    if ($update.Invoke($null,@()) -notmatch 'Recording stopped' -or $trace.GetProperty('TestingDirections',$all).GetValue($null) -or
        $mode.Invoke($null,@()) -ne 16) { throw 'Projection test did not restore normal play' }
    Write-Host 'Projection selectors, automatic stop and reset passed'
    $pixel = $trace.GetProperty('PixelSession',$all)
    foreach ($isPixel in $false,$true) {
        $trace.GetMethod('Begin',$all).Invoke($null,@([string]$dir,$true,$false,$true,$isPixel,$false)) | Out-Null
        $trace.GetMethod('Next',$all).Invoke($null,@([long]1,[long]0,[long]0))
        $session = $trace.GetField('_active',$all).GetValue($null)
        $started.SetValue($session,[long]([Diagnostics.Stopwatch]::GetTimestamp()-2*[Diagnostics.Stopwatch]::Frequency))
        if ($mode.Invoke($null,@()) -ne 15 -or ($pixel.GetValue($null) -gt 0) -ne $isPixel) { throw 'Map test selection failed' }
        $started.SetValue($session,[long]([Diagnostics.Stopwatch]::GetTimestamp()-8*[Diagnostics.Stopwatch]::Frequency))
        if ($mode.Invoke($null,@()) -ne 0 -or $null -ne $update.Invoke($null,@())) { throw 'Expected normal rendering while draining' }
        $started.SetValue($session,[long]([Diagnostics.Stopwatch]::GetTimestamp()-10*[Diagnostics.Stopwatch]::Frequency))
        if (($null -ne $update.Invoke($null,@())) -ne $isPixel) { throw 'Unexpected map test duration' }
        $trace.GetMethod('Stop',$all).Invoke($null,@('stop')) | Out-Null
        if ($pixel.GetValue($null) -ne 0 -or $mode.Invoke($null,@()) -ne 16) { throw 'Pixel test did not stop' }
    }
    Write-Host 'Pixel and surface comparison isolation, drain and timed stop passed'
    Write-Host 'Material order, phase boundaries, cancellation, normal recording and timed stop passed'
} finally {
    $timer.GetMethod('Release',$all).Invoke($null,@())
    $device.Dispose()
}
Write-Host 'PERF TRACE CHECK PASSED'
