# Draws what the weather leaves on surfaces and glass (Shaders\Overlay.hlsli) without the game, over a made-up scene
# (Shaders\OverlayStub.hlsl, OverlayCheck.cs), and compares it, number by number, with an earlier text of the overlay.
# Run after building; the game must not be needed.
#
#   1. Draws every scene with this overlay and with the one compared with. Scenes with only rain about must come out
#      exactly the same: the owner has judged that look and it is not to move. One sheet of pictures a scene, with -Out.
#   2. Builds the game's own material shaders with each of the two in them, as the plugin does when it loads: every one
#      must build, and how long each takes, how many instructions it has and how much stack the compiler needs is said.
#      (In the game they are checked on a thread with a stack of one megabyte.)
#   3. Checks that the shader expects each thing in the plugin's constants where the plugin puts it, and runs the plugin's
#      own tests of its arithmetic (SelfTest.cs).
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\overlay-check.ps1 [-Out folder] [-Only rain] [-NoGame] [-Hardware]
#
# $env:WS_OVERLAY_FINER = 4: pictures of 2560 x 1440, for what small ones leave out (rings of rain in puddles: -Settings with puddleRipples=1; the scenes then differ from an older overlay, and are to).
# Without -Against the rain scenes differ from 18befa0 by all that the owner has approved since, and the last line is FAILED:
# to check one change, give the commit before it (-Against d66414a). The numbers after the scenes' names say the same.
#
# On the processor all the scenes together take about four minutes, and one alone (-Only) a few seconds.
#
# Everything that builds shaders or draws runs on threads with deep stacks made by compiled code, and the game's assemblies
# are found by compiled code: on PowerShell's own thread, or with a script block to find them, the stack runs out and
# Windows puts an error box on the screen.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Overlay = (Join-Path $PSScriptRoot "..\Shaders\Overlay.hlsli"),
    [switch]$PuddleEdges,                # the puddles' edge, margin and ripples as built in (1); without it 0, as when the kept pictures were made
    [string]$Against = "18befa0",       # what to compare with: a file, or a commit whose Shaders\Overlay.hlsli it is. (18befa0 is the overlay as the owner last judged it, before anything was made of more than one material.)
    [string]$Approved = (Join-Path $PSScriptRoot "..\presets\heavy-rain.txt"),            # the settings of the rain the owner judged excellent
    [string]$Settings = (Join-Path $PSScriptRoot "..\presets\baseline-2026-12-05.txt"),   # the settings every other scene is drawn with
    [string]$Out = "",          # a folder for the pictures; none are kept if it is left out
    [string]$Only = "",         # only the scenes with this in their name
    [switch]$Both,              # keep sheets of the overlay compared with as well ("-was")
    [switch]$WithoutGlassHaze,  # isolate the drops, film and lighting on both sides of a grain/mist change
    [switch]$NoGame,            # leave out part 2 (it takes a minute or two) and the layout in part 3, which needs it
    [switch]$Hardware, [switch]$Software           # the graphics card itself, and the ground's shader timed on it; without it the processor stands in for one
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters

