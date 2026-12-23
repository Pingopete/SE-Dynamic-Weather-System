# Checks that the constants handed to the sky's shaders have not changed.
# For each settings file it writes, as bytes, the constants of one fixed made-up frame as the game's own drawing puts
# them together (Sky.DumpGame) and as a picture drawn outside the game does (Sky.Picture with Sky.TestDump), the picture
# both with its own fixed cloud and as the settings say (Sky.TestTrue), for the made-up storm and for the model's planet.
# With -Against, every file written is then compared with the file of the same name in that folder, constant by constant
# by name (slots.txt beside each), and the constants that differ are named. Constants only this build has (a stage that
# adds some) are named with their values, and those only the other has (a stage that takes some out) are named as taken
# out: neither is a difference. Every constant both have, and the answers after the constants, must be the same.
#
# Usage:  first, with the build to compare against:
#           powershell -ExecutionPolicy Bypass -File tools\pack-check.ps1 -PluginDll <old dll> -Out <folder A>
#         then, with the build being checked:
#           powershell -ExecutionPolicy Bypass -File tools\pack-check.ps1 -Out <folder B> -Against <folder A>
# The last line is PACK CHECK PASSED or PACK CHECK FAILED (with -Against), or PACK DUMPS WRITTEN.
# Each settings file is read by a fresh process, so nothing is left over from one to the next. "" stands for the
# built-in settings.
param(
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$Out = "",
    [string[]]$SettingsFiles = @("", (Join-Path $PSScriptRoot "..\presets\baseline-2026-12-05.txt"), (Join-Path $PSScriptRoot "..\presets\heavy-rain.txt")),
    [string]$Against = "",
    [int]$Steps = 60,
    [switch]$Hardware, [switch]$Software,      # make the device on the graphics card (nothing is drawn either way)
    [switch]$One,           # (used by the script itself: write the dumps of one settings file, in this process)
    [string]$SettingsFile = "",
    [string]$Name = ""
)
. (Join-Path $PSScriptRoot "on-card.ps1"); $Hardware = Use-Card $Hardware $Software $PSCommandPath $PSBoundParameters

$ErrorActionPreference = "Stop"
if (-not $Out) { throw "Give -Out, the folder the dumps are written to." }
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path

if ($One) {
    # (As tools\storm-check.ps1 does it: no pop-up if the process dies shutting down, and the game's assemblies found by
    # compiled code, never by a script block. The shaders are compiled inside Sky.Picture on threads with a deep stack.)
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
    [WsTestResolver]::Bin = $GameBin
    [WsTestResolver]::Install()
    foreach ($assembly in "SharpDX", "SharpDX.DXGI", "SharpDX.Direct3D11", "SharpDX.D3DCompiler", "VRage.Math") {
        [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$assembly.dll")) | Out-Null
    }
    Add-Type -AssemblyName System.Drawing
    $plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
    $all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
    $sky = $plugin.GetType("WeatherSurfaces.Sky")
    if ($SettingsFile) {
        $apply = $plugin.GetType("WeatherSurfaces.Settings").GetMethod("Apply", $all)
        foreach ($line in Get-Content $SettingsFile) {
            $at = $line.IndexOf("=")
            if ($at -gt 0) { $apply.Invoke($null, @($line.Substring(0, $at).Trim(), $line.Substring($at + 1).Trim())) | Out-Null }
        }
    }

    # (The names of the constants in their order, for saying which one differs.)
    $slots = $plugin.GetType("WeatherSurfaces.Sky+Constants").GetFields($all) | Sort-Object MetadataToken | ForEach-Object { $_.Name }
    [IO.File]::WriteAllLines((Join-Path $Out "slots.txt"), [string[]]$slots)

    $modelArgs = New-Object object[] 2
    $modelArgs[0] = [int]$Steps
    $modelArgs[1] = [string]""
    $cells = $plugin.GetType("WeatherSurfaces.WeatherMap").GetMethod("SelfCheck", $all).Invoke($null, $modelArgs)
    $sky.GetField("TestDump", $all).SetValue($null, [float]1)
    if ($Hardware) { $sky.GetField("TestHardware", $all).SetValue($null, [float]1) }
    foreach ($place in 5, 1) {
        foreach ($asSet in 0, 1) {
            $sky.GetField("TestTrue", $all).SetValue($null, [float]$asSet)
            $a = New-Object object[] 3
            $a[0] = [byte[]]$cells
            $a[1] = [string](Join-Path $Out ("$Name-picture-$place" + $(if ($asSet) { "-true" } else { "" })))
            $a[2] = [int]$place
            Write-Host ("{0}" -f $sky.GetMethod("Picture", $all).Invoke($null, $a))
        }
    }

    # (Last: it sets the plugin's state for its made-up frame and leaves it so.)
    Write-Host ("{0}" -f $sky.GetMethod("DumpGame", $all).Invoke($null, @([string](Join-Path $Out "$Name-game.constants"))))
    exit 0
}

$failed = $false
foreach ($file in $SettingsFiles) {
    $name = if ($file) { [IO.Path]::GetFileNameWithoutExtension($file) } else { "built-in" }
    $path = if ($file) { (Resolve-Path $file).Path } else { "" }
    $arguments = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $PSCommandPath, "-One", "-PluginDll", $PluginDll, "-GameBin", $GameBin, "-Out", $Out, "-Steps", $Steps, "-Name", $name)
    if ($path) { $arguments += @("-SettingsFile", $path) }
    if ($Hardware) { $arguments += "-Hardware" }
    # (What the other process writes to its error stream is only kept to be shown: it must not stop this one.)
    $ErrorActionPreference = "Continue"
    $said = & powershell.exe @arguments 2>&1 | Out-String
    $ErrorActionPreference = "Stop"
    $wrote = @(Get-ChildItem $Out -Filter "$name-*.constants").Count
    Write-Host ("{0}: {1} dumps written" -f $name, $wrote)
    if ($wrote -ne 5) { $failed = $true; Write-Host (($said -split "`r?`n" | Select-Object -First 12) -join "`n") -ForegroundColor Red }
}

