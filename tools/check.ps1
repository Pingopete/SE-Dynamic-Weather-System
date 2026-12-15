# Offline checks for the Weather Surfaces plugin. Run after building; the game must not be needed.
#
#   1. Builds the shader override into a temp folder and compiles it against the game's
#      material shaders, exactly as the plugin does on load.
#   2. Applies the frame-constants patch to the game's render assembly and shows the result.
#   3. Runs the per-frame hook against a blank frame-constants block and checks that each
#      value landed in the field the shader reads it from.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\check.ps1

param(
    [string]$GameBin = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$Overlay = (Join-Path $PSScriptRoot "..\Shaders\Overlay.hlsli")
)

$ErrorActionPreference = "Stop"
$failed = $false

# No pop-up from Windows if this process dies (a stack overflow in it has put an error box on the screen before now, which
# waits to be clicked). This also has to come before the handler below: a cmdlet must have run once before the handler is
# in place, or the first one after it asks for an assembly, the handler's own cmdlets ask again, and so on until the stack
# is gone.
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
$resolver = [ResolveEventHandler] {
    param($sender, $e)
    $name = (New-Object Reflection.AssemblyName $e.Name).Name
    $path = Join-Path $GameBin "$name.dll"
    if (Test-Path $path) { return [Reflection.Assembly]::LoadFrom($path) }
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)

foreach ($name in "SharpDX", "SharpDX.D3DCompiler", "0Harmony", "VRage.Math", "VRage.Render", "VRage.Render11") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
# Load from bytes so the build output is not locked by this session.
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"