$ErrorActionPreference = "Stop"
Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic; using System.Threading; using System.Runtime.InteropServices;
public static class WsOverlayHost {
    [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);
    [DllImport("kernel32.dll")] static extern void GetCurrentThreadStackLimits(out UIntPtr low, out UIntPtr high);
    [StructLayout(LayoutKind.Sequential)] struct Region { public UIntPtr Base, Allocation; public uint First; public UIntPtr Size; public uint State, Protect, Type; }
    [DllImport("kernel32.dll")] static extern UIntPtr VirtualQuery(UIntPtr address, out Region info, UIntPtr length);
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        lock (Cache) {
            if (Cache.TryGetValue(name, out a)) return a;
            Cache[name] = null;
            string p = Path.Combine(Bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
            return a; } }; }
    // How much of this thread's stack has been used, at its deepest, in bytes: what is no longer zero.
    static long Used() {
        UIntPtr low, high; GetCurrentThreadStackLimits(out low, out high);
        ulong at = low.ToUInt64(), top = high.ToUInt64();
        while (at < top) {
            Region m; if (VirtualQuery(new UIntPtr(at), out m, new UIntPtr((uint)Marshal.SizeOf(typeof(Region)))) == UIntPtr.Zero) break;
            ulong end = m.Base.ToUInt64() + m.Size.ToUInt64();
            if (m.State == 0x1000 && (m.Protect & 0x100) == 0) {
                for (ulong page = at; page < end && page < top; page += 4096)
                    for (int i = 0; i < 4096; i += 8)
                        if (Marshal.ReadInt64(new IntPtr((long)page + i)) != 0) return (long)(top - page);
            }
            at = end;
        }
        return -1;
    }
    static object Call(Assembly plugin, string type, string method, object[] args) {
        return plugin.GetType("WeatherSurfaces." + type).GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, args);
    }
    static Thread Deep(Action work) { var t = new Thread(() => work(), 64 * 1024 * 1024); t.Start(); return t; }

    // (PowerShell hands over an empty text where it is given null: the pictures would be left in whatever folder it was run from.)
    static string Given(string text) { return string.IsNullOrEmpty(text) ? null : text; }

    public static bool Passed;
    public static string Draw(Assembly plugin, string stub, string overlay, string against, string approved, string settings, string folder, string only, bool both, bool hardware) {
        string said = null; Passed = false;
        Deep(() => { try { object[] a = { stub, overlay, Given(against), approved, Given(settings), Given(folder), Given(only), both, hardware, null }; said = (string)Call(plugin, "OverlayCheck", "Run", a); Passed = (bool)a[9]; }
            catch (Exception e) { said = "EXCEPTION " + e; } }).Join();
        return said;
    }

    // The game's shaders with each overlay in them, the two at the same time so that their times can be set side by side.
    public static bool[] Built; public static string[] Logs; public static long[] Stack; public static string Layout; public static bool LayoutOk;
    public static void Game(Assembly plugin, string vanilla, string[] live, string[] overlays) {
        Built = new bool[overlays.Length]; Logs = new string[overlays.Length]; Stack = new long[overlays.Length];
        var threads = new List<Thread>();
        for (int n = 0; n < overlays.Length; n++) {
            int at = n;
            threads.Add(Deep(() => { try { object[] a = { vanilla, live[at], overlays[at], null }; Built[at] = (bool)Call(plugin, "ShaderOverride", "Build", a); Logs[at] = (string)a[3]; Stack[at] = Used(); }
                catch (Exception e) { Logs[at] = "EXCEPTION " + e; } }));
        }
        foreach (Thread t in threads) t.Join();
        LayoutOk = false;
        Deep(() => { try { object[] a = { vanilla, live[0], null }; LayoutOk = (bool)Call(plugin, "OverlayCheck", "Layout", a); Layout = (string)a[2]; } catch (Exception e) { Layout = "EXCEPTION " + e; } }).Join();
    }
    public static string SelfTest(Assembly plugin) {
        string said = null; Passed = false;
        Deep(() => { try { object[] a = { null }; Passed = (bool)Call(plugin, "SelfTest", "Run", a); said = (string)a[0]; } catch (Exception e) { said = "EXCEPTION " + e; } }).Join();
        return said;
    }
}
"@
[WsOverlayHost]::SetErrorMode(0x8003) | Out-Null
[WsOverlayHost]::Bin = $GameBin
[WsOverlayHost]::Install()
foreach ($name in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "0Harmony", "VRage.Math", "VRage.Library", "VRage", "VRage.Render", "VRage.Render11") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
Add-Type -AssemblyName System.Drawing
# (From bytes, so the build's output is not locked by this.)
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$failed = $false

$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$text = [IO.File]::ReadAllText((Resolve-Path $Overlay).Path)
$old = $null
if ($Against) {
    if (Test-Path $Against) { $old = [IO.File]::ReadAllText((Resolve-Path $Against).Path) }
    else {
        # (Through cmd, straight into a file: PowerShell would read what git says in the wrong alphabet.)
        $temp = [IO.Path]::GetTempFileName()
        cmd /c "git -C `"$root`" show `"$($Against):Shaders/Overlay.hlsli`" > `"$temp`""
        if ($LASTEXITCODE -ne 0) { throw "There is no file and no commit called $Against." }
        $old = [IO.File]::ReadAllText($temp)
        Remove-Item $temp -Force
    }
}
$approvedText = [IO.File]::ReadAllText((Resolve-Path $Approved).Path)
$settingsText = $(if ($Settings) { [IO.File]::ReadAllText((Resolve-Path $Settings).Path) } else { $null })
if (-not $PuddleEdges) {
    # The pictures that are kept were made before the puddles had an uneven edge, a wet margin and ripples: at 0 where the settings do not say.
    foreach ($key in "puddleEdge", "puddleMargin", "windRipples") {
        if ($approvedText -notmatch "(?im)^\s*$key\s*=") { $approvedText += "`r`n$key=0`r`n" }
        if ($settingsText -and $settingsText -notmatch "(?im)^\s*$key\s*=") { $settingsText += "`r`n$key=0`r`n" }
    }
}
if ($WithoutGlassHaze) {
    # Only the two preset strings in memory. The normal comparison still checks all effects.
    function Get-PresetWithoutGlassHaze([string]$text) {
        $text = $text -replace '(?im)^\s*rain(?:Mist|Frost)\s*=.*$', ''
        return $text + "`r`nrainMist=0`r`nrainFrost=0`r`n"
    }
    $approvedText = Get-PresetWithoutGlassHaze $approvedText
    $settingsText = Get-PresetWithoutGlassHaze $settingsText
    Write-Host "Glass mist and grain disabled on both sides for this comparison."
}
$folder = $null
if ($Out) {
    New-Item -ItemType Directory -Force $Out | Out-Null
    $folder = (Resolve-Path $Out).Path
}

