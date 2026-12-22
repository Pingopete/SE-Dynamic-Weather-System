using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using HarmonyLib;
using SharpDX.Direct3D;

namespace WeatherSurfaces
{
    /// <summary>
    /// Takes the last few seconds out of a shader reload.
    ///
    /// Even with every shader already in the game's disk cache, a reload makes the render thread
    /// run each shader's source through the preprocessor again, read its cache files, and check
    /// them, about 400 times over. That was a 5 second freeze.
    ///
    /// <see cref="ShaderWarmup"/> has just pushed every one of those shaders through the game's
    /// compiler. While it does, this remembers each result in memory. For a short window after
    /// the reload is requested, the same request gets the remembered result back at once
    /// instead of doing the work again. Nothing changes on disk between the two, so the answer
    /// is the same one the game would have worked out.
    ///
    /// Outside those two short windows the patch does nothing but check a flag.
    /// </summary>
    internal static class ShaderMemo
    {
        private static readonly ConcurrentDictionary<string, byte[]> Store = new ConcurrentDictionary<string, byte[]>();

        private static volatile bool _recording;
        private static volatile bool _serving;
        private static long _serveUntil;
        private static int _hits;
        private static int _misses;

        public static bool Ready { get; private set; }

        // For the notice on the screen (ShaderNotice.cs): when the game's compiler was last asked for a shader, when it last gave one back, and when it last
        // gave one back that had taken it half a second or more (one it really built). In the stopwatch's ticks, 0 for never.
        private static long _lastStart, _lastEnd, _lastLongEnd;
        [ThreadStatic] private static long _started;
        internal static long LastStart => Interlocked.Read(ref _lastStart);
        internal static long LastEnd => Interlocked.Read(ref _lastEnd);
        internal static long LastLongEnd => Interlocked.Read(ref _lastLongEnd);

        public static bool Apply(Harmony harmony)
        {
            try
            {
                Type compiler = AccessTools.TypeByName("VRageRender.MyShaderCompiler");
                Type profile = AccessTools.TypeByName("VRageRender.MyShaderProfile");
                MethodInfo compile = compiler?.GetMethod("Compile",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null,
                    new[] { typeof(string), typeof(ShaderMacro[]), profile, typeof(string), typeof(bool) }, null);
                if (compile == null || compile.ReturnType != typeof(byte[]))
                {
                    Plugin.Log("Shader compiler entry point not found; shader reloads will take a few seconds longer.");
                    return false;
                }

                harmony.Patch(compile,
                    prefix: new HarmonyMethod(typeof(ShaderMemo), nameof(Prefix)),
                    postfix: new HarmonyMethod(typeof(ShaderMemo), nameof(Postfix)),
                    finalizer: new HarmonyMethod(typeof(ShaderMemo), nameof(Finalizer)));
                Ready = true;
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log("Shader reload shortcut not installed: " + ex.Message);
                return false;
            }
        }

        /// <summary>Start remembering results (the warm-up is about to run).</summary>
        public static void BeginRecording()
        {
            _serving = false;
            Store.Clear();
            _recording = true;
        }

        public static void EndRecording()
        {
            _recording = false;
        }

        /// <summary>The reload is being requested now: hand remembered results back for a little while.</summary>
        public static void Serve(double seconds)
        {
            _recording = false;
            Interlocked.Exchange(ref _hits, 0);
            Interlocked.Exchange(ref _misses, 0);
            Interlocked.Exchange(ref _serveUntil, Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency));
            _serving = Ready && Store.Count > 0;
        }

        /// <summary>Game thread, every update: closes the window when its time is up and says how it went.</summary>
        public static void Tick()
        {
            // Confirm selection by the game separately from offline preparation or warm-up.
            if (!_notedBloom && _normalBloomSeen && _antiBloomSeen)
            {
                _notedBloom = true;
                Plugin.Log("Bloom input guard selected for both game prefilters.");
            }

            ShaderList.Tick();
            if (!_serving || Stopwatch.GetTimestamp() < Interlocked.Read(ref _serveUntil))
                return;

            Stop();
            Plugin.Log("Shader reload: " + _hits + " shaders handed back from memory, " + _misses + " worked out afresh.");
        }

