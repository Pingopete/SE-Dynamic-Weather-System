using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The check of the light from all round: the game's own lighting shader, as the plugin patches it, on the made-up place. What each pixel shows is found by following a line
    // through it on the processor and is laid into pictures as the game lays its own (depth, colour, the way it faces, gloss); then the shader lights that: as today, with the lattices, and beside it the traced truth.
    internal static partial class LightCheck
    {
        private sealed class View
        {
            public string Name;
            public Vector3D At, To;
            public double Wide = 70.0;
            public int Weather;
        }

        private static readonly string[] SkyNames = { "noon", "overcast", "lowsun", "moon" };
        private static Func<Device, Vector3D, int> ViewReady;

        private static void Draw(Device device, bool hardware, string vanilla, string folder)
        {
            string staging = Path.Combine(folder, "staging");
            Directory.CreateDirectory(folder);
            byte[] code = ShaderOverride.LightingAsPatched(vanilla, staging);
            byte[] before = null;
            string old = Environment.GetEnvironmentVariable("WS_LIGHT_STOCK");
            using (var reader = new SharpDX.D3DCompiler.ShaderReflection(code))
                _say("the game's lighting shader, patched: " + reader.Description.InstructionCount + " instructions, " + reader.Description.TempRegisterCount + " registers, "
                    + reader.Description.TextureNormalInstructions + " samplings, " + reader.Description.TextureLoadInstructions + " loads, reads " + string.Join(" ", Enumerable.Range(0, reader.Description.BoundResources).Select(k => reader.GetResourceBindingDescription(k)).Where(r => r.BindPoint >= 100 || r.BindPoint == 10).Select(r => r.Name + "@" + r.BindPoint)));
            Build();
            Vector3D eye = new Vector3D(0.0, 1.75, 0.0);
            var views = new List<View>
            {
                new View { Name = "before the hangar", At = Base.At(20, 4, 150) + eye, To = Base.At(40, 10, 60), Wide = 80 },
                new View { Name = "in the hangar, to its back", At = Base.At(40, 4, 56) + eye, To = Base.At(18, 10, 4), Wide = 80 },
                new View { Name = "in the hangar, to its mouth", At = Base.At(12, 4, 8) + eye, To = Base.At(32, 8, 60), Wide = 80 },
                new View { Name = "the room with a window", At = Base.At(90, 4, 30) + eye, To = Base.At(56, 8, 48), Wide = 85 },
                new View { Name = "under the ship", At = Ship.At(-14, 0, -6) + new Vector3D(0, 1.2, 0), To = Ship.At(16, 2, 22), Wide = 70 },
            };
            Vector3D stands = Ship.At(30, 0, 60) + new Vector3D(Ball.X, 0, Ball.Z) * 14.0;
            stands.Y = 1.75;
            views.Add(new View { Name = "back to the planet", At = stands, To = stands - new Vector3D(Ball.X, 0.16, Ball.Z) * 10.0, Wide = 85 });
            string only = Environment.GetEnvironmentVariable("WS_LIGHT_VIEW");
            foreach (int weather in (Environment.GetEnvironmentVariable("WS_LIGHT_SKY") ?? "0,1,2").Split(',').Select(int.Parse))
            {
                Light(weather);
                SendSky(device);
                foreach (View view in views)
                {
                    view.Weather = weather;
                    if (only == null || view.Name.Contains(only))
                        One(device, code, before, view, folder);
                }
            }
        }

        private static void One(Device device, byte[] code, byte[] before, View view, string folder)
        {
            const int wide = 2740, high = 1434;
            MatrixD look = MatrixD.CreateWorld(view.At, Vector3D.Normalize(view.To - view.At), new Vector3D(0, 1, 0));
            double tanX = Math.Tan(view.Wide * Math.PI / 360.0), tanY = tanX * high / wide;
            const double near = 0.05;
            var depth = new float[wide * high];
            var colour = new uint[wide * high];
            var normal = new uint[wide * high];
            var more = new uint[wide * high];
            var sunlit = new byte[wide * high];
            Parallel.For(0, high, new ParallelOptions { MaxDegreeOfParallelism = 4 }, y =>
            {
                Thread.CurrentThread.Priority = System.Threading.ThreadPriority.BelowNormal;
                for (int x = 0; x < wide; x++)
                {
                    Vector3D way = Ray(look, tanX, tanY, (x + 0.5) / wide, (y + 0.5) / high);
                    double by = 1.0, length = way.Length();
                    way /= length;
                    int k = x + wide * y;
                    if (!Nearest(view.At, way, 2000.0, out double far, out Vector3D n, out Vector3D gives, ref by))
                        continue;
                    depth[k] = (float)(near / (far / length));
                    colour[k] = Srgb(gives.X) | Srgb(gives.Y) << 8 | Srgb(gives.Z) << 16;
                    Vector3D v = new Vector3D(Vector3D.Dot(n, look.Right), Vector3D.Dot(n, look.Up), Vector3D.Dot(n, look.Backward));
                    double p = Math.Sqrt(Math.Max(v.Z, -0.999) * 8.0 + 8.0);
                    normal[k] = (uint)Math.Min(Math.Max((v.X / p + 0.5) * 1023.0 + 0.5, 0), 1023) | (uint)Math.Min(Math.Max((v.Y / p + 0.5) * 1023.0 + 0.5, 0), 1023) << 10 | 1023u << 20;
                    more[k] = 0u | 90u << 8;        // (no metal, and a dull gloss)
                    double lit = Vector3D.Dot(n, (Vector3D)Sun), sees = 1.0;
                    if (lit > 0.0 && Beam.X > 0f && !Nearest(view.At + way * far + n * 2e-3, (Vector3D)Sun, 2000.0, out _, out _, out _, ref sees))
                        sunlit[k] = (byte)(255.0 * sees);
                }
            });

            // (WS_LIGHT_SHADE: "Shade colour" and "Corner shade" as set, and how much the game's corner darkening finds open, 0 to 1, everywhere alike.)
            float[] shade = Set("WS_LIGHT_SHADE");
            DeviceContext c = device.ImmediateContext;
            var owned = new List<IDisposable>();
            try
            {
                ShaderResourceView Sent<T>(T[] from, int w, int h, Format format, int each) where T : struct
                {
                    var pin = System.Runtime.InteropServices.GCHandle.Alloc(from, System.Runtime.InteropServices.GCHandleType.Pinned);
                    var texture = new Texture2D(device, new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource },
                        new[] { new SharpDX.DataRectangle(pin.AddrOfPinnedObject(), w * each) });
                    pin.Free();
                    owned.Add(texture);
                    var seen = new ShaderResourceView(device, texture);
                    owned.Add(seen);
                    return seen;
                }

                var pictures = new Dictionary<int, ShaderResourceView>
                {
                    [0] = Sent(depth, wide, high, Format.R32_Float, 4), [1] = Sent(colour, wide, high, Format.R8G8B8A8_UNorm_SRgb, 4), [2] = Sent(normal, wide, high, Format.R10G10B10A2_UNorm, 4),
                    [3] = Sent(more, wide, high, Format.R8G8B8A8_UNorm, 4), [4] = Sent(new ushort[wide * high], wide, high, Format.R8G8_UInt, 2), [12] = Sent(new byte[] { (byte)(shade.Length > 2 ? 255f * shade[2] : 255f) }, 1, 1, Format.R8_UNorm, 1),
                    [19] = Sent(sunlit, wide, high, Format.R8_UNorm, 1), [15] = Sent(Lut(), 64, 64, Format.R32G32_Float, 8),
                    [ShaderOverride.SkyLightSlot] = Sent(SkyCells(), 8, 7, Format.R32G32B32A32_Float, 16), [ShaderOverride.SkySeenSlot] = Weather == 3 ? null : _skyView,
                };

                // (All else in it nought, which is what the shader has with nothing there.)
                var numbers = new Vector4[System.Runtime.InteropServices.Marshal.SizeOf(Sky.SurfaceLightKind) / 16];
                int hue = (int)System.Runtime.InteropServices.Marshal.OffsetOf(Sky.SurfaceLightKind, "FlashHue0") / 16;
                numbers[hue].W = shade.Length > 0 ? shade[0] - 1f : 0f;
                numbers[hue + 1].W = shade.Length > 1 ? shade[1] - 1f : 0f;
                Buffer dials = shade.Length == 0 ? null : Buffer.Create(device, numbers, new BufferDescription(numbers.Length * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                if (dials != null)
                    owned.Add(dials);
                Buffer frame = Buffer.Create(device, Frame(look, tanX, tanY, near, wide, high), new BufferDescription(2048, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                owned.Add(frame);
                VertexShader whole;
                using (ShaderBin.Built built = ShaderBin.Compile("struct V { float4 p : SV_Position; float2 uv : TEXCOORD0; }; V main(uint i : SV_VertexID) { V v; v.uv = float2((i << 1) & 2, i & 2); v.p = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1); return v; }", "main", "vs_5_0"))
                    whole = new VertexShader(device, built.Bytecode);
                owned.Add(whole);
                var pixel = new PixelShader(device, code);
                owned.Add(pixel);
                // (WS_LIGHT_WAS_CODE: the same shader as an earlier build had it compiled. It draws the same picture of the same lattices, and the two are held against each other pixel by pixel.)
                string wasCode = Environment.GetEnvironmentVariable("WS_LIGHT_WAS_CODE");
                PixelShader was = string.IsNullOrEmpty(wasCode) ? null : new PixelShader(device, File.ReadAllBytes(wasCode)), draws = pixel;
                if (was != null)
                    owned.Add(was);
                int times = int.Parse(Environment.GetEnvironmentVariable("WS_LIGHT_TIMES") ?? "30");
                var smooth = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue });
                owned.Add(smooth);
                var target = new Texture2D(device, new Texture2DDescription { Width = wide, Height = high, ArraySize = 1, MipLevels = 1, Format = Format.R11G11B10_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource });
                owned.Add(target);
                var into = new RenderTargetView(device, target);
                owned.Add(into);

                // (ViewReady: the check of every cube, LightCheck.Cubes.cs, brings the lattices into a state of its own before the picture is drawn.)
                int frames;
                if (ViewReady != null)
                    frames = ViewReady(device, view.At);
                else
                {
                    LightLattice.Release();
                    frames = Settle(device, view.At);
                }

                // (With a state of the check's own the lattices are run once more and then left as they stand: both shaders must draw from the very same lattices, and
                // in such a state points may still be asking, so that a frame more is another light.)
                bool ran = false;
                double Shade(bool lattice, int times)
                {
                    LightLattice.Told told = Tell(view.At);
                    if (lattice && (ViewReady == null || !ran))
                    {
                        LightLattice.Run(device, told);
                        ran = true;
                    }
                    else if (lattice)
                        device.ImmediateContext.Flush();
                    else
                        LightLattice.Hold();
                    return Timed(device, times, () =>
                    {
                        c.Rasterizer.SetViewport(0, 0, wide, high);
                        c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        c.VertexShader.Set(whole);
                        c.PixelShader.Set(draws);
                        c.PixelShader.SetConstantBuffer(0, frame);
                        for (int s = 0; s < 4; s++)
                            c.PixelShader.SetSampler(s, smooth);
                        foreach (KeyValuePair<int, ShaderResourceView> one in pictures)
                            c.PixelShader.SetShaderResource(one.Key, one.Value);
                        LightLattice.Bind(c.PixelShader);
                        if (dials != null)
                            c.PixelShader.SetConstantBuffer(Sky.SurfaceLightSlot, dials);
                        c.OutputMerger.SetRenderTargets(into);
                        c.Draw(3, 0);
                    }, () => c.ClearState());
                }

                Shade(true, 3);
                double with = Shade(true, times);
                Vector3[] ours = Read(device, target, wide, high);
                if (was != null)
                {
                    draws = was;
                    Shade(true, 3);
                    double then = Shade(true, times);
                    Vector3[] theirs = Read(device, target, wide, high);
                    draws = pixel;
                    int differ = 0, lit = 0;
                    double most = 0.0;
                    for (int k = 0; k < ours.Length; k++)
                    {
                        lit += depth[k] > 0f ? 1 : 0;
                        if (ours[k] == theirs[k])
                            continue;
                        differ++;
                        most = Math.Max(most, (ours[k] - theirs[k]).AbsMax() / Math.Max(theirs[k].AbsMax(), 1e-9f));
                    }

                    _say("   " + SkyNames[view.Weather] + ", " + view.Name + ": against the shader as it was, " + (differ == 0 ? "every one of the " + ours.Length + " pixels the same to the last bit of the lit picture (" + lit + " of them lit)" : differ + " PIXELS DIFFER of " + ours.Length + ", by up to " + F(most, "0.0e+0") + " of the value")
                        + "; the lighting step on the processor " + F(then, "0.000") + " ms as it was, " + F(with, "0.000") + " ms now (" + F(100.0 * (1.0 - with / then), "0.0") + "% less)");
                    if (differ != 0)
                        _failed = true;
                }

                double without = Shade(false, times);
                Vector3[] today = Read(device, target, wide, high);
                LightLattice.Told all = Tell(view.At);
                double still = Timed(device, 20, () => LightLattice.Run(device, all), null);
                _say("   " + SkyNames[view.Weather] + ", " + view.Name + ": the lighting step " + F(without, "0.000") + " ms as today, " + F(with, "0.000") + " ms with the lattices (" + wide + " x " + high + "); kept up each frame with nothing to ask " + F(still, "0.000") + " ms (" + frames + " frames to settle)");
                Sheet(view, look, tanX, tanY, today, ours, wide, high, folder);
            }
            finally
            {
                c.ClearState();
                for (int k = owned.Count - 1; k >= 0; k--)
                    owned[k].Dispose();
            }
        }

        private static Vector3D Ray(in MatrixD look, double tanX, double tanY, double u, double v) => look.Forward + look.Right * ((2.0 * u - 1.0) * tanX) + look.Up * ((1.0 - 2.0 * v) * tanY);

        private static uint Srgb(double v) => (uint)(255.0 * (v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055) + 0.5);

        // The middle of what the card took for the work, in milliseconds. `after`: not counted.
        internal static double Timed(Device device, int times, Action work, Action after)
        {
            DeviceContext c = device.ImmediateContext;
            var took = new List<double>();
            using (var begin = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var end = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var rate = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
                for (int n = 0; n < times; n++)
                {
                    c.Begin(rate);
                    c.End(begin);
                    work();
                    c.End(end);
                    c.End(rate);
                    after?.Invoke();
                    QueryDataTimestampDisjoint at;
                    while (!c.GetData(rate, out at))
                        Thread.Sleep(0);
                    c.GetData(begin, out long a);
                    c.GetData(end, out long b);
                    if (!at.Disjoint)
                        took.Add((b - a) * 1000.0 / at.Frequency);
                }

            took.Sort();
            return took.Count == 0 ? -1.0 : took[took.Count / 2];
        }

        // The game's numbers for a frame (Frame.hlsli), those of them this shader goes by.
        private static float[] Frame(in MatrixD look, double tanX, double tanY, double near, int wide, int high)
        {
            var f = new float[512];
            void Lay(int at, MatrixD m)
            {
                // (Rows times matrix, and laid down in columns, as the game does.)
                for (int r = 0; r < 4; r++)
                    for (int k = 0; k < 4; k++)
                        f[at + k * 4 + r] = (float)m[r, k];
            }

            MatrixD turn = look;
            turn.Translation = Vector3D.Zero;
            MatrixD projection = MatrixD.Zero;
            projection.M11 = 1.0 / tanX;
            projection.M22 = 1.0 / tanY;
            projection.M34 = -1.0;
            projection.M43 = near;
            Lay(0, MatrixD.Transpose(turn));
            Lay(16, projection);
            Lay(32, projection);
            Lay(48, MatrixD.Transpose(turn) * projection);
            Lay(64, turn);
            Lay(112, MatrixD.Identity);
            f[142] = wide;                                      // Screen.resolution
            f[143] = high;
            const int light = 156;
            for (int k = 0; k < 3; k++)
            {
                f[light + k] = Beam.GetDim(k) / 3.14159265f;       // the sun's colour, so that a white surface square to it shows Beam over pi
                f[light + 4 + k] = -Sun.GetDim(k);
            }

            f[light + 3] = 3.14159265f;                             // directionalLightDiffuseFactor
            f[light + 7] = 1f;                                      // aoDirLight
            f[light + 8] = 1f;                                      // directionalLightGlossFactor
            f[light + 9] = f[light + 10] = 1f;                      // ambientDiffuseFactor, ambientSpecularFactor
            f[light + 21] = 1.5f;                                   // aoIndirectLight
            f[light + 29] = 500f;                                   // AmbientFarDistance
            return f;
        }

        // A stand-in for the game's table of how much a surface mirrors, by its gloss and the angle it is seen at (after Lazarov's fit, Karis 2014).
        private static float[] Lut()
        {
            var lut = new float[64 * 64 * 2];
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                {
                    double rough = 1.0 - (x + 0.5) / 64.0, nv = (y + 0.5) / 64.0, a = Math.Min((1.0 - rough) * (1.0 - rough), Math.Pow(2.0, -9.28 * nv)) * (1.0 - rough) + (0.0425 - 0.0275 * rough);
                    lut[2 * (x + 64 * y)] = (float)(-1.04 * a + 1.04 - 0.572 * rough);
                    lut[2 * (x + 64 * y) + 1] = (float)Math.Max(1.04 * a + 0.022 * rough - 0.04, 0.0);
                }

            return lut;
        }

        // The small picture the plugin hands the game's lighting as it does today (Sky.cs): the light on a surface facing each way, times "Sky light on the world".
        private static Vector4[] SkyCells()
        {
            const float used = 0.0198f;
            var cells = new Vector4[8 * 7];
            if (Weather == 3)
                return cells;       // (no air: none of our sky)
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 8; x++)
                {
                    Vector3D n = ProbeWay((x + 0.5) / 8.0, (y + 0.5) / 4.0), sum = Vector3D.Zero;
                    Vector3D level = Truth(new Vector3D(-900.0, 0.0, 900.0), new Vector3D(0, 1, 0), 400) + (Vector3D)Beam * Math.Max(Sun.Y, 0f) / Math.PI, ground = level * (Vector3D)GroundGives;
                    double all = 0.0;
                    for (int k = 0; k < 4096; k++)
                    {
                        double up = 1.0 - 2.0 * (k + 0.5) / 4096.0, a = k * 2.39996323, r = Math.Sqrt(1.0 - up * up);
                        var d = new Vector3D(Math.Cos(a) * r, up, Math.Sin(a) * r);
                        double w = Math.Max(Vector3D.Dot(d, n), 0.0);
                        sum += (d.Y > 0.0 ? SkyFrom(d) : ground) * w;
                        all += w;
                    }

                    sum *= used / all;
                    cells[x + 8 * y] = new Vector4((Vector3)sum, 1f);
                }

            cells[1 + 8 * 4] = new Vector4(Sun, used);
            cells[2 + 8 * 4] = new Vector4(22f, 1f, 2.5f, 0f);
            cells[3 + 8 * 4] = new Vector4(0f, 1f, 0f, 0f);
            return cells;
        }

        private static Vector3[] Read(Device device, Texture2D from, int wide, int high)
        {
            DeviceContext c = device.ImmediateContext;
            Texture2DDescription d = from.Description;
            d.Usage = ResourceUsage.Staging;
            d.BindFlags = BindFlags.None;
            d.CpuAccessFlags = CpuAccessFlags.Read;
            var got = new Vector3[wide * high];
            using (var back = new Texture2D(device, d))
            {
                c.CopyResource(from, back);
                SharpDX.DataBox box = c.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                unsafe
                {
                    for (int y = 0; y < high; y++)
                    {
                        uint* row = (uint*)((byte*)box.DataPointer + y * box.RowPitch);
                        for (int x = 0; x < wide; x++)
                            got[x + wide * y] = new Vector3(Small(row[x] & 2047, 6), Small(row[x] >> 11 & 2047, 6), Small(row[x] >> 22, 5));
                    }
                }

                c.UnmapSubresource(back, 0);
            }

            return got;
        }

        private static float Small(uint v, int bits)
        {
            int e = (int)(v >> bits);
            float m = (v & (1u << bits) - 1) / (float)(1 << bits);
            return e == 0 ? m * 6.1035e-5f : e == 31 ? float.NaN : (1f + m) * (float)Math.Pow(2.0, e - 15);
        }

        // ---- the sheet: as today, with the lattices, and as it truly would be ---------------------------------------------

        private static void Sheet(View view, MatrixD look, double tanX, double tanY, Vector3[] today, Vector3[] ours, int wide, int high, string folder)
        {
            // (WS_LIGHT_ALONE: no sheet, but our picture's own light, three floats a pixel at half the size each way, with those words on the end of its name: for setting several beside each other.)
            string alone = Environment.GetEnvironmentVariable("WS_LIGHT_ALONE");
            if (alone != null)
            {
                using (var file = new BinaryWriter(File.Create(Path.Combine(folder, "light-" + SkyNames[view.Weather] + "-" + view.Name.Replace(",", "").Replace(" ", "-") + alone + ".raw"))))
                    for (int y = 0; y + 1 < high; y += 2)
                        for (int x = 0; x + 1 < wide; x += 2)
                        {
                            Vector3 one = Vector3.Zero;
                            double seen = 1.0;
                            for (int k = 0; k < 4; k++)
                            {
                                int from = x + (k & 1) + wide * (y + (k >> 1));
                                bool sky = ours[from] == Vector3.Zero;
                                Vector3D way = sky ? Vector3D.Normalize(Ray(look, tanX, tanY, (x + 0.5) / wide, (y + 0.5) / high)) : Vector3D.Zero;
                                one += (sky && way.Y > 0.0 && !Nearest(view.At, way, 2000.0, out _, out _, out _, ref seen) ? (Vector3)SkyFrom(way) : ours[from]) * 0.25f;
                            }

                            file.Write(one.X);
                            file.Write(one.Y);
                            file.Write(one.Z);
                        }

                return;
            }

            int paths = int.Parse(Environment.GetEnvironmentVariable("WS_LIGHT_TRUTH") ?? "60");
            const int w = 685, h = 358;
            var lines = new Vector3[3 * w * h];
            Parallel.For(0, h, new ParallelOptions { MaxDegreeOfParallelism = 4 }, y =>
            {
                Thread.CurrentThread.Priority = System.Threading.ThreadPriority.BelowNormal;
                for (int x = 0; x < w; x++)
                {
                    Vector3 a = Vector3.Zero, b = Vector3.Zero;
                    for (int j = 0; j < 4; j++)
                        for (int i = 0; i < 4; i++)
                        {
                            int k = Math.Min(x * 4 + i, wide - 1) + wide * Math.Min(y * 4 + j, high - 1);
                            a += today[k] / 16f;
                            b += ours[k] / 16f;
                        }

                    Vector3D way = Vector3D.Normalize(Ray(look, tanX, tanY, (x + 0.5) / w, (y + 0.5) / h)), t = Vector3D.Zero;
                    double by = 1.0;
                    if (paths > 0 && Nearest(view.At, way, 2000.0, out double far, out Vector3D n, out Vector3D gives, ref by))
                    {
                        Vector3D at = view.At + way * far;
                        t = Truth(at, n, paths);
                        double lit = Vector3D.Dot(n, (Vector3D)Sun), sees = 1.0;
                        if (lit > 0.0 && Beam.X > 0f && !Nearest(at + n * 2e-3, (Vector3D)Sun, 2000.0, out _, out _, out _, ref sees))
                            t += (Vector3D)Beam * (lit * sees / Math.PI);
                        t *= gives;
                    }
                    else
                        a = b = (Vector3)(t = way.Y > 0.0 ? SkyFrom(way) : Vector3D.Zero);

                    lines[x + w * y] = a;
                    lines[x + w * (y + h)] = b;
                    lines[x + w * (y + 2 * h)] = (Vector3)t;
                }
            });

            // As the eye (and the game's) takes to a place: so bright that what is seen of it on the whole lies in the middle. The same for all three.
            double log = 0.0;
            for (int k = w * h; k < 2 * w * h; k++)
                log += Math.Log(Math.Max(Lum((Vector3D)lines[k]), 1e-4));
            double shown = 0.18 / Math.Exp(log / (w * h));
            string name = "light-" + SkyNames[view.Weather] + "-" + view.Name.Replace(",", "").Replace(" ", "-");
            using (var file = new BinaryWriter(File.Create(Path.Combine(folder, name + ".ppm"))))
            {
                file.Write(System.Text.Encoding.ASCII.GetBytes("P6\n" + w + " " + 3 * h + "\n255\n"));
                foreach (Vector3 l in lines)
                    for (int k = 0; k < 3; k++)
                    {
                        double v = Math.Max(l.GetDim(k) * shown, 0.0);
                        v = v * (2.51 * v + 0.03) / (v * (2.43 * v + 0.59) + 0.14);
                        file.Write((byte)Srgb(Math.Min(Math.Max(double.IsNaN(v) ? 1.0 : v, 0.0), 1.0)));
                    }
            }
        }
    }
}