Write-Host "== 1. the overlay, drawn ==" -ForegroundColor Cyan
Write-Host ([WsOverlayHost]::Draw($plugin, [IO.File]::ReadAllText((Join-Path $root "Shaders\OverlayStub.hlsl")), $text, $old, $approvedText, $settingsText, $folder, $Only, [bool]$Both, [bool]$Hardware))
if (-not [WsOverlayHost]::Passed) { $failed = $true }

if (-not $NoGame) {
    Write-Host "== 2. the game's own shaders with it in them ==" -ForegroundColor Cyan
    $vanilla = Join-Path (Split-Path $GameBin -Parent) "Content\Shaders"
    $live = @()
    $texts = @($text)
    if ($old) { $texts += $old }
    foreach ($one in $texts) { $live += (Join-Path ([IO.Path]::GetTempPath()) ("ws-overlay-" + [Guid]::NewGuid().ToString("N"))) }
    [WsOverlayHost]::Game($plugin, $vanilla, [string[]]$live, [string[]]$texts)
    $rows = @()
    for ($n = 0; $n -lt $texts.Count; $n++) {
        $rows += ,@([regex]::Matches([string][WsOverlayHost]::Logs[$n], "(?m)^  (\d+) ms, (\d+) instructions: (.*?)\r?$"))
        if (-not [WsOverlayHost]::Built[$n] -and $n -eq 0) { $failed = $true }
    }
    foreach ($line in ([string][WsOverlayHost]::Logs[0] -split "`r?`n")) { if ($line -and $line -notmatch "^  \d+ ms, ") { Write-Host "  $line" } }
    $sums = @(0, 0, 0, 0)
    for ($i = 0; $i -lt $rows[0].Count; $i++) {
        $now = $rows[0][$i].Groups
        $line = "  {0,6:n2} s {1,6} instructions" -f ([int]$now[1].Value / 1000), [int]$now[2].Value
        $sums[0] += [int]$now[1].Value; $sums[1] += [int]$now[2].Value
        if ($texts.Count -gt 1 -and $rows[1].Count -eq $rows[0].Count) {
            $was = $rows[1][$i].Groups
            $sums[2] += [int]$was[1].Value; $sums[3] += [int]$was[2].Value
            $line += "   (was {0,6:n2} s {1,6})  {2,6:+0.0;-0.0;0.0}%" -f ([int]$was[1].Value / 1000), [int]$was[2].Value, (100.0 * [int]$now[2].Value / [int]$was[2].Value - 100.0)
        }
        Write-Host ($line + "   " + $now[3].Value)
    }
    Write-Host ("  all {0}: {1:n1} s, {2} instructions{3}" -f $rows[0].Count, ($sums[0] / 1000), $sums[1], $(if ($sums[3]) { " (was {0:n1} s, {1})" -f ($sums[2] / 1000), $sums[3] } else { "" }))
    Write-Host ("  stack the compiler needed at its deepest: {0} KB{1}" -f [int]([WsOverlayHost]::Stack[0] / 1024), $(if ($texts.Count -gt 1) { " (was {0} KB)" -f [int]([WsOverlayHost]::Stack[1] / 1024) } else { "" }))

    Write-Host "`n== 3. the plugin's constants, and its own tests ==" -ForegroundColor Cyan
    Write-Host ([WsOverlayHost]::Layout)
    if (-not [WsOverlayHost]::LayoutOk) { $failed = $true }
    foreach ($one in $live) { Remove-Item $one -Recurse -Force -ErrorAction SilentlyContinue }
}
else { Write-Host "== 3. the plugin's own tests ==" -ForegroundColor Cyan }
Write-Host ([WsOverlayHost]::SelfTest($plugin))
if (-not [WsOverlayHost]::Passed) { $failed = $true }

Write-Host ""
if ($failed) { Write-Host "OVERLAY CHECK FAILED" -ForegroundColor Red; exit 1 }
Write-Host "OVERLAY CHECK PASSED" -ForegroundColor Green
