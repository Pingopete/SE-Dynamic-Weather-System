using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Threading.Tasks;
using HarmonyLib;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The PERFORMANCE page's "Bounce and sky light": the light from all round read out of the lattices for one pixel in two or in four, and taken from the
    /// neighbours by the rest.
    ///
    /// Reading the lattices is the dear part of what this plugin adds to the game's lighting. Just before that lighting this asks them for every second pixel (as on a
    /// chessboard) or for one in each square of four. Then it looks at each of the others: where the two beside it lie on its own surface, face as it does and say
    /// nearly the same, it will go by them; where not (edges, railings, grooves, the rim of a shadow) it is put on a list, and those are asked as well (Shaders\LightFew.hlsl).
    /// The lighting only fetches the answers. Everything else of it, the textures, the sun and its shadows, stays at full size.
    ///
    /// For that the lighting has a shader of its own here: the game's text as this plugin patches it, with the reading of the lattices taken out and the fetching put in
    /// (Shaders\SurfaceFew.hlsli). It is put in the place of the game's in the moment before the game draws with it. Left in one shader with the reading, the fetching saved a third to a half
    /// as much: a shader is given room for the most it may ever need, and the whole of it ran as slowly as the reading had it run. So the game's own shader has nothing of this in
    /// it, and at the first step nothing here runs, but that this shader is made ready once in the background: the picture and its cost are what they were.
    ///
    /// If anything it needs is missing, or not ready yet, or fails, the game's shader is left in its place and every pixel asks for itself.
    /// </summary>
    internal static class LightFew
    {
        /// <summary>Where the lighting looks for the answers, and for which pixels have one of their own. Must match SurfaceFew.hlsli.</summary>
        private const int FewSlot = 122, AloneSlot = 123;
        private const int KeptFrames = 600;             // how long the pictures are kept once every pixel asks for itself again: the test goes there and back

        private static Device _device;
        private static DeviceContext _context;
        private static readonly ComputeShader[] Parts = new ComputeShader[5];
        private static SamplerState _smooth;
        private static Texture2D _few, _alone;
        private static Buffer _list, _count, _groups;
        private static ShaderResourceView _fewView, _aloneView, _listView, _countView;
        private static UnorderedAccessView _fewTo, _aloneTo, _listTo, _countTo, _groupsTo;
        private static int _wide, _high, _idle;
        private static bool _failed, _sought, _told;
        [ThreadStatic] private static bool _answered;   // this frame's answers are bound in the list the game is now setting its lighting down in
        private static FieldInfo _surfaces;
        private static PropertyInfo _numbers;
        private static readonly object Gate = new object();

        internal static void Shaders(List<string[]> into) => PartsInto(into);

        private static void PartsInto(List<string[]> into)
        {
            for (int part = 1; part <= 4; part++)
                into.Add(new[] { TextOf(part), "main", "cs_5_0" });
        }

        private static string TextOf(int part) => ShaderText.Get("LightFew.hlsl", "#define LL_FEW_PART " + part);

        /// <summary>For one pixel in how many the lattices are to be asked: 0 for every pixel, 2, 4. (LightLattice tells the shaders as the frame begins; in the rest of the frame what they were told counts.)</summary>
        internal static uint Few
        {
            get
            {
                float one = PerfPage.Value(PerfPage.LightPixels);
                return one > 3f ? 4u : one > 1.5f ? 2u : 0u;
            }
        }

        /// <summary>Before the game lights the world, on whichever thread it sets its lighting down, into that list. The lattices are bound there already.</summary>
        internal static void BeforeLighting(object list)
        {
            if (LightLattice.FewTold == 0 || Few == 0)
            {
                _answered = false;
                if (_few != null && ++_idle > KeptFrames)
                    lock (Gate)
                        LetPictures();
                Prepare();
                return;
            }

            _idle = 0;
            _answered = false;
            if (_failed || !LightLattice.Handed || !Patched() || FrameTest.Skips(FrameTest.LatticeRead))
                return;
            try
            {
                DeviceContext game = SunShadow.ContextOf(list);
                if (game == null)
                    return;
                if (!_sought)
                {
                    _sought = true;
                    Type buffer = AccessTools.TypeByName("VRage.Render11.Resources.MyGBuffer"), common = AccessTools.TypeByName("VRageRender.MyCommon") ?? AccessTools.TypeByName("VRage.Render11.Common.MyCommon");
                    _surfaces = buffer == null ? null : AccessTools.Field(buffer, "Main");
                    _numbers = common == null ? null : AccessTools.Property(common, "FrameConstants");
                }

                if (!LightingReady(ShelterFeed.CurrentDevice()))
                    return;
                object main = _surfaces?.GetValue(null);
                var faces = SunShadow.Read(SunShadow.Read(main, "GBuffer1"), "Srv") as ShaderResourceView;
                var frame = SunShadow.Read(_numbers?.GetValue(null), "Buffer") as Buffer;
                ShaderResourceView depth = ShelterFeed.SceneDepth();
                if (faces == null || frame == null || depth == null)
                {
                    if (!_told)
                        Plugin.Log("Bounce and sky light for fewer pixels: the game's pictures of surfaces were not found (" + (faces == null ? "faces " : "") + (frame == null ? "numbers " : "") + (depth == null ? "depth" : "") + "); every pixel works it out until they are.");
                    _told = true;
                    return;
                }

                int wide, high;
                using (var picture = faces.ResourceAs<Texture2D>())
                {
                    if (picture.Description.SampleDescription.Count > 1)
                        return;     // (With several samples to a pixel the lighting shader asks for each of them itself.)
                    wide = picture.Description.Width;
                    high = picture.Description.Height;
                }

                Work(ShelterFeed.CurrentDevice(), game, depth, faces, frame, wide, high);
                _answered = true;
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Bounce and sky light for fewer pixels stopped; every pixel works it out: " + ex);
            }
        }

        // The lighting's own shader made ready beforehand, off to the side and once, so that the row works as soon as it is moved (it takes the best part of a second, and
        // `/ws perf levels` would else measure the full picture for most of the row's first hold).
        private static void Prepare()
        {
            if (_lighting != null || _failed || !LightLattice.Handed || !Patched())
                return;
            try
            {
                LightingReady(ShelterFeed.CurrentDevice());
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Bounce and sky light for fewer pixels cannot be had: " + ex);
            }
        }

        // ---- the lighting's own shader --------------------------------------------------------------------------------------

        private static Task<byte[]> _making;
        private static PixelShader _lighting;
        private static FieldInfo _gamesId;
        private static MethodInfo _gamesShader;

        /// <summary>Has our shader put in the place of the game's just before it lights the world with it (MyLightsRendering.RenderDirectionalEnvironmentLight).</summary>
        internal static void Apply(Harmony harmony, Type lights)
        {
            try
            {
                MethodInfo draws = AccessTools.Method(lights, "RenderDirectionalEnvironmentLight");
                _gamesId = AccessTools.Field(lights, "m_directionalEnvironmentLightPixel");
                foreach (MethodInfo one in _gamesId?.FieldType.GetMethods(BindingFlags.Public | BindingFlags.Static) ?? new MethodInfo[0])
                    if (one.Name == "op_Implicit" && one.ReturnType == typeof(PixelShader))
                        _gamesShader = one;
                if (draws == null || _gamesShader == null)
                    throw new MissingMemberException("the game's drawing of its lighting is not as expected");
                harmony.Patch(draws, transpiler: new HarmonyMethod(typeof(LightFew), nameof(Transpiler)));
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Bounce and sky light for fewer pixels cannot be had: " + ex.Message);
            }
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            int at = list.FindIndex(i => i.opcode == OpCodes.Call && i.operand is MethodInfo m && m.Name == "RunFullscreenPixelFreq");
            if (at < 0)
            {
                _failed = true;
                Plugin.Log("Bounce and sky light for fewer pixels cannot be had: the game's lighting is not drawn as expected.");
                return list;
            }

            // (What the call is given lies ready already; ours takes only what it brings along itself.)
            list.Insert(at, new CodeInstruction(OpCodes.Ldarg_0));
            list.Insert(at + 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(LightFew), nameof(BeforeDraw))));
            return list;
        }

        // The game has set everything it lights the world with, and draws next. Whichever thread it does that on.
        private static void BeforeDraw(object list)
        {
            if (!_answered)
                return;
            _answered = false;
            try
            {
                // (Only for the shader ours is made from: the game has another for when shadows are switched off.)
                DeviceContext game = SunShadow.ContextOf(list);
                var its = _gamesShader.Invoke(null, new[] { _gamesId.GetValue(null) }) as PixelShader;
                using (PixelShader now = game.PixelShader.Get())
                    if (its == null || now == null || now.NativePointer != its.NativePointer)
                        return;
                // (Not while the drawing thread lets go of it: the world would be lit by no shader at all.)
                lock (Gate)
                    if (_lighting != null)
                        game.PixelShader.Set(_lighting);
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Bounce and sky light for fewer pixels stopped; every pixel works it out: " + ex);
            }
        }

        // Whether the game lights its world with this plugin's text now: ours is made from that text and would show what the game's does not.
        private static bool Patched()
        {
            if (!ShaderInstaller.Active || ShaderInstaller.GameIsBehind)
                return false;
            string now = ShaderInstaller.Fingerprint;
            if (_patchedOf == null || !string.Equals(now, _patchedOf, StringComparison.Ordinal))
            {
                _patchedOf = now ?? "";
                _patched = File.Exists(Path.Combine(ShaderInstaller.LiveDir, ShaderOverride.PostBaseRelativePath));
            }

            return _patched;
        }

        private static string _patchedOf;
        private static bool _patched;

        // Made off to the side (Prepare). Until it is there the light is worked out for every pixel.
        internal static bool LightingReady(Device device)
        {
            if (_lighting != null)
                return true;
            if (device == null)
                return false;
            if (_making == null)
                _making = Task.Run(() =>
                {
                    var wanted = new List<string[]>();
                    Shaders(wanted);
                    LightingInto(wanted, ShadersOfTheGame());
                    string failed = ShaderBin.CompileEach(wanted);
                    if (failed != null)
                        throw new InvalidOperationException(failed);
                    ShaderBin.Meet(device, wanted);
                    string[] last = wanted[wanted.Count - 1];
                    using (ShaderBin.Built built = ShaderBin.Compile(last[0], last[1], last[2]))
                        return built.Bytecode.Data;
                });
            if (!_making.IsCompleted)
                return false;
            lock (Gate)
                _lighting = new PixelShader(device, _making.GetAwaiter().GetResult());
            return true;
        }

        private static string ShadersOfTheGame()
        {
            // (Beside the game's own assemblies: so it is found when the plugin is built, too, and the shader is there before the game asks for it.)
            string beside = Path.Combine(Path.GetDirectoryName(typeof(VRageMath.Vector3).Assembly.Location) ?? "", "..", "Content", "Shaders");
            return File.Exists(Path.Combine(beside, ShaderOverride.LightingShader)) ? Path.GetFullPath(beside) : Path.Combine(VRage.FileSystem.MyFileSystem.ShadersBasePath, "Shaders");
        }

        // The two shaders the game's lighting is drawn with here, last ours; and a corner shader to go with it, for the card to meet the two together.
        private static void LightingInto(List<string[]> into, string vanilla)
        {
            string text = LightingText(vanilla);
            into.Add(new[] { text, "WS_FewCorners", "vs_5_0" });
            into.Add(new[] { text, "__pixel_shader", "ps_5_0" });
        }

        /// <summary>The game's lighting shader as this plugin patches it (ShaderOverride.PatchPostBase), all in one text, with the answers fetched instead of the lattices read.</summary>
        internal static string LightingText(string vanilla)
        {
            string at = Path.Combine(vanilla, ShaderOverride.LightingShader);
            string surface = ShaderOverride.PatchPostBase(File.ReadAllText(Path.Combine(vanilla, ShaderOverride.PostBaseRelativePath)), ShaderOverride.CanMarkTerrain(vanilla)).Replace("\r\n", "\n");
            surface = Once(surface, "wsLattice = LLAsk(position, normal, reflect(-view, normal));", "wsLattice = WS_FewAsk(normal);");
            surface = Once(surface, "void WS_AskSky(float3 position,", Fetching() + "void WS_AskSky(float3 position,");
            surface = Once(surface, "AmbientDiffuse(albedo, normal, farFactor) WS_AmbientDiffuse(albedo, normal, farFactor, input.position, input.V, input.ao, WS_SURFACE_KIND)",
                "AmbientDiffuse(albedo, normal, farFactor) (wsPixel = (int2)vertex.position.xy, WS_AmbientDiffuse(albedo, normal, farFactor, input.position, input.V, input.ao, WS_SURFACE_KIND))");
            using (var includes = new Includes(vanilla, surface))
            {
                string whole = ShaderBytecode.Preprocess(File.ReadAllText(at), null, includes, out string errors, at);
                if (string.IsNullOrEmpty(whole))
                    throw new InvalidOperationException("the game's lighting shader could not be read: " + errors);
                // (Without the marks that say which file a line came from: the text is what the shader is kept under, and must not hang on where the game lies.)
                var said = new StringBuilder();
                foreach (string line in whole.Replace("\r\n", "\n").Split('\n'))
                    if (line.Trim().Length > 0 && !line.TrimStart().StartsWith("#line", StringComparison.Ordinal))
                        said.Append(line.TrimEnd()).Append('\n');
                return said.Append("PostprocessVertex WS_FewCorners(uint i : SV_VertexID) { PostprocessVertex v; v.uv = float2((i << 1) & 2, i & 2); v.position = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1); return v; }\n").ToString();
            }
        }

        // (LightFew.hlsli and what fetches the answers. What they stand on, LightRead.hlsli, is in the lighting's text already.)
        private static string Fetching() => ShaderText.Get("SurfaceFew.hlsli") + "\n";

        private static string Once(string text, string what, string by)
        {
            int at = text.IndexOf(what, StringComparison.Ordinal);
            if (at < 0 || text.IndexOf(what, at + 1, StringComparison.Ordinal) >= 0)
                throw new InvalidOperationException("the lighting's text is not as expected at: " + what);
            return text.Substring(0, at) + by + text.Substring(at + what.Length);
        }

        // The game's way of finding what a shader includes (as ShaderOverride has it), with one file from memory.
        private sealed class Includes : Include
        {
            private readonly string _vanilla, _surface;
            private readonly Dictionary<Stream, string> _dirs = new Dictionary<Stream, string>();

            public Includes(string vanilla, string surface)
            {
                _vanilla = vanilla;
                _surface = surface;
            }

            public IDisposable Shadow { get; set; }

            public Stream Open(IncludeType type, string fileName, Stream parentStream)
            {
                string dir = type != IncludeType.Local ? _vanilla : parentStream != null && _dirs.TryGetValue(parentStream, out string of) ? of : Path.Combine(_vanilla, Path.GetDirectoryName(ShaderOverride.LightingShader));
                string at = Path.GetFullPath(Path.Combine(dir, fileName));
                bool ours = string.Equals(at, Path.GetFullPath(Path.Combine(_vanilla, ShaderOverride.PostBaseRelativePath)), StringComparison.OrdinalIgnoreCase);
                Stream stream = new MemoryStream(ours ? Encoding.UTF8.GetBytes(_surface) : File.ReadAllBytes(at));
                _dirs[stream] = Path.GetDirectoryName(at);
                return stream;
            }

            public void Close(Stream stream)
            {
                _dirs.Remove(stream);
                stream.Dispose();
            }

            public void Dispose()
            {
            }
        }

        /// <summary>For the build, which has every shader ready before the game asks for it (ShaderBin.WarmAll). Nothing where the game's shaders are not to be found.</summary>
        internal static void LightingShaders(List<string[]> into) => LightingInto(into, ShadersOfTheGame());

        // ---- what is asked each frame ---------------------------------------------------------------------------------------

        /// <summary>Asks the lattices for the pixels that are to ask, and binds the answers for the lighting. (The check outside the game gives it pictures of its own.)</summary>
        internal static void Work(Device device, DeviceContext game, ShaderResourceView depth, ShaderResourceView faces, Buffer frame, int wide, int high)
        {
            uint few = LightLattice.FewTold;
            lock (Gate)
            {
                if (device == null || few == 0)
                    return;
                Ready(device, wide, high);
                CommonShaderStage stage = _context.ComputeShader;
                LightLattice.Bind(stage);
                stage.SetConstantBuffer(0, frame);
                stage.SetSampler(2, _smooth);
                stage.SetShaderResource(0, depth);
                stage.SetShaderResource(1, faces);
                ComputeShaderStage compute = _context.ComputeShader;
                compute.SetUnorderedAccessView(0, _fewTo);
                compute.Set(Parts[1]);
                _context.Dispatch((_wide / 2 + 7) / 8, ((few == 2 ? high : (high + 1) / 2) + 7) / 8, 1);

                if (PartsDone > 1)
                    LookAndAskAgain(stage, compute, wide, high);
                compute.SetUnorderedAccessView(0, null);

                // (Played on the game's list and not drawn into it straight, so that nothing the game has set there is lost; as the cloud's shadow is, Sky.Shadow.)
                using (CommandList commands = _context.FinishCommandList(false))
                {
                    GpuTime.Open(game);
                    game.ExecuteCommandList(commands, true);
                    GpuTime.Close(game, "light by lattices: read for one pixel in so many");
                }

                game.PixelShader.SetShaderResource(FewSlot, _fewView);
                game.PixelShader.SetShaderResource(AloneSlot, _aloneView);
            }
        }

        // Which of the pixels that have not asked cannot go by those beside them, and those asked too.
        private static void LookAndAskAgain(CommonShaderStage stage, ComputeShaderStage compute, int wide, int high)
        {
            _context.ClearUnorderedAccessView(_countTo, new RawInt4(0, 0, 0, 0));
            compute.SetUnorderedAccessView(0, _aloneTo);
            compute.SetUnorderedAccessView(1, _listTo);
            compute.SetUnorderedAccessView(2, _countTo);
            stage.SetShaderResource(2, _fewView);
            compute.Set(Parts[2]);
            _context.Dispatch((wide + 7) / 8, (high + 7) / 8, 1);

            stage.SetShaderResource(2, null);
            compute.SetUnorderedAccessView(1, null);
            compute.SetUnorderedAccessView(2, null);
            compute.SetUnorderedAccessView(0, _groupsTo);
            stage.SetShaderResource(2, _listView);
            stage.SetShaderResource(3, _countView);
            compute.Set(Parts[4]);
            _context.Dispatch(1, 1, 1);

            compute.SetUnorderedAccessView(0, _fewTo);
            compute.Set(Parts[3]);
            if (PartsDone > 2)
                _context.DispatchIndirect(_groups, 0);
        }

        private static void Ready(Device device, int wide, int high)
        {
            if (!ReferenceEquals(device, _device))
                Let();
            _device = device;
            if (_context == null)
            {
                _context = new DeviceContext(device);
                for (int part = 1; part <= 4; part++)
                    using (ShaderBin.Built built = ShaderBin.Compile(TextOf(part), "main", "cs_5_0"))
                        Parts[part] = new ComputeShader(device, built.Bytecode);
                _groups = new Buffer(device, new BufferDescription(16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.DrawIndirectArguments | ResourceOptionFlags.BufferAllowRawViews, 0));
                _groupsTo = RawTo(_groups, 4);
                _count = Room(4);
                _countView = RawView(_count, 4);
                _countTo = RawTo(_count, 4);
                _smooth = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue });
            }

            int across = wide + 1 & ~1, down = high + 1 & ~1;
            if (_few != null && _wide == across && _high == down)
                return;
            LetPictures();
            _wide = across;
            _high = down;
            Make(across, down, Format.R32G32_UInt, out _few, out _fewView, out _fewTo);
            Make((wide + 7) / 8, (high + 7) / 8 * 2, Format.R32_UInt, out _alone, out _aloneView, out _aloneTo);
            // (Room in the list for every pixel that does not ask in any case, though it never comes to that.)
            int most = across * down / 4 * 3;
            _list = Room(most);
            _listView = RawView(_list, most);
            _listTo = RawTo(_list, most);
        }

        private static Buffer Room(int words) => new Buffer(_device, new BufferDescription(words * 4, ResourceUsage.Default, BindFlags.ShaderResource | BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferAllowRawViews, 0));

        private static ShaderResourceView RawView(Buffer of, int words) => new ShaderResourceView(_device, of, new ShaderResourceViewDescription
        {
            Format = Format.R32_Typeless, Dimension = SharpDX.Direct3D.ShaderResourceViewDimension.ExtendedBuffer,
            BufferEx = new ShaderResourceViewDescription.ExtendedBufferResource { ElementCount = words, Flags = ShaderResourceViewExtendedBufferFlags.Raw },
        });

        private static UnorderedAccessView RawTo(Buffer of, int words) => new UnorderedAccessView(_device, of, new UnorderedAccessViewDescription
        {
            Format = Format.R32_Typeless, Dimension = UnorderedAccessViewDimension.Buffer,
            Buffer = new UnorderedAccessViewDescription.BufferResource { ElementCount = words, Flags = UnorderedAccessViewBufferFlags.Raw },
        });

        private static void Make(int wide, int high, Format format, out Texture2D picture, out ShaderResourceView view, out UnorderedAccessView to)
        {
            picture = new Texture2D(_device, new Texture2DDescription { Width = wide, Height = high, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess });
            view = new ShaderResourceView(_device, picture);
            to = new UnorderedAccessView(_device, picture);
        }

        private static void LetPictures()
        {
            foreach (IDisposable one in new IDisposable[] { _fewView, _aloneView, _listView, _fewTo, _aloneTo, _listTo, _few, _alone, _list })
                try { one?.Dispose(); } catch { }
            _fewView = _aloneView = _listView = null;
            _fewTo = _aloneTo = _listTo = null;
            _few = _alone = null;
            _list = null;
        }

        private static void Let()
        {
            LetPictures();
            foreach (IDisposable one in new IDisposable[] { _groupsTo, _groups, _countView, _countTo, _count, _smooth, _context })
                try { one?.Dispose(); } catch { }
            for (int n = 0; n < Parts.Length; n++)
            {
                try { Parts[n]?.Dispose(); } catch { }
                Parts[n] = null;
            }

            _groupsTo = _countTo = null;
            _countView = null;
            _groups = _count = null;
            _smooth = null;
            _context = null;
            _device = null;
        }

        /// <summary>For the check: whether its pictures are on the card.</summary>
        internal static bool Holds => _few != null;

        /// <summary>For the check, which times them apart: how many of the four parts are done.</summary>
        internal static int PartsDone = 4;

        /// <summary>For the check: how many pixels were asked after all, the last time.</summary>
        internal static int AskedAfterAll(DeviceContext context)
        {
            lock (Gate)
            {
                if (_count == null)
                    return -1;
                using (var back = new Buffer(_device, new BufferDescription(16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
                {
                    context.CopyResource(_count, back);
                    SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    int count = SharpDX.Utilities.Read<int>(box.DataPointer);
                    context.UnmapSubresource(back, 0);
                    return count;
                }
            }
        }

        /// <summary>Everything of it on the card. (Made again when it is next wanted.)</summary>
        internal static void Release()
        {
            lock (Gate)
            {
                Let();
                try { _lighting?.Dispose(); } catch { }
                _lighting = null;
            }
        }
    }
}
