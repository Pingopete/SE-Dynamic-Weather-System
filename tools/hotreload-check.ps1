# Offline check of the hot-reload path. Run after building; the game must not be needed.
# (Adapted from Realistic Sound Plus's tools\hotreload-selftest.ps1.)
#
# Emulates the plugin loader: loads the bootstrap from a file, lets it start the logic from a
# byte-loaded copy of the same build, then asks for two reloads and checks that the game patches
# always belong to the newest copy and never to an idle one.
#
# (The copy is of -PluginDll, not the one deployed for the game: a build that has not been deployed
# used to be reported on by running whichever one had been. -Deployed runs that one, as before.)
#
# It also checks the hand-over from one copy to the next (ReloadRecord.cs). In the first copy a
# made-up planet's weather is run and held, something is laid on a planet's ground and on things, a part is marked
# as having stopped, and a survey, a drift and a loaded shader set are put in place; after the
# reload the new copy must have all of them, the weather and the ground bit for bit. A made-up world
# is also taken up by the first copy's store (WorldStore.cs) with a made-up part in it, and the same
# part must be given its state back by the new copy's. After the second reload, for which nothing was
# held, the third copy must have been left no weather and bare ground.
# The weather is the new one in every copy (the switch "New weather system" is held on, until it is taken out): it is run
# and held in the third copy, the fourth must have it bit for bit, and the fifth again.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\hotreload-check.ps1

param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$BootstrapDll,   # optional installed loader, copied into the test directory
    [string]$PreviousDll,    # optional starting build for a cross-version handover
    [switch]$Deployed       # run the logic deployed for the game, instead of this build's own
)

$ErrorActionPreference = "Stop"
$failed = $false
$testStart = Get-Date

# The loader loads its own copy from a file. Use a temp copy so the build output is never locked by this test.
$work = Join-Path ([IO.Path]::GetTempPath()) ("ws-hotreload-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
$pluginCopy = Join-Path $work "plugin.dll"
if ($Deployed -and $PreviousDll) { throw "-PreviousDll requires an isolated test" }
if (!$BootstrapDll) { $BootstrapDll = $PluginDll }
Copy-Item (Resolve-Path $BootstrapDll).Path $pluginCopy -Force

# (No error box from Windows if this process dies: it would wait on the screen to be clicked.)
Add-Type -Namespace WsCheck -Name Quiet -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
[WsCheck.Quiet]::SetErrorMode(0x8003) | Out-Null
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic;
public static class WsTestResolver {
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        if (Cache.TryGetValue(name, out a)) return a;
        Cache[name] = null;
        string p = Path.Combine(Bin, name + ".dll");
        if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
        return a; }; }
}
"@
# A made-up world, and a made-up part in it whose state is some bytes, for the store (WorldStore.cs) of whichever copy is asked.
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Runtime.Serialization;
public static class WsTestWorld {
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static object _session; static Type _kind;
    public static void Make(Assembly game, string folder) {
        _kind = game.GetType("Sandbox.Game.World.MySession", true);
        _session = FormatterServices.GetUninitializedObject(_kind);
        _kind.GetProperty("CurrentPath").SetValue(_session, folder, null);
    }
    // Registers the part in that copy's store while the world is the one at hand, and gives what it was given back (null: nothing).
    public static byte[] Register(Assembly plugin, byte[] state) {
        FieldInfo at = _kind.GetField("m_static", All);
        at.SetValue(null, _session);
        try {
            byte[] got = null;
            Func<object> copy = delegate { return state.Clone(); };
            Action<object, BinaryWriter> write = delegate (object one, BinaryWriter to) { to.Write(((byte[])one).Length); to.Write((byte[])one); };
            Func<BinaryReader, int, bool> read = delegate (BinaryReader from, int version) { got = from.ReadBytes(from.ReadInt32()); return true; };
            plugin.GetType("WeatherSurfaces.WorldStore", true).GetMethod("Register", All).Invoke(null, new object[] { "made up", 1, copy, write, read });
            return got;
        } finally { at.SetValue(null, null); }
    }
}
"@
[WsTestResolver]::Bin = $GameBin
[WsTestResolver]::Install()
$all = [Reflection.BindingFlags]"Instance,Static,Public,NonPublic"

