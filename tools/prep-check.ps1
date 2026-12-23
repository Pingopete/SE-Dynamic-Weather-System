# Offline check of the shaders prepared ahead (ShaderPrep.cs, ShaderPass.cs, ShaderList.cs). The game is not needed and
# nothing of the game's or the player's is written: everything runs against folders of its own under the temp folder.
# The player's game cache and one of the game's own render logs are READ, as the proof that what is worked out here is
# what the game worked out itself.
#
#   1. The game's log of a session in which it had to build shaders for the installed overlay names each one with its
#      defines and the name it gave the result. The same requests, worked out here outside the game against a scratch
#      copy of the override, must all be found in the game's cache under those names with the same text, byte for byte.
#      (Needs the installed overlay to be this build's. -SkipGameCache leaves this step out.)
#      All but the forward pass, that is (RENDERING_PASS=2): on this machine another plugin, Projected Lights, rewrites
#      the text of that pass inside the game (its clamp of 1000 becomes 3000), so the game's name for those is one that
#      cannot be worked out outside it. They are a miss for the build and the game builds them itself, as before.
#   2. A first run into an empty cache: the check runs and passes, every shader is built. While it runs, another thread
#      reads the cache folder all the time and must never see a file that is not whole.
#   3. A second run with nothing changed: no check, nothing built, ready in seconds.
#   4. What voids what: one byte of the overlay; one define of one shader; another game (its programs; one byte of one
#      of its shader files); another compiler.
#   5. A cache with damaged entries (a changed byte, half a pair, a file cut short) is mended; two runs at once do not
#      get in each other's way.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\prep-check.ps1 [-RenderLog <VRageRender-DirectX11_*.log>] [-Cores 4]
param(
    [string]$GameBin = "H:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64",
    [string]$PluginDll = (Join-Path $PSScriptRoot "..\bin\Debug\net48\Weather Surfaces.dll"),
    [string]$Overlay = (Join-Path $PSScriptRoot "..\Shaders\Overlay.hlsli"),
    [string]$RenderLog,
    [string]$GameCache = (Join-Path $env:APPDATA "SpaceEngineers\ShaderCache2"),
    [int]$Cores = 4,
    [switch]$SkipGameCache,
    [switch]$Quick      # everything but the first run itself, against what an earlier run left in -Work: nothing is built
    , [string]$Work
)

$ErrorActionPreference = "Stop"
$failed = $false
function Expect([string]$what, [bool]$ok, [string]$detail = "") {
    Write-Host ("  {0}  {1}{2}" -f $(if ($ok) { "ok   " } else { "WRONG" }), $what, $(if ($detail) { "  [" + $detail + "]" } else { "" }))
    if (-not $ok) { $script:failed = $true }
}

if (-not $Work) { $Work = Join-Path ([IO.Path]::GetTempPath()) ("ws-prep-check-" + [Guid]::NewGuid().ToString("N").Substring(0, 8)) }
$data = Join-Path $Work "WeatherSurfaces"
$cache = Join-Path $Work "ShaderCache2"
New-Item -ItemType Directory -Force $data, $cache | Out-Null
$list = Join-Path $data "GameShaders.txt"
$tool = Join-Path $PSScriptRoot "prep-game-shaders.ps1"
$env:WS_SHADER_POOL = "0"       # (what is looked at here is what the tool builds itself: nothing may come from another run)
$content = Join-Path (Split-Path $GameBin -Parent) "Content"

