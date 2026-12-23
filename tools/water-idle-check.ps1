# Exercise real map allocation and disposal on the graphics card inside a turn on it or with -Hardware, otherwise in software (tools\on-card.ps1).
param([string]$PluginDll,[string]$GameBin='H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64', [switch]$Hardware, [switch]$Software)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters
$ErrorActionPreference='Stop'
if (!$PluginDll) { $PluginDll=Join-Path $PSScriptRoot '..\bin\Debug\net48\Weather Surfaces.dll' }
foreach($name in 'SharpDX','SharpDX.DXGI','SharpDX.Direct3D11','SharpDX.D3DCompiler','VRage.Math','VRage.Library','VRage','VRage.Game','VRage.Render'){
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
$p=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$t=$p.GetType('WeatherSurfaces.DropSim')
$b=[Reflection.BindingFlags]'Public,NonPublic,Static'
$d=New-Object SharpDX.Direct3D11.Device $(if ($Hardware) { [SharpDX.Direct3D.DriverType]::Hardware } else { [SharpDX.Direct3D.DriverType]::Warp })
function Assert-Water($ok,$message) { if (!$ok) { throw $message } }
function Invoke-Rest($name,$seconds) { $t.GetMethod("Rest$name",$b).Invoke($null,@([float]$seconds)) }
function Invoke-Step($set) {
    $arg=[Activator]::CreateInstance($t.GetNestedType('Inputs','Public,NonPublic'))
    $arg.Grid=[long]42; $arg.Seconds=[float](1/60); $arg.Up=[VRageMath.Vector3]::UnitY
    $arg.Level=0; $arg.Size=1; $arg.Even=$true; $arg.Slip=1
    Assert-Water ($t.GetMethod('Step',$b).Invoke($null,@($set,$d.PSObject.BaseObject,$arg))) 'Step failed'
    Assert-Water ($null -ne $set.View -and !$set.Maps.IsDisposed) 'Missing map'
}
try {
    Invoke-Rest Main 180
    Assert-Water ($null -eq $t.GetField('_main',$b).GetValue($null)) 'Idle created a set'
    $grid=$t.GetProperty('Main',$b).GetValue($null)
    $visor=$t.GetProperty('Visor',$b).GetValue($null)
    Invoke-Step $grid
    Invoke-Step $visor
    $gridMap=$grid.Maps; $visorMap=$visor.Maps
    $all=@($grid.Sheets | ForEach-Object { $_.Maps })+@($visorMap)
    $views=@($grid.Sheets | ForEach-Object { $_.Targets; $_.View; $_.Maps })
    $total=0
    foreach ($tex in $all) { $s=$tex.Description; $total+=$s.Width*$s.Height*$s.ArraySize*4 }
    Invoke-Rest Main 119
    Invoke-Rest Main 0
    Assert-Water (!$gridMap.IsDisposed) 'Early release'
    Invoke-Step $grid
    Invoke-Rest Main 1
    Assert-Water (!$gridMap.IsDisposed) 'Active step did not reset timer'
    Invoke-Rest Main 119
    Invoke-Rest Main 120
    Assert-Water ($gridMap.IsDisposed -and $null -eq $grid.View -and $null -eq $grid.Sheets[2].Targets -and $null -eq $grid.Maps) 'Grid release failed'
    foreach ($v in $views) {Assert-Water $v.IsDisposed 'A view leaked'}
    Assert-Water (!$visorMap.IsDisposed) 'Visor affected by grid release'
    Invoke-Rest Visor 120
    Assert-Water ($visorMap.IsDisposed -and $null -eq $visor.View) 'Visor release failed'
    Invoke-Step $grid
    Invoke-Step $visor
    Assert-Water ($grid.Maps -ne $gridMap -and $visor.Maps -ne $visorMap) 'Recreation failed'
    Write-Host "WATER IDLE CHECK PASSED, released and recreated $total bytes"
} finally {
    $t.GetMethod('Reset',$b).Invoke($null,@())
    $d.Dispose()
}