function Get-WsPatches {
    $harmony = [AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.GetName().Name -eq "0Harmony" } | Select-Object -First 1
    $ht = $harmony.GetType("HarmonyLib.Harmony")
    $rows = @()
    foreach ($m in @($ht.GetMethod("GetAllPatchedMethods").Invoke($null, @()))) {
        $info = $ht.GetMethod("GetPatchInfo").Invoke($null, @($m))
        if (-not $info) { continue }
        foreach ($kind in "Prefixes", "Postfixes", "Transpilers", "Finalizers") {
            foreach ($p in @($info.$kind)) {
                if ($p.owner -eq "pete.weather-surfaces") {
                    $rows += [pscustomobject]@{ Target = "$($m.DeclaringType.Name).$($m.Name)"; Kind = $kind; PatchAssembly = $p.PatchMethod.DeclaringType.Assembly }
                }
            }
        }
    }
    return $rows
}
function Count-In($rows, $asm) { @($rows | Where-Object { [object]::ReferenceEquals($_.PatchAssembly, $asm) }).Count }
function Expect([string]$what, [bool]$condition) {
    Write-Host ("  {0}  {1}" -f $(if ($condition) { "ok    " } else { "FAILED" }), $what)
    if (-not $condition) { $script:failed = $true }
}

Write-Host "== 1. loader view ==" -ForegroundColor Cyan
$pluginAsm = [Reflection.Assembly]::LoadFrom($pluginCopy)
$vrage = [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "VRage.dll"))
# In the game the renderer is already loaded when plugins start; the patches look its types up by name.
[Reflection.Assembly]::LoadFrom((Join-Path $GameBin "VRage.Render11.dll")) | Out-Null
$ipluginType = $vrage.GetType("VRage.Plugins.IPlugin")
$impls = @($pluginAsm.GetTypes() | Where-Object { $ipluginType.IsAssignableFrom($_) -and -not $_.IsAbstract })
Expect ("exactly one type for the loader to start: " + (($impls | ForEach-Object FullName) -join ", ")) ($impls.Count -eq 1)

# The game creates MyLog.Default at startup; a bare test process has none, so give it one (it writes nowhere).
$mylog = $vrage.GetType("VRage.Utils.MyLog")
$defProp = $mylog.GetProperty("Default", $all)
if ($null -eq $defProp.GetValue($null)) {
    $ctor = $mylog.GetConstructors([Reflection.BindingFlags]"Instance,Public,NonPublic") | Sort-Object { $_.GetParameters().Count } | Select-Object -First 1
    $ctorArgs = @($ctor.GetParameters() | ForEach-Object { if ($_.ParameterType -eq [bool]) { $false } else { $null } })
    $defProp.SetValue($null, $ctor.Invoke($ctorArgs), $null)
}

Write-Host "`n== 2. first start ==" -ForegroundColor Cyan
$bt = $pluginAsm.GetType("WeatherSurfaces.BootstrapPlugin")
if (-not $Deployed) {
    $ownLogic = Join-Path $work "logic.dll"
    $firstBuild = if ($PreviousDll) { $PreviousDll } else { $PluginDll }
    Copy-Item -LiteralPath (Resolve-Path $firstBuild).Path -Destination $ownLogic -Force
    $bt.GetField("LogicPath").SetValue($null, [string]$ownLogic)
}
$logicPath = $bt.GetField("LogicPath").GetValue($null)
Write-Host "  logic copy: $logicPath"
Expect "logic copy exists (build the project first)" (Test-Path $logicPath)
$boot = [Activator]::CreateInstance($bt)
$boot.Init($null)
$core1 = $bt.GetField("_core", $all).GetValue($boot)
$asm1 = $bt.GetField("_coreAssembly", $all).GetValue($boot)
Expect "logic started" ($null -ne $core1)
Expect "logic runs from a separate, byte-loaded copy (no file lock)" ((-not [object]::ReferenceEquals($asm1, $pluginAsm)) -and [string]::IsNullOrEmpty($asm1.Location))
$pt1 = $asm1.GetType("WeatherSurfaces.Plugin")
Write-Host ("  HostedByBootstrap={0}  BuildStamp={1}  LoadGeneration={2}" -f $pt1.GetProperty("HostedByBootstrap").GetValue($null), $pt1.GetProperty("BuildStamp").GetValue($null), $pt1.GetProperty("LoadGeneration").GetValue($null))
$p1 = @(Get-WsPatches)
$p1 | ForEach-Object { Write-Host ("  patch: {0} [{1}]" -f $_.Target, $_.Kind) }
$initial = if ($asm1.GetType("WeatherSurfaces.FrameLimits")) { 42 + $(if ($asm1.GetType("WeatherSurfaces.ShaderNotice")) { 2 } else { 0 }) + $(if ($asm1.GetType("WeatherSurfaces.LightFew")) { 1 } else { 0 }) + $(if ($asm1.GetType("WeatherSurfaces.GroundArrays")) { 1 } else { 0 }) + $(if ($asm1.GetType("WeatherSurfaces.SnowDeep")) { 1 } else { 0 }) } elseif ($asm1.GetType("WeatherSurfaces.RainPixels")) { 39 } elseif ($asm1.GetType("WeatherSurfaces.MaterialTest")) { 37 } elseif ($asm1.GetType("WeatherSurfaces.SceneTimings")) { 31 } elseif ($PreviousDll -and !$asm1.GetType("WeatherSurfaces.SunFlare")) { 23 } else { 24 }
Expect "$initial game patches applied by the starting build" ($p1.Count -eq $initial)
Expect "all of them belong to the running copy, none to plugin.dll" ((Count-In $p1 $asm1) -eq $p1.Count -and (Count-In $p1 $pluginAsm) -eq 0)
$boot.Update()
Expect "an Update outside the game does not throw" $true

