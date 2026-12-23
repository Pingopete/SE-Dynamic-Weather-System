using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // More of the yard of Splashes.Test.cs: the gusts that pass over it, and how unlike each other the splashes are (tools\splash-check.ps1 -What vary+gusts+same, and for pictures spread+waves+field).
    internal static unsafe partial class Sky
    {
        private static Vector3 _yardFoot;                       // from the camera to the foot of the sheet of rain it is in
        private static float _yardHard = 1f, _yardSheets;       // how hard it rains but for the gusts, and how much they make of the rain on the map
        private static float[] _yardGusted;

        private static void YardCalm()
        {
            Gusts.Put(Vector3D.Zero, 0f);
            _yardFoot = Vector3.Zero;
            _yardHard = 1f;
            _yardSheets = 0f;
            _testShowerGusts = null;
            _yardSmall = 0f;
            _yardCarried = default;
            Gusts.PutSmall(Vector3D.Zero, Vector3.Zero, Vector3.Up, 0.0, 0f);
        }

        private static void YardBlows(ref Constants data, YardMoment now)
        {
            if (Gusts.Strength <= 0f)
                return;
            data.Gusty = new Vector4(Gusts.DriftWrapped(Gusts.Wrap), Gusts.Strength);
            data.HerePos = new Vector4(Gusts.Wrapped(now.Camera, Gusts.Wrap), 0f);
            if (_yardSmall <= 0f)
                return;
            // (The smallest gusts, as they are for this camera: SmallGusts.Test.cs.)
            YardPockets(now);
            data.GustSmall = Gusts.SmallHere;
            data.GustAlong = Gusts.SmallAlong;
            data.GustUp = Gusts.SmallUp;
        }

        // Where the gusts are asked for a place, `at` from the camera along the world's axes, as the sheets of rain have it: along its fall to the camera's height, and from there to the foot of the sheet.
        private static float YardGustAt(YardMoment now, Vector3 at)
        {
            float up = Vector3.Dot(at, _yardUp), lean = up * 0.9f * _testData.Rooms.Z;
            return Gusts.At(now.Camera + (Vector3D)(at - _yardUp * up - (_yardEast * _testData.Falls.X + _yardNorth * _testData.Falls.Y) * lean + _yardFoot));
        }

        // The card's map of the rain with the gusts' sheets in it, as RainIn puts them there.
        private static void YardSheets(Device device, DeviceContext context, Resolved use, YardMoment now, float hard, float sheets)
        {
            const int side = 384;
            float reach = Math.Max(_testData.FallsAt.W, 100f) * 2.5f;
            if (_yardGusted == null)
                _yardGusted = new float[side * side];
            Parallel.For(0, side, y =>
            {
                for (int x = 0; x < side; x++)
                    _yardGusted[x + y * side] = Math.Max(1f + sheets * Gusts.At(now.Camera + (Vector3D)(_yardEast * (((x + 0.5f) / side * 2f - 1f) * reach) + _yardNorth * (((y + 0.5f) / side * 2f - 1f) * reach) + _yardFoot)), 0f);
            });
            _testShowerGusts = _yardGusted;
            YardRain(device, context, use, hard);
            _testShowerGusts = null;
            _yardHard = hard;
            _yardSheets = sheets;
        }

        // The splashes' own chances, as the shader has them (SplashOwn, SplashLarge, DropChance).
        private static uint[] YardChance(uint x, uint y, uint z, uint w)
        {
            unchecked
            {
                x = x * 1664525u + 1013904223u; y = y * 1664525u + 1013904223u; z = z * 1664525u + 1013904223u; w = w * 1664525u + 1013904223u;
                x += y * w; y += z * x; z += x * y; w += y * z;
                x ^= x >> 16; y ^= y >> 16; z ^= z >> 16; w ^= w >> 16;
                x += y * w; y += z * x; z += x * y; w += y * z;
                return new[] { x, y, z, w };
            }
        }

        private static double YardShown(int place, Splashes.One one, double vary) => 1.0 + vary * (2.0 * (YardChance((uint)place, (uint)BitConverter.ToInt32(BitConverter.GetBytes(one.Born), 0), one.Kind, 0x6D2B79F5u)[0] >> 8) / 16777216.0 - 1.0);

        private static double YardLarge(Splashes.One one, double vary)
        {
            double chance = (one.Kind & 127) / 128.0, made = 0.55 + 0.9 * chance * chance;
            return Math.Max(made + (made - 0.846493) * (vary - 1.0), 0.1);
        }

        // Each splash that lies by itself, drawn at several settings of the two variations at one and the same moment, from frame to frame of its life.
        private static void YardVary(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            float opacity = WeatherState.SplashOpacityVary, size = WeatherState.SplashSizeVary, facing = WeatherState.SplashFacing;
            try
            {
                WeatherState.SplashFacing = 0f;
                // First the numbers alone, of a great many: the means, and that what is large has nothing to do with what is plain.
                double sum = 0.0, square = 0.0, large = 0.0, still = 0.0, together = 0.0, largest = 0.0, least = 9.0, lives = 0.0, livesPlain = 0.0;
                int many = 0;
                using (var into = new YardPicture(device, 960, 540))
                {
                    YardMoment now = YardFrom(new Vector3(-3f, 1.75f, -13f), 0f, 30f);
                    YardSee(context, into, now, want.Lens, false);
                    var had = new HashSet<long>();
                    for (int n = 0; n < 480; n++)
                    {
                        YardFrame(device, context, into, now, want, falls, dt, false, false, null);
                        Splashes.One[] ring = Splashes.Told(device, context, out float clock, out _, out _, out _);
                        for (int k = 0; k < ring.Length; k++)
                        {
                            if (ring[k].Faces == 0 || clock - ring[k].Born > dt || !had.Add((long)k << 32 | (uint)BitConverter.ToInt32(BitConverter.GetBytes(ring[k].Born), 0)))
                                continue;
                            double plain = YardShown(k, ring[k], 1.0), wide = YardLarge(ring[k], 2.0), life = 0.7 + 0.6 * ((ring[k].Kind & 127) / 128.0 * 7.0 % 1.0);
                            many++;
                            sum += plain; square += plain * plain; large += wide; still += YardLarge(ring[k], 1.0);
                            together += (plain - 1.0) * (wide - 0.846493);
                            lives += life; livesPlain += life * (plain - 1.0);
                            largest = Math.Max(largest, wide); least = Math.Min(least, wide);
                        }
                    }
                }

                YardJudge(many > 20000 && Math.Abs(sum / many - 1.0) < 0.02 && Math.Abs(large / still - 1.0) < 0.02 && Math.Abs(together / many) < 0.01 && Math.Abs(livesPlain / many) < 0.01 && least > 0.2,
                    "{0} splashes by their numbers: opacity variation 1 leaves the mean opacity at {1:0.000} of what it was, spread {2:0.00}; size variation 2 the mean size at {3:0.000}, from {4:0.00} to {5:0.00}; opacity goes with size by {6:0.0000}, with the length of life by {7:0.0000} (nought: not at all)",
                    many, sum / many, Math.Sqrt(square / many - sum / many * (sum / many)), large / still, least, largest, together / many, livesPlain / many);

                var moves = new[]
                {
                    new { Name = "the deck", From = new Vector3(-3f, 1.75f, -12f), Go = new Vector3(0f, 0f, 1.5f), Turned = 0f, Down = 32f, Ship = Vector3.Zero },
                    new { Name = "along the west window", From = new Vector3(1.6f, 1.7f, -7f), Go = new Vector3(0f, 0f, 4f), Turned = 90f, Down = 0f, Ship = Vector3.Zero },
                    new { Name = "on a ship going at 6 m/s", From = new Vector3(-6f, 1.75f, -10f), Go = Vector3.Zero, Turned = 0f, Down = 32f, Ship = new Vector3(6f, 0f, 0f) },
                };
                using (var into = new YardPicture(device, 1920, 1080))
                    foreach (var move in moves)
                    {
                        RainDrops.Wanted few = want;
                        few.Many = Math.Min(want.Many, 0.14f);
                        _yardNet = null;
                        var then = new Dictionary<long, double[]>();
                        double worst = 0.0, step = 0.0, stepSize = 0.0, off = 0.0, all0 = 0.0, all1 = 0.0;
                        int looked = 0, steps = 0, far = 0;
                        for (int n = 0; n < 48; n++)
                        {
                            float t = n * dt;
                            YardMoment now = YardFrom(move.From + move.Go * t, move.Turned, move.Down);
                            if (move.Ship != Vector3.Zero)
                                now = new YardMoment { Eye = now.Eye + move.Ship * t, Ahead = now.Ahead, Right = now.Right, Up = now.Up, Went = move.Ship * t, Speed = move.Ship, Camera = now.Camera + (Vector3D)YardWorld(move.Ship * t) };
                            YardSee(context, into, now, want.Lens, false);
                            Func<float, float, float, float[]> drawn = (seconds, plain, wide) =>
                            {
                                WeatherState.SplashOpacityVary = plain; WeatherState.SplashSizeVary = wide;
                                context.ClearRenderTargetView(into.Target, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 1f));
                                YardFrame(device, context, into, now, few, falls, seconds, false, true, null);
                                return YardRead(device, context, into);
                            };
                            float[] whole = drawn(dt, 0f, 1f);
                            if (n < 10)
                                continue;
                            List<Landed> all = YardLanded(device, context, now, dt, true);
                            Splashes.One[] ring = Splashes.Told(device, context, out _, out _, out _, out _);
                            float[] unlike = drawn(0f, 1f, 1f), wider = drawn(0f, 0f, 2f), even = drawn(0f, 0f, 0f);
                            for (int k = 1; k < whole.Length; k += 3) { all0 += whole[k]; all1 += unlike[k]; }
                            var seen = new List<Vector4>();
                            foreach (Landed one in all)
                            {
                                Vector3 from = one.At + (one.Rides ? now.Went : Vector3.Zero) - now.Eye;
                                float z = Vector3.Dot(from, now.Ahead);
                                seen.Add(z < 0.3f ? new Vector4(-1e6f, -1e6f, 1f, 0f) : new Vector4((0.5f + 0.5f * Vector3.Dot(from, now.Right) / z / want.Lens.X) * into.Wide, (0.5f - 0.5f * Vector3.Dot(from, now.Up) / z / want.Lens.Y) * into.Tall, z, 0f));
                            }

                            var here = new Dictionary<long, double[]>();
                            for (int k = 0; k < seen.Count; k++)
                            {
                                Vector4 one = seen[k];
                                float half = 0.17f / one.Z / want.Lens.Y * 0.5f * into.Tall;
                                if (one.Z > 12f || one.X < half || one.Y < half || one.X > into.Wide - half || one.Y > into.Tall - half) continue;
                                bool alone = true;
                                for (int j = 0; j < seen.Count && alone; j++)
                                    alone = j == k || Math.Abs(seen[j].X - one.X) > 2.2f * half || Math.Abs(seen[j].Y - one.Y) > 2.2f * half;
                                if (!alone) continue;
                                double a = 0.0, b = 0.0, c = 0.0, d = 0.0;
                                for (int y = (int)(one.Y - half); y <= (int)(one.Y + half); y++)
                                    for (int x = (int)(one.X - half); x <= (int)(one.X + half); x++)
                                        if (x >= 0 && y >= 0 && x < into.Wide && y < into.Tall)
                                        {
                                            int p = (x + y * into.Wide) * 3 + 1;
                                            a += whole[p]; b += unlike[p]; c += wider[p]; d += even[p];
                                        }

                                if (a < 40.0 * all[k].Red * all[k].Shows) continue;
                                int place = (int)(all[k].Key >> 32);
                                double should = YardShown(place, ring[place], 1.0), got = b / a;
                                // (Twice as wide has four times the light: the root of it is the size. Of those alone that are some pixels wide at their smallest: under that they are drawn as specks.)
                                double sized = Math.Sqrt(c / Math.Max(d, 1e-9)), shouldBe = YardLarge(ring[place], 2.0) / YardLarge(ring[place], 0.0);
                                if (0.042 * WeatherState.SplashSize * YardLarge(ring[place], 2.0) * 0.5 * into.Tall < 8.0 * one.Z * want.Lens.Y) continue;
                                looked++;
                                worst = Math.Max(worst, Math.Abs(got - should));
                                off += Math.Abs(sized / shouldBe - 1.0);
                                far += Math.Abs(got - should) > 0.05 || Math.Abs(sized / shouldBe - 1.0) > 0.15 ? 1 : 0;
                                here[all[k].Key] = new[] { got, sized / shouldBe };
                                if (then.TryGetValue(all[k].Key, out double[] before))
                                {
                                    step = Math.Max(step, Math.Abs(before[0] - got));
                                    stepSize = Math.Max(stepSize, Math.Abs(before[1] - sized / shouldBe));
                                    steps++;
                                }
                            }

                            then = here;
                        }

                        YardJudge(looked > 25 && far <= looked / 25 && step < 0.06 && stepSize < 0.15, "{0}: {1} looked at; their opacity at variation 1 off what their number says by {2:0.000} at the most, their size at variation 2 by {3:P1} on the mean, {4} by more than they may; from one frame of a life to the next opacity {5:0.000} and size {6:0.000} at the most ({7} steps); the light of all of them {8:0.000} of what it was",
                            move.Name, looked, worst, off / Math.Max(looked, 1), far, step, stepSize, steps, all1 / Math.Max(all0, 1e-9));
                    }
            }
            finally
            {
                WeatherState.SplashOpacityVary = opacity; WeatherState.SplashSizeVary = size; WeatherState.SplashFacing = facing;
            }
        }

        // The pattern as the shader has it, at every splash in the ring, by a small shader of its own on the same text.
        private static float[] YardAsked(Device device, DeviceContext context, YardMoment now, int most)
        {
            const string more = @"
RWStructuredBuffer<float4> SplashTold : register(u7);
[numthreads(64, 1, 1)]
void CSSplashTold(uint3 id : SV_DispatchThreadID)
{
    Splash s = SplashRing[id.x];
    float3 at, faces;
    float gust = -9.0;
    float3 p = 0.0;
    if (s.faces != 0u && SplashAt(s, at, faces))
    {
        p = float3(dot(at, fallsSide.xyz), dot(at, fallsNorth.xyz), dot(at, fallsUp.xyz));
        gust = SplashGust(p);
    }
    SplashTold[id.x] = float4(p, gust);
}";
            using (ShaderBin.Built built = ShaderBin.Compile(Splashes.TextFor(GustText) + more, "CSSplashTold", "cs_5_0"))
            using (var shader = new ComputeShader(device, built.Bytecode))
            using (var told = new Buffer(device, new BufferDescription(most * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
            using (var into = new UnorderedAccessView(device, told))
            using (var read = new Buffer(device, new BufferDescription(most * 16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            {
                Splashes.Ask(context, shader, into, most);
                context.CopyResource(told, read);
                var got = new float[most * 4];
                SharpDX.DataBox box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                System.Runtime.InteropServices.Marshal.Copy(box.DataPointer, got, 0, got.Length);
                context.UnmapSubresource(read, 0);
                return got;
            }
        }

        // The gusts: the pattern is Gusts.cs's own; as many land with the waves as without, on the whole; more where it says a gust is and fewer in the lulls, by as much as is asked; and with none, nothing is other than it was.
        private static void YardGusts(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            float waves = WeatherState.SplashGusts;
            var dice = new Random(5);
            Func<Vector3D> anywhere = () => new Vector3D(dice.NextDouble() * 4096.0, dice.NextDouble() * 4096.0, dice.NextDouble() * 4096.0);
            try
            {
                using (var into = new YardPicture(device, 960, 540))
                {
                    YardMoment open = YardFrom(new Vector3(-60f, 0.5f, 0f), -90f, 14f);
                    YardMoment deck = YardFrom(new Vector3(-3f, 1.75f, -13f), 0f, 20f);

                    // The pattern.
                    foreach (var one in new[] { new { Name = "on the deck", At = deck, Ship = Vector3.Zero }, new { Name = "on a ship at 6 m/s", At = deck, Ship = new Vector3(6f, 0f, 0f) } })
                    {
                        YardMoment now = one.At;
                        _yardFoot = _yardUp * -7.3f + _yardEast * 2.1f;     // (the ground of the model lies elsewhere than the real one)
                        YardSee(context, into, now, want.Lens, false);
                        double worst = 0.0;
                        int asked = 0;
                        for (int n = 0; n < 24; n++)
                        {
                            Gusts.Put(anywhere(), 1.2f);
                            now = one.At;
                            if (one.Ship != Vector3.Zero)
                                now = new YardMoment { Eye = now.Eye + one.Ship * (n * dt), Ahead = now.Ahead, Right = now.Right, Up = now.Up, Went = one.Ship * (n * dt), Speed = one.Ship, Camera = now.Camera + (Vector3D)YardWorld(one.Ship * (n * dt)) };
                            YardFrame(device, context, into, now, want, falls, dt, false, false, null);
                            if (n % 8 != 7) continue;
                            Constants data = _testData;
                            YardBlows(ref data, now);
                            data.Falls.Z = 0f;
                            context.UpdateSubresource(ref data, _constants);
                            float[] got = YardAsked(device, context, now, 4096);
                            for (int k = 0; k < got.Length / 4; k++)
                            {
                                if (got[k * 4 + 3] < -5f) continue;
                                Vector3 at = _yardEast * got[k * 4] + _yardNorth * got[k * 4 + 1] + _yardUp * got[k * 4 + 2];
                                if (at.Length() > 40f) continue;        // (from before, of another moment)
                                worst = Math.Max(worst, Math.Abs(got[k * 4 + 3] - YardGustAt(now, at)));
                                asked++;
                            }
                        }

                        YardJudge(asked > 1000 && worst < 0.001, "the pattern at a splash {0}: {1} asked, off Gusts.cs at the same place by {2:0.000000} at the most", one.Name, asked, worst);
                    }

                    _yardFoot = Vector3.Zero;

                    // How many, and where.
                    YardSee(context, into, open, want.Lens, false);
                    foreach (var rain in new[] { new { Name = "the same rain everywhere", Hard = -1f, Sheets = 0f, Frames = 2400, Hold = 1 }, new { Name = "the hardest rain with its sheets", Hard = 1f, Sheets = 0.58f, Frames = 1800, Hold = 1 }, new { Name = "middling rain with its sheets", Hard = 0.6f, Sheets = 0.58f, Frames = 1800, Hold = 1 } })
                    {
                        var all = new double[3];
                        var where = new double[3, 5];
                        double drawnOne = 0.0, drawnTwo = 0.0;       // how many there ought to be at 1 and at 2, by the gust at each of those that fell without the waves, under these very gusts
                        float evenOne = 1f / Splashes.GustsBring(0.45f, rain.Hard, rain.Sheets), evenTwo = 1f / Splashes.GustsBring(0.9f, rain.Hard, rain.Sheets);
                        for (int way = 0; way < 3; way++)
                        {
                            WeatherState.SplashGusts = way;
                            dice = new Random(11);
                            _yardMap = false;
                            for (int n = 0; n < rain.Frames; n++)
                            {
                                if (n % rain.Hold == 0)
                                {
                                    Gusts.Put(anywhere(), 1.2f);
                                    if (rain.Hard > 0f)
                                        YardSheets(device, context, use, open, rain.Hard, rain.Sheets);
                                }

                                YardFrame(device, context, into, open, want, falls, dt, false, false, null, false);
                                foreach (Landed one in YardLanded(device, context, open, dt))
                                {
                                    float gust = YardGustAt(open, YardWorld(one.At - open.Eye));
                                    all[way]++;
                                    if (way == 0) { drawnOne += (1f + 0.45f * gust) * evenOne; drawnTwo += (1f + 0.9f * gust) * evenTwo; }
                                    where[way, gust < -0.6f ? 0 : gust < -0.2f ? 1 : gust < 0.2f ? 2 : gust < 0.6f ? 3 : 4]++;
                                }
                            }
                        }

                        var said = new StringBuilder();
                        for (int way = 1; way < 3; way++)
                        {
                            said.AppendFormat(CultureInfo.InvariantCulture, "; at {0} as many in all by {1:0.000}, from lull to gust", way, all[way] / all[0]);
                            for (int k = 0; k < 5; k++) said.AppendFormat(CultureInfo.InvariantCulture, " {0:0.00}", where[way, k] / Math.Max(where[0, k], 1.0));
                        }

                        // (And the same over the whole of the pattern, by the numbers alone: what falls in a view goes by the few gusts it has met.)
                        double plainly = 0.0, one1 = 0.0, two2 = 0.0;
                        for (int n = 0; n < 400000; n++)
                        {
                            float gust = Gusts.Signal((Vector3)anywhere());
                            double there = rain.Hard < 0f ? 1.0 : Math.Pow(MathHelper.Clamp((MathHelper.Clamp(rain.Hard * Math.Max(1f + rain.Sheets * gust, 0f), 0f, 1f) - 0.12f) / 0.88f, 0f, 1f), 1.5);
                            plainly += there; one1 += there * (1f + 0.45f * gust) * evenOne; two2 += there * (1f + 0.9f * gust) * evenTwo;
                        }

                        said.AppendFormat(CultureInfo.InvariantCulture, "; against what these gusts ought to bring {0:0.000} and {1:0.000}; over all of the pattern the mean is {2:0.000} and {3:0.000} of what it is without", all[1] / drawnOne, all[2] / drawnTwo, one1 / plainly, two2 / plainly);
                        said.Append("; without the waves a square metre in a gust gets, against the mean:");
                        for (int k = 0; k < 5; k++) said.AppendFormat(CultureInfo.InvariantCulture, " {0:0.00}", where[0, k] / all[0] / new[] { 0.0668, 0.2417, 0.383, 0.2417, 0.0668 }[k]);
                        // (The gusts are asked for by equal shares of the ground, near and far, only as the picture happens to have them.)
                        bool good = Math.Abs(all[1] / drawnOne - 1.0) < 0.02 && Math.Abs(all[2] / drawnTwo - 1.0) < 0.02 && Math.Abs(one1 / plainly - 1.0) < 0.01 && Math.Abs(two2 / plainly - 1.0) < 0.01 && Math.Abs(all[1] / all[0] - 1.0) < 0.03 && where[1, 4] / where[0, 4] > 1.2 && where[1, 0] / Math.Max(where[0, 0], 1.0) < 0.75;
                        YardJudge(good, "{0}: {1:0} in a second{2}", rain.Name, all[0] / (rain.Frames * dt), said);
                    }

                    // On windows.
                    _yardMap = false;
                    YardMoment window = YardFrom(new Vector3(0.8f, 1.7f, -5f), 90f, 0f);
                    YardSee(context, into, window, want.Lens, false);
                    var glass = new double[3];
                    var glassGust = new double[3];
                    for (int way = 0; way < 3; way++)
                    {
                        WeatherState.SplashGusts = way;
                        dice = new Random(17);
                        _yardNet = null;
                        for (int n = 0; n < 3000; n++)
                        {
                            Gusts.Put(anywhere(), 1.2f);
                            YardFrame(device, context, into, window, want, falls, 1f / 30f, false, false, null);
                            foreach (Landed one in YardLanded(device, context, window, 1f / 30f))
                                if (one.Pane)
                                {
                                    glass[way]++;
                                    glassGust[way] += YardGustAt(window, YardWorld(one.At - window.Eye));
                                }
                        }
                    }

                    double error = 3.0 * Math.Sqrt(2.0 / glass[0]) + 0.01;
                    YardJudge(Math.Abs(glass[1] / glass[0] - 1.0) < error && Math.Abs(glass[2] / glass[0] - 1.0) < error && glassGust[1] / glass[1] > 0.04 && glassGust[2] / glass[2] > glassGust[1] / glass[1],
                        "on windows: {0:0} without the waves, at 1 {1:0.000} times as many, at 2 {2:0.000} (chance alone: {3:0.000}); the mean gust they fall in {4:0.000}, {5:0.000}, {6:0.000}", glass[0], glass[1] / glass[0], glass[2] / glass[0], error, glassGust[0] / glass[0], glassGust[1] / glass[1], glassGust[2] / glass[2]);
                }
            }
            finally
            {
                WeatherState.SplashGusts = waves;
                YardCalm();
            }
        }

        // What is born and what is drawn, as one number each, to hold two texts of the shader side by side (-Text): the splashes in the order of their births, and pictures with so few that none lies over another.
        private static void YardNumbers(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            foreach (var view in new[]
            {
                new { Name = "yard", At = YardFrom(new Vector3(-2f, 1.75f, -14f), 0f, 8f), Speed = Vector3.Zero },
                new { Name = "window", At = YardFrom(new Vector3(1.6f, 1.7f, -5f), 90f, 0f), Speed = Vector3.Zero },
                new { Name = "ship", At = YardFrom(new Vector3(-6f, 1.75f, -8f), 70f, 15f), Speed = new Vector3(6f, 0f, 0f) },
            })
                using (var into = new YardPicture(device, 1920, 1080))
                {
                    RainDrops.Wanted few = want;
                    few.Many = Math.Min(want.Many, 0.06f);
                    _yardNet = null;
                    YardRain(device, context, use, 0.8f);
                    ulong births = 14695981039346656037UL, light = births;
                    int many = 0;
                    for (int n = 0; n < 40; n++)
                    {
                        YardMoment now = view.At;
                        Vector3 went = view.Speed * (n * dt);
                        if (view.Speed != Vector3.Zero)
                            now = new YardMoment { Eye = now.Eye + went, Ahead = now.Ahead, Right = now.Right, Up = now.Up, Went = went, Speed = view.Speed, Camera = now.Camera + (Vector3D)YardWorld(went) };
                        if (n == 0 || view.Speed != Vector3.Zero)
                            YardSee(context, into, now, want.Lens, false);
                        context.ClearRenderTargetView(into.Target, new SharpDX.Mathematics.Interop.RawColor4(0.02f, 0.03f, 0.04f, 1f));
                        YardFrame(device, context, into, now, few, falls, dt, false, true, null);
                        Splashes.One[] ring = Splashes.Told(device, context, out float clock, out _, out _, out _);
                        var rows = new List<string>();
                        foreach (Splashes.One one in ring)
                            if (one.Faces != 0 && clock - one.Born >= 0f && clock - one.Born <= dt + 1e-4f)
                                rows.Add(string.Format(CultureInfo.InvariantCulture, "{0:R} {1:R} {2:R} {3:R} {4} {5} {6} {7}", one.At.X, one.At.Y, one.At.Z, one.Born, one.Faces, one.Light, one.More, one.Kind));
                        rows.Sort(StringComparer.Ordinal);
                        many += rows.Count;
                        unchecked
                        {
                            foreach (string row in rows) foreach (char c in row) births = (births ^ c) * 1099511628211UL;
                            foreach (float v in YardRead(device, context, into)) light = (light ^ (uint)BitConverter.ToInt32(BitConverter.GetBytes(v), 0)) * 1099511628211UL;
                        }
                    }

                    YardSay("  {0}: {1} born {2:x16}, the pictures {3:x16}", view.Name, many, births, light);
                }

            _yardMap = false;
        }

        // The very same splashes at several settings of the two variations, close by, on a deck and on bare ground.
        private static void YardSpread(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            var lens = new Vector2(1.245f, 0.7f);
            float opacity = WeatherState.SplashOpacityVary, size = WeatherState.SplashSizeVary;
            want.Lens = lens;
            int wide = (int)Math.Max(TestSplashWide, 640f);
            var sets = new[] { new Vector2(0f, 1f), new Vector2(0.25f, 1f), new Vector2(0.5f, 1f), new Vector2(1f, 1f), new Vector2(0f, 0f), new Vector2(0f, 2f), new Vector2(1f, 2f) };
            try
            {
                using (var into = new YardPicture(device, wide, wide * 9 / 16))
                    foreach (var view in new[] { new { Name = "deck", At = YardFrom(new Vector3(-7f, 1.75f, -9f), 0f, 28f) }, new { Name = "ground", At = YardFrom(new Vector3(-40f, 0.5f, 0f), -90f, 28f) } })
                    {
                        _yardNet = null;
                        YardRain(device, context, use, 1f);
                        YardSee(context, into, view.At, lens, false);
                        for (int n = 0; n < 24; n++)
                            YardFrame(device, context, into, view.At, want, falls, dt, false, false, null);
                        float white = YardWhite(YardLanded(device, context, view.At, dt, true));
                        foreach (Vector2 set in sets)
                        {
                            WeatherState.SplashOpacityVary = set.X; WeatherState.SplashSizeVary = set.Y;
                            YardPaint(context, into, white, new Vector3(0.55f, 0.6f, 0.68f) * white);
                            YardFrame(device, context, into, view.At, want, falls, 0f, true, true, null);
                            YardSave(YardRead(device, context, into), into.Wide, into.Tall, 1f / Math.Max(white, 1e-6f), Path.Combine(TestSplashOut, string.Format(CultureInfo.InvariantCulture, "spread-{0}-o{1:0.00}-s{2:0.00}{3}.png", view.Name, set.X, set.Y, TestSplashTag)));
                        }

                        YardSay("  {0}: {1} live", view.Name, YardLanded(device, context, view.At, dt, true).Count);
                    }
            }
            finally { WeatherState.SplashOpacityVary = opacity; WeatherState.SplashSizeVary = size; }
        }

        public static float TestSplashWind = 12f, TestSplashHard = 0.8f, TestSplashStrength = 1.2f, TestSplashSeconds = 8f, TestSplashWay = -1f;

        // A film from standing height over open ground: the gusts go over it with the wind, in strong rain. One folder of pictures for each setting of the waves (tools: ffmpeg puts them beside each other).
        private static void YardWaves(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            float waves = WeatherState.SplashGusts, sheets = TestSplashStrength * use.PrecipRipple * 1.6f;
            var lens = new Vector2(1.245f, 0.7f);
            want.Lens = lens;
            int wide = (int)Math.Max(TestSplashWide, 640f);
            YardMoment stands = YardFrom(new Vector3(-60f, 0.6f, 0f), 0f, 9f);
            try
            {
                using (var into = new YardPicture(device, wide, wide * 9 / 16))
                {
                    YardSee(context, into, stands, lens, false);
                    // (Of a thousand places in the pattern the one where, 8 m ahead, a lull and a gust go by one after the other while the film runs.)
                    var dice = new Random(3);
                    Vector3D begins = Vector3D.Zero;
                    float most = -9f;
                    for (int go = 0; go < 1000; go++)
                    {
                        var start = new Vector3D(dice.NextDouble() * 4096.0, dice.NextDouble() * 4096.0, dice.NextDouble() * 4096.0);
                        float least = 9f, top = -9f;
                        for (int n = 0; n <= 16; n++)
                        {
                            Gusts.Put(start + (Vector3D)_yardEast * (TestSplashWind * TestSplashSeconds * n / 16f), TestSplashStrength);
                            float gust = Gusts.At(stands.Camera + (Vector3D)YardWorld(stands.Ahead * 8f));
                            least = Math.Min(least, gust); top = Math.Max(top, gust);
                        }

                        if (Math.Min(top, -least) > most) { most = Math.Min(top, -least); begins = start; }
                    }

                    for (int way = 0; way < 3; way++)
                    {
                        if (TestSplashWay >= 0f && way != (int)TestSplashWay)
                            continue;
                        WeatherState.SplashGusts = way;
                        string folder = Path.Combine(TestSplashOut, "waves-" + way + TestSplashTag);
                        Directory.CreateDirectory(folder);
                        float white = 0f;
                        int frames = (int)(TestSplashSeconds * 30f), before = 12, last = 0;
                        var said = new StringBuilder();
                        for (int n = -before; n < frames; n++)
                        {
                            Gusts.Put(begins + (Vector3D)_yardEast * (TestSplashWind * Math.Max(n, 0) / 30.0), TestSplashStrength);
                            YardSheets(device, context, use, stands, TestSplashHard, sheets);
                            YardFrame(device, context, into, stands, want, falls, 1f / 60f, false, false, null, false);
                            if (n == -1)
                                white = YardWhite(YardLanded(device, context, stands, 1f / 60f, true));
                            YardPaint(context, into, white, new Vector3(0.55f, 0.6f, 0.68f) * white);
                            YardFrame(device, context, into, stands, want, falls, 1f / 60f, true, true, null, false);
                            if (n < 0)
                                continue;
                            YardSave(YardRead(device, context, into), into.Wide, into.Tall, 1f / Math.Max(white, 1e-6f), Path.Combine(folder, n.ToString("0000", CultureInfo.InvariantCulture) + ".png"));
                            if (n % 15 == 0)
                            {
                                last = YardLanded(device, context, stands, 1f / 60f, true).Count;
                                said.AppendFormat(CultureInfo.InvariantCulture, " {0}({1:0.0})", last, Gusts.At(stands.Camera + (Vector3D)YardWorld(stands.Ahead * 8f)));
                            }
                        }

                        YardSay("  waves at {0}: live each half second, and the gust 8 m ahead:{1}", way, said);
                    }
                }
            }
            finally { WeatherState.SplashGusts = waves; YardCalm(); _yardMap = false; }
        }

        // What the gust waves and the variations cost on the card, at 3840 x 2160: each beside the same without them, one after another in turn.
        private static void YardCost(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            float waves = WeatherState.SplashGusts, plain = WeatherState.SplashOpacityVary, size = WeatherState.SplashSizeVary, splashes = WeatherState.Splashes, sheets = TestSplashStrength * use.PrecipRipple * 1.6f;
            const float dt = 1f / 90f;
            try
            {
                using (var into = new YardPicture(device, 3840, 2160))
                    foreach (var view in new[]
                    {
                        new { Name = "the whole yard in a gust", At = YardFrom(new Vector3(-2f, 1.75f, -14f), 0f, 8f), Gust = 1f }, new { Name = "the whole yard in a lull", At = YardFrom(new Vector3(-2f, 1.75f, -14f), 0f, 8f), Gust = -1f },
                        new { Name = "looking down at the deck in a gust", At = YardFrom(new Vector3(-3f, 1.75f, -10f), 0f, 55f), Gust = 1f },
                    })
                    {
                        // (Of three thousand places in the pattern the one with the fullest gust, or lull, over all of the ground in view: what they take goes by that.)
                        var dice = new Random(3);
                        Vector3D begins = Vector3D.Zero;
                        float most = -9f;
                        for (int go = 0; go < 3000; go++)
                        {
                            var start = new Vector3D(dice.NextDouble() * 4096.0, dice.NextDouble() * 4096.0, dice.NextDouble() * 4096.0);
                            Gusts.Put(start, TestSplashStrength);
                            float least = 9f;
                            foreach (float ahead in new[] { 2f, 7f, 14f })
                                foreach (float side in new[] { -0.8f, 0f, 0.8f })
                                    least = Math.Min(least, view.Gust * Gusts.At(view.At.Camera + (Vector3D)YardWorld(new Vector3(side * ahead, -1.75f, ahead))));
                            if (least > most) { most = least; begins = start; }
                        }

                        Gusts.Put(begins, TestSplashStrength);
                        YardSheets(device, context, use, view.At, 1f, sheets);
                        YardSee(context, into, view.At, want.Lens, false);
                        YardPaint(context, into, 0.1f, new Vector3(0.1f));
                        Action drops = () => { WeatherState.Splashes = 0f; YardFrame(device, context, into, view.At, want, falls, dt, true, true, null); };
                        Func<float, float, float, bool, Vector2> took = (way, unlike, wide, draw) => YardTook(device, context, drops, () => { WeatherState.Splashes = splashes; WeatherState.SplashGusts = way; WeatherState.SplashOpacityVary = unlike; WeatherState.SplashSizeVary = wide; YardFrame(device, context, into, view.At, want, falls, dt, false, draw, null); });
                        var ways = new[] { new Vector3(0f, 0f, 1f), new Vector3(1f, 0f, 1f), new Vector3(2f, 0f, 1f), new Vector3(1f, 1f, 1f), new Vector3(1f, 0f, 2f) };
                        var found = new List<double>[ways.Length];
                        var whole = new List<double>[ways.Length];
                        for (int k = 0; k < ways.Length; k++) { found[k] = new List<double>(); whole[k] = new List<double>(); }
                        for (int round = 0; round < 5; round++)
                            for (int k = 0; k < ways.Length; k++)
                            {
                                found[k].Add(took(ways[k].X, ways[k].Y, ways[k].Z, false).X);
                                whole[k].Add(took(ways[k].X, ways[k].Y, ways[k].Z, true).X);
                            }

                        // (The falling drops by themselves, for a try of the gusts in them too: with the gusts blowing and without, on the very same map.)
                        var still = new List<double>(); var blown = new List<double>();
                        for (int round = 0; round < 5; round++)
                            foreach (bool blows in new[] { false, true })
                            {
                                Gusts.Put(begins, blows ? TestSplashStrength : 0f);
                                (blows ? blown : still).Add(YardTook(device, context, drops, drops).X);
                            }
                        still.Sort(); blown.Sort();
                        YardSay("  {0}: the least of the gust in view {1:0.00}", view.Name, view.Gust * most);
                        YardSay("  {0}: the falling drops alone, no gusts {1:0.0000} ms ({2:0.0000} to {3:0.0000}), in gusts {4:0.0000} ({5:0.0000} to {6:0.0000})", view.Name, still[2], still[0], still[4], blown[2], blown[0], blown[4]);

                        for (int k = 0; k < ways.Length; k++)
                        {
                            found[k].Sort(); whole[k].Sort();
                            YardSay("  {0}: gust waves {1}, opacity variation {2}, size variation {3}: found in {4:0.0000} ms, found and drawn in {5:0.0000} (from {6:0.0000} to {7:0.0000})", view.Name, ways[k].X, ways[k].Y, ways[k].Z, found[k][2], whole[k][2], whole[k][0], whole[k][4]);
                        }
                    }
            }
            finally { WeatherState.SplashGusts = waves; WeatherState.SplashOpacityVary = plain; WeatherState.SplashSizeVary = size; WeatherState.Splashes = splashes; YardCalm(); _yardMap = false; }
        }

        // From high above: where splashes land on 160 by 160 m of open ground in one moment, looked for from a camera that stands over one small part of it after another, and the gusts there. A picture of points for each setting of the waves.
        private static void YardField(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            const float side = 160f, step = 4f, high = 3.5f;
            const int scale = 5;
            int pixels = (int)side * scale, stations = (int)(side / step);
            float waves = WeatherState.SplashGusts, sheets = TestSplashStrength * use.PrecipRipple * 1.6f;
            want.Lens = new Vector2(1f, 1f);
            Func<int, int, YardMoment> over = (x, z) => YardFrom(new Vector3(-side - 40f + (x + 0.5f) * step, YardGround + high, (z + 0.5f) * step - side * 0.5f), 0f, 89.9f);
            try
            {
                using (var into = new YardPicture(device, 640, 640))
                {
                    YardSee(context, into, over(0, 0), want.Lens, false);
                    for (int way = -1; way < 3; way++)
                    {
                        var light = new float[pixels, pixels];
                        int all = 0;
                        for (int z = 0; z < stations; z++)
                            for (int x = 0; x < stations; x++)
                            {
                                YardMoment now = over(x, z);
                                Gusts.Put(new Vector3D(100.0, 0.0, 700.0), TestSplashStrength);
                                if (way < 0)
                                {
                                    for (int j = 0; j < step * scale; j++)
                                        for (int i = 0; i < step * scale; i++)
                                            light[x * (int)(step * scale) + i, z * (int)(step * scale) + j] = 0.5f + 0.5f * Gusts.At(now.Camera + (Vector3D)YardWorld(new Vector3((i + 0.5f) / scale - step * 0.5f, -high, (j + 0.5f) / scale - step * 0.5f)));
                                    continue;
                                }

                                WeatherState.SplashGusts = way;
                                YardSheets(device, context, use, now, TestSplashHard, sheets);
                                for (int n = 0; n < 3; n++)
                                {
                                    YardFrame(device, context, into, now, want, falls, 1f / 60f, false, false, null, false);
                                    foreach (Landed one in YardLanded(device, context, now, 1f / 60f))
                                    {
                                        Vector3 at = one.At - now.Eye;
                                        if (Math.Abs(at.X) >= step * 0.5f || Math.Abs(at.Z) >= step * 0.5f) continue;
                                        int i = (int)((x * step + at.X + step * 0.5f) * scale), j = (int)((z * step + at.Z + step * 0.5f) * scale);
                                        light[MathHelper.Clamp(i, 0, pixels - 1), MathHelper.Clamp(j, 0, pixels - 1)] += 0.8f;
                                        all++;
                                    }
                                }
                            }

                        using (var picture = new System.Drawing.Bitmap(pixels, pixels))
                        {
                            for (int j = 0; j < pixels; j++)
                                for (int i = 0; i < pixels; i++)
                                {
                                    int v = (int)(255f * MathHelper.Clamp(light[i, j], 0f, 1f));
                                    picture.SetPixel(i, pixels - 1 - j, System.Drawing.Color.FromArgb(v, v, v));
                                }

                            picture.Save(Path.Combine(TestSplashOut, way < 0 ? "field-gusts" + TestSplashTag + ".png" : "field-" + way + TestSplashTag + ".png"));
                        }

                        YardSay("  {0}: {1} landed", way < 0 ? "the gusts" : "waves at " + way, all);
                    }
                }
            }
            finally { WeatherState.SplashGusts = waves; YardCalm(); _yardMap = false; }
        }
    }

    internal static unsafe partial class Splashes
    {
        internal static string TextFor(string sky) => TextOf(sky);

        /// <summary>For the checks: a shader of theirs run over the ring, with all that the drawing of them has to hand.</summary>
        internal static void Ask(DeviceContext context, ComputeShader shader, UnorderedAccessView into, int most)
        {
            ComputeShaderStage card = context.ComputeShader;
            RainDrops.Lend(card, true);
            card.SetConstantBuffer(2, _frame);
            card.SetShaderResource(76, _ringView);
            card.SetUnorderedAccessView(7, into);
            card.Set(shader);
            FallShadow.Bind(card);
            context.Dispatch((most + 63) / 64, 1, 1);
            FallShadow.Unbind(card);
            card.SetUnorderedAccessView(7, null);
            card.SetShaderResource(76, null);
            card.SetConstantBuffer(2, null);
            RainDrops.Lend(card, false);
        }
    }
}
