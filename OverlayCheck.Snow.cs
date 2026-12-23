using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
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
    // Light in lying snow, looked at without the game (tools\snow-light-check.ps1): a made-up snowfield (Shaders\SnowStub.hlsl), half of it the plugin's own snow and half the planet's, goes
    // through the real overlay (which marks what is snow), is kept as the game keeps its surfaces, and is lit by the game's own lighting shader as the plugin puts it in place (LightFew.LightingText).
    // Only the sky behind and the way a finished picture is brought to the screen are stand-ins. Pictures, what it costs, and how steady it is as the camera goes along.
    internal static unsafe partial class OverlayCheck
    {
        private sealed class Snowy
        {
            public string Name;
            public Vector3 Sun, Beam, Zenith, Horizon, Glow;       // which way it stands (east, north, up); the light of it on a white face square to it; the sky
            public bool Moon;
            public Vector3 MoonWay, MoonBeam;                     // (a moon beside the sun)
            public float Key = 0.5f;                              // how bright the snow is to be shown in the picture without any of this
        }

        private static readonly Snowy[] Skies =
        {
            new Snowy { Name = "noon", Sun = Way(238, 33), Beam = new Vector3(1f, 0.95f, 0.87f), Zenith = new Vector3(0.035f, 0.080f, 0.215f), Horizon = new Vector3(0.125f, 0.185f, 0.29f), Glow = new Vector3(0.5f, 0.45f, 0.38f), Key = 0.60f },
            new Snowy { Name = "low-sun-behind", Sun = Way(208, 11), Beam = new Vector3(0.62f, 0.43f, 0.26f), Zenith = new Vector3(0.022f, 0.040f, 0.085f), Horizon = new Vector3(0.085f, 0.080f, 0.085f), Glow = new Vector3(0.4f, 0.24f, 0.1f), Key = 0.42f },
            new Snowy { Name = "low-sun-ahead", Sun = Way(14, 11), Beam = new Vector3(0.62f, 0.43f, 0.26f), Zenith = new Vector3(0.022f, 0.040f, 0.085f), Horizon = new Vector3(0.085f, 0.080f, 0.085f), Glow = new Vector3(0.4f, 0.24f, 0.1f), Key = 0.42f },
            new Snowy { Name = "overcast", Sun = Way(200, 42), Beam = Vector3.Zero, Zenith = new Vector3(0.21f, 0.215f, 0.22f), Horizon = new Vector3(0.10f, 0.103f, 0.107f), Key = 0.46f },
            new Snowy { Name = "moonlight", Sun = Way(28, 24), Beam = new Vector3(0.0030f, 0.0033f, 0.0038f), Zenith = new Vector3(0.00009f, 0.00012f, 0.00022f), Horizon = new Vector3(0.00020f, 0.00024f, 0.00034f), Moon = true, Key = 0.115f },
            // (The sun going down with a moon up, in steps: it is the brighter light, then the moon is. And the sun straight overhead.)
            Dusk("dusk", 1.2, 0.10f), Dusk("dusk-late", 0.6, 0.012f), Dusk("dusk-even", 0.4, 0.0036f), Dusk("dusk-gone", 0.3, 0.0009f),
            new Snowy { Name = "overhead", Sun = Way(20, 84), Beam = new Vector3(1f, 0.97f, 0.92f), Zenith = new Vector3(0.035f, 0.080f, 0.215f), Horizon = new Vector3(0.125f, 0.185f, 0.29f), Glow = new Vector3(0.5f, 0.45f, 0.38f), Key = 0.60f },
        };

        private static Snowy Dusk(string name, double up, float beam) => new Snowy
        {
            Name = name, Sun = Way(14, up), Beam = new Vector3(beam, beam * 0.48f, beam * 0.2f), Zenith = new Vector3(0.0009f, 0.0013f, 0.0028f), Horizon = new Vector3(0.0035f, 0.0025f, 0.0022f), Glow = new Vector3(0.02f, 0.011f, 0.004f),
            MoonWay = Way(320, 28), MoonBeam = new Vector3(0.0030f, 0.0033f, 0.0038f), Key = 0.25f,
        };

        private static Vector3 Way(double bearing, double high)
        {
            double b = bearing * Math.PI / 180.0, h = high * Math.PI / 180.0;
            return new Vector3((float)(Math.Sin(b) * Math.Cos(h)), (float)(Math.Cos(b) * Math.Cos(h)), (float)Math.Sin(h));
        }

        private sealed class Stand
        {
            public string Name;
            public Vector3 Eye, At;     // metres east and north of the base's middle, and up from it
            public float Lens = 70f;
            public bool Bare, AllPlanets, NoBlocks;
        }

        private static readonly Stand[] Stands =
        {
            new Stand { Name = "near", Eye = new Vector3(0.1f, -2.6f, 0.12f), At = new Vector3(-0.35f, 5.4f, -1.75f) },
            new Stand { Name = "wide", Eye = new Vector3(0f, -26f, 8.5f), At = new Vector3(0f, 60f, -4f), Lens = 65f },
            new Stand { Name = "prints", Eye = new Vector3(0.25f, 0.15f, -0.05f), At = new Vector3(0.10f, 2.5f, -1.55f), Lens = 50f },
            new Stand { Name = "block", Eye = new Vector3(-2.4f, 4.3f, 0.75f), At = new Vector3(-4.6f, 8.6f, -0.75f), Lens = 60f },
            new Stand { Name = "side-by-side", Eye = new Vector3(0.3f, 16.5f, 0.15f), At = new Vector3(0.3f, 21.5f, -1.75f), Lens = 60f },
            new Stand { Name = "filled", Eye = new Vector3(0.1f, -2.6f, 0.12f), At = new Vector3(0.1f, 0.6f, -1.75f), Lens = 75f, NoBlocks = true },
            new Stand { Name = "bare", Eye = new Vector3(0.1f, -2.6f, 0.12f), At = new Vector3(0.1f, 0.6f, -1.75f), Lens = 75f, Bare = true, NoBlocks = true },
            new Stand { Name = "low", Eye = new Vector3(2.6f, 3.2f, -1.25f), At = new Vector3(2.9f, 9.5f, -1.5f), Lens = 70f },
            new Stand { Name = "high", Eye = new Vector3(-40f, -120f, 90f), At = new Vector3(20f, 120f, -4f), Lens = 70f },
            new Stand { Name = "along", Eye = new Vector3(-2.6f, 3.0f, 0.2f), At = new Vector3(1.6f, 9.4f, -1.7f), Lens = 65f },
        };

        private static Vector3 _walk;

        private static Vector3 World(Vector3 enu) => East * enu.X + North * enu.Y + Up * enu.Z;

        private static Vector3 SkyShown(Snowy sky, Vector3 way, bool disc)
        {
            float up = Math.Max(Vector3.Dot(way, Up), 0f), near = Math.Max(Vector3.Dot(way, World(sky.Sun)), 0f);
            Vector3 l = Vector3.Lerp(sky.Horizon, sky.Zenith, (float)(1.0 - Math.Exp(-4.0 * up)));
            if (sky.Glow != Vector3.Zero)
                l += sky.Glow * (float)(0.35 * Math.Pow(near, 14.0) + 1.1 * Math.Pow(near, 180.0));
            if (disc && sky.Glow != Vector3.Zero && near > 0.99996f)
                l += sky.Beam * 60f;
            return l;
        }

        // What Sky hands the lighting: the light on a face turned each way, the sun, the snow's brightness and the night's bodies (SurfaceSky.hlsli).
        private static Vector4[] SnowSkyCells(Snowy sky)
        {
            var cells = new Vector4[8 * 8];
            Vector3 level = Vector3.Zero;
            for (int pass = 0; pass < 2; pass++)
                for (int k = pass == 0 ? 32 : 0; k < (pass == 0 ? 33 : 32); k++)
                {
                    Vector3 n = pass == 0 ? Up : (Vector3)LightCheck.ProbeWay((k % 8 + 0.5) / 8.0, (k / 8 + 0.5) / 4.0), sum = Vector3.Zero;
                    float every = 0f;
                    for (int j = 0; j < 4096; j++)
                    {
                        double y = 1.0 - 2.0 * (j + 0.5) / 4096.0, a = j * 2.39996323, r = Math.Sqrt(1.0 - y * y);
                        var d = new Vector3((float)(Math.Cos(a) * r), (float)y, (float)(Math.Sin(a) * r));
                        float w = Math.Max(Vector3.Dot(d, n), 0f);
                        sum += (Vector3.Dot(d, Up) > 0f ? SkyShown(sky, d, false) : level) * w;
                        every += w;
                    }

                    sum /= every;
                    if (pass == 0)
                        level = (sum + sky.Beam * Math.Max(sky.Sun.Z, 0f)) * 0.8f;       // (snow all about throws back most of it)
                    else
                        cells[k] = new Vector4(sum, 1f);
                }

            Vector3 way = World(sky.Sun);
            cells[1 + 32] = new Vector4(way, 1f);
            cells[2 + 32] = new Vector4(1f, 1f, 1f, 0f);
            cells[3 + 32] = new Vector4(0f, Math.Max(WeatherState.SnowBright / 2.2f, 1f), 0f, 0f);
            cells[0 + 56] = new Vector4(0f, 0f, 0f, 0f);
            bool beside = sky.MoonBeam != Vector3.Zero;
            cells[1 + 56] = new Vector4(1f, 1f, 1f, sky.Moon || beside ? 1f : 0f);
            if (sky.Moon || beside)
            {
                cells[2 + 56] = new Vector4(beside ? World(sky.MoonWay) : way, 0.005f);
                cells[3 + 56] = new Vector4(beside ? sky.MoonBeam : sky.Beam, 0.2f);
            }

            return cells;
        }

        // One of the game's own pictures of a ground, as it lies on the disk (BC7 with its smaller sizes).
        private static ShaderResourceView GamePicture(Device device, string content, string name, bool colour, List<IDisposable> held)
        {
            byte[] file = File.ReadAllBytes(Path.Combine(content, "Textures", "Voxels", name));
            int high = BitConverter.ToInt32(file, 12), wide = BitConverter.ToInt32(file, 16), levels = Math.Max(BitConverter.ToInt32(file, 28), 1), at = 148;
            GCHandle pin = GCHandle.Alloc(file, GCHandleType.Pinned);
            var parts = new SharpDX.DataRectangle[levels];
            for (int n = 0; n < levels; n++)
            {
                int w = Math.Max(((wide >> n) + 3) / 4, 1), h = Math.Max(((high >> n) + 3) / 4, 1);
                parts[n] = new SharpDX.DataRectangle(pin.AddrOfPinnedObject() + at, w * 16);
                at += w * h * 16;
            }

            var picture = Keep(held, new Texture2D(device, new Texture2DDescription { Width = wide, Height = high, ArraySize = 1, MipLevels = levels, Format = colour ? Format.BC7_UNorm_SRgb : Format.BC7_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource }, parts));
            pin.Free();
            return Keep(held, new ShaderResourceView(device, picture));
        }

        private sealed class Paper : IDisposable
        {
            public readonly Texture2D Picture;
            public readonly RenderTargetView Into;
            public readonly ShaderResourceView From;

            public Paper(Device device, int wide, int high, Format format)
            {
                Picture = new Texture2D(device, new Texture2DDescription { Width = wide, Height = high, MipLevels = 1, ArraySize = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource });
                Into = new RenderTargetView(device, Picture);
                From = new ShaderResourceView(device, Picture);
            }

            public void Dispose()
            {
                From.Dispose();
                Into.Dispose();
                Picture.Dispose();
            }
        }

        private static byte[] SnowBuilt(string text, string entry, string profile, string overlay, params string[] macros)
        {
            // (Kept from one run to the next: the made-up ground is slow to build.)
            string kept;
            using (var sum = System.Security.Cryptography.SHA1.Create())
                kept = Path.Combine(Path.GetTempPath(), "ws-snow-light-" + BitConverter.ToString(sum.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text + ShaderText.Whole(overlay) + entry + profile + string.Join(";", macros)))).Replace("-", "") + ".cso");
            if (File.Exists(kept))
                return File.ReadAllBytes(kept);
            using (var include = new OverlayInclude { Text = overlay })
            using (CompilationResult made = ShaderBytecode.Compile(text, entry, profile, overlay.Length > 0 ? ShaderFlags.OptimizationLevel3 : ShaderFlags.OptimizationLevel1, EffectFlags.None, macros.Select(m => new ShaderMacro(m.Split('=')[0], m.Split('=')[1])).ToArray(), include, "snow"))
            {
                if (made == null || made.HasErrors || made.Bytecode == null)
                    throw new InvalidOperationException(entry + ": " + made?.Message);
                File.WriteAllBytes(kept, made.Bytecode.Data);
                return made.Bytecode.Data;
            }
        }

        /// <summary>To be called on a thread with a deep stack (tools\snow-light-check.ps1). `what`: pictures, times, steady. `levels`: light in our snow : in the planet's : sparkle, one after the other.</summary>
        internal static bool Snow(string stub, string scene, string overlay, string settings, string content, string what, string stands, string skies, string levels, int wide, int high, bool hardware, string folder, Action<string> say)
        {
            var held = new List<IDisposable>();
            string builtIn = Settings.Snapshot(), vanilla = Path.Combine(content, "Shaders");
            CultureInfo plain = CultureInfo.InvariantCulture;
            Func<double, string, string> f = (v, form) => v.ToString(form, plain);
            try
            {
                Settings.Restore(builtIn);
                Settings.Restore(settings);
                MakeWorld();
                byte[] full = null, field = null, block = null, ours = null, planets = null, was = null, now = null;
                Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = 6 },
                    () => full = SnowBuilt(scene, "VSFull", "vs_5_0", ""), () => field = SnowBuilt(scene, "PSScene", "ps_5_0", ""),
                    () => block = SnowBuilt(stub, "PSGame", "ps_5_0", overlay, "STUB_WITH_OVERLAY=1", "STUB_KIND=1", "STUB_GAME=1", "RENDERING_PASS=0"),
                    () => ours = SnowBuilt(stub, "PSGame", "ps_5_0", overlay, "STUB_WITH_OVERLAY=1", "STUB_KIND=3", "STUB_GAME=3", "RENDERING_PASS=0", "USE_VOXEL_DATA=1"),
                    () => planets = SnowBuilt(stub, "PSGame", "ps_5_0", overlay, "STUB_WITH_OVERLAY=1", "STUB_KIND=3", "STUB_GAME=4", "RENDERING_PASS=0", "USE_VOXEL_DATA=1"),
                    () => { using (ShaderBin.Built built = ShaderBin.Compile(LightFew.LightingText(vanilla, 1), "__pixel_shader", "ps_5_0")) was = built.Bytecode.Data; },
                    () => { using (ShaderBin.Built built = ShaderBin.Compile(LightFew.LightingText(vanilla, 3), "__pixel_shader", "ps_5_0")) now = built.Bytecode.Data; });

                Device device = _device = Keep(held, new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None));
                DeviceContext c = _context = device.ImmediateContext;
                say("on " + Card() + ", " + wide + " x " + high);
                VertexShader vs = _vs = Keep(held, new VertexShader(device, full));
                PixelShader psField = Keep(held, new PixelShader(device, field)), psBlock = Keep(held, new PixelShader(device, block)), psOurs = Keep(held, new PixelShader(device, ours)), psPlanets = Keep(held, new PixelShader(device, planets));
                PixelShader litWas = Keep(held, new PixelShader(device, was)), litNow = Keep(held, new PixelShader(device, now));
                _frameBuffer = Keep(held, new Buffer(device, new BufferDescription(22 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                _extraBuffer = Keep(held, new Buffer(device, new BufferDescription(ShelterFeed.FloatCount * 4, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                Buffer sceneNumbers = Keep(held, new Buffer(device, new BufferDescription(32, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                Buffer frame = Keep(held, new Buffer(device, new BufferDescription(2048, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                SamplerStateDescription round = SamplerStateDescription.Default();
                round.Filter = Filter.MinMagMipLinear;
                round.AddressU = round.AddressV = round.AddressW = TextureAddressMode.Wrap;
                SamplerState wrap = Keep(held, new SamplerState(device, round));
                round.AddressU = round.AddressV = round.AddressW = TextureAddressMode.Clamp;
                SamplerState smooth = Keep(held, new SamplerState(device, round));
                RasterizerStateDescription cuts = RasterizerStateDescription.Default();
                cuts.CullMode = CullMode.None;
                cuts.IsScissorEnabled = true;
                RasterizerState raster = _raster = Keep(held, new RasterizerState(device, cuts));
                var grounds = new[] { "Snow_01_ForAxisXZ_cm.dds", "Snow_01_ForAxisXZ_ng.dds", "Snow_01_Far1_cm.dds", "Snow_01_Far1_ng.dds", "Soil_cm.dds", "Rocks_Grass_Rock_cm.dds", "Rocks_Grass_Rock_ng.dds" }
                    .Select(name => GamePicture(device, content, name, name.EndsWith("_cm.dds", StringComparison.Ordinal), held)).ToArray();

                Paper[] made = new[] { Format.R32G32B32A32_Float, Format.R32G32B32A32_Float, Format.R32G32B32A32_Float, Format.R32G32B32A32_Float, Format.R32_Float, Format.R8_UNorm }.Select(one => Keep(held, new Paper(device, wide, high, one))).ToArray();
                Paper[] kept = new[] { Format.R8G8B8A8_UNorm_SRgb, Format.R10G10B10A2_UNorm, Format.R8G8B8A8_UNorm }.Select(one => Keep(held, new Paper(device, wide, high, one))).ToArray();
                Paper none = Keep(held, new Paper(device, wide, high, Format.R8_UNorm)), lit = Keep(held, new Paper(device, wide, high, Format.R11G11B10_Float));
                ShaderResourceView Still<T>(T[] from, int w, int h, Format format, int each) where T : struct
                {
                    var picture = Keep(held, new Texture2D(device, new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }));
                    c.UpdateSubresource(from, picture, 0, w * each);
                    return Keep(held, new ShaderResourceView(device, picture));
                }

                ShaderResourceView stencil = Still(new ushort[wide * high], wide, high, Format.R8G8_UInt, 2), open = Still(new byte[] { 255 }, 1, 1, Format.R8_UNorm, 1), mirrors = Still(LightCheck.Lut(), 64, 64, Format.R32G32_Float, 8);
                var recordAs = new Texture2DDescription
                {
                    Width = GroundRecord.Wide, Height = GroundRecord.Tall, MipLevels = 1, ArraySize = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                };
                _recordPicture = Keep(held, new Texture2D(device, recordAs));
                _recordPictureWas = Keep(held, new Texture2D(device, recordAs));
                _record = Keep(held, new ShaderResourceView(device, _recordPicture));

                // (Nothing is coming down: it has snowed, and cleared. The same for the planet's side, with nothing lying on the ground.)
                float lying = float.Parse(Environment.GetEnvironmentVariable("WS_SNOW_LIES") ?? "1", plain);
                var fallen = new Case { Name = "snow lies", Falling = Materials.Snow, Snow = lying, LandSnow = lying };
                var bare = new Case { Name = "the planet's own", Falling = Materials.Snow, Snow = 1f, LandSnow = 0f };
                SetWeather(fallen);

                var view = new View();
                MatrixD look = MatrixD.Identity;
                void Tiles(Action draw)
                {
                    // (In pieces: Windows takes the card away from whoever keeps it for two seconds.)
                    int pieces = hardware ? 6 : 2;
                    for (int y = 0; y < pieces; y++)
                        for (int x = 0; x < pieces; x++)
                        {
                            c.Rasterizer.SetScissorRectangle(wide * x / pieces, high * y / pieces, wide * (x + 1) / pieces, high * (y + 1) / pieces);
                            draw();
                            c.Flush();
                        }
                }

                void Stage(PixelShader with, params RenderTargetView[] into)
                {
                    c.ClearState();
                    c.OutputMerger.SetRenderTargets(null, into);
                    c.Rasterizer.State = raster;
                    c.Rasterizer.SetViewport(0, 0, wide, high);
                    c.Rasterizer.SetScissorRectangle(0, 0, wide, high);
                    c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    c.VertexShader.Set(vs);
                    c.PixelShader.Set(with);
                }

                // The surfaces of one view, by one sun.
                const float near = 0.05f;
                void Surfaces(Stand stand, Snowy sky, Vector3 moved, float turned)
                {
                    Vector3 eye = stand.Eye + moved, to = stand.At - stand.Eye;
                    double a = Math.Atan2(to.X, to.Y) + turned, flat = Math.Sqrt(to.X * to.X + to.Y * to.Y);
                    to = new Vector3((float)(Math.Sin(a) * flat), (float)(Math.Cos(a) * flat), to.Z);
                    view.Name = stand.Name;
                    view.Camera = _base.Translation + (Vector3D)World(eye);
                    look = MatrixD.CreateWorld(Vector3D.Zero, Vector3D.Normalize((Vector3D)World(to)), (Vector3D)Up);
                    view.Ahead = (Vector3)look.Forward;
                    view.Right = (Vector3)look.Right;
                    view.Above = (Vector3)look.Up;
                    view.TanX = (float)Math.Tan(stand.Lens * Math.PI / 360.0);
                    view.TanY = view.TanX * high / wide;
                    float[] numbers = MakeFrameConstants(fallen, view);
                    numbers[2] = wide;
                    numbers[3] = high;
                    Give(_frameBuffer, numbers);
                    Vector3 sun = World(sky.Sun);
                    Give(sceneNumbers, new[] { sun.X, sun.Y, sun.Z, 95f, stand.Bare ? 1f : 0f, near, stand.NoBlocks ? 1f : 0f, stand.AllPlanets ? 1f : 0f });
                    Stage(psField, made.Select(one => one.Into).ToArray());
                    foreach (Paper one in made)
                        c.ClearRenderTargetView(one.Into, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                    c.PixelShader.SetConstantBuffer(0, _frameBuffer);
                    c.PixelShader.SetConstantBuffer(1, sceneNumbers);
                    c.PixelShader.SetSampler(0, wrap);
                    c.PixelShader.SetShaderResources(0, grounds);
                    Tiles(() => c.Draw(3, 0));

                    float[] at = LightCheck.Frame(look, view.TanX, view.TanY, near, wide, high);
                    // (WS_SNOW_WRAP=1: so that the place comes round to nothing between the second frame and the third, as it does every 256 m.)
                    Vector3D turnsAt = Environment.GetEnvironmentVariable("WS_SNOW_WRAP") == "1" ? _base.Translation + (Vector3D)World(stand.Eye + _walk * 1.5f) : Vector3D.Zero;
                    at[145] = Wrapped(view.Camera.X - turnsAt.X);
                    at[146] = Wrapped(view.Camera.Y - turnsAt.Y);
                    at[147] = Wrapped(view.Camera.Z - turnsAt.Z);
                    // (The sun's own colour: LightCheck lays its own there. A white face square to it shows Beam.)
                    for (int k = 0; k < 3; k++)
                    {
                        at[156 + k] = sky.Moon ? 0f : sky.Beam.GetDim(k);
                        at[160 + k] = -sun.GetDim(k);
                    }

                    at[159] = 3.14159265f;
                    var wholeFrame = new float[512];
                    Array.Copy(at, wholeFrame, Math.Min(at.Length, 512));
                    Give(frame, wholeFrame);
                }

                // What lies on them, and what of it is snow: the real overlay, as asked for by the three settings.
                float[] extra = null;
                void Overlaid(float[] ask)
                {
                    Stage(psBlock, kept.Select(one => one.Into).ToArray());
                    foreach (Paper one in kept)
                        c.ClearRenderTargetView(one.Into, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                    foreach (PixelShader with in new[] { psBlock, psOurs, psPlanets })
                    {
                        Case test = with == psPlanets ? bare : fallen;
                        MakeRecord(test);
                        extra = MakeConstants(test, view);
                        extra[(7 + 2 * 6 + 3) * 4 + 3] = -1f;       // (no map of its rooms: these blocks are not in it)
                        for (int k = 0; k < 3; k++)
                            extra[ShelterFeed.SnowLightIndex + k] = ask[k];
                        extra[ShelterFeed.SnowLightIndex + 3] = ask.Any(one => one > 0f) ? 1f : 0f;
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
                }

                ShaderResourceView cells = null;
                void Lit(Snowy sky, PixelShader with)
                {
                    Stage(with, lit.Into);
                    CommonShaderStage<PixelShader> ps = c.PixelShader;
                    ps.SetConstantBuffer(0, frame);
                    ps.SetConstantBuffer(ShelterFeed.ConstantSlot, _extraBuffer);
                    for (int s = 0; s < 4; s++)
                        ps.SetSampler(s, smooth);
                    ps.SetSampler(13, smooth);
                    ps.SetShaderResource(0, made[4].From);
                    for (int n = 0; n < 3; n++)
                        ps.SetShaderResource(1 + n, kept[n].From);
                    ps.SetShaderResource(4, stencil);
                    ps.SetShaderResource(12, open);
                    ps.SetShaderResource(15, mirrors);
                    ps.SetShaderResource(19, sky.Moon ? none.From : made[5].From);
                    ps.SetShaderResource(119, sky.Moon ? made[5].From : null);
                    ps.SetShaderResource(ShaderOverride.SkyLightSlot, cells);
                    c.Draw(3, 0);
                }

                float[] ReadDepth()
                {
                    var back = new float[wide * high];
                    Texture2DDescription d = made[4].Picture.Description;
                    d.Usage = ResourceUsage.Staging;
                    d.BindFlags = BindFlags.None;
                    d.CpuAccessFlags = CpuAccessFlags.Read;
                    using (var copy = new Texture2D(device, d))
                    {
                        c.CopyResource(made[4].Picture, copy);
                        SharpDX.DataBox box = c.MapSubresource(copy, 0, MapMode.Read, MapFlags.None);
                        for (int y = 0; y < high; y++)
                            Marshal.Copy(box.DataPointer + y * box.RowPitch, back, y * wide, wide);
                        c.UnmapSubresource(copy, 0);
                    }

                    return back;
                }

                float[][] asked = levels.Split(',').Select(one => one.Split(':').Select(v => float.Parse(v, plain)).ToArray()).Select(v => v.Length == 1 ? new[] { v[0], v[0], v[0] } : v).ToArray();
                bool right = true;
                foreach (Stand stand in stands.Split(',').Select(name => Stands.First(one => one.Name == name)))
                foreach (Snowy sky in skies.Split(',').Select(name => Skies.First(one => one.Name == name)))
                {
                    cells = Still(SnowSkyCells(sky), 8, 8, Format.R32G32B32A32_Float, 16);
                    if (what == "pictures")
                    {
                        Surfaces(stand, sky, Vector3.Zero, 0f);
                        float[] depth = ReadDepth();
                        float bright = 0f;
                        Vector3[] plainly = null;
                        for (int level = 0; level < asked.Length; level++)
                        {
                            Overlaid(asked[level]);
                            Lit(sky, level == 0 && asked[0].All(v => v == 0f) ? litWas : litNow);
                            Vector3[] seen = LightCheck.Read(device, lit.Picture, wide, high);
                            if (bright == 0f)
                                bright = Exposure(seen, depth, sky.Key);
                            if (level == 0)
                                plainly = seen;
                            else
                            {
                                // (What it does to the picture in numbers: nothing out of range, and how much brighter or darker at the most.)
                                int broken = 0, black = 0;
                                double most = 0.0, sum = 0.0, was0 = 0.0;
                                for (int k = 0; k < seen.Length; k++)
                                {
                                    float l = Level(seen[k]), l0 = Level(plainly[k]);
                                    broken += float.IsNaN(l) || float.IsInfinity(l) || l < 0f ? 1 : 0;
                                    black += l < 0.3f * l0 ? 1 : 0;
                                    most = Math.Max(most, l * bright);
                                    sum += l;
                                    was0 += l0;
                                }

                                right &= broken == 0;
                                say("    at " + string.Join(":", asked[level].Select(v => f(v, "0.##"))) + ": " + broken + " pixels out of range, " + black + " less than a third as bright as off, the brightest " + f(most, "0.0") + " times white, all together " + f(100.0 * (sum / was0 - 1.0), "+0.0;-0.0") + "%");
                            }

                            string name = Path.Combine(folder, stand.Name + "-" + sky.Name + "-" + level + ".png");
                            Shown(seen, depth, sky, look, view, near, bright, wide, high, name);
                            say("  " + name);
                            // (And by the shader that can do it, asked for nothing: every bit has to be the same.)
                            if (level == 0 && asked[0].All(v => v == 0f))
                            {
                                Lit(sky, litNow);
                                Vector3[] again = LightCheck.Read(device, lit.Picture, wide, high);
                                int differ = 0;
                                float most = 0f;
                                for (int k = 0; k < seen.Length; k++)
                                    if (!seen[k].Equals(again[k]))
                                    {
                                        most = Math.Max(most, (seen[k] - again[k]).Length() / Math.Max(seen[k].Length(), 1e-9f));
                                        if (differ++ < 3)
                                            say("      at " + k % wide + ", " + k / wide + ": " + seen[k] + " and " + again[k] + ", depth " + depth[k]);
                                    }

                                say("    asked for nothing: " + differ + " pixels differ between the two shaders, by " + f(100f * most, "0.00") + "% at most");
                                // (The last digit of a sum may be rounded otherwise in a shader with more in it. The one that can do it is never used while nothing is asked for.)
                                right &= differ < 1e-5 * seen.Length && most < 0.016f;
                            }
                        }
                    }
                    else if (what == "times")
                    {
                        Surfaces(stand, sky, Vector3.Zero, 0f);
                        var said = new List<string>();
                        foreach (float[] ask in asked)
                        {
                            Overlaid(ask);
                            PixelShader with = ask.All(v => v == 0f) ? litWas : litNow;
                            LightCheck.Timed(device, 20, () => Lit(sky, with), null);
                            double ms = LightCheck.Timed(device, 200, () => Lit(sky, with), null);
                            said.Add(string.Join(":", ask.Select(v => f(v, "0.##"))) + " " + f(ms, "0.000") + " ms");
                        }

                        Overlaid(asked[0]);
                        double idle = LightCheck.Timed(device, 200, () => Lit(sky, litNow), null);
                        say("  " + stand.Name + ", " + sky.Name + ": the lighting step " + string.Join(", ", said) + "; the shader that can do it, with no snow marked, " + f(idle, "0.000") + " ms");
                    }
                    else if (what == "steady")
                        Steady(stand, sky, asked, wide, high, near, folder, () => ReadDepth(), (moved, turned) => Surfaces(stand, sky, moved, turned), ask => { Overlaid(ask); Lit(sky, ask.All(v => v == 0f) ? litWas : litNow); return LightCheck.Read(device, lit.Picture, wide, high); }, () => look, view, say);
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

        private static float Exposure(Vector3[] seen, float[] depth, float key)
        {
            var some = new List<float>();
            for (int k = 0; k < seen.Length; k += 37)
                if (depth[k] > 0f)
                    some.Add(Vector3.Dot(seen[k], new Vector3(0.2126f, 0.7152f, 0.0722f)));
            some.Sort();
            return key / Math.Max(some[some.Count * 6 / 10], 1e-9f);
        }

        // To the screen: a little haze, the sky behind, the bright ends rolled off as films do (after Narkowicz's fit of ACES), and the light of what is over-bright spread a little about it, as the game's own bloom does.
        // (Snow on the ground is drawn so many times brighter than white, its setting's default: the sky beside it likewise, or it would look like night.)
        private const float SkyOver = 3.4f;

        private static Vector3 Film(Vector3 x)
        {
            float g(float v) => MathHelper.Clamp(v * (2.51f * v + 0.03f) / (v * (2.43f * v + 0.59f) + 0.14f), 0f, 1f);
            return new Vector3(g(x.X), g(x.Y), g(x.Z));
        }

        private static byte[] ToScreen(Vector3[] seen, float[] depth, Snowy sky, MatrixD look, View view, float near, float bright, int wide, int high)
        {
            var light = new Vector3[wide * high];
            float haze = sky.Name == "overcast" ? 0.0011f : 0.00055f;
            Parallel.For(0, high, new ParallelOptions { MaxDegreeOfParallelism = 8 }, y =>
            {
                for (int x = 0; x < wide; x++)
                {
                    int k = x + wide * y;
                    var way = (Vector3)(look.Forward + look.Right * ((2.0 * (x + 0.5) / wide - 1.0) * view.TanX) + look.Up * ((1.0 - 2.0 * (y + 0.5) / high) * view.TanY));
                    float length = way.Length();
                    way /= length;
                    if (depth[k] <= 0f)
                    {
                        // (The sky is shown darker than it is beside the snow, as the plugin's own is.)
                        light[k] = SkyShown(sky, way, true) * bright * SkyOver;
                        continue;
                    }

                    float far = near / depth[k] * length, through = (float)Math.Exp(-far * haze);
                    way.Normalize();
                    light[k] = (seen[k] * through + SkyShown(sky, Vector3.Normalize(way - Up * Math.Min(Vector3.Dot(way, Up), 0f)), false) * SkyOver * (1f - through)) * bright;
                }
            });

            var shown = new byte[wide * high * 4];
            Parallel.For(0, high, new ParallelOptions { MaxDegreeOfParallelism = 8 }, y =>
            {
                for (int x = 0; x < wide; x++)
                {
                    Vector3 v = Film(light[x + wide * y]);
                    int k = 4 * (x + wide * y);
                    for (int n = 0; n < 3; n++)
                    {
                        float a = v.GetDim(2 - n);
                        shown[k + n] = (byte)(255f * (a <= 0.0031308f ? a * 12.92f : 1.055f * (float)Math.Pow(a, 1.0 / 2.4) - 0.055f) + 0.5f);
                    }

                    shown[k + 3] = 255;
                }
            });
            return shown;
        }

        private static void Shown(Vector3[] seen, float[] depth, Snowy sky, MatrixD look, View view, float near, float bright, int wide, int high, string path)
        {
            byte[] shown = ToScreen(seen, depth, sky, look, view, near, bright, wide, high);
            Keep(shown, wide, high, path);
        }

        private static void Keep(byte[] shown, int wide, int high, string path)
        {
            using (var sheet = new System.Drawing.Bitmap(wide, high, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                System.Drawing.Imaging.BitmapData into = sheet.LockBits(new System.Drawing.Rectangle(0, 0, wide, high), System.Drawing.Imaging.ImageLockMode.WriteOnly, sheet.PixelFormat);
                for (int y = 0; y < high; y++)
                    Marshal.Copy(shown, y * wide * 4, into.Scan0 + y * into.Stride, wide * 4);
                sheet.UnlockBits(into);
                sheet.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        // The camera goes along; each place of the picture is looked up in the picture before, where it was then. What is left of a difference is what flickers.
        private static void Steady(Stand stand, Snowy sky, float[][] asked, int wide, int high, float near, string folder, Func<float[]> depths, Action<Vector3, float> surfaces, Func<float[], Vector3[]> lit, Func<MatrixD> look, View view, Action<string> say)
        {
            CultureInfo plain = CultureInfo.InvariantCulture;
            int frames = int.Parse(Environment.GetEnvironmentVariable("WS_SNOW_FRAMES") ?? "24", plain);
            Vector3 walk = new Vector3(0.006f, 0.0155f, 0f);      // (one and a half metres a second, at ninety frames)
            string how = Environment.GetEnvironmentVariable("WS_SNOW_WALK");
            if (how != null)
            {
                float[] v = how.Split(',').Select(one => float.Parse(one, plain)).ToArray();
                walk = new Vector3(v[0], v[1], v[2]);
            }

            _walk = walk;
            float turn = float.Parse(Environment.GetEnvironmentVariable("WS_SNOW_TURN") ?? "0", plain);
            var before = new Vector3[asked.Length][];
            float[] depthBefore = null;
            Vector3D cameraBefore = Vector3D.Zero;
            MatrixD lookBefore = MatrixD.Identity;
            var mean = new double[asked.Length];
            var each = new List<string>[asked.Length];
            var spikes = new double[asked.Length, 3];
            long counted = 0;
            float bright = 0f;
            for (int n = 0; n < frames; n++)
            {
                surfaces(walk * n, turn * n);
                float[] depth = depths();
                MatrixD now = look();
                for (int a = 0; a < asked.Length; a++)
                {
                    Vector3[] seen = lit(asked[a]);
                    if (bright == 0f)
                        bright = Exposure(seen, depth, sky.Key);
                    if (folder != null && Environment.GetEnvironmentVariable("WS_SNOW_KEEP") == "1")
                        Shown(seen, depth, sky, now, view, near, bright, wide, high, Path.Combine(folder, "steady-" + stand.Name + "-" + sky.Name + "-" + a + "-" + n.ToString("00", plain) + ".png"));
                    Vector3[] had = before[a];
                    if (had != null)
                    {
                        double sum = 0.0;
                        long some = 0, s1 = 0, s2 = 0, s3 = 0;
                        object gate = new object();
                        var step = (Vector3)(view.Camera - cameraBefore);
                        Parallel.For(4, high - 4, new ParallelOptions { MaxDegreeOfParallelism = 8 }, y =>
                        {
                            double mine = 0.0;
                            long count = 0, c1 = 0, c2 = 0, c3 = 0;
                            for (int x = 4; x < wide - 4; x++)
                            {
                                int k = x + wide * y;
                                if (depth[k] <= 0f)
                                    continue;
                                float far = near / depth[k];
                                Vector3 place = (Vector3)(now.Forward + now.Right * ((2.0 * (x + 0.5) / wide - 1.0) * view.TanX) + now.Up * ((1.0 - 2.0 * (y + 0.5) / high) * view.TanY)) * far + step;
                                float ahead = Vector3.Dot(place, (Vector3)lookBefore.Forward);
                                float px = (Vector3.Dot(place, (Vector3)lookBefore.Right) / ahead / view.TanX * 0.5f + 0.5f) * wide - 0.5f, py = (0.5f - Vector3.Dot(place, (Vector3)lookBefore.Up) / ahead / view.TanY * 0.5f) * high - 0.5f;
                                int ix = (int)Math.Floor(px), iy = (int)Math.Floor(py);
                                if (ix < 1 || iy < 1 || ix >= wide - 2 || iy >= high - 2 || Math.Abs(near / Math.Max(depthBefore[ix + wide * iy], 1e-9f) - ahead) > 0.01f * ahead + 0.01f)
                                    continue;
                                // (By what is about it, not by the one pixel: a point that has moved half a pixel is no flicker. Three by three, here and there.)
                                float here = 0f, there = 0f;
                                float fx = px - ix, fy = py - iy;
                                for (int j = -1; j <= 1; j++)
                                    for (int i = -1; i <= 1; i++)
                                    {
                                        here += Level(seen[k + i + j * wide]);
                                        int q = ix + i + wide * (iy + j);
                                        there += (Level(had[q]) * (1f - fx) + Level(had[q + 1]) * fx) * (1f - fy) + (Level(had[q + wide]) * (1f - fx) + Level(had[q + wide + 1]) * fx) * fy;
                                    }

                                float change = Math.Abs(here - there) / 9f * bright;
                                mine += change;
                                count++;
                                c1 += change > 0.02f ? 1 : 0;
                                c2 += change > 0.05f ? 1 : 0;
                                c3 += change > 0.15f ? 1 : 0;
                            }

                            lock (gate)
                            {
                                sum += mine;
                                some += count;
                                s1 += c1;
                                s2 += c2;
                                s3 += c3;
                            }
                        });
                        mean[a] += sum;
                        (each[a] = each[a] ?? new List<string>()).Add((100.0 * sum / Math.Max(some, 1)).ToString("0.000", plain));
                        spikes[a, 0] += s1;
                        spikes[a, 1] += s2;
                        spikes[a, 2] += s3;
                        counted += a == 0 ? some : 0;
                    }

                    before[a] = seen;
                }

                depthBefore = depth;
                cameraBefore = view.Camera;
                lookBefore = now;
            }

            for (int a = 0; a < asked.Length; a++)
                say("  " + stand.Name + ", " + sky.Name + ", " + string.Join(":", asked[a].Select(v => v.ToString("0.##", plain))) + ": over " + (frames - 1) + " steps a place changes by " + (100.0 * mean[a] / counted).ToString("0.0000", plain)
                    + "% of white on average; by over 2% " + (1e6 * spikes[a, 0] / counted).ToString("0.0", plain) + " places in a million, over 5% " + (1e6 * spikes[a, 1] / counted).ToString("0.0", plain) + ", over 15% " + (1e6 * spikes[a, 2] / counted).ToString("0.0", plain) + "; step by step " + string.Join(" ", each[a]));
        }

        private static float Level(Vector3 v) => 0.2126f * v.X + 0.7152f * v.Y + 0.0722f * v.Z;
    }
}