        public static void Stop()
        {
            _serving = false;
            _recording = false;
            Store.Clear();
        }

        private static volatile ShaderOverride.BloomPair _bloom;
        private static volatile bool _normalBloomSeen, _antiBloomSeen;
        private static bool _notedBloom;

        internal static bool PrepareBloom(string vanillaDir)
        {
            if (!Ready)
                return false;
            try
            {
                _normalBloomSeen = _antiBloomSeen = _notedBloom = false;
                _bloom = new ShaderOverride.BloomPair(vanillaDir);
                Plugin.Log("Bloom input guard ready for both prefilter variants.");
                return true;
            }
            catch (Exception ex)
            {
                _bloom = null;
                Plugin.Log("Bloom input guard unavailable, keeping the game shader: " + ex.Message);
                return false;
            }
        }

        private const string GlassPixelShader = @"\Geometry\Materials\Glass\Pixel.hlsl";

        // Compile(string filepath, ShaderMacro[] macros, MyShaderProfile profile, string sourceDescriptor, bool invalidateCache)
        // The profile's type is internal to the game, so the arguments are read through __args.
        //
        // The define list is changed by writing to __args[1], and ONLY that way: when a patch takes __args,
        // Harmony copies the array back over the real arguments after the patch returns, which silently undoes
        // a change made through a `ref` parameter. (That is what kept glass bare in the first build.)
        private static bool Prefix(string filepath, bool invalidateCache, object[] __args, ref byte[] __result)
        {
            _started = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref _lastStart, _started);
            ShaderMacro[] macros = __args[1] as ShaderMacro[];

            // Restrict the wrappers to their own pixel shaders. Random.hlsli is
            // shared with streaming, tone mapping and particle emission.
            try
            {
                string marker = IsGlassPixelShader(filepath) ? ShaderOverride.GlassMacro : null;
                if (filepath != null && filepath.Replace('/', '\\').EndsWith(@"\" + ShaderOverride.GrassShader, StringComparison.OrdinalIgnoreCase)
                    && __args[2]?.ToString() == "ps_5_0")
                    marker = ShaderOverride.GrassMacro;
                if (marker != null && macros != null && !HasMacro(macros, marker))
                {
                    var extended = new ShaderMacro[macros.Length + 1];
                    macros.CopyTo(extended, 0);
                    extended[macros.Length] = new ShaderMacro(marker, null);
                    macros = extended;
                    __args[1] = extended;
                }
            }
            catch
            {
            }

            // What the game asks for, as it reaches its compiler, for the list the shaders are built ahead from (ShaderList.cs).
            ShaderList.Note(filepath, macros, __args[2]);

            var bloom = _bloom;
            if (bloom != null && ShaderInstaller.Active)
            {
                byte[] guarded = bloom.Match(filepath, macros, __args[2]);
                if (guarded != null)
                {
                    if (!_recording)
                    {
                        if (macros == null || macros.Length == 0)
                            _normalBloomSeen = true;
                        else
                            _antiBloomSeen = true;
                    }
                    __result = guarded;
                    return false;
                }
            }

            if (!_serving)
                return true;

            try
            {
                if (invalidateCache)
                    return true; // the game is asking for a genuinely fresh compile

                if (Store.TryGetValue(Key(filepath, macros, __args[2]), out byte[] bytes) && bytes != null)
                {
                    Interlocked.Increment(ref _hits);
                    __result = bytes;
                    return false;
                }

                Interlocked.Increment(ref _misses);
            }
            catch
            {
                // Anything unexpected: let the game do it the normal way.
            }

            return true;
        }

        // The compiler throws when a shader will not build, and the postfix below is then never reached: without this the notice on the screen
        // would take that shader to be in hand still, for up to a minute. What was thrown goes on to the game as it was.
        private static void Finalizer(Exception __exception)
        {
            if (__exception == null)
                return;
            Interlocked.Exchange(ref _lastEnd, Stopwatch.GetTimestamp());
            _started = 0;
        }

        private static void Postfix(string filepath, ShaderMacro[] macros, object[] __args, byte[] __result)
        {
            long ended = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref _lastEnd, ended);
            if (_started != 0 && ended - _started >= Stopwatch.Frequency / 2)
                Interlocked.Exchange(ref _lastLongEnd, ended);
            _started = 0;

