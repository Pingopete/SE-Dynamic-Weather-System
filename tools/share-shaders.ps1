# Dot-sourced by whatever builds shaders (warm-shaders.ps1, prep-game-shaders.ps1, storm-check.ps1, splash-check.ps1), so that two programs that run at the same time, in
# different copies too, never build the same shader twice: the second waits for the first and reads what it made. Works with any build of the plugin: its own methods are
# wrapped from here (Harmony), nothing in it is changed.
#
#   . (Join-Path $PSScriptRoot "share-shaders.ps1"); Share-Shaders $plugin $GameBin                                   # the plugin's own shaders (ShaderBin)
#   Share-Shaders $plugin $GameBin -CacheDir <folder> -LiveCacheDir <folder>                                          # and the game's (ShaderPrep), and the passes of the overlay's check
#   Told-Shared                                                                                                       # one line: how many were waited for, how many were read from another
#
# What a shader is known by. The plugin's own: the name ShaderBin keeps it under, a sum of its kind, its entry and its whole text (it has no includes left in it, and is built without defines
# or flags). The game's: the name the game's own code gives it, a sum of the text with every include and define worked out, and its kind; and the plugin compares that whole text, letter by
# letter, before it takes one. A pass of the check: the plugin's own name for it, made from the shader files, the list of what is checked, the game and the compiler.
# Another compiler or another version of the game has a part of the pool of its own.
#
# The pool: the folder shader-pool in WS-night, found by going up from this script; none is found, or $env:WS_SHADER_POOL is 0: then only the waiting, within one folder. It may be deleted at any time.
function Find-ShaderPool {
    if ($env:WS_SHADER_POOL -eq '0') { return "" }
    if ($env:WS_SHADER_POOL) { return $env:WS_SHADER_POOL }
    for ($d = $PSScriptRoot; $d; $d = Split-Path $d -Parent) { if (Test-Path (Join-Path $d "WS-night")) { return Join-Path $d "WS-night\shader-pool" } }
    return ""
}

$script:ShareText = @'
using System; using System.IO; using System.Reflection; using System.Security.Cryptography; using System.Threading; using HarmonyLib;
public static class WsShareShaders {
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    static MethodInfo pathOf; static FieldInfo deep; static string own, game, passes, cacheDir, liveCache;
    public static int Waited, Read, GameRead, PassRead;
    [ThreadStatic] static Mutex held;

    public static string Install(Assembly plugin, string bin, string pool, string cache, string live) {
        try {
            if (!string.IsNullOrEmpty(pool)) {
                string sum;
                using (SHA1 sha = SHA1.Create()) {
                    byte[] a = sha.ComputeHash(File.ReadAllBytes(Path.Combine(bin, "d3dcompiler_47.dll"))), b = sha.ComputeHash(File.ReadAllBytes(Path.Combine(bin, "VRage.Render11.dll")));
                    sum = BitConverter.ToString(a, 0, 4).Replace("-", "") + BitConverter.ToString(b, 0, 4).Replace("-", "");
                }
                own = Directory.CreateDirectory(Path.Combine(pool, sum, "own")).FullName;
                game = Directory.CreateDirectory(Path.Combine(pool, sum, "game")).FullName;
                passes = Directory.CreateDirectory(Path.Combine(pool, sum, "pass")).FullName;
            }
            var harmony = new Harmony("weather-surfaces.share-shaders");
            Type t = plugin.GetType("WeatherSurfaces.ShaderBin");
            pathOf = t == null ? null : t.GetMethod("PathOf", All); deep = t == null ? null : t.GetField("_deep", All);
            MethodInfo compile = t == null ? null : t.GetMethod("Compile", All, null, new[] { typeof(string), typeof(string), typeof(string) }, null);
            if (pathOf == null || deep == null || compile == null) return "this build's ShaderBin is not laid out as expected: nothing is shared";
            harmony.Patch(compile, new HarmonyMethod(typeof(WsShareShaders), "Before"), null, null, new HarmonyMethod(typeof(WsShareShaders), "After"));
            if (string.IsNullOrEmpty(cache) || own == null) return null;
            cacheDir = Full(cache); liveCache = string.IsNullOrEmpty(live) || Full(live) == cacheDir ? null : Full(live);
            Type prep = plugin.GetType("WeatherSurfaces.ShaderPrep"), pass = plugin.GetType("WeatherSurfaces.ShaderPass");
            MethodInfo present = prep == null ? null : prep.GetMethod("Present", All), use = pass == null ? null : pass.GetMethod("TryUse", All), write = pass == null ? null : pass.GetMethod("Write", All);
            if (present == null || use == null || write == null) return "this build's ShaderPrep is not laid out as expected: the game's shaders are not shared";
            harmony.Patch(present, new HarmonyMethod(typeof(WsShareShaders), "PresentBefore"), new HarmonyMethod(typeof(WsShareShaders), "PresentAfter"));
            harmony.Patch(use, new HarmonyMethod(typeof(WsShareShaders), "PassBefore"));
            harmony.Patch(write, null, new HarmonyMethod(typeof(WsShareShaders), "PassAfter"));
            return null;
        } catch (Exception e) { return "nothing is shared: " + e.GetBaseException().Message; }
    }