# What the next copy is to go on from. (There is no world here, so each is put in place by hand, as the game would have left it.)
function Get-WsType($asm, [string]$name) { $asm.GetType("WeatherSurfaces.$name") }
function Get-WsStatic($asm, [string]$type, [string]$field) { (Get-WsType $asm $type).GetField($field, $all).GetValue($null) }
function Get-WsPart($asm, [string]$name) { Get-WsStatic $asm "Faults" $name }
function Get-WsOf($thing, [string]$field) { $thing.GetType().GetField($field, $all).GetValue($thing) }
# (There is one weather, the new one: every copy runs it, whatever its switch says, until the switch is taken out of the plugin.)
# (A copy from before the old weather was taken out has the switch: it is held on, as the owner had it. A later one has none.)
function Set-WsNew($asm, [single]$to) { $f = (Get-WsType $asm "Sky").GetField("TestNew", $all); if ($f) { $f.SetValue($null, $to) } }
Set-WsNew $asm1 1
$weather1 = [string](Get-WsType $asm1 "WeatherMap").GetMethod("TestHold", $all).Invoke($null, @([int]40))
Write-Host "  held for the next copy: the made-up planet's weather, $weather1"
$ground1 = [string](Get-WsType $asm1 "GroundRecord").GetMethod("TestHold", $all).Invoke($null, @())
Write-Host "  and what lies on the ground: $ground1"
$things1 = [string](Get-WsType $asm1 "Scene").GetMethod("TestHold", $all).Invoke($null, @())
Write-Host "  and what lies on things (one of them met ten minutes ago): $things1"
$stop = (Get-WsType $asm1 "Faults").GetMethods($all) | Where-Object { $_.Name -eq "Stop" -and $_.GetParameters()[1].ParameterType -eq [string] } | Select-Object -First 1
$stop.Invoke($null, @((Get-WsPart $asm1 "LightVolume"), [string]"made for the check")) | Out-Null
(Get-WsType $asm1 "Planets").GetMethod("Surveyed", $all).Invoke($null, @([long]4242, [float]0.25, [float]61750))
(Get-WsType $asm1 "Sky").GetField("_drift", $all).SetValue($null, [double]7.5)
(Get-WsType $asm1 "ShaderInstaller").GetField("_loaded", $all).SetValue($null, [string]"made for the check")
$game = [AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.GetName().Name -eq "Sandbox.Game" } | Select-Object -First 1
[WsTestWorld]::Make($game, (Join-Path $work "a world"))
$state1 = New-Object byte[] 50000
(New-Object Random 7).NextBytes($state1)
Expect "a part registered in the store of the first copy, in a made-up world, has nothing to go on from" ($null -eq [WsTestWorld]::Register($asm1, $state1))

