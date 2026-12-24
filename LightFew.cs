using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// The PERFORMANCE page's "Bounce and sky light": the light from all round read out of the lattices for one pixel in four, and taken from the
    /// neighbours by the rest.
    ///
    /// Reading the lattices is the dear part of what this plugin adds to the game's lighting. Just before that lighting this asks them for one
    /// pixel in each square of four. Then it looks at each of the others: where the two beside it lie on its own surface, face as it does and say
    /// nearly the same, it will go by them; where not (edges, railings, grooves, the rim of a shadow) it is put on a list, and those are asked as well (Shaders\LightFew.hlsl).
    /// Grass and leaves, of which no two pixels lie on one surface, go by what grows or lies beside them about as far off. If the list still comes to more than one pixel in ten, or next to nothing but sky is in sight (Dearer), asking so
    /// would take longer than every pixel asking by itself: then every pixel does, and once in two seconds it is looked whether that is still so.
    /// The lighting only fetches the answers. Everything else of it, the textures, the sun and its shadows, stays at full size.
    ///
    /// For that the lighting has a shader of its own here: the game's text as this plugin patches it, with the reading of the lattices taken out and the fetching put in
    /// (Shaders\SurfaceFew.hlsli). It is put in the place of the game's in the moment before the game draws with it. Left in one shader with the reading, the fetching saved a third to a half
    /// as much: a shader is given room for the most it may ever need, and the whole of it ran as slowly as the reading had it run.
    ///
    /// At the first step, where every pixel asks, the lighting has a shader of its own as well: the same text and the same picture to the last bit, with the lattices asked first of all and
    /// by a quicker reading (Shaders\SurfaceLean.hlsli, LightLean.hlsli). It takes two thirds of the time. Working all of it out beforehand and fetching it was tried too: that saved less, for
    /// what must not lose a bit is seven whole numbers a pixel, 232 MB. This keeps nothing but the open parts of the lattices' cubes, a few MB (LightLattice.OpenBytes).
    ///
    /// If anything these need is missing, or not ready yet, or fails, or the game lights the world with another of its shaders (no shadows, several samples to a pixel), the game's own is left
    /// in its place, as this plugin patches it, and every pixel asks for itself in the old way. That one has nothing of all this in it.
    /// </summary>
    internal static class LightFew
    {
        /// <summary>Where the lighting looks for the answers, and for which pixels have one of their own. Must match SurfaceFew.hlsli.</summary>
        private const int FewSlot = 122, WaysSlot = 123, OwnSlot = 125;
        private const int KeptFrames = 600;             // how long the pictures are kept once every pixel asks for itself again: the test goes there and back

        private static Device _device;
        private static DeviceContext _context;
        private static readonly ComputeShader[] Parts = new ComputeShader[5];
        private static SamplerState _smooth;
        private static Texture2D _few, _ways;
        private static Buffer _own, _count, _groups;
        private static ShaderResourceView _fewView, _waysView, _ownView, _countView;
        private static UnorderedAccessView _fewTo, _waysTo, _ownTo, _countTo, _groupsTo;
        private static int _wide, _high, _idle;
        private static bool _failed, _sought, _told;
        [ThreadStatic] private static int _with;        // which of the two shaders here the list the game is now setting its lighting down in is ready for (what it reads is bound), and one more; 0: neither
        [ThreadStatic] private static bool _snow;       // and whether it is to be the one of the two that has the light in lying snow as well (SnowLight.hlsli), which is another shader, so that nobody pays for it who has not asked for it
        private const int Snow = 2;
        private const int Fetches = 0, Asks = 1;        // the one that fetches the answers, the one that asks for itself
        private const int Struck = 4;                   // and these four once more, for frames with a flash of lightning that asks for more than those have (SurfaceFlash.hlsli, BoltShadow.cs): put in their place in those frames alone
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

        /// <summary>For one pixel in how many the lattices are to be asked: 0 for every pixel, or 4. (LightLattice tells the shaders as the frame begins; in the rest of the frame what they were told counts.)</summary>
        internal static uint Few => PerfPage.Value(PerfPage.LightPixels) > 1.5f ? 4u : 0u;

        /// <summary>Before the game lights the world, on whichever thread it sets its lighting down, into that list. The lattices are bound there already.</summary>
        internal static void BeforeLighting(object list)
        {
            _with = 0;
            _snow = false;
            bool all = LightLattice.FewTold == 0 || Few == 0;
            if (!all)
                _idle = 0;
            else if (_few != null && ++_idle > KeptFrames)
                lock (Gate)
                    LetPictures();
            if (_failed || !Patched())
                return;
            try
            {
                Device device = ShelterFeed.CurrentDevice();
                DeviceContext game = list == null ? null : SunShadow.ContextOf(list);
                if (game == null || device == null)
                    return;
                // (Both are made ready off to the side, one after the other, the first step's first.)
                bool asks = LightingReady(device, Asks), fetches = asks && LightLattice.Handed && LightingReady(device, Fetches);
                all |= !fetches || FrameTest.Skips(FrameTest.LatticeRead);
                if (all && !asks)
                    return;
                if (!_sought)
                {
                    _sought = true;
                    Type buffer = AccessTools.TypeByName("VRage.Render11.Resources.MyGBuffer"), common = AccessTools.TypeByName("VRageRender.MyCommon") ?? AccessTools.TypeByName("VRage.Render11.Common.MyCommon");
                    _surfaces = buffer == null ? null : AccessTools.Field(buffer, "Main");
                    _numbers = common == null ? null : AccessTools.Property(common, "FrameConstants");
                }

                object main = _surfaces?.GetValue(null);
                var faces = SunShadow.Read(SunShadow.Read(main, "GBuffer1"), "Srv") as ShaderResourceView;
                var frame = SunShadow.Read(_numbers?.GetValue(null), "Buffer") as Buffer;
                ShaderResourceView depth = ShelterFeed.SceneDepth();
                if (faces == null || !all && (frame == null || depth == null))
                {
                    if (!_told)
                        Plugin.Log("Bounce and sky light by shaders of our own: the game's pictures of surfaces were not found (" + (faces == null ? "faces " : "") + (frame == null ? "numbers " : "") + (depth == null ? "depth" : "") + "); the game lights the world with its own shader until they are.");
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

                all = all || !Work(device, game, depth, faces, frame, wide, high);
                _snow = SnowGround.Wanted && LightingReady(device, (all ? Asks : Fetches) + Snow) && ShelterFeed.BindNumbers(game);
                if (all)
                    LightLattice.BindLean(game.PixelShader, FrameTest.Skips(FrameTest.LatticeRead));
                _with = 1 + (all ? Asks : Fetches);
                // (Made while a storm that can flash is in reach. Until it is there the flash lights the world without shadow, by what the planet leaves of it at the camera.)
                if ((Lightning.Near || Sky.FlashTold) && StruckReady(device, _with - 1 + (_snow ? Snow : 0) + Struck) && Sky.FlashTold)
                    _with += Struck;
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Bounce and sky light by shaders of our own stopped; the game lights the world with its own: " + ex);
            }
        }

        // ---- the lighting's own shaders -------------------------------------------------------------------------------------

        private static readonly Task<byte[]>[] Making = new Task<byte[]>[2 * Struck];
        private static readonly PixelShader[] Lighting = new PixelShader[2 * Struck];
        private static Device _lightingOf;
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
                Plugin.Log("Bounce and sky light by shaders of our own cannot be had: " + ex.Message);
            }
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            int at = list.FindIndex(i => i.opcode == OpCodes.Call && i.operand is MethodInfo m && m.Name == "RunFullscreenPixelFreq");
            if (at < 0)
            {
                _failed = true;
                Plugin.Log("Bounce and sky light by shaders of our own cannot be had: the game's lighting is not drawn as expected.");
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
            int with = _with - 1 + (_snow ? Snow : 0);
            bool ready = _with > 0;
            _with = 0;
            if (!ready)
                return;
            try
            {
                // (Only for the shader ours are made from: the game has another for when shadows are switched off.)
                DeviceContext game = SunShadow.ContextOf(list);
                var its = _gamesShader.Invoke(null, new[] { _gamesId.GetValue(null) }) as PixelShader;
                using (PixelShader now = game.PixelShader.Get())
                    if (its == null || now == null || now.NativePointer != its.NativePointer)
                        return;
                // (Not while the drawing thread lets go of it: the world would be lit by no shader at all.)
                lock (Gate)
                    if (Lighting[with] != null)
                        game.PixelShader.Set(Lighting[with]);
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Bounce and sky light by shaders of our own stopped; the game lights the world with its own: " + ex);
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

        // Made off to the side. (It takes the best part of a second. The one that fetches is made too as soon as the other is there, though nobody may want it: the row works as soon as it is
        // moved, and the test in the game (OneTest.cs) does not measure the full picture for most of the row's first hold.)
        internal static bool LightingReady(Device device, int which)
        {
            if (device == null)
                return false;
            if (!ReferenceEquals(device, _lightingOf))
            {
                LetLighting();
                _lightingOf = device;
            }

            if (Lighting[which] != null)
                return true;
            if (Making[which] == null)
                Making[which] = Task.Run(() =>
                {
                    var wanted = new List<string[]>();
                    if (which % Snow == Fetches)
                        Shaders(wanted);
                    LightingInto(wanted, ShadersOfTheGame(), which);
                    string failed = ShaderBin.CompileEach(wanted);
                    if (failed != null)
                        throw new InvalidOperationException(failed);
                    ShaderBin.Meet(device, wanted);
                    string[] last = wanted[wanted.Count - 1];
                    using (ShaderBin.Built built = ShaderBin.Compile(last[0], last[1], last[2]))
                        return built.Bytecode.Data;
                });
            if (!Making[which].IsCompleted)
                return false;
            lock (Gate)
                Lighting[which] = new PixelShader(device, Making[which].GetAwaiter().GetResult());
            return true;
        }

        // Should one of those for a flash not come to be, the others go on: a flash then lights the world without shadow, and nothing else is lost.
        private static bool _struckFailed;
        private static bool StruckReady(Device device, int which)
        {
            if (_struckFailed)
                return false;
            try
            {
                return LightingReady(device, which);
            }
            catch (Exception ex)
            {
                _struckFailed = true;
                Plugin.Log("The lighting's shader for frames with a flash of lightning could not be made: lightning lights the world without shadows until the plugin is loaded again. " + ex.Message);
                return false;
            }
        }

        private static string ShadersOfTheGame()
        {
            // (Beside the game's own assemblies: so it is found when the plugin is built, too, and the shader is there before the game asks for it.)
            string beside = Path.Combine(Path.GetDirectoryName(typeof(VRageMath.Vector3).Assembly.Location) ?? "", "..", "Content", "Shaders");
            return File.Exists(Path.Combine(beside, ShaderOverride.LightingShader)) ? Path.GetFullPath(beside) : Path.Combine(VRage.FileSystem.MyFileSystem.ShadersBasePath, "Shaders");
        }

        // A corner shader and, last, one of ours that the game's lighting is drawn with: for the card to meet the two together.
        private static void LightingInto(List<string[]> into, string vanilla, int which)
        {
            string text = LightingText(vanilla, which);
            into.Add(new[] { text, "WS_FewCorners", "vs_5_0" });
            into.Add(new[] { text, "__pixel_shader", "ps_5_0" });
        }

        /// <summary>The game's lighting shader as this plugin patches it (ShaderOverride.PatchPostBase), all in one text, with the answers fetched instead of the lattices read (0), or with
        /// the lattices asked first of all (1); two more (2, 3) with the light in lying snow; and all four once more (4 to 7) for frames with a flash.</summary>
        internal static string LightingText(string vanilla, int which)
        {
            bool struck = which >= Struck;
            which %= Struck;
            string at = Path.Combine(vanilla, ShaderOverride.LightingShader);
            bool snow = which >= Snow;
            which %= Snow;
            string surface = ShaderOverride.PatchPostBase(File.ReadAllText(Path.Combine(vanilla, ShaderOverride.PostBaseRelativePath)), ShaderOverride.CanMarkTerrain(vanilla)).Replace("\r\n", "\n");
            string main = File.ReadAllText(at).Replace("\r\n", "\n");
            surface = Once(surface, "wsLattice = LLAsk(position, normal, reflect(-view, normal));", which == Fetches ? "wsLattice = WS_FewAsk(normal);" : "wsLattice = wsLean;");
            surface = Once(surface, "StructuredBuffer<float4> LLSky : register(t118);", "cbuffer LLSkyNow : register(b11) { float4 LLSky[LL_LIST]; };");
            // (What the reading stands on, LightRead.hlsli, is in the lighting's text already.)
            surface = Once(surface, "void WS_AskSky(float3 position,", ShaderText.Get(which == Fetches ? "SurfaceFew.hlsli" : "SurfaceLean.hlsli") + "\nvoid WS_AskSky(float3 position,");
            if (which == Fetches)
                surface = Once(surface, "AmbientDiffuse(albedo, normal, farFactor) WS_AmbientDiffuse(albedo, normal, farFactor, input.position, input.V, input.ao, WS_SURFACE_KIND)",
                    "AmbientDiffuse(albedo, normal, farFactor) (wsPixel = (int2)vertex.position.xy, WS_AmbientDiffuse(albedo, normal, farFactor, input.position, input.V, input.ao, WS_SURFACE_KIND))");
            else
                // (Before the first word of the shader: what it finds is kept, WS_AskSky takes it from there.)
                main = Once(main, "\n#if !defined(MS_SAMPLE_COUNT) || defined(PIXEL_FREQ_PASS)\n\tSurfaceInterface input = read_gbuffer(vertex.position.xy);", "\n\tWS_LeanAsk((uint2)vertex.position.xy);\n#if !defined(MS_SAMPLE_COUNT) || defined(PIXEL_FREQ_PASS)\n\tSurfaceInterface input = read_gbuffer(vertex.position.xy);");
            if (snow)
            {
                // (The light from all round is kept as it is worked out; and the finished light, before the game's fog, goes through ours.)
                surface = Once(surface, "return albedo * all * WS_SnowBoost(albedo);", "wsRound = albedo * all * WS_SnowBoost(albedo);\n    return wsRound;");
                surface = Once(surface, "float3 WS_AmbientDiffuse(", "static float3 wsRound = 0.0;\nfloat3 WS_AmbientDiffuse(");
                const string shadows = "Texture2D<float> ShadowsMainView : register(MERGE(t, SHADOW_SLOT));", ends = "output = Fog(shaded, input.depth);";
                main = Once(main, shadows, shadows + "\n#define WS_SNOW_NUMBERS c" + ShelterFeed.SnowLightIndex / 4 + "\n" + ShaderText.Get("SnowLight.hlsli"));
                main = Once(main, ends, "output = Fog(WS_SnowLit(shaded, input, shadow, lightAO, indirectAO, (int2)vertex.position.xy, WS_SURFACE_KIND), input.depth);");
            }

            if (struck)
            {
                // (And with a flash lit: its light with the planet and what the bolt's shadow leaves of it. Blocks and people have the flash in one sum with the sky.)
                int from = surface.IndexOf("float3 WS_LocalFlash(", StringComparison.Ordinal), to = surface.IndexOf("\n}", from, StringComparison.Ordinal) + 2;
                surface = surface.Substring(0, from) + ShaderText.Get("SurfaceFlash.hlsli") + surface.Substring(to);
                surface = Once(surface, "float4 wsFlashAt[2], wsFlashHue[2];", "float4 wsFlashAt[2], wsFlashHue[2];" + BoltShadow.Declared);
                surface = Once(surface, "static float3 wsFlash = 0.0;", "static float3 wsFlash = 0.0;\nstatic float wsFlashLeft = 1.0;");
                surface = Once(surface, "        wsLattice = " + (which == Fetches ? "WS_FewAsk(normal);" : "wsLean;"), "        wsLattice = " + (which == Fetches ? "WS_FewAsk(normal);" : "wsLean;")
                    + "\n    [branch] if (wsBoltAt.w > 0.0 && !wsLocal && wsSky.a > 0.5)\n        wsFlashLeft = WS_FlashLeft(position, normal, LLLum(llHead.x > 0.5 ? wsLattice.unobstructed : wsSky.rgb), llHead.x > 0.5 ? wsLattice.open : 1.0);");
                surface = Once(surface, "(max(wsSky.rgb, 0.0) * wsShare + wsNight)", "(max(wsSky.rgb, 0.0) * (wsShare * wsFlashLeft) + wsNight)");
                surface = Once(surface, "lerp(wsLattice.unobstructed, wsLattice.falls, saturate(llBeam.w)) * (wsShare * llMore.x)", "lerp(wsLattice.unobstructed, wsLattice.falls, saturate(llBeam.w)) * (wsShare * llMore.x * wsFlashLeft)");
                surface = Once(surface, "(wsLocal ? rough + wsFlash : LLOpenSky(mirrored)) * wsLattice.mirrored", "(wsLocal ? rough + wsFlash : LLOpenSky(mirrored) * wsFlashLeft) * wsLattice.mirrored");
            }

            using (var includes = new Includes(vanilla, surface))
            {
                string whole = ShaderBytecode.Preprocess(main, null, includes, out string errors, at);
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
        internal static void LightingShaders(List<string[]> into)
        {
            string vanilla = ShadersOfTheGame();
            // (All eight: with or without the light in lying snow, for frames with a flash and for all others.)
            foreach (int more in new[] { 0, Snow, Struck, Struck + Snow })
            {
                LightingInto(into, vanilla, more + Asks);
                LightingInto(into, vanilla, more + Fetches);
            }
        }

        // ---- what is asked each frame ---------------------------------------------------------------------------------------

        /// <summary>Asks the lattices for the pixels that are to ask, and binds the answers for the lighting. False: every pixel had better ask for itself. (The check outside the game gives it pictures of its own.)</summary>
        internal static bool Work(Device device, DeviceContext game, ShaderResourceView depth, ShaderResourceView faces, Buffer frame, int wide, int high)
        {
            uint few = LightLattice.FewTold;
            lock (Gate)
            {
                if (device == null || few == 0)
                    return false;
                Ready(device, wide, high);
                bool crowded = _crowded && !Always;
                if (crowded && ++_unlooked < LookAgain)
                    return false;
                _unlooked = 0;
                CommonShaderStage stage = _context.ComputeShader;
                LightLattice.Bind(stage);
                LightLattice.BindLean(stage);
                stage.SetConstantBuffer(0, frame);
                stage.SetSampler(2, _smooth);
                stage.SetShaderResource(0, depth);
                stage.SetShaderResource(1, faces);
                ComputeShaderStage compute = _context.ComputeShader;
                _context.ClearUnorderedAccessView(_countTo, new RawInt4(0, 0, 0, 0));
                compute.SetUnorderedAccessView(0, _fewTo);
                compute.SetUnorderedAccessView(1, _countTo);
                compute.Set(Parts[1]);
                _context.Dispatch((_wide / 2 + 7) / 8, (_high / 2 + 7) / 8, 1);

                if (PartsDone > 1)
                    LookAndAskAgain(stage, compute, wide, high, !crowded);
                compute.SetUnorderedAccessView(0, null);

                // (Played on the game's list and not drawn into it straight, so that nothing the game has set there is lost; as the cloud's shadow is, Sky.Shadow.)
                using (CommandList commands = _context.FinishCommandList(false))
                {
                    GpuTime.Open(game);
                    game.ExecuteCommandList(commands, true);
                    GpuTime.Close(game, "light by lattices: read for one pixel in so many");
                }

                if (crowded)
                    return false;
                LightLattice.BindLean(game.PixelShader);
                game.PixelShader.SetShaderResource(FewSlot, _fewView);
                game.PixelShader.SetShaderResource(WaysSlot, _waysView);
                game.PixelShader.SetShaderResource(OwnSlot, _ownView);
                return true;
            }
        }

        // Which of the pixels that have not asked cannot go by those beside them, and those asked too.
        private static void LookAndAskAgain(CommonShaderStage stage, ComputeShaderStage compute, int wide, int high, bool ask)
        {
            compute.SetUnorderedAccessView(0, _waysTo);
            compute.SetUnorderedAccessView(1, _ownTo);
            compute.SetUnorderedAccessView(2, _countTo);
            stage.SetShaderResource(2, _fewView);
            compute.Set(Parts[2]);
            _context.Dispatch((wide + 7) / 8, (high + 7) / 8, 1);

            stage.SetShaderResource(2, null);
            compute.SetUnorderedAccessView(1, null);
            compute.SetUnorderedAccessView(2, null);
            compute.SetUnorderedAccessView(0, null);
            Tell();
            if (!ask)
                return;
            compute.SetUnorderedAccessView(0, _groupsTo);
            stage.SetShaderResource(2, _ownView);
            stage.SetShaderResource(3, _countView);
            compute.Set(Parts[4]);
            _context.Dispatch(1, 1, 1);

            stage.SetShaderResource(2, null);
            compute.SetUnorderedAccessView(0, _ownTo);
            compute.Set(Parts[3]);
            if (PartsDone > 2)
                _context.DispatchIndirect(_groups, 0);
        }

        // ---- whether it is worth it -----------------------------------------------------------------------------------------

        private const int LookAgain = 120;              // while every pixel asks for itself because too many would have had to: after how many frames it is looked again (that alone: 0.4 ms, and the picture has nothing of it)

        // How many pixels had to ask after all, on its way back from the card: some frames late, and never waited for.
        private sealed class Counted
        {
            public Buffer Copy;
            public Query Done;
            public bool Out;
            public int Age, Turn, Wide, High;
        }

        private static readonly Counted[] Counts = new Counted[4];
        private static bool _crowded;
        private static int _unlooked, _turn, _heard;

        /// <summary>Whether so many pixels had to ask after all that every one asks for itself instead.</summary>
        internal static bool Crowded => _crowded;

        /// <summary>Whether every pixel asking for itself takes less time, by how much of the picture would have to ask after all and how much of it is surfaces. (Looking costs its tenth of a
        /// millisecond whatever is in sight, and only surfaces save anything: a picture that is nearly all sky is not worth it.)</summary>
        internal static bool Dearer(double asked, double surfaces) => asked > Math.Min(1.0 / OneIn, surfaces * 0.2 - 0.02);

        private static double _asked = -1.0, _surfacesSeen;

        /// <summary>For the frame test's file: what the card said last. Null while the row has not been down.</summary>
        internal static string Said => _asked < 0.0 ? null : "\"Bounce and sky light\" at a quarter, when last down: " + (100.0 * _asked).ToString("0.0", CultureInfo.InvariantCulture) + "% of the picture had to ask after all, "
            + (100.0 * _surfacesSeen).ToString("0", CultureInfo.InvariantCulture) + "% was surfaces" + (_crowded ? "; too many, so every pixel asked for itself and nothing was saved." : ".");

        /// <summary>For the check: the answers are fetched whatever the count is.</summary>
        internal static bool Always;

        private static void Tell()
        {
            foreach (Counted one in Counts)
            {
                if (one.Out)
                    continue;
                _context.CopyResource(_count, one.Copy);
                _context.End(one.Done);
                one.Out = true;
                one.Age = 0;
                one.Turn = ++_turn;
                one.Wide = _wide;
                one.High = _high;
                return;
            }
        }

        /// <summary>As a frame begins, on the drawing thread: what the card has to say of the frames before.</summary>
        internal static void Hear(DeviceContext reads)
        {
            if (_context == null)
                return;
            lock (Gate)
                foreach (Counted one in Counts)
                {
                    if (one == null || !one.Out)
                        continue;
                    if (reads.GetData(one.Done, AsynchronousFlags.DoNotFlush, out int ready) && ready != 0)
                    {
                        SharpDX.DataBox box = reads.MapSubresource(one.Copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        int many = SharpDX.Utilities.Read<int>(box.DataPointer), lit = SharpDX.Utilities.Read<int>(box.DataPointer + 4);
                        reads.UnmapSubresource(one.Copy, 0);
                        one.Out = false;
                        // (Two may come at once, and in any order: the later one counts. And one of a picture of another size says nothing.)
                        if (one.Turn - _heard <= 0 || one.Wide != _wide || one.High != _high)
                            continue;
                        _heard = one.Turn;
                        // (Back only when it is well under: else it would go to and fro.)
                        _asked = many / ((double)one.Wide * one.High);
                        _surfacesSeen = Math.Min(lit * 256.0 / ((double)one.Wide * one.High), 1.0);
                        _crowded = Dearer(_asked * (_crowded ? 1.25 : 1.0), _surfacesSeen * (_crowded ? 0.9 : 1.0));
                    }
                    else if (++one.Age > 60)
                        one.Out = false;
                }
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
                _groups = GpuMemory.Made(new Buffer(device, new BufferDescription(16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.DrawIndirectArguments | ResourceOptionFlags.BufferAllowRawViews, 0)), "LightFew.groups");
                _groupsTo = RawTo(_groups, 4);
                _count = Room(4);
                _countView = RawView(_count, 4);
                _countTo = RawTo(_count, 4);
                for (int n = 0; n < Counts.Length; n++)
                    Counts[n] = new Counted
                    {
                        Copy = new Buffer(device, new BufferDescription(16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)),
                        Done = new Query(device, new QueryDescription { Type = QueryType.Event }),
                    };
                _smooth = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue });
            }

            int across = wide + 1 & ~1, down = high + 1 & ~1;
            if (_few != null && _wide == across && _high == down)
                return;
            LetPictures();
            _wide = across;
            _high = down;
            Make(across / 2, down / 2, Format.R32G32_UInt, out _few, out _fewView, out _fewTo);
            Make((wide + 7) / 8, (high + 7) / 8 * 2, Format.R32G32B32A32_UInt, out _ways, out _waysView, out _waysTo);
            // (Room for one pixel in ten to be asked after all. Of plain ground and blocks it is one in fifty to one in ten; where it is more, every pixel asks for itself in less time.)
            _room = across * down / OneIn;
            _own = Room(_room * 2);
            _ownView = RawView(_own, _room * 2);
            _ownTo = RawTo(_own, _room * 2);
        }

        private static int _room;
        internal const int OneIn = 10;

        private static Buffer Room(int words) => GpuMemory.Made(new Buffer(_device, new BufferDescription(words * 4, ResourceUsage.Default, BindFlags.ShaderResource | BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferAllowRawViews, 0)), "LightFew.list");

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
            picture = GpuMemory.Made(new Texture2D(_device, new Texture2DDescription { Width = wide, Height = high, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess }), "LightFew.picture");
            view = new ShaderResourceView(_device, picture);
            to = new UnorderedAccessView(_device, picture);
        }

        private static void LetPictures()
        {
            foreach (IDisposable one in new IDisposable[] { _fewView, _waysView, _ownView, _fewTo, _waysTo, _ownTo, _few, _ways, _own })
                try { one?.Dispose(); } catch { }
            _fewView = _waysView = _ownView = null;
            _fewTo = _waysTo = _ownTo = null;
            _few = _ways = null;
            _own = null;
            _crowded = false;
            _unlooked = 0;
        }

        private static void Let()
        {
            LetPictures();
            foreach (IDisposable one in new IDisposable[] { _groupsTo, _groups, _countView, _countTo, _count, _smooth, _context })
                try { one?.Dispose(); } catch { }
            for (int n = 0; n < Counts.Length; n++)
            {
                try { Counts[n]?.Copy.Dispose(); Counts[n]?.Done.Dispose(); } catch { }
                Counts[n] = null;
            }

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
                LetLighting();
            }
        }

        private static void LetLighting()
        {
            lock (Gate)
                for (int n = 0; n < Lighting.Length; n++)
                {
                    try { Lighting[n]?.Dispose(); } catch { }
                    Lighting[n] = null;
                }
        }
    }
}