    static string Full(string dir) { return Path.GetFullPath(dir).TrimEnd('\\', '/').ToLowerInvariant(); }

    // ---- the plugin's own ----------------------------------------------------------------------------------------
    // Only on the thread that is about to call the compiler (ShaderBin starts one with a deep stack where it has to, and the call that waits for it must not hold the claim).
    public static void Before(string source, string entry, string profile) {
        try {
            if (held != null || !(bool)deep.GetValue(null)) return;
            string path = (string)pathOf.Invoke(null, new object[] { source, entry, profile });
            if (File.Exists(path) || Fetch(path)) return;
            var claim = new Mutex(false, "WeatherSurfacesShader-" + Path.GetFileNameWithoutExtension(path));
            bool got = false;
            try {
                got = claim.WaitOne(0);
                if (!got) { Interlocked.Increment(ref Waited); got = claim.WaitOne(TimeSpan.FromMinutes(20)); }     // (one that takes longer has gone wrong: then it is built here as well)
            } catch (AbandonedMutexException) { got = true; }       // (whoever was at it was stopped)
            if (!got) { claim.Dispose(); return; }
            held = claim;
            if (!File.Exists(path)) Fetch(path);
        } catch { }
    }

    public static void After(string source, string entry, string profile) {
        Mutex claim = held;
        if (claim == null) return;
        held = null;
        try {
            string path = (string)pathOf.Invoke(null, new object[] { source, entry, profile });
            if (own != null && Whole(path)) {
                // (One in the pool that is cut off, after the computer went down say, makes way: it was left there for good, and everybody built that shader anew.)
                string there = Path.Combine(own, Path.GetFileName(path));
                if (File.Exists(there) && !Whole(there)) File.Delete(there);
                Put(path, there);
            }
        } catch { }
        finally { try { claim.ReleaseMutex(); claim.Dispose(); } catch { } }
    }

    static bool Fetch(string path) {
        if (own == null) return false;
        string there = Path.Combine(own, Path.GetFileName(path));
        if (!Whole(there) || !Put(there, path)) return false;
        Interlocked.Increment(ref Read);
        return true;
    }