Write-Host "`n== 3. hot reload ==" -ForegroundColor Cyan
$trace = Get-WsType $asm1 "PerfTrace"
if ($trace) {
    $trace.GetMethod("Start", $all).Invoke($null, @([string]$work)) | Out-Null
    Expect "recording active before swap" ($trace.GetProperty("On", $all).GetValue($null))
}
if ($PreviousDll) {
    Copy-Item -LiteralPath (Resolve-Path $PluginDll).Path -Destination $ownLogic -Force
    Expect "the requested upgrade was staged in the private folder" ((Get-FileHash $ownLogic).Hash -eq (Get-FileHash $PluginDll).Hash)
}
$pt1.GetMethod("RequestHotReload").Invoke($null, @())
# (The reload by itself, without the update that comes before it in a frame: that would find the made-up world gone.)
$bt.GetMethod("PollReload", $all).Invoke($boot, @()) | Out-Null
$core2 = $bt.GetField("_core", $all).GetValue($boot)
$asm2 = $bt.GetField("_coreAssembly", $all).GetValue($boot)
Expect "a new logic instance from a new assembly copy is running" (($null -ne $core2) -and (-not [object]::ReferenceEquals($core1, $core2)) -and (-not [object]::ReferenceEquals($asm1, $asm2)))
if ($trace) {
    $record = Get-ChildItem -LiteralPath $work -Filter "flight-*.tsv" | Select-Object -First 1
    for ($i=0; $i -lt 50; $i++) {
        if ((Get-Content -LiteralPath $record.FullName -Tail 1) -match "end\thot reload\t") { break }
        Start-Sleep -Milliseconds 20
    }
    Expect "recording closed on hot reload" ($i -lt 50 -and -not $trace.GetProperty("On", $all).GetValue($null))
    Expect "new copy starts with tracing off" (-not (Get-WsType $asm2 "PerfTrace").GetProperty("On", $all).GetValue($null))
}
$pt2 = $asm2.GetType("WeatherSurfaces.Plugin")
Expect ("new copy reports load #2 (got #" + $pt2.GetProperty("LoadGeneration").GetValue($null) + ")") ($pt2.GetProperty("LoadGeneration").GetValue($null) -eq 2)
$p2 = @(Get-WsPatches)
$flare = Get-WsType $asm2 "SunFlare"
$active = $flare.GetField("Active", $all)
$filter = $flare.GetMethod("WithoutGlow", $all)
$layerType = $filter.ReturnType.GetElementType()
$names = @("SunBigGlow", "SunBigRays", "SunBigRays", "SunBigRays", "SmallLens")
$layers = [Array]::CreateInstance($layerType,$names.Count)
for ($j = 0; $j -lt $layers.Length; $j++) {
    $layer = [Activator]::CreateInstance($layerType)
    $layerType.GetProperty("MaterialName").SetValue($layer, $names[$j])
    $layers.SetValue($layer,$j)
}
Expect "inactive sun leaves all game flares intact" ([object]::ReferenceEquals($layers,$filter.Invoke($null, @(,$layers))))
$active.SetValue($null,$true)
$small = $filter.Invoke($null, @(,$layers))
Expect "only the big solar glow and three rays are replaced" ($small.Length -eq 1 -and $small[0].MaterialName -eq "SmallLens" -and $layers[0].MaterialName -eq "SunBigGlow")
$skySwitch = (Get-WsType $asm2 "WeatherState").GetField("SkyModel", $all)
$skySwitch.SetValue($null,$false)
Expect "disabling the sky restores the game's glow immediately" ([object]::ReferenceEquals($layers,$filter.Invoke($null, @(,$layers))))
$skySwitch.SetValue($null,$true)
$layers.SetValue($layers[4],1)
Expect "other flares are untouched" ([object]::ReferenceEquals($layers,$filter.Invoke($null, @(,$layers))))
$active.SetValue($null,$false)
Expect "Pixel mask hooks ready" ((Get-WsType $asm2 "RainPixels").GetProperty("Supported", $all).GetValue($null))
# The frame limit rows (FrameLimits.cs) hook the game's Present twice and SetTimings once: 42 with them, 39 in a build before them.
# The lighting's own shader for "Bounce and sky light" (LightFew.cs) adds one, a transpiler on the game's drawing of its lighting.
# The notice of shaders being compiled (ShaderNotice.cs, ShaderMemo.cs) adds two: a postfix on MyDX9Gui.Draw and a finalizer on the game's shader compiler.
$limits = [bool]$asm2.GetType("WeatherSurfaces.FrameLimits"); $notice = [bool]$asm2.GetType("WeatherSurfaces.ShaderNotice"); $few = [bool]$asm2.GetType("WeatherSurfaces.LightFew")
$whole = 39 + $(if ($limits) { 3 } else { 0 }) + $(if ($notice) { 2 } else { 0 }) + $(if ($few) { 1 } else { 0 }) + $(if ($asm2.GetType("WeatherSurfaces.GroundArrays")) { 1 } else { 0 }) + $(if ($asm2.GetType("WeatherSurfaces.SnowDeep")) { 1 } else { 0 })
if ($notice) { Expect "the shader notice is drawn after the game's own screens" (@($p2 | Where-Object { $_.Target -eq 'MyDX9Gui.Draw' -and $_.Kind -eq 'Postfixes' }).Count -eq 1) }
if ($limits) { Expect "the three frame limit hooks are among them (Present before and after, SetTimings after)" (@($p2 | Where-Object { ($_.Target -eq 'MyDX11Render.Present' -and $_.Kind -in 'Prefixes','Postfixes') -or ($_.Target -eq 'MyDX11Render.SetTimings' -and $_.Kind -eq 'Postfixes') }).Count -eq 3) }
Expect "$whole game patches including the pixel probes and solar flare hook" ($p2.Count -eq $whole -and @($p2 | Where-Object { $_.Target -eq 'MyFlareRenderer.Draw' -and $_.Kind -eq 'Transpilers' }).Count -eq 1)
Expect "all of them moved to the new copy; the old copy holds none" ((Count-In $p2 $asm2) -eq $whole -and (Count-In $p2 $asm1) -eq 0 -and (Count-In $p2 $pluginAsm) -eq 0)
Expect "the three copies have different module ids" (@($pluginAsm.ManifestModule.ModuleVersionId, $asm1.ManifestModule.ModuleVersionId, $asm2.ManifestModule.ModuleVersionId | Select-Object -Unique).Count -eq 3)

