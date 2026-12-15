using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SharpDX.D3DCompiler;

namespace WeatherSurfaces
{
    /// <summary>
    /// Building the plugin's own shaders (the sky, the visor, the drops) takes the compiler the best
    /// part of a minute, and it was done afresh on every load, hot reloads included, on the game's
    /// drawing thread: the game stood still for all of it.
    ///
    /// A shader built from the same text is the same shader. So what the compiler makes is kept on
    /// disc under a name made from the text it was made from, and the next time that text is asked
    /// for it is read back in a moment. Only a shader whose text has changed is built again.
    /// </summary>
    internal static class ShaderBin
    {
        /// <summary>What a build gives back: stands in for the compiler's own result where that was used.</summary>
        internal sealed class Built : IDisposable
        {
            public ShaderBytecode Bytecode;

            public void Dispose()
            {
                Bytecode?.Dispose();
                Bytecode = null;
            }
        }

        private static string _folder;
        private static int _built, _read;

        /// <summary>
        /// Builds every shader the plugin has, whichever are not already kept, several at a time.
        /// Run when the plugin is built (tools\warm-shaders.ps1), so that by the time the game
        /// loads the new plugin its shaders are already there to be read, and a hot reload never
        /// waits on the compiler. Says what it did.
        /// </summary>
        /// <summary>
        /// Builds each of these (its text, its name in the text, its kind), all at once, each on a thread of its own with a deep
        /// stack. The compiler works through a shader by calling itself, deeper the larger the shader, and the largest here no
        /// longer fit in the megabyte an ordinary thread has: the build stopped dead with a stack overflow, which nothing can
        /// catch. Hands back what went wrong with the last that failed, or null.
        /// </summary>
        public static string CompileEach(System.Collections.Generic.IEnumerable<string[]> wanted)
        {
            string failed = null;
            Folder();       // (found here, on the caller's thread, before the others start: finding it can ask for one of the game's assemblies, and outside the game only the caller's thread can answer that)
            var threads = new System.Collections.Generic.List<System.Threading.Thread>();
            foreach (string[] each in wanted)
            {
                string[] one = each;
                var thread = new System.Threading.Thread(() =>
                {
                    try
                    {
                        Compile(one[0], one[1], one[2]).Dispose();
                    }
                    catch (Exception ex)
                    {
                        failed = one[1] + ": " + ex.Message;
                    }
                }, 64 * 1024 * 1024) { IsBackground = true, Name = "WS shader " + one[1] };
                thread.Start();
                threads.Add(thread);
            }

            foreach (System.Threading.Thread thread in threads)
                thread.Join();
            return failed;
        }

        public static string WarmAll()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var wanted = new System.Collections.Generic.List<string[]>();
            Sky.Shaders(wanted);
            Visor.Shaders(wanted);
            DropSim.Shaders(wanted);
            Folder();       // (found here, on this thread, before the others start: finding it can ask for one of the game's assemblies)
            string failed = CompileEach(wanted);

            return (failed != null ? "FAILED " + failed + "\n" : "") + "shaders: " + _built + " built, " + _read + " already kept, in "
                + (watch.ElapsedMilliseconds / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s (" + Folder() + ")";
        }

        private static string Folder()
        {
            if (_folder != null)
                return _folder;

            string folder;
            try
            {
                folder = Path.Combine(ShaderInstaller.DataDir, "ShaderBin");
            }
            catch
            {
                // (Outside the game, where the game's own folders are not to be asked for: the same place, found directly,
                // so that shaders built when the plugin is built are the ones the game then reads.)
                folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers", "WeatherSurfaces", "ShaderBin");
            }

            try
            {
                Directory.CreateDirectory(folder);
            }
            catch
            {
            }

            return _folder = folder;
        }

        // Puts a finished file in its place. Another program may hold a file open for a moment just after it has been written (a virus scanner does), and then it cannot be moved: the largest shaders, half a minute's
        // work each, were left lying beside their place like that, and were built again every time they were asked for. So it is tried again for a few seconds before it is given up.
        private static void Keep(string spare, string path)
        {
            for (int tries = 0; ; tries++)
            {
                try
                {
                    File.Move(spare, path);
                    return;
                }
                catch (Exception) when (tries < 40)
                {
                    if (File.Exists(path))
                    {
                        // (Another process has kept the same shader in the meantime.)
                        File.Delete(spare);
                        return;
                    }

                    System.Threading.Thread.Sleep(100);
                }
            }
        }

        /// <summary>A shader built from this text: read back if it has been built before, built and kept if not. Throws as the compiler does if the text is wrong.</summary>
        public static Built Compile(string source, string entry, string profile)
        {
            string path = null;
            try
            {
                using (SHA1 sha = SHA1.Create())
                {
                    byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(profile + "\n" + entry + "\n" + source));
                    path = Path.Combine(Folder(), BitConverter.ToString(hash).Replace("-", "") + ".bin");
                }

                if (File.Exists(path))
                {
                    byte[] kept = File.ReadAllBytes(path);
                    if (kept.Length > 16)
                    {
                        System.Threading.Interlocked.Increment(ref _read);
                        return new Built { Bytecode = new ShaderBytecode(kept) };
                    }
                }
            }
            catch
            {
                path = null;
            }

            using (CompilationResult result = ShaderBytecode.Compile(source, entry, profile))
            {
                byte[] made = result.Bytecode.Data;
                System.Threading.Interlocked.Increment(ref _built);
                try
                {
                    if (path != null)
                    {
                        string spare = path + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
                        File.WriteAllBytes(spare, made);
                        if (File.Exists(path))
                            File.Delete(spare);
                        else
                            Keep(spare, path);
                    }
                }
                catch
                {
                }

                return new Built { Bytecode = new ShaderBytecode(made) };
            }
        }
    }
}