Add-Type -TypeDefinition @"
using System; using System.IO; using System.Reflection; using System.Collections.Generic; using System.Threading;
public static class WsPrepCheck {
    public static string Bin; static readonly Dictionary<string, Assembly> Cache = new Dictionary<string, Assembly>();
    public static void Install() { AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
        string name = new AssemblyName(e.Name).Name; Assembly a;
        lock (Cache) {
            if (Cache.TryGetValue(name, out a)) return a;
            Cache[name] = null;
            string p = Path.Combine(Bin, name + ".dll");
            if (File.Exists(p)) { a = Assembly.LoadFrom(p); Cache[name] = a; }
            return a; } }; }

    // The parts of two compiled shaders (each a cache file: a header line, then the shader) that are not the same, by their four-letter names.
    public static string Differ(byte[] a, byte[] b) {
        var pa = Parts(a); var pb = Parts(b); var names = new List<string>();
        foreach (var one in pa) { byte[] other; if (!pb.TryGetValue(one.Key, out other) || Convert.ToBase64String(other) != Convert.ToBase64String(one.Value)) names.Add(one.Key); }
        foreach (var one in pb) if (!pa.ContainsKey(one.Key)) names.Add(one.Key);
        return string.Join(",", names);
    }
    static Dictionary<string, byte[]> Parts(byte[] file) {
        int at = Array.IndexOf(file, (byte)10) + 1; var parts = new Dictionary<string, byte[]>();
        int count = BitConverter.ToInt32(file, at + 28);
        for (int n = 0; n < count; n++) {
            int o = at + BitConverter.ToInt32(file, at + 32 + 4 * n); int length = BitConverter.ToInt32(file, o + 4);
            var bytes = new byte[length]; Array.Copy(file, o + 8, bytes, 0, length);
            parts[System.Text.Encoding.ASCII.GetString(file, o, 4) + (parts.ContainsKey(System.Text.Encoding.ASCII.GetString(file, o, 4)) ? n.ToString() : "")] = bytes;
        }
        return parts;
    }

    // Stands in for the game reading its cache while it is being filled: reads every file there, over and over, and counts those
    // that are not whole (a header line, then a compiled shader as long as it says, or packed text).
    public static volatile bool Stop; public static int Looked, Partial, Spare; public static string FirstPartial;
    public static Thread Watch(string dir) {
        Stop = false; Looked = 0; Partial = 0; Spare = 0; FirstPartial = null;
        var t = new Thread(() => {
            while (!Stop) {
                try {
                    foreach (string path in Directory.GetFiles(dir)) {
                        if (path.EndsWith(".tmp")) { Spare++; continue; }
                        byte[] b;
                        try { using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { b = new byte[s.Length]; int r = 0; while (r < b.Length) { int g = s.Read(b, r, b.Length - r); if (g <= 0) break; r += g; } } }
                        catch { continue; }
                        Looked++;
                        int nl = Array.IndexOf(b, (byte)10);
                        bool whole = nl > 0 && b.Length > nl + 1;
                        if (whole && path.EndsWith(".cache")) { int at = nl + 1; whole = b.Length - at >= 32 && BitConverter.ToUInt32(b, at) == 0x43425844u && BitConverter.ToUInt32(b, at + 24) == (uint)(b.Length - at); }
                        if (whole && path.EndsWith(".hash")) { whole = b[nl + 1] == 0x1f && b[nl + 2] == 0x8b; }
                        if (!whole) { Partial++; if (FirstPartial == null) FirstPartial = Path.GetFileName(path) + " " + b.Length; }
                    }
                } catch { }
                Thread.Sleep(5);
            }
        }) { IsBackground = true };
        t.Start(); return t;
    }
}
"@
[WsPrepCheck]::Bin = $GameBin
[WsPrepCheck]::Install()
foreach ($name in "SharpDX", "SharpDX.D3DCompiler", "0Harmony", "VRage.Library", "VRage.Math", "VRage.Render", "VRage.Render11") {
    [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "$name.dll")) | Out-Null
}
$plugin = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $PluginDll).Path))
$all = [Reflection.BindingFlags]"Public,NonPublic,Static,Instance"
$listType = $plugin.GetType("WeatherSurfaces.ShaderList")
$keyOf = $listType.GetMethod("KeyOf", $all)

