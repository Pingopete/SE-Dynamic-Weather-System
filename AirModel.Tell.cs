using System;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    internal sealed unsafe partial class AirModel
    {
        private readonly float[] _upE = new float[N], _upN = new float[N], _dips = new float[N];

        /// <summary>How deep the lows are, in the pressure's own units: for looking at.</summary>
        private void Dips()
        {
            Array.Clear(_dips, 0, N);
            for (int n = 0; n < LowCount; n++)
            {
                ref Low low = ref Lows[n]; LowsTurn(ref low, out float push);
                float size = low.Size * Sizes, reach = AirRules.LowReach * size, per = 1f / (size * size), U = AirRules.LowReach * AirRules.LowReach, S = 1f + U;
                Func<float, float> F = s => (S * S * (float)Math.Log(s) - 2f * S * s + 0.5f * s * s) / (U * U);
                float edge = F(S), by = push * 2.216f * 0.5f * size;
                for (int y = 0; y < H; y++)
                {
                    if (Math.Abs(Lat[y] - Math.Asin(low.At.Y)) > reach) continue;
                    for (int x = 0; x < W; x++)
                    {
                        float x2 = (2f - 2f * (Cos[y] * (low.At.X * CosLon[x] + low.At.Z * SinLon[x]) + Sin[y] * low.At.Y)) * per;
                        if (x2 < U) _dips[x + y * W] -= by * (edge - F(1f + Math.Max(x2, 0f)));
                    }
                }
            }
        }

        /// <summary>
        /// Metres over the low ground that no storm's top may go over: a little under where the game's air ends. (Over that a thruster or a
        /// parachute has nothing to work on, and our own rain and thunder are silent.) On most planets no storm comes near it. Where the hills are low for the size
        /// of the planet, as on the game's Pertam and on some of the Workshop's, the game's air ends low as well, and the storms spread out under that.
        /// </summary>
        public float Ends = float.MaxValue;

        /// <summary>The weather as everything else is told of it: every number of every cell, from what the last step found.</summary>
        public void Tell(Condition[] cells)
        {
            Spread(CSteerE, _upE); Spread(CSteerN, _upN); Dips();
            float D = Depth, tall = D / 5700f, perLid = 1f / Math.Max(By.Lid, 0.1f), lifts = 7f * (float)Math.Sqrt(Gravity / 9.81f / Math.Max(Density, 0.05f));
            Bands(cy =>
            {
                for (int i = cy * 4 * W, end = i + 4 * W; i < end; i++)
                {
                    Condition c;
                    float land = Math.Max(Region[i], 0f), cover = Cover[i], layered = Layer[i], fog = Fog[i], rises = Rises[i], high = HighCover[i], under = Under[i];
                    float east = CloudE[i], north = CloudN[i], wind = (float)Math.Sqrt(east * east + north * north), ge = GroundE[i], gn = GroundN[i], blow = (float)Math.Sqrt(ge * ge + gn * gn);
                    float warms = AirRules.Swing * By.Heat * AirHeats[i] * (Heat[i] - 0.3f), full = Full(Ts[i]), rh = Math.Min(Damp[i] / full, 1f), fogs = Ease(0.15f, 0.5f, fog);

                    // The air mass at the low ground's height, with nearly half of what the sun has put on the ground just now.
                    c.Air = Warm[i] + 0.45f * warms;
                    c.Freeze = land + (c.Air - Colder[i]) * D / 65f;                // (Conditions.FreezeHeight, from the land round here up)
                    float warm = Sat((c.Air - Colder[i] + 10f) / 40f);

                    // Heights, from the land round here up: cloud does not follow single hills, their tops stand in it.
                    float over = Math.Max(BaseOver[i] * (1f - 0.45f * layered), 0.03f * D);                     // rain fills the air under a deep deck
                    float lid = over + Math.Max(Mixed[i] * AirRules.LidOver - over, 0.04f * D * (1f + cover)) * perLid;
                    float baseOver = over + (0.0026f * D - over) * fogs; lid += (0.04f * D - lid) * fogs;
                    c.Base = land + baseOver;
                    c.Top = Math.Max(0.5f * land + D * (0.80f + 0.30f * warm), c.Base + 0.35f * D);
                    c.Lid = Math.Min(land + lid, c.Top - 0.05f * D);
                    if (c.Top > Ends)
                        c.Top = Math.Max(Ends, c.Lid + 0.05f * D);

                    c.Low = Math.Max(cover, fog);
                    c.Layered = Math.Max(cover > 0.02f ? layered / cover * Ease(0.05f, 0.4f, layered) : 0f, 0.2f * Sat((TopFull[i] - 0.9f) * 5f) * (1f - Sat(rises)));
                    c.Deck = Math.Min(D * (0.06f + 0.65f * layered * Sat((HighDampF[i] - 0.3f) * 2f)), 0.8f * (c.Top - c.Base)); c.Deck += (c.Lid - c.Base - c.Deck) * fogs;

                    // Cold air over warm wet ground boils in open rings; a wide sheet under sinking air that nothing heats lies in closed ones.
                    float open = Sat(under * 1.5f) * Sat(AirWater[i] * 1.5f) * Sat((wind - 4f) / 6f), closed = Sat((cover - 0.5f) * 2.5f) * Sat(0.3f + Sinks[i] - under) * (1f - Sat(rises * 1.2f));
                    c.Open = open * (1f - closed) - closed * (1f - fogs);

                    c.Rising = rises;
                    c.Unstable = Breaks[i];
                    c.Rows = Ease(5f, 10f, wind) * (1f - Ease(24f, 36f, wind)) * Sat(rises * 1.5f) * (1f - Sat((rises - 1.6f) / 0.8f)) * (1f - c.Layered);
                    c.Dry = Math.Max(Math.Min(1f - Sat(0.55f * rh + 0.45f * HighDampF[i]), 1f - 0.55f * c.Low), 0.8f * Arid[i] * (1f - fogs));      // (a desert's air is dry, but not under fog: on a small planet its nights are long enough for some)

                    c.High = high;
                    c.HighDeep = D * (0.04f + 0.16f * high);
                    c.HighBase = Math.Max(Math.Min(0.5f * land + D * (0.72f + 0.08f * warm), c.Top - c.HighDeep), c.Base + c.Deck + 0.02f * D);

                    float r = blow * (1f + 0.35f * Math.Min(rises, 1.5f)) / (lifts * (1f + Land.Rough[i])),     // (rising air brings the wind from higher up down in gusts)
                          loose = Land.Dust[i] * (1f - Sat(3f * Soil[i])) * (1f - Land.Frozen[i]);
                    c.Dust = r > 1f ? Sat(loose * (r * r * r - r) / 12f * By.Dust) : 0f;

                    c.Steady = Sat(Steady[i] * By.Rain);
                    c.Drizzle = Sat(Drizzle[i] * By.Rain);
                    c.Snow = Sat((1.5f - Ts[i]) * 0.5f);                            // (Land.Cold)

                    c.WindE = east; c.WindN = north;
                    c.ShearE = _upE[i] - 0.75f * east; c.ShearN = _upN[i] - 0.75f * north;
                    c.Press = Math.Max(Math.Min((PressLow[i] + _dips[i]) * 1000f, 100f), -100f);       // (held to its range: with every control at its most a low went a little past it)
                    cells[i] = c;
                }
            });
        }

        /// <summary>The maps that the old drawing and everything else of today goes by, from the new weather: r, g, b, a of Map and of Lift as WeatherMap.Fill writes them (Kept is the ground's own: it needs Ts and the lying water, snow and dust).</summary>
        public void TellOld(Condition[] cells, float lowShare, float liftSpan, float relief, byte[] map, byte[] lift)
        {
            float dryLift = 2500f * Depth / 5700f;
            for (int i = 0; i < N; i++)
            {
                Condition c = cells[i]; float showers = Sat(Showers[i] * 6f), rains = Math.Max(c.Steady, Math.Max(0.35f * c.Drizzle, showers));
                // The old drawing multiplies cloud by its own setting (2.25 as the owner has it), closes at 1 and rains from its layer only over 0.88.
                map[i * 4] = Byte(0.42f * c.Low + 0.58f * Math.Max(c.Steady, 0.5f * c.Drizzle)); map[i * 4 + 1] = Byte(rains * By.Rain);
                map[i * 4 + 2] = Byte(0.5f + c.WindE / 80f); map[i * 4 + 3] = Byte(0.5f + c.WindN / 80f);
                lift[i * 4] = Byte(Math.Max(Land.Height[i], 0f) / liftSpan);
                lift[i * 4 + 1] = Byte((c.Base - Math.Max(Region[i], 0f)) / dryLift);
                lift[i * 4 + 2] = Byte((0.10f * Math.Min(c.Rising, 1.5f) + 0.30f * Math.Min(c.Rising * c.Unstable, 2.5f) * Sat(Showers[i] * 40f)) / 2f);
                float climb = (CloudE[i] * RiseE[i] + CloudN[i] * RiseN[i]) / 1.5f; lift[i * 4 + 3] = Byte(Sat(climb) * 0.8f / 1.2f);
            }
        }
        private static byte Byte(float v) { return (byte)(Sat(v) * 255f + 0.5f); }
    }
}
