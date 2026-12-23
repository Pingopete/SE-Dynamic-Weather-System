using System;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    internal sealed unsafe partial class AirModel
    {
        // How far a place is in the hands of a low (0 to 1), whether it lies on one of its arms or between two (-1 to 1.4), and how far it is in its eye; how the air there differs from the air round it;
        // how much steady rain there is round about; and how far a place is under the arms told here, and no longer under what the air itself makes there.
        private readonly float[] _armOf = new float[N], _arm = new float[N], _eye = new float[N], _own = new float[N], _shield = new float[N], _armMean = new float[N], _armHas = new float[N], _armC = new float[CN];

        /// <summary>
        /// The arms of the lows. The wind itself winds warm and cold, wet and dry air up into arms, but in the middle of a low they are soon narrower than a cell of the map and gone, and what is
        /// left was told as one full sky under one level sheet. So each low has two arms of its own besides: a phase that trails the way it turns, winds up through its first turns and then holds
        /// (none crosses the circle at less than some fifteen degrees: past that a real one breaks up as well), made ragged by lumps that the air carries round, each distance at its own speed,
        /// and that come and go in two shares, so that nothing turns like a stamp and nothing jumps. The leading arm of a low that a front has borne is by far the stronger, which gives the comma and the
        /// dry slot behind it; one over a warm sea has two alike. The strongest have an eye.
        ///
        /// All of it comes of what a low is already known by (where it is, how old in turns, where it was born), so nothing is kept or saved, and it is told only (Tell): the model's own air knows nothing of it.
        /// </summary>
        private void Arms(int[] only)
        {
            float arms = MathHelper.Clamp(By.Arms, 0f, 2f);
            Array.Clear(_armOf, 0, N); Array.Clear(_arm, 0, N); Array.Clear(_eye, 0, N); Array.Clear(_armMean, 0, N); Array.Clear(_armHas, 0, N);
            if (arms <= 0f || LowCount == 0) return;

            var of = new ArmsOf[LowCount]; int count = 0;
            for (int n = 0; n < LowCount; n++)
            {
                ref Low low = ref Lows[n];
                float size = low.Size * Sizes, grown = Ease(0f, 1f, low.Grown), blows = low.Want * grown * By.LowsStrength;
                // (One that is born strong, with the lows' strength turned up, has none yet either: they came at a stroke.)
                // (A wave of the trades, which lives on rain, blows some 7 m/s and has none: only a real cyclone of the warm seas does.)
                float strong = Ease(4f + 5f * low.Moist, 11f + 5f * low.Moist, blows) * Ease(0f, 0.15f, low.Turns) * Ease(1.8f, 3.2f, size / Step) * Math.Min(arms, 1f);
                if (strong <= 0f) continue;
                ref ArmsOf a = ref of[count++];
                a.At = low.At; Axes(low.At, out a.East, out a.North); a.Size = size; a.Strong = strong; a.Turns = low.Turns; a.Dir = -low.Way;
                a.Winds = AirRules.ArmOpen + AirRules.ArmWinds * (1f - (float)Math.Exp(-low.Turns / 0.9f));
                // (The leading arm of a young one points towards the equator of the half it was born in: there its cold front hangs down. All of them go round slowly, far slower than the air.)
                a.Phase = (low.Born.Y > 0f ? -0.5f : 0.5f) * (float)Math.PI + a.Dir * MathHelper.TwoPi * AirRules.ArmGoes * low.Turns;
                a.Second = AirRules.ArmSecond + (1f - AirRules.ArmSecond) * low.Moist;
                a.Seed = (uint)(int)Math.Floor((low.Born.X * 7.3f + low.Born.Z * 3.1f) * 4096f);
                a.Young = 1f - Ease(1.5f, 3.5f, low.Turns); a.Eye = Ease(15f, 24f, blows) * Ease(3.5f, 5f, size / Step) * Ease(0.7f, 2.5f, low.Turns); a.EyeWide = Math.Max(0.32f, 1.6f * Step / size);
            }

            if (count == 0) return;
            float most = AirRules.LowReach, more = arms > 1f ? 1f + 0.5f * (arms - 1f) : 1f;
            // (So that it comes to nought on the whole.)
            double sum = 0; for (int k = 0; k < 64; k++) { double p = k / 64.0 * 2 * Math.PI; sum += Math.Exp(AirRules.ArmSharp * Math.Cos(p + 0.35 * Math.Sin(p))) / 64; }
            float level = (float)(1 / sum);
            Bands(cy =>
            {
                for (int n = 0; n < count; n++)
                {
                    ref ArmsOf a = ref of[n];
                    float reach = most * a.Size, lat = (float)Math.Asin(MathHelper.Clamp(a.At.Y, -1f, 1f)), lon = (float)Math.Atan2(a.At.Z, a.At.X);
                    float span = Math.Abs(lat) + reach >= 1.5f ? (float)Math.PI : (float)Math.Asin(Math.Min(Math.Sin(reach) / Math.Cos(lat), 1.0));       // (as in Push)
                    int mid = (int)((lon / (2f * Math.PI) + 0.5f) * W), half = Math.Min((int)(span / (2f * Math.PI) * W) + 2, W / 2);
                    for (int y = cy * 4; y < cy * 4 + 4; y++)
                    {
                        if (Math.Abs(Lat[y] - lat) > reach) continue;
                        for (int dx = -half; dx < half; dx++)
                        {
                            int x = (mid + dx) & (W - 1);
                            if (only != null && only[x + y * W] < 0) continue;
                            float wx = Cos[y] * CosLon[x], wy = Sin[y], wz = Cos[y] * SinLon[x], r2 = Math.Max(2f - 2f * (wx * a.At.X + wy * a.At.Y + wz * a.At.Z), 0f) / (a.Size * a.Size);
                            if (r2 >= most * most) continue;
                            float of1 = Ease(0f, 0.6f, 1f - r2 / (most * most)) * a.Strong; if (of1 < 0.002f) continue;
                            float rho = (float)Math.Sqrt(r2), east = (wx * a.East.X + wy * a.East.Y + wz * a.East.Z) / a.Size, north = (wx * a.North.X + wy * a.North.Y + wz * a.North.Z) / a.Size;

                            // The lumps, carried round by the air: so many turns to one of the low's own, at each distance another.
                            float goes = a.Dir * MathHelper.TwoPi * 2.2f / (1f + r2), lumps = 0f, both = 0f;
                            for (int k = 0; k < 2; k++)
                            {
                                float t = a.Turns / AirRules.ArmLumps + 0.5f * k, round = (float)Math.Floor(t), at = t - round, share = 1f - Math.Abs(2f * at - 1f);
                                if (share <= 0f) continue;
                                float back = -goes * (at - 0.5f) * AirRules.ArmLumps, c1 = (float)Math.Cos(back), s1 = (float)Math.Sin(back), u = east * c1 - north * s1, v = east * s1 + north * c1;
                                uint own = a.Seed * 0x9E3779B9u + (uint)(int)round * 0x632BE59Bu + (uint)k * 0x2C1B3C6Du;
                                lumps += share * (1.5f * Lump(u / 0.95f, v / 0.95f, own) + 0.9f * Lump(u / 0.42f, v / 0.42f, own + 77u)); both += share * share;
                            }
                            lumps /= (float)Math.Sqrt(Math.Max(both, 0.25f));

                            float turnAt = a.Dir * ((float)Math.Atan2(north, east) - a.Phase) + a.Winds * (float)Math.Log(Math.Max(rho, 0.25f)), phase = 2f * turnAt + AirRules.ArmRagged * lumps;
                            float band = level * (float)Math.Exp(AirRules.ArmSharp * (float)Math.Cos(phase + 0.35f * (float)Math.Sin(phase))) - 1f, leads = 0.5f + 0.5f * (float)Math.Cos(turnAt);
                            band *= band > 0f ? (a.Second + (1f - a.Second) * leads) * (1f + 0.9f * lumps) : 1.15f - 0.35f * leads;
                            // (The air of a young one is wound up into arms by itself in the middle, and better: there these come only as those get too narrow for the map.)
                            float has = Ease(0.45f, 1.1f, rho) * (1f - a.Young * (1f - Ease(1f, 2f, rho))); band *= has * more;
                            float eye = a.Eye * (1f - Ease(0.75f * a.EyeWide, 1.25f * a.EyeWide, rho)), off = (rho - 0.85f) / 0.3f, wall = a.Eye > 0f ? a.Eye * (float)Math.Exp(-off * off) : 0f;
                            band += (0.6f + 1.6f * lumps - band) * wall;

                            int i = x + y * W;
                            _arm[i] += of1 * of1 * band; _armMean[i] += of1; _armOf[i] = Math.Max(_armOf[i], of1); _armHas[i] = Math.Max(_armHas[i], of1 * has); _eye[i] = Math.Max(_eye[i], eye * Math.Min(of1 * 2f, 1f));
                        }
                    }
                }

                // (Where two lows reach into one another each counts by how far the place is in its hands.)
                for (int i = cy * 4 * W, end = i + 4 * W; i < end; i++) _arm[i] = _armMean[i] > 0f ? _arm[i] / (_armMean[i] * Math.Max(_armOf[i], 1e-3f)) : 0f;
            });
        }

        // The lumps of the air itself, and the shield of the lows' steady rain: what is evened out over the country, and the same however the arms are set.
        private void Lumps()
        {
            float room = Depth / R;
            // What the air itself has of arms, bands and lumps, against the country round it.
            // (What is evened out over kilometres is done on the coarse map: it is some thirty times as quick.)
            // (The shield is the steady rain of the lows, and not what air blown up a slope sheds: with that in it every mountain kept its sky closed.)
            Bands(cy => { for (int i = cy * 4 * W, end = i + 4 * W; i < end; i++) { _scratch[i] = Steady[i] - Slopes[i]; _own[i] = AirRules.OwnFull * Math.Min(TopFull[i], 1.3f) + AirRules.OwnRain * Steady[i] + AirRules.OwnRises * Math.Min(Rises[i], 1.5f); } });
            Mean(_scratch, _armC); Smooth(_armC, CW, CH, CCos, 0.45f * room, 2); Spread(_armC, _shield);
            Smooth(_own, W, H, Cos, Math.Max(0.12f * room, 0.8f * Step), 1);       // (the ground stands in it, cell by cell)
            Mean(_own, _armC); Smooth(_armC, CW, CH, CCos, 0.55f * room, 2); Spread(_armC, _scratch);
            Bands(cy => { for (int i = cy * 4 * W, end = i + 4 * W; i < end; i++) { float own = _own[i] - _scratch[i]; _own[i] = AirRules.OwnMost * own / (float)Math.Sqrt(1f + own * own); } });
        }

        private struct ArmsOf { public Vector3 At, East, North; public float Size, Strong, Turns, Dir, Winds, Phase, Second, Eye, EyeWide, Young; public uint Seed; }

        // Even draws from -0.5 to 0.5 at the corners of a net, blended between them.
        private static float Lump(float x, float y, uint seed)
        {
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y); float u = x - x0, v = y - y0; u = u * u * (3f - 2f * u); v = v * v * (3f - 2f * v);
            return (Corner(x0, y0, seed) * (1f - u) + Corner(x0 + 1, y0, seed) * u) * (1f - v) + (Corner(x0, y0 + 1, seed) * (1f - u) + Corner(x0 + 1, y0 + 1, seed) * u) * v;
        }

        private static float Corner(int x, int y, uint seed)
        {
            uint h = seed + (uint)x * 0x8DA6B343u + (uint)y * 0xD8163841u;
            h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16;
            return h * (1f / 4294967296f) - 0.5f;
        }

        /// <summary>
        /// What the arms, and the lumps of the air itself, make of a place's cloud. The even sheet that closes a full sky is a FLOOR and no more: some hundreds of metres deep between two arms, deeper where steady
        /// rain falls and on the arms; what stands on it is the cells' affair (CellRule.Shape), which were all drowned while the sheet was as high as the lid: a slab of three kilometres with a level top and upright sides.
        /// Cover is taken away between two arms only outside the rain and what lies round it: there the sky stays closed for as long as the low takes to pass over.
        /// `sheet`: how high it stood as one slab, metres; `deck`: how deep the layered part is, a share of the weather's depth.
        /// </summary>
        private void Broken(int i, ref Condition c, float sheet, float deck)
        {
            // (Under the arms the air's own lumps count for less: at their full size, two or three kilometres wide and as strong as an arm, they closed the gaps and cut the arms, and no spiral was left of it.
            // With the owner's control over 1 the arms have the say altogether.)
            float over = MathHelper.Clamp(By.Arms - 1f, 0f, 1f), yields = AirRules.OwnYields * (1f + (1f / Math.Max(AirRules.OwnYields, 1e-3f) - 1f) * over);
            float D = Depth, of = _armOf[i], arm = MathHelper.Clamp(_arm[i] * of + _own[i] * (1f - yields * _armHas[i]), -1f, 1.4f), breaks = MathHelper.Clamp(By.Breaks, 0f, 2f), eye = _eye[i];
            float shield = Math.Max(Sat(2.5f * Math.Max(c.Steady - Slopes[i] * By.Rain, 0f)), Ease(0.06f, 0.30f, _shield[i]));
            if (of > 0f)
            {
                float keep = of * (1f - AirRules.ShieldHolds * shield), low = MathHelper.Clamp(c.Low, 1e-4f, 0.9985f);
                float full = (float)Math.Log(low / (1f - low));
                if (arm < 0f) { full += (Math.Min(full, AirRules.GapFrom) - full) * Math.Min(-3f * arm, 1f) * keep; full += AirRules.GapOpens * (1f + 0.5f * over) * keep * arm; }
                else full += AirRules.ArmFills * (1f + over) * keep * arm * (AirRules.ArmFinds + 0.25f * over + (1f - AirRules.ArmFinds - 0.25f * over) * Ease(0.15f, 0.6f, c.Low));
                low = 1f / (1f + (float)Math.Exp(-full));
                // (Dry air does not fill.)
                if (low > c.Low) low = Math.Max(c.Low, Math.Min(low, 1f - 0.5f * Ease(0.45f, 0.6f, c.Dry)));
                // (Where a gap has opened nothing is left for drizzle to fall from.)
                c.Drizzle *= 1f - Sat(20f * (c.Low - low)) * (1f - Ease(0.8f, 0.9f, low));
                c.Low = c.Low <= 1e-4f ? c.Low : low * (1f - 0.95f * eye);
                c.Steady *= 1f - eye; c.Drizzle *= 1f - eye;
                c.High *= (1f - AirRules.HighThins * of * (1f - 0.3f * shield) * Ease(0.4f, 1f, c.High) * (1f - 0.6f * Sat(arm))) * (1f - AirRules.HighOpens * of * (1f - Ease(-0.6f, 0.35f, arm))) * (1f - 0.9f * eye);
            }

            c.Deck = sheet;
            if (breaks <= 0f) return;
            float crest = Ease(-0.8f, 1.2f, arm), rises = breaks > 1f ? 1f + 0.35f * (breaks - 1f) : 1f, thins = breaks > 1f ? 1f - 0.3f * (breaks - 1f) : 1f;
            float floor = D * ((AirRules.FloorDeep + AirRules.FloorWet * shield) * thins + (AirRules.CrestDeep + AirRules.CrestDeck * Sat((deck - 0.06f) / 0.65f)) * crest * crest * rises);
            c.Deck = sheet + (Math.Min(floor, sheet) - sheet) * Math.Min(breaks, 1f);
        }
    }
}
