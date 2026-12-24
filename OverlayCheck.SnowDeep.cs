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
    // A trial outside the game (tools\snow-deep-check.ps1): lying snow with real shape, a sheet of its own over the ground (Shaders\SnowDeep.hlsl), beside the painted snow the plugin lays today.
    // The painted snow is the real overlay's, both are lit by the game's own lighting shader as the plugin puts it in place, with the light in snow (SnowLight.hlsli) on both.
    // Nothing here is used by the game.
    internal static unsafe partial class OverlayCheck
    {
        // Blocks, in the base's own axes (right, up, back): a wall across the wind, a ship standing on four legs with a nose, a crate.
        private static readonly Vector3[] DeepLow =
        {
            new Vector3(9.5f, -2.3f, -14f), new Vector3(-9f, -0.6f, -16f), new Vector3(-8f, -0.6f, -8.5f), new Vector3(-8.7f, -2.3f, -15.6f), new Vector3(-4.7f, -2.3f, -15.6f), new Vector3(-8.7f, -2.3f, -9.3f), new Vector3(-4.7f, -2.3f, -9.3f), new Vector3(-2.2f, -2.3f, -6.2f),
        };

        private static readonly Vector3[] DeepHigh =
        {
            new Vector3(10f, 0.45f, -6.5f), new Vector3(-4f, 1.9f, -8.5f), new Vector3(-5f, 0.65f, -6f), new Vector3(-8.3f, -0.6f, -15.2f), new Vector3(-4.3f, -0.6f, -15.2f), new Vector3(-8.3f, -0.6f, -8.9f), new Vector3(-4.3f, -0.6f, -8.9f), new Vector3(-1.2f, -0.75f, -5.2f),
        };

        private static readonly Stand[] DeepStands =
        {
            // (Heights are over the ground at the place.)
            new Stand { Name = "eye", Eye = new Vector3(0.6f, -3.2f, 1.7f), At = new Vector3(-0.9f, 6.0f, -0.15f), Lens = 75f },
            new Stand { Name = "prints", Eye = new Vector3(1.05f, 1.0f, 1.25f), At = new Vector3(0.0f, 3.1f, 0.05f), Lens = 50f },
            new Stand { Name = "rims", Eye = new Vector3(0.75f, 2.1f, 0.75f), At = new Vector3(0.12f, 3.5f, 0.05f), Lens = 45f },
            new Stand { Name = "wall", Eye = new Vector3(6.6f, 3.4f, 1.8f), At = new Vector3(4.6f, 13.0f, 0.3f), Lens = 75f },
            new Stand { Name = "crest", Eye = new Vector3(9.6f, 7.4f, 1.6f), At = new Vector3(3.4f, 12.8f, 0.9f), Lens = 65f },
            new Stand { Name = "ship", Eye = new Vector3(-1.6f, 2.6f, 1.7f), At = new Vector3(-7.2f, 8.8f, 0.1f), Lens = 75f },
            new Stand { Name = "crate", Eye = new Vector3(-0.6f, 1.6f, 1.5f), At = new Vector3(-3.6f, 5.4f, 0.1f), Lens = 60f },
            new Stand { Name = "end", Eye = new Vector3(-20f, 42f, 3.0f), At = new Vector3(-10f, 82f, 0f), Lens = 70f },
            // (The line where the planet's own snow begins, $env:WS_SNOW_OWN: from eye height, along it, from 10 m and 30 m off, and from above over 40 m of it.)
            new Stand { Name = "own-along", Eye = new Vector3(-14f, 2.0f, 1.7f), At = new Vector3(6f, 6.5f, 0f), Lens = 70f },
            new Stand { Name = "own-10", Eye = new Vector3(8f, -5f, 1.7f), At = new Vector3(12f, 6f, 0f), Lens = 70f },
            new Stand { Name = "own-30", Eye = new Vector3(14f, -25f, 1.7f), At = new Vector3(12f, 6f, 0f), Lens = 50f },
            new Stand { Name = "own-above", Eye = new Vector3(14f, -14f, 24f), At = new Vector3(14f, 6f, 0f), Lens = 80f },
            new Stand { Name = "far", Eye = new Vector3(10f, -45f, 14f), At = new Vector3(-6f, 40f, 0f), Lens = 65f },
            // (The surface by itself, away from all that stands there: from a man's eye, 10 m up, 60 m up.)
            new Stand { Name = "open", Eye = new Vector3(24f, -42f, 1.7f), At = new Vector3(4f, -8f, 0f), Lens = 75f },
            new Stand { Name = "open10", Eye = new Vector3(24f, -42f, 10f), At = new Vector3(4f, -14f, 0f), Lens = 75f },
            new Stand { Name = "open60", Eye = new Vector3(24f, -42f, 60f), At = new Vector3(4f, 4f, 0f), Lens = 75f },
        };

        private static readonly Snowy[] DeepSkies =
        {
            new Snowy { Name = "morning", Sun = Way(352, 19), Beam = new Vector3(0.80f, 0.65f, 0.47f), Zenith = new Vector3(0.028f, 0.056f, 0.135f), Horizon = new Vector3(0.105f, 0.120f, 0.155f), Glow = new Vector3(0.4f, 0.29f, 0.17f), Key = 0.50f },
            new Snowy { Name = "aside", Sun = Way(248, 24), Beam = new Vector3(0.90f, 0.76f, 0.58f), Zenith = new Vector3(0.028f, 0.056f, 0.135f), Horizon = new Vector3(0.105f, 0.120f, 0.155f), Glow = new Vector3(0.4f, 0.29f, 0.17f), Key = 0.50f },
        };

        private struct DeepPart { public int X, Y, Level, P0, Wide, High, P1, P2; }

        /// <summary>`what`: pictures, times, walk, steady. `depths`: metres of snow, one after the other; 0 = the painted snow of today.</summary>
        internal static bool SnowDeep(string stub, string deep, string overlay, string settings, string content, string what, string stands, string skies, string depths, int wide, int high, bool hardware, string folder, Action<string> say)
        {
            var held = new List<IDisposable>();
            string builtIn = Settings.Snapshot(), vanilla = Path.Combine(content, "Shaders");
            CultureInfo plain = CultureInfo.InvariantCulture;
            string F(double v, string form) => v.ToString(form, plain);
            float Asked(string name, float not) => float.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Float, plain, out float v) ? v : not;
            try
            {
                Settings.Restore(builtIn);
                Settings.Restore(settings);
                MakeWorld();
                byte[] block = null, ours = null, now = null;
                var kinds = new[] { ("VSFull", "vs_5_0", ""), ("CSGround", "cs_5_0", ""), ("CSDrift", "cs_5_0", ""), ("CSTop", "cs_5_0", ""), ("VSGround", "vs_5_0", ""), ("VSBlocks", "vs_5_0", ""), ("VSSheet", "vs_5_0", ""), ("PSGround", "ps_5_0", ""), ("PSBlocks", "ps_5_0", ""),
                    ("PSSheet", "ps_5_0", ""), ("PSShade", "ps_5_0", ""), ("PSThrough", "ps_5_0", ""), ("PSSheet", "ps_5_0", "TIMED=1"), ("PSShade", "ps_5_0", "TIMED=1") };
                var built = new byte[kinds.Length][];
                Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = 6 }, new Action[]
                {
                    () => block = SnowBuilt(stub, "PSGame", "ps_5_0", overlay, "STUB_WITH_OVERLAY=1", "STUB_KIND=1", "STUB_GAME=1", "RENDERING_PASS=0"),
                    () => ours = SnowBuilt(stub, "PSGame", "ps_5_0", overlay, "STUB_WITH_OVERLAY=1", "STUB_KIND=3", "STUB_GAME=3", "RENDERING_PASS=0", "USE_VOXEL_DATA=1"),
                    () => { using (ShaderBin.Built made0 = ShaderBin.Compile(LightFew.LightingText(vanilla, 3), "__pixel_shader", "ps_5_0")) now = made0.Bytecode.Data; },
                }.Concat(kinds.Select((kind, n) => (Action)(() => built[n] = SnowBuilt(deep, kind.Item1, kind.Item2, "", kind.Item3.Length > 0 ? new[] { kind.Item3 } : new string[0])))).ToArray());

                Device device = _device = Keep(held, new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None));
                DeviceContext c = _context = device.ImmediateContext;
                say("on " + Card() + ", " + wide + " x " + high);
                VertexShader VS(int n) => Keep(held, new VertexShader(device, built[n]));
                PixelShader PS(int n) => Keep(held, new PixelShader(device, built[n]));
                ComputeShader CS(int n) => Keep(held, new ComputeShader(device, built[n]));
                VertexShader vsFull = _vs = VS(0), vsGround = VS(4), vsBlocks = VS(5), vsSheet = VS(6);
                ComputeShader csGround = CS(1), csDrift = CS(2), csTop = CS(3);
                PixelShader psGround = PS(7), psBlocks = PS(8), psSheet = PS(9), psShade = PS(10), psThrough = PS(11), psSheetTimed = PS(12), psShadeTimed = PS(13);
                PixelShader psBlock = Keep(held, new PixelShader(device, block)), psOurs = Keep(held, new PixelShader(device, ours)), litNow = Keep(held, new PixelShader(device, now));
                Buffer Numbers(int bytes) => Keep(held, new Buffer(device, new BufferDescription(bytes, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                _frameBuffer = Numbers(22 * 16);
                _extraBuffer = Numbers(ShelterFeed.FloatCount * 4);
                Buffer deepNumbers = Numbers(32 * 16), partNumbers = Numbers(32), frame = Numbers(2048);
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
                ShaderResourceView soil = GamePicture(device, content, "Soil_cm.dds", true, held), crust = GamePicture(device, content, "Snow_01_ForAxisXZ_ng.dds", false, held);

                Paper[] made = new[] { Format.R32G32B32A32_Float, Format.R32G32B32A32_Float, Format.R32G32B32A32_Float, Format.R32G32B32A32_Float }.Select(one => Keep(held, new Paper(device, wide, high, one))).ToArray();
                Paper[] kept = new[] { Format.R8G8B8A8_UNorm_SRgb, Format.R10G10B10A2_UNorm, Format.R8G8B8A8_UNorm }.Select(one => Keep(held, new Paper(device, wide, high, one))).ToArray();
                Paper shade = Keep(held, new Paper(device, wide, high, Format.R8G8B8A8_UNorm)), none = Keep(held, new Paper(device, wide, high, Format.R8_UNorm)), lit = Keep(held, new Paper(device, wide, high, Format.R11G11B10_Float));
                Texture2D depthPicture = Keep(held, new Texture2D(device, new Texture2DDescription { Width = wide, Height = high, MipLevels = 1, ArraySize = 1, Format = Format.R32_Typeless, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.DepthStencil | BindFlags.ShaderResource }));
                DepthStencilView depthInto = Keep(held, new DepthStencilView(device, depthPicture, new DepthStencilViewDescription { Dimension = DepthStencilViewDimension.Texture2D, Format = Format.D32_Float }));
                ShaderResourceView depthFrom = Keep(held, new ShaderResourceView(device, depthPicture, new ShaderResourceViewDescription { Dimension = ShaderResourceViewDimension.Texture2D, Format = Format.R32_Float, Texture2D = new ShaderResourceViewDescription.Texture2DResource { MipLevels = 1 } }));
                (ShaderResourceView From, UnorderedAccessView Into) Map(int w, int slices, Format format)
                {
                    Texture2D picture = Keep(held, new Texture2D(device, new Texture2DDescription { Width = w, Height = w, MipLevels = 1, ArraySize = slices, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.UnorderedAccess | BindFlags.ShaderResource }));
                    return (Keep(held, new ShaderResourceView(device, picture)), Keep(held, new UnorderedAccessView(device, picture)));
                }

                const int levels = 8, square = 1024;
                const float finest = 0.005f, near = 0.05f;
                var ground = Map(512, 1, Format.R32_Float);
                var drift = Map(512, 1, Format.R16G16B16A16_Float);
                var tops = Map(square, levels, Format.R32_Float);
                int cells = (int)Asked("WS_DEEP_CELLS", 512f), each = cells / 16;
                float range = Asked("WS_DEEP_RANGE", 2.4f), endFrom = Asked("WS_DEEP_END0", 70f), endTo = Asked("WS_DEEP_END1", 110f), strong = Asked("WS_DEEP_THROUGH", 1f), blows = Asked("WS_DEEP_WIND", 0.8f), bearing = Asked("WS_DEEP_WAY", 55.2f);
                const int mostPatches = 4096;
                Buffer patchBuffer = Keep(held, new Buffer(device, new BufferDescription(mostPatches * 16, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)));
                ShaderResourceView patchFrom = Keep(held, new ShaderResourceView(device, patchBuffer));
                var index = new List<ushort>();
                for (int y = 0; y < each; y++)
                    for (int x = 0; x < each; x++)
                    {
                        int a = x + y * (each + 1);
                        index.AddRange(new[] { a, a + 1, a + each + 1, a + 1, a + each + 2, a + each + 1 }.Select(v => (ushort)v));
                    }

                Buffer indices = Keep(held, Buffer.Create(device, BindFlags.IndexBuffer, index.ToArray()));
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
                Vector4 snowLook = new Vector4(0.8f, 0.84f, 0.9f, 0.35f);
                Vector3 eyeNow = Vector3.Zero;
                int patches = 0;
                var given = new List<Vector4>();
                Vector2I[] lastAt = null;
                long strips = 0;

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
                    if (with == csTop) c.ComputeShader.SetShaderResource(1, drift.From);
                    c.ComputeShader.SetUnorderedAccessView(0, into);
                    c.Dispatch(x, y, z);
                }

                // The heights: all of them, or only the strips that have come into the squares since.
                void Tops(bool all)
                {
                    var at = new Vector2I[levels];
                    for (int k = 0; k < levels; k++)
                    {
                        float t = finest * (1 << k);
                        at[k] = new Vector2I((int)Math.Floor(eyeNow.X / t) - square / 2, (int)Math.Floor(eyeNow.Y / t) - square / 2);
                    }

                    void Part(int level, int x, int y, int w, int h)
                    {
                        if (w <= 0 || h <= 0) return;
                        var part = new DeepPart { X = x, Y = y, Level = level, Wide = w, High = h };
                        c.UpdateSubresource(ref part, partNumbers);
                        c.ComputeShader.SetConstantBuffer(1, partNumbers);
                        c.Dispatch((w + 7) / 8, (h + 7) / 8, 1);
                        strips += (long)w * h;
                    }

                    Compute(csTop, tops.Into, 0, 0, 0);
                    for (int k = 0; k < levels; k++)
                    {
                        int dx = lastAt == null ? square : at[k].X - lastAt[k].X, dy = lastAt == null ? square : at[k].Y - lastAt[k].Y;
                        if (all || Math.Abs(dx) >= square || Math.Abs(dy) >= square)
                        {
                            Part(k, at[k].X, at[k].Y, square, square);
                            continue;
                        }

                        if (dx != 0) Part(k, dx > 0 ? at[k].X + square - dx : at[k].X, at[k].Y, Math.Abs(dx), square);
                        if (dy != 0) Part(k, at[k].X, dy > 0 ? at[k].Y + square - dy : at[k].Y, square, Math.Abs(dy));
                    }

                    lastAt = at;
                    c.ClearState();
                }

                // Which patches are drawn: finer ones near by, and none that is out of sight.
                void Patches(float over, float lowest, float highest)
                {
                    given.Clear();
                    float g0 = finest * 1024f / cells;
                    Vector3 r = Enu(view.Right), u = Enu(view.Above), f = Enu(view.Ahead);
                    var sides = new[] { f * view.TanX + r, f * view.TanX - r, f * view.TanY + u, f * view.TanY - u };
                    void Visit(int level, int x, int y)
                    {
                        float size = g0 * each * (1 << level);
                        var low = new Vector2(x * size, y * size);
                        float dx = Math.Max(Math.Max(low.X - eyeNow.X, eyeNow.X - low.X - size), 0f), dy = Math.Max(Math.Max(low.Y - eyeNow.Y, eyeNow.Y - low.Y - size), 0f), far = (float)Math.Sqrt(dx * dx + dy * dy + over * over);
                        if (far > endTo) return;
                        foreach (Vector3 side in sides)
                        {
                            var corner = new Vector3(side.X > 0f ? low.X + size : low.X, side.Y > 0f ? low.Y + size : low.Y, side.Z > 0f ? highest : lowest);
                            if (Vector3.Dot(corner - eyeNow, side) < 0f) return;
                        }

                        if (level > 0 && far <= range * (1 << (level - 1)))
                        {
                            for (int k = 0; k < 4; k++) Visit(level - 1, 2 * x + (k & 1), 2 * y + (k >> 1));
                            return;
                        }

                        given.Add(new Vector4(low.X, low.Y, g0 * (1 << level), level));
                    }

                    float top = g0 * each * (1 << (levels - 1));
                    int about = (int)Math.Ceiling(endTo / top) + 1, cx = (int)Math.Floor(eyeNow.X / top), cy = (int)Math.Floor(eyeNow.Y / top);
                    for (int y = -about; y <= about; y++)
                        for (int x = -about; x <= about; x++)
                            Visit(levels - 1, cx + x, cy + y);
                    patches = Math.Min(given.Count, mostPatches);
                    var list = given.Concat(Enumerable.Repeat(Vector4.Zero, Math.Max(mostPatches - given.Count, 0))).Take(mostPatches).ToArray();
                    c.UpdateSubresource(list, patchBuffer);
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
                    Put(6, new Vector3(wide, high, sheet ? 1f : 0f), range);
                    Put(7, sky.Beam * (Math.Max(WeatherState.SnowBright / 2.2f, 1f) * 0.9f), strong);
                    deepIs[32] = snowLook.X; deepIs[33] = snowLook.Y; deepIs[34] = snowLook.Z; deepIs[35] = snowLook.W;
                    Put(9, new Vector3(endFrom, endTo, each), 0f);
                    Put(10, Enu((Vector3)_base.Right), 0f);
                    Put(11, Enu((Vector3)_base.Up), 0f);
                    Put(12, Enu((Vector3)_base.Backward), 0f);
                    Put(13, East, 0f);
                    Put(14, North, 0f);
                    Put(15, Up, 0f);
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
                    c.VertexShader.SetShaderResource(2, tops.From);
                    c.VertexShader.SetShaderResource(3, patchFrom);
                    c.PixelShader.Set(with);
                    c.PixelShader.SetConstantBuffer(0, deepNumbers);
                    c.PixelShader.SetSampler(0, wrap);
                    c.PixelShader.SetSampler(1, smooth);
                    c.PixelShader.SetShaderResource(0, ground.From);
                    c.PixelShader.SetShaderResource(2, tops.From);
                    c.PixelShader.SetShaderResource(8, soil);
                    c.PixelShader.SetShaderResource(9, crust);
                }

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
                        lastAt = null;
                        depthNow = depth;
                    }

                    Tops(false);
                    Patches(deepIs[15], GroundLow, GroundTop + depth * 3f);
                }

                float[] extra = null;
                void Sheet(PixelShader with)
                {
                    Stage(vsSheet, with, depthInto, kept.Select(one => one.Into).ToArray());
                    c.InputAssembler.SetIndexBuffer(indices, Format.R16_UInt, 0);
                    c.DrawIndexedInstanced(index.Count, patches, 0, 0, 0);
                }

                void Shade(PixelShader with)
                {
                    Stage(vsFull, with, null, shade.Into);
                    c.PixelShader.SetShaderResource(4, depthFrom);
                    c.Draw(3, 0);
                }

                void Through()
                {
                    Stage(vsFull, psThrough, null, lit.Into);
                    c.OutputMerger.SetBlendState(add);
                    c.PixelShader.SetShaderResource(4, depthFrom);
                    c.PixelShader.SetShaderResource(5, kept[1].From);
                    c.PixelShader.SetShaderResource(6, kept[2].From);
                    c.PixelShader.SetShaderResource(7, shade.From);
                    c.Draw(3, 0);
                }

                void Drawn(Stand stand, Snowy sky, float depth, bool alone = false)
                {
                    Stage(vsGround, psGround, depthInto, made.Select(one => one.Into).ToArray());
                    c.ClearDepthStencilView(depthInto, DepthStencilClearFlags.Depth, 0f, 0);
                    foreach (Paper one in made)
                        c.ClearRenderTargetView(one.Into, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                    c.Draw(6 * 509 * 509, 0);
                    c.VertexShader.Set(vsBlocks);
                    c.PixelShader.Set(psBlocks);
                    c.Draw(36 * 8, 0);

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
                        Give(_extraBuffer, extra);
                        c.PixelShader.Set(with);
                        c.PixelShader.SetConstantBuffer(0, _frameBuffer);
                        c.PixelShader.SetSampler(0, smooth);
                        c.PixelShader.SetSampler(1, smooth);
                        for (int n = 0; n < 4; n++)
                            c.PixelShader.SetShaderResource(n, made[n].From);
                        c.PixelShader.SetConstantBuffer(ShelterFeed.ConstantSlot, _extraBuffer);
                        c.PixelShader.SetShaderResource(ShelterFeed.RecordSlot, _record);
                        c.Draw(3, 0);
                    }

                    if (depth > 0f)
                        Sheet(psSheet);
                    Shade(psShade);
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
                foreach (Snowy sky in skies.Split(',').Select(name => DeepSkies.Concat(Skies).First(one => one.Name == name)))
                {
                    skyCells = Still(SnowSkyCells(sky), 8, 8, Format.R32G32B32A32_Float, 16);
                    foreach (Stand stand in stands.Split(',').Select(name => DeepStands.First(one => one.Name == name)))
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
                                    bright = Exposure(seen, deepAt, sky.Key);
                                int broken = seen.Count(v => !v.IsValid() || v.Min() < 0f);
                                right &= broken == 0;
                                string name = Path.Combine(folder, stand.Name + "-" + sky.Name + "-" + F(100f * depth, "0") + "cm.png");
                                Shown(seen, deepAt, sky, look, view, near, bright, wide, high, name);
                                say("  " + name + ": " + patches + " patches, " + patches * index.Count / 3 + " triangles, " + broken + " out of range");
                            }
                        else if (what == "times")
                            foreach (float depth in asked)
                            {
                                Placed(stand, sky, depth, eye, to);
                                Drawn(stand, sky, depth);
                                double Of(Action work, int times = 100) { LightCheck.Timed(device, 10, work, null); return LightCheck.Timed(device, times, work, null); }
                                // (Once with what is before it drawn, and once over its own depths, where only the nearest of it counts: the first is what the game would have.)
                                Drawn(stand, sky, 0f);
                                double drawn = Of(() => { c.ClearState(); Sheet(psSheetTimed); }, 1);
                                var each_ = new List<double>();
                                for (int n = 0; n < 40; n++)
                                {
                                    Drawn(stand, sky, 0f);
                                    c.Flush();
                                    each_.Add(LightCheck.Timed(device, 1, () => Sheet(psSheetTimed), null));
                                }

                                each_.Sort();
                                drawn = each_[each_.Count / 2];
                                double nothing = Of(() => { Stage(vsSheet, null, depthInto); c.InputAssembler.SetIndexBuffer(indices, Format.R16_UInt, 0); c.DrawIndexedInstanced(index.Count, patches, 0, 0, 0); });
                                double shaded = Of(() => Shade(psShadeTimed)), through = Of(Through);
                                double all = Of(() => Tops(true), 20), drifts = Of(() => Compute(csDrift, drift.Into, 64, 64, 1), 20);
                                double Walk(float metres)
                                {
                                    Vector3 from = eyeNow;
                                    int n = 0;
                                    double ms = LightCheck.Timed(device, 60, () => { eyeNow = from + new Vector3(0.6f, 0.8f, 0f) * (metres * ++n); Tops(false); }, null);
                                    eyeNow = from;
                                    lastAt = null;
                                    Tops(true);
                                    return ms;
                                }

                                double walk = Walk(1.5f / 90f), run = Walk(6f / 90f), fly = Walk(60f / 90f);
                                say("  " + stand.Name + ", " + sky.Name + ", " + F(100f * depth, "0") + " cm, " + cells + " quads across: " + patches + " patches, " + patches * index.Count / 3 + " triangles; the sheet " + F(drawn, "0.000") + " ms (its shape alone " + F(nothing, "0.000") + "), its shadow and the way through " + F(shaded, "0.000")
                                    + ", the light through " + F(through, "0.000") + "; heights: walking " + F(walk, "0.000") + ", running " + F(run, "0.000") + ", at 60 m/s " + F(fly, "0.000") + ", all anew " + F(all, "0.000") + "; drifts anew " + F(drifts, "0.000"));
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

                                if (what == "walk")
                                    for (int n = 0; n < frames; n++)
                                    {
                                        (Vector3 e, Vector3 t) = Stands(n);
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
                ShelterFeed.Pretend(-1, Vector3.Zero, Vector3.Zero, 0f, 0f, 0f, Vector3.Zero);
                _context?.ClearState();
                _context?.Flush();
                held.Reverse();
                foreach (IDisposable one in held)
                    try { one.Dispose(); } catch { }
            }
        }

        private static float GroundLow, GroundTop;

        private static uint[] ReadWords(Device device, DeviceContext c, Texture2D from, int wide, int high)
        {
            var back = new uint[wide * high];
            Texture2DDescription d = from.Description;
            d.Usage = ResourceUsage.Staging;
            d.BindFlags = BindFlags.None;
            d.CpuAccessFlags = CpuAccessFlags.Read;
            using (var copy = new Texture2D(device, d))
            {
                c.CopyResource(from, copy);
                SharpDX.DataBox box = c.MapSubresource(copy, 0, MapMode.Read, MapFlags.None);
                for (int y = 0; y < high; y++)
                    fixed (uint* to = &back[y * wide])
                        System.Buffer.MemoryCopy((void*)(box.DataPointer + y * box.RowPitch), to, wide * 4, wide * 4);
                c.UnmapSubresource(copy, 0);
            }

            return back;
        }
    }
}
