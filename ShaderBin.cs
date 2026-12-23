using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;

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

        // For the notice on the screen (ShaderNotice.cs): how many real builds have begun and ended since loading (they differ while one is going on),
        // and how many times the driver is being given shaders right now.
        private static int _begun, _ended, _meeting;
        internal static int Begun => System.Threading.Volatile.Read(ref _begun);
        internal static int Ended => System.Threading.Volatile.Read(ref _ended);
        internal static int Meeting => System.Threading.Volatile.Read(ref _meeting);

        // Where each shader is kept, by its text: worked out once. (The name is made from the whole text, which takes longer than to read what is kept under it, and
        // some thirty shaders are asked for at once, on the drawing thread, each time the weathers are switched.)
        private static readonly ConditionalWeakTable<string, ConcurrentDictionary<string, string>> Paths = new ConditionalWeakTable<string, ConcurrentDictionary<string, string>>();
        // What was built and could not be written down (the disc is full, the folder cannot be written to): kept here, or it would be built again on the drawing thread.
        private static readonly ConcurrentDictionary<string, byte[]> Unkept = new ConcurrentDictionary<string, byte[]>();
        [ThreadStatic] private static bool _deep;       // this is one of CompileEach's threads

        private static string PathOf(string source, string entry, string profile)
        {
            return Paths.GetOrCreateValue(source).GetOrAdd(entry + " " + profile, _ =>
            {
                using (SHA1 sha = SHA1.Create())
                    return Path.Combine(Folder(), BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(profile + "\n" + entry + "\n" + source))).Replace("-", "") + ".bin");
            });
        }

        // Whether a file holds a whole shader: it begins with the mark of one, and is as long as it says it is. (When the computer goes down just after a file was written, it may be
        // cut off, or as long as it should be and full of noughts. Such a one was asked of the graphics card at every start, refused, and never made again.)
        private static bool IsWhole(string path)
        {
            using (FileStream file = File.OpenRead(path))
            {
                var head = new byte[28];
                return file.Read(head, 0, 28) == 28 && BitConverter.ToUInt32(head, 0) == 0x43425844u && BitConverter.ToUInt32(head, 24) == file.Length;
            }
        }

        private static bool IsKept(string[] one)
        {
            try
            {
                string path = PathOf(one[0], one[1], one[2]);
                return Unkept.ContainsKey(path) || File.Exists(path) && IsWhole(path);
            }
            catch
            {
                return false;
            }
        }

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
                if (IsKept(one))
                {
                    System.Threading.Interlocked.Increment(ref _read);
                    continue;       // (nothing to build: no thread is made for it)
                }

                var thread = new System.Threading.Thread(() =>
                {
                    _deep = true;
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
            string projection = ShaderText.Get("RainProject.hlsl");
            wanted.Add(new[] { projection, "CSClearProjection", "cs_5_0" });
            wanted.Add(new[] { projection, "CSProjectRain", "cs_5_0" });
            WetField.Shaders(wanted);
            TinyTest.Shaders(wanted);
            string lighting = null;
            try
            {
                LightFew.LightingShaders(wanted);
            }
            catch (Exception ex)
            {
                lighting = "the lighting of the game: " + ex.Message;       // (its own text is not as expected: the others are built all the same)
            }

            Folder();       // (found here, on this thread, before the others start: finding it can ask for one of the game's assemblies)
            string failed = CompileEach(wanted) ?? lighting;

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

        /// <summary>
        /// Has the graphics driver build these for the card, beside the game. It does that when a shader is first drawn with, once for every program and every change of the text, and the game's
        /// picture stands still meanwhile: six seconds were measured at the first frame of the new weather, and eight at the old one's. What it has built it keeps on disc. So each is drawn with
        /// once here, on a device of our own, where nobody waits for the picture. (Not a pixel of it is worked out: all that is drawn is cut off.) Nothing is lost if this fails: the driver
        /// does it at the first frame then, as it did before. Returns once the driver is done, and never throws.
        /// </summary>
        public static void Meet(Device device, System.Collections.Generic.List<string[]> wanted)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var held = new System.Collections.Generic.List<IDisposable>();
            T Hold<T>(T one) where T : IDisposable { held.Add(one); return one; }
            System.Threading.Interlocked.Increment(ref _meeting);
            try
            {
                SharpDX.DXGI.Adapter card = Hold(Hold(device.QueryInterface<SharpDX.DXGI.Device>()).Adapter);
                if (card.Description.VendorId == 0x1414)
                    return;         // (the processor's stand-in for a card keeps nothing)
                Device own = Hold(new Device(card, DeviceCreationFlags.None, device.FeatureLevel));
                DeviceContext context = own.ImmediateContext;
                var corners = new System.Collections.Generic.List<(string Text, VertexShader Shader)>();
                var pixels = new System.Collections.Generic.List<(string Text, PixelShader Shader)>();
                var sums = new System.Collections.Generic.List<ComputeShader>();
                foreach (string[] one in wanted)
                    using (Built built = Compile(one[0], one[1], one[2]))
                        if (one[2][0] == 'v')
                            corners.Add((one[0], Hold(new VertexShader(own, built.Bytecode))));
                        else if (one[2][0] == 'c')
                            sums.Add(Hold(new ComputeShader(own, built.Bytecode)));
                        else
                            pixels.Add((one[0], Hold(new PixelShader(own, built.Bytecode))));

                Texture2D picture = Hold(new Texture2D(own, new Texture2DDescription
                {
                    Width = 4, Height = 4, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R16G16B16A16_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.RenderTarget,
                }));
                context.OutputMerger.SetTargets(Hold(new RenderTargetView(own, picture)));
                context.Rasterizer.State = Hold(new RasterizerState(own, new RasterizerStateDescription { CullMode = CullMode.None, FillMode = FillMode.Solid, IsDepthClipEnabled = true, IsScissorEnabled = true }));
                context.Rasterizer.SetViewport(0f, 0f, 4f, 4f);
                context.Rasterizer.SetScissorRectangle(0, 0, 0, 0);
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                foreach ((string Text, PixelShader Shader) pixel in pixels)
                    foreach ((string Text, VertexShader Shader) corner in corners)
                        if (ReferenceEquals(pixel.Text, corner.Text))
                        {
                            context.VertexShader.Set(corner.Shader);
                            context.PixelShader.Set(pixel.Shader);
                            context.Draw(3, 0);
                        }

                // (Those that draw nothing but do sums, run once with nothing to read and nowhere to write: they find that there is nothing to be done.)
                foreach (ComputeShader sum in sums)
                {
                    context.ComputeShader.Set(sum);
                    context.Dispatch(1, 1, 1);
                }

                Query done = Hold(new Query(own, new QueryDescription { Type = QueryType.Event }));
                context.End(done);
                context.Flush();
                while (!context.IsDataAvailable(done) && watch.ElapsedMilliseconds < 120000)
                    System.Threading.Thread.Sleep(10);
                context.ClearState();
                context.Flush();        // (so that all of it goes with the device)
                if (watch.ElapsedMilliseconds > 1000)
                    Plugin.Log("Shaders: the graphics driver built " + (corners.Count + pixels.Count + sums.Count) + " of them for the card, beside the game, in "
                        + (watch.ElapsedMilliseconds / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s.");
            }
            catch (Exception ex)
            {
                Plugin.Log("Shaders: the graphics driver could not be given them ahead of time, so the picture may stand still for some seconds at the first frame of the clouds: " + ex.Message);
            }
            finally
            {
                System.Threading.Interlocked.Decrement(ref _meeting);
                for (int n = held.Count - 1; n >= 0; n--)
                    held[n]?.Dispose();
            }
        }

        /// <summary>A shader built from this text: read back if it has been built before, built and kept if not. Throws as the compiler does if the text is wrong.</summary>
        public static Built Compile(string source, string entry, string profile)
        {
            string path = null;
            try
            {
                path = PathOf(source, entry, profile);
                if (Unkept.TryGetValue(path, out byte[] here))
                    return new Built { Bytecode = new ShaderBytecode(here) };
                if (File.Exists(path))
                {
                    if (IsWhole(path))
                    {
                        byte[] kept = File.ReadAllBytes(path);
                        System.Threading.Interlocked.Increment(ref _read);
                        return new Built { Bytecode = new ShaderBytecode(kept) };
                    }

                    File.Delete(path);
                }
            }
            catch
            {
                path = null;
            }

            if (!_deep)
            {
                // (Not kept, and this is a thread whose stack may be too small for the compiler, such as the game's own drawing thread. Built on one that is deep enough: see CompileEach.)
                byte[] built = null;
                Exception failed = null;
                var thread = new System.Threading.Thread(() =>
                {
                    _deep = true;
                    try
                    {
                        using (Built one = Compile(source, entry, profile))
                            built = one.Bytecode.Data;
                    }
                    catch (Exception ex)
                    {
                        failed = ex;
                    }
                }, 64 * 1024 * 1024) { IsBackground = true, Name = "WS shader " + entry };
                thread.Start();
                thread.Join();
                if (failed != null)
                    throw new InvalidOperationException(entry + ": " + failed.Message, failed);
                return new Built { Bytecode = new ShaderBytecode(built) };
            }

            System.Threading.Interlocked.Increment(ref _begun);
            try
            {
                return Make(source, entry, profile, path);
            }
            finally
            {
                System.Threading.Interlocked.Increment(ref _ended);
            }
        }

        private static Built Make(string source, string entry, string profile, string path)
        {
            using (CompilationResult result = ShaderBytecode.Compile(source, entry, profile))
            {
                byte[] made = result.Bytecode.Data;
                System.Threading.Interlocked.Increment(ref _built);
                try
                {
                    if (path != null)
                    {
                        Unkept[path] = made;
                        string spare = path + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
                        File.WriteAllBytes(spare, made);
                        if (File.Exists(path))
                            File.Delete(spare);
                        else
                            Keep(spare, path);
                        Unkept.TryRemove(path, out _);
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