Write-Host "`n== 3b. what the old copy handed to the new ==" -ForegroundColor Cyan
$part2 = Get-WsPart $asm2 "LightVolume"
Expect ("a part that had stopped once is running again, with its count and message kept (stopped=" + (Get-WsOf $part2 "Stopped") + ", times=" + (Get-WsOf $part2 "Times") + ", message=" + (Get-WsOf $part2 "Message") + ")") `
    ((-not (Get-WsOf $part2 "Stopped")) -and (Get-WsOf $part2 "Times") -eq 1 -and (Get-WsOf $part2 "Message") -eq "made for the check")
$other2 = Get-WsPart $asm2 "AirGrid"
Expect "a part that had never stopped has no count" ((-not (Get-WsOf $other2 "Stopped")) -and (Get-WsOf $other2 "Times") -eq 0)
$survey2 = Get-WsStatic $asm2 "Planets" "_survey"
Expect "the planet survey came across (planet 4242, low ground 61750 m)" (($null -ne $survey2) -and (Get-WsOf $survey2 "Key") -eq 4242 -and (Get-WsOf $survey2 "LowGround") -eq 61750 -and (Get-WsOf $survey2 "LowShare") -eq 0.25)
Expect ("the drift of the cloud's lumps came across (" + (Get-WsStatic $asm2 "Sky" "_drift") + ")") ((Get-WsStatic $asm2 "Sky" "_drift") -eq 7.5)
Expect "which shader set the game last loaded came across" ((Get-WsStatic $asm2 "ShaderInstaller" "_loaded") -eq "made for the check")
Set-WsNew $asm2 1
$weather2 = [string](Get-WsType $asm2 "WeatherMap").GetMethod("TestTaken", $all).Invoke($null, @())
Write-Host "  taken up by the new copy: $weather2"
Expect "the weather came across bit for bit: same day, same lows, same state number" (($weather2 -ne "nothing") -and ($weather2 -eq $weather1))
Expect "it is given once: asked again, there is none" (([string](Get-WsType $asm2 "WeatherMap").GetMethod("TestTaken", $all).Invoke($null, @())) -eq "nothing")
$ground2 = [string](Get-WsType $asm2 "GroundRecord").GetMethod("TestTaken", $all).Invoke($null, @())
Expect "what lies on the ground came across bit for bit ($ground2)" (($ground2 -ne "nothing") -and ($ground2 -eq $ground1))
$things2 = [string](Get-WsType $asm2 "Scene").GetMethod("TestTaken", $all).Invoke($null, @())
Expect "what lies on things came across bit for bit ($things2)" (($things2 -ne "nothing") -and ($things2 -eq $things1))
$met2 = [string](Get-WsType $asm2 "Scene").GetMethod("TestMetAgain", $all).Invoke($null, @())
$share2 = @{}; foreach ($one in $met2.Split(";")) { if ($one) { $pair = $one.Split(" "); $share2[$pair[0]] = $(if ($pair[1] -eq "same") { 1.0 } else { [double]::Parse($pair[1], [Globalization.CultureInfo]::InvariantCulture) }) } }
Expect "met again, the seconds of the reload are made up: the thing met ten minutes before has lost the most, the others little ($met2)" ($share2.Count -eq 3 -and $share2["7003"] -lt 0.5 -and $share2["7001"] -gt 0.9 -and $share2["7002"] -gt 0.9)
$state2 = [WsTestWorld]::Register($asm2, $state1)
Expect "the same part, registered in the new copy's store, is given back its state to the byte" (($null -ne $state2) -and (@(Compare-Object $state1 $state2 -SyncWindow 0).Count -eq 0))
Expect "nothing is left behind in the application's table" ($null -eq [AppDomain]::CurrentDomain.GetData("WeatherSurfaces.Reload"))

Write-Host "`n== 4. second reload, then shut down ==" -ForegroundColor Cyan
$pt2.GetMethod("RequestHotReload").Invoke($null, @())
$boot.Update()
$asm3 = $bt.GetField("_coreAssembly", $all).GetValue($boot)
$p3 = @(Get-WsPatches)
Expect "third copy owns all $whole patches" ((Count-In $p3 $asm3) -eq $whole -and $p3.Count -eq $whole)
Expect "no weather was held for this reload, and the third copy was left none" (([string](Get-WsType $asm3 "WeatherMap").GetMethod("TestTaken", $all).Invoke($null, @())) -eq "nothing")
Expect "with no world the second copy let go of what lies on things, and the third has nothing" (([string](Get-WsType $asm3 "Scene").GetMethod("TestTaken", $all).Invoke($null, @())) -eq "nothing")
Expect "with no world the second copy let go of the ground, and the third has nothing on it" (([string](Get-WsType $asm3 "GroundRecord").GetMethod("TestTaken", $all).Invoke($null, @())) -eq "nothing")
$part3 = Get-WsPart $asm3 "LightVolume"
Expect "the part's count went across again" ((-not (Get-WsOf $part3 "Stopped")) -and (Get-WsOf $part3 "Times") -eq 1)

