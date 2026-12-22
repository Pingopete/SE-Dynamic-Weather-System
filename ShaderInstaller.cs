using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using VRage.FileSystem;

namespace WeatherSurfaces
{
    /// <summary>
    /// Publishes the shader override and points the game's shader compiler at it.
    /// The compiler searches its include folders last-to-first, so appending ours makes our
    /// copies of the two patched files win while every other file still comes from the game.
    ///
    /// Checking a new override means compiling the game's terrain shaders, which takes tens of
    /// seconds, so that part runs on a background thread. Until it finishes the game keeps
    /// whatever it had: vanilla on a first start, the previous override after a hot reload.
    /// </summary>
    internal static class ShaderInstaller
    {
        /// <summary>True while a validated override is in the compiler's include list.</summary>
        public static bool Active { get; private set; }

        /// <summary>True while a new override is being checked or the game's shader cache is being filled, in the background.</summary>
        public static bool Checking => _pending != null || _warming != null;

        /// <summary>The two halves of <see cref="Checking"/>, for the notice on the screen (ShaderNotice.cs), which shows how far each has got.</summary>
        internal static bool CheckRunning => _pending != null;
        internal static bool WarmRunning => _warming != null;

        /// <summary>What the background work is doing right now, for the menu.</summary>
        public static string Phase => _pending != null ? "Checking the new overlay shader in the background..."
            : _warming != null ? "Overlay passed; preparing the game's shaders in the background..." : null;

        public static string DataDir => Path.Combine(MyFileSystem.UserDataPath, "WeatherSurfaces");
        public static string LiveDir => Path.Combine(DataDir, "ShaderOverride");

        /// <summary>Optional hand-edited overlay used instead of the built-in one, for tuning with /ws reload.</summary>
        public static string DevOverlayPath => Path.Combine(DataDir, "Overlay.dev.hlsli");

        private sealed class Result
        {
            public bool Ok;
            public string Log;
            public ShaderOverride.Plan Plan;
        }

        private static Task<Result> _pending;
        private static Task<ShaderWarmup.Outcome> _warming;
        private static List<KeyValuePair<string, string>> _previousFiles;
        private static bool _wasActive;
        private static bool _reloadWhenReady;
        private static bool _usingDevOverlay;

        /// <summary>Which set of shader files is in the folder the game compiles from (what the last check found or published).</summary>
        public static string Fingerprint { get; private set; }

        // Which set the game itself last reloaded its shaders with. It is kept for as long as the game runs: a hot reload of
        // the plugin does not lose it, since it goes across with the rest of the hand-over (Leave and Arrive, below).
        private static string _loaded;

        /// <summary>To be called whenever the game is asked to reload its shaders: it now has the set that is in the folder.</summary>
        public static void NoteLoaded()
        {
            _loaded = Fingerprint;
        }

        /// <summary>On unload: leaves for the next copy of the plugin which set the game last loaded.</summary>
        public static void Leave()
        {
            if (_loaded != null)
                ReloadRecord.Leave("shaders loaded", _loaded);
            ShaderList.Flush();     // (the game's shader requests of this session, for the build that prepares them ahead)
        }

        /// <summary>On load, before the folder is looked at: takes up what the copy before left. (It belongs to the game as it runs, not to a world.)</summary>
        public static void Arrive()
        {
            _loaded = ReloadRecord.Take("shaders loaded", false) as string;
        }

        /// <summary>
        /// True if the game has not reloaded its shaders since the set in the folder was put there. That happens when the plugin
        /// is hot reloaded while a new set is still being checked: the files get published, but the reload that should follow is
        /// lost with the old copy of the plugin, and the next copy finds the folder current and does nothing. The game then goes
        /// on drawing with the shaders of the build before, for as long as it runs.
        /// </summary>
        public static bool GameIsBehind => Fingerprint != null && !string.Equals(_loaded, Fingerprint, StringComparison.Ordinal);

        internal static bool CanTestMaterials => Active && Fingerprint != null && !Checking && !GameIsBehind && !_usingDevOverlay;

