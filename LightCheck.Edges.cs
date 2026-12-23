using System;
using System.Collections.Generic;
using System.Globalization;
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
    // The check of the edge of puddles, the wet ground round them and the wind on them (PuddleShore.cs). A made-up place (tools\puddle-edge-check.hlsl) with real pictures of the game's on its ground
    // (tools\puddle-grounds.py makes them ready) is laid into pictures as the game lays its own and lit by the plugin's own lighting shader (LightFew.LightingText, 1).
    // "edges": pictures by a list, a line each ($env:WS_EDGE_SHOTS = that file; what a line can say: EdgeShot). "edgesteady": how much what one sees flickers from frame to frame, standing and walking.
    // $env:WS_EDGE_SHORE = another Shaders\PuddleShore.hlsli than the built one, for trying.
    // $env:WS_EDGE_DECK = the same for Shaders\PuddleDeck.hlsli, how water lies on metal. In a line of the list, look=0 to 5 says which of its looks (0: metal as if it were earth), metal= how much of its
    // metalness the ground is drawn with (0.3); block= how wide its blocks are (2.5), yaw= how the ship is turned and lean= how it leans against what is level, degrees.
    internal static partial class LightCheck
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct EdgePlace
        {
            public Vector4 Eye, Right, Up, Back, Size, Sun, Water, Shift, Ship;
        }

        // One line of the list: its name and then word=number, as many as wanted; what is not said is as the last line that began with "def" had it.
        private sealed class EdgeShot
        {
            public string Name;
            public readonly Dictionary<string, string> Says = new Dictionary<string, string>();

            public string Word(string key, string not) => Says.TryGetValue(key, out string v) ? v : not;

            public float Of(string key, float not) => Says.TryGetValue(key, out string v) ? float.Parse(v, CultureInfo.InvariantCulture) : not;

            public static List<EdgeShot> Read(IEnumerable<string> lines)
            {
                var all = new List<EdgeShot>();
                var known = new Dictionary<string, string>();
                foreach (string line in lines)
                {
                    string[] words = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length == 0 || words[0][0] == '#')
                        continue;
                    var one = new EdgeShot { Name = words[0] };
                    foreach (KeyValuePair<string, string> k in known)
                        one.Says[k.Key] = k.Value;
                    foreach (string word in words.Skip(1))
                    {
                        int at = word.IndexOf('=');
                        one.Says[word.Substring(0, at)] = word.Substring(at + 1);
                    }

                    if (one.Name != "def")
                        all.Add(one);
                    else
                        foreach (KeyValuePair<string, string> k in one.Says)
                            known[k.Key] = k.Value;
                }
                return all;
            }
        }

        private sealed unsafe class EdgeDeck : IDisposable
        {
            private readonly Device _on;
            private readonly DeviceContext _c;
            private readonly List<IDisposable> _owned = new List<IDisposable>();
            private readonly Buffer _place, _shore;
            private readonly VertexShader _whole;
            private PixelShader _lays, _cost;
            private readonly Dictionary<string, PixelShader> _looks = new Dictionary<string, PixelShader>();
            private readonly string _text;
            private readonly PixelShader _over, _probe, _light;
            private readonly Texture2D _final, _shown;
            private readonly RenderTargetView[] _laid = new RenderTargetView[5];
            private readonly ShaderResourceView[] _laidSeen = new ShaderResourceView[5];
            private readonly RenderTargetView _litTo, _finalTo, _skyTo;
            private readonly ShaderResourceView _litSeen, _shownSeen, _skySeen, _open, _lut, _noStencil;
            private readonly SamplerState _smooth, _tiled;
            private readonly Dictionary<string, ShaderResourceView[]> _grounds = new Dictionary<string, ShaderResourceView[]>();
            private ShaderResourceView _cells;
            private Buffer _frame;
            private MatrixD _look;
            private double _tanX, _tanY;
            private int _hour;
            private Vector3 _forWater, _air;
            private Vector4 _ship;          // how wide its blocks are, how it is turned, how it leans
            private float _roof;            // 1: a dark roof over a part of the ground, that keeps no rain off (water that has run in there); 1.6: one that keeps three fifths of it off; 2: all
            public readonly int Wide, High;

            private T Own<T>(T one) where T : IDisposable
            {
                _owned.Add(one);
                return one;
            }

            public EdgeDeck(Device device, string vanilla, int wide, int high)
            {
                _on = device;
                _c = device.ImmediateContext;
                Wide = wide;
                High = high;
                string overlay = ShaderText.Get("Overlay.hlsli").Replace("\r\n", "\n");
                string Part(string begins, string ends)
                {
                    int a = overlay.IndexOf(begins, StringComparison.Ordinal), b = overlay.IndexOf(ends, a, StringComparison.Ordinal);
                    return overlay.Substring(a, b - a);
                }

                string text = File.ReadAllText(Environment.GetEnvironmentVariable("WS_EDGE_SHADER")).Replace("\r\n", "\n");
                text = text.Replace("//WS_HASH", Part("float WS_Hash(", "// WS_Noise(p, 512.0)"));
                string other = Environment.GetEnvironmentVariable("WS_EDGE_SHORE");
                if (!string.IsNullOrEmpty(other))
                    text = text.Replace("#include \"PuddleShore.hlsli\"", File.ReadAllText(other).Replace("\r\n", "\n"));
                string deck = Environment.GetEnvironmentVariable("WS_EDGE_DECK");
                if (!string.IsNullOrEmpty(deck))
                    text = text.Replace("#include \"PuddleDeck.hlsli\"", File.ReadAllText(deck).Replace("\r\n", "\n"));
                _text = text = ShaderText.Whole(text);
                byte[] Built(string entry, string profile)
                {
                    using (CompilationResult made = ShaderBytecode.Compile(text, entry, profile, ShaderFlags.OptimizationLevel3))
                        return made.Bytecode?.Data ?? throw new InvalidOperationException(entry + ": " + made.Message);
                }

                _whole = Own(new VertexShader(device, Built("VSWhole", "vs_5_0")));
                _over = Own(new PixelShader(device, Built("PSOver", "ps_5_0")));
                _probe = Own(new PixelShader(device, Built("PSProbe", "ps_5_0")));
                using (ShaderBin.Built built = ShaderBin.Compile(LightFew.LightingText(vanilla, 1), "__pixel_shader", "ps_5_0"))
                    _light = Own(new PixelShader(device, built.Bytecode));

                Format[] kinds = { Format.R32_Float, Format.R8G8B8A8_UNorm_SRgb, Format.R10G10B10A2_UNorm, Format.R8G8B8A8_UNorm, Format.R8_UNorm };
                for (int n = 0; n < 5; n++)
                {
                    Texture2D picture = Room(wide, high, kinds[n]);
                    _laid[n] = Own(new RenderTargetView(device, picture));
                    _laidSeen[n] = Own(new ShaderResourceView(device, picture));
                }

                Texture2D lit = Room(wide, high, Format.R11G11B10_Float), sky = Room(128, 64, Format.R16G16B16A16_Float);
                _litTo = Own(new RenderTargetView(device, lit));
                _litSeen = Own(new ShaderResourceView(device, lit));
                _final = Room(wide, high, Format.R11G11B10_Float);
                _finalTo = Own(new RenderTargetView(device, _final));
                _shown = Room(wide, high, Format.R11G11B10_Float);
                _shownSeen = Own(new ShaderResourceView(device, _shown));
                _skyTo = Own(new RenderTargetView(device, sky));
                _skySeen = Own(new ShaderResourceView(device, sky));
                _open = Filled(new byte[] { 255 }, 1, 1, Format.R8_UNorm, 1);
                _lut = Filled(Lut(), 64, 64, Format.R32G32_Float, 8);
                _noStencil = Filled(new ushort[1], 1, 1, Format.R8G8_UInt, 2);
                _smooth = Own(new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue }));
                // (The game reads its ground by up to sixteen looks along the view, as it is set to.)
                _tiled = Own(new SamplerState(device, new SamplerStateDescription { Filter = Filter.Anisotropic, MaximumAnisotropy = 16, AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap, AddressW = TextureAddressMode.Wrap, MaximumLod = float.MaxValue }));
                _place = Own(new Buffer(device, new BufferDescription(Marshal.SizeOf(typeof(EdgePlace)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                _shore = Own(new Buffer(device, new BufferDescription((2 + PuddleShore.Vectors) * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                if (PuddleShore.View == null)
                    PuddleShore.Make(device, PuddleShore.Drawn());
            }

            private Texture2D Room(int w, int h, Format format) => Own(new Texture2D(_on, new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget }));

            private ShaderResourceView Filled<T>(T[] from, int w, int h, Format format, int each) where T : struct
            {
                var texture = Own(new Texture2D(_on, new Texture2DDescription { Width = w, Height = h, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }));
                _c.UpdateSubresource(from, texture, 0, w * each);
                return Own(new ShaderResourceView(_on, texture));
            }

            // One ground: its colour, its normal and gloss, its ao and what else goes with it, one after another as plain bytes, as many pixels wide as high.
            private ShaderResourceView[] Ground(string name)
            {
                if (_grounds.TryGetValue(name, out ShaderResourceView[] had))
                    return had;
                byte[] all = File.ReadAllBytes(Path.Combine(Environment.GetEnvironmentVariable("WS_EDGE_GROUNDS"), name + ".bin"));
                int side = (int)Math.Round(Math.Sqrt(all.Length / 12.0));
                var three = new ShaderResourceView[3];
                for (int n = 0; n < 3; n++)
                {
                    var one = Own(new Texture2D(_on, new Texture2DDescription
                    {
                        Width = side, Height = side, ArraySize = 1, MipLevels = 0, Format = n == 0 ? Format.R8G8B8A8_UNorm_SRgb : Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, OptionFlags = ResourceOptionFlags.GenerateMipMaps,
                    }));
                    var part = new byte[side * side * 4];
                    Array.Copy(all, n * part.Length, part, 0, part.Length);
                    _c.UpdateSubresource(part, one, 0, side * 4);
                    three[n] = Own(new ShaderResourceView(_on, one));
                    _c.GenerateMips(three[n]);
                }

                return _grounds[name] = three;
            }

            private ShaderResourceView[] _under;

            // `hour`: 0 day under cloud, 1 night, 2 sunset.
            public void Hour(int hour)
            {
                _hour = hour;
                Sun = Vector3.Normalize(hour == 1 ? new Vector3(-0.45f, 0.42f, -0.8f) : hour == 2 ? new Vector3(-0.35f, 0.085f, -0.93f) : new Vector3(-0.75f, 0.62f, -0.35f));
                Beam = hour == 1 ? new Vector3(0.010f, 0.011f, 0.015f) : hour == 2 ? new Vector3(1.1f, 0.48f, 0.17f) : new Vector3(0.10f, 0.10f, 0.10f);
                const float used = 0.0198f;
                var cells = new Vector4[8 * 7];
                Vector3 over = hour == 1 ? new Vector3(0.0050f, 0.0062f, 0.0098f) : hour == 2 ? new Vector3(0.30f, 0.27f, 0.33f) : new Vector3(0.80f, 0.83f, 0.88f);
                Vector3 under = hour == 1 ? new Vector3(0.0008f, 0.0009f, 0.001f) : hour == 2 ? new Vector3(0.05f, 0.035f, 0.03f) : new Vector3(0.13f, 0.12f, 0.09f);
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 8; x++)
                        cells[x + 8 * y] = new Vector4(Vector3.Lerp(under, over, 0.5f + 0.5f * (float)Math.Sin((0.5 - (y + 0.5) / 4.0) * Math.PI)), 1f);
                cells[1 + 8 * 4] = new Vector4(Sun, used);
                cells[2 + 8 * 4] = new Vector4(WeatherState.SkyMirror, WeatherState.SkyMirrorSharp, WeatherState.SkyMirrorDull, 0f);
                cells[3 + 8 * 4] = new Vector4(0f, 1f, 0f, 0f);
                _cells = Filled(cells, 8, 7, Format.R32G32B32A32_Float, 16);
            }

            // What lays the ground: `look` is WS_DECK_LOOK of PuddleDeck.hlsli (nothing: as the file has it; 0: metal as if it were earth), `metal` how much of its metalness the ground is drawn with.
            private PixelShader Lays(string look, string metal, bool tread, string entry = "PSPlace")
            {
                string key = entry + look + "/" + metal + tread;
                if (_looks.TryGetValue(key, out PixelShader had))
                    return had;
                string first = (look == "" ? "" : "#define WS_DECK_LOOK " + look + "\n") + (metal == "" ? "" : "#define METAL " + metal + "\n") + (tread ? "#define TREAD true\n" : "");
                using (CompilationResult made = ShaderBytecode.Compile(first + _text, entry, "ps_5_0", ShaderFlags.OptimizationLevel3))
                    return _looks[key] = Own(new PixelShader(_on, made.Bytecode?.Data ?? throw new InvalidOperationException(entry + ": " + made.Message)));
            }

            // All a line of the list says, `after` so many seconds; `seconds` have gone since the last frame.
            public void Set(EdgeShot shot, float after, float seconds, bool costs = false)
            {
                string ground = shot.Word("ground", "plate");
                bool land = shot.Of("land", ground == "plate" || ground == "heavy" || ground == "concrete" || ground == "paint" ? 0f : 1f) > 0.5f;
                _under = Ground(ground);
                if (costs)
                    _cost = Lays(shot.Word("look", ""), "", ground == "tread", "PSCost");
                else
                    _lays = Lays(shot.Word("look", ""), shot.Word("metal", ""), ground == "tread");
                bool today = shot.Of("today", 0f) > 0.5f;
                WeatherState.PuddleEdge = today ? 0f : shot.Of("edge", 1f);
                WeatherState.PuddleMargin = today ? 0f : shot.Of("margin", 1f);
                WeatherState.WindRipples = today ? 0f : shot.Of("ripples", 0f);
                WeatherState.PuddleSize = shot.Of("size", 4.119f);
                WeatherState.PuddleCover = shot.Of("cover", 0.4287f);
                PuddleShore.TestShows = shot.Of("shows", 0f);
                Resolved.Reset();
                var up = new Vector3(0f, 1f, 0f);
                float goes = after / Math.Max(shot.Of("frames", 1f) / shot.Of("fps", 30f), 1e-3f), wet = MathHelper.Lerp(shot.Of("wet", 1f), shot.Of("wet1", shot.Of("wet", 1f)), goes);
                _forWater = new Vector3(shot.Of("x", 0f), 0f, shot.Of("z", 0f));
                _roof = shot.Of("roof", 0f);
                double lies = shot.Of("yaw", 0f) * Math.PI / 180.0, leans = shot.Of("lean", 0f) * Math.PI / 180.0;
                _ship = new Vector4(shot.Of("block", 2.5f), (float)Math.Cos(lies), (float)Math.Sin(lies), (float)Math.Sin(leans));
                _air = new Vector3(shot.Of("wind", 0f), 0f, 0f);
                _air = new Vector3(_air.X * 0.8f, 0f, _air.X * 0.6f);
                var eye = new Vector3D(shot.Of("ex", 0f) + shot.Of("walkx", 0f) * after, shot.Of("eye", 1.7f), shot.Of("ez", 3.6f) + shot.Of("walkz", 0f) * after);
                Look(eye, shot.Of("turn", 0f) * Math.PI / 180.0, shot.Of("down", 13f) * Math.PI / 180.0, shot.Of("fov", 78f), land, shot.Of("wide", land ? 4f : 2.5f), wet, shot.Of("open", 1f), shot.Of("lay", 0f), shot.Of("dark", 1f));

                var f = stackalloc float[(2 + PuddleShore.Vectors) * 4];
                f[0] = 600f;
                f[1] = 1f;
                f[4] = WeatherState.PuddleSize;
                f[5] = WeatherState.PuddleCover;
                f[6] = WeatherState.WetSheen;
                f[7] = 1f;
                for (int n = 8; n < (2 + PuddleShore.Vectors) * 4; n++)
                    f[n] = 0f;
                if (!today && WeatherState.PuddleEdge + WeatherState.PuddleMargin + WeatherState.WindRipples > 0f)
                {
                    // (Gusts: the pattern of the game's own, begun at a place where a gust comes over within a few seconds; the air at the camera has the gust there in it.)
                    float gusty = shot.Of("gusts", 0f);
                    Vector3D set = eye + new Vector3D(shot.Of("gustx", 0f), 0.0, shot.Of("gustz", 0f)) - (Vector3D)_air * after;
                    float here = gusty > 0f ? Gusts.Signal(Gusts.Wrapped(set, Gusts.Wrap)) : 0f;
                    var frame = new Scene.Frame { Count = 1 };
                    frame.Entries[0].Id = 77;
                    frame.Entries[0].UpLocal = up;
                    frame.Entries[0].AirLocal = _air * (Gusts.Speed(1f, here, gusty) * WeatherState.AirScale);
                    PuddleShore.Fill(f + 8, frame, seconds, up, _air * Gusts.Speed(1f, here, gusty), set, gusty, here);
                }

                _c.UpdateSubresource(new SharpDX.DataBox((IntPtr)f), _shore);
            }

            public Vector3D EyeAt;

            private void Look(Vector3D eye, double turned, double down, double wideAngle, bool land, float wide, float wet, float open, float lay, float dark)
            {
                EyeAt = eye;
                Vector3D ahead = Vector3D.TransformNormal(new Vector3D(0.0, -Math.Sin(down), -Math.Cos(down)), MatrixD.CreateRotationY(turned));
                _look = MatrixD.CreateWorld(eye, ahead, new Vector3D(0, 1, 0));
                _tanX = Math.Tan(wideAngle * Math.PI / 360.0);
                _tanY = _tanX * High / Wide;
                const double near = 0.05;
                var place = new EdgePlace
                {
                    Eye = new Vector4((Vector3)eye, _hour), Right = new Vector4((Vector3)_look.Right, (float)_tanX), Up = new Vector4((Vector3)_look.Up, (float)_tanY), Back = new Vector4((Vector3)_look.Backward, (float)near),
                    Size = new Vector4(Wide, High, land ? 1f : 0f, wide), Sun = new Vector4(Sun, Beam.X), Water = new Vector4(wet, open, lay, dark), Shift = new Vector4(_forWater + new Vector3(100f, 100f, 100f), _roof), Ship = _ship,
                };
                _c.UpdateSubresource(ref place, _place);
                _frame?.Dispose();
                _frame = Buffer.Create(_on, LightCheck.Frame(_look, _tanX, _tanY, near, Wide, High), new BufferDescription(2048, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            }

            /// <summary>Where a place is in the picture, pixels; z under nothing: behind.</summary>
            public Vector3D OnPicture(Vector3D at)
            {
                Vector3D v = at - EyeAt;
                double far = -Vector3D.Dot(v, _look.Backward);
                return new Vector3D((0.5 + 0.5 * Vector3D.Dot(v, _look.Right) / (far * _tanX)) * Wide, (0.5 - 0.5 * Vector3D.Dot(v, _look.Up) / (far * _tanY)) * High, far);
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
                Ground();
                _c.Draw(3, 0);
            }

            /// <summary>Only the puddles' own work.</summary>
            public void Costs()
            {
                Whole(_cost, Wide, High, _laid[3]);
                Ground();
                _c.Draw(3, 0);
            }

            private void Ground()
            {
                _c.PixelShader.SetConstantBuffer(1, _shore);
                _c.PixelShader.SetSampler(4, _tiled);
                _c.PixelShader.SetSampler(DropSim.SamplerSlot, PuddleShore.Sampler);
                _c.PixelShader.SetShaderResource(PuddleShore.Slot, PuddleShore.View);
                for (int n = 0; n < 3; n++)
                    _c.PixelShader.SetShaderResource(8 + n, _under[n]);
            }

            public void LightUp()
            {
                Whole(_light, Wide, High, _litTo);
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

            // (Drawn, and drawn again with itself to look in, as the water mirrors the frame before.)
            public Vector3[] Drawn(int times = 3)
            {
                Lay();
                for (int n = 0; n < times; n++)
                {
                    LightUp();
                    Over();
                    _c.ClearState();
                    _c.CopyResource(_final, _shown);
                }
                return Read(_on, _final, Wide, High);
            }

            public void Dispose()
            {
                _c.ClearState();
                _frame?.Dispose();
                for (int k = _owned.Count - 1; k >= 0; k--)
                    _owned[k].Dispose();
                PuddleShore.Release();
            }
        }

        private static double EdgeShown(Vector3[] picture)
        {
            double log = 0.0;
            int many = 0;
            for (int k = 0; k < picture.Length; k += 37, many++)
                log += Math.Log(Math.Max(Lum((Vector3D)picture[k]), 1e-4));
            return Math.Exp(log / many);
        }

        // As it would be on the screen, `less` pixels each way made one of light before it is toned.
        private static void EdgeWrite(string path, Vector3[] picture, double by, int wide, int high, int less)
        {
            int w = wide / less, h = high / less;
            var into = new byte[w * h * 3];
            System.Threading.Tasks.Parallel.For(0, h, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    double r = 0, g = 0, b = 0;
                    for (int j = 0; j < less; j++)
                        for (int i = 0; i < less; i++)
                        {
                            Vector3 one = picture[(y * less + j) * wide + x * less + i];
                            r += Tone(one.X * by); g += Tone(one.Y * by); b += Tone(one.Z * by);
                        }
                    double part = 1.0 / (less * less);
                    int at = (y * w + x) * 3;
                    into[at] = (byte)(r * part + 0.5); into[at + 1] = (byte)(g * part + 0.5); into[at + 2] = (byte)(b * part + 0.5);
                }
            });
            using (var file = new BinaryWriter(File.Create(path)))
            {
                file.Write(System.Text.Encoding.ASCII.GetBytes("P6\n" + w + " " + h + "\n255\n"));
                file.Write(into);
            }
        }

        private static void Edges(Device device, bool hardware, string vanilla, string folder, string what)
        {
            Directory.CreateDirectory(folder);
            List<EdgeShot> shots = EdgeShot.Read(File.ReadAllLines(Environment.GetEnvironmentVariable("WS_EDGE_SHOTS")));
            int wide = hardware ? 3840 : 1280, high = hardware ? 2160 : 720;
            using (var deck = new EdgeDeck(device, vanilla, wide, high))
            {
                if (what.Contains("edgecost"))
                {
                    EdgeCost(device, deck, shots);
                    return;
                }

                double[] by = { 0.0, 0.0, 0.0 };
                foreach (EdgeShot shot in shots)
                {
                    int hour = (int)shot.Of("hour", 0f), frames = (int)shot.Of("frames", 1f), less = (int)shot.Of("less", hardware ? 2f : 1f);
                    float fps = shot.Of("fps", 30f);
                    deck.Hour(hour);
                    PuddleShore.Forget();
                    if (what.Contains("edgesteady"))
                    {
                        EdgeSteady(deck, shot, hour, Math.Max(frames, 12), fps);
                        continue;
                    }

                    for (int n = 0; n < frames; n++)
                    {
                        deck.Set(shot, n / fps, n == 0 ? 0f : 1f / fps);
                        Vector3[] drawn = deck.Drawn(n == 0 ? 3 : 1);
                        // (One brightness for all pictures of an hour, the first one's, so that they can be held against each other.)
                        if (by[hour] == 0.0 || shot.Of("expose", 0f) > 0f)
                            by[hour] = (hour == 1 ? 0.10 : hour == 2 ? 0.17 : 0.20) / EdgeShown(drawn);
                        EdgeWrite(Path.Combine(folder, shot.Name + (frames > 1 ? "-" + n.ToString("000") : "") + ".ppm"), drawn, by[hour] * shot.Of("bright", 1f), wide, high, less);
                    }

                    _say("   " + shot.Name);
                }
            }

            WeatherState.PuddleEdge = WeatherState.PuddleMargin = WeatherState.WindRipples = 0f;
            Resolved.Reset();
        }

        // What the puddles' own work takes of the card, each line of the list in turns with the others, seven rounds.
        private static void EdgeCost(Device device, EdgeDeck deck, List<EdgeShot> shots)
        {
            var held = new Dictionary<string, List<double>>();
            deck.Hour(0);
            for (int round = 0; round < 7; round++)
                foreach (EdgeShot shot in shots)
                {
                    PuddleShore.Forget();
                    deck.Set(shot, 0f, 0f, true);
                    if (!held.TryGetValue(shot.Name, out List<double> all))
                        held[shot.Name] = all = new List<double>();
                    all.Add(Timed(device, 60, deck.Costs, null));
                }

            _say("== what the puddles' work takes, " + deck.Wide + " x " + deck.High + " (the middle of 60, seven rounds in turns; the least and the most of the rounds)");
            foreach (EdgeShot shot in shots)
            {
                List<double> all = held[shot.Name];
                all.Sort();
                _say("   " + shot.Name.PadRight(32) + F(all[3], "0.000") + " ms   (" + F(all[0], "0.000") + " to " + F(all[6], "0.000") + ")");
            }
        }

        // Places on the ground are followed through the frames, and how bright each is seen is held against the middle of the frame before and the one after: what goes steadily (the mirrored sky
        // sliding by, a place coming nearer) comes to nothing, what flickers is left.
        private static void EdgeSteady(EdgeDeck deck, EdgeShot shot, int hour, int frames, float fps)
        {
            var any = new Random(5);
            var places = new List<Vector3D>();
            for (int n = 0; n < 60000; n++)
            {
                double far = 1.2 * Math.Pow(30.0, any.NextDouble()), side = (any.NextDouble() - 0.5) * 1.3;
                places.Add(new Vector3D(shot.Of("ex", 0f) + side * far, 0.0, shot.Of("ez", 3.6f) - far));
            }

            var seen = new double[frames][];
            double by = 0.0;
            for (int n = 0; n < frames; n++)
            {
                deck.Set(shot, n / fps, n == 0 ? 0f : 1f / fps);
                Vector3[] drawn = deck.Drawn(n == 0 ? 3 : 1);
                if (n == 0)
                    by = (hour == 1 ? 0.10 : hour == 2 ? 0.17 : 0.20) / EdgeShown(drawn);
                seen[n] = new double[places.Count];
                for (int k = 0; k < places.Count; k++)
                {
                    Vector3D at = deck.OnPicture(places[k]);
                    double x = at.X - 0.5, y = at.Y - 0.5;
                    int i = (int)Math.Floor(x), j = (int)Math.Floor(y);
                    if (at.Z < 0.1 || i < 0 || j < 0 || i >= deck.Wide - 1 || j >= deck.High - 1) { seen[n][k] = double.NaN; continue; }
                    double L(int a, int b) => Tone(Lum((Vector3D)drawn[b * deck.Wide + a]) * by);
                    x -= i; y -= j;
                    seen[n][k] = (L(i, j) * (1 - x) + L(i + 1, j) * x) * (1 - y) + (L(i, j + 1) * (1 - x) + L(i + 1, j + 1) * x) * y;
                }
            }

            var by3 = new[] { new List<double>(), new List<double>(), new List<double>() };
            for (int k = 0; k < places.Count; k++)
            {
                double sum = 0.0;
                int many = 0;
                for (int n = 1; n < frames - 1; n++)
                {
                    double d = seen[n][k] - 0.5 * (seen[n - 1][k] + seen[n + 1][k]);
                    if (!double.IsNaN(d)) { sum += Math.Abs(d); many++; }
                }

                if (many < frames / 2)
                    continue;
                double far = shot.Of("ez", 3.6f) - places[k].Z;
                by3[far < 4.0 ? 0 : far < 12.0 ? 1 : 2].Add(sum / many);
            }

            string Says(List<double> all)
            {
                all.Sort();
                return all.Count == 0 ? "-" : F(all.Average()) + " (99 in 100 under " + F(all[(int)(all.Count * 0.99)]) + ")";
            }

            _say("   " + shot.Name.PadRight(28) + " flicker of 255, nearer than 4 m " + Says(by3[0]) + ", 4 to 12 m " + Says(by3[1]) + ", further " + Says(by3[2]));
        }
    }
}