            if (!_recording || __result == null)
                return;

            try
            {
                Store[Key(filepath, macros, __args[2])] = __result;
            }
            catch
            {
            }
        }

        // ---- offline check of the define injection (tools/check.ps1) ------------------------------------------

        private enum ProbeProfile { vs_5_0, ps_5_0, gs_5_0 }

        // Same shape and parameter names as the game's Compile, so the very same patch methods can be put on it.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static byte[] ProbeTarget(string filepath, ShaderMacro[] macros, ProbeProfile profile, string sourceDescriptor, bool invalidateCache)
        {
            var sb = new StringBuilder();
            foreach (ShaderMacro macro in macros)
                sb.Append(macro.Name).Append(';');
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        /// <summary>
        /// Puts the real prefix and postfix on a stand-in method and calls it, to prove that each define
        /// actually reaches the patched method's arguments. Returns null when it does, otherwise what went wrong.
        /// </summary>
        internal static string ProbeInjection(Harmony harmony)
        {
            MethodInfo target = typeof(ShaderMemo).GetMethod(nameof(ProbeTarget), BindingFlags.NonPublic | BindingFlags.Static);
            harmony.Patch(target,
                prefix: new HarmonyMethod(typeof(ShaderMemo), nameof(Prefix)),
                postfix: new HarmonyMethod(typeof(ShaderMemo), nameof(Postfix)));
            try
            {
                var macros = new[] { new ShaderMacro("RENDERING_PASS", 5) };
                string glass = Encoding.ASCII.GetString(ProbeTarget(@"C:\Game\Content\Shaders\Geometry\Materials\Glass\Pixel.hlsl", macros, ProbeProfile.ps_5_0, "glass", false));
                string holo = Encoding.ASCII.GetString(ProbeTarget(@"C:\Game\Content\Shaders\Geometry\Materials\Holo\Pixel.hlsl", macros, ProbeProfile.ps_5_0, "holo", false));
                string vertex = Encoding.ASCII.GetString(ProbeTarget(@"C:\Game\Content\Shaders\Geometry\Materials\Glass\Vertex.hlsl", macros, ProbeProfile.vs_5_0, "glass vs", false));

                if (glass != "RENDERING_PASS;" + ShaderOverride.GlassMacro + ";")
                    return "the glass pixel shader was compiled with [" + glass + "]";
                if (holo != "RENDERING_PASS;" || vertex != "RENDERING_PASS;")
                    return "another shader was given the glass define: [" + holo + "] [" + vertex + "]";
                const string grass = @"C:\Game\Content\Shaders\Foliage\Foliage.hlsl";
                if (Encoding.ASCII.GetString(ProbeTarget(grass, Array.Empty<ShaderMacro>(), ProbeProfile.ps_5_0, "grass", false)) != ShaderOverride.GrassMacro + ";"
                    || ProbeTarget(grass, Array.Empty<ShaderMacro>(), ProbeProfile.gs_5_0, "grass gs", false).Length != 0)
                    return "the grass marker must reach only the pixel shader";
                if (macros.Length != 1)
                    return "the caller's own define list was altered";
                return null;
            }
            finally
            {
                harmony.Unpatch(target, HarmonyPatchType.All, harmony.Id);
            }
        }

        internal static bool IsGlassPixelShader(string filepath)
        {
            return filepath != null && filepath.Replace('/', '\\').EndsWith(GlassPixelShader, StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasMacro(ShaderMacro[] macros, string marker)
        {
            foreach (ShaderMacro macro in macros)
            {
                if (macro.Name == marker)
                    return true;
            }

            return false;
        }

        private static string Key(string filepath, ShaderMacro[] macros, object profile)
        {
            var sb = new StringBuilder(256);
            sb.Append(Path.GetFullPath(filepath).ToLowerInvariant()).Append('|').Append(profile).Append('|');
            if (macros != null)
            {
                foreach (ShaderMacro macro in macros)
                    sb.Append(macro.Name).Append('=').Append(macro.Definition).Append(';');
            }

            return sb.ToString();
        }
    }
}
