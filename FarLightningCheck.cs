using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // For the checks (tools/far-lightning-check.ps1): distant lightning outside the game, on a planet with weather a long run has kept or in a made-up scene. How many storms there are and what the search through them
    // costs; pictures of the same sky at several moments, with and without the flashes; and what the flashes cost on the card.
    internal static partial class Lightning
    {
        /// <summary>For the checks: none is given a full light.</summary>
        internal static bool TestNoFull;

        /// <summary>And how fast the weather runs, times the player's time.</summary>
        internal static double TestRate = 1.0;

        /// <summary>Has the lightning go on for so long, sixty times a second, by a clock of its own. Gives how many flashes there were of far storms, and of near ones.</summary>
        internal static Vector2I TestRun(Vector3D camera, double seconds)
        {
            if (TestNow == 0)
                TestNow = 1000000000L;
            long until = TestNow + (long)(seconds * System.Diagnostics.Stopwatch.Frequency);
            using (ConditionsView view = Conditions.Take())
                Conditions.HoldClock(view.Clock, TestRate);
            int far = 0, near = 0;
            while (TestNow < until)
            {
                TestNow += System.Diagnostics.Stopwatch.Frequency / 60;
                long was = _made;
                Update(camera);
                if (_made == was)
                    continue;
                lock (Sync)
                {
                    if (Flashes.Count > 0 && Flashes[Flashes.Count - 1].Far) far++; else near++;
                }
            }

            return new Vector2I(far, near);
        }

        /// <summary>For the checks: in how many frames of so many seconds a bolt throws its shadow on what is round the camera (BoltShadow.cs: one with a full light, within its nine kilometres), and how
        /// bright that is in each against its own most; and how often the hills are asked for.</summary>
        internal static string TestShaded(Vector3D camera, double seconds)
        {
            Stop();
            TestNow = 4000000000L;
            FarDrawn = true;
            using (ConditionsView view = Conditions.Take())
                Conditions.HoldClock(view.Clock, TestRate);
            int frames = (int)(seconds * 60.0), lit = 0, far = 0, bolts = 0, hills = 0, near = 0, nearFull = 0;
            double[] over = { 0.005, 0.01, 0.02, 0.05, 0.1 };
            var bright = new int[over.Length];
            var most = new Dictionary<float, float>();
            var into = new FarLight[FarMost];
            var coming = new List<KeyValuePair<Vector4, Vector4>>();
            for (int n = 0; n < frames; n++)
            {
                TestNow += System.Diagnostics.Stopwatch.Frequency / 60;
                int was = _made;
                Update(camera);
                lock (Sync)
                    if (_made != was && Flashes.Count > 0 && Flashes[Flashes.Count - 1].Bolt && Vector3D.Distance(Flashes[Flashes.Count - 1].To, camera) < 5000.0)
                    {
                        near++;
                        nearFull += Flashes[Flashes.Count - 1].Full ? 1 : 0;
                    }
                Coming(camera, coming);
                foreach (KeyValuePair<Vector4, Vector4> one in coming)
                    if (!most.ContainsKey(one.Value.W) && one.Value.X * one.Value.X + one.Value.Y * one.Value.Y + one.Value.Z * one.Value.Z < 9000f * 9000f)
                    {
                        most.Add(one.Value.W, 0f);
                        hills++;
                    }
                far += FarFill(camera, into) > 0 ? 1 : 0;
                Fill(camera, out Vector4 at0, out Vector4 to0, out _, out Vector4 at1, out Vector4 to1, out _);
                lit += at0.W > 0f ? 1 : 0;
                double best = 0.0;
                foreach (KeyValuePair<Vector4, Vector4> one in new[] { new KeyValuePair<Vector4, Vector4>(at0, to0), new KeyValuePair<Vector4, Vector4>(at1, to1) })
                    if (one.Key.W > 0f && one.Value.W >= 0f && most.TryGetValue(one.Value.W, out float had))
                    {
                        most[one.Value.W] = had = Math.Max(had, one.Key.W);
                        // (Its most is not known before it has struck: on its way down it has a fifteenth.)
                        best = Math.Max(best, had < 0.15 * Resolved.Now.LightningLight ? 1.0 : one.Key.W / had);
                    }

                bolts += best > 0.0 ? 1 : 0;
                for (int k = 0; k < over.Length; k++)
                    bright[k] += best > over[k] ? 1 : 0;
            }

            return string.Format(CultureInfo.InvariantCulture, "\n  {0:0} s: a flash of the two full ones is lit in {1:0.0}% of the frames, one of the cheap ones in {2:0.0}%; a bolt throws its shadow in {3:0.0}%, hills {4:0.00} times a second; the frames in which that bolt gives more than 0.5, 1, 2, 5, 10% of its most: {5}; of {6} bolts within 5 km, {7} got one of the full lights", seconds,
                100.0 * lit / frames, 100.0 * far / frames, 100.0 * bolts / frames, hills / seconds, string.Join(", ", bright.Select(v => (100.0 * v / frames).ToString("0.0", CultureInfo.InvariantCulture))), near, nearFull);
        }

        /// <summary>For the checks: one update of a flight, a sixtieth of a second on, and what is lit then. Every flash is held to three things: what the two drawings have of its light together is what it gives
        /// itself, without a jump; it is not hidden whole by the planet; and it is over when it says it is.</summary>
        internal sealed class Flight
        {
            public int Made, Near, Under, MostLit, MostFull, Hidden, NotFound, Late;
            public double Jump, Off, MostMs;
            private readonly Dictionary<long, double> _was = new Dictionary<long, double>();
            private readonly FarLight[] _lit = new FarLight[FarMost];
            public readonly List<double> Asides = new List<double>();

            public void Step(Vector3D camera, Vector3D centre, float low, double under)
            {
                TestNow += System.Diagnostics.Stopwatch.Frequency / 60;
                int was = _made;
                long began = System.Diagnostics.Stopwatch.GetTimestamp();
                Update(camera);
                MostMs = Math.Max(MostMs, (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                double away = (camera - centre).Length();
                var now = new Dictionary<long, double>();
                int cheap = FarFill(camera, _lit), full = 0;
                Fill(camera, out Vector4 at0, out _, out _, out Vector4 at1, out _, out _);
                lock (Sync)
                {
                    foreach (Flash flash in Flashes)
                    {
                        double aged = Seconds(flash.Start, TestNow);
                        bool fresh = flash.Start == TestNow;
                        if (fresh && _made != was)
                        {
                            Made++;
                            Near += flash.Far ? 0 : 1;
                            Vector3D way = Vector3D.Normalize(flash.At - centre);
                            Under += Math.Acos(Math.Min(Vector3D.Dot(way, (camera - centre) / away), 1.0)) * low < under ? 1 : 0;
                            double high = (flash.At - centre).Length() - low;
                            if (!OverTheEdge(Vector3D.Dot(way, (camera - centre) / away), away, low, high + flash.Over + 1000.0))
                                Hidden++;
                            // (In the cloud that it is of, as that stands now.)
                            using (ConditionsView view = Conditions.Take())
                            using (CloudCells.ReadCurrent(out CloudInterval cells))
                            {
                                double least = double.MaxValue;
                                for (int kind = 1; kind < 3; kind++)
                                    foreach (int n in cells.Charged[kind])
                                    {
                                        Cell one = cells.At(kind, n, view.Clock);
                                        if (one.Radius > 1f)
                                            least = Math.Min(least, Math.Max(Vector3D.Distance(flash.At, centre + (Vector3D)one.Way * (low + one.Base + 0.45f * one.Height)) / Math.Max(one.Radius, one.Height), 0.0));
                                    }
                                Off = Math.Max(Off, least);
                                NotFound += least > 1.3 ? 1 : 0;
                            }
                        }

                        if (aged > flash.Lasts && Bright(flash, aged) > 0f)
                            Late++;
                        double bright = Bright(flash, aged) * Resolved.Now.LightningLight, has = 0.0;
                        Vector3 at = (Vector3)(flash.At - camera);
                        for (int n = 0; n < cheap; n++)
                            has += ((Vector3)(new Vector3(_lit[n].At.X, _lit[n].At.Y, _lit[n].At.Z) - at)).LengthSquared() < 1f ? _lit[n].At.W : 0.0;
                        foreach (Vector4 one in new[] { at0, at1 })
                            if (one.W > 0f && (new Vector3(one.X, one.Y, one.Z) - at).LengthSquared() < 1f)
                            {
                                has += one.W;
                                full++;
                            }
                        if (bright > 0.02)
                        {
                            now[flash.Start * 7 + (long)(flash.Seed * 1000f)] = has / bright;
                            if (_was.TryGetValue(flash.Start * 7 + (long)(flash.Seed * 1000f), out double before))
                                Jump = Math.Max(Jump, Math.Abs(has / bright - before));
                        }
                    }
                }

                MostLit = Math.Max(MostLit, cheap);
                MostFull = Math.Max(MostFull, full);
                _was.Clear();
                foreach (KeyValuePair<long, double> one in now)
                    _was[one.Key] = one.Value;
            }

            /// <summary>Whether anything is still lit after so many seconds in which no more are made.</summary>
            public int After(Vector3D camera, double seconds)
            {
                TestNow += (long)(seconds * System.Diagnostics.Stopwatch.Frequency);
                Fill(camera, out Vector4 at0, out _, out _, out _, out _, out _);
                return FarFill(camera, _lit) + (at0.W > 0f ? 1 : 0);
            }
        }

        internal static List<double[]> TestSpots(Vector3D camera) =>
            FarSpots.Select(one => new[] { Vector3D.Distance(one.Ground, camera), one.Strength, one.Often / Math.Max(FarRate(Resolved.Now.Lightning, one.Strength, _farClock), 1e-9), one.Tall, one.Wide, one.Often }).ToList();

        /// <summary>For the checks: a flash in the middle of a storm, as Update puts one there.</summary>
        internal static FarLight TestLight(Vector3D from, Vector3D camera, Vector3 up, float wide, float tall, float power, bool bolt)
        {
            Vector3D at = from + (Vector3D)up * (0.45 * tall) - camera;
            return new FarLight
            {
                At = new Vector4((Vector3)at, power), To = new Vector4((Vector3)(bolt ? from - (Vector3D)up * 1200.0 - camera : at), bolt ? 3.7f : -1f),
                Hue = new Vector4(Vector3.One, 1f), Body = new Vector4(wide, 0.55f * tall, 0.45f * tall, 0f),
            };
        }
    }

    internal static unsafe partial class Sky
    {
        /// <summary>For the checks: the moments pictures are taken of, seconds from now, each to its own file; how often over the light is drawn to be timed (0: not); what it said.</summary>
        internal static double[] TestFarMoments;
        internal static string[] TestFarPaths;
        internal static int TestFarTime;
        internal static string TestFarSaid = "";
        internal static Vector3D TestFarCentre;

        /// <summary>For the checks: what the middle of a made-up scene stands over, and which way is right there (nought: under the camera, and as the picture has it).</summary>
        internal static Vector3 TestSceneAt, TestSceneRight;

        // In the offline picture, where the game has CloudDraw.Distant.
        private static void TestDistant(Device device, DeviceContext context, Vector3D middle, int wide, int tall, Texture2D picture, bool floaty)
        {
            Vector3D camera = TestFarCentre - middle;
            if (TestFarTime > 0 && TestFarLights != null)
            {
                Lightning.FarLight[] lights = TestFarLights;
                var none = new Lightning.FarLight[0];
                var said = new StringBuilder();
                using (var done = new Query(device, new QueryDescription { Type = QueryType.Event }))
                {
                    List<double> on = new List<double>(), off = new List<double>(), made = new List<double>();
                    for (int round = 0; round < 32; round++)
                    {
                        TestFarLights = round % 2 == 0 ? lights : none;
                        context.End(done);
                        while (!context.GetData(done, out int before) || before == 0) { device.DeviceRemovedReason.CheckError(); }
                        long began = System.Diagnostics.Stopwatch.GetTimestamp();
                        for (int again = 0; again < TestFarTime; again++)
                            CloudDraw.Distant(device, context, camera, wide, tall);
                        long given = System.Diagnostics.Stopwatch.GetTimestamp();
                        context.End(done);
                        while (!context.GetData(done, out int after) || after == 0) { device.DeviceRemovedReason.CheckError(); }
                        double took = (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / TestFarTime;
                        if (round < 4)
                            continue;       // (the card wakes up)
                        if (round % 2 == 0)
                        {
                            on.Add(took);
                            made.Add((given - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / TestFarTime);
                            if (round == 4)
                                said.AppendFormat(CultureInfo.InvariantCulture, "\n  {0} flashes given, {1} drawn, over {2:0.00} pictures in all, {3} channels", lights.Length, FarFlashesDrawn, FarFlashPixels / ((double)wide * tall), FarBoltsDrawn);
                        }
                        else
                            off.Add(took);
                    }

                    // (The PC may be at other work meanwhile, which only ever makes a turn longer: the middle one of the fourteen turns, and the quickest.)
                    on.Sort();
                    off.Sort();
                    made.Sort();

                    said.AppendFormat(CultureInfo.InvariantCulture, "\n  on the card {0:0.0000} ms a frame with them ({1:0.0000} the quickest turn), {2:0.0000} without; the processor's part {3:0.0000} ms ({4:0.0000})", on[on.Count / 2], on[0], off[off.Count / 2], made[made.Count / 2], made[0]);
                }

                TestFarLights = lights;
                TestFarSaid += said;
                if (_farFlashFault.Length > 0)
                    TestFarSaid += "\n  FAULT: " + _farFlashFault;
            }

            if (TestFarMoments == null)
            {
                if (TestFarTime == 0)
                    CloudDraw.Distant(device, context, camera, wide, tall);
                return;
            }

            Texture2DDescription d = picture.Description;
            using (var before = new Texture2D(device, new Texture2DDescription { Width = wide, Height = tall, MipLevels = 1, ArraySize = 1, Format = d.Format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default }))
            using (var read = new Texture2D(device, new Texture2DDescription { Width = wide, Height = tall, MipLevels = 1, ArraySize = 1, Format = d.Format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }))
            {
                context.CopyResource(picture, before);
                double at = 0.0;
                for (int n = 0; n < TestFarMoments.Length; n++)
                {
                    bool none = double.IsNaN(TestFarMoments[n]);
                    if (n > 0)
                        context.CopyResource(before, picture);
                    if (!none)
                    {
                        if (TestFarLights == null)
                            Lightning.TestRun(camera, TestFarMoments[n] - at);
                        at = TestFarMoments[n];
                        CloudDraw.Distant(device, context, camera, wide, tall);
                    }

                    context.CopyResource(picture, read);
                    SharpDX.DataBox box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    try
                    {
                        if (!floaty)
                            throw new InvalidOperationException("wants Sky.TestScreen=1");
                        var pixels = new byte[wide * tall * 4];
                        float mean;
                        double sum = 0.0, most = 0.0;
                        for (int y = 0; y < tall; y++)
                        {
                            float* line = (float*)((byte*)box.DataPointer + y * box.RowPitch);
                            for (int x = 0; x < wide; x++)
                            {
                                double light = line[x * 4] * 0.3 + line[x * 4 + 1] * 0.6 + line[x * 4 + 2] * 0.1;
                                sum += light;
                                most = Math.Max(most, light);
                            }
                        }

                        fixed (byte* to = pixels)
                            mean = TourScreen.Show((byte*)box.DataPointer, box.RowPitch, wide, tall, 0.8f, null, to);
                        TestFarSaid += string.Format(CultureInfo.InvariantCulture, "\n  {0}: {1} flashes, {2} channels; the light the exposure goes by {3:0.0000}, mean {4:0.000000}, most {5:0.0000}", Path.GetFileName(TestFarPaths[n]),
                            none ? 0 : FarFlashesDrawn, none ? 0 : FarBoltsDrawn, mean, sum / ((double)wide * tall), most);
                        using (var bitmap = new System.Drawing.Bitmap(wide, tall, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                        {
                            var into = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, wide, tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                            for (int y = 0; y < tall; y++)
                            {
                                byte* line = (byte*)into.Scan0 + y * into.Stride;
                                for (int x = 0; x < wide; x++)
                                {
                                    line[x * 4] = pixels[(y * wide + x) * 4 + 2];
                                    line[x * 4 + 1] = pixels[(y * wide + x) * 4 + 1];
                                    line[x * 4 + 2] = pixels[(y * wide + x) * 4];
                                    line[x * 4 + 3] = 255;
                                }
                            }

                            bitmap.UnlockBits(into);
                            bitmap.Save(TestFarPaths[n], System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    finally
                    {
                        context.UnmapSubresource(read, 0);
                    }
                }
            }

            if (_farFlashFault.Length > 0)
                TestFarSaid += "\n  FAULT: " + _farFlashFault;
        }
    }

    internal sealed partial class WeatherMap
    {
        /// <summary>
        /// `asked`, name=value with ; between: state (a file a run has kept) or scene (ConditionScenes). way (latitude,longitude of what is under the camera; none: where on the dark side the most storms are in view).
        /// from (radii from the planet's middle) or high (metres over the low ground), and then storm (the camera stands so many metres along the ground from the fiercest storm there is there). moments (seconds, with , between, "none": without flashes).
        /// path (.png; -1, -2, ... are put to it). lights (so many flashes, one in each of the storms in view, or of those within and beyond so many metres, whatever the weather would make; bolts: with a channel).
        /// one (a flash so bright in the storm the camera stands by, besides those; full: by the full light; channel=1: with a bolt to the ground). time (how often each is drawn, to be timed). shade (so many seconds: in how many frames a bolt throws its shadow; no picture). sun (its height over the camera's foot, degrees).
        /// </summary>
        public static string FarLightning(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            var said = new StringBuilder();
            Sky.TestScene = plan.Number("scene", 0f);
            Resolved.Fresh();
            Sky.TellRainPlanet();
            WeatherMap map = MadeUpNew();
            bool real = Sky.TestScene < 0.5f;
            Vector3 sun = Vector3.Up;
            if (plan.Word("state").Length > 0)
            {
                byte[] state;
                using (var file = File.OpenRead(plan.Word("state")))
                using (var packed = new GZipStream(file, CompressionMode.Decompress))
                using (var whole = new MemoryStream())
                {
                    packed.CopyTo(whole);
                    state = whole.ToArray();
                }

                map = Unpack(state, out string why);
                if (map == null)
                    return "failed: " + why;
                _now = map;
                map._air.Threads = QuickThreads;
                map.Ready();
                map._clock = map._air.Clock;
                map._toldClock = double.NaN;
                map._started = false;
                sun = Vector3.Normalize(map._sky.At(map._clock));
            }

            float low = Planets.Now.LowGround, from = plan.Number("from", 0f), high = from > 0f ? (from - 1f) * low : plan.Number("high", 2f);
            var one = new TourView { Name = "lightning", Title = "lightning", Height = high, Lens = plan.Number("lens", 1f) };
            Vector3D centre;
            float lowKnown;
            if (!Sky.StormPlanet(out centre, out lowKnown))
                return "failed: no planet";
            Sky.TestFarCentre = centre;

            Vector3 foot = plan.Word("way").Length > 0 ? WayOf(plan.Word("way")) : real ? -sun : Vector3.Normalize(new Vector3(1f, 0.35f, 0.2f)), forward = Vector3.Zero;
            Cell beside = default(Cell);
            // The cells there are all round, and where the camera goes by them.
            int passes = plan.Word("way").Length > 0 && plan.Number("storm", 0f) <= 0f ? 1 : 3;
            for (int pass = 0; pass < passes; pass++)
            {
                Vector3 right = Vector3.Normalize(Vector3.Cross(forward != Vector3.Zero ? forward : Math.Abs(foot.Y) < 0.9f ? Vector3.Up : Vector3.Right, foot));
                if (pass == 0)
                {
                    Sky.TestSceneAt = plan.Number("stays", 0f) > 0f ? foot : Vector3.Zero;
                    Sky.TestSceneRight = right;
                }

                bool stays = Sky.TestSceneAt != Vector3.Zero;
                ConditionScenes.ForPicture(stays ? Sky.TestSceneAt : foot, stays ? Sky.TestSceneRight : right, low, 3500f * Resolved.Now.Planet.AirDepth);
                CloudInterval cells;
                using (ConditionsView view = Conditions.Take())
                {
                    CloudCells.Step(view, foot, Math.Max(high, 500f), 3200f, 5, true);
                    using (CloudCells.ReadCurrent(out cells))
                    {
                        if (cells?.Rule == null)
                            return "failed: no cells";
                        var storms = new List<Cell>();
                        for (int kind = 1; kind < 3; kind++)
                            foreach (int n in cells.Charged[kind])
                                storms.Add(cells.At(kind, n, view.Clock));
                        if (pass == 0)
                            said.AppendFormat(c, "\n  {0} cells that can make lightning within reach (the fiercest {1:0.00}, together {2:0.0})", storms.Count, storms.Count > 0 ? storms.Max(s => s.Charge) : 0f, storms.Sum(s => s.Charge));
                        if (storms.Count == 0 || pass == passes - 1)
                            continue;
                        if (plan.Number("storm", 0f) > 0f)
                        {
                            // Beside the fiercest (with a tall top), so far off along the ground, the way there kept.
                            Cell best = storms.OrderByDescending(s => (forward == Vector3.Zero ? 0f : -8f * Vector3.Distance(s.Way, Vector3.Normalize(foot + forward * (plan.Number("storm", 0f) / low)))) + s.Charge * s.Height).First();
                            Vector3 back = Vector3.Normalize(Vector3.Cross(best.Way, Math.Abs(best.Way.Y) < 0.9f ? Vector3.Up : Vector3.Right));
                            float turn = MathHelper.ToRadians(plan.Number("turn", 0f)), off = plan.Number("storm", 0f) / low;
                            // (From the side that has the lowest ground on the way.)
                            Vector3 square = Vector3.Cross(best.Way, back), way = back;
                            float least = float.MaxValue;
                            for (int k = 0; k < 36; k++)
                            {
                                float round = turn + k * MathHelper.TwoPi / 36f, hill = 0f;
                                Vector3 to = back * (float)Math.Cos(round) + square * (float)Math.Sin(round);
                                for (int j = 1; j <= 40; j++)
                                    hill = Math.Max(hill, GroundAt(map, Vector3.Normalize(best.Way * (float)Math.Cos(off * j / 40f) + to * (float)Math.Sin(off * j / 40f))) * (1f + 0.1f * (j - 20) / 20f));
                                if (hill < least) { least = hill; way = to; }
                            }

                            foot = Vector3.Normalize(best.Way * (float)Math.Cos(off) + way * (float)Math.Sin(off));
                            forward = Vector3.Normalize(best.Way - foot * Vector3.Dot(best.Way, foot));
                            beside = best;
                            said.AppendFormat(c, "\n  the storm: charge {0:0.00}, base {1:0} m, height {2:0} m, half as wide {3:0} m, {4:0.0} km off along the ground; it shows over the edge of the planet: {5}", best.Charge, best.Base, best.Height, best.Radius,
                                off * low / 1000f, Lightning.OverTheEdge(Vector3.Dot(best.Way, foot), low + high, low, best.Base + best.Height) ? "yes" : "no");
                        }
                        else if (real)
                        {
                            // Where the most are in view, over the dark side.
                            double edge = low / (low + high), most = -1.0;
                            Vector3 best = foot;
                            for (int k = 0; k < 400; k++)
                            {
                                float y = 1f - 2f * (k + 0.5f) / 400f, a = 2.399963f * k, flat = (float)Math.Sqrt(1f - y * y);
                                var way = new Vector3(flat * (float)Math.Cos(a), y, flat * (float)Math.Sin(a));
                                if (Vector3.Dot(way, sun) > -0.45f)
                                    continue;
                                double sum = 1e-3 * -Vector3.Dot(way, sun);
                                foreach (Cell s in storms)
                                    sum += s.Charge * Math.Max(Vector3.Dot(s.Way, way) - edge * 1.05, 0.0) * (Vector3.Dot(s.Way, sun) < 0f ? 1.0 : 0.0);
                                if (sum > most) { most = sum; best = way; }
                            }

                            foot = best;
                        }
                    }
                }
            }

            // (Over the ground that is there.)
            if (from <= 0f)
                one.Height = high += Math.Max(GroundAt(map, foot), 0f);
            float up = MathHelper.ToRadians(plan.Number("up", 0f));
            if (from > 0f)
            {
                one.Forward = -foot;
                // (Aimed at the edge of the planet instead, so much over it.)
                if (plan.Number("edge", 0f) > 0f)
                {
                    Vector3 aside = Vector3.Normalize(Vector3.Cross(foot, Vector3.Up));
                    float down = (float)Math.Asin(1f / from);
                    one.Forward = -foot * (float)Math.Cos(down) + aside * (float)Math.Sin(down);
                    one.Up = foot;
                }
                else
                    one.Up = Vector3.Up;
            }
            else
                one.Forward = forward == Vector3.Zero ? Conditions.North(foot) : forward * (float)Math.Cos(up) + foot * (float)Math.Sin(up);
            one.Foot = foot;
            one.Sun = plan.Word("sun").Length > 0 || !real
                ? Vector3.Normalize(foot * (float)Math.Sin(MathHelper.ToRadians(plan.Number("sun", -50f))) + Conditions.East(foot) * (float)Math.Cos(MathHelper.ToRadians(plan.Number("sun", -50f)))) : sun;
            Vector3D camera = centre + (Vector3D)foot * (low + high);

            if (plan.Number("fly", 0f) > 0f)
                return "ok" + said + Fly(plan, centre, foot, low);

            if (plan.Number("shade", 0f) > 0f)
            {
                string shaded = Lightning.TestShaded(camera, plan.Number("shade", 0f));
                Lightning.Stop();
                Lightning.TestNow = 0;
                return "ok" + said + shaded;
            }

            // The storms as they are found, and what looking for them costs.
            Lightning.Stop();
            Lightning.TestNow = 0;
            Lightning.FarDrawn = true;
            Lightning.TestRate = plan.Number("rate", 1f);
            Lightning.TestNoFull = plan.Number("nofull", 0f) > 0f;
            Lightning.FarTicks = Lightning.FarRounds = Lightning.FarLooked = 0;
            Vector2I made = Lightning.TestRun(camera, 30.0);
            List<double[]> spots = Lightning.TestSpots(camera);
            said.AppendFormat(c, "\n  in view: {0} storms, {1:0.00} flashes a second asked for; in 30 s {2} flashes of far storms and {3} of near ones; the search {4:0.0000} ms a round, {5} cells worked out a round", spots.Count, spots.Sum(s => s[5]), made.X, made.Y,
                Lightning.FarTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(Lightning.FarRounds, 1), Lightning.FarLooked / Math.Max(Lightning.FarRounds, 1));
            foreach (double[] s in spots.OrderBy(s => s[0]).Take((int)plan.Number("list", 0f)))
                said.AppendFormat(c, "\n    {0:0.0} km off, strength {1:0.00}, share {2:0.00}, {3:0} m tall, {4:0} m half as wide, a flash every {5:0.0} s", s[0] / 1000.0, s[1], s[2], s[3], s[4], 1.0 / Math.Max(s[5], 1e-6));

            int lights = (int)plan.Number("lights", 0f);
            Sky.TestFarLights = null;
            if (lights > 0)
            {
                // (One in each cell of the kind that grows into storms, whether it has lightning or not: how much is lit is what is asked.)
                var into = new List<Lightning.FarLight>();
                using (ConditionsView view = Conditions.Take())
                using (CloudCells.ReadCurrent(out CloudInterval cells))
                {
                    var all = new List<Cell>();
                    for (int kind = 2; kind > 0; kind--)
                        for (int n = 0; n < Math.Min(cells.A.Count[kind], cells.B.Count[kind]); n++)
                        {
                            Cell s = cells.At(kind, n, view.Clock);
                            if (s.Height > 1500f && Lightning.OverTheEdge(Vector3.Dot(s.Way, foot), low + high, low, s.Base + s.Height - 1500f) && (plan.Number("within", 0f) <= 0f || Vector3D.Distance(centre + (Vector3D)s.Way * low, camera) < plan.Number("within", 0f))
                                && Vector3D.Distance(centre + (Vector3D)s.Way * low, camera) >= plan.Number("beyond", 0f))
                                all.Add(s);
                        }

                    said.AppendFormat(c, "\n  {0} cells over 1500 m tall in view for the flashes put there", all.Count);
                    all = all.OrderByDescending(s => s.Height).Take(Math.Max(lights * 4, 1)).ToList();
                    var rng = new Random(5);
                    while (into.Count < lights && all.Count > 0)
                    {
                        int k = rng.Next(all.Count);
                        Cell s = all[k];
                        all.RemoveAt(k);
                        into.Add(Lightning.TestLight(centre + (Vector3D)s.Way * (low + s.Base), camera, s.Way, s.Radius, s.Height, Resolved.Now.LightningLight * plan.Number("power", 1f), plan.Number("bolts", 0f) > 0f));
                    }
                }

                Sky.TestFarLights = into.ToArray();
            }

            // (One flash in the storm the camera stands by, by the cheap light or, with full=1, by the full one: they should look alike; with full=2 by both, each as much as it has so far off.)
            Sky.TestFlash = 0f;
            if (plan.Number("one", 0f) > 0f)
            {
                bool full = plan.Number("full", 0f) > 0f;
                Lightning.FarLight put = Lightning.TestLight(centre + (Vector3D)beside.Way * (low + beside.Base), camera, beside.Way, beside.Radius, beside.Height, plan.Number("one", 1f), false);
                put.Hue = new Vector4(0.9f, 0.95f, 1.3f, 1f);
                float share = plan.Number("full", 0f) > 1f ? Lightning.FullShare(new Vector3(put.At.X, put.At.Y, put.At.Z).Length()) : full ? 1f : 0f;
                put.At.W *= 1f - share;
                Lightning.FarLight[] others = Sky.TestFarLights ?? new Lightning.FarLight[0];
                Sky.TestFarLights = share > 0.998f ? others : others.Concat(new[] { put }).ToArray();
                Sky.TestFlash = share > 0.002f ? plan.Number("one", 1f) * share : 0f;
                said.AppendFormat(c, "\n  the full light has {0:0.000} of it", share);
                Sky.TestFlashAt = Sky.TestFlashAside = Sky.TestFlashBolt = Sky.TestFlashTwo = 0f;
                Sky.TestFlashBolt = plan.Number("channel", 0f);
                Sky.TestFlashFor = 1000f;
                Sky.TestFlashFar = plan.Number("storm", 0f);
                Sky.TestFlashHigh = beside.Base + 0.45f * beside.Height;
            }

            string path = plan.Word("path");
            string[] moments = plan.Word("moments").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            Sky.TestFarMoments = moments.Length == 0 ? null : moments.Select(m => m.Trim() == "none" ? double.NaN : double.Parse(m, c)).ToArray();
            Sky.TestFarPaths = moments.Select((m, n) => Path.ChangeExtension(path, null) + "-" + (n + 1) + ".png").ToArray();
            Sky.TestFarTime = (int)plan.Number("time", 0f);
            Sky.TestFarSaid = "";
            if (path.Length == 0)
                return "ok" + said;
            Tour.Now = one;
            string drawn;
            try
            {
                drawn = Sky.Picture(new byte[W * H * 2], path, 1);
            }
            finally
            {
                Tour.Now = null;
                Sky.TestFarMoments = null;
                Sky.TestFarLights = null;
                Sky.TestFarTime = 0;
                Lightning.Stop();
                Lightning.TestNow = 0;
                Sky.TestSceneAt = Vector3.Zero;
            }

            return (drawn.StartsWith("ok") ? "ok" : drawn) + said + Sky.TestFarSaid + string.Join("", drawn.Split('\n').Where(l => l.Contains("as the game shows it") || l.Contains("light ") && Sky.TestHash > 0.5f).Select(l => "\n" + l));
        }

        // fly=1: from the ground to four radii at the place asked for, held there a while at each height, then flown up, and once round the planet; with time as it is (rate). No picture, no card.
        private static string Fly(Planned plan, Vector3D centre, Vector3 foot, float low)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var said = new StringBuilder();
            float rate = plan.Number("rate", 1f);
            double under = Resolved.Now.Planet.LightningReach, clock0;
            using (ConditionsView view = Conditions.Take())
                clock0 = view.Clock;
            double clock = clock0;
            Action<Vector3, double, bool> cellsAt = (way, high, wait) =>
            {
                Conditions.HoldClock(clock, rate);
                using (ConditionsView view = Conditions.Take())
                    CloudCells.Step(view, way, (float)Math.Max(high, 500.0), 3200f, 5, wait);
            };
            Lightning.Stop();
            Lightning.FarDrawn = true;
            Lightning.TestNow = 4000000000L;
            Action<string, Lightning.Flight, double, Vector3D> tell = (what, f, seconds, camera) => said.AppendFormat(c, "\n  {0}: {1:0.00} flashes a second ({2:0.00} with thunder, {3:0.00} within {4:0} km of the point below), at most {5} cheap and {6} full at once; the greatest jump of one's light {7:0.000}, hidden by the planet {8}, out of their cloud {9} (furthest {10:0.00} of its size), lit too long {11}, still lit a second and a half after {12}, the longest update {13:0.00} ms",
                what, f.Made / seconds, f.Near / seconds, f.Under / seconds, under / 1000.0, f.MostLit, f.MostFull, f.Jump, f.Hidden, f.NotFound, f.Off, f.Late, f.After(camera, 3.0), f.MostMs);
            foreach (double high in new[] { 2.0, 3000.0, 10000.0, 0.35 * low, 0.5 * low, 1.2 * low, 3.0 * low })
            {
                Vector3D camera = centre + (Vector3D)foot * (low + high);
                cellsAt(foot, high, true);
                // (No storm that shows may be missing at the edge: what is known from here against what is known from places round about.)
                int here = 0, missed = 0;
                double[] reach = new double[3], from = { 1e9, 1e9, 1e9 }, to = new double[3], many = new double[3];
                var known = new List<Vector3>();
                double strong = 0.0;
                Action<bool> count = first =>
                {
                    using (ConditionsView view = Conditions.Take())
                    using (CloudCells.ReadCurrent(out CloudInterval cells))
                        for (int kind = 1; kind < 3; kind++)
                            foreach (int n in cells.Charged[kind])
                            {
                                Cell s = cells.At(kind, n, view.Clock);
                                if (s.Charge < (first ? 0.03f : 0.06f) || !Lightning.OverTheEdge(Vector3.Dot(s.Way, foot), low + high, low, s.Base + s.Height - 1500f) || known.Exists(k => (k - s.Way).Length() * low < 100f))
                                    continue;
                                known.Add(s.Way);
                                if (!first) strong = Math.Max(strong, s.Charge);
                                if (first) { here++; reach[kind] = cells.A.Reach[kind]; }
                                else
                                {
                                    missed++;
                                    double off = Math.Acos(Math.Min(Vector3.Dot(s.Way, foot), 1f)) * low;
                                    from[kind] = Math.Min(from[kind], off);
                                    to[kind] = Math.Max(to[kind], off);
                                    many[kind]++;
                                }
                            }
                };
                count(true);
                Vector3 east = Conditions.East(foot), north = Conditions.North(foot);
                for (int k = 0; k < 8; k++)
                    for (int ring = 1; ring < 3; ring++)
                    {
                        float off = ring * 0.5f * (float)Math.Acos(low / (low + high + 3000.0));
                        cellsAt(Vector3.Normalize(foot * (float)Math.Cos(off) + (east * (float)Math.Cos(k * Math.PI / 4) + north * (float)Math.Sin(k * Math.PI / 4)) * (float)Math.Sin(off)), high, true);
                        count(false);
                    }

                for (int kind = 1; kind < 3 && missed > 0; kind++)
                    said.AppendFormat(c, "\n    kind {0}: {1} not known here (the strongest {6:0.00}), {2:0.0} to {3:0.0} km off along the ground; cells are known to {4:0.0} km, the edge of the world is {5:0.0} km off", kind, many[kind], from[kind] / 1000.0, to[kind] / 1000.0, reach[kind] / 1000.0, Math.Acos(low / (low + high)) * low / 1000.0, strong);
                cellsAt(foot, high, true);
                Lightning.Stop();
                var flight = new Lightning.Flight();
                for (int n = 0; n < 60 * 60; n++)
                {
                    clock += rate / 60.0;
                    cellsAt(foot, high, false);
                    flight.Step(camera, centre, low, under);
                }

                tell(string.Format(c, "{0:0.0} km up ({1} storms show, {2} more known elsewhere)", high / 1000.0, here, missed), flight, 60.0, camera);
            }

            // Up from the ground in a minute and a half; round the planet in two.
            Lightning.Stop();
            var up = new Lightning.Flight();
            Vector3D at = Vector3D.Zero;
            for (int n = 0; n < 90 * 60; n++)
            {
                double high = 2.0 + 2.0 * low * Math.Pow(n / 5400.0, 3.0);
                clock += rate / 60.0;
                cellsAt(foot, high, n == 0);
                up.Step(at = centre + (Vector3D)foot * (low + high), centre, low, under);
            }

            tell("from the ground to three radii in 90 s", up, 90.0, at);
            Lightning.Stop();
            var round = new Lightning.Flight();
            Vector3 along = Conditions.East(foot);
            for (int n = 0; n < 120 * 60; n++)
            {
                double turn = n / 7200.0 * 2.0 * Math.PI;
                Vector3 way = Vector3.Normalize(foot * (float)Math.Cos(turn) + along * (float)Math.Sin(turn));
                clock += rate / 60.0;
                cellsAt(way, 0.6 * low, n == 0);
                round.Step(at = centre + (Vector3D)way * (1.6 * low), centre, low, under);
            }

            tell("round the planet at 1.6 radii in 120 s", round, 120.0, at);
            // Time stopped: nothing new may flash.
            rate = 0f;
            Lightning.Stop();
            var still = new Lightning.Flight();
            for (int n = 0; n < 20 * 60; n++)
            {
                cellsAt(foot, 0.6 * low, n == 0);
                still.Step(at = centre + (Vector3D)foot * (1.6 * low), centre, low, under);
            }

            tell("time standing still", still, 20.0, at);
            Conditions.HoldClock(clock0, 1.0);
            Lightning.Stop();
            Lightning.TestNow = 0;
            return said.ToString();
        }

        private static float GroundAt(WeatherMap map, Vector3 way) => Globe.At(map._land.Height, Globe.W, Globe.H, way);

        private static Vector3 WayOf(string asked)
        {
            float[] of = asked.Split(' ', ',').Select(v => MathHelper.ToRadians(float.Parse(v, CultureInfo.InvariantCulture))).ToArray();
            return new Vector3((float)(Math.Cos(of[0]) * Math.Cos(of[1])), (float)Math.Sin(of[0]), (float)(Math.Cos(of[0]) * Math.Sin(of[1])));
        }
    }
}
