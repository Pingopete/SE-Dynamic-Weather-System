using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The shaders' side of FallsCheck: what they make of the rain at a few hundred places, beside what the processor makes of it.
    // Only for outside the game. (The shader that asks them is put behind the sky's own text here, so that the sky's own shaders
    // stay as they are kept.)
    internal static unsafe partial class Sky
    {
        /// <summary>For tools\falls-check.ps1: over 0, a picture outside the game goes no further than the maps of the new cloud, and the shaders are asked there how hard it rains at many places (FallsSaid).</summary>
        public static float TestRainAgree = 0f;

        /// <summary>What the shaders said beside what the processor says.</summary>
        internal sealed class FallsTold
        {
            /// <summary>So many metres the edge of the rain may be off near by.</summary>
            public const float EdgeMost = 40f;

            internal sealed class Group
            {
                public int Places, Wet, Over, Edge;         // Over: how many are further apart than 0.15; Edge: of those near by, how many stand beside an edge, and are not counted in Over
                public double Mean, Worst, MeanAir, WorstAir, EdgeOff;
            }

            public readonly Group Near = new Group(), Far = new Group();
            public float GustError;
            public Vector2 FootError;
            public int Storms;
            public double StormsOff;
            public readonly List<string> Lines = new List<string>();
        }

        internal static FallsTold FallsSaid;

        /// <summary>For the checks: has the sky count as drawn, so that rain can be asked for.</summary>
        internal static void TellRainPlanet()
        {
            _rainKnown = true;
            if (_puffMaking == null)
                _puffMaking = Task.Run(() => MakePuff(PuffSide));
            _puffMaking.Wait();
        }

        // Asked at a place (from the planet's middle): how hard it rains out of the cloud over it, and how much cloud, shower and steady rain the maps have there; then how hard it
        // rains at the place itself, out of the cloud that what falls there set out from, how far off that is, and which square of the maps it was read from.
        private const string FallsText = @"
Texture2D<float4> FallsAt : register(t101);
struct FallsTold { float4 one : SV_Target0; float4 two : SV_Target1; };
FallsTold PSFallsCheck(VOut i)
{
    FallsTold o;
    float3 at = FallsAt.Load(int3(int2(i.pos.xy), 0)).xyz;
    Spot s = SpotOf(at);
    float2 uv = 0.5 + 0.5 * s.m / s.half;
    float4 falls = CloudFloor.SampleLevel(Smooth, float3(uv, s.level * 4.0 + 2.0), 0);
    float shower = CloudSlices.SampleLevel(Smooth, float3(uv, SliceFirst(s.level) + SliceLayers(s.level)), 0).w;
    float over = CloudOver(uv, s.level, s.half, falls.xy);
    o.one = float4(Rains(at, 0.0), over, shower * over, falls.z);
    rainNearToo = true;
    float3 setOut, landing;
    float fallen, dries, snow;
    float rate = RainSetsOut(at, 0.0, setOut, fallen, dries, snow, landing);
    o.two = float4(RainIn(at, 0.0, 1.0, float3(0.0, 0.0, 0.0)) / 1.2e-3, rate, length(setOut - at), s.level);
    return o;
}

FallsTold PSFootCheck(VOut i)
{
    float3 at = FallsAt.Load(int3(int2(i.pos.xy), 0)).xyz, setOut, landing;
    float fallen, dries, snow, rate = RainSetsOut(at, 0.0, setOut, fallen, dries, snow, landing);
    FallsTold o;
    o.one = float4(landing - at, rate);
    o.two = 0.0;
    return o;
}

FallsTold PSGustCheck(VOut i)
{
    float3 p = FallsAt.Load(int3(int2(i.pos.xy), 0)).xyz;
    FallsTold o;
    o.one = float4(WsGustSignal(p), WsWindScale(p, 1.5), WsWindScale(p, 0.0), DriftBillow(p));
    o.two = float4(WsGustSignal(p, 0.25), WsGustSignal(p, 0.42), WsGustSignal(p, -0.5), 0.0);
    return o;
}
";

        private static float[] AskShaders(Device device, DeviceContext context, PixelShader shader, Vector3[] places)
        {
            const int wide = 64;
            int tall = (places.Length + wide - 1) / wide;
            var from = new Vector4[wide * tall];
            for (int n = 0; n < from.Length; n++)
                from[n] = new Vector4(places[Math.Min(n, places.Length - 1)], 1f);
            var flat = new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            };
            Texture2DDescription drawn = flat, read = flat;
            drawn.BindFlags = BindFlags.RenderTarget;
            read.Usage = ResourceUsage.Staging;
            read.BindFlags = BindFlags.None;
            read.CpuAccessFlags = CpuAccessFlags.Read;
            var told = new float[places.Length * 8];
            using (var at = new Texture2D(device, flat))
            using (var atView = new ShaderResourceView(device, at))
            using (var one = new Texture2D(device, drawn))
            using (var oneTarget = new RenderTargetView(device, one))
            using (var two = new Texture2D(device, drawn))
            using (var twoTarget = new RenderTargetView(device, two))
            using (var back = new Texture2D(device, read))
            {
                context.UpdateSubresource(from, at, 0, wide * 16);
                context.OutputMerger.SetRenderTargets((DepthStencilView)null, oneTarget, twoTarget);
                context.Rasterizer.SetViewport(0, 0, wide, tall);
                context.PixelShader.Set(shader);
                context.PixelShader.SetShaderResource(0, _mapView);
                context.PixelShader.SetShaderResource(2, _puffView);
                context.PixelShader.SetShaderResource(9, _liftView);
                context.PixelShader.SetShaderResource(10, _blueView);
                context.PixelShader.SetShaderResource(26, _keptView);
                context.PixelShader.SetShaderResource(27, _nearView);
                context.PixelShader.SetShaderResource(101, atView);
                context.Draw(3, 0);
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                context.PixelShader.SetShaderResource(101, null);
                for (int part = 0; part < 2; part++)
                {
                    context.CopyResource(part == 0 ? one : two, back);
                    SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    for (int n = 0; n < places.Length; n++)
                    {
                        float* pixel = (float*)((byte*)box.DataPointer + n / wide * box.RowPitch) + n % wide * 4;
                        for (int k = 0; k < 4; k++)
                            told[n * 8 + part * 4 + k] = pixel[k];
                    }

                    context.UnmapSubresource(back, 0);
                }
            }

            return told;
        }

        // How far to one side of a place the processor has what is drawn at it, out of the cloud and near the ground, metres. A thousand million: nowhere within reach.
        private static float EdgeOff(Resolved use, Vector3 way, float low, double clock, float drawn, float near)
        {
            for (float far = 5f; far <= FallsTold.EdgeMost; far += 5f)
            {
                bool cloud = false, ground = false;
                for (int n = 0; n < 16; n++)
                {
                    float turn = n * MathHelper.TwoPi / 16f;
                    Vector3 beside = Vector3.Normalize(way + (Conditions.East(way) * (float)Math.Cos(turn) + Conditions.North(way) * (float)Math.Sin(turn)) * (far / low));
                    CloudAsk.Over(beside, out CloudHere over);
                    cloud |= Math.Abs(NewRains(use, over, beside * low, Conditions.Along(beside, over.Air.WindE, over.Air.WindN), clock, 0f) - drawn) <= 0.15f;
                    NewRainAt((Vector3D)beside * (low + 60.0), out float falls);
                    ground |= Math.Abs(falls - near) <= 0.15f;
                }

                if (cloud && ground)
                    return far;
            }

            return 1e9f;
        }

        // Sample both signs and either side of the repeat in the real shader.
        private static float GustError(Device device, DeviceContext context, string text)
        {
            var places = new Vector3[256];
            for (int n = 0; n < places.Length; n++)
                places[n] = new Vector3(4096f + (n - 128) * 0.25f, n * 37.25f - 4608f, -n * 17.5f);
            using (ShaderBin.Built built = ShaderBin.Compile(text, "PSGustCheck", "ps_5_0"))
            using (var shader = new PixelShader(device, built.Bytecode))
            {
                float[] got = AskShaders(device, context, shader, places);
                float worst = 0f;
                for (int n = 0; n < places.Length; n++)
                {
                    Vector3 p = places[n];
                    float signal = Gusts.Signal(p);
                    worst = Math.Max(worst, Math.Abs(got[n * 8] - signal));
                    worst = Math.Max(worst, Math.Abs(got[n * 8 + 1] - Math.Max(0.1f, 1f + 1.5f * signal)));
                    worst = Math.Max(worst, Math.Abs(got[n * 8 + 2] - 1f));
                    worst = Math.Max(worst, Math.Abs(got[n * 8 + 3] - Gusts.Billow(p)));
                    worst = Math.Max(worst, Math.Abs(got[n * 8 + 4] - Gusts.LocalSignal(p, 0.25f)));
                    worst = Math.Max(worst, Math.Abs(got[n * 8 + 5] - Gusts.LocalSignal(p, 0.42f)));
                    worst = Math.Max(worst, Math.Abs(got[n * 8 + 6] - Gusts.LocalSignal(p, -0.5f)));
                }
                return worst;
            }
        }

        // How far the foot of a curtain of rain, as the processor has it for the splashes (Foot), is from where the shader has it, metres: on the mean and at the most.
        private static Vector2 FootError(Device device, DeviceContext context, string text, Resolved use, Vector3[] places)
        {
            using (ShaderBin.Built built = ShaderBin.Compile(text, "PSFootCheck", "ps_5_0"))
            using (var shader = new PixelShader(device, built.Bytecode))
            {
                float[] got = AskShaders(device, context, shader, places);
                float sum = 0f, worst = 0f;
                int many = 0;
                for (int n = 0; n < places.Length; n++)
                {
                    if (got[n * 8] == 0f && got[n * 8 + 1] == 0f && got[n * 8 + 2] == 0f || !FallsFrom(use, (Vector3D)places[n], out Falling falls))
                        continue;       // (over the cloud there is none)
                    float off = (Landing(use, ref falls) - new Vector3(got[n * 8], got[n * 8 + 1], got[n * 8 + 2])).Length();
                    sum += off;
                    worst = Math.Max(worst, off);
                    many++;
                }

                return many > 0 ? new Vector2(sum / many, worst) : new Vector2(-1f, -1f);
            }
        }

        // (Called by Picture once the maps are drawn.) `camera`: from the planet's middle, which is where the world's is here.
        private static string FallsRun(Device device, DeviceContext context, Vector3D camera, float low)
        {
            FallsSaid = null;
            string text = NewText + FallsText;
            string unbuilt = ShaderBin.CompileEach(new List<string[]> { new[] { text, "PSFallsCheck", "ps_5_0" } });
            if (unbuilt != null)
                return "the check's shader did not build: " + unbuilt;
            TellRainPlanet();
            Resolved use = Resolved.Now;
            var told = new FallsTold { GustError = GustError(device, context, text) };
            using (ShaderBin.Built built = ShaderBin.Compile(text, "PSFallsCheck", "ps_5_0"))
            using (var shader = new PixelShader(device, built.Bytecode))
            {
                Vector3 foot = (Vector3)Vector3D.Normalize(camera);
                var dice = new Random(11);
                var raining = new List<Cell>();
                var rainingAll = new List<Cell>();
                double clock;
                using (ConditionsView view = Conditions.Take())
                    clock = view.Clock;
                CloudInterval now = CloudCells.Now;
                using (now.Read())
                    for (int kind = 1; kind < 3; kind++)
                        for (int n = 0; n < Math.Min(now.A.Count[kind], now.B.Count[kind]); n++)
                        {
                            Cell one = now.At(kind, n, clock);
                            if (one.Rain > 0.05f && one.Radius > 60f)
                            {
                                rainingAll.Add(one);
                                if ((one.Way - foot).Length() * low < 14000f)
                                    raining.Add(one);
                            }
                        }

                // Two hundred places within five kilometres, which is where the processor is asked in the game, and two hundred more out to fourteen. Half of each are under and beside what showers there are.
                const int each = 200, many = 2 * each;
                const float near5 = 5000f, far14 = 14000f;
                var ways = new Vector3[many];
                for (int n = 0; n < many; n++)
                {
                    float from = n < each ? 0f : near5, to = n < each ? near5 : far14;
                    List<Cell> here = raining.Where(cell => Math.Abs((cell.Way - foot).Length() * low - 0.5f * (from + to)) < 0.5f * (to - from) + cell.Radius).ToList();
                    for (int tries = 0; tries < 200; tries++)
                    {
                        Vector3 middle = foot;
                        float far = to * (float)Math.Sqrt(dice.NextDouble()), turn = (float)(dice.NextDouble() * Math.PI * 2.0);
                        if (n % 2 == 0 && here.Count > 0)
                        {
                            Cell one = here[(n / 2 + tries) % here.Count];
                            middle = one.Way;
                            far = 1.6f * one.Radius * (float)Math.Sqrt(dice.NextDouble());
                        }

                        ways[n] = Vector3.Normalize(middle + (Conditions.East(middle) * (float)Math.Cos(turn) + Conditions.North(middle) * (float)Math.Sin(turn)) * (far / low));
                        float off = (ways[n] - foot).Length() * low;
                        if (off >= from && off < to)
                            break;
                    }
                }

                float[] card = AskShaders(device, context, shader, ways.Select(way => way * (low + 60f)).ToArray());
                told.FootError = FootError(device, context, text, use, ways.Take(each).Select(way => way * (low + 60f)).ToArray());
                string worst = "", worstAir = "";
                double sumCard = 0.0, sumHere = 0.0, worstBy = 0.0, worstAirBy = 0.0;
                for (int n = 0; n < many; n++)
                {
                    CloudAsk.Over(ways[n], out CloudHere over);
                    float rate = NewRains(use, over, ways[n] * low, Conditions.Along(ways[n], over.Air.WindE, over.Air.WindN), clock, 0f);
                    NewRainAt((Vector3D)ways[n] * (low + 60.0), out float falls);
                    float drawn = card[n * 8], near = Sat(card[n * 8 + 4]);
                    double off = Math.Abs(rate - drawn), offAir = Math.Abs(falls - near);
                    FallsTold.Group group = n < each ? told.Near : told.Far;
                    group.Places++;
                    group.Wet += drawn > 0.02f ? 1 : 0;
                    group.Mean += off / each;
                    group.MeanAir += offAir / each;
                    group.Worst = Math.Max(group.Worst, off);
                    group.WorstAir = Math.Max(group.WorstAir, offAir);
                    float edge = offAir <= 0.15 && off <= 0.15 ? 0f : n < each ? EdgeOff(use, ways[n], low, clock, drawn, near) : 1e9f;
                    group.Over += edge > FallsTold.EdgeMost ? 1 : 0;
                    if (edge > 0f && edge <= FallsTold.EdgeMost)
                    {
                        group.Edge++;
                        group.EdgeOff = Math.Max(group.EdgeOff, edge);
                    }

                    sumCard += near / many;
                    sumHere += falls / many;
                    string about = string.Format(CultureInfo.InvariantCulture,
                        "{0:0.0} km off, square {1:0}: drawn {2:0.000}, processor {3:0.000}; cloud over it {4:0.00} and {5:0.00}, shower {6:0.00} and {7:0.00}, steady {8:0.00} and {9:0.00}, drizzle {10:0.00}; near the ground {11:0.000} and {12:0.000}, having set out as {13:0.000} {14:0} m off",
                        (ways[n] - foot).Length() * low / 1000f, card[n * 8 + 7], drawn, rate, card[n * 8 + 1], over.Under, card[n * 8 + 2], over.Shower, 0.6f * card[n * 8 + 3], CloudFalls.SteadyMost * over.Air.Steady, over.Air.Drizzle, near, falls, card[n * 8 + 5], card[n * 8 + 6]);
                    if (offAir > 0.15 || off > 0.15)
                        told.Lines.Add("far apart: " + about);
                    if (n < each && off > worstBy)
                    {
                        worstBy = off;
                        worst = about;
                    }

                    if (n < each && offAir > worstAirBy)
                    {
                        worstAirBy = offAir;
                        worstAir = about;
                    }
                }

                if (worst.Length > 0)
                    told.Lines.Add("worst near by, out of the cloud: " + worst);
                if (worstAir.Length > 0)
                    told.Lines.Add("worst near by, at the ground:    " + worstAir);
                told.Lines.Add(string.Format(CultureInfo.InvariantCulture, "mean rain near the ground at these places: drawn {0:0.0000}, processor {1:0.0000}", sumCard, sumHere));

                // Each shower's middle as it is drawn: a patch of places over it, and the middle of those that have more than half of the most there.
                // (Only those that stand by themselves: where two run together there is no telling whose rain it is, and a swell of a closed sheet is kilometres wide and has no middle to speak of.)
                // (Its neighbours are looked for among all the cells that rain, also those past fourteen kilometres: one just past that ring rains into the patch of one just inside it.)
                foreach (Cell one in raining.OrderByDescending(cell => cell.Rain * cell.Radius).Where(cell => cell.Filled < 0.5f && rainingAll.All(other => other.Way == cell.Way || (other.Way - cell.Way).Length() * low > 1.6f * cell.Radius + other.Radius)).Take(12))
                {
                    const int side = 40;
                    float half = 1.6f * one.Radius;
                    Vector3 east = Conditions.East(one.Way), north = Conditions.North(one.Way), middle = one.Way;
                    var spots = new Vector3[side * side];
                    for (int n = 0; n < spots.Length; n++)
                        spots[n] = Vector3.Normalize(middle + (east * ((n % side + 0.5f) / side * 2f - 1f) + north * ((n / side + 0.5f) / side * 2f - 1f)) * (half / low)) * low;
                    float[] there = AskShaders(device, context, shader, spots);
                    float most = 0f, weight = 0f;
                    for (int n = 0; n < spots.Length; n++)
                        most = Math.Max(most, there[n * 8 + 2]);
                    if (most < 0.04f)
                        continue;
                    Vector3 sum = Vector3.Zero;
                    for (int n = 0; n < spots.Length; n++)
                        if (there[n * 8 + 2] > 0.5f * most)
                        {
                            sum += spots[n] * there[n * 8 + 2];
                            weight += there[n * 8 + 2];
                        }

                    float apart = (Vector3.Normalize(sum / weight) - one.Way).Length() * low;
                    if (apart > 300f)
                        told.Lines.Add(string.Format(CultureInfo.InvariantCulture, "its middle is {0:0} m off: a cell of size {1}, {2:0.0} km away, {3:0} m wide and {4:0} m high, age {5:0.00}, rain {6:0.00} (drawn {7:0.00} at most), leaning {8:0.00}", apart, one.Kind,
                            (one.Way - foot).Length() * low / 1000f, one.Radius, one.Height, one.Age, one.Rain, most, one.Lean.Length()));
                    told.Storms++;
                    told.StormsOff = Math.Max(told.StormsOff, apart);
                }
            }

            FallsSaid = told;
            return "asked";
        }
    }
}
