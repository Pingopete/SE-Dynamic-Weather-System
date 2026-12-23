using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The yard of Splashes.Test.cs with a meadow round it: grass, bushes and trees, and a patch of bare soil before the deck, marked in the pictures of the surfaces as the game and this plugin mark them
    // (tools\splash-check.ps1 -What grass). Where splashes land is told by what each pixel shows, with those pictures handed over and without them, which is how it was before they were read.
    internal static unsafe partial class Sky
    {
        private static bool _yardMeadow, _yardTold = true;

        private const byte MeadowGrass = 3, MeadowLeaf = 4, MeadowTrunk = 5;       // (YardHit.What; YardPicture.What is one more)

        private static YardMoment MeadowFrom => YardFrom(new Vector3(-6.5f, 1.3f, -21.5f), 28f, 20f);

        private struct LeafCard
        {
            public Vector3 At, Across, Along, Normal;
            public float Shade;
        }

        private sealed class Plant
        {
            public Vector3 Foot;
            public float Trunk, High;           // half as thick as the trunk is, and how high its leaves begin; 0: a bush
            public BoundingSphere Leaves;
            public LeafCard[] Cards;
        }

        private static readonly Plant[] MeadowPlants =
        {
            MadePlant(1, new Vector3(-0.6f, YardGround, -16.9f), 0f, 0f, 0.75f, 170),       // a bush by the deck, in the box of its grid
            MadePlant(2, new Vector3(3.2f, YardGround, -18.6f), 0.14f, 2.6f, 1.5f, 420),    // a tree there
            MadePlant(3, new Vector3(-4.2f, YardGround, -33.2f), 0f, 0f, 0.75f, 170),       // the same two outside of it
            MadePlant(4, new Vector3(-0.8f, YardGround, -34.2f), 0.14f, 1.9f, 1.3f, 420),
            MadePlant(5, new Vector3(-2.2f, YardGround, -31.6f), 0f, 0f, 0.7f, 170),        // a bush in the cell round that box, where the marks leave off (Scene.FloodBox) and what keeps the rain off (RainStops.Box) has not begun
        };

        private static Plant MadePlant(int seed, Vector3 foot, float trunk, float high, float round, int cards)
        {
            var any = new Random(seed);
            Func<float> one = () => (float)any.NextDouble() * 2f - 1f;
            var plant = new Plant { Foot = foot, Trunk = trunk, High = high, Leaves = new BoundingSphere(foot + Vector3.Up * (high + round * 0.8f), round + 0.2f), Cards = new LeafCard[cards] };
            for (int n = 0; n < cards; n++)
            {
                Vector3 off = new Vector3(one(), one(), one());
                while (off.LengthSquared() > 1f || off.LengthSquared() < 0.15f) off = new Vector3(one(), one(), one());
                Vector3 normal = Vector3.Normalize(new Vector3(one(), one() + 0.6f, one()) + off * 0.7f), across = Vector3.Normalize(Vector3.Cross(normal, new Vector3(one(), 0.3f, one())));
                plant.Cards[n] = new LeafCard { At = plant.Leaves.Center + off * round, Normal = normal, Across = across, Along = Vector3.Cross(normal, across), Shade = 0.7f + 0.3f * off.Y + 0.15f * one() };
            }

            return plant;
        }

        // A chance that is always the same for a place.
        private static float Chance(int x, int k, int z)
        {
            uint h = unchecked((uint)x * 73856093u ^ (uint)k * 19349663u ^ (uint)z * 83492791u);
            h = unchecked((h ^ h >> 13) * 1274126177u);
            h = unchecked((h ^ h >> 16) * 2246822519u);
            return ((h ^ h >> 13) & 0xFFFFFF) / 16777216f;
        }

        // How many of the places for a tuft have one: all in the meadow, none on the bare soil, one here and there between; and none under the deck.
        private static float Grown(float x, float z)
        {
            float dx = (x + 4.4f) / 2.3f, dz = (z + 17.6f) / 1.7f, off = (float)Math.Sqrt(dx * dx + dz * dz) + 0.10f * (float)Math.Sin(x * 3.1f + z * 1.7f);
            if (x > -15f && x < 15f && z > -15f && z < 15f)
                return 0f;
            return off < 0.8f ? 0f : off < 1.35f ? 0.18f : 1f;
        }

        // What grows along a line, where it is nearer than what is there. (Grass as the game stands it: upright cards a tuft wide, turned any way about, cut out to blades: Foliage\GrassFoliage.hlsli.)
        private static void MeadowSee(Vector3 from, Vector3 way, ref YardHit hit, ref float shade)
        {
            const float cell = 0.2f, tall = 0.40f, wide = 0.42f;
            float length = way.Length(), far = hit.Far > 0f ? hit.Far * length : 60f;
            way /= length;
            bool found = false;
            Vector3 normal = Vector3.Up;
            int what = 0;
            float high = YardGround + tall + 0.02f, s = 0f, flat = Math.Max((float)Math.Sqrt(way.X * way.X + way.Z * way.Z), 0.3f);
            if (from.Y > high)
                s = way.Y < -1e-6f ? (from.Y - high) / -way.Y : 1e9f;
            for (; s < Math.Min(far, 60f) + 2f * cell; s += cell / flat)
            {
                Vector3 at = from + way * s;
                if (at.Y < YardGround - 0.6f)
                    break;
                if (at.Y > high + cell)
                    continue;
                int cx = (int)Math.Floor(at.X / cell), cz = (int)Math.Floor(at.Z / cell);
                for (int k = 0; k < 9; k++)
                {
                    int x = cx + k % 3 - 1, z = cz + k / 3 - 1;
                    var foot = new Vector3((x + Chance(x, 3, z)) * cell, YardGround - 0.02f, (z + Chance(x, 4, z)) * cell);
                    if (Chance(x, 8, z) >= Grown(foot.X, foot.Z))
                        continue;
                    float turn = Chance(x, 1, z) * 6.2831853f, size = tall * (0.5f + 0.5f * Chance(x, 2, z));
                    Vector3 along = new Vector3((float)Math.Cos(turn), 0f, (float)Math.Sin(turn)), up = new Vector3(0.3f, 1f, 0.1f), plane = Vector3.Cross(along, up);
                    float by = Vector3.Dot(way, plane);
                    if (Math.Abs(by) < 1e-6f)
                        continue;
                    float t = Vector3.Dot(foot - from, plane) / by;
                    if (t <= 0.02f || t >= far)
                        continue;
                    Vector3 p = from + way * t - foot;
                    float v = p.Y / size, u = (Vector3.Dot(p - up * p.Y, along) / wide + 0.5f) * 16f;
                    if (v < 0f || v > 1f || u < 0f || u >= 16f)
                        continue;
                    int blade = (int)u;
                    float full = 0.4f + 0.6f * Chance(x * 16 + blade, 5, z), mid = u - blade - 0.5f;
                    if (v > full || Math.Abs(mid) > 0.45f * (1f - v / full))
                        continue;
                    found = true;
                    far = t;
                    what = MeadowGrass;
                    shade = (0.35f + 0.65f * v) * (0.85f + 0.3f * Chance(blade, 6, x + 31 * z));
                    normal = Vector3.Normalize(Vector3.Up + along * (mid * 1.3f) + plane * (0.3f * (Chance(blade, 7, x - 17 * z) * 2f - 1f)));
                }
            }

            foreach (Plant plant in MeadowPlants)
            {
                if (plant.Trunk > 0f)
                {
                    Vector3 half = new Vector3(plant.Trunk, 0f, plant.Trunk);
                    var trunk = new BoundingBox(plant.Foot - half, plant.Foot + half + Vector3.Up * (plant.High + 0.8f));
                    float? t = trunk.Intersects(new Ray(from, way));
                    if (t > 1e-3f && t.Value < far)
                    {
                        Vector3 off = from + way * t.Value - trunk.Center;
                        found = true;
                        far = t.Value;
                        what = MeadowTrunk;
                        normal = Math.Abs(off.X) > Math.Abs(off.Z) ? new Vector3(Math.Sign(off.X), 0f, 0f) : new Vector3(0f, 0f, Math.Sign(off.Z));
                        shade = normal.X < 0f ? 1f : 0.7f;
                    }
                }

                if (plant.Leaves.Intersects(new Ray(from, way)) == null)
                    continue;
                foreach (LeafCard card in plant.Cards)
                {
                    float by = Vector3.Dot(way, card.Normal);
                    if (Math.Abs(by) < 1e-5f)
                        continue;
                    float t = Vector3.Dot(card.At - from, card.Normal) / by;
                    if (t <= 0.02f || t >= far)
                        continue;
                    // (Six leaves cut out of a sheet a hand and a half wide.)
                    Vector3 p = from + way * t - card.At;
                    float u = Vector3.Dot(p, card.Across) / 0.30f + 0.5f, v = Vector3.Dot(p, card.Along) / 0.30f + 0.5f;
                    if (u < 0f || u >= 1f || v < 0f || v >= 1f)
                        continue;
                    float a = (u * 3f - (int)(u * 3f) - 0.5f) / 0.36f, b = (v * 2f - (int)(v * 2f) - 0.5f) / 0.48f;
                    if (a * a + b * b > 1f - 0.5f * b)
                        continue;
                    found = true;
                    far = t;
                    what = MeadowLeaf;
                    normal = by > 0f ? -card.Normal : card.Normal;
                    shade = card.Shade * (1f - 0.35f * Math.Abs(a));
                }
            }

            if (found)
                hit = new YardHit { Far = far / length, Normal = normal, What = what };
        }

        private static Half4 MeadowPaint(int what, float white)
        {
            Vector3 hue = what == 2 ? new Vector3(0.105f, 0.068f, 0.04f) : what == MeadowGrass + 1 ? new Vector3(0.24f, 0.17f, 0.045f) : what == MeadowLeaf + 1 ? new Vector3(0.055f, 0.10f, 0.03f) : new Vector3(0.09f, 0.06f, 0.04f);
            return new Half4(hue.X * white, hue.Y * white, hue.Z * white, 1f);
        }

        // (What the surface effects count as the grid's: its box and one cell more each way, Scene.FloodBox.)
        private static bool MeadowBoxed(Vector3 at) => Math.Abs(at.X) < YardDims.X * 1.25f + 2.5f && Math.Abs(at.Z) < YardDims.Z * 1.25f + 2.5f && at.Y > -5f;

        // A pixel of the game's pictures of the surfaces: which way it looks, packed as the game does it, and the mark (GBuffer1); and whether it is cut out of a sheet (GBuffer2, how much of the pixel is covered).
        private static uint YardLies(YardMoment now, Vector3 way, in YardHit hit, out uint cut)
        {
            Vector3 at = now.Eye + way * hit.Far, normal = hit.Normal;
            Vector3 v = new Vector3(Vector3.Dot(normal, now.Right), Vector3.Dot(normal, now.Up), -Vector3.Dot(normal, now.Ahead));
            float p = (float)Math.Sqrt(Math.Max(v.Z, -0.999f) * 8f + 8f);
            bool boxed = MeadowBoxed(at);     // (Overlay.hlsli: what is in the box of a grid counts as the grid's, and is not marked; grass has a shader of its own and always is)
            uint mark = hit.What == 1 ? 3u : hit.What == MeadowGrass || hit.What >= MeadowLeaf && !boxed ? 1u : 0u;
            cut = hit.What == MeadowGrass || hit.What == MeadowLeaf ? 0u : 1u << 24;
            return (uint)MathHelper.Clamp((v.X / p + 0.5f) * 1023f + 0.5f, 0f, 1023f) | (uint)MathHelper.Clamp((v.Y / p + 0.5f) * 1023f + 0.5f, 0f, 1023f) << 10 | 1023u << 20 | mark << 30;
        }

        private static void YardGrass(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            string[] kinds = { "", "blocks", "bare ground", "trunks in the box of a grid", "grass", "leaves", "trunks" };
            var views = new[]
            {
                new { Name = "meadow", At = MeadowFrom },
                new { Name = "soil", At = YardFrom(new Vector3(-5.6f, 0.4f, -20.2f), 25f, 30f) },
                new { Name = "bush", At = YardFrom(new Vector3(-3.4f, 0.5f, -36.4f), 5f, 12f) },
            };
            string[] only = TestSplashOnly.Length > 0 ? TestSplashOnly.Split('+') : null;
            _yardMeadow = true;
            bool had = _yardPanes;
            _yardPanes = false;
            try
            {
                using (var into = new YardPicture(device, (int)Math.Max(TestSplashWide, 640f), (int)Math.Max(TestSplashWide, 640f) * 9 / 16))
                    foreach (var view in views)
                    {
                        if (only != null && Array.IndexOf(only, view.Name) < 0)
                            continue;
                        _yardMap = false;
                        YardSee(context, into, view.At, want.Lens, false);
                        double[] should = MeadowShould(into, view.At, want, falls);
                        const int frames = 600;
                        var many = new int[2, 7];
                        var high = new int[2];
                        for (int told = 0; told < 2; told++)
                        {
                            _yardTold = told == 1;
                            Splashes.ReleaseStorage();
                            for (int n = 0; n < frames; n++)
                            {
                                YardFrame(device, context, into, view.At, want, falls, dt, false, false, null);
                                foreach (Landed one in YardLanded(device, context, view.At, dt))
                                {
                                    int what = MeadowAt(into, view.At, want.Lens, one.At);
                                    // (A trunk in the box of a grid is solid and not marked: nothing tells it from a stranger's block, and it is splashed upon as ever.)
                                    if (what == MeadowTrunk + 1 && MeadowBoxed(one.At))
                                        what = 3;
                                    many[told, what]++;
                                    if (what == 2 && one.At.Y < 2f && Math.Abs(one.At.Y - YardGround) > 0.02f + 0.003f * (one.At - view.At.Eye).Length()) high[told]++;
                                }
                            }
                        }

                        for (int what = 1; what < 7; what++)
                            if ((many[0, what] > 0 || many[1, what] > 0))
                            {
                                double ought = should[what] * frames * dt, by = 4.0 * Math.Sqrt(ought + 1.0) + 0.06 * ought;
                                bool good = what == 3 || what > 3 && many[1, what] == 0 || what < 3 && Math.Abs(many[1, what] - ought) <= by;
                                YardJudge(good, "{0}, on {1}: {2} in 10 s as it was, {3} now{4}", view.Name, kinds[what], many[0, what], many[1, what], what > 2 ? "" : string.Format(System.Globalization.CultureInfo.InvariantCulture, " (by the ground to be seen and the rain, {0:0}{1})", ought, what == 2 ? string.Format(System.Globalization.CultureInfo.InvariantCulture, ", and {0:0} in chinks between blades", should[0] * frames * dt) : ""));
                            }

                        YardJudge(high[1] == 0, "{0}: on bare ground but not at its height {1} as it was, {2} now", view.Name, high[0], high[1]);

                        // The light of them on what grows, over black; and the pictures.
                        var light = new double[2, 7];
                        for (int told = 0; told < 2; told++)
                        {
                            _yardTold = told == 1;
                            Splashes.ReleaseStorage();
                            float white = 0f;
                            for (int n = 0; n < 40; n++)
                            {
                                context.ClearRenderTargetView(into.Target, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 1f));
                                YardFrame(device, context, into, view.At, want, falls, dt, false, true, null);
                                if (n == 15)
                                    white = YardWhite(YardLanded(device, context, view.At, dt, true));
                                if (n < 16 || n % 4 != 0)
                                    continue;
                                float[] seen = YardRead(device, context, into);
                                for (int k = 0; k < into.What.Length; k++)
                                    light[told, into.What[k]] += seen[k * 3 + 1];
                            }

                            foreach (bool drops in new[] { false, true })
                            {
                                YardPaint(context, into, white, new Vector3(0.55f, 0.6f, 0.68f) * white);
                                YardFrame(device, context, into, view.At, want, falls, 1e-4f, drops, true, null);
                                YardSave(YardRead(device, context, into), into.Wide, into.Tall, TestSplashShown > 0f ? TestSplashShown : 1f / Math.Max(white, 1e-6f),
                                    Path.Combine(TestSplashOut, view.Name + (drops ? "-rain" : "") + (told == 1 ? "-after" : "-before") + TestSplashTag + ".png"));
                            }
                        }

                        var said = new StringBuilder();
                        for (int what = 1; what < 7; what++)
                            if (kinds[what].Length > 0 && light[0, what] > 0.0)
                                said.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "; {0} {1:0.0%}", kinds[what], light[1, what] / light[0, what]);
                        YardJudge(light[1, 4] <= 0.002 * light[0, 4], "{0}: of their light there is left, on{1}", view.Name, said);
                    }

                if (only == null || Array.IndexOf(only, "walk") >= 0)
                    MeadowWalk(device, context, want, falls);
                _yardMeadow = false;
                _yardPanes = true;
                if (only == null || Array.IndexOf(only, "window") >= 0)
                    MeadowWindow(device, context, want, falls);
            }
            finally
            {
                _yardMeadow = false;
                _yardTold = true;
                _yardPanes = had;
            }
        }

        // Going by the bush and the tree at a walk, looking about: nothing on what grows in any frame, though places seen a moment ago are behind other blades now.
        private static void MeadowWalk(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 30f;
            const int frames = 45;
            var born = new int[2, 7];
            var light = new double[2, 7];
            using (var into = new YardPicture(device, 1280, 720))
                for (int told = 0; told < 2; told++)
                {
                    _yardTold = told == 1;
                    Splashes.ReleaseStorage();
                    float white = 0f;
                    for (int n = 0; n < frames; n++)
                    {
                        float t = n * dt;
                        YardMoment now = YardFrom(new Vector3(-3.6f + 1.6f * t, 0.5f + 0.03f * (float)Math.Sin(t * 12f), -37.2f + 2.2f * t), 5f + 25f * (float)Math.Sin(t * 2.5f), 14f + 6f * (float)Math.Sin(t * 1.7f));
                        YardSee(context, into, now, want.Lens, false);
                        context.ClearRenderTargetView(into.Target, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 1f));
                        YardFrame(device, context, into, now, want, falls, dt, false, true, null);
                        foreach (Landed one in YardLanded(device, context, now, dt))
                            born[told, MeadowAt(into, now, want.Lens, one.At) == MeadowTrunk + 1 ? 3 : MeadowAt(into, now, want.Lens, one.At)]++;
                        if (n == 9)
                            white = YardWhite(YardLanded(device, context, now, dt, true));
                        if (n < 10)
                            continue;
                        float[] seen = YardRead(device, context, into);
                        for (int k = 0; k < into.What.Length; k++)
                            light[told, into.What[k]] += seen[k * 3 + 1];
                        if (n % 5 != 0)
                            continue;
                        YardPaint(context, into, white, new Vector3(0.55f, 0.6f, 0.68f) * white);
                        YardFrame(device, context, into, now, want, falls, 1e-4f, false, true, null);
                        YardSave(YardRead(device, context, into), into.Wide, into.Tall, TestSplashShown > 0f ? TestSplashShown : 1f / Math.Max(white, 1e-6f),
                            Path.Combine(TestSplashOut, "walk-" + n.ToString("00") + (told == 1 ? "-after" : "-before") + TestSplashTag + ".png"));
                    }
                }

            _yardTold = true;       // (One or two may be of the frame before, on ground that a leaf is in front of by now.)
            YardJudge(born[1, 4] + born[1, 5] <= 0.005 * born[1, 2], "walk, landed on grass {0} as it was, {1} now; on leaves {2}, {3}; on bare ground {4}, {5}", born[0, 4], born[1, 4], born[0, 5], born[1, 5], born[0, 2], born[1, 2]);
            YardJudge(light[1, 4] + light[1, 5] <= 0.005 * (light[0, 4] + light[0, 5]), "walk, of their light there is left on grass {0:0.00%}, on leaves {1:0.00%}, on bare ground {2:0%}", light[1, 4] / light[0, 4], light[1, 5] / light[0, 5], light[1, 2] / light[0, 2]);
        }

        // A window with grass behind it: glass is in none of the game's pictures of the surfaces, so there the grass is what they say. The splashes are on the pane however close it stands.
        private static void MeadowWindow(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            YardMoment now = YardFrom(new Vector3(0.8f, 1.7f, -5f), 90f, 0f);
            var light = new double[2];
            // (Seen from straight in front, few of them are left by the angle they are looked at from, and too little light to tell two runs apart by: here all are shown in full.)
            float facing = WeatherState.SplashFacing;
            WeatherState.SplashFacing = 0f;
            using (var into = new YardPicture(device, 1280, 720))
                for (int close = 0; close < 2; close++)
                {
                    YardSee(context, into, now, want.Lens, false);
                    var lies = new uint[into.Wide * into.Tall];
                    for (int y = 0; y < into.Tall; y++)
                        for (int x = 0; x < into.Wide; x++)
                        {
                            int n = x + y * into.Wide;
                            Vector3 way = now.Ahead + now.Right * (((x + 0.5f) / into.Wide * 2f - 1f) * want.Lens.X) + now.Up * ((1f - (y + 0.5f) / into.Tall * 2f) * want.Lens.Y);
                            if (into.Glass[n] && YardPanes[0].Intersects(new Ray(now.Eye, way)) is float far)
                            {
                                into.Ahead[n] = 1f / (far + (close == 1 ? 0.3f : 1.5f));
                                lies[n] = 1u << 30;
                            }
                        }

                    fixed (float* from = into.Ahead)
                        context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, into.Wide * 4, 0), into.Depth, 0);
                    fixed (uint* from = lies)
                        context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, into.Wide * 4, 0), into.Lies, 0);
                    _yardNet = null;
                    Splashes.ReleaseStorage();
                    for (int n = 0; n < 90; n++)
                    {
                        context.ClearRenderTargetView(into.Target, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 1f));
                        YardFrame(device, context, into, now, want, falls, dt, false, true, null);
                        if (n < 30 || n % 5 != 0)
                            continue;
                        float[] seen = YardRead(device, context, into);
                        for (int k = 0; k < into.Glass.Length; k++)
                            light[close] += into.Glass[k] ? seen[k * 3 + 1] : 0.0;
                    }
                }

            WeatherState.SplashFacing = facing;
            YardJudge(light[0] > 0.0 && light[1] > 0.9 * light[0], "a window with grass 0.3 m behind it has {0:0%} of the light of its splashes that it has with the grass 1.5 m behind", light[1] / Math.Max(light[0], 1e-12));
        }

        // What the picture shows where a place in the yard is.
        private static int MeadowAt(YardPicture into, YardMoment now, Vector2 lens, Vector3 at)
        {
            Vector3 from = at - now.Eye;
            float z = Vector3.Dot(from, now.Ahead);
            int x = (int)((0.5f + 0.5f * Vector3.Dot(from, now.Right) / z / lens.X) * into.Wide), y = (int)((0.5f - 0.5f * Vector3.Dot(from, now.Up) / z / lens.Y) * into.Tall);
            return x >= 0 && y >= 0 && x < into.Wide && y < into.Tall ? into.What[x + y * into.Wide] : 0;
        }

        // How many ought to land in a second on what is to be seen of each kind (0: in chinks between blades): over every pixel, how much surface it is, how squarely the rain meets that, and how many there are so far off.
        private static double[] MeadowShould(YardPicture into, YardMoment now, RainDrops.Wanted want, Vector3 falls)
        {
            var should = new double[7];
            for (int y = 2; y < into.Tall - 2; y++)
                for (int x = 2; x < into.Wide - 2; x++)
                {
                    int n = x + y * into.Wide, what = into.What[n];
                    if (what != 1 && what != 2)
                        continue;
                    Vector3 way = now.Ahead + now.Right * (((x + 0.5f) / into.Wide * 2f - 1f) * want.Lens.X) + now.Up * ((1f - (y + 0.5f) / into.Tall * 2f) * want.Lens.Y), at = now.Eye + way / into.Ahead[n], normal = into.Normals[n];
                    double away = (at - now.Eye).Length(), ahead = 1.0 / into.Ahead[n], meets = -Vector3.Dot(normal, falls);
                    if (away >= 36.0 || away <= 1.15 || meets <= 0.0 || (x + y & 3) != 0)
                        continue;
                    if (YardDry(at, normal, falls))
                        continue;
                    double thin = Math.Max(Math.Min(1.0, 25.0 / (away * away)), want.Crowd * Math.Pow(Math.Min(1.0, Math.Max(want.Close, 5f) / away), 4.0)) * MathHelper.Clamp((36.0 - away) / 16.2, 0.0, 1.0);
                    // (A chink in the grass narrower than four pixels gets none: counted by itself.)
                    if (what == 2 && (into.What[n - 2] == 4 && into.What[n + 2] == 4 || into.What[n - 2 * into.Wide] == 4 && into.What[n + 2 * into.Wide] == 4))
                        what = 0;
                    should[what] += 4.0 * 4.0 * want.Lens.X * want.Lens.Y * ahead * ahead / ((double)into.Wide * into.Tall) / Math.Max(Math.Abs(Vector3.Dot(normal, way)), 0.03) * meets * thin;
                }

            for (int what = 0; what < should.Length; what++)
                should[what] *= RainDrops.Near * want.Many * Math.Max(WeatherState.Splashes, 0f);
            return should;
        }
    }
}