if ($failed) { Write-Host "PACK CHECK FAILED: not every dump was written" -ForegroundColor Red; exit 1 }
if (-not $Against) { Write-Host "PACK DUMPS WRITTEN" -ForegroundColor Green; exit 0 }

$slots = @(Get-Content (Join-Path $Out "slots.txt"))
$parts = "x", "y", "z", "w"
# The constants are compared BY NAME: a constant only this build has is named with its values (a stage that adds some), one
# only the other build has is named as taken out (a stage that takes some away), and neither is a difference. Every constant
# both have, wherever it stands, and the answers after the constants, must be the same to the byte.
$otherSlots = Join-Path $Against "slots.txt"
$theirs = if (Test-Path $otherSlots) { @(Get-Content $otherSlots) } else { $slots }
$theirAt = @{}
for ($k = 0; $k -lt $theirs.Count; $k++) { $theirAt[$theirs[$k]] = $k }
$mineAt = @{}
for ($k = 0; $k -lt $slots.Count; $k++) { $mineAt[$slots[$k]] = $k }
$gone = @($theirs | Where-Object { -not $mineAt.ContainsKey($_) })
if ($gone.Count -gt 0) { Write-Host ("taken out since the other build: " + ($gone -join ", ")) }
function Get-Number([byte[]]$bytes, [int]$at) { [BitConverter]::ToSingle($bytes, $at) }
foreach ($dump in Get-ChildItem $Out -Filter "*.constants" | Sort-Object Name) {
    $other = Join-Path $Against $dump.Name
    if (-not (Test-Path $other)) { $failed = $true; Write-Host ("{0}: nothing to compare with" -f $dump.Name) -ForegroundColor Red; continue }
    $a = [IO.File]::ReadAllBytes($dump.FullName)
    $b = [IO.File]::ReadAllBytes($other)
    $tailA = $a.Length - 16 * $slots.Count
    $tailB = $b.Length - 16 * $theirs.Count
    $differ = New-Object Collections.Generic.List[string]
    $new = New-Object Collections.Generic.List[string]
    if ($tailA -lt 0 -or $tailB -lt 0) { $differ.Add("fewer bytes than constants") }
    else {
        for ($k = 0; $k -lt $slots.Count; $k++) {
            if (-not $theirAt.ContainsKey($slots[$k])) {
                for ($q = 0; $q -lt 4; $q++) { $new.Add(("{0}.{1}={2:R}" -f $slots[$k], $parts[$q], (Get-Number $a (16 * $k + 4 * $q)))) }
                continue
            }
            $t = $theirAt[$slots[$k]]
            for ($q = 0; $q -lt 4; $q++) {
                $m = 16 * $k + 4 * $q; $o = 16 * $t + 4 * $q
                if ($a[$m] -ne $b[$o] -or $a[$m + 1] -ne $b[$o + 1] -or $a[$m + 2] -ne $b[$o + 2] -or $a[$m + 3] -ne $b[$o + 3]) {
                    $differ.Add(("{0}.{1} ({2:R} against {3:R})" -f $slots[$k], $parts[$q], (Get-Number $a $m), (Get-Number $b $o)))
                }
            }
        }
        if ($tailA -ne $tailB) { $differ.Add(("the answers after the constants: {0} bytes against {1}" -f $tailA, $tailB)) }
        else {
            for ($n = 0; $n + 3 -lt $tailA; $n += 4) {
                $m = 16 * $slots.Count + $n; $o = 16 * $theirs.Count + $n
                if ($a[$m] -ne $b[$o] -or $a[$m + 1] -ne $b[$o + 1] -or $a[$m + 2] -ne $b[$o + 2] -or $a[$m + 3] -ne $b[$o + 3]) {
                    $differ.Add(("number {0} after the constants ({1:R} against {2:R})" -f ($n / 4), (Get-Number $a $m), (Get-Number $b $o)))
                }
            }
        }
    }
    if ($new.Count -gt 0) { Write-Host ("{0}: added {1}" -f $dump.Name, ($new -join " ")) }
    if ($differ.Count -eq 0) { Write-Host ("{0}: the same, {1} bytes against {2}, by name" -f $dump.Name, $a.Length, $b.Length); continue }
    $failed = $true
    Write-Host ("{0}: DIFFERS ({1} bytes against {2}) in {3}" -f $dump.Name, $a.Length, $b.Length, (($differ | Select-Object -First 12) -join ", ")) -ForegroundColor Red
}

if ($failed) { Write-Host "PACK CHECK FAILED" -ForegroundColor Red; exit 1 }
Write-Host "PACK CHECK PASSED" -ForegroundColor Green