# --- 1. shader override -------------------------------------------------------------------
Write-Host "== Shader override ==" -ForegroundColor Cyan
$vanilla = Join-Path (Split-Path $GameBin -Parent) "Content\Shaders"
$live = Join-Path ([IO.Path]::GetTempPath()) ("ws-check-" + [Guid]::NewGuid().ToString("N"))
$override = $plugin.GetType("WeatherSurfaces.ShaderOverride")
[string]$overlayText = [IO.File]::ReadAllText((Resolve-Path $Overlay).Path)
$buildArgs = New-Object object[] 4
$buildArgs[0] = [string]$vanilla
$buildArgs[1] = [string]$live
$buildArgs[2] = $overlayText
$timer = [Diagnostics.Stopwatch]::StartNew()
$ok = $override.GetMethod("Build", $all).Invoke($null, $buildArgs)
Write-Host ("result: {0}  ({1:n1}s)" -f $ok, $timer.Elapsed.TotalSeconds)
Write-Host $buildArgs[3]
if (-not $ok) { $failed = $true }
else {
    Write-Host "patched lines:"
    foreach ($file in "Geometry\Materials\PixelUtilsMaterials.hlsli", "Geometry\TriplanarSampling.hlsli", "Transparent\OIT\Globals.hlsli") {
        Select-String -Path (Join-Path $live $file) -Pattern "WS_|WeatherSurfaces" | ForEach-Object { "  {0}:{1}: {2}" -f (Split-Path $file -Leaf), $_.LineNumber, $_.Line.Trim() }
    }

    # Where the compiled shader expects the plugin's buffer and texture, read back from the shader itself.
    # These must match ShelterFeed.cs (ConstantSlot, TextureSlot, and the layout comment above Fill).
    Write-Host "shader's view of the plugin's inputs:"
    $describeArgs = New-Object object[] 3
    $describeArgs[0] = [string]$vanilla; $describeArgs[1] = [string]$live; $describeArgs[2] = "WS_Extra"
    $layout = @{}
    foreach ($line in ($override.GetMethod("DescribeConstants", $all).Invoke($null, $describeArgs) -split "`r?`n")) {
        $parts = $line.Trim() -split " "
        if ($parts.Count -eq 3) { $layout[$parts[0]] = @([int]$parts[1], [int]$parts[2]) }
    }
    # The glass material is hooked through a different file; it must end up reading the same buffer and texture.
    $glassText = $override.GetMethod("DescribeGlass", $all).Invoke($null, $describeArgs)
    $glassOk = ($glassText -match "total 0 10736") -and ($glassText -match "slot:WS_Extra 12 0") -and ($glassText -match "slot:WS_SealedMap 40 0")
    if (-not $glassOk) { $failed = $true }
    Write-Host ("  glass pane shader reads the same buffer and maps: {0}" -f $(if ($glassOk) { "ok" } else { "NO - the glass hook is not reaching the shader" }))
    $expected = [ordered]@{
        "total" = @(0, 10736); "ws_tune" = @(0, 16); "ws_misc" = @(16, 16); "ws_groundRow0" = @(32, 16); "ws_groundRow1" = @(48, 16)
        "ws_groundRow2" = @(64, 16); "ws_groundPos" = @(80, 16); "ws_groundNeg" = @(96, 16); "ws_entries" = @(112, 768); "ws_planet" = @(880, 16); "ws_flowGround" = @(896, 16); "ws_entryFlow" = @(912, 128); "ws_rain" = @(1040, 16); "ws_air" = @(1056, 16); "ws_motionGround" = @(1072, 32); "ws_motion" = @(1104, 256); "ws_motionMGround" = @(1360, 32); "ws_motionM" = @(1392, 256); "ws_motionSGround" = @(1648, 32); "ws_motionS" = @(1680, 256); "ws_storm" = @(1936, 16); "ws_sim" = @(1952, 16); "ws_simOrigin" = @(1968, 16); "ws_simInfo" = @(1984, 16); "ws_more" = @(2000, 16); "ws_lights" = @(2016, 384); "ws_last" = @(2400, 16)
        "ws_landAt" = @(2416, 16); "ws_landEast" = @(2432, 16); "ws_landNorth" = @(2448, 16); "ws_land" = @(2464, 4096); "ws_wet" = @(6560, 16); "ws_wet2" = @(6576, 16); "ws_landAt2" = @(6592, 16); "ws_landEast2" = @(6608, 16); "ws_landNorth2" = @(6624, 16); "ws_land2" = @(6640, 4096)
        "slot:WS_Extra" = @(12, 0); "slot:WS_SealedMap" = @(40, 0)
    }
    foreach ($key in $expected.Keys) {
        $got = $layout[$key]
        $pass = $got -and $got[0] -eq $expected[$key][0] -and $got[1] -eq $expected[$key][1]
        if (-not $pass) { $failed = $true }
        Write-Host ("  {0,-20} {1,5} {2,5}  {3}" -f $key, $(if ($got) { $got[0] } else { "-" }), $(if ($got) { $got[1] } else { "-" }), $(if ($pass) { "ok" } else { "WRONG, expected $($expected[$key] -join ' ')" }))
    }
}
Remove-Item $live -Recurse -Force -ErrorAction SilentlyContinue

# --- 2. frame-constants patch -------------------------------------------------------------
Write-Host "`n== Frame feed patch ==" -ForegroundColor Cyan
$feed = $plugin.GetType("WeatherSurfaces.FrameFeed")
$harmony = New-Object HarmonyLib.Harmony "pete.weather-surfaces.check"
$applied = $feed.GetMethod("Apply", $all).Invoke($null, [object[]]@($harmony.PSObject.BaseObject))
Write-Host "applied: $applied"
if (-not $applied) { $failed = $true }

$render = [AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.GetName().Name -eq "VRage.Render11" }
$common = $render.GetType("VRageRender.MyCommon")
$update = $common.GetMethod("UpdateFrameConstants", $all)
$il = [HarmonyLib.PatchProcessor]::GetCurrentInstructions($update, [int]::MaxValue, $null)
for ($i = 0; $i -lt $il.Count; $i++) {
    if ("$($il[$i].operand)" -match "Hook") {
        Write-Host "patched instructions around the hook:"
        for ($j = [Math]::Max(0, $i - 2); $j -le [Math]::Min($il.Count - 1, $i + 2); $j++) { Write-Host ("  {0,3}: {1}" -f $j, $il[$j]) }
    }
}