function Run-Prep([string[]]$more) {
    $arguments = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $tool, "-PluginDll", $PluginDll, "-GameBin", $GameBin, "-DataDir", $data, "-CacheDir", $cache, "-Cores", $Cores, "-Overlay", $Overlay) + $more
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $out = (& powershell @arguments 2>&1 | Out-String)
    return [pscustomobject]@{ Text = $out; Seconds = $timer.Elapsed.TotalSeconds
        State = $(if ($out -match "prepared ahead: (READY|NOT READY|FAILED)") { $Matches[1] } else { "?" })
        CheckRuns = ($out -match "check: (WOULD RUN|ran and)")
        CheckSkipped = ($out -match "check: passed before")
        Listed = $(if ($out -match "game shaders: (\d+) in the list") { [int]$Matches[1] } else { -1 })
        Ready = $(if ($out -match "(\d+) ready in the cache already") { [int]$Matches[1] } else { -1 })
        Built = $(if ($out -match "(\d+) (built now|WOULD BE BUILT)") { [int]$Matches[1] } else { -1 })
        Failed = $(if ($out -match "(\d+) would not build") { [int]$Matches[1] } else { -1 })
        Left = $(if ($out -match "(\d+) left to the game") { [int]$Matches[1] } else { -1 }) }
}

