# Offline checks for the Weather Surfaces plugin. Run after building; the game must not be needed.
#
#   1. Builds the shader override into a temp folder and compiles it against the game's
#      material shaders, exactly as the plugin does on load.
#   2. Applies the frame-constants patch to the game's render assembly and shows the result.
#   3. Runs the per-frame hook against a blank frame-constants block and checks that each
#      value landed in the field the shader reads it from.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\check.ps1
#         -WholeList: this and every other check of the list, several at once (tools\check-all.ps1, which has more switches).

param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$Overlay = (Join-Path $PSScriptRoot "..\Shaders\Overlay.hlsli"),
    [switch]$WholeList
)
if ($WholeList) { & (Join-Path $PSScriptRoot "check-all.ps1") -PluginDll $PluginDll; exit $LASTEXITCODE }

$ErrorActionPreference = "Stop"
$failed = $false

# No pop-up from Windows if this process dies (a stack overflow in it has put an error box on the screen before now, which
# waits to be clicked); the game's assemblies found by compiled code; and whatever builds shaders run on a thread with a
# deep stack. (They used to be found by a script block, which can only run on PowerShell's own thread and can ask for an
# assembly itself, and so call itself until the stack is gone; and the shaders used to be built on PowerShell's own thread.)
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic; using System.Threading; using System.Runtime.InteropServices;
public static class WsCheckHost {
    [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        lock (Cache) {
            if (Cache.TryGetValue(name, out a)) return a;
            Cache[name] = null;
            string p = Path.Combine(Bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
            return a; } }; }
    // Calls it on a thread with a 64 MB stack. What it hands back through its arguments is left in them.
    public static object Deep(MethodInfo method, object[] args) {
        object result = null; Exception wrong = null;
        var t = new Thread(() => { try { result = method.Invoke(null, args); } catch (Exception e) { wrong = e; } }, 64 * 1024 * 1024);
        t.Start(); t.Join();
        if (wrong != null) throw new Exception(wrong.ToString());
        return result;
    }
}
"@
[WsCheckHost]::SetErrorMode(0x8003) | Out-Null
[WsCheckHost]::Bin = $GameBin
[WsCheckHost]::Install()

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
$ok = [WsCheckHost]::Deep($override.GetMethod("Build", $all), $buildArgs)
Write-Host ("result: {0}  ({1:n1}s)" -f $ok, $timer.Elapsed.TotalSeconds)
Write-Host $buildArgs[3]
if (-not $ok) { $failed = $true }
else {
    # Runtime validation can succeed by omitting both lighting overrides. The offline
    # check must distinguish that safe fallback from a working surface light shader.
    $post = Join-Path $live 'Postprocess\PostprocessBase.hlsli'
    if (!(Test-Path -LiteralPath $post) -or !(Select-String -LiteralPath $post -SimpleMatch 'WS_SurfaceSun(' -Quiet)) {
        $failed = $true
        Write-Host "The surface sun override is missing after shader validation."
    }
    Write-Host "patched lines:"
    foreach ($file in "Geometry\Materials\PixelUtilsMaterials.hlsli", "Geometry\TriplanarSampling.hlsli", "Transparent\OIT\Globals.hlsli") {
        Select-String -Path (Join-Path $live $file) -Pattern "WS_|WeatherSurfaces" | ForEach-Object { "  {0}:{1}: {2}" -f (Split-Path $file -Leaf), $_.LineNumber, $_.Line.Trim() }
    }

    # Where the built shader, a block's and a pane's, expects each thing in the plugin's buffer, against where the plugin
    # puts it (ShelterFeed.Places). The pane is hooked through a different file and must end up reading the same buffer.
    Write-Host "shader's view of the plugin's inputs:"
    $layoutArgs = New-Object object[] 3
    $layoutArgs[0] = [string]$vanilla; $layoutArgs[1] = [string]$live
    if (-not [WsCheckHost]::Deep($plugin.GetType("WeatherSurfaces.OverlayCheck").GetMethod("Layout", $all), $layoutArgs)) { $failed = $true }
    Write-Host $layoutArgs[2]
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
    # (The new pipeline's G-buffer pass has two: ShelterFeed's own, and RainPixels', which puts a fourth target beside the game's three for WetKept.)
    if ($count -ne $(if ($target[0] -like "*MyGBufferRenderPass") { 2 } else { 1 })) { $failed = $true }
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