# --- 2b. render pass hooks ----------------------------------------------------------------
Write-Host "`n== Render pass hooks (constants + sealed-room map) ==" -ForegroundColor Cyan
$shelterFeed = $plugin.GetType("WeatherSurfaces.ShelterFeed")
$hooked = $shelterFeed.GetMethod("Apply", $all).Invoke($null, [object[]]@($harmony.PSObject.BaseObject))
Write-Host "applied: $hooked"
if (-not $hooked) { $failed = $true }
foreach ($target in @(@("VRageRender.MyRenderingPass", "Begin"), @("VRage.Render11.GeometryStage2.RenderPass.MyGBufferRenderPass", "BeginDraw"), @("VRage.Render11.GeometryStage2.RenderPass.MyTransparentRenderPass", "BeginDraw"))) {
    $method = $render.GetType($target[0]).GetMethod($target[1], $all)
    $info = [HarmonyLib.Harmony]::GetPatchInfo($method)
    $count = if ($info) { $info.Postfixes.Count } else { 0 }
    Write-Host ("  {0}.{1}: {2} postfix" -f $target[0], $target[1], $count)
    if ($count -ne 1) { $failed = $true }
}
$sceneFound = $shelterFeed.GetProperty("SceneForOldGlass", $all).GetValue($null)
Write-Host ("  scene picture and depth found for the older glass pass (seated-in cockpits): {0}" -f $sceneFound)
if (-not $sceneFound) { $failed = $true }
# The real device accessor needs a running renderer; without one the per-frame update must simply do nothing.
$noDevice = [Func[SharpDX.Direct3D11.Device]] { $null }
$shelterFeed.GetField("_device", $all).SetValue($null, $noDevice)

# --- 2b2. shader pre-compile step ---------------------------------------------------------
Write-Host "`n== Shader pre-compile step (avoids the freeze when a new overlay goes live) ==" -ForegroundColor Cyan
$missing = $plugin.GetType("WeatherSurfaces.ShaderWarmup").GetMethod("MissingBinding", $all).Invoke($null, @())
if ($missing) { $failed = $true; Write-Host "  MISSING in this game version: $missing" } else { Write-Host "  every game member it reads is present" }
$memo = $plugin.GetType("WeatherSurfaces.ShaderMemo").GetMethod("Apply", $all).Invoke($null, [object[]]@($harmony.PSObject.BaseObject))
if (-not $memo) { $failed = $true; Write-Host "  compiler patch could NOT be applied" } else { Write-Host "  compiler patch applies (results remembered for the reload)" }
$probe = $plugin.GetType("WeatherSurfaces.ShaderMemo").GetMethod("ProbeInjection", $all).Invoke($null, [object[]]@($harmony.PSObject.BaseObject))
if ($probe) { $failed = $true; Write-Host "  glass define does NOT arrive: $probe" } else { Write-Host "  glass define arrives at the compiler for the glass pixel shader, and only for it" }

# --- 2c. loader contract ------------------------------------------------------------------
Write-Host "`n== Hot-reload contract ==" -ForegroundColor Cyan
$iplugin = ([AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.GetName().Name -eq "VRage" }).GetType("VRage.Plugins.IPlugin")
$entry = @($plugin.GetTypes() | Where-Object { $iplugin.IsAssignableFrom($_) -and -not $_.IsAbstract })
Write-Host ("  types the loader will start: {0}" -f (($entry | ForEach-Object { $_.FullName }) -join ", "))
if ($entry.Count -ne 1 -or $entry[0].FullName -ne "WeatherSurfaces.BootstrapPlugin") { $failed = $true; Write-Host "  WRONG, expected only WeatherSurfaces.BootstrapPlugin" }
$core = $plugin.GetType("WeatherSurfaces.Plugin")
foreach ($member in "Init", "Update", "Dispose", "ConsumeHotReloadRequest", "RequestHotReload") {
    if (-not $core.GetMethod($member)) { $failed = $true; Write-Host "  missing Plugin.$member" }
}
foreach ($member in "HostedByBootstrap", "BuildStamp", "LoadGeneration") {
    if (-not $core.GetProperty($member)) { $failed = $true; Write-Host "  missing Plugin.$member" }
}
Write-Host "  logic type exposes the members the bootstrap binds to"