        /// <summary>
        /// Starts installing the current overlay. Returns true when the override on disk was already
        /// current and is now active; otherwise the check runs in the background and <see cref="Poll"/>
        /// reports when it is done.
        /// </summary>
        /// <param name="reloadWhenReady">Ask for a shader reload when a new override goes live.</param>
        public static bool Begin(bool reloadWhenReady, out string message)
        {
            if (_pending != null || _warming != null)
            {
                message = "A shader check is already running.";
                return false;
            }

            string vanillaDir = Path.Combine(MyFileSystem.ShadersBasePath, "Shaders");
            string liveDir = LiveDir;
            _usingDevOverlay = File.Exists(DevOverlayPath);
            string overlay = _usingDevOverlay ? File.ReadAllText(DevOverlayPath) : ReadEmbeddedOverlay();

            ShaderOverride.Plan plan = ShaderOverride.Prepare(vanillaDir, liveDir, overlay, out string log);
            if (plan == null)
            {
                message = "Shader override rejected" + (Active ? " (previous version kept)" : "") + ": " + log;
                Plugin.Log(message);
                return false;
            }

            // The bloom variants only exist in memory. Include them in the reload
            // decision without invalidating the on-disk material override.
            Fingerprint = plan.Fingerprint + (ShaderMemo.PrepareBloom(vanillaDir) ? "/bloom1" : "");
            if (plan.AlreadyLive)
            {
                SetIncludeFolder(true);
                Active = true;
                message = (_usingDevOverlay ? "Using Overlay.dev.hlsli. " : "") + "Override already validated; nothing to do.";
                Plugin.Log(message);
                return true;
            }

            _reloadWhenReady = reloadWhenReady;
            _pending = Task.Run(() =>
            {
                var result = new Result { Plan = plan };
                try
                {
                    result.Ok = ShaderPass.Check(vanillaDir, liveDir, plan, out result.Log);
                }
                catch (Exception ex)
                {
                    result.Ok = false;
                    result.Log = ex.ToString();
                }

                return result;
            });

            message = "Checking the new overlay shader in the background; it goes live when the check passes.";
            Diag.Mark("shaders: background check started");
            Plugin.Log(message);
            return false;
        }

        /// <summary>
        /// Game thread, every update. Moves the background work along:
        ///   check passed  -> publish the files and start filling the game's shader cache;
        ///   cache filled  -> return true: the game's shaders should now be reloaded.
        /// <paramref name="message"/> is set when there is something worth telling the player.
        /// </summary>
        public static bool Poll(out string message)
        {
            message = null;

            Task<Result> pending = _pending;
            if (pending != null && pending.IsCompleted)
            {
                _pending = null;
                Result result = pending.Status == TaskStatus.RanToCompletion ? pending.Result : new Result { Log = "the check did not complete" };

                if (!result.Ok)
                {
                    // The live files are untouched, so an override that was already active keeps working.
                    message = "Shader override rejected" + (Active ? " (previous version kept)" : "") + ":\n" + (result.Log ?? "").Trim();
                    Diag.Mark("shaders: check FAILED");
                    Plugin.Log(message);
                    return false;
                }

                Plugin.Log((_usingDevOverlay ? "Using Overlay.dev.hlsli. " : "") + (result.Log ?? "").Trim());

                // Keep what was live, in case the game's own shaders turn out not to compile with the new files.
                _previousFiles = ReadLiveFiles(result.Plan);
                _wasActive = Active;

                ShaderOverride.Publish(LiveDir, result.Plan);
                SetIncludeFolder(true);
                Active = true;

                Diag.Mark("shaders: check passed, files published; filling the game's shader cache");
                ShaderMemo.BeginRecording();
                _warming = Task.Run(() => ShaderWarmup.Run());
                return false;
            }

            Task<ShaderWarmup.Outcome> warming = _warming;
            if (warming == null || !warming.IsCompleted)
                return false;

            _warming = null;
            ShaderMemo.EndRecording();
            ShaderWarmup.Outcome outcome = warming.Status == TaskStatus.RanToCompletion
                ? warming.Result
                : new ShaderWarmup.Outcome { Failed = 1, FirstError = "the shader cache step did not complete" };

            string seconds = outcome.Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            if (outcome.Failed > 0)
            {
                ShaderMemo.Stop();
                ShaderPass.Void(LiveDir, Fingerprint);      // (whatever passed it before: the game's own shaders say otherwise)
                // Reloading now would make the game hit the same failure on its render thread, which is fatal.
                Restore();
                message = "New overlay not applied: " + outcome.Failed + " of the game's " + outcome.Total
                    + " shaders did not compile with it (first: " + outcome.FirstError + "). Previous version kept.";
                Diag.Mark("shaders: cache fill FAILED after " + seconds + " s");
                Plugin.Log(message);
                return false;
            }

            _previousFiles = null;
            if (outcome.Skipped != null)
            {
                message = "Could not prepare the game's shaders ahead of time (" + outcome.Skipped + "), so the reload may freeze the game for a while.";
                Diag.Mark("shaders: cache fill skipped");
            }
            else
            {
                message = "Prepared " + outcome.Total + " game shaders in " + seconds + " s.";
                Diag.Mark("shaders: cache filled (" + outcome.Total + " shaders, " + seconds + " s)");
            }

            Plugin.Log(message);
            return _reloadWhenReady;
        }

