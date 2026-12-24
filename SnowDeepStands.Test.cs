using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Snow blown over the 3D snow, outside the game (tools\snow3d-effects-check.ps1): the trial's ground with its wall, ship and track, the real sheet over it (SnowDeepDrawCheck.cs), and over that picture the sky's own
    // walk through the blown snow (DriftWalk), once by the survey's height for each 12.5 metres as it was, and once by the snow's own (SnowDeepStands.cs). Nothing here is used by the game.
    // (The light on the blown snow is the trial's: its low sun by the walk's own formula for the way it is scattered, and its sky. The sky's own light is for the planet of its own trial.)
    internal static unsafe partial class Sky
    {
        public static float TestStandsOn = 0f;
        public static string TestStandsWhat = "pictures", TestStandsViews = "wall", TestStandsSkies = "low-sun-ahead", TestStandsDepths = "0.05,0.2,0.5", TestStandsSize = "1920x1080", TestStandsShaders = "", TestStandsSettings = "";
        public static float TestStandsWind = 11f, TestStandsStrength = 1f, TestStandsSecond = 20f, TestStandsFrames = 240f, TestStandsMean = 16f;

        [StructLayout(LayoutKind.Sequential)]
        internal struct StandsLight { public Vector4 Beam, Round; }

        private const string StandsTestText = @"
cbuffer StandsLight : register(b6) { float4 t_beam, t_round; };
float4 PSStandsBlown(VOut i) : SV_Target
{
    float stretch;
    float3 dir = Line(i.uv, stretch);
    blowingNow = (DriftProfile)0;
    DriftWalk(i, dir, Solid(dir, i.uv, stretch));
    float way = 0.75 + 0.25 * min(0.4224 / pow(max(1.5776 - 1.52 * dot(dir, sun.xyz), 0.002), 1.5), 12.0);
    return float4((t_beam.rgb * (0.4 * way) + t_round.rgb) * blowingNow.hides, blowingNow.hides) * t_beam.w;
}
// What a place is found to be: over the snow by the survey, over it as it is gone by, the share of blown snow there.
float4 PSStandsTold(VOut i) : SV_Target
{
    float stretch, loose, gain, age;
    float3 dir = Line(i.uv, stretch), q = dir * Solid(dir, i.uv, stretch), aloft = normalize(q - planet.xyz);
    q += aloft * t_beam.w;
    float over = OverLayer(q, true, loose, gain, age);
    return float4(over, gain, length(q), Drift(q - aloft * over, over, loose, gain, age));
}
";

        internal sealed class StandsTest : IDisposable
        {
            private readonly Device _on;
            public IEnumerable<(string Name, PixelShader With)> Tried => _tried;
            private readonly List<(string Name, PixelShader With)> _tried = new List<(string, PixelShader)>();
            private readonly PixelShader _was, _is, _toldWas, _toldIs, _overIt;
            private readonly Buffer _light;
            private readonly BlendState _adds, _over;
            private Texture2D _sum, _told;
            private RenderTargetView _sumInto, _toldInto;
            private ShaderResourceView _sumFrom, _toldFrom;
            private int _w, _h;
            private const string OverText = "Texture2D<float4> T : register(t0); float4 PSOver(float4 p : SV_Position) : SV_Target { return T.Load(int3(p.xy, 0)); }";

            public StandsTest(Device device)
            {
                _on = device;
                PixelShader Built(string text, string entry) { using (ShaderBin.Built one = ShaderBin.Compile(text, entry, "ps_5_0")) return new PixelShader(device, one.Bytecode); }
                _was = Built(GustText + StandsTestText, "PSStandsBlown");
                _is = Built(GustStandsText + StandsTestText, "PSStandsBlown");
                // (For finding what the walk's time goes on: other texts of it, "name|this=>>that@@this=>>that;;name|...", timed beside it.)
                foreach (string one in TestStandsTried.Split(new[] { ";;" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string text = GustStandsText.Replace("\r\n", "\n");
                    foreach (string edit in one.Substring(one.IndexOf('|') + 1).Split(new[] { "@@" }, StringSplitOptions.None))
                    {
                        string[] ab = edit.Split(new[] { "=>>" }, StringSplitOptions.None);
                        if (!text.Contains(ab[0]))
                            throw new InvalidOperationException("not in the text: " + ab[0]);
                        text = text.Replace(ab[0], ab[1]);
                    }

                    _tried.Add((one.Substring(0, one.IndexOf('|')), Built(text + StandsTestText, "PSStandsBlown")));
                }

                _toldWas = Built(GustText + StandsTestText, "PSStandsTold");
                _toldIs = Built(GustStandsText + StandsTestText, "PSStandsTold");
                _overIt = Built(OverText, "PSOver");
                _light = new Buffer(device, new BufferDescription(32, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                BlendStateDescription b = BlendStateDescription.Default();
                b.RenderTarget[0].IsBlendEnabled = true;
                b.RenderTarget[0].SourceBlend = b.RenderTarget[0].DestinationBlend = b.RenderTarget[0].SourceAlphaBlend = b.RenderTarget[0].DestinationAlphaBlend = BlendOption.One;
                b.RenderTarget[0].BlendOperation = b.RenderTarget[0].AlphaBlendOperation = BlendOperation.Add;
                _adds = new BlendState(device, b);
                b.RenderTarget[0].DestinationBlend = b.RenderTarget[0].DestinationAlphaBlend = BlendOption.InverseSourceAlpha;
                _over = new BlendState(device, b);
            }

            private void Sized(int w, int h)
            {
                if (_w == w && _h == h)
                    return;
                Let();
                _w = w;
                _h = h;
                Target(_on, w, h, Format.R16G16B16A16_Float, out _sum, out _sumInto, out _sumFrom);
                Target(_on, w, h, Format.R16G16B16A16_Float, out _told, out _toldInto, out _toldFrom);
            }

            private Constants Numbers(SnowFrame snow, float tanX, float tanY, float near, Vector3 windAlong, float speed, double seconds, float strength, float eyeOver, int turn)
            {
                Constants data = _testData;
                Vector3 ahead = Vector3.Normalize(Vector3.TransformNormal(new Vector3(0f, 0f, -1f), Matrix.Transpose(snow.View))), right = Vector3.TransformNormal(new Vector3(1f, 0f, 0f), Matrix.Transpose(snow.View));
                Vector3 above = Vector3.Cross(right, ahead);
                data.Planet = new Vector4((Vector3)(snow.Middle - snow.Camera), 59000f);
                data.Ground.X = 50000f;
                data.FarOff.Y = 0f;
                data.Sun = new Vector4(snow.Sun, data.Sun.W);
                data.Right = new Vector4(right, data.Right.W);
                data.Up = new Vector4(above, data.Up.W);
                data.Back = new Vector4(-ahead, data.Back.W);
                data.Shift = new Vector4(0f, 0f, data.Shift.Z, data.Shift.W);
                data.Lens = new Vector4(tanX, tanY, 0f, near);
                Resolved use = Resolved.Now;
                data.Drifty = new Vector4(1f, use.SnowDriftHeight, use.SnowDriftWind, use.SnowDriftFar);
                data.DriftMore = new Vector4(eyeOver, speed, use.SnowDriftLikely, use.SnowDriftWhite);
                data.NearAt = new Vector4((Vector3)(snow.Origin - snow.Camera), NearGround.Side * NearGround.Cell * 0.5f);
                data.NearEast = new Vector4(snow.East, (float)(snow.Origin - snow.Middle).Length());
                data.NearNorth = new Vector4(snow.North, use.SnowDriftBright);
                data.FallsSide = new Vector4(snow.East, data.FallsSide.W);
                data.FallsNorth = new Vector4(snow.North, data.FallsNorth.W);
                data.FallsUp = new Vector4(snow.Up, data.FallsUp.W);
                data.TuneC.W = 0f;
                data.TuneD.Y = turn;
                data.Drifty.X = 1f;
                Gusts.Put((Vector3D)windAlong * (speed * seconds), strength);
                Gusts.PutSmall(snow.Camera, windAlong * speed, snow.Up, seconds, strength > 0f ? 1f : 0f);
                data.Gusty = new Vector4(Gusts.DriftWrapped(Gusts.Wrap), strength);
                data.HerePos = new Vector4(Gusts.Wrapped(snow.Camera, Gusts.Wrap), 0f);
                data.GustSmall = Gusts.SmallHere;
                data.GustAlong = Gusts.SmallAlong;
                data.GustUp = Gusts.SmallUp;
                return data;
            }

            /// <summary>The survey as the game has it: one height for each 12.5 metres, taken where that square's middle is.</summary>
            public void Survey(DeviceContext c, SnowFrame snow, Func<float, float, float> ground)
            {
                int side = NearGround.Side;
                var cells = new Vector4[2 * side * side];
                double level = (snow.Origin - snow.Middle).Length();
                for (int y = 0; y < side; y++)
                    for (int x = 0; x < side; x++)
                    {
                        float e = (x + 0.5f - side / 2) * NearGround.Cell, n = (y + 0.5f - side / 2) * NearGround.Cell;
                        double high = (snow.Out(new Vector3(e, n, ground(e, n))) - snow.Middle).Length() - level;
                        cells[y * side + x] = cells[(y + side) * side + x] = new Vector4((float)high, 1f, 0f, 0f);
                    }

                c.UpdateSubresource(cells, _near, 0, side * 16);
            }

            private void Set(DeviceContext c, bool stands, ShaderResourceView depth, Constants data, StandsLight light)
            {
                c.ClearState();
                c.UpdateSubresource(ref data, _constants);
                c.UpdateSubresource(ref light, _light);
                c.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
                c.Rasterizer.State = _raster;
                c.OutputMerger.SetDepthStencilState(_noDepth);
                SmallBind(c);
                c.PixelShader.SetConstantBuffer(6, _light);
                c.PixelShader.SetShaderResource(1, depth);
                if (stands)
                    SnowDeepStands.Bind(c.PixelShader, true);
            }

            /// <summary>The blown snow laid over a picture. `goes`: over how many turns of its dice it is brought to its mean, as the frames of the game do it.</summary>
            public void Over(DeviceContext c, bool stands, SnowFrame snow, ShaderResourceView depth, RenderTargetView into, int w, int h, float tanX, float tanY, float near, Vector3 windAlong, float speed, double seconds, float strength, float eyeOver, Vector3 beam, Vector3 round, int goes, PixelShader by = null)
            {
                Sized(w, h);
                c.ClearRenderTargetView(_sumInto, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 0f));
                for (int n = 0; n < goes; n++)
                {
                    Constants data = Numbers(snow, tanX, tanY, near, windAlong, speed, seconds, strength, eyeOver, n);
                    Set(c, stands, depth, data, new StandsLight { Beam = new Vector4(beam, 1f / goes), Round = new Vector4(round, 0f) });
                    c.OutputMerger.SetRenderTargets(_sumInto);
                    c.OutputMerger.SetBlendState(_adds);
                    c.Rasterizer.SetViewport(0, 0, w, h);
                    c.PixelShader.Set(by ?? (stands ? _is : _was));
                    c.Draw(3, 0);
                }

                if (into == null)
                    return;
                c.ClearState();
                c.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
                c.Rasterizer.State = _raster;
                c.OutputMerger.SetDepthStencilState(_noDepth);
                c.VertexShader.Set(_vs);
                c.OutputMerger.SetRenderTargets(into);
                c.OutputMerger.SetBlendState(_over);
                c.Rasterizer.SetViewport(0, 0, w, h);
                c.PixelShader.Set(_overIt);
                c.PixelShader.SetShaderResource(0, _sumFrom);
                c.Draw(3, 0);
                c.ClearState();
            }

            public float[] Sum(DeviceContext c) => SmallRead(_on, c, _sum);

            /// <summary>What the sky's shaders go by at the places of the picture, `up` metres over what is seen there: metres over the snow, gain, metres off, how much blows there.</summary>
            public float[] Told(DeviceContext c, bool stands, SnowFrame snow, ShaderResourceView depth, int w, int h, float tanX, float tanY, float near, Vector3 windAlong, float speed, double seconds, float strength, float eyeOver, float up)
            {
                Sized(w, h);
                Set(c, stands, depth, Numbers(snow, tanX, tanY, near, windAlong, speed, seconds, strength, eyeOver, 0), new StandsLight { Beam = new Vector4(0f, 0f, 0f, up) });
                c.OutputMerger.SetBlendState(null);
                c.OutputMerger.SetRenderTargets(_toldInto);
                c.Rasterizer.SetViewport(0, 0, w, h);
                c.PixelShader.Set(stands ? _toldIs : _toldWas);
                c.Draw(3, 0);
                c.ClearState();
                return SmallRead(_on, c, _told);
            }

            /// <summary>What one frame of the walk takes on the card, by both ways, milliseconds: at as many places as the game walks it (a picture of 3840 x 2160: 640 x 360 with "Rain volume detail" at its top, CloudDrawNear.RainSized).</summary>
            public (double Was, double Is, double Map) Times(DeviceContext c, SnowFrame snow, ShaderResourceView depth, float tanX, float tanY, float near, Vector3 windAlong, float speed, double seconds, float strength, float eyeOver, int w, int h)
            {
                double Of(bool stands, PixelShader by = null)
                {
                    Sized(w, h);
                    Set(c, stands, depth, Numbers(snow, tanX, tanY, near, windAlong, speed, seconds, strength, eyeOver, 0), new StandsLight { Beam = new Vector4(1f, 1f, 1f, 1f) });
                    c.OutputMerger.SetBlendState(null);
                    c.OutputMerger.SetRenderTargets(_sumInto);
                    c.Rasterizer.SetViewport(0, 0, w, h);
                    c.PixelShader.Set(by ?? (stands ? _is : _was));
                    LightCheck.Timed(_on, 20, () => c.Draw(3, 0), null);
                    return LightCheck.Timed(_on, 120, () => c.Draw(3, 0), null);
                }

                // (Turn and turn about: the card's clock wanders.)
                var was = new List<double>();
                var now = new List<double>();
                var map = new List<double>();
                for (int n = 0; n < 5; n++)
                {
                    was.Add(Of(false));
                    now.Add(Of(true));
                    c.ClearState();
                    map.Add(LightCheck.Timed(_on, 60, () => { SnowDeepStands.Begin(c); SnowDeepStands.Run(_on, c); }, null));
                }

                foreach ((string name, PixelShader with) in _tried)
                {
                    var one = new List<double>();
                    for (int n = 0; n < 3; n++)
                        one.Add(Of(true, with));
                    one.Sort();
                    TestSplashSaid += "    " + w + " wide, " + name + ": " + one[1].ToString("0.0000", CultureInfo.InvariantCulture) + "\n";
                }

                double Middle(List<double> of) { of.Sort(); return of[of.Count / 2]; }
                c.ClearState();
                return (Middle(was), Middle(now), Middle(map));
            }

            /// <summary>The map of what falls and blows round the camera (PSRainMap), by both ways, and what it takes on the card.</summary>
            public (float[] Map, double Took) Flakes(DeviceContext c, bool stands, SnowFrame snow, ShaderResourceView depth, float tanX, float tanY, float near, Vector3 windAlong, float speed, double seconds, float strength, float eyeOver)
            {
                Sized(384, 384);
                PixelShader by = _rainMapShader, made = null;
                if (stands)
                    using (ShaderBin.Built built = ShaderBin.Compile(GustStandsText, "PSRainMap", "ps_5_0"))
                        by = made = new PixelShader(_on, built.Bytecode);
                Set(c, stands, depth, Numbers(snow, tanX, tanY, near, windAlong, speed, seconds, strength, eyeOver, 0), default);
                c.OutputMerger.SetBlendState(null);
                c.OutputMerger.SetRenderTargets(_toldInto);
                c.Rasterizer.SetViewport(0, 0, 384, 384);
                c.PixelShader.Set(by);
                double took = LightCheck.Timed(_on, 200, () => c.Draw(3, 0), null);
                c.ClearState();
                float[] map = SmallRead(_on, c, _told);
                made?.Dispose();
                return (map, took);
            }

            public static float FlakesReach => Math.Max(_testData.FallsAt.W, 100f) * 2.5f;

            private void Let()
            {
                foreach (IDisposable one in new IDisposable[] { _sum, _sumInto, _sumFrom, _told, _toldInto, _toldFrom })
                    one?.Dispose();
            }

            public void Dispose()
            {
                Let();
                foreach (IDisposable one in new IDisposable[] { _was, _is, _toldWas, _toldIs, _overIt, _light, _adds, _over })
                    one?.Dispose();
            }
        }

        private static void TestStandsRun(Device device)
        {
            try
            {
                string Text(string name) => File.ReadAllText(Path.Combine(TestStandsShaders, name));
                string[] size = TestStandsSize.Split('x');
                OverlayCheck.TestDevice = device;
                bool right = OverlayCheck.Snow3D(Text("OverlayStub.hlsl"), Text("SnowDeep.hlsl") + Text("Snow3dSheetTest.hlsl"), Text("Overlay.hlsli"), TestStandsSettings, TestStandsContent,
                    "blown-" + TestStandsWhat, TestStandsViews, TestStandsSkies, TestStandsDepths, int.Parse(size[0]), int.Parse(size[1]), TestHardware > 0f, TestSplashOut, line => { TestSplashSaid += line + "\n"; Console.Out.WriteLine(line); });
                TestSplashSaid += right ? "STANDS RIGHT\n" : "FAULT\n";
            }
            catch (Exception ex) { TestSplashSaid += "FAULT " + ex + "\n"; }
            finally { OverlayCheck.TestDevice = null; }
        }

        public static string TestStandsContent = "", TestStandsTried = "";
    }

    internal static unsafe partial class OverlayCheck
    {
        /// <summary>The card's device to draw with, if another trial has one (Sky.TestStandsRun).</summary>
        internal static Device TestDevice;

        // One place to stand, one sky, one depth. `lit`: the finished picture without any blown snow.
        private static bool Blown(string what, Device device, DeviceContext c, Stand stand, Snowy sky, float depth, SnowFrame snow, View view, MatrixD look, float near, float bearing, Func<float, float, float> ground, Paper lit, ShaderResourceView depthFrom, float[] depths,
            int wide, int high, ref float bright, string folder, Action<string> say)
        {
            string F(double v, string form) => v.ToString(form, CultureInfo.InvariantCulture);
            var way = new Vector2((float)Math.Sin(bearing * Math.PI / 180.0), (float)Math.Cos(bearing * Math.PI / 180.0));
            Vector3 along = World(new Vector3(way, 0f));
            float eyeOver = snow.Eye.Z - ground(snow.Eye.X, snow.Eye.Y);
            Vector3 round = (sky.Horizon * 0.6f + sky.Zenith * 0.4f) + (sky.Beam * Math.Max(sky.Sun.Z, 0f) + sky.Zenith) * 0.4f;
            bool right = true;
            string name = stand.Name + "-" + sky.Name + "-" + F(100f * depth, "0") + "cm";
            SnowDeepStands.TestWind = way;
            using (var test = new Sky.StandsTest(device))
            using (var plain = new Paper(device, wide, high, lit.Picture.Description.Format))      // (the same format: a copy between two is not made, and nothing says so)
            {
                test.Survey(c, snow, ground);
                c.ClearState();
                SnowDeepStands.Begin(c);
                if (!SnowDeepStands.Run(device, c))
                    throw new InvalidOperationException("there is no picture of the snow's height: " + SnowDeepDraw.Status);
                c.CopyResource(lit.Picture, plain.Picture);
                if (bright == 0f)
                    bright = Exposure(LightCheck.Read(device, lit.Picture, wide, high), depths, sky.Key);
                float speed = Sky.TestStandsWind, strong = Sky.TestStandsStrength;
                void Over(bool stands, double seconds, int goes) => test.Over(c, stands, snow, depthFrom, lit.Into, wide, high, view.TanX, view.TanY, near, along, speed, seconds, strong, eyeOver, sky.Beam, round, goes);
                if (what == "blown-pictures")
                {
                    Shown(LightCheck.Read(device, lit.Picture, wide, high), depths, sky, look, view, near, bright, wide, high, Path.Combine(folder, name + "-0-none.png"));
                    foreach (bool stands in new[] { false, true })
                    {
                        c.CopyResource(plain.Picture, lit.Picture);
                        Over(stands, Sky.TestStandsSecond, (int)Sky.TestStandsMean);
                        float[] sum = test.Sum(c);
                        double hides = 0.0;
                        int broken = 0;
                        for (int n = 3; n < sum.Length; n += 4)
                        {
                            hides += sum[n];
                            broken += sum[n] >= 0f && sum[n] <= 1.01f ? 0 : 1;
                        }

                        right &= broken == 0;
                        var grey = new byte[wide * high * 4];
                        for (int n = 0; n < sum.Length; n++)
                            grey[n] = (byte)(255f * MathHelper.Clamp(sum[n | 3], 0f, 1f));
                        Keep(grey, wide, high, Path.Combine(folder, name + (stands ? "-2-now" : "-1-before") + "-hides.png"));
                        Shown(LightCheck.Read(device, lit.Picture, wide, high), depths, sky, look, view, near, bright, wide, high, Path.Combine(folder, name + (stands ? "-2-now.png" : "-1-before.png")));
                        say("  " + name + (stands ? ", by the snow's own height" : ", by the survey") + ": hides " + F(400.0 * hides / sum.Length, "0.00") + " % of the picture; " + broken + " places out of range");
                    }
                }
                else if (what == "blown-unrest")
                {
                    // How restless one frame's rays are: one turn of the dice against the mean of thirty-two, for the walk as it was, as it is, and the other texts asked for.
                    void Of(string text, bool stands, PixelShader by)
                    {
                        void Take(int goes) => test.Over(c, stands, snow, depthFrom, null, wide, high, view.TanX, view.TanY, near, along, speed, Sky.TestStandsSecond, strong, eyeOver, sky.Beam, round, goes, by);
                        Take(32);
                        float[] sum = test.Sum(c);
                        Take(1);
                        float[] one = test.Sum(c);
                        double off = 0.0, mean = 0.0;
                        for (int n = 3; n < sum.Length; n += 4)
                        {
                            off += (one[n] - sum[n]) * (one[n] - sum[n]);
                            mean += sum[n];
                        }

                        say("  " + name + ", " + text + ": off the mean by " + F(100.0 * Math.Sqrt(4.0 * off / sum.Length), "0.000") + " % of white (root of the mean square), of a mean of " + F(400.0 * mean / sum.Length, "0.00"));
                    }

                    Of("by the survey", false, null);
                    Of("by the snow's own height", true, null);
                    foreach ((string text, PixelShader by) in test.Tried)
                        Of(text, true, by);
                }
                else if (what == "blown-flakes")
                {
                    // The flakes seen flying in the blown snow go by a flat map at the camera's height: how high that is over the snow at each place. (The map's own two ways, over the trial's ground.)
                    var was = test.Flakes(c, false, snow, depthFrom, view.TanX, view.TanY, near, along, speed, Sky.TestStandsSecond, strong, eyeOver);
                    var now = test.Flakes(c, true, snow, depthFrom, view.TanX, view.TanY, near, along, speed, Sky.TestStandsSecond, strong, eyeOver);
                    float reach = Sky.StandsTest.FlakesReach, near0 = 0f, far0 = 0f, most = 0f;
                    int here = 0, off = 0, bad = 0;
                    for (int y = 0; y < 384; y++)
                        for (int x = 0; x < 384; x++)
                        {
                            int n = 4 * (y * 384 + x);
                            float away = new Vector2((x + 0.5f) / 192f - 1f, (y + 0.5f) / 192f - 1f).Length() * reach, less = was.Map[n + 2] - now.Map[n + 2];
                            bad += float.IsNaN(now.Map[n + 2]) || float.IsNaN(now.Map[n + 1]) || float.IsNaN(now.Map[n + 3]) ? 1 : 0;
                            if (away < 20f) { near0 += less; here++; }
                            if (away > 125f) { most = Math.Max(most, Math.Abs(less)); off++; far0 += now.Map[n + 1]; }
                        }

                    say("  " + name + ", the map for the flakes: within 20 m the camera's height is " + F(near0 / Math.Max(here, 1), "0.000") + " m less over the snow than it was over the survey's ground; from 125 m on (" + off + " places) it differs by at most " + F(most, "0.0000")
                        + "; not a number: " + bad + "; it takes " + F(was.Took, "0.0000") + " ms before and " + F(now.Took, "0.0000") + " now");
                    right &= bad == 0 && most == 0f && near0 / Math.Max(here, 1) > 0.5f * depth;
                }
                else if (what == "blown-told")
                {
                    // What the walk goes by, at what is seen: by the snow's own height a place on the sheet is no metres over it, wherever the sheet stands; near and far, and in between no step.
                    foreach (bool stands in new[] { false, true })
                    {
                        float[] told = test.Told(c, stands, snow, depthFrom, wide, high, view.TanX, view.TanY, near, along, speed, Sky.TestStandsSecond, strong, eyeOver, 0f);
                        var parts = new List<string>();
                        float[] ends = { 0f, 5f, 15f, 40f, 70f, 110f, 200f };
                        for (int e = 0; e + 1 < ends.Length; e++)
                        {
                            var off = new List<float>();
                            for (int n = 0; n < told.Length; n += 4)
                                if (told[n + 2] >= ends[e] && told[n + 2] < ends[e + 1] && told[n] < 1e5f && depths[n / 4] > 0f)
                                    off.Add(told[n]);
                            if (off.Count < 50)
                                continue;
                            off.Sort();
                            parts.Add(F(ends[e], "0") + "-" + F(ends[e + 1], "0") + " m: middle " + F(off[off.Count / 2], "0.000") + ", nine in ten between " + F(off[off.Count / 20], "0.000") + " and " + F(off[off.Count * 19 / 20], "0.000"));
                            // (Walls and the ship stand over the snow, and are among them: only the middle is held to anything, and where walls are more than half of what is seen, that a quarter of it is within 2 cm.)
                            if (stands && ends[e] < 40f)
                                right &= Math.Abs(off[off.Count / 2]) < 0.06f || off.FindAll(o => Math.Abs(o) < 0.02f).Count > 0.25f * off.Count;
                        }

                        say("  " + name + ": what is seen is so far over what the blown snow " + (stands ? "now " : "before ") + "takes for its ground: " + string.Join("; ", parts));
                    }

                    // And the processor's own asking against the card's, where the camera stands.
                    float over = 0f, share = 0f, wake = 0f, gain = 0f;
                    for (int n = 0; n < 50 && share <= 0f; n++)
                    {
                        c.Flush();
                        System.Threading.Thread.Sleep(5);
                        SnowDeepStands.Begin(c);
                        SnowDeepStands.Run(device, c);
                        over = SnowDeepStands.Over(snow.Camera, out share, out wake, out gain);
                    }

                    say("  " + name + ": the camera stands " + F(eyeOver, "0.000") + " m over the ground and, as the processor is told, " + F(over, "0.000") + " over the snow (share " + F(share, "0.00") + ", wake " + F(wake, "0.00") + ", gain " + F(gain, "0.00") + ")");
                    right &= share > 0.9f && over > 0f && over < eyeOver + 0.05f;
                }
                else if (what == "blown-times")
                {
                    foreach (Vector2I at in new[] { new Vector2I(640, 360) })
                    {
                        var took = test.Times(c, snow, depthFrom, view.TanX, view.TanY, near, along, speed, Sky.TestStandsSecond, strong, eyeOver, at.X, at.Y);
                        say("  " + name + ", the walk at " + at.X + " x " + at.Y + ": before " + F(took.Was, "0.0000") + " ms, now " + F(took.Is, "0.0000") + "; the picture of the snow's height " + F(took.Map, "0.0000") + "; together more by " + F(took.Is - took.Was + took.Map, "0.0000"));
                    }
                }
                else
                {
                    Vector3[] without = LightCheck.Read(device, lit.Picture, wide, high);
                    for (int n = 0; n < (int)Sky.TestStandsFrames; n++)
                    {
                        c.CopyResource(plain.Picture, lit.Picture);
                        if (n == 1)
                        {
                            // (That each frame begins with the picture without blown snow, not with the frame before.)
                            Vector3[] first = LightCheck.Read(device, lit.Picture, wide, high);
                            double worst = 0.0;
                            for (int k = 0; k < first.Length; k++)
                                worst = Math.Max(worst, (first[k] - without[k]).Length());
                            say("  " + name + ": the second frame begins with the plain picture, off by at most " + F(worst, "0.0000"));
                            right &= worst == 0.0;
                        }

                        Over(what != "blown-filmbefore", Sky.TestStandsSecond + n / 30.0, (int)Sky.TestStandsMean);
                        Shown(LightCheck.Read(device, lit.Picture, wide, high), depths, sky, look, view, near, bright, wide, high, Path.Combine(folder, name + "-" + n.ToString("0000", CultureInfo.InvariantCulture) + ".png"));
                    }
                }
            }

            return right;
        }
    }
}
