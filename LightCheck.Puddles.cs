using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The check of what puddles mirror (Mirror.cs) and of the rings of rain in them (Ripples.cs). A made-up deck (tools\puddle-check.hlsl, given by $env:WS_PUDDLE_SHADER) is laid into pictures as
    // the game lays its own and lit by the plugin's own lighting shader (LightFew.LightingText, 1), which mirrors the finished picture of a frame or more before: the whole way of the game,
    // but for the place itself. "mirror": the head turns, one walks, a ship goes by, and each frame is held against the same frame with a mirror that is not late at all. "puddles": pictures
    // of the looks. "puddlecost": what it all costs.
    internal static partial class LightCheck
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Place
        {
            public Vector4 Eye, Right, Up, Back, Size, Rings, Sun, Roof;
        }

        private sealed class Deck : IDisposable
        {
            private readonly Device _on;
            private readonly DeviceContext _c;
            private readonly List<IDisposable> _owned = new List<IDisposable>();
            private readonly Buffer _place;
            private readonly VertexShader _whole;
            private readonly PixelShader _lays, _over, _probe, _rings, _light, _lightWas;
            private readonly Texture2D _final, _shown, _lit;
            private readonly RenderTargetView[] _laid = new RenderTargetView[5];
            private readonly ShaderResourceView[] _laidSeen = new ShaderResourceView[5];
            private readonly RenderTargetView _litTo, _finalTo, _skyTo, _onlyTo;
            private readonly ShaderResourceView _litSeen, _shownSeen, _skySeen, _still, _open, _lut, _noStencil;
            private readonly SamplerState _smooth;
            private ShaderResourceView _cells;
            private Buffer _frame;
            private DeviceContext _list;
            public readonly int Wide, High;
            public bool Night, Was;
            public bool HasWas => _lightWas != null;
            public Vector4 Rings, Roof;
            public Vector4 Ship;                    // x: how far along it is; y: 1 it is there

            private T Own<T>(T one) where T : IDisposable
            {
                _owned.Add(one);
                return one;
            }

            public Deck(Device device, string vanilla, int wide, int high)
            {
                _on = device;
                _c = device.ImmediateContext;
                RingMirror.Test = Environment.GetEnvironmentVariable("WS_RING_SMALL") == "0" ? 0 : 1;       // (0: far puddles read the big picture, as when there is no small one)
                Wide = wide;
                High = high;
                string text = ShaderText.Whole(File.ReadAllText(Environment.GetEnvironmentVariable("WS_PUDDLE_SHADER")).Replace("\r\n", "\n"));
                byte[] Built(string entry, string profile)
                {
                    using (CompilationResult made = ShaderBytecode.Compile(text, entry, profile, ShaderFlags.OptimizationLevel3))
                        return made.Bytecode?.Data ?? throw new InvalidOperationException(entry + ": " + made.Message);
                }

                PixelShader Lighting()
                {
                    using (ShaderBin.Built built = ShaderBin.Compile(LightFew.LightingText(vanilla, 1), "__pixel_shader", "ps_5_0"))
                        return Own(new PixelShader(device, built.Bytecode));
                }

                _whole = Own(new VertexShader(device, Built("VSWhole", "vs_5_0")));
                _lays = Own(new PixelShader(device, Built("PSPlace", "ps_5_0")));
                _over = Own(new PixelShader(device, Built("PSOver", "ps_5_0")));
                _probe = Own(new PixelShader(device, Built("PSProbe", "ps_5_0")));
                _rings = Own(new PixelShader(device, Built("PSRings", "ps_5_0")));
                _light = Lighting();
                // (WS_MIRROR_WAS: Shaders\SurfaceSky.hlsli of an earlier build. The lighting shader with that text in it in place of ours, for what it costs and draws.)
                string was = Environment.GetEnvironmentVariable("WS_MIRROR_WAS");
                if (!string.IsNullOrEmpty(was))
                {
                    var kept = (Dictionary<string, string>)typeof(ShaderText).GetField("Read", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
                    string key = kept.Keys.Single(k => k.EndsWith("\nSurfaceSky.hlsli", StringComparison.Ordinal)), now = kept[key];
                    kept[key] = key.Substring(0, key.Length - "\nSurfaceSky.hlsli".Length) + "\n" + ShaderText.Whole(File.ReadAllText(was).Replace("\r\n", "\n"));
                    try { _lightWas = Lighting(); }
                    finally { kept[key] = now; }
                }

                Format[] kinds = { Format.R32_Float, Format.R8G8B8A8_UNorm_SRgb, Format.R10G10B10A2_UNorm, Format.R8G8B8A8_UNorm, Format.R8_UNorm };
                for (int n = 0; n < 5; n++)
                {
                    Texture2D picture = Room(wide, high, kinds[n]);
                    _laid[n] = Own(new RenderTargetView(device, picture));
                    _laidSeen[n] = Own(new ShaderResourceView(device, picture));
                }

                _lit = Room(wide, high, Format.R11G11B10_Float);
                _litTo = Own(new RenderTargetView(device, _lit));
                _litSeen = Own(new ShaderResourceView(device, _lit));
                _final = Room(wide, high, Format.R11G11B10_Float);
                _finalTo = Own(new RenderTargetView(device, _final));
                _shown = Room(wide, high, Format.R11G11B10_Float);
                _shownSeen = Own(new ShaderResourceView(device, _shown));
                Texture2D sky = Room(128, 64, Format.R16G16B16A16_Float), only = Room(wide, high, Format.R10G10B10A2_UNorm);
                _skyTo = Own(new RenderTargetView(device, sky));
                _skySeen = Own(new ShaderResourceView(device, sky));
                _onlyTo = Own(new RenderTargetView(device, only));
                _still = null;
                _open = Filled(new byte[] { 255 }, 1, 1, Format.R8_UNorm, 1);
                _lut = Filled(Lut(), 64, 64, Format.R32G32_Float, 8);
                _noStencil = Filled(new ushort[1], 1, 1, Format.R8G8_UInt, 2);
                _smooth = Own(new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue }));
                _place = Own(new Buffer(device, new BufferDescription(Marshal.SizeOf(typeof(Place)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
            }

            private Texture2D Room(int w, int h, Format format) => Own(new Texture2D(_on, new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget }));

            private ShaderResourceView Filled<T>(T[] from, int w, int h, Format format, int each) where T : struct
            {
                var texture = Own(new Texture2D(_on, new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }));
                _c.UpdateSubresource(from, texture, 0, w * each);
                return Own(new ShaderResourceView(_on, texture));
            }

            // The light of the sky by the way a surface faces, as the plugin hands it over (Sky.PSGather), of this place's own sky.
            public void Hour(bool night)
            {
                Night = night;
                Sun = night ? Vector3.Normalize(new Vector3(-0.45f, 0.42f, -0.8f)) : Vector3.Normalize(new Vector3(-0.75f, 0.62f, -0.35f));
                Beam = night ? new Vector3(0.010f, 0.011f, 0.015f) : new Vector3(1.9f, 1.7f, 1.4f);
                const float used = 0.0198f;
                var cells = new Vector4[8 * 7];
                Vector3 over = night ? new Vector3(0.0050f, 0.0062f, 0.0098f) : new Vector3(0.80f, 0.88f, 1.02f), under = night ? new Vector3(0.0008f, 0.0009f, 0.001f) : new Vector3(0.13f, 0.12f, 0.08f);
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 8; x++)
                        cells[x + 8 * y] = new Vector4(Vector3.Lerp(under, over, 0.5f + 0.5f * (float)Math.Sin((0.5 - (y + 0.5) / 4.0) * Math.PI)), 1f);
                cells[1 + 8 * 4] = new Vector4(Sun, used);
                cells[2 + 8 * 4] = new Vector4(WeatherState.SkyMirror, WeatherState.SkyMirrorSharp, WeatherState.SkyMirrorDull, 0f);
                cells[3 + 8 * 4] = new Vector4(0f, 1f, 0f, 0f);
                _cells = Filled(cells, 8, 7, Format.R32G32B32A32_Float, 16);
            }

            private MatrixD _look;
            private double _tanX, _tanY;

            public void Look(Vector3D eye, double turned, double down, double wideAngle = 80.0, double rolled = 0.0)
            {
                Vector3D ahead = Vector3D.TransformNormal(new Vector3D(0.0, -Math.Sin(down), -Math.Cos(down)), MatrixD.CreateRotationY(turned));
                _look = MatrixD.CreateRotationZ(rolled) * MatrixD.CreateWorld(eye, ahead, new Vector3D(0, 1, 0));
                _tanX = Math.Tan(wideAngle * Math.PI / 360.0);
                _tanY = _tanX * High / Wide;
                const double near = 0.05;
                var place = new Place
                {
                    Eye = new Vector4((Vector3)eye, Night ? 1f : 0f), Right = new Vector4((Vector3)_look.Right, (float)_tanX), Up = new Vector4((Vector3)_look.Up, (float)_tanY), Back = new Vector4((Vector3)_look.Backward, (float)near),
                    Size = new Vector4(Wide, High, Ship.X, Ship.Y), Rings = Rings, Sun = new Vector4(Sun, Beam.X), Roof = Roof,
                };
                _c.UpdateSubresource(ref place, _place);
                _frame?.Dispose();
                _frame = Buffer.Create(_on, LightCheck.Frame(_look, _tanX, _tanY, near, Wide, High), new BufferDescription(2048, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            }

            private void Whole(PixelShader with, int wide, int high, params RenderTargetView[] into)
            {
                _c.ClearState();
                _c.Rasterizer.SetViewport(0, 0, wide, high);
                _c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                _c.VertexShader.Set(_whole);
                _c.PixelShader.Set(with);
                _c.PixelShader.SetConstantBuffer(0, _place);
                for (int s = 0; s < 4; s++)
                    _c.PixelShader.SetSampler(s, _smooth);
                _c.OutputMerger.SetTargets(into);
            }

            public void Lay()
            {
                Whole(_probe, 128, 64, _skyTo);
                _c.Draw(3, 0);
                Whole(_lays, Wide, High, _laid);
                _c.Draw(3, 0);
            }

            public void LightUp()
            {
                Whole(Was && _lightWas != null ? _lightWas : _light, Wide, High, _litTo);
                _c.PixelShader.SetConstantBuffer(0, _frame);
                for (int n = 0; n < 4; n++)
                    _c.PixelShader.SetShaderResource(n, _laidSeen[n]);
                _c.PixelShader.SetShaderResource(4, _noStencil);
                _c.PixelShader.SetShaderResource(12, _open);
                _c.PixelShader.SetShaderResource(15, _lut);
                _c.PixelShader.SetShaderResource(19, _laidSeen[4]);
                _c.PixelShader.SetShaderResource(ShaderOverride.SkyLightSlot, _cells);
                _c.PixelShader.SetShaderResource(ShaderOverride.SkySeenSlot, _skySeen);
                _c.PixelShader.SetShaderResource(ShaderOverride.SkyShownSlot, _shownSeen);
                Mirror.Bind(_on, _c, _shownSeen, High);
                _c.Draw(3, 0);
            }

            public void Over()
            {
                Whole(_over, Wide, High, _finalTo);
                for (int n = 0; n < 4; n++)
                    _c.PixelShader.SetShaderResource(n, _laidSeen[n]);
                _c.PixelShader.SetShaderResource(4, _litSeen);
                _c.Draw(3, 0);
            }

            public void OnlyRings()
            {
                Whole(_rings, Wide, High, _onlyTo);
                _c.PixelShader.SetShaderResource(5, _laidSeen[3]);
                _c.Draw(3, 0);
            }

            /// <summary>The finished picture is copied, as Sky.cs does it at the end of its drawing, with the camera it was drawn by.</summary>
            public void Take()
            {
                _c.ClearState();
                Copy();
                MatrixD turn = _look, projection = MatrixD.Zero;
                turn.Translation = Vector3D.Zero;
                projection.M11 = 1.0 / _tanX;
                projection.M22 = 1.0 / _tanY;
                projection.M34 = -1.0;
                projection.M43 = 0.05;
                Mirror.Took((Matrix)MatrixD.Transpose(turn), (Matrix)projection);
                Small();
            }

            // (Written down on a context of its own first, as the game's drawing is (Sky.cs), and then carried out: what the card refuses there it refuses here.)
            public void Small()
            {
                if (_list == null)
                    _list = Own(new DeviceContext(_on));
                RingMirror.Take(_on, _list, _shownSeen, _laidSeen[3], Wide, High);
                using (CommandList commands = _list.FinishCommandList(false))
                    _c.ExecuteCommandList(commands, true);
            }
            public void Seek() => RingMirror.Look(_c, _laidSeen[3], Wide, High);

            public void Copy() => _c.CopyResource(_final, _shown);

            public void All()
            {
                Lay();
                LightUp();
                Over();
            }

            /// <summary>The frame as it would be with a mirror that is not late: drawn, taken, and drawn again with itself to look in.</summary>
            public void Settled(int times = 3)
            {
                Lay();
                for (int n = 0; n < times; n++)
                {
                    LightUp();
                    Over();
                    Take();
                }
            }

            public Vector3[] Finished() { _c.ClearState(); return Read(_on, _final, Wide, High); }

            // Which pixels are of standing water.
            public bool[] Pool()
            {
                _c.ClearState();
                var got = new bool[Wide * High];
                using (Texture2D from = _laidSeen[3].ResourceAs<Texture2D>())
                {
                    Texture2DDescription d = from.Description;
                    d.Usage = ResourceUsage.Staging;
                    d.BindFlags = BindFlags.None;
                    d.CpuAccessFlags = CpuAccessFlags.Read;
                    using (var back = new Texture2D(_on, d))
                    {
                        _c.CopyResource(from, back);
                        SharpDX.DataBox box = _c.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        unsafe
                        {
                            for (int y = 0; y < High; y++)
                                for (int x = 0; x < Wide; x++)
                                    got[x + Wide * y] = ((byte*)box.DataPointer)[y * box.RowPitch + x * 4 + 1] >= 242;
                        }
                        _c.UnmapSubresource(back, 0);
                    }
                }
                return got;
            }

            public void Dispose()
            {
                _c.ClearState();
                _frame?.Dispose();
                for (int k = _owned.Count - 1; k >= 0; k--)
                    _owned[k].Dispose();
                Mirror.Release();
                RingMirror.Release();
                RingMirror.Test = -1;
            }
        }

        // How bright a picture is to be shown, from what it holds.
        private static double Shown(Vector3[] picture)
        {
            double log = 0.0;
            int many = 0;
            for (int k = 0; k < picture.Length; k += 37, many++)
                log += Math.Log(Math.Max(Lum((Vector3D)picture[k]), 1e-4));
            return Math.Exp(log / many);
        }

        private static byte[] Toned(Vector3[] picture, double by)
        {
            var into = new byte[picture.Length * 3];
            System.Threading.Tasks.Parallel.For(0, picture.Length / 4096 + 1, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, part =>
            {
                for (int k = part * 4096; k < Math.Min((part + 1) * 4096, picture.Length); k++)
                {
                    into[k * 3] = (byte)(Tone(picture[k].X * by) + 0.5);
                    into[k * 3 + 1] = (byte)(Tone(picture[k].Y * by) + 0.5);
                    into[k * 3 + 2] = (byte)(Tone(picture[k].Z * by) + 0.5);
                }
            });
            return into;
        }

        // `less`: so many pixels each way become one.
        private static void Write(string path, byte[] toned, int wide, int high, int less = 1)
        {
            int w = wide / less, h = high / less;
            byte[] small = toned;
            if (less > 1)
            {
                small = new byte[w * h * 3];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        for (int k = 0; k < 3; k++)
                        {
                            int sum = 0;
                            for (int j = 0; j < less; j++)
                                for (int i = 0; i < less; i++)
                                    sum += toned[((y * less + j) * wide + x * less + i) * 3 + k];
                            small[(y * w + x) * 3 + k] = (byte)(sum / (less * less));
                        }
            }

            using (var file = new BinaryWriter(File.Create(path)))
            {
                file.Write(System.Text.Encoding.ASCII.GetBytes("P6\n" + w + " " + h + "\n255\n"));
                file.Write(small);
            }
        }

        // $env:WS_PUDDLE_SETTINGS: a copy of a settings.txt; what it says of how water mirrors is taken from there (sharp or soft, bright or dim), the rest is left as built in.
        private static void WithSettings()
        {
            string file = Environment.GetEnvironmentVariable("WS_PUDDLE_SETTINGS");
            if (string.IsNullOrEmpty(file))
                return;
            float Of(string name, float otherwise)
            {
                string line = File.ReadAllLines(file).LastOrDefault(l => l.StartsWith(name + "=", StringComparison.Ordinal));
                return line == null ? otherwise : float.Parse(line.Substring(name.Length + 1), System.Globalization.CultureInfo.InvariantCulture);
            }

            WeatherState.SkyMirror = Of("skyMirror", WeatherState.SkyMirror);
            WeatherState.SkyMirrorSharp = Of("skyMirrorSharp", WeatherState.SkyMirrorSharp);
            WeatherState.SkyMirrorDull = Of("skyMirrorDull", WeatherState.SkyMirrorDull);
            _say("   (as in that settings file: Puddle reflection " + F(WeatherState.SkyMirror) + ", Puddle sharpness " + F(WeatherState.SkyMirrorSharp) + ", Wet reflection " + F(WeatherState.SkyMirrorDull) + ")");
        }

        // By how many pixels what stands in the water lies beside where it should, along the picture's width: the shift at which the two agree best.
        private static int Beside(byte[] got, byte[] right, bool[] pool, int wide, int from, int to, int most, bool down = false)
        {
            int best = 0;
            double least = double.MaxValue;
            for (int step = 0; step <= 2 * most; step++)
            {
                int by = (step + 1) / 2 * (step % 2 == 0 ? 1 : -1);
                double sum = 0.0;
                int many = 0;
                for (int y = down ? from + most : from; y < (down ? to - most : to); y += 3)
                    for (int x = most + 2; x < wide - most - 2; x += 5)
                    {
                        int a = x + wide * y, b = a + (down ? by * wide : by);
                        if (!pool[a] || !pool[b])
                            continue;
                        sum += Math.Abs(got[b * 3 + 1] - right[a * 3 + 1]);
                        many++;
                    }

                if (many > 500 && sum / many < least)
                {
                    least = sum / many;
                    best = by;
                }
            }

            return best;
        }

        // The head turns and stops, one walks past, the camera swings round somebody, a ship goes by: with the mirror as it was, and as it is, for a picture taken every frame, every second one, and ever more seldom.
        private static void Mirrors(Device device, bool hardware, string vanilla, string folder)
        {
            WithSettings();
            Directory.CreateDirectory(folder);
            int wide = hardware ? 3840 : 1280, high = hardware ? 2160 : 720;
            _say("== what puddles mirror while the camera goes (" + wide + " x " + high + ", 60 frames a second)");
            using (var deck = new Deck(device, vanilla, wide, high))
            {
                deck.Hour(false);
                deck.Roof = new Vector4(0f, 0f, 0f, 1f);
                Ripples.TestRain = 0f;
                // (Only the rows in which the water mirrors what stands in the picture: from the level of the eye down to where the way it mirrors leaves the picture over its upper edge.)
                const double down = 0.12;
                double tall = Math.Tan(40.0 * Math.PI / 180.0) * high / wide;
                int Row(double under) => (int)(high * 0.5 * (1.0 + Math.Tan(under - down) / tall));
                int from = Row(0.03), to = Row(Math.Atan(tall) - down - 0.05);
                float rains = float.Parse(Environment.GetEnvironmentVariable("WS_PUDDLE_RAIN") ?? "0", System.Globalization.CultureInfo.InvariantCulture);       // (the rings of rain while the camera goes, their clock held)
                if (rains > 0f)
                {
                    WeatherState.PuddleRipples = 1f;
                    Ripples.TestRain = rains;
                    deck.Rings = new Vector4(1f, rains, 21.37f, 0f);
                }

                _say("   looked at: rows " + from + " to " + to + ", the ground under the water black");
                var eye = new Vector3D(0.0, 1.75, 4.5);
                const int frames = 20;
                // (Up to speed within four frames, as a hand on a mouse does it, on, and to a stand again.)
                double Gone(int n) { double s = 0.0; for (int k = 1; k <= n; k++) s += Math.Min(1.0, Math.Min(k / 4.0, Math.Max(0.0, (14 - k) / 2.0))); return s / 60.0; }
                var goes = new (string Name, Action<int> Do)[]
                {
                    ("the head turns, 120 degrees a second", n => deck.Look(eye, 0.5 - Gone(n) * 120.0 * Math.PI / 180.0, down)),
                    ("the head turns slowly, 20 degrees a second", n => deck.Look(eye, -Gone(n) * 20.0 * Math.PI / 180.0, down)),
                    ("one walks to the side, 5 metres a second", n => deck.Look(eye + new Vector3D(Gone(n) * 5.0, 0, 0), 0.0, down)),
                    ("the camera swings round somebody 4 metres before it, 120 degrees a second", n =>
                    {
                        double a = 0.5 - Gone(n) * 120.0 * Math.PI / 180.0;
                        deck.Look(eye + new Vector3D(0, 0.8, -4) + new Vector3D(Math.Sin(a), 0, Math.Cos(a)) * 4.0, a, down);
                    }),
                    ("the head nods, down and up again, 90 degrees a second at the most", n => deck.Look(eye, 0.0, down + 0.10 * Math.Sin(n / 20.0 * 2.0 * Math.PI) * 0.75)),
                    ("the ship one looks out of rolls, 60 degrees a second", n => deck.Look(eye, 0.3 - Gone(n) * 0.3, down, 80.0, Gone(n) * 60.0 * Math.PI / 180.0)),
                    ("the view is drawn in from 80 degrees to 50 within a third of a second", n => deck.Look(eye, 0.0, down, 80.0 - 30.0 * n / (frames - 1.0))),
                    ("the head turns while one walks, 120 degrees and 5 metres a second", n => deck.Look(eye + new Vector3D(Gone(n) * 5.0, 0, 0), 0.5 - Gone(n) * 120.0 * Math.PI / 180.0, down)),
                    ("a ship goes by at 25 metres a second, the camera stands", n => { deck.Ship = new Vector4((float)(-6.0 + 25.0 * n / 60.0), 1f, 0f, 0f); deck.Look(eye, 0.0, down); }),
                };
                string only = Environment.GetEnvironmentVariable("WS_PUDDLE_GOES") ?? "";
                foreach (var one in goes.Where(g => g.Name.Contains(only)))
                {
                    deck.Ship = Vector4.Zero;
                    var right = new List<byte[]>();
                    var pools = new List<bool[]>();
                    double by = 0.0;
                    for (int n = 0; n < frames; n++)
                    {
                        one.Do(n);
                        Mirror.TestAsBefore = false;
                        deck.Settled();
                        Vector3[] held = deck.Finished();
                        bool[] here = deck.Pool();
                        for (int k = 0; k < here.Length; k++)
                            here[k] &= k / wide >= from && k / wide < to;
                        by = by > 0.0 ? by : 0.3 / held.Where((v, k) => here[k]).Average(v => (double)v.Y);
                        right.Add(Toned(held, by));
                        pools.Add(here);
                    }

                    foreach (var way in new[] { (Name: "THE OLD SHADER, every frame    ", Before: true, Every: 1), (Name: "as it was, taken every frame   ", Before: true, Every: 1), (Name: "as it was, every second frame  ", Before: true, Every: 2), (Name: "by its own camera, every frame ", Before: false, Every: 1), (Name: "by its own camera, every second", Before: false, Every: 2),
                        (Name: "by its own camera, every fourth", Before: false, Every: 4), (Name: "by its own camera, every tenth ", Before: false, Every: 10) })
                    {
                        Mirror.TestAsBefore = false;
                        one.Do(0);
                        deck.Settled();
                        Mirror.TestAsBefore = way.Before;
                        // (The shader of the build before, whole, beside the switch that is to be the same thing.)
                        deck.Was = way.Name.StartsWith("THE OLD", StringComparison.Ordinal);
                        if (deck.Was && !deck.HasWas)
                        {
                            deck.Was = false;
                            continue;
                        }

                        var off = new List<double>();
                        var beside = new List<int>();
                        for (int n = 1; n < frames; n++)
                        {
                            one.Do(n);
                            deck.All();
                            byte[] got = Toned(deck.Finished(), by);
                            bool[] pool = pools[n];
                            double sum = 0.0;
                            long many = 0;
                            for (int k = 0; k < pool.Length; k++)
                                if (pool[k])
                                {
                                    sum += Math.Abs(got[k * 3 + 1] - right[n][k * 3 + 1]);
                                    many++;
                                }

                            off.Add(sum / Math.Max(many, 1));
                            bool nods = one.Name.StartsWith("the head nods", StringComparison.Ordinal);
                            beside.Add(Beside(got, right[n], pool, wide, from, to, nods ? wide / 48 : wide / 24, nods));
                            if (n == 8 && !deck.Was && way.Every == 1 && one.Name.StartsWith("the head turns, "))
                            {
                                Write(Path.Combine(folder, way.Before ? "turn-was.ppm" : "turn-now.ppm"), got, wide, high, hardware ? 2 : 1);
                                Write(Path.Combine(folder, "turn-right.ppm"), right[n], wide, high, hardware ? 2 : 1);
                            }

                            if (n % way.Every == 0)
                                deck.Take();
                        }

                        Mirror.TestAsBefore = deck.Was = false;
                        _say("   " + one.Name + " | " + way.Name + " | off by " + F(off.Average()) + " of 255 on the water (worst frame " + F(off.Max()) + ") | beside its place, pixels: " + string.Join(" ", beside));
                        if (!way.Before && way.Every <= 2 && one.Name.StartsWith("the head turns") && !one.Name.Contains("while") && beside.Any(b => Math.Abs(b) > 1))
                        {
                            _failed = true;
                            _say("      THE MIRROR DOES NOT HOLD");
                        }
                    }
                }
            }
        }

        // WS_PUDDLE_PICTURES: "stills" (light, middling and heavy rain, by day and by night), "moving", "roof".
        private static void PuddlePictures(Device device, bool hardware, string vanilla, string folder)
        {
            Directory.CreateDirectory(folder);
            int wide = hardware ? 3840 : 1280, high = hardware ? 2160 : 720;
            WithSettings();
            string what = Environment.GetEnvironmentVariable("WS_PUDDLE_PICTURES") ?? "stills,roof";
            float strong = float.Parse(Environment.GetEnvironmentVariable("WS_PUDDLE_STRONG") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
            using (var deck = new Deck(device, vanilla, wide, high))
            {
                var eye = new Vector3D(0.0, 1.75, 3.6);
                double by = 1.0;
                deck.Was = Environment.GetEnvironmentVariable("WS_PUDDLE_WAS") == "1";      // (with the shader made of WS_MIRROR_WAS's text: for trying a change of it beside what there is)
                void Rain(float rain, double clock)
                {
                    WeatherState.PuddleRipples = strong;
                    Ripples.TestRain = rain;
                    deck.Rings = new Vector4(rain > 0f ? strong : 0f, rain, (float)clock, 0f);
                    deck.Look(eye, 0.0, 0.16, 78.0);
                }

                void Keep(string name, int less)
                {
                    byte[] toned = Toned(deck.Finished(), by);
                    Write(Path.Combine(folder, name + ".ppm"), toned, wide, high, less);
                    _say("   " + name);
                }

                foreach (bool night in new[] { false, true })
                {
                    string hour = night ? "night" : "day";
                    deck.Hour(night);
                    Rain(0f, 0.0);
                    deck.Settled(4);
                    by = (night ? 0.05 : 0.22) / Shown(deck.Finished());
                    if (what.Contains("stills"))
                    {
                        Keep(hour + "-dry", 1);
                        foreach (int rain in new[] { 15, 45, 100 })
                        {
                            Rain(rain / 100f, 21.37);
                            deck.Settled(4);
                            Keep(hour + "-rings-" + rain, 1);
                        }
                    }

                    if (what.Contains("roof"))
                    {
                        deck.Roof = new Vector4(1f, 0f, 0f, 0f);
                        Rain(1f, 21.37);
                        deck.Settled(4);
                        Keep(hour + "-roof", 1);
                        deck.Roof = Vector4.Zero;
                    }

                    if (what.Contains("moving"))
                    {
                        // (Four seconds: light rain, and it grows to the heaviest. The mirror is a frame old, as it is in the game.)
                        const int frames = 120;
                        for (int n = 0; n < frames; n++)
                        {
                            float rain = 0.12f + 0.88f * (float)Smooth((n - 15) / 85.0);
                            Rain(rain, 20.0 + n / 30.0);
                            deck.All();
                            deck.Take();
                            Keep("move-" + hour + "-rings-" + n.ToString("000"), 2);
                        }
                    }
                }
            }

            WeatherState.PuddleRipples = 0f;
            Ripples.TestRain = 0f;
        }

        private static double Smooth(double t)
        {
            t = Math.Min(Math.Max(t, 0.0), 1.0);
            return t * t * (3.0 - 2.0 * t);
        }

        // When the small copy for puddles in the rain is made, and when not (RingMirror.cs).
        private static void RingCopy(Device device, string vanilla)
        {
            _say("== the small copy of the picture for puddles in the rain: when it is made");
            using (var deck = new Deck(device, vanilla, 1920, 1080))
            {
                RingMirror.Test = -1;
                void Go(string what, float rain, float none, int frames, bool made, bool holds)
                {
                    WeatherState.PuddleRipples = 1f;
                    Ripples.TestRain = rain;
                    deck.Rings = new Vector4(rain > 0f ? 1f : 0f, rain, 21.37f, 0f);
                    deck.Roof = new Vector4(0f, none, 0f, 0f);
                    deck.Look(new Vector3D(0.0, 1.75, 3.6), 0.0, 0.24, 78.0);
                    int before = RingMirror.Made, first = -1;
                    for (int n = 0; n < frames; n++)
                    {
                        deck.All();
                        deck.Take();
                        device.ImmediateContext.Flush();
                        System.Threading.Thread.Sleep(2);
                        if (first < 0 && RingMirror.Made > before)
                            first = n + 1;
                    }

                    bool right = RingMirror.Shows == made && RingMirror.Holds == holds && RingMirror.Refused == 0;
                    _failed |= !right;
                    _say("   " + what.PadRight(46) + (RingMirror.Made - before) + " of " + frames + " frames" + (first > 0 ? ", first in frame " + first : "") + "; at the end " + (RingMirror.Shows ? "it is read" : "it is not read") + (RingMirror.Holds ? ", its memory held" : ", no memory held") + (right ? "" : "   WRONG"));
                }

                deck.Hour(false);
                Go("dry, a puddle in view", 0f, 0f, 30, false, false);
                Go("rain, no puddle in view", 0.6f, 1f, 60, false, false);
                Go("rain, a puddle in view", 0.6f, 0f, 60, true, true);
                Go("rain, looked away for half a second", 0.6f, 1f, 30, true, true);
                Go("rain, looked away for longer", 0.6f, 1f, 120, false, true);
                Go("rain, the puddle again", 0.6f, 0f, 60, true, true);
                Go("dry again", 0f, 0f, 2000, false, false);
                Go("rain once more", 0.6f, 0f, 60, true, true);
                // (Refused twice, it is tried again each time after its rest, and then made.)
                RingMirror.Release();
                RingMirror.TestRests = 0.02;
                RingMirror.TestFails = 2;
                Go("refused twice", 0.6f, 0f, 90, true, true);
                RingMirror.TestRests = -1.0;
                RingMirror.Release();
                bool gone = !RingMirror.Shows && !RingMirror.Holds && !RingMirror.Whole;
                _failed |= !gone;
                _say("   let go of, as at a hot reload: " + (gone ? "nothing left" : "SOMETHING IS LEFT"));
            }

            WeatherState.PuddleRipples = 0f;
            Ripples.TestRain = 0f;
        }

        // At 3840 x 2160, each against the other in turns.
        private static void PuddleCost(Device device, string vanilla)
        {
            using (var deck = new Deck(device, vanilla, 3840, 2160))
            {
                int times = int.Parse(Environment.GetEnvironmentVariable("WS_LIGHT_TIMES") ?? "60");
                deck.Hour(false);
                deck.Roof = new Vector4(0f, 0f, 1f, 0f);       // (all the deck under water: over half the view)
                double under = double.Parse(Environment.GetEnvironmentVariable("WS_PUDDLE_DOWN") ?? "0.24", System.Globalization.CultureInfo.InvariantCulture);       // (how far one looks down: so much of the view is water)
                void Rain(float rain)
                {
                    WeatherState.PuddleRipples = 1f;
                    Ripples.TestRain = rain;
                    deck.Rings = new Vector4(rain > 0f ? 1f : 0f, rain, 21.37f, 0f);
                    deck.Look(new Vector3D(0.0, 1.75, 3.6), 0.0, under, 78.0);
                }

                Rain(0f);
                deck.Settled();
                bool[] pool = deck.Pool();
                double tan = Math.Tan(39.0 * Math.PI / 180.0) * 9.0 / 16.0, below = 0.5 + 0.5 * Math.Tan(under) / tan;
                _say("   (the rings by themselves are drawn over " + F(100.0 * below, "0") + "% of the picture)");
                _say("== what it costs, 3840 x 2160, water over " + F(100.0 * pool.Count(p => p) / pool.Length, "0") + "% of the picture (each the middle of " + times + ", five rounds in turns)");
                var held = new Dictionary<string, List<double>>();
                void Note(string name, Action work)
                {
                    if (!held.TryGetValue(name, out List<double> all))
                        held[name] = all = new List<double>();
                    all.Add(Timed(device, times, work, null));
                }

                for (int round = 0; round < 5; round++)
                {
                    Note("the picture copied (once, whole)", deck.Copy);
                    foreach (bool was in new[] { true, false })
                    {
                        Rain(0f);
                        deck.Settled(1);
                        deck.Was = was;
                        Note(was ? "lighting, 2adbff8" : "lighting, now, no rain", deck.LightUp);
                        deck.Was = false;
                    }

                    Note("rings, none (dry)", deck.OnlyRings);
                    foreach (float rain in new[] { 0.45f, 1f })
                    {
                        Rain(rain);
                        deck.Settled(1);
                        string name = "rain " + F(rain);
                        Note("rings, " + name, deck.OnlyRings);
                        Note("lighting, " + name, deck.LightUp);
                        // (WS_PUDDLE_BOTH: WS_MIRROR_WAS is not the build before the rings but a try of its own, and is timed in the rain as well.)
                        if (deck.HasWas && Environment.GetEnvironmentVariable("WS_PUDDLE_BOTH") == "1")
                        {
                            deck.Was = true;
                            Note("lighting, " + name + ", the other", deck.LightUp);
                            deck.Was = false;
                        }
                    }
                }

                // (With nothing between them but themselves; the copy made once in the rain, the search one frame in eight.)
                for (int round = 0; round < 5; round++)
                {
                    Rain(1f);
                    deck.Settled(1);
                    Note("the small copy made", deck.Small);
                    Note("water looked for", deck.Seek);
                }

                foreach (KeyValuePair<string, List<double>> one in held)
                {
                    one.Value.Sort();
                    _say("   " + one.Key.PadRight(36) + F(one.Value[one.Value.Count / 2], "0.000") + " ms   (" + F(one.Value[0], "0.000") + " to " + F(one.Value[one.Value.Count - 1], "0.000") + ")");
                }
            }

            WeatherState.PuddleRipples = 0f;
            Ripples.TestRain = 0f;
        }
    }
}