        private static List<KeyValuePair<string, string>> ReadLiveFiles(ShaderOverride.Plan plan)
        {
            var files = new List<KeyValuePair<string, string>>();
            try
            {
                foreach (KeyValuePair<string, string> file in plan.Files)
                {
                    string path = Path.Combine(LiveDir, file.Key);
                    files.Add(new KeyValuePair<string, string>(file.Key, File.Exists(path) ? File.ReadAllText(path) : null));
                }
            }
            catch
            {
                return null;
            }

            return files;
        }

        // Puts back the files that were live before the last publish, or takes the override out
        // entirely if there was nothing usable before.
        private static void Restore()
        {
            try
            {
                bool complete = _previousFiles != null && _wasActive;
                if (complete)
                {
                    foreach (KeyValuePair<string, string> file in _previousFiles)
                    {
                        if (file.Value == null)
                        {
                            complete = false;
                            break;
                        }
                    }
                }

                if (complete)
                {
                    foreach (KeyValuePair<string, string> file in _previousFiles)
                        File.WriteAllText(Path.Combine(LiveDir, file.Key), file.Value);
                }
                else
                {
                    SetIncludeFolder(false);
                    Active = false;
                }

                // Whatever is on disk now no longer matches its marker, so it is checked afresh next time.
                string marker = Path.Combine(LiveDir, "validated.sha1");
                if (File.Exists(marker))
                    File.Delete(marker);
            }
            catch (Exception ex)
            {
                Plugin.Log("Could not restore the previous shader override: " + ex.Message);
            }

            _previousFiles = null;
        }

        public static void Uninstall()
        {
            try
            {
                SetIncludeFolder(false);
            }
            catch (Exception ex)
            {
                Plugin.Log("Could not remove the shader include folder: " + ex.Message);
            }

            Active = false;
        }

        private static void SetIncludeFolder(bool enabled)
        {
            Type compiler = AccessTools.TypeByName("VRageRender.MyShaderCompiler");
            PropertyInfo includes = AccessTools.Property(compiler, "Includes");
            FieldInfo field = AccessTools.Field(compiler, "m_includes");
            if (includes == null || field == null)
                throw new InvalidOperationException("MyShaderCompiler include list not found; the game's render code has changed.");

            // Reading the property makes the game create its default list first.
            var current = (IEnumerable<string>)includes.GetValue(null, null);
            var updated = new List<string>();
            foreach (string dir in current)
            {
                if (!string.Equals(dir, LiveDir, StringComparison.OrdinalIgnoreCase))
                    updated.Add(dir);
            }

            if (enabled)
                updated.Add(LiveDir);

            // Swap in a new list rather than editing the one the render thread may be reading.
            field.SetValue(null, updated);
        }

        private static string ReadEmbeddedOverlay()
        {
            using (Stream stream = typeof(ShaderInstaller).Assembly.GetManifestResourceStream("Overlay.hlsli"))
            {
                if (stream == null)
                    throw new InvalidOperationException("Embedded Overlay.hlsli is missing from the plugin.");

                using (var reader = new StreamReader(stream))
                    return reader.ReadToEnd();
            }
        }
    }
}
