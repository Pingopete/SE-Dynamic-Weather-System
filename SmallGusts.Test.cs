using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The smallest gusts (Gusts.cs, GustsSmall.hlsli) over the yard of Splashes.Test.cs: tools\splash-check.ps1 -What small (what must be so), smallcost (what they take on the card), and for films smallfield (from above),
    // smallwaves (from standing height, in rain) and, with -Set Sky.TestSnow=1, smallsnow. Films: numbered pictures, one folder for how it was and one for how it is.
    internal static unsafe partial class Sky
    {
        private static float _yardSmall;                    // how strong the smallest gusts are over the yard (0: none, and all as it was before there were any)
        private static double _yardBlown;                   // how long the wind has blown over it, seconds
        private static RainDrops.Carried _yardCarried;
        public static float TestSmallWind = 8f, TestSmallSeconds = 10f, TestSmallFrames = 30f, TestSmallOnly = -1f, TestSmallDeck = 0f;

        private static void YardPockets(YardMoment now) => Gusts.PutSmall(now.Camera, _yardEast * TestSmallWind, _yardUp, _yardBlown, _yardSmall);

        private static RainDrops.Carried YardCarried(YardMoment now)
        {
            RainDrops.Carried by = _yardCarried;
            by.Over = now.Eye.Y - YardGround;
            return by;
        }

        // The wind has blown over the yard for so long since `start`. `small`: 0 as it was. Gives back how what falls goes: with the gust at the camera for all of it alike, or with the steady wind, and each with its own gust.
        private static Vector3 SmallBlows(YardMoment now, Vector3D start, double seconds, float small, float down)
        {
            _yardSmall = small;
            _yardBlown = seconds;
            Gusts.Put(start + (Vector3D)_yardEast * (TestSmallWind * seconds), TestSplashStrength);
            YardPockets(now);
            _yardCarried = small > 0f ? new RainDrops.Carried { Wind = TestSmallWind, Strength = TestSplashStrength, Way = new Vector2(1f, 0f) } : default;
            return new Vector3(small > 0f ? TestSmallWind : Gusts.Speed(TestSmallWind, Gusts.At(now.Camera)), -down, 0f);
        }

        // Of a thousand places in the pattern the one where a lull and a gust go by one after the other while the film runs, some metres ahead.
        private static Vector3D SmallBegins(YardMoment now, float ahead, float seconds)
        {
            var dice = new Random(5);
            Vector3D begins = Vector3D.Zero;
            float most = -9f;
            for (int go = 0; go < 1000; go++)
            {
                var start = new Vector3D(dice.NextDouble() * 4096.0, dice.NextDouble() * 4096.0, dice.NextDouble() * 4096.0);
                float least = 9f, top = -9f;
                for (int n = 0; n <= 16; n++)
                {
                    SmallBlows(now, start, seconds * n / 16f, 0f, 8f);
                    float gust = Gusts.At(now.Camera + (Vector3D)YardWorld(now.Ahead * ahead));
                    least = Math.Min(least, gust); top = Math.Max(top, gust);
                }

                if (Math.Min(top, -least) > most) { most = Math.Min(top, -least); begins = start; }
            }

            return begins;
        }

        private const string SmallText = @"
Texture2D<float4> SmallAt : register(t101);
struct SmallTold { float4 one : SV_Target0; float4 two : SV_Target1; };
SmallTold PSSmallTold(VOut i)
{
    float3 p = SmallAt.Load(int3(i.pos.xy, 0)).xyz, set = p + herePos.xyz - gusty.xyz;       // (from the camera)
    SmallTold o;
    o.one.x = WsGustSignal(set);
    o.one.y = DriftBillow(set);
    o.one.z = WsGustSignal(set, 0.42);
    o.one.w = WsWindScale(set, gusty.w);
    o.two.x = WsGustSignal(set, 0.0, 0.0);
    // (And as the grass has it: its place, less how far the air has gone, brought into two repeats of its own.)
    float broad = WsGustFast(set / 128.0, 32u), middling = WsGustFast(set / 32.0, 128u), signal = clamp((0.6 * broad + 0.4 * middling - 0.5) * 3.0, -1.0, 1.0);
    o.two.y = WsGustRide(signal, WsGustPocket(p, gustSmall.xyz, gustAlong.xyz, gustUp.xyz), gustSmall.w);
    o.two.z = WsGustPocket(p, gustSmall.xyz, gustAlong.xyz, gustUp.xyz);
    o.two.w = 0.0;
    return o;
}
float4 PSSmallDrift(VOut i) : SV_Target
{
    float stretch;
    float3 dir = Line(i.uv, stretch);
    Rained o = (Rained)0;
    blowingNow = (DriftProfile)0;
    DriftWalk(i, dir, Solid(dir, i.uv, stretch));
    float hides = blowingNow.hides;
    DriftOn(i, o);
    return hides > 0.0 ? float4(o.rain.rgb, hides) : 0.0;
}
";

        // What one look at the field takes, by eight million of them: the two larger sizes as they always were, the same with their multiplications shared, all three sizes, and a picture of the field read once in place of them.
        private const string SmallLooks = @"
#undef WsGustNoise
float3 SmallPlace(VOut i) { return float3(i.uv.x * 90.0 - 45.0, i.uv.y * 3.0, i.uv.y * 90.0 - 45.0) + herePos.xyz - gusty.xyz; }
float SmallTwo(float broad, float middling) { return clamp((0.6 * broad + 0.4 * middling - 0.5) * 3.0, -1.0, 1.0); }
float4 PSLookNone(VOut i) : SV_Target { return SmallPlace(i).x; }
float4 PSLookWas(VOut i) : SV_Target { float3 at = SmallPlace(i); return SmallTwo(WsGustNoise(at / 128.0, 32u), WsGustNoise(at / 32.0, 128u)); }
float4 PSLookShared(VOut i) : SV_Target { float3 at = SmallPlace(i); return SmallTwo(WsGustFast(at / 128.0, 32u), WsGustFast(at / 32.0, 128u)); }
float4 PSLookNow(VOut i) : SV_Target { return WsGustAll(SmallPlace(i)); }
float4 PSLookPicture(VOut i) : SV_Target { float3 at = SmallPlace(i); return Lift.SampleLevel(Round, at.xz / 256.0, 0.0); }
";

        private static double Mean(IEnumerable<double> of) => of.Average();

        private static double Follows(IList<double> a, IList<double> b)
        {
            double ma = a.Average(), mb = b.Average(), ab = 0.0, aa = 0.0, bb = 0.0;
            for (int n = 0; n < a.Count; n++) { ab += (a[n] - ma) * (b[n] - mb); aa += (a[n] - ma) * (a[n] - ma); bb += (b[n] - mb) * (b[n] - mb); }
            return ab / Math.Sqrt(Math.Max(aa * bb, 1e-30));
        }

        private static void SmallSame(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            Vector3D start = new Vector3D(100.0, 0.0, 700.0);
            YardMoment stands = YardFrom(new Vector3(-60f, 0.6f, 0f), 0f, 9f);
            var dice = new Random(7);

            // The mean of the wind and of the rain, and that a pocket is a pocket.
            foreach (float set in new[] { 0.5f, 1f, 2f })
                foreach (float strength in new[] { 0.35f, 1f, 1.55f })
                {
                    double wind = 0.0, windWas = 0.0, rain = 0.0, rainWas = 0.0, puffs = 0.0, puffsWas = 0.0;
                    const int many = 200000;
                    for (int n = 0; n < many; n++)
                    {
                        // (Another moment, and another part of the pattern, for each: a small place has a mean of its own.)
                        var p = new Vector3((float)dice.NextDouble() * 4096f, (float)dice.NextDouble() * 4096f, (float)dice.NextDouble() * 4096f);
                        if (n % 100 == 0) { SmallBlows(stands, start, dice.NextDouble() * 5000.0, set, 8f); }
                        float now = Gusts.Signal(p), was = Gusts.SignalWithout(p), billow = Gusts.Billow(p), billowWas = Gusts.BillowWithout(p);
                        wind += Math.Max(0.1, 1.0 + strength * now); windWas += Math.Max(0.1, 1.0 + strength * was);
                        rain += Math.Max(0.0, 1.0 + 1.6 * strength * now); rainWas += Math.Max(0.0, 1.0 + 1.6 * strength * was);
                        double blows = 10.0, lift = Smooth(7f, 12.6f, (float)(blows * Math.Max(0.1, 1.0 + strength * now))), liftWas = Smooth(7f, 12.6f, (float)(blows * Math.Max(0.1, 1.0 + strength * was)));
                        puffs += lift * Sat((billow - 0.35f) * 3f); puffsWas += liftWas * Sat((billowWas - 0.35f) * 3f);
                    }

                    YardJudge(Math.Abs(wind / windWas - 1.0) < (set > 1f ? 0.015 : 0.01) && Math.Abs(rain / rainWas - 1.0) < (set > 1f ? 0.015 : 0.01), "small gusts {0}, gustiness {1}: the mean wind is {2:0.000} of what it was, the mean rain {3:0.000}; blown snow in a wind of 10 m/s {4:0.00} times as much",
                        set, strength, wind / windWas, rain / rainWas, puffs / Math.Max(puffsWas, 1e-9));
                }

            // How wide: over how many metres the small part of it goes with itself no more, across the wind and along it; and how long it lasts as it goes with the wind.
            SmallBlows(stands, start, 100.0, 1f, 8f);
            var middle = new List<Vector3>();
            for (int n = 0; n < 6000; n++)
                middle.Add(YardWorld(new Vector3((float)dice.NextDouble() * 1000f - 500f, 0f, (float)dice.NextDouble() * 1000f - 500f)));
            Func<Vector3, double, float> small = (at, later) =>
            {
                Vector3D place = stands.Camera + (Vector3D)at + (Vector3D)_yardEast * (TestSmallWind * later);
                return Gusts.At(place) - Gusts.SignalWithout(Gusts.Wrapped(place - Gusts.Travel(out _, out _), Gusts.Wrap));
            };
            var here = middle.Select(at => (double)small(at, 0.0)).ToList();
            Func<Vector3, float> half = way =>
            {
                for (float far = 0.5f; far < 40f; far += 0.5f)
                    if (Follows(here, middle.Select(at => (double)small(at + way * far, 0.0)).ToList()) < 0.5)
                        return 2f * far;
                return 99f;
            };
            float across = half(YardWorld(new Vector3(0f, 0f, 1f))), along = half(YardWorld(new Vector3(1f, 0f, 0f))), tall = half(_yardUp), lasts = 0f;
            for (float later = 0.25f; later < 60f && lasts == 0f; later += 0.25f)
            {
                SmallBlows(stands, start, 100.0 + later, 1f, 8f);
                if (Follows(here, middle.Select(at => (double)small(at, later)).ToList()) < 0.5)
                    lasts = later;
            }
            YardJudge(across > 6f && across < 13f && along > across * 1.1f && along < 20f && tall > 30f && lasts > 2f && lasts < 12f, "a pocket is {0:0.0} m wide across the wind and {1:0.0} m along it (half as strong at that width), the same at every height, and half of it is another after {2:0.0} s", across, along, lasts);

            // The card and the processor: the same number at the same place, for each that asks.
            string text = GustText + SmallText;
            using (ShaderBin.Built built = ShaderBin.Compile(text, "PSSmallTold", "ps_5_0"))
            using (var shader = new PixelShader(device, built.Bytecode))
            {
                double worst = 0.0, worstGrass = 0.0, worstBillow = 0.0, worstWithout = 0.0, worstTravel = 0.0;
                var spots = new Vector3[512];
                for (int n = 0; n < spots.Length; n++)
                    spots[n] = YardWorld(new Vector3((float)dice.NextDouble() * 400f - 200f, (float)dice.NextDouble() * 12f - 3f, (float)dice.NextDouble() * 400f - 200f));
                foreach (float set in new[] { 0f, 0.5f, 1f, 2f })
                    foreach (double seconds in new[] { 0.0, 7.3, 3600.7 })
                    {
                        SmallBlows(stands, start, seconds, set, 8f);
                        Constants data = _testData;
                        YardBlows(ref data, stands);
                        if (set <= 0f)
                            data.GustSmall = data.GustAlong = data.GustUp = Vector4.Zero;
                        context.UpdateSubresource(ref data, _constants);
                        context.OutputMerger.SetBlendState(null);
                        float[] got = AskShaders(device, context, shader, spots);
                        for (int n = 0; n < spots.Length; n++)
                        {
                            Vector3D place = stands.Camera + (Vector3D)spots[n];
                            Vector3 p = Gusts.Wrapped(place - Gusts.Travel(out _, out _), Gusts.Wrap);
                            float signal = Gusts.At(place);
                            worst = Math.Max(worst, Math.Abs(got[n * 8] - signal));
                            worst = Math.Max(worst, Math.Abs(got[n * 8 + 2] - Gusts.LocalSignal(p, 0.42f)));
                            worst = Math.Max(worst, Math.Abs(got[n * 8 + 3] - Math.Max(0.1f, 1f + TestSplashStrength * signal)));
                            worstBillow = Math.Max(worstBillow, Math.Abs(got[n * 8 + 1] - Gusts.Billow(p)));
                            worstWithout = Math.Max(worstWithout, Math.Abs(got[n * 8 + 4] - Gusts.SignalWithout(p)));
                            if (set > 0f)
                                worstGrass = Math.Max(worstGrass, Math.Abs(got[n * 8 + 5] - signal));
                        }

                        // (And the same place asked by a camera that stands somewhere else: the pockets belong to the world.)
                        float[] before = spots.Select(at => Gusts.At(stands.Camera + (Vector3D)at)).ToArray();
                        SmallBlows(YardFrom(new Vector3(37f, 4f, -81f), 0f, 0f), start, seconds, set, 8f);
                        for (int n = 0; n < spots.Length; n++)
                            worstTravel = Math.Max(worstTravel, Math.Abs(before[n] - Gusts.At(stands.Camera + (Vector3D)spots[n])));
                        YardPockets(stands);
                    }

                YardJudge(worst < 0.004 && worstBillow < 0.004 && worstGrass < 0.004 && worstWithout < 0.004, "2048 places at three moments: the card and the processor differ by {0:0.00000} at most in the gust, {1:0.00000} in the billows of blown snow, {2:0.00000} for the grass, {3:0.00000} with the smallest left out", worst, worstBillow, worstGrass, worstWithout);
                YardJudge(worstTravel < 0.002, "asked by a camera 100 m off, the same places have the same gust: {0:0.00000} at most", worstTravel);
            }

            SmallDrops(device, context, use, want, stands, start);
            YardCalm();
            _yardMap = false;
        }

        // The falling drops themselves, read back from the card: does each go with the gust at its own place, and do they, the rain that is drawn as a sheet and the splashes gather in the same pockets?
        private static void SmallDrops(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, YardMoment stands, Vector3D start)
        {
            const float dt = 1f / 60f;
            float sheets = TestSplashStrength * use.PrecipRipple * 1.6f;
            want.Lens = new Vector2(1.245f, 0.7f);
            using (var into = new YardPicture(device, 960, 540))
                foreach (bool snow in new[] { false, true })
                {
                    if (snow != TestSnow > 0.5f)
                        continue;
                    float down = snow ? 1.5f : 8f;
                    double worst = 0.0, jump = 0.0;
                    var went = new List<double>(); var asked = new List<double>();
                    int seen = 0, twice = 0, same = 0;
                    YardSee(context, into, stands, want.Lens, false);
                    YardPaint(context, into, 0.1f, new Vector3(0.1f));
                    Dictionary<int, RainDrops.One> last = null;
                    for (int n = 0; n < 40; n++)
                    {
                        Vector3 falls = SmallBlows(stands, start, 50.0 + n * dt, 1f, down);
                        YardSheets(device, context, use, stands, TestSplashHard, sheets);
                        YardFrame(device, context, into, stands, want, falls, dt, true, true, null, false);
                        if (n < 30)
                            continue;
                        RainDrops.One[] drops = RainDrops.Told(device, context);
                        RainDrops.Carrying(out Vector4 gust, out Vector4 gust2);
                        foreach (RainDrops.One one in drops)
                        {
                            Vector3 at = YardOwn(one.At);
                            seen++;
                            if (snow)
                                continue;
                            // (Rain is set back by its gust and its height: undone here, to ask the processor for the gust where it would be without.)
                            float high = (float)Math.Tanh((at.Y + gust.Z) / 6f), own = one.Faster / Math.Max(gust2.Y * (1f - high * high), 1e-6f);
                            if (gust2.Y * (1f - high * high) < 0.1f)
                                continue;
                            Vector3D place = stands.Camera + (Vector3D)YardWorld(new Vector3(at.X + own * gust.Y * high, 0f, at.Z));
                            float signal = Gusts.Mixed(place, 0.5f), expect = TestSmallWind * (Math.Max(0.1f, 1f + TestSplashStrength * signal) - 1f);
                            worst = Math.Max(worst, Math.Abs(own - expect));
                            went.Add(own); asked.Add(Gusts.At(stands.Camera + (Vector3D)YardWorld(new Vector3(at.X, 0f, at.Z))));
                        }

                        // From one frame to the next: a drop goes as far as its own speed takes it, and none jumps. (Known again by its size and the like, where only one near by has just those: now and then that is another drop.)
                        Dictionary<int, RainDrops.One> now = drops.Where(one => one.At.LengthSquared() < 100f).GroupBy(one => one.Kind).Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First());
                        if (last != null && !snow)
                            foreach (var pair in now)
                                if (last.TryGetValue(pair.Key, out RainDrops.One was))
                                {
                                    Vector3 step = YardOwn(pair.Value.At - was.At), should = new Vector3(TestSmallWind + 0.5f * (pair.Value.Faster + was.Faster), -down, 0f) * dt;
                                    float off = (step - should).Length();
                                    twice++;
                                    same += off < 0.06f ? 1 : 0;
                                    if (off < 0.5f)
                                        jump = Math.Max(jump, off);
                                }
                        last = now;
                    }

                    if (!snow)
                    {
                        YardJudge(seen > 1000 && worst < 0.12, "{0} drops read back: each goes at the speed of the gust at its own place, {1:0.000} m/s off at most; that speed goes with the gust right under it by {2:0.00} (1: all the way)", seen, worst, Follows(went, asked));
                        YardJudge(twice > 300 && same > 0.9 * twice, "{0} drops near by found again on the next frame: {1:0.0} in 100 are where their own speed takes them within 6 cm, and of those that are not all but the ones over half a metre off (another drop that looks the same) within {2:0.000} m", twice, 100.0 * same / Math.Max(twice, 1), jump);
                    }
                    else
                        YardJudge(seen > 1000, "{0} flakes read back", seen);
                }

            if (TestSnow > 0.5f)
                return;

            // Tile by tile, 4 m a side, over 40 m of open ground: the sheet, what lands and what falls, each against the gust that the processor has for the tile.
            const int tiles = 10;
            const float step_ = 4f, height = 2f;
            var gusts = new List<double>(); var without = new List<double>(); var falling = new List<double>(); var landing = new List<double>(); var speed = new List<double>(); var sheet = new List<double>(); var glass = new List<double>(); var pushed = new List<double>();
            want.Lens = new Vector2(1f, 1f);
            using (var into = new YardPicture(device, 640, 640))
            {
                YardSee(context, into, YardFrom(new Vector3(-60f, YardGround + height, 0f), 0f, 89.9f), want.Lens, false);
                YardPaint(context, into, 0.1f, new Vector3(0.1f));
                for (int z = 0; z < tiles; z++)
                    for (int x = 0; x < tiles; x++)
                    {
                        YardMoment now = YardFrom(new Vector3(-80f + (x + 0.5f) * step_, YardGround + height, (z + 0.5f - tiles / 2) * step_), 0f, 89.9f);
                        double fell = 0.0, landed = 0.0, fast = 0.0;
                        for (int n = 0; n < 24; n++)
                        {
                            Vector3 falls = SmallBlows(now, start, 80.0, 1f, 8f);
                            if (n == 0)
                                YardSheets(device, context, use, now, TestSplashHard, sheets);
                            YardFrame(device, context, into, now, want, falls, 1f / 60f, true, true, null, false);
                            landed += YardLanded(device, context, now, 1f / 60f).Count(one => Math.Abs(one.At.X - now.Eye.X) < 2f && Math.Abs(one.At.Z - now.Eye.Z) < 2f);
                            foreach (RainDrops.One one in RainDrops.Told(device, context))
                            {
                                Vector3 at = YardOwn(one.At);
                                if (Math.Abs(at.X) < 2f && Math.Abs(at.Z) < 2f) { fell += 1.0; fast += one.Faster; }
                            }
                        }

                        Vector3D place = now.Camera - (Vector3D)_yardUp * height;
                        double mean = 0.0, was = 0.0;
                        for (int n = 0; n < 16; n++)
                        {
                            Vector3D spot = place + (Vector3D)YardWorld(new Vector3((n % 4 - 1.5f), 0f, (n / 4 - 1.5f)));
                            mean += Gusts.At(spot) / 16.0;
                            was += Gusts.SignalWithout(Gusts.Wrapped(spot - Gusts.Travel(out _, out _), Gusts.Wrap)) / 16.0;
                        }

                        // (And a window that stands there: what lands on it, and how hard the wind presses the drops on it, after the gust has stood over it for two seconds.)
                        GlassGusts.Reset();
                        for (int n = 0; n < 120; n++)
                            GlassGusts.Step(place, 1f / 60f, 0.6f, sheets / 1.6f, Vector3.Zero, Gusts.Speed(1f, Gusts.At(place)));
                        glass.Add(GlassGusts.Sheet);
                        pushed.Add(Gusts.Speed(1f, Gusts.At(place)));
                        GlassGusts.Reset();
                        gusts.Add(mean); without.Add(mean - was); falling.Add(fell); landing.Add(landed); speed.Add(fast / Math.Max(fell, 1.0)); sheet.Add(Math.Max(1.0 + sheets * mean, 0.0));
                    }
            }

            YardJudge(Follows(gusts, falling) > 0.85 && Follows(gusts, landing) > 0.85 && Follows(gusts, speed) > 0.7,
                "100 tiles of 4 m: with the gust there go the number of falling drops by {0:0.00}, their speed by {1:0.00} and what lands by {2:0.00} (1: all the way; drops take half of the smallest size); {3:0} drops and {4:0} splashes", Follows(gusts, falling), Follows(gusts, speed), Follows(gusts, landing), falling.Sum(), landing.Sum());
            YardJudge(Follows(glass, landing) > 0.8 && Follows(glass, falling) > 0.8 && Follows(pushed, landing) > 0.8, "a window in the middle of each tile: what lands on the glass goes with the splashes round it by {0:0.00} and with the drops that fall there by {1:0.00}, the wind on the glass with the splashes by {2:0.00}", Follows(glass, landing), Follows(glass, falling), Follows(pushed, landing));
            // (And with the smallest size alone, in the tiles where the larger ones have next to nothing to say.)
            var calm = Enumerable.Range(0, gusts.Count).Where(n => Math.Abs(gusts[n] - without[n] - Mean(gusts.Zip(without, (a, b) => a - b))) < 0.25).ToList();
            YardJudge(calm.Count < 12 || Follows(calm.Select(n => without[n]).ToList(), calm.Select(n => landing[n]).ToList()) > 0.6,
                "in the {0} tiles where the larger gusts are about alike, what lands goes with the smallest size by {1:0.00}, what falls by {2:0.00}", calm.Count, Follows(calm.Select(n => without[n]).ToList(), calm.Select(n => landing[n]).ToList()), Follows(calm.Select(n => without[n]).ToList(), calm.Select(n => falling[n]).ToList()));
        }

        // The gusts round the camera from above, 80 m a side, small in a corner of a picture: light where the wind is strong. The arrow is the way the camera looks.
        private static void SmallInset(System.Drawing.Bitmap picture, YardMoment now, float side = 80f)
        {
            const int pixels = 100;
            int size = picture.Width / 6, edge = picture.Width / 80;
            using (var map = new System.Drawing.Bitmap(pixels, pixels))
            using (System.Drawing.Graphics pen = System.Drawing.Graphics.FromImage(picture))
            {
                for (int y = 0; y < pixels; y++)
                    for (int x = 0; x < pixels; x++)
                    {
                        int v = (int)(127.5f + 127f * Gusts.At(now.Camera + (Vector3D)YardWorld(new Vector3(((x + 0.5f) / pixels - 0.5f) * side, YardGround - now.Eye.Y, (0.5f - (y + 0.5f) / pixels) * side))));
                        map.SetPixel(x, y, System.Drawing.Color.FromArgb(v, v, v));
                    }

                pen.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                var at = new System.Drawing.Rectangle(picture.Width - size - edge, edge, size, size);
                pen.DrawImage(map, at);
                using (var line = new System.Drawing.Pen(System.Drawing.Color.FromArgb(255, 200, 40), 3f))
                {
                    pen.DrawRectangle(line, at);
                    float cx = at.X + size * 0.5f, cy = at.Y + size * 0.5f, far = size * 0.22f, a = (float)Math.Atan2(now.Ahead.X, now.Ahead.Z);
                    foreach (float turn in new[] { -0.72f, 0.72f })
                        pen.DrawLine(line, cx, cy, cx + far * (float)Math.Sin(a + turn), cy - far * (float)Math.Cos(a + turn));
                }

                using (var font = new System.Drawing.Font("Segoe UI", picture.Width / 110f, System.Drawing.GraphicsUnit.Pixel))
                    pen.DrawString("wind gusts, 80 x 80 m from above", font, System.Drawing.Brushes.White, at.X, at.Bottom + 4);
            }
        }

        private static void SmallSave(Device device, DeviceContext context, YardPicture into, YardMoment now, float white, string path)
        {
            string plain = path + ".tmp.png";
            YardSave(YardRead(device, context, into), into.Wide, into.Tall, 1f / Math.Max(white, 1e-6f), plain);
            using (var picture = new System.Drawing.Bitmap(plain))
            {
                SmallInset(picture, now);
                picture.Save(path, System.Drawing.Imaging.ImageFormat.Jpeg);
            }

            File.Delete(plain);
        }

        // Ten seconds from standing height over open ground, in rain or (Sky.TestSnow 1) snow; with snow blown along the ground as well where TestBlown is over nought. As it was, and with the smallest gusts.
        private static void SmallWaves(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want)
        {
            bool snow = TestSnow > 0.5f, blown = snow && TestBlown > 0f;
            float down = snow ? 1.5f : 8f, sheets = TestSplashStrength * (snow ? use.SnowRipple : use.PrecipRipple) * 1.6f;
            want.Lens = new Vector2(1.245f, 0.7f);
            int wide = (int)Math.Max(TestSplashWide, 640f);
            // (Snow is seen against the deck and the walls of the yard, blown snow over the open ground beside it, rain on open ground.)
            YardMoment stands = blown ? YardFrom(new Vector3(-62f, 0.55f, -30f), 25f, 4f) : snow ? YardFrom(new Vector3(-30f, 0.55f, -14f), 65f, 3f) : TestSmallDeck > 0f ? YardFrom(new Vector3(-4f, 1.75f, -14f), 8f, 12f) : YardFrom(new Vector3(-80f, 0.6f, 0f), 0f, 7f);     // (in the middle of SmallField's 80 m, and at the same moment)
            float white = TestSplashShown > 0f ? 1f / TestSplashShown : 0f;
            ShaderBin.Built built = blown ? ShaderBin.Compile(GustText + SmallText, "PSSmallDrift", "ps_5_0") : null;
            PixelShader drift = built != null ? new PixelShader(device, built.Bytecode) : null;
            try
            {
                using (var into = new YardPicture(device, wide, wide * 9 / 16))
                {
                    YardSee(context, into, stands, want.Lens, false);
                    Vector3D begins = SmallBegins(stands, 8f, TestSmallSeconds);
                    foreach (float small in new[] { 0f, 1f })
                    {
                        if (TestSmallOnly >= 0f && small != TestSmallOnly)
                            continue;
                        string folder = Path.Combine(TestSplashOut, (blown ? "blown-" : snow ? "snow-" : "rain-") + (small > 0f ? "after" : "before") + TestSplashTag);
                        Directory.CreateDirectory(folder);
                        int frames = (int)(TestSmallSeconds * TestSmallFrames), before = 40;
                        double thick = 0.0;
                        for (int n = -before; n < frames; n++)
                        {
                            double seconds = 30.0 + n / TestSmallFrames;
                            Vector3 falls = SmallBlows(stands, begins, seconds, small, down);
                            if (blown)
                                SmallBlownMap(device, context, use, stands);
                            else
                                YardSheets(device, context, use, stands, TestSplashHard, sheets);
                            if (n == 0 && white <= 0f)
                                white = snow ? _yardWhite : YardWhite(YardLanded(device, context, stands, 1f / 60f, true));
                            YardPaint(context, into, white * (snow ? 0.75f : 1f), new Vector3(0.3f, 0.34f, 0.4f) * white);
                            if (n >= 0 && drift != null)
                                thick += SmallDriftOver(device, context, into, stands, want, drift, n % 30 == 0);
                            YardFrame(device, context, into, stands, want, falls, 1f / TestSmallFrames, true, true, null, false);
                            if (n >= 0)
                                SmallSave(device, context, into, stands, white, Path.Combine(folder, n.ToString("0000", CultureInfo.InvariantCulture) + ".jpg"));
                        }

                        YardSay("  {0}: {1} pictures; white {2:0.00000}{3}", folder, frames, white, blown ? string.Format(CultureInfo.InvariantCulture, "; blown snow hides {0:0.000} of the picture on the mean", thick / Math.Ceiling(frames / 30.0)) : "");
                    }
                }
            }
            finally { YardCalm(); _yardMap = false; drift?.Dispose(); built?.Dispose(); }
        }

        // The sky's constants for the yard, as YardFrame has them, with level ground deep in snow round the camera.
        private static Constants SmallGround(YardMoment now, Resolved use)
        {
            float over = now.Eye.Y - YardGround;
            Constants data = _testData;
            data.Right = new Vector4(YardWorld(now.Right), data.Right.W);
            data.Up = new Vector4(YardWorld(now.Up), data.Up.W);
            data.Back = new Vector4(-YardWorld(now.Ahead), data.Back.W);
            data.Shift = new Vector4(0f, 0f, data.Shift.Z, data.Shift.W);
            data.Lens = new Vector4(1.245f, 0.7f, 0f, 1f);
            data.Drifty = new Vector4(1f, use.SnowDriftHeight, use.SnowDriftWind, use.SnowDriftFar);
            data.DriftMore = new Vector4(over, TestSmallWind, use.SnowDriftLikely, use.SnowDriftWhite);
            data.NearAt = new Vector4(0f, 0f, 0f, 400f);
            float middle = new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z).Length();
            data.NearEast = new Vector4(_yardEast, middle - over);
            data.NearNorth = new Vector4(_yardNorth, use.SnowDriftBright);
            data.Falls.Z = 1f;
            data.TuneC.W = 0f;
            YardBlows(ref data, now);
            return data;
        }

        private static void SmallBlownMap(Device device, DeviceContext context, Resolved use, YardMoment now)
        {
            var level = new Vector4[2 * NearGround.Side * NearGround.Side];
            for (int n = 0; n < level.Length; n++)
                level[n].Y = 1f;
            context.UpdateSubresource(level, _near, 0, NearGround.Side * 16);
            Constants data = SmallGround(now, use);
            data.Tall.Y = 0f;           // (nothing falls but what is blown)
            _testData.Tall.Y = 0f;
            _testData.Drifty = data.Drifty; _testData.DriftMore = data.DriftMore; _testData.NearAt = data.NearAt; _testData.NearEast = data.NearEast; _testData.NearNorth = data.NearNorth;
            context.UpdateSubresource(ref data, _constants);
            float shower = TestShower;
            TestShower = -1f;
            SmallBind(context);
            TestRainMap(device, context, use);
            TestShower = shower;
            _yardMap = true;
        }

        private static void SmallBind(DeviceContext context)
        {
            context.VertexShader.Set(_vs);
            context.InputAssembler.InputLayout = null;
            context.PixelShader.SetConstantBuffer(0, _constants);
            context.PixelShader.SetSampler(0, _round); context.PixelShader.SetSampler(1, _exact); context.PixelShader.SetSampler(2, _tile); context.PixelShader.SetSampler(3, _smooth);
            context.PixelShader.SetShaderResource(0, _mapView);
            context.PixelShader.SetShaderResource(2, _puffView);
            context.PixelShader.SetShaderResource(9, _liftView);
            context.PixelShader.SetShaderResource(10, _blueView);
            context.PixelShader.SetShaderResource(26, _keptView);
            context.PixelShader.SetShaderResource(27, _nearView);
        }

        // Blown snow as the sky's own walk has it (DriftWalk), laid over the picture at full size. Gives back how much of it is hidden, if that is asked.
        private static double SmallDriftOver(Device device, DeviceContext context, YardPicture into, YardMoment now, RainDrops.Wanted want, PixelShader drift, bool told)
        {
            Constants data = SmallGround(now, Resolved.Now);
            context.UpdateSubresource(ref data, _constants);
            Target(device, into.Wide, into.Tall, Format.R16G16B16A16_Float, out Texture2D picture, out RenderTargetView target, out ShaderResourceView view);
            double hidden = 0.0;
            try
            {
                SmallBind(context);
                context.PixelShader.SetShaderResource(1, into.DepthView);
                context.OutputMerger.SetBlendState(null);
                context.OutputMerger.SetRenderTargets(target);
                context.Rasterizer.SetViewport(0, 0, into.Wide, into.Tall);
                context.PixelShader.Set(drift);
                context.Draw(3, 0);
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                context.PixelShader.SetShaderResource(1, null);
                float[] was = YardRead(device, context, into);
                float[] over = SmallRead(device, context, picture);
                var light = new Half4[into.Wide * into.Tall];
                for (int n = 0; n < light.Length; n++)
                {
                    float left = 1f - Sat(over[n * 4 + 3]);
                    hidden += 1f - left;
                    light[n] = new Half4(was[n * 3] * left + over[n * 4], was[n * 3 + 1] * left + over[n * 4 + 1], was[n * 3 + 2] * left + over[n * 4 + 2], 1f);
                }

                fixed (Half4* from = light)
                    context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, into.Wide * 8, 0), into.Picture, 0);
                context.CopyResource(into.Picture, into.Behind);
                return told ? hidden / light.Length : 0.0;
            }
            finally { view.Dispose(); target.Dispose(); picture.Dispose(); }
        }

        private static float[] SmallRead(Device device, DeviceContext context, Texture2D from)
        {
            Texture2DDescription d = from.Description;
            d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read;
            var all = new float[d.Width * d.Height * 4];
            using (var read = new Texture2D(device, d))
            {
                context.CopyResource(from, read);
                SharpDX.DataBox box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < d.Height; y++)
                {
                    var row = (ushort*)((byte*)box.DataPointer + y * box.RowPitch);
                    for (int x = 0; x < d.Width * 4; x++)
                        all[y * d.Width * 4 + x] = FromHalf(row[x]);
                }

                context.UnmapSubresource(read, 0);
            }

            return all;
        }

        // A film from high above, 80 by 80 m of open ground, for ten seconds: the gusts, where splashes land as it was, and with the smallest gusts. Looked for from a camera low over one part of the ground after another.
        // (tools: ffmpeg puts them beside each other.) Pictures of points: gusts, before, after.
        private static void SmallField(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want)
        {
            const float side = 80f, step = 8f, high = 4f;
            const int scale = 9;
            int pixels = (int)side * scale, stations = (int)(side / step), frames = (int)(TestSmallSeconds * TestSmallFrames);
            float sheets = TestSplashStrength * use.PrecipRipple * 1.6f, dt = 1f / TestSmallFrames;
            want.Lens = new Vector2(1f, 1f);
            want.Close = 10f;           // (every splash out to the corners of a part, or each part would be thinner at its rim)
            Func<int, int, YardMoment> over = (x, z) => YardFrom(new Vector3(-side - 40f + (x + 0.5f) * step, YardGround + high, (z + 0.5f) * step - side * 0.5f), 0f, 89.9f);
            YardMoment middle = YardFrom(new Vector3(-side * 0.5f - 40f, YardGround + 1.75f, 0f), 0f, 0f);
            Vector3D begins = SmallBegins(YardFrom(new Vector3(-80f, 0.6f, 0f), 0f, 7f), 8f, TestSmallSeconds);
            var names = new[] { "gusts", "before", "after" };
            foreach (string name in names)
                Directory.CreateDirectory(Path.Combine(TestSplashOut, "field-" + name + TestSplashTag));
            try
            {
                using (var into = new YardPicture(device, 512, 512))
                {
                    YardSee(context, into, over(0, 0), want.Lens, false);
                    YardPaint(context, into, 0.1f, new Vector3(0.1f));
                    var light = new[] { null, new float[pixels, pixels], new float[pixels, pixels] };
                    var all = new int[3];
                    for (int n = -4; n < frames; n++)
                    {
                        double seconds = 30.0 + n * dt;
                        for (int way = 0; way < 3; way++)
                        {
                            float small = way == 1 ? 0f : 1f;
                            if (way > 0)
                            {
                                for (int j = 0; j < pixels; j++)
                                    for (int i = 0; i < pixels; i++)
                                        light[way][i, j] *= 0.72f;
                                for (int z = 0; z < stations; z++)
                                    for (int x = 0; x < stations; x++)
                                    {
                                        YardMoment now = over(x, z);
                                        Vector3 falls = SmallBlows(now, begins, seconds, small, 8f);
                                        falls.X = TestSmallWind;
                                        SmallSheet(device, context, use, now, TestSplashHard, sheets, step);
                                        YardFrame(device, context, into, now, want, falls, dt, false, false, null, false);
                                        foreach (Landed one in YardLanded(device, context, now, dt))
                                        {
                                            Vector3 at = one.At - now.Eye;
                                            if (Math.Abs(at.X) >= step * 0.5f || Math.Abs(at.Z) >= step * 0.5f) continue;
                                            float i = (x * step + at.X + step * 0.5f) * scale, j = (z * step + at.Z + step * 0.5f) * scale;
                                            for (int v = -1; v < 1; v++)
                                                for (int u = -1; u < 1; u++)
                                                    light[way][MathHelper.Clamp((int)i + u, 0, pixels - 1), MathHelper.Clamp((int)j + v, 0, pixels - 1)] += 0.5f;
                                            all[way]++;
                                        }
                                    }
                            }

                            if (n < 0)
                                continue;
                            SmallBlows(middle, begins, seconds, 1f, 8f);
                            using (var picture = new System.Drawing.Bitmap(pixels, pixels, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                            {
                                System.Drawing.Imaging.BitmapData bits = picture.LockBits(new System.Drawing.Rectangle(0, 0, pixels, pixels), System.Drawing.Imaging.ImageLockMode.WriteOnly, picture.PixelFormat);
                                int which = way;
                                System.Threading.Tasks.Parallel.For(0, pixels, j =>
                                {
                                    var row = (byte*)bits.Scan0 + (pixels - 1 - j) * bits.Stride;
                                    for (int i = 0; i < pixels; i++)
                                    {
                                        float v = which == 0 ? 0.5f + 0.5f * Gusts.At(middle.Camera + (Vector3D)YardWorld(new Vector3((i + 0.5f) / scale - side * 0.5f, -1.75f, (j + 0.5f) / scale - side * 0.5f))) : 0.08f + light[which][i, j];
                                        row[i * 3] = row[i * 3 + 1] = row[i * 3 + 2] = (byte)(255f * MathHelper.Clamp(v, 0f, 1f));
                                    }
                                });
                                picture.UnlockBits(bits);
                                picture.Save(Path.Combine(TestSplashOut, "field-" + names[way] + TestSplashTag, n.ToString("0000", CultureInfo.InvariantCulture) + ".png"));
                            }
                        }
                    }

                    YardSay("  {0} frames; landed: {1} as it was, {2} with the smallest gusts", frames, all[1], all[2]);
                    YardJudge(Math.Abs(all[2] / Math.Max((double)all[1], 1.0) - 1.0) < 0.1, "as many land in all on these 80 m within a tenth: {0:0.000}", all[2] / Math.Max((double)all[1], 1.0));
                }
            }
            finally { YardCalm(); _yardMap = false; }
        }

        // The map of the rain with its sheets right round the camera alone, for a camera that looks at a few metres.
        private static void SmallSheet(Device device, DeviceContext context, Resolved use, YardMoment now, float hard, float sheets, float near)
        {
            const int side = 384;
            float reach = Math.Max(_testData.FallsAt.W, 100f) * 2.5f;
            if (_yardGusted == null)
                _yardGusted = new float[side * side];
            int far = (int)Math.Ceiling(1.5f * near / (2f * reach / side)) + 6;
            for (int y = side / 2 - far; y < side / 2 + far; y++)
                for (int x = side / 2 - far; x < side / 2 + far; x++)
                    _yardGusted[x + y * side] = Math.Max(1f + sheets * Gusts.At(now.Camera + (Vector3D)(_yardEast * (((x + 0.5f) / side * 2f - 1f) * reach) + _yardNorth * (((y + 0.5f) / side * 2f - 1f) * reach))), 0f);
            _testShowerGusts = _yardGusted;
            YardRain(device, context, use, hard);
            _testShowerGusts = null;
            _yardHard = hard;
            _yardSheets = sheets;
        }

        // What the smallest gusts take on the card at 3840 x 2160, in the hardest rain (or snow): each part that asks for a gust, with them and without, in turn.
        private static void SmallCost(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want)
        {
            bool snow = TestSnow > 0.5f;
            float down = snow ? 1.5f : 8f, sheets = TestSplashStrength * use.PrecipRipple * 1.6f, splashes = WeatherState.Splashes;
            const float dt = 1f / 90f;
            Vector3D start = new Vector3D(100.0, 0.0, 700.0);
            try
            {
                using (var into = new YardPicture(device, 3840, 2160))
                {
                    YardMoment now = YardFrom(new Vector3(-2f, 1.75f, -14f), 0f, 8f);
                    YardSee(context, into, now, want.Lens, false);
                    YardPaint(context, into, 0.1f, new Vector3(0.1f));
                    var parts = new Dictionary<string, List<double>[]>();
                    Action nothing = () => { };
                    for (int round = 0; round < 7; round++)
                        for (int way = 0; way < 2; way++)
                        {
                            Vector3 falls = SmallBlows(now, start, 50.0, way, down);
                            YardSheets(device, context, use, now, 1f, sheets);
                            Action<string, Action> took = (name, work) =>
                            {
                                if (!parts.TryGetValue(name, out List<double>[] of)) parts[name] = of = new[] { new List<double>(), new List<double>() };
                                of[way].Add(TestTook(device, context, work));
                            };
                            took("falling drops and splashes, all of it", () => { WeatherState.Splashes = splashes; YardFrame(device, context, into, now, want, falls, dt, true, true, null); });
                            took("falling drops alone", () => { WeatherState.Splashes = 0f; YardFrame(device, context, into, now, want, falls, dt, true, true, null); });
                            WeatherState.Splashes = splashes;
                            Constants data = SmallGround(now, use);
                            if (!snow) data.Drifty.X = 0f;
                            data.Tall.Y = _testData.Tall.Y;
                            context.UpdateSubresource(ref data, _constants);
                            float shower = TestShower;
                            TestShower = -1f;
                            took("the map of the rain round the camera", () => { SmallBind(context); TestRainMap(device, context, use); });
                            TestShower = shower;
                        }

                    if (!snow)
                    {
                        SmallBlows(now, start, 50.0, 1f, down);
                        Constants data = SmallGround(now, use);
                        context.UpdateSubresource(ref data, _constants);
                        var said = new System.Text.StringBuilder("  a look at the field, in ms for a million of them:");
                        double none = 0.0;
                        foreach (string entry in new[] { "PSLookNone", "PSLookWas", "PSLookShared", "PSLookNow", "PSLookPicture" })
                            using (ShaderBin.Built built = ShaderBin.Compile(GustText + SmallLooks, entry, "ps_5_0"))
                            using (var look = new PixelShader(device, built.Bytecode))
                            {
                                double took = TestTook(device, context, () =>
                                {
                                    SmallBind(context);
                                    context.PixelShader.SetShaderResource(1, null);
                                    context.OutputMerger.SetBlendState(null);
                                    context.OutputMerger.SetRenderTargets(into.Target);
                                    context.Rasterizer.SetViewport(0, 0, into.Wide, into.Tall);
                                    context.PixelShader.Set(look);
                                    context.Draw(3, 0);
                                    context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                                });
                                if (entry == "PSLookNone") none = took;
                                else said.AppendFormat(CultureInfo.InvariantCulture, " {0} {1:0.0000};", entry.Substring(6), (took - none) / 8.2944);
                            }

                        YardSay(said.ToString());
                    }

                    foreach (var one in parts)
                    {
                        one.Value[0].Sort(); one.Value[1].Sort();
                        YardSay("  {0}: without {1:0.0000} ms ({2:0.0000} to {3:0.0000}), with {4:0.0000} ({5:0.0000} to {6:0.0000}): {7:+0.0000;-0.0000}", one.Key, one.Value[0][3], one.Value[0][0], one.Value[0][6], one.Value[1][3], one.Value[1][0], one.Value[1][6], one.Value[1][3] - one.Value[0][3]);
                    }
                }
            }
            finally { WeatherState.Splashes = splashes; YardCalm(); _yardMap = false; }
        }
    }
}