# --- 2d. sealed-room logic ----------------------------------------------------------------
Write-Host "`n== Sealed-room logic ==" -ForegroundColor Cyan
$selfArgs = New-Object object[] 1
$selfOk = $plugin.GetType("WeatherSurfaces.SelfTest").GetMethod("Run", $all).Invoke($null, $selfArgs)
Write-Host $selfArgs[0]
if (-not $selfOk) { $failed = $true }

# --- 3. hook writes -----------------------------------------------------------------------
Write-Host "`n== Hook writes ==" -ForegroundColor Cyan
try {
    $state = $plugin.GetType("WeatherSurfaces.WeatherState")
    $plugin.GetType("WeatherSurfaces.Scene").GetField("FallbackAmount", $all).SetValue($null, [single]0.5)
    $state.GetField("Type", $all).SetValue($null, 1)
    $state.GetField("WindDirection", $all).SetValue($null, (New-Object VRageMath.Vector3 1, 2, 3).PSObject.BaseObject)
    $state.GetField("WindSpeedNow", $all).SetValue($null, [single]5)
    $state.GetField("Up", $all).SetValue($null, (New-Object VRageMath.Vector3 4, 5, 6).PSObject.BaseObject)

    # The real camera accessor needs a running renderer, so stand in a fixed position.
    $camera = [Func[VRageMath.Vector3D]] { (New-Object VRageMath.Vector3D 1000.5, -3, 70000.25).PSObject.BaseObject }
    $feed.GetField("_cameraPosition", $all).SetValue($null, $camera)

    $frameType = $common.GetNestedType("MyFrameConstantsLayout", $all)
    $hookArgs = New-Object object[] 1; $hookArgs[0] = [Activator]::CreateInstance($frameType).PSObject.BaseObject
    $feed.GetField("_hook", $all).GetValue($null).Invoke($null, $hookArgs)
    $frame = $hookArgs[0]

    function Get-Path($obj, [string]$path) {
        foreach ($part in $path.Split(".")) { $obj = $obj.GetType().GetField($part, $all).GetValue($obj) }
        return $obj
    }
    $checks = [ordered]@{
        "Fog.__pad0 (fallback amount)" = @((Get-Path $frame "Fog.__pad0"), 0.5)
        "Postprocess.Res0 (type)"      = @((Get-Path $frame "Postprocess.Res0"), 1)
        "Environment.__pad0 (up.x)"    = @((Get-Path $frame "Environment.__pad0"), 4)
        "Environment.__pad1 (up.y)"    = @((Get-Path $frame "Environment.__pad1"), 5)
        "Foliage.__pad (up.z)"         = @((Get-Path $frame "Foliage.__pad"), 6)
        "Voxel.__pad.X (wind.x)"       = @((Get-Path $frame "Voxel.__pad").X, 1)
        "Voxel.__pad.Z (wind.z)"       = @((Get-Path $frame "Voxel.__pad").Z, 3)
        "Foliage.WindVector.X (untouched)" = @((Get-Path $frame "Foliage.WindVector").X, 0)
        "FrameTime (untouched)"        = @((Get-Path $frame "FrameTime"), 0)
        "Screen.__pad0 (camera x wrapped)" = @((Get-Path $frame "Screen.__pad0"), 232.5)
        "Screen.__pad1 (camera y wrapped)" = @((Get-Path $frame "Screen.__pad1"), 253)
        "Screen.__pad2 (camera z wrapped)" = @((Get-Path $frame "Screen.__pad2"), 112.25)
    }
    foreach ($key in $checks.Keys) {
        $actual, $expected = $checks[$key]
        $pass = [Math]::Abs($actual - $expected) -lt 1e-6
        if (-not $pass) { $failed = $true }
        Write-Host ("  {0,-34} {1,6}  {2}" -f $key, $actual, $(if ($pass) { "ok" } else { "WRONG, expected $expected" }))
    }
}
catch {
    $failed = $true
    Write-Host "hook could not be exercised offline: $($_.Exception.GetBaseException().Message)" -ForegroundColor Yellow
}

Write-Host ""
if ($failed) { Write-Host "CHECKS FAILED" -ForegroundColor Red; exit 1 }
Write-Host "ALL CHECKS PASSED" -ForegroundColor Green
