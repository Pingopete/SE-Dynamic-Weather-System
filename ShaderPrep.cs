using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using HarmonyLib;
using SharpDX.Direct3D;
using VRage.FileSystem;

namespace WeatherSurfaces
{
    /// <summary>
    /// Run when the plugin is built, outside the game (tools\prep-game-shaders.ps1), before the new plugin is put where
    /// the game reads it. Does ahead what the game otherwise does after it has loaded the new plugin, while the player
    /// waits with the old shaders (or none) on the screen:
    ///
    ///   1. the check of the new overlay (ShaderOverride.Validate), unless this very set has passed before; the pass is
    ///      written down (ShaderPass) and the game finds it;
    ///   2. the game's own shaders, as this player's game asks for them (ShaderList), built against the new overlay
    ///      and put into the game's shader cache.
    ///
    /// The second is done by the game's own compiler code, called here: its preprocessor, its name for the result, its
    /// call of the compiler, its file format. It is told to keep its results in a scratch folder; from there the two
    /// files of each shader are copied beside their place in the game's cache and moved into it by a rename, so the game,
    /// if it is running, never sees half a file. A shader the cache already has is not built and not touched.
    ///
    /// Nothing here can put a wrong shader on the screen. The game takes a shader from its cache only when the whole
    /// text it has just worked out for itself, every included file and define expanded, is the text stored with it,
    /// and the stored sum fits the shader. Anything else is a miss, and the game builds it as it always did.
    ///
    /// The folder the game compiles from (ShaderOverride) is never written here: publishing stays in the game.
    /// </summary>
    internal static class ShaderPrep
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private sealed class Job
        {
            public ShaderList.Entry Entry;
            public string Path;
            public object Profile;
            public int Weight;
            public string State;        // ready, built, failed, left
            public string Note;
            public long Ms;
        }

        /// <summary>
        /// `gameBin`: the game's Bin64. `dataDir`: the plugin's folder in the game's data folder (the pass is written there; the list and the
        /// live override are read there). `cacheDir`: the game's ShaderCache2. `overlayPath`: an overlay to use instead of the plugin's own
        /// (null: the plugin's, or Overlay.dev.hlsli if the player has one, as in the game). `listPath`: null for the game's own list.
        /// `shadersBase`: null for the game's Content (the folder that holds Shaders). `planOnly`: say what would be done, and do none of it.
        /// The first line of what comes back is READY, NOT READY or FAILED.
        /// </summary>
        public static string Run(string gameBin, string dataDir, string cacheDir, string overlayPath, string listPath, string shadersBase, int workers, bool planOnly)
        {
            string result = null;
            var thread = new Thread(() =>
            {
                // One preparation at a time on this machine (two builds begun close together, say). Two at once would each build every
                // shader, and could leave the two files of one shader in the cache from different builds, which the game then throws away.
                // The second waits for the first and then finds the work done. (A first one that was killed gives its turn up.)
                Mutex turn = null;
                bool mine = false;
                try
                {
                    if (!planOnly)
                    {
                        turn = new Mutex(false, "WeatherSurfaces.ShaderPrep");
                        try
                        {
                            mine = turn.WaitOne(TimeSpan.FromMinutes(45));
                        }
                        catch (AbandonedMutexException)
                        {
                            mine = true;
                        }
                    }

                    result = Work(gameBin, dataDir, cacheDir, overlayPath, listPath, shadersBase, Math.Max(1, workers), planOnly);
                }
                catch (Exception ex)
                {
                    result = "FAILED\n" + ex;
                }
                finally
                {
                    try
                    {
                        if (mine)
                            turn.ReleaseMutex();
                        turn?.Dispose();
                    }
                    catch
                    {
                    }
                }
            }, 64 * 1024 * 1024) { Name = "WS shader prep" };
            thread.Start();
            thread.Join();
            return result;
        }

