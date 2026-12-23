using System;
using System.Collections.Generic;
using System.Linq;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The checker's own check of the first step of "Bounce and sky light" (LightFew.cs; tools\light-check.ps1 -What lean): the lighting's own shader, which asks the lattices first of all,
    // against the game's as this plugin patches it, pixel by pixel and bit for bit at the owner's size. "few" holds the two together with the lattices worked out and at rest, by day. Here the
    // lattices are in every state a game brings them into (just begun, fading in, blocks and ground changed, a ship driving, creeping, stopped and gone, the camera going on, the land in other
    // axes), under each sky (noon, overcast, a low sun, night with stars and a moon, lightning, a moon without air), by the camera's sky and as over a planet, and with each of what the frame
    // test holds back left out. Then the lower steps while the picture changes its size.
    internal static partial class LightCheck
    {
        private static uint[] Raw(Device device, Texture2D from)
        {
            DeviceContext c = device.ImmediateContext;
            Texture2DDescription d = from.Description;
            int wide = d.Width, high = d.Height, words = d.Format == Format.R32G32B32A32_Float ? 4 : 1;
            d.Usage = ResourceUsage.Staging;
            d.BindFlags = BindFlags.None;
            d.CpuAccessFlags = CpuAccessFlags.Read;
            var got = new uint[wide * high * words];
            using (var back = new Texture2D(device, d))
            {
                c.CopyResource(from, back);
                SharpDX.DataBox box = c.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                unsafe
                {
                    fixed (uint* to = got)
                        for (int y = 0; y < high; y++)
                            System.Buffer.MemoryCopy((byte*)box.DataPointer + (long)y * box.RowPitch, to + (long)y * wide * words, wide * words * 4, wide * words * 4);
                }

                c.UnmapSubresource(back, 0);
            }

            return got;
        }

        private static int Apart(uint[] a, uint[] b)
        {
            int n = 0;
            for (int k = 0; k < a.Length; k++)
                n += a[k] != b[k] ? 1 : 0;
            return n;
        }

        // The small picture of the sky's light, with the row for the night in it (Sky.PSGather's eighth): stars, and two moons.
        private static Vector4[] NightCells()
        {
            var cells = new Vector4[64];
            Array.Copy(SkyCells(), cells, 56);
            for (int k = 0; k < 32; k++)
                cells[k] = new Vector4(cells[k].X * 1e-4f, cells[k].Y * 1e-4f, cells[k].Z * 1e-4f, 1f);
            cells[32] = new Vector4(0f, -60000f, 0f, 60000f);
            cells[56] = new Vector4(2e-5f, 2.2e-5f, 3e-5f, -1f);
            cells[57] = new Vector4(1f, 1f, 1f, 2f);
            cells[58] = new Vector4(Ball, 0.1f);
            cells[59] = new Vector4(3e-4f, 3e-4f, 3.6e-4f, 0.6f);
            cells[60] = new Vector4(Vector3.Normalize(new Vector3(-0.6f, 0.3f, 0.2f)), 0.02f);
            cells[61] = new Vector4(5e-5f, 4e-5f, 3e-5f, 0.2f);
            return cells;
        }

        private static readonly string[] LeanSkies = { "noon", "overcast", "a low sun", "a moon without air", "night", "lightning" };

        private static void LeanSky(Device device, int sky)
        {
            SkyTimes = sky == 4 ? 1e-4 : 1.0;
            Light(sky > 3 ? 1 : sky);
            SendSky(device);
        }

        private static LightLattice.Told LeanTell(Vector3D camera, int sky)
        {
            LightLattice.Told told = Tell(camera);
            if (sky == 5)
            {
                told.DiscCount = 1;
                told.Discs[0] = new Vector4(Vector3.Normalize(new Vector3(0.3f, 0.6f, -0.5f)), 0.906f);
                told.Discs[1] = new Vector4(40f, 45f, 60f, 0f);
            }

            return told;
        }

        private static void Leaned(Device device, string vanilla, string folder)
        {
            _say("== every pixel by the lighting's own shader against the game's own, in every state of the lattices and under every sky (" + FewWide + " x " + FewHigh + ")");
            System.IO.Directory.CreateDirectory(folder);
            int wide = FewWide, high = FewHigh;
            const double near = 0.05;
            DeviceContext c = device.ImmediateContext;
            byte[] code = ShaderOverride.LightingAsPatched(vanilla, System.IO.Path.Combine(folder, "staging")), asking, fetching;
            string first = LightFew.LightingText(vanilla, 1);
            if (Environment.GetEnvironmentVariable("WS_LIGHT_FAULT") == "1")
            {
                // (To see that the check finds what it is for: the doubts about changed blocks are not heeded.)
                var sure = new System.Text.RegularExpressions.Regex(@"bool\s+LLSure\s*\([^{;]*\{\s*return");
                if (sure.Matches(first).Count != 1)
                    throw new InvalidOperationException("the reading no longer has the line the fault goes into");
                first = sure.Replace(first, "$0 true ||");
            }

            using (ShaderBin.Built built = ShaderBin.Compile(first, "__pixel_shader", "ps_5_0"))
                asking = built.Bytecode.Data;
            using (ShaderBin.Built built = ShaderBin.Compile(LightFew.LightingText(vanilla, 0), "__pixel_shader", "ps_5_0"))
                fetching = built.Bytecode.Data;
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WS_LIGHT_DUMP")))
            {
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, "lighting-game.bin"), code);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, "lighting-lean.bin"), asking);
            }

            string only = Environment.GetEnvironmentVariable("WS_LIGHT_VIEW"), onlyState = Environment.GetEnvironmentVariable("WS_LIGHT_STATE");
            int[] skies = (Environment.GetEnvironmentVariable("WS_LIGHT_SKY") ?? "0,1,2,3,4,5").Split(',').Select(int.Parse).ToArray();
            bool brief = Environment.GetEnvironmentVariable("WS_LIGHT_BRIEF") == "1";
            int hadStep = WeatherState.PerfLightPixels;
            var owned = new List<IDisposable>();
            T Own<T>(T one) where T : IDisposable
            {
                owned.Add(one);
                return one;
            }

            GroundRelief = 0.8;
            long pictures = 0, pixels = 0, other = 0, bad = 0, rawAsked = 0, rawOther = 0;
            try
            {
                Texture2D Room(int w, int h, Format format) => Own(new Texture2D(device, new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | (format == Format.R11G11B10_Float || format == Format.R32G32B32A32_Float && w == wide ? BindFlags.RenderTarget : 0) }));
                Texture2D depth = Room(wide, high, Format.R32_Float), colour = Room(wide, high, Format.R8G8B8A8_UNorm_SRgb), normal = Room(wide, high, Format.R10G10B10A2_UNorm), more = Room(wide, high, Format.R8G8B8A8_UNorm), sunlit = Room(wide, high, Format.R8_UNorm);
                Texture2D none = Room(wide, high, Format.R8G8_UInt), ao = Room(1, 1, Format.R8_UNorm), lut = Room(64, 64, Format.R32G32_Float), cells = Room(8, 8, Format.R32G32B32A32_Float), blank = Room(8, 8, Format.R32G32B32A32_Float);
                c.UpdateSubresource(new ushort[wide * high], none, 0, wide * 2);
                c.UpdateSubresource(new byte[] { 180, 0, 0, 0 }, ao, 0, 4);
                c.UpdateSubresource(Lut(), lut, 0, 64 * 8);
                c.UpdateSubresource(new Vector4[64], blank, 0, 8 * 16);
                var bound = new Dictionary<int, ShaderResourceView>();
                foreach (KeyValuePair<int, Texture2D> one in new Dictionary<int, Texture2D> { [0] = depth, [1] = colour, [2] = normal, [3] = more, [4] = none, [12] = ao, [19] = sunlit, [15] = lut, [ShaderOverride.SkyLightSlot] = cells })
                    bound[one.Key] = Own(new ShaderResourceView(device, one.Value));
                ShaderResourceView blankView = Own(new ShaderResourceView(device, blank));
                Texture2D target = Room(wide, high, Format.R11G11B10_Float), exact = Room(wide, high, Format.R32G32B32A32_Float);
                RenderTargetView into = Own(new RenderTargetView(device, target)), intoExact = Own(new RenderTargetView(device, exact));
                VertexShader whole;
                using (ShaderBin.Built built = ShaderBin.Compile("struct V { float4 p : SV_Position; float2 uv : TEXCOORD0; }; V main(uint i : SV_VertexID) { V v; v.uv = float2((i << 1) & 2, i & 2); v.p = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1); return v; }", "main", "vs_5_0"))
                    whole = Own(new VertexShader(device, built.Bytecode));
                PixelShader games = Own(new PixelShader(device, code)), lean = Own(new PixelShader(device, asking)), fetches = Own(new PixelShader(device, fetching));
                SamplerState smooth = Own(new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue }));
                Light(0);
                Buffer world = Own(World(device, out ShaderResourceView table)), worldPlain;
                Own(table);
                {
                    // (As World, with the sky of each place held back: FrameTest.LocalSky.)
                    var v = new Vector4[17];
                    v[0] = new Vector4(1234.5f, -60010.25f, 321.75f, 59000f);
                    v[1] = new Vector4((Vector3)Sun, 8000f);
                    v[2] = new Vector4(64, 32, 12f, 7.5f);
                    v[3] = new Vector4(0f, 12f, 1f, -60000f);
                    v[4] = new Vector4(3f, 2.9f, 2.7f, 1f);
                    v[5] = new Vector4(1f, 1f, 1f, 1f);
                    v[10] = new Vector4(0f, 1f, 1f, 0.1f);
                    worldPlain = Own(Buffer.Create(device, v, new BufferDescription(17 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                }

                Buffer frame = null;
                // `left`: 0 nothing left out; 1 the lattices not handed over (FrameTest.LatticeRead); 2 the sky's light not (FrameTest.SkyLight); 3 the lit sky blank, so that its alpha is nought.
                void Put(DeviceContext to, PixelShader with, Buffer by, int left, int sky, RenderTargetView on, int w = 0, int h = 0)
                {
                    w = w > 0 ? w : wide;
                    h = h > 0 ? h : high;
                    to.Rasterizer.SetViewport(0, 0, w, h);
                    to.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    to.VertexShader.Set(whole);
                    to.PixelShader.Set(with);
                    to.PixelShader.SetConstantBuffer(0, frame);
                    for (int s = 0; s < 4; s++)
                        to.PixelShader.SetSampler(s, smooth);
                    foreach (KeyValuePair<int, ShaderResourceView> one in bound)
                        to.PixelShader.SetShaderResource(one.Key, one.Value);
                    if (left == 2)
                        to.PixelShader.SetShaderResource(ShaderOverride.SkyLightSlot, null);
                    if (left == 3)
                        to.PixelShader.SetShaderResource(ShaderOverride.SkyLightSlot, blankView);
                    to.PixelShader.SetShaderResource(ShaderOverride.SkySeenSlot, left == 2 || sky == 3 ? null : _skyView);
                    LightLattice.Bind(to.PixelShader, left == 1);
                    LightLattice.BindLean(to.PixelShader, left == 1);
                    to.PixelShader.SetConstantBuffer(13, by);
                    to.PixelShader.SetShaderResource(120, by == null ? null : table);
                    to.PixelShader.SetSampler(13, smooth);
                    if (w != wide || h != high || WeatherState.PerfLightPixels > 0)
                    {
                        LightFew.Always = true;
                        LightFew.Work(device, to, bound[0], bound[2], frame, w, h);
                        LightFew.Always = false;
                    }

                    to.OutputMerger.SetRenderTargets(on);
                    to.Draw(3, 0);
                }

                uint[] Of(PixelShader with, Buffer by, int left, int sky, bool exactly = false)
                {
                    c.ClearRenderTargetView(exactly ? intoExact : into, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 0f));
                    Put(c, with, by, left, sky, exactly ? intoExact : into);
                    c.ClearState();
                    return Raw(device, exactly ? exact : target);
                }

                void Same(string what, Buffer by, int left, int sky)
                {
                    uint[] own = Of(games, by, left, sky), ours = Of(lean, by, left, sky);
                    int differ = Apart(own, ours);
                    pictures++;
                    pixels += own.Length;
                    other += differ;
                    if (differ == 0)
                        return;
                    int moved = Apart(own, Of(games, by, left, sky)), at = Enumerable.Range(0, own.Length).First(k => own[k] != ours[k]);
                    bad++;
                    if (bad <= 60)
                        _say("      " + what + ": " + differ + " PIXELS DIFFER (the game's own twice over: " + moved + "), the first at " + at % wide + "," + at / wide + ": " + own[at].ToString("X8") + " " + ours[at].ToString("X8"));
                }

                var skyCells = new Dictionary<int, Vector4[]>();
                BuildHard();
                var pictured = new Pictured();
                Vector3D eye = new Vector3D(0.0, 1.75, 0.0);
                Vector3D shipEye = Ship.At(-24, 0, -16) + new Vector3D(0, 3.4, 0);
                var views = new List<View>
                {
                    new View { Name = "among the posts", At = Base.At(30, 4, 22) + eye, To = Base.At(8, 8, 8), Wide = 85 },
                    new View { Name = "through the doorway", At = Base.At(34, 4, 46) + eye, To = Base.At(72, 7, 40), Wide = 75 },
                    new View { Name = "at the railing", At = Base.At(24, 4, 70) + eye, To = Base.At(34, 4.5, 82), Wide = 85 },
                    new View { Name = "the room with a window", At = Base.At(90, 4, 30) + eye, To = Base.At(56, 8, 48), Wide = 85 },
                    new View { Name = "before the hangar", At = Base.At(20, 4, 150) + eye, To = Base.At(40, 10, 60), Wide = 80 },
                    new View { Name = "hills by the ship", At = shipEye, To = Ship.At(16, 2, 22), Wide = 75 },
                };
                Fine.Clear();
                var rail = new Bars { On = Base };
                for (double x = 4; x <= 48; x += 2)
                    rail.Add(x, 4, 78, x + 0.1, 5.7, 78.1);
                foreach (double y in new[] { 4.6, 5.15, 5.65 })
                    rail.Add(4, y, 78.02, 48, y + 0.065, 78.085);
                Fine.Add(rail);
                MatrixD home = Ship.World;
                WeatherState.PerfLightPixels = 0;
                foreach (View view in views)
                {
                    if (only != null && !view.Name.Contains(only))
                        continue;
                    long had = pictures, hadBad = bad;
                    LeanSky(device, 0);
                    double tanX = Math.Tan(view.Wide * Math.PI / 360.0), tanY = tanX * high / wide;
                    MatrixD look = MatrixD.CreateWorld(view.At, Vector3D.Normalize(view.To - view.At), new Vector3D(0, 1, 0));
                    Picture(view, look, tanX, tanY, near, pictured);
                    c.UpdateSubresource(pictured.Colour, colour, 0, wide * 4);
                    c.UpdateSubresource(pictured.More, more, 0, wide * 4);
                    c.UpdateSubresource(pictured.Sunlit, sunlit, 0, wide);
                    // (Two pictures of it: as it is, and with every surface laid at a depth and facing a way of its own: the lattices are asked from everywhere.)
                    var plainDepth = (float[])pictured.Depth.Clone();
                    var plainNormal = (uint[])pictured.Normal.Clone();
                    Blades(pictured);
                    void Surfaces(bool blades)
                    {
                        var kinds = new uint[wide * high];
                        uint[] from = blades ? pictured.Normal : plainNormal;
                        for (int k = 0; k < kinds.Length; k++)
                            kinds[k] = from[k] & 0x3fffffff | (uint)((k % wide / 48 + k / wide / 48) % 4) << 30;
                        c.UpdateSubresource(blades ? pictured.Depth : plainDepth, depth, 0, wide * 4);
                        c.UpdateSubresource(kinds, normal, 0, wide * 4);
                    }

                    frame?.Dispose();
                    frame = Buffer.Create(device, Frame(look, tanX, tanY, near, wide, high), new BufferDescription(2048, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                    bool blade = false;
                    Surfaces(false);

                    // One state, under all skies: the lattices are run once more under each and then left as they stand for both shaders.
                    void State(string name, bool all = true, Vector3D? from = null)
                    {
                        if (onlyState != null && !name.Contains(onlyState))
                            return;
                        blade = !blade;
                        Surfaces(blade);
                        foreach (int sky in all && !brief ? skies : skies.Skip((int)(pictures % skies.Length)).Take(1))
                        {
                            LeanSky(device, sky);
                            if (!skyCells.TryGetValue(sky, out Vector4[] lit))
                            {
                                lit = new Vector4[64];
                                Array.Copy(sky == 4 ? NightCells() : SkyCells(), lit, sky == 4 ? 64 : 56);
                                skyCells[sky] = lit;
                            }

                            c.UpdateSubresource(lit, cells, 0, 8 * 16);
                            LightLattice.Run(device, LeanTell(from ?? view.At, sky));
                            string what = view.Name + (blade ? " (blades)" : "") + ", " + LeanSkies[sky] + ", " + name;
                            Same(what, null, 0, sky);
                            Same(what + ", over a planet", world, 0, sky);
                            // (And with all its bits, to know how often the two are a last bit apart before the picture rounds it off.)
                            foreach (Buffer by in new[] { null, world })
                            {
                                uint[] a = Of(games, by, 0, sky, true), b = Of(lean, by, 0, sky, true);
                                long hadRaw = rawOther;
                                rawAsked += a.Length / 4;
                                for (int k = 0; k < a.Length; k += 4)
                                    rawOther += a[k] != b[k] || a[k + 1] != b[k + 1] || a[k + 2] != b[k + 2] ? 1 : 0;
                                if (rawOther != hadRaw && Environment.GetEnvironmentVariable("WS_LIGHT_RAW") == "1")
                                    _say("      " + what + (by == null ? "" : ", over a planet") + ": " + (rawOther - hadRaw) + " pixels a last bit or more apart before the picture rounds them");
                            }

                            if (!name.Contains("worked out"))
                                continue;
                            Same(what + ", no lattices", null, 1, sky);
                            Same(what + ", no lattices, over a planet", world, 1, sky);
                            Same(what + ", no light of the sky", null, 2, sky);
                            Same(what + ", no light of the sky, over a planet", world, 2, sky);
                            Same(what + ", a blank sky", world, 3, sky);
                            Same(what + ", the sky by place held back", worldPlain, 0, sky);
                        }
                    }

                    void Go(int frames, Vector3D? at = null)
                    {
                        for (int n = 0; n < frames; n++)
                        {
                            LightLattice.Run(device, Tell(at ?? view.At));
                            c.Flush();
                        }
                    }

                    LightLattice.Release();
                    _ground = null;
                    Lags = Vector3D.Zero;
                    int done = 0;
                    foreach (int until in new[] { 1, 3, 8, 16, 30, 50 })
                    {
                        Go(until - done);
                        done = until;
                        State("frame " + until + " from nothing", until == 8 || until == 30);
                    }

                    Settle(device, view.At);
                    State("worked out");
                    State("worked out, once more");          // (the other of the two pictures)
                    Lags = new Vector3D(0.15, 0.05, -0.12);
                    Go(2);
                    State("the camera 0.2 m on");
                    Lags = new Vector3D(0.35, 1.1, -0.2);
                    Go(2);
                    State("the camera 1.2 m on");
                    Lags = Vector3D.Zero;
                    for (int n = 20; n > 0; n--)
                    {
                        Lags = new Vector3D(-1.0, 0.25, 0.0);
                        Go(1, view.At - Lags * n);
                    }

                    State("flying in at 60 m/s");
                    Lags = Vector3D.Zero;
                    Go(1);
                    State("stopped dead", false);
                    Go(20);
                    Base.Fill(26, 4, 16, 27, 14, 30, 3, Colour(0.5, 0.5, 0.5));
                    Base.Fill(56, 4, 36, 57, 12, 46, 1, Colour(0.2, 0.2, 0.2));
                    Base.Fill(30, 4, 70, 31, 12, 78, 3, Colour(0.5, 0.5, 0.5));
                    Go(1);
                    State("a wall and a pane built this frame");
                    Go(2);
                    State("a wall and a pane built four frames ago", false);
                    Go(30);
                    Base.Fill(26, 4, 16, 27, 14, 30, 0, 0);
                    Base.Fill(56, 4, 36, 57, 12, 46, 0, 0);
                    Base.Fill(30, 4, 70, 31, 12, 78, 0, 0);
                    Go(1);
                    State("they are gone again", false);
                    GroundHeap = Base.At(-3, 2, 30);
                    GroundPit = Ship.At(16, 0, 24) + new Vector3D(0.0, -1.0, 0.0);
                    _ground = null;
                    Go(1);
                    State("the ground dug and heaped");
                    GroundPit = GroundHeap = null;
                    _ground = null;
                    Go(20);
                    Ship.Velocity = (Vector3)Base.Way(0.0, 0.0, -12.0);
                    for (int n = 1; n <= 30; n++)
                    {
                        MatrixD at = home;
                        at.Translation += Base.Way(0.0, 0.0, -8.0 * n / 40.0);
                        Ship.Place(at);
                        Go(1);
                        if (n == 2 || n == 12 || n == 30)
                            State("the ship driving, frame " + n, n == 12);
                    }

                    Ship.Velocity = Vector3.Zero;
                    Go(6);
                    State("the ship just stopped");
                    Go(60);
                    MatrixD there = Ship.World;
                    for (int n = 1; n <= 40; n++)
                    {
                        MatrixD at = MatrixD.CreateRotationY(0.0006 * n) * there;
                        at.Translation = there.Translation + Base.Way(0.1 * n / 60.0, 0.03 * n / 60.0, 0.0);
                        Ship.Place(at);
                        Go(1);
                    }

                    State("the ship creeping and turning");
                    Ship.Away = true;
                    Go(5);
                    State("the ship gone", false);
                    Ship.Away = false;
                    Ship.Place(home);
                    Go(5);
                    State("the ship back", false);
                    GroundTurn = 0.95;
                    GroundFrame = 2;
                    Go(3);
                    State("the land laid in other axes");
                    GroundTurn = 0.6;
                    GroundFrame = 1;
                    _say("   " + view.Name + ": " + (pictures - had) + " pictures drawn by both, " + (bad == hadBad ? "every pixel of each the same to the last bit" : bad - hadBad + " OF THEM DIFFER"));
                }

                // The lower steps while the game's picture changes its size, and back to the first between: what stood on the card before must leave nothing behind.
                if (only == null && onlyState == null)
                {
                    LeanSky(device, 1);
                    View view = views[views.Count - 1];
                    c.UpdateSubresource(skyCells[skyCells.ContainsKey(1) ? 1 : skyCells.Keys.First()], cells, 0, 8 * 16);
                    LightLattice.Release();
                    _ground = null;
                    Settle(device, view.At);
                    double tanX = Math.Tan(view.Wide * Math.PI / 360.0);
                    MatrixD look = MatrixD.CreateWorld(view.At, Vector3D.Normalize(view.To - view.At), new Vector3D(0, 1, 0));
                    int wrong = 0, sizes = 0;
                    foreach (int step in new[] { 1, 2, 0, 2, 1 })
                        foreach ((int w, int h) in new[] { (3840, 2160), (1920, 1080), (2561, 1441), (1280, 1024), (3840, 2160) })
                        {
                            WeatherState.PerfLightPixels = step;
                            LightLattice.Run(device, Tell(view.At));
                            frame.Dispose();
                            frame = Buffer.Create(device, Frame(look, tanX, tanX * h / w, near, w, h), new BufferDescription(2048, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                            uint[] Drawn(PixelShader with)
                            {
                                c.ClearRenderTargetView(into, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 0f));
                                Put(c, with, null, 0, 1, into, w, h);
                                c.ClearState();
                                return Raw(device, target);
                            }

                            uint[] now = Drawn(step == 0 ? lean : fetches), anew;
                            if (step == 0)
                                anew = Drawn(games);
                            else
                            {
                                LightFew.Release();
                                anew = Drawn(fetches);
                            }

                            int differ = Apart(now, anew);
                            sizes++;
                            wrong += differ == 0 ? 0 : 1;
                            if (differ != 0)
                                _say("      step " + step + " at " + w + " x " + h + ": " + differ + " PIXELS ARE NOT WHAT THEY ARE MADE ANEW");
                        }

                    WeatherState.PerfLightPixels = 0;
                    _failed |= wrong != 0;
                    _say("   the picture's size changed and the step moved: " + (wrong == 0 ? "all " + sizes + " pictures are what they are made anew" : wrong + " OF " + sizes + " WRONG"));
                }

                _failed |= bad != 0 || pictures == 0;
                _say("   ALL: " + pictures + " pictures, " + pixels + " pixels: " + (other == 0 ? "every one the same to the last bit" : other + " PIXELS DIFFER in " + bad + " pictures") + "; before the picture rounds them " + rawOther + " of " + rawAsked + " are a last bit or more apart");
                frame?.Dispose();
            }
            finally
            {
                c.ClearState();
                WeatherState.PerfLightPixels = hadStep;
                SkyTimes = 1.0;
                GroundRelief = 0.0;
                GroundPit = GroundHeap = null;
                GroundTurn = 0.6;
                GroundFrame = 1;
                Lags = Vector3D.Zero;
                Fine.Clear();
                _ground = null;
                LightLattice.Release();
                for (int k = owned.Count - 1; k >= 0; k--)
                    owned[k].Dispose();
            }
        }

        // What a frame of the lattices takes of the card while things change, with the looking at what lies between the points as an earlier build had it (WS_LIGHT_WAS_LINKS: that
        // build's LightLattice.hlsl) and as it is: by frames, for it is the dearest frame that is seen. (-What links; alone on the card.)
        private static void Links(Device device)
        {
            string wasAt = Environment.GetEnvironmentVariable("WS_LIGHT_WAS_LINKS");
            if (string.IsNullOrEmpty(wasAt))
                throw new InvalidOperationException("WS_LIGHT_WAS_LINKS is not set: LightLattice.hlsl of an earlier build");
            _say("== a frame of the lattices while things change, as it was and as it is, ms");
            var parts = (ComputeShader[])typeof(LightLattice).GetField("Parts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
            const float work = 1.69f;
            GroundRelief = 0.8;
            try
            {
                using (ShaderBin.Built built = ShaderBin.Compile(ShaderText.Whole("#define LL_PART 4\n" + System.IO.File.ReadAllText(wasAt)), "main", "cs_5_0"))
                using (var was = new ComputeShader(device, built.Bytecode))
                {
                    var took = new Dictionary<string, List<double>[]>();
                    var order = new List<string>();
                    for (int round = 0; round < 6; round++)
                    {
                        int which = round % 2;
                        LightLattice.Release();
                        _ground = null;
                        BuildHard();
                        MatrixD home = Ship.World;
                        Light(0);
                        SendSky(device);
                        Vector3D camera = Base.At(48, 10, 90);
                        ComputeShader now = null;
                        void Frames1(string name, int count, Action<int> before = null)
                        {
                            if (!took.TryGetValue(name, out List<double>[] of))
                            {
                                took[name] = of = new[] { new List<double>(), new List<double>() };
                                order.Add(name);
                            }

                            for (int n = 0; n < count; n++)
                            {
                                before?.Invoke(n);
                                LightLattice.Told told = Tell(camera);
                                told.Budget = (int)(14336f * work);
                                double ms = Timed(device, 1, () => LightLattice.Run(device, told), null);
                                if (now == null)
                                    now = parts[4];
                                parts[4] = which == 0 ? was : now;
                                // (The least of the rounds, frame by frame.)
                                if (of[which].Count <= n)
                                    of[which].Add(ms);
                                else
                                    of[which][n] = Math.Min(of[which][n], ms);
                            }
                        }

                        Frames1("(begun)", 1);
                        Frames1("from nothing", 90);
                        for (int n = 0; n < 200; n++)
                            LightLattice.Run(device, Tell(camera));
                        Frames1("nothing to do", 20);
                        Frames1("a block built", 12, n => { if (n == 0) Base.Fill(30, 4, 20, 31, 16, 36, 3, Colour(0.5, 0.5, 0.5)); });
                        Frames1("walking 40 m", 120, n => { Lags = new Vector3D(0.3, 0.0, 0.1); camera += Lags; });
                        Frames1("flying 180 m at 60 m a second", 180, n => { Lags = new Vector3D(-1.0, 0.0, 0.0); camera += Lags; });
                        Lags = Vector3D.Zero;
                        camera = Base.At(48, 10, 90);
                        for (int n = 0; n < 200; n++)
                            LightLattice.Run(device, Tell(camera));
                        Frames1("the ship knocked aside and at rest again", 60, n =>
                        {
                            if (n > 0)
                                return;
                            MatrixD at = home;
                            at.Translation += new Vector3D(0.012, 0.0, 0.005);
                            Ship.Place(at);
                        });
                        Frames1("the land in other axes", 60, n => { if (n == 0) { GroundTurn = 0.95; GroundFrame = 2; } });
                        GroundTurn = 0.6;
                        GroundFrame = 1;
                        parts[4] = now;
                    }

                    foreach (string name in order)
                    {
                        List<double> a = took[name][0], b = took[name][1];
                        int worst = Enumerable.Range(0, a.Count).OrderByDescending(n => b[n] - a[n]).First();
                        _say("   " + name.PadRight(42) + a.Count.ToString().PadLeft(4) + " frames: in all " + F(a.Sum(), "0.00") + " -> " + F(b.Sum(), "0.00") + "; the dearest " + F(a.Max(), "0.000") + " -> " + F(b.Max(), "0.000")
                            + "; the frame that gained most (" + worst + ") " + F(a[worst], "0.000") + " -> " + F(b[worst], "0.000") + "; the ten most +" + string.Join(" +", Enumerable.Range(0, a.Count).Select(n => b[n] - a[n]).OrderByDescending(v => v).Take(10).Select(v => F(v, "0.00"))));
                    }
                }
            }
            finally
            {
                GroundRelief = 0.0;
                GroundTurn = 0.6;
                GroundFrame = 1;
                Lags = Vector3D.Zero;
                _ground = null;
                LightLattice.Release();
            }
        }
    }
}