# --- 0. the list, from the game's own log ---------------------------------------------------------------------------------
Write-Host "== The game's requests, from its render log ==" -ForegroundColor Cyan
if (-not $RenderLog) {
    $RenderLog = Get-ChildItem (Join-Path $env:APPDATA "SpaceEngineers") -Filter "VRageRender-DirectX11_*.log" | Sort-Object LastWriteTime -Descending |
        Where-Object { (Select-String -LiteralPath $_.FullName -SimpleMatch "Shader was not precompiled" -List) } | Select-Object -First 1 -ExpandProperty FullName
}
$stream = New-Object IO.FileStream $RenderLog, 'Open', 'Read', 'ReadWrite'
$reader = New-Object IO.StreamReader $stream
$logText = $reader.ReadToEnd(); $reader.Dispose()
$macroType = [SharpDX.Direct3D.ShaderMacro]
$expected = @{}
$lines = New-Object Collections.Generic.List[string]
$pattern = [regex]'(?s)WARNING: Shader was not precompiled - (?<what>[^\r\n]*?) @ profile (?<profile>\w+) with defines (?<defines>.*?)\((?<name>[0-9A-F]{32})\)\r?\n'
foreach ($m in $pattern.Matches($logText)) {
    $what = $m.Groups["what"].Value
    $file = if ($what -match '^\[(?<pass>\w+)\]\[(?<material>\w+)\] (?<stage>\w+\.hlsl)$') { "Geometry\Materials\" + $Matches["material"] + "\" + $Matches["stage"] } else { $what }
    $macros = New-Object Collections.Generic.List[SharpDX.Direct3D.ShaderMacro]
    foreach ($one in [regex]::Split($m.Groups["defines"].Value, ';(?=[A-Za-z_][A-Za-z0-9_]*(?:=|;|$))')) {
        if ($one.Length -eq 0) { continue }
        $eq = $one.IndexOf("=")
        if ($eq -lt 0) { $macros.Add((New-Object SharpDX.Direct3D.ShaderMacro $one, $null)) } else { $macros.Add((New-Object SharpDX.Direct3D.ShaderMacro $one.Substring(0, $eq), $one.Substring($eq + 1))) }
    }
    $key = $keyOf.Invoke($null, [object[]]@($m.Groups["profile"].Value, $file, $macros.ToArray()))
    if ($key -and -not $expected.ContainsKey($key)) { $expected[$key] = $m.Groups["name"].Value; $lines.Add("1000000|" + $key) }
}
Write-Host ("  {0}: {1} shaders the game had to build" -f (Split-Path $RenderLog -Leaf), $lines.Count)
Expect "the log gave a list to work from" ($lines.Count -ge 10)
[IO.File]::WriteAllLines($list, $lines)
$forwardKeys = @{}; foreach ($key in $expected.Keys) { if ($key -match "RENDERING_PASS=Mg==") { $forwardKeys[$key] = 1 } }      # ("2", as the list writes it)
$forward = $forwardKeys.Count
$back = $listType.GetMethod("Read", $all).Invoke($null, [object[]]@([string]$list))
Expect "the list reads back whole (defines of several lines among them)" ($back.Count -eq $lines.Count) ("{0} of {1}" -f $back.Count, $lines.Count)

# --- 0b. the list as the game writes it ------------------------------------------------------------------------------------
Write-Host "`n== The list the game keeps (ShaderList) ==" -ForegroundColor Cyan
$root = "C:\Game\Content\Shaders\"
$listType.GetField("_root", $all).SetValue($null, $root)
$kept = Join-Path $Work "kept-list.txt"
Remove-Item $kept -ErrorAction SilentlyContinue
$today = [int]([DateTime]::UtcNow.Ticks / [TimeSpan]::TicksPerDay)
$several = "float4 position : POSITION0;\`nuint2 normal : NORMAL0;\`n"
$one = [SharpDX.Direct3D.ShaderMacro[]]@((New-Object SharpDX.Direct3D.ShaderMacro "RENDERING_PASS", "0"), (New-Object SharpDX.Direct3D.ShaderMacro "USE_VOXEL_DATA", $null), (New-Object SharpDX.Direct3D.ShaderMacro "VERTEX_COMPONENTS_DECLARATIONS", $several))
$note = $listType.GetMethod("Note", $all); $save = $listType.GetMethod("Save", $all)
[void]$note.Invoke($null, [object[]]@([string]($root + "Geometry\Materials\TriplanarSingle\Pixel.hlsl"), $one, "ps_5_0"))
[void]$note.Invoke($null, [object[]]@([string]($root + "Geometry\Materials\TriplanarSingle\Pixel.hlsl"), $one, "ps_5_0"))
[void]$note.Invoke($null, [object[]]@([string]"D:\Elsewhere\Mod\Pixel.hlsl", $one, "ps_5_0"))
[void]$save.Invoke($null, [object[]]@([string]$kept))
$read = $listType.GetMethod("Read", $all).Invoke($null, [object[]]@([string]$kept))
$first = if ($read.Count -gt 0) { $read[0] } else { $null }
$macrosBack = if ($first) { $first.GetType().GetField("Macros").GetValue($first) } else { @() }
Expect "a request is noted once, with its file, kind and defines as they were; one from outside the game's folder is not" ($read.Count -eq 1 -and $first.GetType().GetField("File").GetValue($first) -eq "Geometry\Materials\TriplanarSingle\Pixel.hlsl" -and $macrosBack.Count -eq 3 -and $macrosBack[0].Definition -eq "0" -and $null -eq $macrosBack[1].Definition -and $macrosBack[2].Definition -eq $several)
# What an earlier session left stays; what was last asked for long ago goes.
$earlier = $keyOf.Invoke($null, [object[]]@("vs_5_0", "Geometry\Materials\Standard\Vertex.hlsl", $one))
$longAgo = $keyOf.Invoke($null, [object[]]@("ps_5_0", "Geometry\Materials\Holo\Pixel.hlsl", $one))
[IO.File]::AppendAllText($kept, ("{0}|{1}`n{2}|{3}`n" -f ($today - 3), $earlier, ($today - 200), $longAgo))
[void]$note.Invoke($null, [object[]]@([string]($root + "Geometry\Materials\Glass\Pixel.hlsl"), $one, "ps_5_0"))
[void]$save.Invoke($null, [object[]]@([string]$kept))
$read = $listType.GetMethod("Read", $all).Invoke($null, [object[]]@([string]$kept))
$files = @($read | ForEach-Object { $_.GetType().GetField("File").GetValue($_) })
Expect "a later session adds to the list; what was not asked for in weeks is dropped" ($read.Count -eq 3 -and $files -contains "Geometry\Materials\Standard\Vertex.hlsl" -and $files -contains "Geometry\Materials\Glass\Pixel.hlsl" -and $files -notcontains "Geometry\Materials\Holo\Pixel.hlsl") ($files -join ", ")
Expect "no spare file is left beside the list" (@(Get-ChildItem $Work | Where-Object { $_.Name -like "kept-list.txt.?*" }).Count -eq 0)

# --- 1. the same names and texts as the game's own ------------------------------------------------------------------------
if (-not $SkipGameCache) {
    Write-Host "`n== Worked out here, found in the game's cache (read only) ==" -ForegroundColor Cyan
    $saved = $cache; $cache = $GameCache
    $r = Run-Prep @("-PlanOnly", "-Programs", "prep-check")
    $cache = $saved
    Write-Host ("  " + (($r.Text -split "`n" | Where-Object { $_ -match "game shaders:" }) -join "").Trim())
    $missed = @($r.Text -split "`n" | Where-Object { $_ -match "^\s+would " })
    $missedOther = @($missed | Where-Object { $_ -notmatch "RENDERING_PASS=2[;\]]" })
    Expect "every one outside the forward pass is in the game's cache under the name and with the text worked out here" ($r.Listed -eq $lines.Count -and $r.Ready -eq $lines.Count - $forward -and $missedOther.Count -eq 0) ("{0} of {1} found in {2:n1} s; {3} of the forward pass not, as expected with Projected Lights loaded" -f $r.Ready, $r.Listed, $r.Seconds, $missed.Count)
    if ($missedOther.Count -gt 0) { Write-Host $r.Text }
}

# --- 2. a first run into an empty cache ------------------------------------------------------------------------------------
if (-not $Quick) {
    Write-Host "`n== First run: nothing on record, an empty cache ==" -ForegroundColor Cyan
    $watcher = [WsPrepCheck]::Watch($cache)
    $first = Run-Prep @()
    [WsPrepCheck]::Stop = $true; $watcher.Join()
    Write-Host $first.Text
    Expect "the check ran and passed, and every listed shader was built" ($first.State -eq "READY" -and $first.CheckRuns -and $first.Built -eq $lines.Count -and $first.Failed -eq 0 -and $first.Left -eq 0) ("{0}: {1} built in {2:n0} s" -f $first.State, $first.Built, $first.Seconds)
    Expect "a reader of the cache folder never saw a file that was not whole" ([WsPrepCheck]::Partial -eq 0 -and [WsPrepCheck]::Looked -gt 0) ("{0} reads, {1} not whole {2}" -f [WsPrepCheck]::Looked, [WsPrepCheck]::Partial, [WsPrepCheck]::FirstPartial)
    Expect "no spare file is left in the cache folder" (@(Get-ChildItem $cache -Filter "*.tmp").Count -eq 0)
}
if ($true) {
    $names = @{}; foreach ($key in $expected.Keys) { if (-not $forwardKeys.ContainsKey($key)) { $names[$expected[$key] + "." + $key.Substring(0, $key.IndexOf("|"))] = 1 } }
    $made = @(Get-ChildItem $cache -Filter "*.cache" | ForEach-Object { $_.BaseName })
    $madeSet = @{}; foreach ($name in $made) { $madeSet[$name] = 1 }
    Expect "each is kept under the name the game gave it in its log (the forward pass apart)" (@($names.Keys | Where-Object { -not $madeSet.ContainsKey($_) }).Count -eq 0 -and $made.Count -eq $lines.Count) ("{0} files, {1} of them under the game's names" -f $made.Count, $names.Count)
    if (-not $SkipGameCache) {
        # (A compiled shader is made of named parts. The game has them built with the debugger's notes in (SPDB), and those carry a stamp that is new at
        # every build, of the same shader by the same compiler too. Everything else, the program the card runs among it, has to be the same.)
        $same = 0; $notes = 0; $differ = 0; $which = ""
        foreach ($name in $names.Keys) {
            $theirs = Join-Path $GameCache ($name + ".cache")
            if (Test-Path -LiteralPath $theirs) {
                $a = [IO.File]::ReadAllBytes((Join-Path $cache ($name + ".cache"))); $s = New-Object IO.FileStream $theirs, 'Open', 'Read', 'ReadWrite,Delete'; $b = New-Object byte[] $s.Length; [void]$s.Read($b, 0, $b.Length); $s.Dispose()
                $parts = [WsPrepCheck]::Differ($a, $b)
                if ($parts -eq "") { $same++ } elseif ($parts -eq "SPDB" -and $a.Length -eq $b.Length) { $notes++ } else { $differ++; $which = $parts }
            }
        }
        Write-Host ("  compared with those the game built itself: {0} the same in every byte, {1} the same but for the stamp in the debugger's notes, {2} different {3}" -f $same, $notes, $differ, $which)
        Expect "what was built here is the shader the game built: the same program, the same inputs and outputs, the same size" ($differ -eq 0 -and $same + $notes -eq $names.Count)
    }
}

# --- 3. nothing changed ---------------------------------------------------------------------------------------------------
Write-Host "`n== Second run: nothing changed ==" -ForegroundColor Cyan
$before = @(Get-ChildItem $cache | ForEach-Object { $_.Name + " " + $_.LastWriteTimeUtc.Ticks + " " + $_.Length }) -join "`n"
$second = Run-Prep @()
$after = @(Get-ChildItem $cache | ForEach-Object { $_.Name + " " + $_.LastWriteTimeUtc.Ticks + " " + $_.Length }) -join "`n"
Write-Host $second.Text
Expect "ready, with no check and nothing built" ($second.State -eq "READY" -and $second.CheckSkipped -and -not $second.CheckRuns -and $second.Built -eq 0 -and $second.Ready -eq $lines.Count) ("{0:n1} s" -f $second.Seconds)
Expect "in seconds" ($second.Seconds -lt 60) ("{0:n1} s, the start of PowerShell and the game's assemblies included" -f $second.Seconds)
Expect "no file of the cache was touched" ($before -eq $after)

# --- 4. what voids what ---------------------------------------------------------------------------------------------------
Write-Host "`n== What a change voids (plans only: nothing is built) ==" -ForegroundColor Cyan
$base = Run-Prep @("-PlanOnly")
Expect "unchanged: no check, nothing to build" ($base.State -eq "READY" -and $base.CheckSkipped -and $base.Built -eq 0)

# One byte of the overlay, in its code.
$text = [IO.File]::ReadAllText($Overlay)
$at = [regex]::Match($text, '(?<=[^0-9.])0\.5(?=[^0-9])')
$changedOverlay = Join-Path $Work "Overlay.changed.hlsli"
[IO.File]::WriteAllText($changedOverlay, $text.Substring(0, $at.Index) + "0.6" + $text.Substring($at.Index + 3))
$saved = $Overlay; $Overlay = $changedOverlay
$r = Run-Prep @("-PlanOnly"); $Overlay = $saved
Expect "one byte of the overlay: the check is due again" ($r.CheckRuns -and -not $r.CheckSkipped)
Expect "  and the shaders that take the overlay in are to be built again, the others not" ($r.Built -gt 0 -and $r.Ready + $r.Built -eq $lines.Count) ("{0} to build, {1} still ready" -f $r.Built, $r.Ready)

# One define of one shader.
$changedList = Join-Path $Work "GameShaders.changed.txt"
$mine = @([IO.File]::ReadAllLines($list))
$which = -1
for ($i = 0; $i -lt $mine.Count; $i++) { if ($mine[$i] -match '\|Geometry\\Materials\\Standard\\Pixel\.hlsl\|' -and $mine[$i] -notmatch 'ALPHA_MASKED') { $which = $i; break } }
$mine[$which] = $mine[$which] + ",ALPHA_MASKED"
[IO.File]::WriteAllLines($changedList, $mine)
$r = Run-Prep @("-PlanOnly", "-List", $changedList)
Expect "one define of one shader: no check, and that one shader alone is to be built" ($r.CheckSkipped -and $r.Built -eq 1 -and $r.Ready -eq $lines.Count - 1) ("{0} to build, {1} ready" -f $r.Built, $r.Ready)

# Another game: its programs.
$r = Run-Prep @("-PlanOnly", "-Programs", "another version of the game")
Expect "the game's programs are others: the check is due again" ($r.CheckRuns -and -not $r.CheckSkipped)
Expect "  and no shader is built again for that (their text is what it was)" ($r.Built -eq 0 -and $r.Ready -eq $lines.Count)

# Another game: one byte of a shader file of its own that the overlay never names and none of the listed shaders takes in.
$otherBase = Join-Path $Work "game"
if (Test-Path $otherBase) { Remove-Item $otherBase -Recurse -Force }
New-Item -ItemType Directory -Force $otherBase | Out-Null
Copy-Item (Join-Path $content "Shaders") (Join-Path $otherBase "Shaders") -Recurse
$victim = Get-ChildItem (Join-Path $otherBase "Shaders") -Recurse -Filter "Fxaa*.hlsl*" | Select-Object -First 1
if (-not $victim) { $victim = Get-ChildItem (Join-Path $otherBase "Shaders\Postprocess") -Recurse -Filter "*.hlsl" | Select-Object -First 1 }
$copyClean = Run-Prep @("-PlanOnly", "-ShadersBase", $otherBase)
Expect "a copy of the game's shader folder elsewhere, unchanged: no check, nothing to build" ($copyClean.CheckSkipped -and $copyClean.Built -eq 0) ("{0} to build" -f $copyClean.Built)
$bytes = [IO.File]::ReadAllBytes($victim.FullName); $keep = $bytes[10]; $bytes[10] = if ($keep -eq 32) { 9 } else { 32 }; [IO.File]::WriteAllBytes($victim.FullName, $bytes)
$r = Run-Prep @("-PlanOnly", "-ShadersBase", $otherBase)
Expect ("one byte of the game's " + $victim.Name + ": the check is due again") ($r.CheckRuns -and -not $r.CheckSkipped)
$bytes[10] = $keep; [IO.File]::WriteAllBytes($victim.FullName, $bytes)
$common = Join-Path $otherBase "Shaders\Common.hlsli"
[IO.File]::AppendAllText($common, "`r`nstatic const float ws_prep_check_ = 1;`r`n")
$r = Run-Prep @("-PlanOnly", "-ShadersBase", $otherBase)
Expect "one line more in the game's Common.hlsli: the check is due, and every shader that takes it in is to be built" ($r.CheckRuns -and $r.Built -gt 0) ("{0} to build, {1} ready" -f $r.Built, $r.Ready)

# Another compiler. (The part of a pass's name that stands for the compiler is the sum of the bytes of the game's d3dcompiler_47.dll, which must be
# the one loaded; here another sum stands in for another file.)
$r = Run-Prep @("-PlanOnly", "-Compiler", "another compiler")
Expect "the compiler is another: the check is due again" ($r.CheckRuns -and -not $r.CheckSkipped)
Expect "  and no shader is built again for that alone" ($r.Built -eq 0 -and $r.Ready -eq $lines.Count)

# A pass that was cut short, or belongs to another set, is not a pass.
$passDir = Join-Path $data "ShaderPass"
$pass = Get-ChildItem $passDir -Filter "*.pass" | Select-Object -First 1
$whole = [IO.File]::ReadAllText($pass.FullName)
[IO.File]::WriteAllText($pass.FullName, $whole.Substring(0, $whole.LastIndexOf("end")))
$r = Run-Prep @("-PlanOnly")
Expect "a pass file cut short: the check is due again" ($r.CheckRuns -and -not $r.CheckSkipped)
[IO.File]::WriteAllText($pass.FullName, ($whole -replace "part programs=[0-9A-F]+", "part programs=0000"))
$r = Run-Prep @("-PlanOnly")
Expect "a pass file whose recorded game is another: the check is due again" ($r.CheckRuns -and -not $r.CheckSkipped)
[IO.File]::WriteAllText($pass.FullName, ($whole -replace "part compiler=[0-9A-F]+", "part compiler=0000"))
$r = Run-Prep @("-PlanOnly")
Expect "a pass file whose recorded compiler is another: the check is due again" ($r.CheckRuns -and -not $r.CheckSkipped)
[IO.File]::WriteAllText($pass.FullName, ($whole -replace "part checks=[0-9A-F]+", "part checks=0000"))
$r = Run-Prep @("-PlanOnly")
Expect "a pass file whose recorded list of checked shaders and defines is another: the check is due again" ($r.CheckRuns -and -not $r.CheckSkipped)
[IO.File]::WriteAllText($pass.FullName, $whole)
$r = Run-Prep @("-PlanOnly")
Expect "the pass as it was: no check" ($r.CheckSkipped)

# --- 5. a damaged cache; two runs at once -----------------------------------------------------------------------------------
# (The game throws a pair of files away when one is missing or they do not belong together, and builds the shader itself. The tool has to
# mend such a place, or the wait it is there to save comes back; and two runs at once must not leave such pairs behind.)
Write-Host "`n== A damaged cache; two runs at once ==" -ForegroundColor Cyan
$whole = $cache
$cache = Join-Path $Work "ShaderCache2.damaged"
if (Test-Path $cache) { Remove-Item $cache -Recurse -Force }
Copy-Item $whole $cache -Recurse
$small = @(Get-ChildItem $cache -Filter "*.cache" | Sort-Object Length | Select-Object -First 4)
$stamp = $small[0].LastWriteTimeUtc
$bytes = [IO.File]::ReadAllBytes($small[0].FullName); $at = [int]($bytes.Length / 2); $bytes[$at] = $bytes[$at] -bxor 0x5A
[IO.File]::WriteAllBytes($small[0].FullName, $bytes); [IO.File]::SetLastWriteTimeUtc($small[0].FullName, $stamp)       # one byte, the same size and date
Remove-Item $small[1].FullName                                                                                       # half a pair, as a run stopped half way leaves it
Remove-Item ($small[2].FullName -replace "\.cache$", ".hash")
$stamp = $small[3].LastWriteTimeUtc; $bytes = [IO.File]::ReadAllBytes($small[3].FullName)
[IO.File]::WriteAllBytes($small[3].FullName, $bytes[0..([int]($bytes.Length / 2))]); [IO.File]::SetLastWriteTimeUtc($small[3].FullName, $stamp)   # cut short
$r = Run-Prep @("-PlanOnly")
Expect "a changed byte, a missing half and a file cut short are each seen as not ready" ($r.State -eq "NOT READY" -and $r.Built -eq 4 -and $r.Ready -eq $lines.Count - 4) ("{0} to build" -f $r.Built)
$r = Run-Prep @()
Expect "  and are built again and put in their place" ($r.State -eq "READY" -and $r.Built -eq 4 -and $r.Left -eq 0 -and $r.Failed -eq 0) ("{0}: {1} built, {2} left to the game" -f $r.State, $r.Built, $r.Left)
$r = Run-Prep @("-PlanOnly")
Expect "  after which all are ready" ($r.State -eq "READY" -and $r.Ready -eq $lines.Count)

$cache = Join-Path $Work "ShaderCache2.twice"
if (Test-Path $cache) { Remove-Item $cache -Recurse -Force }
New-Item -ItemType Directory -Force $cache | Out-Null
$lightList = Join-Path $Work "GameShaders.light.txt"
$light = @([IO.File]::ReadAllLines($list) | Where-Object { $_ -notmatch "Triplanar" })
[IO.File]::WriteAllLines($lightList, $light)
$arguments = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $tool, "-PluginDll", $PluginDll, "-GameBin", $GameBin, "-DataDir", $data, "-CacheDir", $cache, "-Cores", $Cores, "-Overlay", $Overlay, "-List", $lightList)
$jobs = @(1, 2 | ForEach-Object { Start-Job -ScriptBlock { param($x) (& powershell @x 2>&1 | Out-String) } -ArgumentList (, $arguments) })
$texts = @($jobs | ForEach-Object { Receive-Job $_ -Wait }); $jobs | Remove-Job
$states = @($texts | ForEach-Object { if ($_ -match "prepared ahead: (READY|NOT READY|FAILED)") { $Matches[1] } else { "?" } })
$builtEach = @($texts | ForEach-Object { if ($_ -match "(\d+) built now") { [int]$Matches[1] } else { -1 } })
Expect "two runs at once: both end ready, and each shader was built by one of them only" ($states[0] -eq "READY" -and $states[1] -eq "READY" -and $builtEach[0] + $builtEach[1] -eq $light.Count) ("{0} and {1}; {2} and {3} built of {4}" -f $states[0], $states[1], $builtEach[0], $builtEach[1], $light.Count)
$r = Run-Prep @("-PlanOnly", "-List", $lightList)
Expect "  and every pair in the cache is one the game would take" ($r.State -eq "READY" -and $r.Ready -eq $light.Count)
Expect "  and no spare file is left" (@(Get-ChildItem $cache -Filter "*.tmp").Count -eq 0)
$cache = $whole

Write-Host ""
Write-Host ("work folder: " + $Work)
if ($failed) { Write-Host "CHECKS FAILED" -ForegroundColor Red; exit 1 }
Write-Host "ALL CHECKS PASSED" -ForegroundColor Green