        private static string Work(string gameBin, string dataDir, string cacheDir, string overlayPath, string listPath, string shadersBase, int workers, bool planOnly)
        {
            var report = new StringBuilder();
            var watch = Stopwatch.StartNew();
            string content = Path.Combine(Path.GetDirectoryName(gameBin.TrimEnd('\\', '/')), "Content");
            string scratch = Path.Combine(Path.GetTempPath(), "ws-prep-" + Guid.NewGuid().ToString("N").Substring(0, 10));
            try
            {
                // The game's file system, told that its data folder is the scratch one: whatever the game's code writes goes there.
                Directory.CreateDirectory(scratch);
                try
                {
                    MyFileSystem.Init(content, Path.Combine(scratch, "user"), "Mods", shadersBase);
                }
                catch (InvalidOperationException)
                {
                    return "FAILED\nThis is to be run outside the game only.";
                }

                string vanillaDir = Path.Combine(MyFileSystem.ShadersBasePath, "Shaders");
                string liveDir = Path.Combine(dataDir, "ShaderOverride");
                string devOverlay = Path.Combine(dataDir, "Overlay.dev.hlsli");
                string overlay = overlayPath != null ? File.ReadAllText(overlayPath) : File.Exists(devOverlay) ? File.ReadAllText(devOverlay) : ReadEmbedded();

                // ---- 1. the check -------------------------------------------------------------------------------
                string staged = Path.Combine(scratch, "override");
                ShaderPass.OwnFolder = staged;
                ShaderOverride.Plan plan = ShaderOverride.Prepare(vanillaDir, liveDir, overlay, out string log);
                if (plan == null)
                    return "FAILED\n" + log;

                report.AppendLine("set " + plan.Fingerprint);
                bool passed;
                if (plan.AlreadyLive)
                {
                    passed = true;
                    report.AppendLine("check: this set is the one the game has now, checked and published");
                }
                else if (ShaderPass.TryUse(ShaderPass.FolderFor(liveDir), plan, out log))
                {
                    passed = true;
                    report.AppendLine("check: passed before, not run again");
                }
                else if (planOnly)
                {
                    passed = false;
                    report.AppendLine("check: WOULD RUN (no pass on record for this set)");
                }
                else
                {
                    ShaderOverride.Workers = Math.Max(1, workers - 1);
                    var timer = Stopwatch.StartNew();
                    passed = ShaderPass.Check(vanillaDir, Path.Combine(scratch, "check"), ShaderPass.FolderFor(liveDir), plan, "when the plugin was built", out log);
                    report.AppendLine("check: " + (passed ? "ran and passed" : "ran and FAILED") + " in " + Seconds(timer));
                    report.AppendLine(Indent(log));
                    if (!passed)
                        return "FAILED\n" + report;
                }

                // ---- 2. the game's shaders ----------------------------------------------------------------------
                listPath = listPath ?? Path.Combine(dataDir, ShaderList.FileName);
                if (!File.Exists(listPath))
                {
                    report.AppendLine("game shaders: no list yet (" + listPath + "). The game writes it while it runs with this plugin; until then it builds them itself, as before.");
                    return "NOT READY\n" + report;
                }

                foreach (KeyValuePair<string, string> file in plan.Files)
                {
                    string path = Path.Combine(staged, file.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, file.Value);
                }

                Type compiler = AccessTools.TypeByName("VRageRender.MyShaderCompiler");
                Type cache = AccessTools.TypeByName("VRage.Render11.Shader.MyShaderCache");
                Type profileType = AccessTools.TypeByName("VRageRender.MyShaderProfile");
                MethodInfo preprocess = compiler?.GetMethod("PreprocessShader", All, null, new[] { typeof(string), typeof(ShaderMacro[]), typeof(string).MakeByRefType() }, null);
                MethodInfo nameOf = cache?.GetMethod("GetShaderHash", All, null, new[] { typeof(string), profileType }, null);
                MethodInfo compile = compiler?.GetMethod("Compile", All, null, new[]
                {
                    typeof(string), typeof(ShaderMacro[]), profileType, typeof(string), typeof(bool), typeof(bool),
                    typeof(bool).MakeByRefType(), typeof(string).MakeByRefType(), typeof(string).MakeByRefType(), typeof(bool), typeof(bool),
                }, null);
                FieldInfo includes = compiler?.GetField("m_includes", All);
                PropertyInfo shadersPath = compiler?.GetProperty("ShadersPath", All);
                if (preprocess == null || nameOf == null || compile == null || includes == null || shadersPath == null)
                    return "NOT READY\n" + report + "game shaders: the game's compiler is not laid out as expected, so nothing was built ahead. The game builds them itself, as before.\n";

                string gameShaders = (string)shadersPath.GetValue(null, null);
                if (!string.Equals(Path.GetFullPath(gameShaders).TrimEnd('\\'), Path.GetFullPath(vanillaDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return "FAILED\n" + report + "the game's shader folder is " + gameShaders + ", not " + vanillaDir;

                // The game's compiler looks in its own folder and then, first, in ours: the same two the game has once the files are published.
                includes.SetValue(null, new List<string> { gameShaders, staged });

                var jobs = new List<Job>();
                int gone = 0;
                foreach (ShaderList.Entry entry in ShaderList.Read(listPath))
                {
                    string path = Path.Combine(gameShaders, entry.File);
                    if (!File.Exists(path) || !Enum.IsDefined(profileType, entry.Profile))
                    {
                        gone++;
                        continue;
                    }

                    bool pixel = entry.Profile == "ps_5_0";
                    bool main = Array.Exists(entry.Macros, macro => macro.Name == "RENDERING_PASS" && macro.Definition == "0");
                    int weight = !pixel ? 0 : entry.File.IndexOf("Triplanar", StringComparison.OrdinalIgnoreCase) >= 0 ? (main ? 50 : 6) : 1;
                    jobs.Add(new Job { Entry = entry, Path = path, Profile = Enum.Parse(profileType, entry.Profile), Weight = weight });
                }

                var order = new List<Job>(jobs);
                order.Sort((a, b) => a.Weight != b.Weight ? b.Weight.CompareTo(a.Weight) : jobs.IndexOf(a).CompareTo(jobs.IndexOf(b)));

                string shipped = Path.Combine(content, "ShaderCache");
                string scratchCache = Path.Combine(MyFileSystem.UserDataPath, "ShaderCache2");
                if (!planOnly)
                    Tidy(cacheDir);
                var fillTimer = Stopwatch.StartNew();
                int next = -1;
                var threads = new List<Thread>();
                for (int n = 0; n < workers; n++)
                {
                    var thread = new Thread(() =>
                    {
                        while (true)
                        {
                            int at = Interlocked.Increment(ref next);
                            if (at >= order.Count)
                                return;
                            Job job = order[at];
                            var timer = Stopwatch.StartNew();
                            try
                            {
                                One(job, preprocess, nameOf, compile, shipped, cacheDir, scratchCache, planOnly);
                            }
                            catch (Exception ex)
                            {
                                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                                job.State = "failed";
                                job.Note = inner.GetType().Name + ": " + inner.Message;
                            }

                            job.Ms = timer.ElapsedMilliseconds;
                        }
                    }, 16 * 1024 * 1024) { IsBackground = true, Name = "WS shader prep " + n, Priority = ThreadPriority.BelowNormal };
                    thread.Start();
                    threads.Add(thread);
                }

                foreach (Thread thread in threads)
                    thread.Join();

                int ready = 0, built = 0, failed = 0, left = 0, would = 0;
                var notes = new StringBuilder();
                foreach (Job job in jobs)
                {
                    switch (job.State)
                    {
                        case "ready": ready++; break;
                        case "built": built++; break;
                        case "would": would++; break;
                        case "left": left++; break;
                        default: failed++; break;
                    }

                    if (job.State != "ready")
                        notes.AppendLine("  " + job.State + " " + job.Ms + " ms: " + job.Entry.Profile + " " + job.Entry.File + " [" + Names(job.Entry.Macros) + "]" + (job.Note != null ? "  " + FirstLine(job.Note) : ""));
                }

                report.AppendLine("game shaders: " + jobs.Count + " in the list" + (gone > 0 ? " (" + gone + " more whose file the game no longer has)" : "") + "; "
                    + ready + " ready in the cache already, " + (planOnly ? would + " WOULD BE BUILT" : built + " built now") + ", " + failed + " would not build, " + left
                    + " left to the game; " + Seconds(fillTimer) + " with " + workers + " at a time (" + cacheDir + ")");
                report.Append(notes);
                report.AppendLine("in all " + Seconds(watch));

                bool allReady = passed && would == 0 && left == 0 && failed == 0;
                return (allReady ? "READY\n" : "NOT READY\n") + report;
            }
            finally
            {
                try
                {
                    Directory.Delete(scratch, true);
                }
                catch
                {
                }
            }
        }

        // One shader: is it in the cache (the game's own, shipped with it, or the player's)? If not, built by the game's code into the scratch cache and moved in.
        private static void One(Job job, MethodInfo preprocess, MethodInfo nameOf, MethodInfo compile, string shipped, string cacheDir, string scratchCache, bool planOnly)
        {
            var arguments = new object[] { job.Path, job.Entry.Macros, null };
            string text = (string)preprocess.Invoke(null, arguments);
            if (text == null)
            {
                job.State = "failed";
                job.Note = "its text could not be worked out: " + arguments[2];
                return;
            }

            string name = (string)nameOf.Invoke(null, new[] { text, job.Profile });
            string profile = job.Entry.Profile;
            if (Present(shipped, name, profile, text) || Present(cacheDir, name, profile, text))
            {
                job.State = "ready";
                return;
            }

            if (planOnly)
            {
                job.State = "would";
                return;
            }

            // Compile(filepath, macros, profile, sourceDescriptor, optimize, invalidateCache, out wasCached, out compileLog, out hash, savePdb, savePreprocessed):
            // as the game calls it itself (MyShaderCompiler.Compile with five arguments).
            var call = new object[] { job.Path, job.Entry.Macros, job.Profile, job.Entry.File, false, false, null, null, null, false, false };
            var bytes = (byte[])compile.Invoke(null, call);
            if (bytes == null || bytes.Length == 0)
            {
                job.State = "failed";
                job.Note = (call[7] as string) ?? "the compiler gave nothing back";
                return;
            }

            // The game's code must have named it as worked out above, and what it wrote must be what its own reading would accept.
            if (!string.Equals(call[8] as string, name, StringComparison.Ordinal) || !Present(scratchCache, name, profile, text))
            {
                job.State = "left";
                job.Note = "what the game's compiler code stored is not what was expected; not put into the cache";
                return;
            }

            // Its place in the cache may hold something the game would not accept (that is why it was built): one file of the two, as a run
            // that was stopped half way leaves it, or a damaged one. The game deletes such a pair when it meets it and builds the shader
            // itself; here it is taken away for the new pair, so that the game does not have to. Not if it was written in the last seconds:
            // then somebody (the game) may be in the middle of writing it, and it is left alone.
            Directory.CreateDirectory(cacheDir);
            if (Present(cacheDir, name, profile, text))
            {
                job.State = "ready";    // (somebody put it there while this one was being built)
                return;
            }

            bool settled = true;
            foreach (string kind in new[] { ".hash", ".cache" })
            {
                var there = new FileInfo(Path.Combine(cacheDir, name + "." + profile + kind));
                if (there.Exists && (DateTime.UtcNow - there.LastWriteTimeUtc).TotalSeconds < 10)
                    settled = false;
            }

            if (!settled)
            {
                job.State = "left";
                job.Note = "its place in the cache is being written by somebody else just now; left to them";
                return;
            }

            foreach (string kind in new[] { ".hash", ".cache" })
            {
                try
                {
                    File.Delete(Path.Combine(cacheDir, name + "." + profile + kind));
                }
                catch
                {
                    // (In use: MoveIn leaves it, and the test below says so.)
                }
            }

            foreach (string kind in new[] { ".hash", ".cache" })
            {
                string file = name + "." + profile + kind;
                MoveIn(Path.Combine(scratchCache, file), Path.Combine(cacheDir, file));
            }

            if (Present(cacheDir, name, profile, text))
            {
                job.State = "built";
            }
            else
            {
                job.State = "left";
                job.Note = "built, but its place in the cache holds something else; the game will sort that out itself";
            }
        }

        // What a run that was stopped half way left behind: its spare files in the cache folder (the game never reads them: their names end
        // otherwise) and its scratch folder. Only old ones, so that nothing of a run in progress is touched.
        private static void Tidy(string cacheDir)
        {
            try
            {
                if (Directory.Exists(cacheDir))
                {
                    foreach (string spare in Directory.GetFiles(cacheDir, "*.ws-????????.tmp"))
                    {
                        if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(spare)).TotalHours >= 1)
                            File.Delete(spare);
                    }
                }

                foreach (string old in Directory.GetDirectories(Path.GetTempPath(), "ws-prep-??????????"))
                {
                    if ((DateTime.UtcNow - Directory.GetCreationTimeUtc(old)).TotalHours >= 6)
                        Directory.Delete(old, true);
                }
            }
            catch
            {
            }
        }

        // Into place by a rename, from a copy beside it: whoever reads the folder meanwhile sees the whole file or none. What is there already stays.
        private static void MoveIn(string from, string to)
        {
            if (File.Exists(to))
                return;
            string spare = to + ".ws-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                File.Copy(from, spare);
                File.Move(spare, to);
            }
            catch
            {
                // (Somebody else put one there in the meantime, the game itself perhaps.)
            }
            finally
            {
                try
                {
                    if (File.Exists(spare))
                        File.Delete(spare);
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// Whether a cache folder holds this shader as the game would accept it (MyShaderCache.TryFetch): both files, the stored text equal to
        /// this one, and both headed by the sum of the stored shader. Only reads, and lets everybody else read, write and delete meanwhile.
        /// </summary>
        internal static bool Present(string dir, string name, string profile, string text)
        {
            try
            {
                string sourcePath = Path.Combine(dir, name + "." + profile + ".hash"), cachePath = Path.Combine(dir, name + "." + profile + ".cache");
                if (!File.Exists(sourcePath) || !File.Exists(cachePath))
                    return false;
                byte[] source = ReadShared(sourcePath), shader = ReadShared(cachePath);
                int sourceHead = Array.IndexOf(source, (byte)10), shaderHead = Array.IndexOf(shader, (byte)10);
                if (sourceHead < 0 || shaderHead < 0)
                    return false;

                // A whole compiled shader: begins with its mark and is as long as it says.
                int at = shaderHead + 1, length = shader.Length - at;
                if (length < 32 || BitConverter.ToUInt32(shader, at) != 0x43425844u || BitConverter.ToUInt32(shader, at + 24) != (uint)length)
                    return false;

                string sum;
                using (MD5 md5 = MD5.Create())
                    sum = "CacheCrc=" + BitConverter.ToString(md5.ComputeHash(shader, at, length)).Replace("-", "");
                if (Encoding.UTF8.GetString(source, 0, sourceHead) != sum || Encoding.UTF8.GetString(shader, 0, shaderHead) != sum)
                    return false;

                using (var packed = new MemoryStream(source, sourceHead + 1, source.Length - sourceHead - 1))
                using (var unpack = new GZipStream(packed, CompressionMode.Decompress))
                using (var plain = new MemoryStream())
                {
                    unpack.CopyTo(plain);
                    return new UTF8Encoding(true).GetString(plain.ToArray()) == text;
                }
            }
            catch
            {
                return false;
            }
        }

        private static byte[] ReadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var bytes = new byte[stream.Length];
                int read = 0;
                while (read < bytes.Length)
                {
                    int got = stream.Read(bytes, read, bytes.Length - read);
                    if (got <= 0)
                        throw new EndOfStreamException();
                    read += got;
                }

                return bytes;
            }
        }

        private static string ReadEmbedded()
        {
            using (Stream stream = typeof(ShaderPrep).Assembly.GetManifestResourceStream("Overlay.hlsli"))
            using (var reader = new StreamReader(stream ?? throw new InvalidOperationException("Embedded Overlay.hlsli is missing from the plugin.")))
                return reader.ReadToEnd();
        }

        private static string Names(ShaderMacro[] macros)
        {
            var sb = new StringBuilder();
            foreach (ShaderMacro macro in macros)
            {
                string definition = macro.Definition;
                bool shortOne = definition != null && definition.Length <= 12 && definition.IndexOf('\n') < 0;
                sb.Append(sb.Length > 0 ? ";" : "").Append(macro.Name).Append(definition == null ? "" : shortOne ? "=" + definition : "=...");
            }

            return sb.ToString();
        }

        private static string FirstLine(string text)
        {
            text = text.Trim();
            int end = text.IndexOfAny(new[] { '\r', '\n' });
            return end < 0 ? text : text.Substring(0, end);
        }

        private static string Indent(string text)
        {
            return "  " + (text ?? "").Trim().Replace("\n", "\n  ");
        }

        private static string Seconds(Stopwatch watch)
        {
            return (watch.ElapsedMilliseconds / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";
        }
    }
}