    static bool Whole(string path) {
        if (!File.Exists(path)) return false;
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
            var head = new byte[28];
            return f.Read(head, 0, 28) == 28 && BitConverter.ToUInt32(head, 0) == 0x43425844u && BitConverter.ToUInt32(head, 24) == f.Length;
        }
    }

    // By a rename from a copy beside it: nobody ever sees half a file. What is there already stays.
    static bool Put(string from, string to) {
        if (File.Exists(to)) return true;
        string spare = to + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
        try { File.Copy(from, spare); File.Move(spare, to); }
        catch { }
        finally { try { if (File.Exists(spare)) File.Delete(spare); } catch { } }
        return File.Exists(to);
    }

    // ---- the game's, and the passes --------------------------------------------------------------------------------
    // The plugin asks here whether its cache has a shader. If the cache has neither of its two files and another has them, they are copied in first; then the plugin looks at them itself (the whole text, the sum).
    public static void PresentBefore(string dir, string name, string profile) {
        try {
            if (Full(dir) != cacheDir) return;
            string a = name + "." + profile + ".cache", b = name + "." + profile + ".hash";
            if (File.Exists(Path.Combine(dir, a)) || File.Exists(Path.Combine(dir, b))) return;
            foreach (string from in new[] { game, liveCache })
                if (from != null && File.Exists(Path.Combine(from, a)) && File.Exists(Path.Combine(from, b))) {
                    Directory.CreateDirectory(dir);
                    if (Put(Path.Combine(from, b), Path.Combine(dir, b)) && Put(Path.Combine(from, a), Path.Combine(dir, a))) Interlocked.Increment(ref GameRead);
                    return;
                }
        } catch { }
    }

    public static void PresentAfter(string dir, string name, string profile, bool __result) {
        try {
            if (!__result || liveCache == null || Full(dir) != cacheDir) return;       // (what is in the player's own cache can be read there)
            foreach (string kind in new[] { ".hash", ".cache" }) Put(Path.Combine(dir, name + "." + profile + kind), Path.Combine(game, name + "." + profile + kind));
        } catch { }
    }

    // Only the one pass that is asked for. (All of them were copied: the folder keeps the newest forty, so those of the player's own earlier builds would have been thrown out for passes of the test copies.)
    static string NameOfPass(object plan) { return (string)plan.GetType().GetField("Fingerprint", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(plan) + ".pass"; }

    public static void PassBefore(string passDir, object plan) {
        try {
            string name = NameOfPass(plan), from = Path.Combine(passes, name), to = Path.Combine(passDir, name);
            if (File.Exists(to) || !File.Exists(from)) return;
            Directory.CreateDirectory(passDir);
            if (Put(from, to)) PassRead++;
        } catch { }
    }

    public static void PassAfter(string passDir, object plan) {
        try { string name = NameOfPass(plan); if (File.Exists(Path.Combine(passDir, name))) Put(Path.Combine(passDir, name), Path.Combine(passes, name)); } catch { }
    }
}
'@

function Share-Shaders($plugin, [string]$GameBin, [string]$CacheDir = "", [string]$LiveCacheDir = "") {
    try {
        [string]$pool = Find-ShaderPool        # (typed: reflection takes no string that PowerShell has wrapped)
        $harmony = [Reflection.Assembly]::LoadFrom((Join-Path $GameBin "0Harmony.dll")).Location
        # (Compiled once and kept in the pool under a sum of its text: compiling it takes half a second, and every picture would wait for it.)
        $kept = ""
        if ($pool) {
            $sha = [Security.Cryptography.SHA1]::Create(); $sum = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($script:ShareText)), 0, 6).Replace("-", "")
            [IO.Directory]::CreateDirectory($pool) | Out-Null
            $kept = Join-Path $pool "share-$sum.dll"
        }
        if ($kept -and -not (Test-Path $kept)) {
            $spare = Join-Path $pool ("share-$sum-" + [Guid]::NewGuid().ToString("N").Substring(0, 6) + ".tmp.dll")
            Add-Type -TypeDefinition $script:ShareText -ReferencedAssemblies $harmony, "System.Core" -OutputAssembly $spare
            try { [IO.File]::Move($spare, $kept) } catch { Remove-Item $spare -ErrorAction SilentlyContinue }
        }
        if ($kept) { [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($kept)) | Out-Null } else { Add-Type -TypeDefinition $script:ShareText -ReferencedAssemblies $harmony, "System.Core" }
        $script:Shared = ([AppDomain]::CurrentDomain.GetAssemblies() | ForEach-Object { $_.GetType("WsShareShaders") } | Where-Object { $_ } | Select-Object -First 1)
        $wrong = $script:Shared.GetMethod("Install").Invoke($null, [object[]]@($plugin.PSObject.BaseObject, $GameBin, $pool, $CacheDir, $LiveCacheDir))
        if ($wrong) { Write-Host "(shaders: $wrong)" }
    } catch { Write-Host "(shaders: nothing is shared: $($_.Exception.GetBaseException().Message))" }
}

function Told-Shared {
    if (-not $script:Shared) { return }
    $n = "Waited", "Read", "GameRead", "PassRead" | ForEach-Object { $script:Shared.GetField($_).GetValue($null) }
    "shared: {0} of the plugin's own were being built by another run and were waited for; read from the pool: {1} of the plugin's own, {2} of the game's, {3} passes of the check" -f $n
}
