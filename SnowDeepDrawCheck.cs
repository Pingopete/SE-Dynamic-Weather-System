using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    // 3D snow as the game will draw it, outside the game (tools\snow3d-draw-check.ps1): the drawing part itself (SnowDeepDraw.cs) puts its sheet, its shadow and the light through it into the same pictures that the
    // game's frame has, over the made-up ground, drifts and blocks of the trial (OverlayCheck.SnowDeep.cs, from which this is taken; Shaders\Snow3dSheetTest.hlsl hands them over in the contract's shape).
    // The painted snow beneath is the real overlay's, and both are lit by the game's own lighting shader as the plugin puts it in place, lamps by the game's own for lamps.
    // Nothing here is used by the game.
    internal static unsafe partial class OverlayCheck
    {
        private static readonly Snowy[] DrawSkies =
        {
            new Snowy { Name = "lamp", Sun = Way(28, 24), Beam = new Vector3(0.0000030f, 0.0000033f, 0.0000038f), Zenith = new Vector3(0.00009f, 0.00012f, 0.00022f), Horizon = new Vector3(0.00020f, 0.00024f, 0.00034f), Moon = true, Key = 0.30f },
            new Snowy { Name = "evening", Sun = Way(320, 4), Beam = new Vector3(0.34f, 0.16f, 0.065f), Zenith = new Vector3(0.012f, 0.020f, 0.048f), Horizon = new Vector3(0.062f, 0.045f, 0.045f), Glow = new Vector3(0.3f, 0.14f, 0.05f), Key = 0.36f },
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct Lamp { public Matrix Shape, Shadow; public Vector3 Position; public float Range; public Vector3 Colour; public float FallOff; public float Gloss, Diffuse, P0, P1; public Vector3 Up; public float Aperture; public Vector3 Way; public float Fine; }

        private sealed class GameIncludes : Include
        {
            public string At;
            private readonly Dictionary<Stream, string> _dirs = new Dictionary<Stream, string>();
            public IDisposable Shadow { get; set; }
            public Stream Open(IncludeType type, string fileName, Stream parentStream)
            {
                string at = Path.Combine(type != IncludeType.Local ? At : parentStream != null && _dirs.TryGetValue(parentStream, out string of) ? of : Path.Combine(At, "Lighting"), fileName);
                Stream stream = new MemoryStream(File.ReadAllBytes(at));
                _dirs[stream] = Path.GetDirectoryName(at);
                return stream;
            }
            public void Close(Stream stream) { _dirs.Remove(stream); stream.Dispose(); }
            public void Dispose() { }
        }

        /// <summary>`what`: pictures, times, walk, steady. `depths`: metres of snow, one after the other; 0 = the painted snow of today.</summary>
        internal static bool Snow3D(string stub, string deep, string overlay, string settings, string content, string what, string stands, string skies, string depths, int wide, int high, bool hardware, string folder, Action<string> say)
        {
            var held = new List<IDisposable>();
            Vector3[] lowWas = (Vector3[])DeepLow.Clone(), highWas = (Vector3[])DeepHigh.Clone();
            string builtIn = Settings.Snapshot(), vanilla = Path.Combine(content, "Shaders");
            CultureInfo plain = CultureInfo.InvariantCulture;
            string F(double v, string form) => v.ToString(form, plain);
            float Asked(string name, float not) => float.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Float, plain, out float v) ? v : not;
            try
            {
                Settings.Restore(builtIn);
                Settings.Restore(settings);
                MakeWorld();
                byte[] block = null, ours = null, now = null, spot = null;
                var kinds = new[] { ("VSFull", "vs_5_0", ""), ("CSGround", "cs_5_0", ""), ("CSDrift", "cs_5_0", ""), ("CSGiveGround", "cs_5_0", ""), ("VSGround", "vs_5_0", ""), ("VSBlocks", "vs_5_0", ""), ("CSGiveMark", "cs_5_0", ""), ("PSGround", "ps_5_0", ""), ("PSBlocks", "ps_5_0", ""),
                    ("CSGiveLies", "cs_5_0", ""), ("CSGiveDrift", "cs_5_0", ""), ("PSClear", "ps_5_0", ""), ("PSCorner", "ps_5_0", ""), ("VSModels", "vs_5_0", ""), ("PSModels", "ps_5_0", ""), ("VSThing", "vs_5_0", ""), ("PSThing", "ps_5_0", ""), ("PSClearThings", "ps_5_0", ""), ("PSCornerThings", "ps_5_0", ""), ("PSCornerGame", "ps_5_0", "") };
                var built = new byte[kinds.Length][];
                Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = 6 }, new Action[]
                {
                    () => block = SnowBuilt(stub, "PSGame", "ps_5_0", overlay, "STUB_WITH_OVERLAY=1", "STUB_KIND=1", "STUB_GAME=1", "RENDERING_PASS=0"),
                    () => ours = SnowBuilt(stub, "PSGame", "ps_5_0", overlay, "STUB_WITH_OVERLAY=1", "STUB_KIND=3", "STUB_GAME=3", "RENDERING_PASS=0", "USE_VOXEL_DATA=1"),
                    () => { using (ShaderBin.Built made0 = ShaderBin.Compile(LightFew.LightingText(vanilla, 3), "__pixel_shader", "ps_5_0")) now = made0.Bytecode.Data; },
                    () => { using (var includes = new GameIncludes { At = vanilla }) using (CompilationResult made0 = ShaderBytecode.Compile(File.ReadAllText(Path.Combine(vanilla, "Lighting", "LightSpot.hlsl")), "__pixel_shader", "ps_5_0", ShaderFlags.OptimizationLevel1, EffectFlags.None, null, includes, "LightSpot.hlsl")) spot = made0.Bytecode?.Data ?? throw new InvalidOperationException(made0.Message); },
                }.Concat(kinds.Select((kind, n) => (Action)(() => built[n] = SnowBuilt(deep, kind.Item1, kind.Item2, "", kind.Item3.Length > 0 ? new[] { kind.Item3 } : new string[0])))).ToArray());

                Device device = _device = TestDevice ?? Keep(held, new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None));
                DeviceContext c = _context = device.ImmediateContext;
                say("on " + Card() + ", " + wide + " x " + high);
                VertexShader VS(int n) => Keep(held, new VertexShader(device, built[n]));
                PixelShader PS(int n) => Keep(held, new PixelShader(device, built[n]));
                ComputeShader CS(int n) => Keep(held, new ComputeShader(device, built[n]));
                VertexShader vsFull = _vs = VS(0), vsGround = VS(4), vsBlocks = VS(5);
                ComputeShader csGround = CS(1), csDrift = CS(2), csGive = CS(3), csMark = CS(6), csLies = CS(9), csGiveDrift = CS(10);
                PixelShader psGround = PS(7), psBlocks = PS(8), psClear = PS(11), psCorner = PS(12), psCornerGame = PS(19), psSpot = Keep(held, new PixelShader(device, spot));
                VertexShader vsThing = VS(15);
                PixelShader psThing = PS(16), psClearThings = PS(17), psCornerThings = PS(18);
                PixelShader psBlock = Keep(held, new PixelShader(device, block)), psOurs = Keep(held, new PixelShader(device, ours)), litNow = Keep(held, new PixelShader(device, now));
                Buffer Numbers(int bytes) => Keep(held, new Buffer(device, new BufferDescription(bytes, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                _frameBuffer = Numbers(22 * 16);
                _extraBuffer = Numbers(ShelterFeed.FloatCount * 4);
                Buffer deepNumbers = Numbers(32 * 16), partNumbers = Numbers(32), frame = Numbers(2048), lampNumbers = Numbers(Marshal.SizeOf(typeof(Lamp)));
                SamplerStateDescription round = SamplerStateDescription.Default();
                round.Filter = Filter.MinMagMipLinear;
                round.AddressU = round.AddressV = round.AddressW = TextureAddressMode.Wrap;
                SamplerState wrap = Keep(held, new SamplerState(device, round));
                round.AddressU = round.AddressV = round.AddressW = TextureAddressMode.Clamp;
                SamplerState smooth = Keep(held, new SamplerState(device, round));
                RasterizerStateDescription cuts = RasterizerStateDescription.Default();
                cuts.CullMode = CullMode.None;
                RasterizerState raster = _raster = Keep(held, new RasterizerState(device, cuts));
                DepthStencilStateDescription nearest = DepthStencilStateDescription.Default();
                nearest.DepthComparison = Comparison.Greater;
                DepthStencilState nearer = Keep(held, new DepthStencilState(device, nearest));
                BlendStateDescription adds = BlendStateDescription.Default();
                adds.RenderTarget[0].IsBlendEnabled = true;
                adds.RenderTarget[0].SourceBlend = adds.RenderTarget[0].DestinationBlend = adds.RenderTarget[0].SourceAlphaBlend = adds.RenderTarget[0].DestinationAlphaBlend = BlendOption.One;
                adds.RenderTarget[0].BlendOperation = adds.RenderTarget[0].AlphaBlendOperation = BlendOperation.Add;
                BlendState add = Keep(held, new BlendState(device, adds));
                adds.RenderTarget[0].SourceBlend = adds.RenderTarget[0].SourceAlphaBlend = BlendOption.Zero;
                adds.RenderTarget[0].DestinationBlend = BlendOption.SourceColor;
                adds.RenderTarget[0].DestinationAlphaBlend = BlendOption.One;
                BlendState multiply = Keep(held, new BlendState(device, adds));
                ShaderResourceView soil = GamePicture(device, content, "Soil_cm.dds", true, held), crust = GamePicture(device, content, "Snow_01_ForAxisXZ_ng.dds", false, held);

                Paper[] made = new[] { Format.R32G32B32A32_Float, Format.R32G32B32A32_Float, Format.R32G32B32A32_Float, Format.R32G32B32A32_Float }.Select(one => Keep(held, new Paper(device, wide, high, one))).ToArray();
                Paper[] kept = new[] { Format.R8G8B8A8_UNorm_SRgb, Format.R10G10B10A2_UNorm, Format.R8G8B8A8_UNorm }.Select(one => Keep(held, new Paper(device, wide, high, one))).ToArray();
                Paper shade = Keep(held, new Paper(device, wide, high, Format.R8_UNorm)), none = Keep(held, new Paper(device, wide, high, Format.R8_UNorm)), lit = Keep(held, new Paper(device, wide, high, Format.R11G11B10_Float));
                Texture2D depthPicture = Keep(held, new Texture2D(device, new Texture2DDescription { Width = wide, Height = high, MipLevels = 1, ArraySize = 1, Format = Format.R32_Typeless, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.DepthStencil | BindFlags.ShaderResource }));
                DepthStencilView depthInto = Keep(held, new DepthStencilView(device, depthPicture, new DepthStencilViewDescription { Dimension = DepthStencilViewDimension.Texture2D, Format = Format.D32_Float }));
                ShaderResourceView depthFrom = Keep(held, new ShaderResourceView(device, depthPicture, new ShaderResourceViewDescription { Dimension = ShaderResourceViewDimension.Texture2D, Format = Format.R32_Float, Texture2D = new ShaderResourceViewDescription.Texture2DResource { MipLevels = 1 } }));
                (ShaderResourceView From, UnorderedAccessView Into) Map(int w, int slices, Format format)
                {
                    Texture2D picture = Keep(held, new Texture2D(device, new Texture2DDescription { Width = w, Height = w, MipLevels = 1, ArraySize = slices, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.UnorderedAccess | BindFlags.ShaderResource }));
                    return (Keep(held, new ShaderResourceView(device, picture)), Keep(held, new UnorderedAccessView(device, picture)));
                }

                const float near = 0.05f;
                var ground = Map(512, 1, Format.R32_Float);
                var drift = Map(512, 1, Format.R16G16B16A16_Float);
                var given0 = Map(512, 5, Format.R32_Float);
                var given1 = Map(512, 5, Format.R8G8_UNorm);
                var given2 = Map(256, 3, Format.R16G16_Float);
                var given3 = Map(512, 1, Format.R16G16_Float);
                UnorderedAccessView Many(ShaderResourceView of, bool array) { using (SharpDX.Direct3D11.Resource from = of.Resource) return Keep(held, new UnorderedAccessView(device, from)); }
                float ownSnow = Asked("WS_SNOW_OWN", 0f) / 100f;     // (metres of snow on the planet's own snow, of which there is some then, by WS_SNOW_REAL=1; what falls, -Depths, may be next to nothing: 0.0001)
                WeatherState.Snow3DOwn = 100f * ownSnow;
                float strong = Asked("WS_DEEP_THROUGH", 1f), blows = Asked("WS_DEEP_WIND", 0.8f), bearing = Asked("WS_DEEP_WAY", 55.2f), farDial = Asked("WS_DEEP_FAR", 1f), fade = Asked("WS_DEEP_FADE", 1f);
                ShaderResourceView Still<T>(T[] from, int w, int h, Format format, int bytes) where T : struct
                {
                    var picture = Keep(held, new Texture2D(device, new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }));
                    c.UpdateSubresource(from, picture, 0, w * bytes);
                    return Keep(held, new ShaderResourceView(device, picture));
                }

                ShaderResourceView stencil = Still(new ushort[wide * high], wide, high, Format.R8G8_UInt, 2), open = Still(new byte[] { 255 }, 1, 1, Format.R8_UNorm, 1), mirrors = Still(LightCheck.Lut(), 64, 64, Format.R32G32_Float, 8);
                var recordAs = new Texture2DDescription { Width = GroundRecord.Wide, Height = GroundRecord.Tall, MipLevels = 1, ArraySize = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource };
                _recordPicture = Keep(held, new Texture2D(device, recordAs));
                _recordPictureWas = Keep(held, new Texture2D(device, recordAs));
                _record = Keep(held, new ShaderResourceView(device, _recordPicture));
                var fallen = new Case { Name = "snow lies", Falling = Materials.Snow, Snow = 1f, LandSnow = 1f };
                SetWeather(fallen);

                var view = new View();
                MatrixD look = MatrixD.Identity;
                float[] deepIs = new float[32 * 4];
                bool blocks = Asked("WS_DEEP_BLOCKS", 0f) > 0f;       // (the game's own models in the place of the wall, the ship and the crate)
                VertexShader vsModels = VS(13);
                PixelShader psModels = PS(14);
                ShaderResourceView modelsAt = null;
                int modelCorners = 0;
                Vector4 snowLook = new Vector4(0.8f, 0.84f, 0.9f, 0.35f);
                Vector3 eyeNow = Vector3.Zero;
                var squares = new Vector4[5];
                bool real = Asked("WS_SNOW_REAL", 0f) > 0f;      // (the depth, the prints and the drifts are the real parts' then, over the same made-up ground)
                bool carves = what == "carve" || what == "film" || what == "carvetimes";       // (things go through the snow: SnowDeepDrawCheck.Carve.cs)
                bool filled = false;
                WeatherSurfaces.SnowDeep.TestNumbers = n =>
                {
                    n.Ground0 = squares[0]; n.Ground1 = squares[1]; n.Ground2 = squares[2]; n.Ground3 = squares[3]; n.Ground4 = squares[4];
                    if (real)
                        return n;
                    n.Wind = new Vector4((float)Math.Sin(bearing * Math.PI / 180.0), (float)Math.Cos(bearing * Math.PI / 180.0), blows, 0f);
                    n.Have = new Vector4(1f, 1f, 1f, Asked("WS_DEEP_NOPRINTS", 0f) > 0f ? 0f : 1f);
                    return n;
                };
                SnowDeepDraw.TestReady = !real;
                SnowDeepGround.MadeUp = true;

                void Put(int row, Vector3 v, float w) { deepIs[row * 4] = v.X; deepIs[row * 4 + 1] = v.Y; deepIs[row * 4 + 2] = v.Z; deepIs[row * 4 + 3] = w; }
                Vector3 Enu(Vector3 world) => new Vector3(Vector3.Dot(world, East), Vector3.Dot(world, North), Vector3.Dot(world, Up));

                void Compute(ComputeShader with, UnorderedAccessView into, int x, int y, int z)
                {
                    c.ClearState();
                    c.ComputeShader.Set(with);
                    c.ComputeShader.SetConstantBuffer(0, deepNumbers);
                    c.ComputeShader.SetConstantBuffer(1, partNumbers);
                    c.ComputeShader.SetSampler(0, wrap);
                    c.ComputeShader.SetSampler(1, smooth);
                    if (with != csGround) c.ComputeShader.SetShaderResource(0, ground.From);
                    if (with != csDrift && with != csGround) c.ComputeShader.SetShaderResource(1, drift.From);
                    c.ComputeShader.SetUnorderedAccessView(with == csMark || with == csLies ? 1 : with == csGiveDrift ? 2 : 0, into);
                    c.Dispatch(x, y, z);
                }

                // The maps of the other parts, whole, as they lie round the eye, for a frame of measure that begins at `begins`.
                Vector2 begins = Vector2.Zero;
                void Give0()
                {
                    Vector2 about = new Vector2(eyeNow.X, eyeNow.Y) - begins;
                    int fx = BitConverter.ToInt32(BitConverter.GetBytes(begins.X), 0), fy = BitConverter.ToInt32(BitConverter.GetBytes(begins.Y), 0);
                    void Slices(ComputeShader with, UnorderedAccessView into, int n, int slices, Func<int, float> cell, bool steps)
                    {
                        for (int k = 0; k < slices; k++)
                        {
                            float t = cell(k), by = steps ? 32f : 1f;
                            var at = new[] { (int)(Math.Round(about.X / t / by) * by) - n / 2, (int)(Math.Round(about.Y / t / by) * by) - n / 2, k, 0, fx, fy, 0, 0 };
                            if (steps)
                                squares[k] = new Vector4(at[0], at[1], t, 1f);
                            c.UpdateSubresource(at, partNumbers);
                            Compute(with, into, n / 8, n / 8, 1);
                        }
                    }

                    Slices(csGive, given0.Into, 512, 5, k => 0.05f * (1 << k), true);
                    Slices(csMark, given1.Into, 512, 5, k => 0.05f * (1 << k), true);
                    if (!real)
                    Slices(csLies, given2.Into, 256, 3, k => 0.25f * (1 << (2 * k)), false);
                    if (!real)
                    Slices(csGiveDrift, given3.Into, 512, 1, k => 0.125f, false);
                    c.ClearState();
                }

                // (The heights of the made-up ground, for the camera to stand on.)
                float[] groundIs = null;
                float GroundOf(float x, float y)
                {
                    float px = x + 256f, py = y + 256f;
                    int ix = (int)Math.Floor(px), iy = (int)Math.Floor(py);
                    px -= ix;
                    py -= iy;
                    float V(int a, int b) => groundIs[MathHelper.Clamp(a, 0, 511) + 512 * MathHelper.Clamp(b, 0, 511)];
                    return (V(ix, iy) * (1 - px) + V(ix + 1, iy) * px) * (1 - py) + (V(ix, iy + 1) * (1 - px) + V(ix + 1, iy + 1) * px) * py;
                }

                float[] ReadFloats(SharpDX.Direct3D11.Resource from, int w, int h, Format format)
                {
                    var back = new float[w * h];
                    using (var copy = new Texture2D(device, new Texture2DDescription { Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }))
                    {
                        c.CopyResource(from, copy);
                        SharpDX.DataBox box = c.MapSubresource(copy, 0, MapMode.Read, MapFlags.None);
                        for (int y = 0; y < h; y++)
                            Marshal.Copy(box.DataPointer + y * box.RowPitch, back, y * w, w);
                        c.UnmapSubresource(copy, 0);
                    }

                    return back;
                }

                void Numbers2(Snowy sky, float depth, bool sheet)
                {
                    Put(0, eyeNow, view.TanX);
                    Put(1, Enu(view.Right), view.TanY);
                    Put(2, Enu(view.Above), near);
                    Put(3, Enu(view.Ahead), Math.Max(eyeNow.Z - (groundIs == null ? 0f : GroundOf(eyeNow.X, eyeNow.Y)), 0.3f));
                    Put(4, sky.Moon ? sky.Sun : sky.Sun, 95f);
                    Put(5, new Vector3((float)Math.Sin(bearing * Math.PI / 180.0), (float)Math.Cos(bearing * Math.PI / 180.0), blows), depth);
                    Put(6, new Vector3(wide, high, 0f), 2.4f);
                    Put(7, sky.Beam * (Math.Max(WeatherState.SnowBright / 2.2f, 1f) * 0.9f), strong);
                    deepIs[32] = snowLook.X; deepIs[33] = snowLook.Y; deepIs[34] = snowLook.Z; deepIs[35] = snowLook.W;
                    Put(9, new Vector3(1e6f, 1e7f, 16f), 0f);
                    Put(10, blocks ? BlocksRight : Enu((Vector3)_base.Right), 0f);
                    Put(11, blocks ? Vector3.Backward : Enu((Vector3)_base.Up), 0f);      // (up is the third there)
                    Put(12, blocks ? Vector3.Cross(BlocksRight, Vector3.Backward) : Enu((Vector3)_base.Backward), 0f);
                    Put(13, East, 0f);
                    Put(14, North, 0f);
                    Put(15, Up, ownSnow > 0f ? 1f : 0f);
                    for (int k = 0; k < 8; k++)
                    {
                        Put(16 + k, DeepLow[k], 0f);
                        Put(24 + k, DeepHigh[k], 0f);
                    }

                    Give(deepNumbers, deepIs);
                }

                void Stage(VertexShader vertex, PixelShader with, DepthStencilView into, params RenderTargetView[] onto)
                {
                    c.ClearState();
                    c.OutputMerger.SetRenderTargets(into, onto);
                    c.OutputMerger.SetDepthStencilState(into != null ? nearer : null, 0);
                    c.Rasterizer.State = raster;
                    c.Rasterizer.SetViewport(0, 0, wide, high);
                    c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    c.VertexShader.Set(vertex);
                    c.VertexShader.SetConstantBuffer(0, deepNumbers);
                    c.VertexShader.SetSampler(0, wrap);
                    c.VertexShader.SetSampler(1, smooth);
                    c.VertexShader.SetShaderResource(0, ground.From);
                    c.PixelShader.Set(with);
                    c.PixelShader.SetConstantBuffer(0, deepNumbers);
                    c.PixelShader.SetSampler(0, wrap);
                    c.PixelShader.SetSampler(1, smooth);
                    c.PixelShader.SetShaderResource(0, ground.From);
                    c.PixelShader.SetShaderResource(8, soil);
                    c.PixelShader.SetShaderResource(9, crust);
                }

                SnowFrame snow = null;
                // The other parts themselves: a table that says the depth everywhere, the wall, the ship and the crate as grids, somebody who walks the track, a rover's wheels, the ship's feet, a wind.
                SnowDeepPrintsCheck.MadeGrid[] grids = null;
                var stepped = new int[1];
                SnowDeepPrintsCheck.MadeWalker Walker(Func<double, Vector2> goes) => new SnowDeepPrintsCheck.MadeWalker { Goes = goes, High = p => GroundOf(p.X, p.Y) };
                void Around(SnowFrame of, float depth, bool trail)
                {
                    SnowDeepLies.Release();
                    SnowDeepPrints.ReleaseForCheck();
                    SnowDeepPrints.Forget();
                    SnowDeepPrints.WindHeld = true;
                    SnowDeepPrints.PutWind(World(new Vector3((float)Math.Sin(bearing * Math.PI / 180.0), (float)Math.Cos(bearing * Math.PI / 180.0), 0f)) * (2f + 9.6f * blows));
                    var table = new GroundRecord.DeepTable { Frame = of, FirstX = -20, FirstY = -20, FirstZ = 10, StepUp = 35f, LowRadius = 59500f, Changed = 1 + (int)(depth * 1000f), Lies = new Vector4[41 * 41 * 16] };
                    for (int n = 0; n < table.Lies.Length; n++)
                        table.Lies[n] = new Vector4(depth, 1f, 0.8f, depth);
                    // (What a weather has left on its surface, by the ground record's own rule; 0: even.)
                    int weather = (int)Asked("WS_SNOW_WEATHER", 0f);
                    if (weather > 0)
                    {
                        Vector4 left = GroundRecord.Weathered(weather, bearing);
                        for (int n = 0; n < table.Works.Length; n++)
                            table.Works[n] = new Vector4(left.X, left.Y, left.Z, 0f);
                        for (int n = 0; n < table.Lies.Length; n++)
                            table.Lies[n].Z = left.W;
                        say("  the surface after weather " + weather + ": worked by the wind " + F(new Vector2(left.X, left.Y).Length(), "0.00") + ", thawed " + F(left.Z, "0.00") + ", fresh " + F(left.W, "0.00"));
                    }

                    SnowDeepLies.TestHand(table);
                    SnowDeepPrintsCheck.MadeGrid Grid(int first, int last, bool mobile)
                    {
                        Vector3 low = DeepLow[first], top = DeepHigh[first];
                        for (int k = first; k <= last; k++) { low = Vector3.Min(low, DeepLow[k]); top = Vector3.Max(top, DeepHigh[k]); }
                        MatrixD world = _base;
                        world.Translation = Vector3D.Transform((Vector3D)low, _base);
                        var one = new SnowDeepPrintsCheck.MadeGrid(world, 0.4, new Vector3I((int)Math.Ceiling((top.X - low.X) / 0.4f - 0.01f), (int)Math.Ceiling((top.Y - low.Y) / 0.4f - 0.01f), (int)Math.Ceiling((top.Z - low.Z) / 0.4f - 0.01f))) { Mobile = mobile };
                        for (int k = first; k <= last; k++) one.Box(DeepLow[k] - low, DeepHigh[k] - low);
                        return one;
                    }

                    FallShadow.Made = null;
                    if (blocks)
                    {
                        grids = BlockGrids(of, GroundOf);
                        return;
                    }

                    grids = new[] { Grid(0, 0, false), Grid(1, 6, true), Grid(7, 7, false) };
                    if (trail)
                    {
                        SnowDeepPrintsCheck.MadeWalker who = Walker(s => new Vector2(0.35f - 0.02f * (float)(s * s), 1f + (float)s));
                        while (who.Gone < 12.2) who.Tick(of, 1f / 60f, depth + ownSnow, stepped);
                    }

                    foreach (float x in new[] { 2.4f, 4.1f })
                    {
                        var track = new SnowDeepPrints.Track();
                        for (float y = 0.5f; y < 14f; y += 0.13f)
                            SnowDeepPrints.Rolled(ref track, of.Out(new Vector3(x, y, GroundOf(x, y))), North, 0.18f, 0.5f, depth + ownSnow, Up);
                    }

                    for (int k = 3; k < 7; k++)
                    {
                        Vector3 leg = Enu((Vector3)Vector3D.TransformNormal((Vector3D)(0.5f * (DeepLow[k] + DeepHigh[k])), _base));
                        SnowDeepPrints.Press(new SnowDeepPrints.Kept { At = of.Out(new Vector3(leg.X, leg.Y, GroundOf(leg.X, leg.Y))), Way = Vector3.Normalize((Vector3)_base.Right - Up * Vector3.Dot((Vector3)_base.Right, Up)), Long = 0.45f, Wide = 0.45f, Press = depth, Kind = SnowDeepPrints.Pad });
                    }
                }

                void StepAll(SnowFrame of)
                {
                    if (!real)
                    {
                        WeatherSurfaces.SnowDeep.StepDrawing(device, c, of);
                        return;
                    }

                    FallShadow.State state = FallShadow.Made;
                    if (state == null)
                    {
                        FallShadow.Made = state = SnowDeepPrintsCheck.StateOf(of.Camera, grids);
                        for (int way = 0; way < state.Goes.Length; way++) state.Goes[way] = -8f * Up;
                    }

                    state.Camera = state.CameraThen = of.Camera;
                    FallShadow.Send(device, c, state);
                    SnowDeepPrints.PutListed(of);
                    WeatherSurfaces.SnowDeep.Step(device, c, of);
                }

                int laid = 0;
                long count = 0;
                Vector3 filledAt = Vector3.Zero;
                float depthNow = -1f;
                // The camera, the numbers, and the heights under it.
                void Placed(Stand stand, Snowy sky, float depth, Vector3 eye, Vector3 to)
                {
                    eyeNow = eye;
                    view.Name = stand.Name;
                    view.Camera = _base.Translation + (Vector3D)World(eye);
                    look = MatrixD.CreateWorld(Vector3D.Zero, Vector3D.Normalize((Vector3D)World(to)), (Vector3D)Up);
                    view.Ahead = (Vector3)look.Forward;
                    view.Right = (Vector3)look.Right;
                    view.Above = (Vector3)look.Up;
                    view.TanX = (float)Math.Tan(stand.Lens * Math.PI / 360.0);
                    view.TanY = view.TanX * high / wide;
                    Numbers2(sky, depth, depth > 0f);
                    if (depth != depthNow)
                    {
                        Compute(csDrift, drift.Into, 64, 64, 1);
                        depthNow = depth;
                        filled = false;
                    }

                    if (depth <= 0f)
                        return;
                    snow = new SnowFrame
                    {
                        Number = ++count, Laid = laid, Planet = 1, Middle = _base.Translation - (Vector3D)Up * 60000.0, Origin = _base.Translation, East = East, North = North, Up = Up, Camera = view.Camera, Eye = eye, Seconds = 1f / 90f, Runs = 1f,
                        View = Matrix.CreateLookAt(Vector3.Zero, view.Ahead, view.Above), Sun = World(sky.Sun), Wide = wide, Tall = high, Fade = fade, Depth = 1f, Prints = 1f, Drifts = Asked("WS_DEEP_DRIFTS", 1f), Light = strong, Far = farDial, Relief = Asked("WS_SNOW_RELIEF", 1f),
                        Projection = new Matrix(1f / view.TanX, 0f, 0f, 0f, 0f, 1f / view.TanY, 0f, 0f, 0f, 0f, 0f, -1f, 0f, 0f, near, 0f),
                    };
                    SnowDeepDraw.TestDepth = depthFrom;
                    SnowDeepDraw.TestCrust = crust;
                    SnowDeepDraw.TestSun = new Vector4(World(sky.Sun), sky.Moon ? 60f : 95f);
                    SnowDeepDraw.TestLight = new Vector4(sky.Beam, 1f);
                    SnowDeepLies.Most = depth + ownSnow;
                    SnowDeepLies.EyeHigh = Math.Max(eye.Z - GroundOf(eye.X, eye.Y), 0.3f) + Asked("WS_DEEP_EYE", 0f);
                    SnowDeepDraw.TestNear = (int)Asked("WS_DEEP_NEAR", 0f);
                    if (!real && SnowDeepPrints.BinsView == null && !carves)
                        SnowDeepStubs.Fill(device, c, snow, "p");
                    SnowDeepGround.View = given0.From;
                    SnowDeepGround.MarkView = given1.From;
                    if (!real)
                    {
                        SnowDeepLies.View = given2.From;
                        SnowDeepPrints.DriftView = given3.From;
                    }

                    bool first = !filled;
                    if (!filled || (eye - filledAt).Length() > 0.5f)
                    {
                        // (Walking a little the maps stay, as the real ones do with their steps.)
                        Give0();
                        if (!filled)
                            snow.Laid = ++laid;
                        filled = true;
                        filledAt = eye;
                    }

                    if (real && first)
                        Around(snow, depth, what != "walk");
                    if (real && what == "walk" && !first)
                    {
                        snow.Seconds = 1f / 25f;
                        StepAll(snow);
                        c.ClearState();
                        return;
                    }

                    // (With the real parts until nothing of the drifts, the prints and the depth is on its way any more.)
                    int still = 0, most = real ? 4000 : 16;
                    for (int n = 0; n < most; n++)
                    {
                        if (real)
                        {
                            snow.Seconds = 0.1f;
                            snow.Number = ++count;
                            StepAll(snow);
                            still = SnowDeepDraw.Ready && SnowDeepLies.Ready && SnowDeepPrints.Ready && SnowDeepDraw.LastMade == 0 && !SnowDeepPrints.DriftsWait ? still + 1 : 0;
                            if (still > 8)
                                break;
                            continue;
                        }

                        WeatherSurfaces.SnowDeep.StepDrawing(device, c, snow);
                        if (SnowDeepDraw.Ready && SnowDeepDraw.LastMade == 0)
                            break;
                    }

                    if (!SnowDeepDraw.Ready)
                        throw new InvalidOperationException("the heights were not ready after sixteen frames: " + SnowDeepDraw.Status);
                    c.ClearState();
                }

                // The things of the carving's pictures (SnowDeepDrawCheck.Carve.cs): their corners, and boxes for their shadows.
                Moving moving = null;
                Buffer thingBuffer = null, boxBuffer = null;
                ShaderResourceView thingFrom = null, boxFrom = null;
                void GiveThings()
                {
                    foreach (IDisposable one in new IDisposable[] { thingFrom, boxFrom, thingBuffer, boxBuffer })
                        one?.Dispose();
                    thingBuffer = Buffer.Create(device, BindFlags.ShaderResource, moving.Corners.ToArray(), 0, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 32);
                    boxBuffer = Buffer.Create(device, BindFlags.ShaderResource, moving.Boxes.ToArray(), 0, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 64);
                    thingFrom = new ShaderResourceView(device, thingBuffer);
                    boxFrom = new ShaderResourceView(device, boxBuffer);
                }

                float[] extra = null;
                void Sheet()
                {
                    c.ClearState();
                    SnowDeepDraw.Sheet(device, c, snow, kept.Select(one => one.Into).ToArray(), depthInto);
                }

                void Shade()
                {
                    c.ClearState();
                    SnowDeepDraw.Shade(device, c, snow, shade.Into);
                }

                void Through()
                {
                    c.ClearState();
                    SnowDeepDraw.Through(device, c, snow, lit.Into);
                }

                void Clear()
                {
                    Stage(vsFull, psClear, null, shade.Into);
                    c.PixelShader.SetShaderResource(4, depthFrom);
                    c.Draw(3, 0);
                    if (boxFrom == null)
                        return;
                    c.PixelShader.Set(psClearThings);
                    c.PixelShader.SetShaderResource(21, boxFrom);
                    c.OutputMerger.SetBlendState(multiply);
                    c.Draw(3, 0);
                    c.OutputMerger.SetBlendState(null);
                }

                void Drawn(Stand stand, Snowy sky, float depth, bool alone = false)
                {
                    Stage(vsGround, psGround, depthInto, made.Select(one => one.Into).ToArray());
                    c.ClearDepthStencilView(depthInto, DepthStencilClearFlags.Depth, 0f, 0);
                    foreach (Paper one in made)
                        c.ClearRenderTargetView(one.Into, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                    c.Draw(6 * 509 * 509, 0);
                    c.VertexShader.Set(blocks ? vsModels : vsBlocks);
                    c.PixelShader.Set(blocks ? psModels : psBlocks);
                    c.VertexShader.SetShaderResource(3, modelsAt);
                    c.Draw(blocks ? modelCorners : 36 * 8, 0);
                    if (thingFrom != null)
                    {
                        c.VertexShader.Set(vsThing);
                        c.PixelShader.Set(psThing);
                        c.VertexShader.SetShaderResource(20, thingFrom);
                        c.Draw(moving.Corners.Count, 0);
                    }

                    float[] numbers = MakeFrameConstants(fallen, view);
                    numbers[2] = wide;
                    numbers[3] = high;
                    Give(_frameBuffer, numbers);
                    Stage(vsFull, psBlock, null, kept.Select(one => one.Into).ToArray());
                    foreach (Paper one in kept)
                        c.ClearRenderTargetView(one.Into, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                    foreach (PixelShader with in new[] { psBlock, psOurs })
                    {
                        MakeRecord(fallen);
                        extra = MakeConstants(fallen, view);
                        extra[(7 + 2 * 6 + 3) * 4 + 3] = -1f;
                        extra[ShelterFeed.SnowLightIndex] = extra[ShelterFeed.SnowLightIndex + 1] = Asked("WS_DEEP_LIGHT", 1f);
                        extra[ShelterFeed.SnowLightIndex + 2] = Asked("WS_DEEP_SPARKLE", 0.5f);
                        extra[ShelterFeed.SnowLightIndex + 3] = 1f;
                        // (Where the 3D snow is cleared the paint goes too.)
                        if (real && depth > 0f && Asked("WS_DEEP_BARE", 1f) > 0f)
                            fixed (float* first = extra)
                                SnowDeepLies.Paint(first + ShelterFeed.Land2Index);
                        Give(_extraBuffer, extra);
                        c.PixelShader.Set(with);
                        c.PixelShader.SetConstantBuffer(0, _frameBuffer);
                        c.PixelShader.SetSampler(0, smooth);
                        c.PixelShader.SetSampler(1, smooth);
                        for (int n = 0; n < 4; n++)
                            c.PixelShader.SetShaderResource(n, made[n].From);
                        c.PixelShader.SetConstantBuffer(ShelterFeed.ConstantSlot, _extraBuffer);
                        c.PixelShader.SetShaderResource(ShelterFeed.RecordSlot, _record);
                        SnowDeepLies.BindPaint(c.PixelShader);
                        c.Draw(3, 0);
                    }

                    if (depth > 0f)
                    {
                        Sheet();
                        Stage(vsFull, psCorner, null, kept[1].Into);
                        c.OutputMerger.SetBlendState(multiply);
                        c.PixelShader.SetShaderResource(4, depthFrom);
                        c.PixelShader.SetShaderResource(5, made[0].From);
                        c.Draw(3, 0);
                        if (boxFrom != null)
                        {
                            c.PixelShader.Set(psCornerThings);
                            c.PixelShader.SetShaderResource(21, boxFrom);
                            c.Draw(3, 0);
                        }

                        if (Asked("WS_DEEP_GAMECORNERS", 0f) > 0f)
                        {
                            using (var copy = new Texture2D(device, kept[1].Picture.Description))
                            using (var read = new ShaderResourceView(device, copy))
                            {
                                c.CopyResource(kept[1].Picture, copy);
                                c.PixelShader.SetShaderResource(22, read);
                                c.PixelShader.Set(psCornerGame);
                                c.Draw(3, 0);
                                c.PixelShader.SetShaderResource(22, null);
                            }
                        }
                    }

                    Clear();
                    if (depth > 0f)
                        Shade();
                }

                ShaderResourceView skyCells = null;
                void Lit(Snowy sky, float depth)
                {
                    float[] at = LightCheck.Frame(look, view.TanX, view.TanY, near, wide, high);
                    at[145] = Wrapped(view.Camera.X);
                    at[146] = Wrapped(view.Camera.Y);
                    at[147] = Wrapped(view.Camera.Z);
                    Vector3 sun = World(sky.Sun);
                    for (int k = 0; k < 3; k++)
                    {
                        at[156 + k] = sky.Moon ? 0f : sky.Beam.GetDim(k);
                        at[160 + k] = -sun.GetDim(k);
                    }

                    at[159] = 3.14159265f;
                    var whole = new float[512];
                    Array.Copy(at, whole, Math.Min(at.Length, 512));
                    Give(frame, whole);
                    Stage(vsFull, litNow, null, lit.Into);
                    CommonShaderStage<PixelShader> ps = c.PixelShader;
                    ps.SetConstantBuffer(0, frame);
                    ps.SetConstantBuffer(ShelterFeed.ConstantSlot, _extraBuffer);
                    for (int s = 0; s < 4; s++)
                        ps.SetSampler(s, smooth);
                    ps.SetSampler(13, smooth);
                    ps.SetShaderResource(8, null);
                    ps.SetShaderResource(9, null);
                    ps.SetShaderResource(0, depthFrom);
                    for (int n = 0; n < 3; n++)
                        ps.SetShaderResource(1 + n, kept[n].From);
                    ps.SetShaderResource(4, stencil);
                    ps.SetShaderResource(12, open);
                    ps.SetShaderResource(15, mirrors);
                    ps.SetShaderResource(19, sky.Moon ? none.From : shade.From);
                    ps.SetShaderResource(119, sky.Moon ? shade.From : null);
                    ps.SetShaderResource(ShaderOverride.SkyLightSlot, skyCells);
                    c.Draw(3, 0);
                    if (sky.Name == "lamp")
                    {
                        // (A lamp on a mast: over the track, somewhat aside, shining down.)
                        Vector3 stands = new Vector3(-2.6f, 6.2f, 1.5f), aims = Vector3.Normalize(new Vector3(0.6f, 2.6f, -1.62f) - stands);
                        if (blocks)       // (over the four blocks, or it would shine beside them)
                        {
                            Vector2 mid = 0.25f * (BlocksAt[0] + BlocksAt[1] + BlocksAt[2] + BlocksAt[3]);
                            stands = new Vector3(mid + new Vector2(-1.5f, -5f), 5.5f);
                            aims = Vector3.Normalize(new Vector3(mid, 0.6f) - stands);
                        }

                        var lamp = new Lamp { Shape = Matrix.Identity, Shadow = Matrix.Identity, Position = World(stands - eyeNow), Range = 22f, Colour = new Vector3(1f, 0.86f, 0.66f) * 0.02f, FallOff = 6f, Gloss = 1f, Diffuse = 3.14f, Up = Up, Aperture = 0.45f, Way = World(aims), Fine = 512f };
                        c.UpdateSubresource(ref lamp, lampNumbers);
                        ps.SetConstantBuffer(1, lampNumbers);
                        ps.SetShaderResource(13, open);
                        ps.Set(psSpot);
                        c.OutputMerger.SetBlendState(add);
                        c.Draw(3, 0);
                    }

                    if (depth > 0f && strong > 0f)
                        Through();
                }

                // The ground, once; and how the painted snow looks, which the sheet has to match.
                Numbers2(Skies[0], 0f, false);
                Compute(csGround, ground.Into, 64, 64, 1);
                c.ClearState();
                using (SharpDX.Direct3D11.Resource from = ground.From.Resource)
                    groundIs = ReadFloats(from, 512, 512, Format.R32_Float);
                GroundLow = groundIs.Min() - 1f;
                GroundTop = groundIs.Max() + 1f;
                void Models(params int[] without)
                {
                    Vector4[] corners = BlockModels(GroundOf, without);
                    modelCorners = corners.Length / 2;
                    var rows = Keep(held, new Buffer(device, new BufferDescription(corners.Length * 16, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)));
                    c.UpdateSubresource(corners, rows);
                    modelsAt = Keep(held, new ShaderResourceView(device, rows));
                }

                if (blocks)
                    Models();

                bool right = true;
                {
                    Stand first = DeepStands[0];
                    skyCells = Still(SnowSkyCells(Skies[0]), 8, 8, Format.R32G32B32A32_Float, 16);
                    Placed(first, Skies[0], 0f, new Vector3(0f, -6f, GroundOf(0f, -6f) + 3f), new Vector3(0f, -1f, -1f));
                    Drawn(first, Skies[0], 0f);
                    uint[] colours = ReadWords(device, c, kept[0].Picture, wide, high), rest = ReadWords(device, c, kept[2].Picture, wide, high);
                    double[] sum = new double[4];
                    int some = 0;
                    for (int k = 0; k < colours.Length; k += 53)
                        if (rest[k] >> 24 >= 14u && rest[k] >> 24 <= 15u)
                        {
                            for (int n = 0; n < 3; n++)
                            {
                                double v = (colours[k] >> (8 * n) & 255u) / 255.0;
                                sum[n] += v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
                            }

                            sum[3] += (rest[k] >> 8 & 255u) / 255.0;
                            some++;
                        }

                    if (some > 0)
                        snowLook = new Vector4((float)(sum[0] / some), (float)(sum[1] / some), (float)(sum[2] / some), (float)(sum[3] / some));
                    say("the painted snow is " + F(snowLook.X, "0.000") + " " + F(snowLook.Y, "0.000") + " " + F(snowLook.Z, "0.000") + ", gloss " + F(snowLook.W, "0.00") + " (" + some + " places)");
                }

                float[] asked = depths.Split(',').Select(v => float.Parse(v, plain)).ToArray();
                if (ownSnow > 0f && asked.All(v => v < 0.01f))
                {
                    fallen.Snow = fallen.LandSnow = 0f;       // (bare ground beside it; how snow looks has been taken by now)
                    SetWeather(fallen);
                }

                foreach (Snowy sky in skies.Split(',').Select(name => DrawSkies.Concat(DeepSkies).Concat(Skies).First(one => one.Name == name)))
                {
                    skyCells = Still(SnowSkyCells(sky), 8, 8, Format.R32G32B32A32_Float, 16);
                    if (carves)
                    {
                        // Things go through the snow, sixty updates a second, carved by the part itself; then it is looked at. (Not by the made-up prints: feet press real ones.)
                        moving = moving ?? new Moving(device, held, say) { Ground = GroundOf };
                        SnowDeepCarve.TestReady = SnowDeepCarve.Wading = true;
                        foreach (string scene in stands.Split(','))
                        {
                            float depth = asked[0];
                            string[] named = scene.Split(':');
                            if (named.Length > 1)
                                depth = float.Parse(named[1], plain) / 100f;
                            var step = new HashSet<long>();
                            var feet = new List<Vector3[]>();
                            SnowDeepCarve.Reset();
                            SnowDeepCarve.Wading = true;
                            SnowDeepPrints.Forget();
                            depthNow = -1f;
                            Vector2 Road(float s) => what == "film" ? new Vector2(8.3f + 0.07f * (s + 6f) + 0.6f * (float)Math.Sin(s / 5.0), -34f + s) : new Vector2(9f + 3.2f * (float)Math.Sin(s / 8.5), -34f + s);
                            Vector2 Path(float s) => new Vector2(4.4f + 0.7f * (float)Math.Sin(s / 4.0), -26f + s);
                            // One update of it: what stands where after `t` seconds.
                            void Now(float t, bool draws)
                            {
                                CarveSet set = moving.Begin(snow, draws);
                                feet.Clear();
                                if (scene.StartsWith("rover") || what == "film")
                                {
                                    float s = what == "film" ? 3.6f * t - 5.5f : 8f * t;
                                    moving.Rover(100, Road(s), Road(s + 0.1f) - Road(s - 0.1f), s);
                                }
                                if (scene.StartsWith("plough"))
                                    moving.Plough(200, Road(2.2f * t + 6f), Road(2.2f * t + 6.1f) - Road(2.2f * t + 5.9f), 2.2f * t, 0.42f);
                                if (scene.StartsWith("walk") || what == "film")
                                    moving.Walker(300, Path, 1.4f * t + (what == "film" ? 0f : 4f), feet);
                                if (scene.StartsWith("ship"))
                                {
                                    // (It comes in at 30 m/s, touches, and slides 50 m until it stands, turning a little.)
                                    float all_ = 3.4f, k = MathHelper.Clamp(t / all_, 0f, 1f), s = 52f * (1f - (1f - k) * (1f - k)), y = -74f + s, turn = 0.35f * k * k, x = 9f + 1.5f * k;
                                    float nose = 0f, tail = 0f, up = 5f * (float)Math.Pow(1f - k, 3.0) + 0.12f;
                                    // (Smooth: it does not follow every bump.)
                                    for (int j = -5; j <= 5; j++)
                                    {
                                        nose += GroundOf(x + 0.25f * j, y + 4f + j) / 11f;
                                        tail += GroundOf(x + 0.25f * j, y - 4f + j) / 11f;
                                    }

                                    moving.Ship(400, new Vector3(x, y, 0.5f * (nose + tail) + up), new Vector3((float)Math.Sin(turn), (float)Math.Cos(turn), (nose - tail) / 8f + 0.03f * (1f - k)), Vector3.UnitZ);
                                }

                                foreach (Vector3[] foot in feet)
                                    if (step.Add((long)foot[0].Z))
                                        SnowDeepPrints.Press(new SnowDeepPrints.Kept { At = snow.Out(new Vector3(foot[0].X, foot[0].Y, GroundOf(foot[0].X, foot[0].Y))), Way = snow.East * foot[1].X + snow.North * foot[1].Y, Long = 0.169f, Wide = 0.075f, Press = 0.32f, Kind = SnowDeepPrints.Foot });
                                SnowDeepCarve.Give(Asked("WS_CARVE_NONE", 0f) > 0f && t < Asked("WS_CARVE_NONE", 0f) ? SnowDeepCarve.Empty() : set);
                                snow.Seconds = 1f / 60f;
                                if (what == "carvetimes")
                                    return;
                                snow.Number = ++count;
                                SnowDeepCarve.Step(device, c, snow);
                                if (Faults.SnowCarve.Stopped)
                                    throw new InvalidOperationException(Faults.Says(Faults.SnowCarve));
                            }

                            void Feet()
                            {
                                SnowDeepPrints.PutList(snow);
                                SnowDeepPrints.HandList(device, c, snow);
                            }

                            void Show(Vector3 from, Vector3 at_, float lens, string name, ref float light)
                            {
                                var view_ = new Stand { Name = scene, Lens = lens };
                                Placed(view_, sky, depth, from, at_ - from);
                                Drawn(view_, sky, depth);
                                Lit(sky, depth);
                                Vector3[] seen = LightCheck.Read(device, lit.Picture, wide, high);
                                float[] deepAt = ReadFloats(depthPicture, wide, high, Format.R32_Typeless);
                                if (light == 0f)
                                    light = Exposure(seen, deepAt, sky.Key);
                                Shown(seen, deepAt, sky, look, view, near, light, wide, high, Path_(name));
                            }

                            string Path_(string name) => System.IO.Path.Combine(folder, name);
                            Vector3 Up(float x, float y, float h) => new Vector3(x, y, GroundOf(x, y) + h);
                            if (what == "film")
                            {
                                float light = 0f;
                                int frames = (int)Asked("WS_DEEP_FRAMES", 510f), first = (int)Asked("WS_DEEP_FROM", 0f);
                                Placed(new Stand { Name = scene, Lens = 70f }, sky, depth, Up(6.5f, -27f, 2f), new Vector3(0.3f, 1f, -0.2f));
                                for (int n = 0; n < frames; n++)
                                {
                                    float t = n / 30f;
                                    Now(t - 1f / 60f, false);
                                    Now(t, true);
                                    if (n < first)
                                        continue;
                                    Feet();
                                    GiveThings();
                                    if (n == frames - 1 && Asked("WS_DEEP_FRESH", 0f) > 0f)
                                        SnowDeepDraw.Release();
                                    // (The camera goes along beside the walker, a little behind, and looks at both.)
                                    float gone = 1.4f * t;
                                    Vector2 me = Path(gone - 3.6f), sees = Path(gone + 3.5f);
                                    Show(Up(me.X + 2.0f, me.Y, 0f) * new Vector3(1f, 1f, 0f) + Vector3.UnitZ * (0.2f * (GroundOf(me.X + 2f, me.Y - 1f) + GroundOf(me.X + 2f, me.Y - 0.5f) + GroundOf(me.X + 2f, me.Y) + GroundOf(me.X + 2f, me.Y + 0.5f) + GroundOf(me.X + 2f, me.Y + 1f)) + 2.2f), Up(sees.X + 1.6f, sees.Y, 0.4f), 72f, "film-" + n.ToString("0000", plain) + ".png", ref light);
                                }

                                continue;
                            }

                            if (what == "carvetimes")
                            {
                                // The whole of 3D snow, all its parts (WS_SNOW_REAL=1), frame by frame at 60 updates a second: nothing moves; the rover and the man; and each frame drawn over what is before it, as in the game.
                                if (!real)
                                    throw new InvalidOperationException("the whole of it is timed with WS_SNOW_REAL=1");
                                Vector2 eye2 = Road(18f);
                                // (-Views ship: in the place of the two a ship of 240 x 30 m, which slides over the camera at 8 m/s with its flat underside 10 cm over the ground there: all of it is carved again in each frame.)
                                bool large = scene.StartsWith("ship");
                                CarveSkin hull = large ? SnowDeepCarveStubs.Hull(device, 30f, 240f) : null;
                                foreach (string who in new[] { "nothing moves", large ? "a ship of 240 x 30 m" : "rover and walker", "nothing moves, again" })
                                {
                                    bool goes = !who.StartsWith("nothing");
                                    SnowDeepCarve.Give(SnowDeepCarve.Empty());
                                    filled = false;
                                    Placed(new Stand { Name = scene, Lens = 90f }, sky, depth, Up(eye2.X - 3f, eye2.Y - 6f, depth + 2f), new Vector3(0.2f, 1f, -0.2f));
                                    var of = new[] { new List<double>(), new List<double>(), new List<double>(), new List<double>(), new List<double>(), new List<double>() };
                                    int frames = (int)Asked("WS_DEEP_FRAMES", 180f);
                                    for (int n = -20; n < frames; n++)
                                    {
                                        if (goes && large)
                                        {
                                            CarveSet ship = SnowDeepCarve.Empty();
                                            SnowDeepCarveStubs.Lies(ship, snow, hull, new Vector3(eye2.X, eye2.Y - 14f + 8f * (n + 20) / 60f, GroundOf(eye2.X, eye2.Y) + 0.1f));
                                            SnowDeepCarve.Give(ship);
                                        }
                                        else if (goes)
                                        {
                                            CarveSet set = moving.Begin(snow, false);
                                            float t = (n + 20) / 60f, s = 8f * t;
                                            moving.Rover(100, Road(s), Road(s + 0.1f) - Road(s - 0.1f), s);
                                            feet.Clear();
                                            moving.Walker(300, Path, 1.4f * t + 14f, feet);
                                            foreach (Vector3[] foot in feet)
                                                SnowDeepPrints.Press(new SnowDeepPrints.Kept { At = snow.Out(new Vector3(foot[0].X, foot[0].Y, GroundOf(foot[0].X, foot[0].Y))), Way = snow.East * foot[1].X + snow.North * foot[1].Y, Long = 0.169f, Wide = 0.075f, Press = 0.32f, Kind = SnowDeepPrints.Foot });
                                            SnowDeepCarve.Give(set);
                                        }

                                        snow.Seconds = 1f / 60f;
                                        snow.Number = ++count;
                                        long begun = 0L, ended = 0L;
                                        double maps = LightCheck.Timed(device, 1, () => { begun = System.Diagnostics.Stopwatch.GetTimestamp(); StepAll(snow); ended = System.Diagnostics.Stopwatch.GetTimestamp(); }, null);
                                        if (Faults.SnowCarve.Stopped)
                                            throw new InvalidOperationException(Faults.Says(Faults.SnowCarve));
                                        if (n < 0)
                                            continue;
                                        Drawn(new Stand { Name = scene, Lens = 90f }, sky, 0f);
                                        c.ClearState();
                                        c.Flush();
                                        double sheet = LightCheck.Timed(device, 1, Sheet, null), shades = LightCheck.Timed(device, 1, Shade, null), through = LightCheck.Timed(device, 1, Through, null);
                                        if (Math.Min(maps, Math.Min(sheet, Math.Min(shades, through))) < 0.0)
                                            continue;
                                        double[] took = { maps, sheet, shades, through, maps + sheet + shades + through, (ended - begun) * 1000.0 / System.Diagnostics.Stopwatch.Frequency };
                                        for (int k = 0; k < 6; k++) of[k].Add(took[k]);
                                    }

                                    foreach (List<double> one in of) one.Sort();
                                    string Of3(int k) => of[k].Count == 0 ? "none" : F(of[k][of[k].Count / 2], "0.000") + " (99 of 100 under " + F(of[k][of[k].Count * 99 / 100], "0.000") + ")";
                                    say("  " + wide + " x " + high + ", " + F(100f * depth, "0") + " cm, " + who + ", " + of[4].Count + " frames, ms on " + (hardware ? "the card" : "the processor (WARP: no measure)") + ": all " + Of3(4) + "; maps and heights " + Of3(0) + ", sheet " + Of3(1) + ", its shade " + Of3(2) + ", the light through " + Of3(3) + "; the drawing thread " + Of3(5) + "; " + SnowDeepCarve.Status);
                                }

                                continue;
                            }

                            float seconds = scene.StartsWith("rover") ? 2.6f : scene.StartsWith("plough") ? 6f : scene.StartsWith("ship") ? 3.6f : 6.35f;
                            var end = scene.StartsWith("rover") ? Road(8f * seconds) : scene.StartsWith("plough") ? Road(2.2f * seconds + 6f) : scene.StartsWith("ship") ? new Vector2(10.5f, -22f) : Path(1.4f * seconds + 4f);
                            Placed(new Stand { Name = scene, Lens = 70f }, sky, depth, Up(end.X - 2f, end.Y - 3f, 3f), new Vector3(0.3f, 1f, -0.2f));
                            for (int n = 0; n <= (int)(60f * seconds); n++)
                                Now(n / 60f, n == (int)(60f * seconds));
                            Feet();
                            GiveThings();
                            SnowDeepDraw.Release();
                            float bright_ = 0f;
                            Vector3 E(float x, float y, float h) => Up(end.X + x, end.Y + y, h);
                            void All(string tag, Vector3 from, Vector3 at_, float lens) { filled = false; Show(from, at_, lens, scene.Replace(":", "-") + "-" + tag + "-" + sky.Name + ".png", ref bright_); say("  " + scene + " " + tag + ": " + SnowDeepCarve.Status); }
                            if (scene.StartsWith("rover"))
                            {
                                All("behind", E(-3.6f, -11.0f, 3.0f), E(0.2f, -1.6f, 0.4f), 62f);
                                All("side", E(-8.4f, 2.2f, 2.2f), E(0f, -0.4f, 0.6f), 62f);
                                All("track", E(-2.8f, -14.5f, 2.1f), E(-1.5f, -8.0f, 0.1f), 62f);
                            }
                            else if (scene.StartsWith("plough"))
                            {
                                All("front", E(-5.4f, 9.2f, 3.0f), E(0f, 2.8f, 0.4f), 60f);
                                All("behind", E(-4.4f, -10.5f, 3.2f), E(0.6f, 0.5f, 0.3f), 62f);
                            }
                            else if (scene.StartsWith("ship"))
                            {
                                All("behind", E(-6f, -24f, 4.6f), E(-0.5f, -3f, 0.4f), 62f);
                                All("side", E(-13f, 9f, 3.0f), E(0f, 0f, 0.6f), 62f);
                            }
                            else
                            {
                                All("behind", E(1.5f, -3.2f, 1.85f), E(0f, 0.2f, 0.45f), 58f);
                                All("close", E(0.9f, -3.6f, 1.45f), E(-0.05f, -1.9f, 0.1f), 52f);
                            }
                        }

                        continue;
                    }

                    foreach (Stand stand in stands.Split(',').Select(name => DeepStands.Concat(BlockStands).Concat(NearStands).First(one => one.Name == name)))
                    {
                        Vector3 eye = new Vector3(stand.Eye.X, stand.Eye.Y, GroundOf(stand.Eye.X, stand.Eye.Y) + stand.Eye.Z), to = new Vector3(stand.At.X, stand.At.Y, GroundOf(stand.At.X, stand.At.Y) + stand.At.Z) - eye;
                        float bright = 0f;
                        if (what == "pictures")
                            foreach (float depth in asked)
                            {
                                // (Close to the ground the eye goes up with the snow, or it would be in it.)
                                Vector3 up = new Vector3(0f, 0f, stand.Eye.Z < 1.6f ? depth : 0f);
                                Placed(stand, sky, depth, eye + up, to);
                                Drawn(stand, sky, depth);
                                Lit(sky, depth);
                                Vector3[] seen = LightCheck.Read(device, lit.Picture, wide, high);
                                float[] deepAt = ReadFloats(depthPicture, wide, high, Format.R32_Typeless);
                                if (bright == 0f)
                                    bright = Asked("WS_DEEP_BRIGHT", 0f) > 0f ? Asked("WS_DEEP_BRIGHT", 0f) : Exposure(seen, deepAt, sky.Key);
                                int broken = seen.Count(v => !v.IsValid() || v.Min() < 0f);
                                right &= broken == 0;
                                string name = Path.Combine(folder, stand.Name + "-" + sky.Name + "-" + F(100f * depth, "0") + "cm.png");
                                Shown(seen, deepAt, sky, look, view, near, bright, wide, high, name);
                                say("  " + name + ": " + SnowDeepDraw.PatchCount + " patches, " + broken + " out of range, brought to the eye by " + F(bright, "0.00"));
                                // ($env:WS_DEEP_GONE=1: the half block and the hallway are taken away, and then so many millimetres fall.)
                                if (blocks && real && depth > 0f && Asked("WS_DEEP_GONE", 0f) > 0f)
                                {
                                    float had = 0f;
                                    grids[1] = new SnowDeepPrintsCheck.MadeGrid(grids[1].World, grids[1].Size, grids[1].Dims);
                                    grids[3] = new SnowDeepPrintsCheck.MadeGrid(grids[3].World, grids[3].Size, grids[3].Dims);
                                    Models(1, 3);
                                    foreach (float fell in new[] { 0f, 5f, 80f })
                                    {
                                        FallShadow.Made = null;
                                        SnowDeepPrints.PutFilled(0.001 * (fell - had));
                                        had = fell;
                                        for (int n = 0, still = 0; n < 4000 && still < 60; n++)
                                        {
                                            snow.Number = ++count;
                                            StepAll(snow);
                                            still = SnowDeepDraw.LastMade == 0 && !SnowDeepPrints.DriftsWait ? still + 1 : 0;
                                        }

                                        c.ClearState();
                                        Numbers2(sky, depth, true);
                                        Drawn(stand, sky, depth);
                                        Lit(sky, depth);
                                        seen = LightCheck.Read(device, lit.Picture, wide, high);
                                        Shown(seen, ReadFloats(depthPicture, wide, high, Format.R32_Typeless), sky, look, view, near, bright, wide, high, name.Replace(".png", "-taken-away-" + F(fell, "0") + "mm.png"));
                                    }

                                    filled = false;
                                    Models();
                                }
                            }
                        else if (what.StartsWith("blown-", StringComparison.Ordinal))
                            // Snow blown over it (SnowDeepStands.Test.cs).
                            foreach (float depth in asked)
                            {
                                Vector3 up = new Vector3(0f, 0f, stand.Eye.Z < 1.6f ? depth : 0f);
                                WeatherState.Snow3D = true;
                                Placed(stand, sky, depth, eye + up, to);
                                Drawn(stand, sky, depth);
                                Lit(sky, depth);
                                right &= Blown(what, device, c, stand, sky, depth, snow, view, look, near, bearing, GroundOf, lit, depthFrom, ReadFloats(depthPicture, wide, high, Format.R32_Typeless), wide, high, ref bright, folder, say);
                            }
                        else if (what == "times")
                            foreach (float depth in asked)
                            {
                                Placed(stand, sky, depth, eye, to);
                                Drawn(stand, sky, depth);
                                double Of(Action work, int times = 60, Action after = null) { LightCheck.Timed(device, 10, work, after); return LightCheck.Timed(device, times, work, after); }
                                // (Each time over what is before it drawn anew, as in the game: over its own depths only the nearest of it would count.)
                                var each_ = new List<double>();
                                for (int n = 0; n < 40; n++)
                                {
                                    Drawn(stand, sky, 0f);
                                    c.ClearState();
                                    c.Flush();
                                    each_.Add(LightCheck.Timed(device, 1, Sheet, null));
                                }

                                each_.Sort();
                                double drawn = each_[each_.Count / 2];
                                Drawn(stand, sky, depth);
                                double shaded = Of(Shade), through = Of(Through), half = SnowDeepDraw.TestOnly(1, () => Of(Shade));
                                var own = new List<double>();        // (what the processor takes for it)
                                snow.Seconds = 1f / 90f;
                                double Walk(float metres)
                                {
                                    Vector3 from = snow.Eye;
                                    int n = 0;
                                    double ms = LightCheck.Timed(device, 60, () => { snow.Eye = from + new Vector3(0.6f, 0.8f, 0f) * (metres * ++n); snow.Camera = snow.Out(snow.Eye); snow.Number = ++count; long begun = System.Diagnostics.Stopwatch.GetTimestamp(); StepAll(snow); own.Add((System.Diagnostics.Stopwatch.GetTimestamp() - begun) * 1000.0 / System.Diagnostics.Stopwatch.Frequency); }, null);
                                    snow.Eye = from;
                                    snow.Camera = snow.Out(from);
                                    return ms;
                                }

                                double still = Walk(0f);
                                own.Clear();
                                double walk = Walk(1.5f / 90f), run = Walk(6f / 90f), fly = Walk(60f / 90f);
                                own.Sort();
                                say("    on the processor, all that is done before the game draws, going along: " + F(own[own.Count / 2], "0.000") + " ms in the middle, 99 of 100 under " + F(own[own.Count * 99 / 100], "0.000") + ", worst " + F(own[own.Count - 1], "0.000"));
                                // (All anew: each frame of it, the most of them.)
                                snow.Laid = ++laid;
                                var anew = new List<string>();
                                for (int n = 0; n < 12; n++)
                                {
                                    double ms = LightCheck.Timed(device, 1, () => { snow.Number = ++count; StepAll(snow); }, null);
                                    if (SnowDeepDraw.LastMade > 0)
                                        anew.Add(F(ms, "0.000"));
                                }

                                filled = false;
                                say("  " + stand.Name + ", " + sky.Name + ", " + F(100f * depth, "0") + " cm: " + SnowDeepDraw.PatchCount + " patches; the sheet " + F(drawn, "0.000") + " ms, its shadow " + F(shaded, "0.000") + " (of it for one pixel in four " + F(half, "0.000")
                                    + "), the light through " + F(through, "0.000") + ", together " + F(drawn + shaded + through, "0.000") + "; heights: standing " + F(still, "0.000") + ", walking " + F(walk, "0.000") + ", running " + F(run, "0.000") + ", at 60 m/s " + F(fly, "0.000") + "; all anew, frame by frame: " + string.Join(" ", anew));
                            }
                        else if (what == "change")
                            // The frame of measure laid anew, as every kilometre: nothing may be seen of it. The camera stands still; each frame's picture against the first.
                            foreach (float depth in asked)
                            {
                                Vector3 at = eye + new Vector3(0f, 0f, depth);
                                Placed(stand, sky, depth, at, to);
                                Drawn(stand, sky, depth);
                                Lit(sky, depth);
                                Vector3[] first = LightCheck.Read(device, lit.Picture, wide, high);
                                float key = Exposure(first, ReadFloats(depthPicture, wide, high, Format.R32_Typeless), sky.Key);
                                SnowFrame had = snow;
                                begins = new Vector2(Asked("WS_DEEP_BEGINS", 36f), -20f);       // (by whole cells of the coarsest map, as SnowDeep.Lay does it)
                                filled = false;
                                Vector3 moved = new Vector3(begins.X, begins.Y, 0f);
                                if (!SnowDeepDraw.Keep(device, c, had))
                                    throw new InvalidOperationException("what was drawn could not be kept");
                                Give0();
                                snow = new SnowFrame
                                {
                                    Number = ++count, Laid = ++laid, Planet = 1, Middle = had.Middle, Origin = had.Out(moved), East = had.East, North = had.North, Up = had.Up, Shift = begins, Camera = had.Camera, Eye = at - moved, Seconds = 1f / 90f, Runs = 1f, View = had.View, Projection = had.Projection,
                                    Sun = had.Sun, Wide = wide, Tall = high, Fade = 1f, Depth = 1f, Prints = 1f, Drifts = Asked("WS_DEEP_DRIFTS", 1f), Light = strong, Far = farDial,
                                };
                                if (!real)
                                    SnowDeepStubs.Fill(device, c, snow, "p");
                                int after = 0;
                                var said = new List<string>();
                                for (int n = 0; n < (real ? 200 : 8) && after < 6; n++)
                                {
                                    snow.Seconds = 1f / 60f;
                                    StepAll(snow);
                                    snow.Number = ++count;
                                    after += SnowDeepDraw.Holds ? 0 : 1;
                                    if (real && SnowDeepDraw.Holds && n % 10 != 0)
                                        continue;
                                    Drawn(stand, sky, depth);
                                    Lit(sky, depth);
                                    Vector3[] seen = LightCheck.Read(device, lit.Picture, wide, high);
                                    double sum = 0.0;
                                    int over = 0;
                                    for (int k = 0; k < seen.Length; k++)
                                    {
                                        float d = Math.Abs(Level(seen[k]) - Level(first[k])) * key;
                                        sum += Math.Min(d, 1f);
                                        over += d > 0.05f ? 1 : 0;
                                    }

                                    said.Add((SnowDeepDraw.Holds ? "old " : "new ") + F(100.0 * sum / seen.Length, "0.0000") + "% (" + F(1e6 * over / seen.Length, "0") + ")");
                                    if (n == 0 || after == 1 || after == 6 || n == 7)
                                        Shown(seen, ReadFloats(depthPicture, wide, high, Format.R32_Typeless), sky, look, view, near, key, wide, high, Path.Combine(folder, "change-" + stand.Name + "-" + n + ".png"));
                                }

                                begins = Vector2.Zero;
                                filled = false;
                                SnowDeepDraw.Release();
                                if (real)
                                {
                                    SnowDeepLies.Release();
                                    SnowDeepPrints.ReleaseForCheck();
                                }

                                SnowDeepStubs.LetGo();
                                SnowDeepGround.MadeUp = true;
                                say("  " + stand.Name + ", " + sky.Name + ", " + F(100f * depth, "0") + " cm, the frame of measure laid anew: frame by frame what is drawn, its mean change against before in % of white (and places in a million that change by over 5%): " + string.Join(", ", said));
                            }
                        else
                        {
                            // Along the track, past the ship and the wall and out to where the sheet ends.
                            int frames = (int)Asked("WS_DEEP_FRAMES", 210f);
                            foreach (float depth in asked)
                            {
                                var path = new[] { new Vector3(0.9f, -3.5f, 0f), new Vector3(0.8f, 0f, 0f), new Vector3(0.6f, 3.2f, 0f), new Vector3(-0.2f, 6.2f, 0f), new Vector3(-1.2f, 9.2f, 0f), new Vector3(-1.9f, 11.6f, 0f) };
                                var sees = new[] { new Vector3(-0.4f, 3.0f, 0f), new Vector3(-0.8f, 5.5f, 0f), new Vector3(-1.8f, 9.5f, 0f), new Vector3(0.6f, 11.5f, 0f), new Vector3(1.6f, 15.5f, 0f), new Vector3(-1.0f, 21f, 0f) };
                                Vector3 Along(Vector3[] v, float s)
                                {
                                    s *= v.Length - 1;
                                    int n = Math.Min((int)s, v.Length - 2);
                                    return Vector3.CatmullRom(v[Math.Max(n - 1, 0)], v[n], v[n + 1], v[Math.Min(n + 2, v.Length - 1)], s - n);
                                }

                                (Vector3, Vector3) Stands(int n)
                                {
                                    float s = n / (float)Math.Max(frames - 1, 1);
                                    Vector3 e = Along(path, s), a = Along(sees, s);
                                    e.Z = 0f;
                                    for (int j = -2; j <= 2; j++) e.Z += GroundOf(e.X, e.Y + 0.5f * j) / 5f;
                                    e.Z += 1.7f + depth * 0.4f + 0.018f * (float)Math.Sin(n * 0.42);
                                    a.Z = -1.55f;
                                    return (e, a - e);
                                }

                                // (With the real parts somebody goes ahead, unseen, and leaves his prints as one looks on.)
                                Vector2 On(double s) { Vector3 p = Along(path, MathHelper.Clamp((float)(s / 15.8), 0f, 0.999f)); return new Vector2(p.X, p.Y); }
                                SnowDeepPrintsCheck.MadeWalker ahead = Walker(On);
                                if (what == "walk")
                                    for (int n = 0; n < frames; n++)
                                    {
                                        (Vector3 e, Vector3 t) = Stands(n);
                                        if (real)
                                        {
                                            if (n > 0)
                                                for (int k = 0; k < (n == 1 ? 120 : 2); k++) ahead.Tick(snow, n == 1 ? 1f / 60f : 1f / 50f, depth, stepped);
                                            double gone = n == 0 ? 120 * 1.4 / 60.0 : ahead.Gone;
                                            Vector2 me = On(gone - 2.4), to_ = On(gone + 0.9);
                                            float high_ = 0f;
                                            for (int j = -2; j <= 2; j++) high_ += GroundOf(me.X, me.Y + 0.4f * j) / 5f;
                                            e = new Vector3(me.X + 0.35f, me.Y, high_ + 1.7f + depth * 0.4f + 0.02f * (float)Math.Sin(gone * 9.2));
                                            t = new Vector3(to_.X, to_.Y, GroundOf(to_.X, to_.Y) + 0.1f) - e;
                                        }

                                        Placed(stand, sky, depth, e, t);
                                        Drawn(stand, sky, depth);
                                        Lit(sky, depth);
                                        Vector3[] seen = LightCheck.Read(device, lit.Picture, wide, high);
                                        float[] deepAt = ReadFloats(depthPicture, wide, high, Format.R32_Typeless);
                                        if (bright == 0f)
                                            bright = Exposure(seen, deepAt, sky.Key);
                                        Shown(seen, deepAt, sky, look, view, near, bright, wide, high, Path.Combine(folder, "walk-" + F(100f * depth, "0") + "-" + n.ToString("000", plain) + ".png"));
                                    }
                                else
                                    // (As OverlayCheck.Snow.cs measures it: each place held against itself in the picture before.)
                                    Steady(stand, sky, new[] { new[] { depth } }, wide, high, near, null, () => ReadFloats(depthPicture, wide, high, Format.R32_Typeless), (moved, turned) => { Placed(stand, sky, depth, eye + moved, to); Drawn(stand, sky, depth); },
                                        ask => { Lit(sky, depth); return LightCheck.Read(device, lit.Picture, wide, high); }, () => look, view, say);
                            }
                        }
                    }
                }

                return right;
            }
            finally
            {
                Settings.Restore(builtIn);
                lowWas.CopyTo(DeepLow, 0);
                highWas.CopyTo(DeepHigh, 0);
                WeatherSurfaces.SnowDeep.TestNumbers = null;
                SnowDeepDraw.TestReady = SnowDeepCarve.TestReady = false;
                SnowDeepDraw.TestNear = 0;
                SnowDeepCarve.Reset();
                SnowDeepCarveStubs.LetGo();
                if (what == "carve" || what == "film")
                    SnowDeepPrints.ReleaseForCheck();
                SnowDeepDraw.TestDepth = SnowDeepDraw.TestCrust = null;
                SnowDeepDraw.TestSun = Vector4.Zero;
                SnowDeepDraw.Release();
                SnowDeepLies.Release();
                SnowDeepPrints.ReleaseForCheck();
                SnowDeepPrints.Forget();
                FallShadow.Made = null;
                FallShadow.Release();
                SnowDeepStubs.LetGo();
                ShelterFeed.Pretend(-1, Vector3.Zero, Vector3.Zero, 0f, 0f, 0f, Vector3.Zero);
                _context?.ClearState();
                _context?.Flush();
                held.Reverse();
                foreach (IDisposable one in held)
                    try { one.Dispose(); } catch { }
            }
        }

    }
}