Write-Host "`n== 5. the new weather through a reload ==" -ForegroundColor Cyan
Set-WsNew $asm3 1
$new3 = [string](Get-WsType $asm3 "WeatherMap").GetMethod("TestHold", $all).Invoke($null, @([int]40))
Write-Host "  held for the next copy: $new3"
$asm3.GetType("WeatherSurfaces.Plugin").GetMethod("RequestHotReload").Invoke($null, @())
$boot.Update()
$asm4 = $bt.GetField("_coreAssembly", $all).GetValue($boot)
Set-WsNew $asm4 1
$new4 = [string](Get-WsType $asm4 "WeatherMap").GetMethod("TestTaken", $all).Invoke($null, @())
Write-Host "  taken up by the new copy: $new4"
Expect "it is the weather with lows of its own, as before" ($new3 -match " lows," -and $weather1 -match " lows,")
Expect "the new weather came across bit for bit: same day, same lows, same state number" (($new4 -ne "nothing") -and ($new4 -eq $new3))
$new4 = [string](Get-WsType $asm4 "WeatherMap").GetMethod("TestHold", $all).Invoke($null, @([int]40))
$asm4.GetType("WeatherSurfaces.Plugin").GetMethod("RequestHotReload").Invoke($null, @())
$boot.Update()
$asm5 = $bt.GetField("_coreAssembly", $all).GetValue($boot)
Set-WsNew $asm5 1
Expect "and the fifth copy takes it up again, bit for bit" (([string](Get-WsType $asm5 "WeatherMap").GetMethod("TestTaken", $all).Invoke($null, @())) -eq $new4)
Expect "the fifth copy owns all $whole patches" ((Count-In @(Get-WsPatches) $asm5) -eq $whole)
$boot.Dispose()
Expect "no patches left after Dispose" (@(Get-WsPatches).Count -eq 0)

# The bootstrap arms a hang recorder on every reload, and this process is not a game loop: it writes its report beside the
# logic it loaded. That is this check's own folder, which goes away with the check; only with -Deployed is it the player's.
if ($Deployed) {
    Get-ChildItem "$env:APPDATA\SpaceEngineers\WeatherSurfaces" -Filter "hotreload-hang-*.txt" -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -ge $testStart } | Remove-Item -Force -ErrorAction SilentlyContinue
}

Write-Host ""
if ($failed) { Write-Host "HOT-RELOAD CHECK FAILED" -ForegroundColor Red; exit 1 }
Write-Host "HOT-RELOAD CHECK PASSED" -ForegroundColor Green
