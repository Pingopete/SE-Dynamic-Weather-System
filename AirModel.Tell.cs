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

        /// <summary>How far over the land round here the air that rises gets damp enough for cloud, metres (next to nothing in fog): for whoever wants to know how dry the air is, whatever height the cloud itself then keeps to.</summary>
        public readonly float[] Over = new float[N];
        private readonly float[] _level = new float[N], _levelC = new float[CN], _inner = new float[N], _fogs = new float[N], _sheet = new float[N], _deep = new float[N];

        // How far round the base of cloud is evened out, radians: one and a half times the weather's depth.
        private float LevelReach { get { return MathHelper.Clamp(1.5f * Depth / R, 0.06f, 0.3f); } }

        /// <summary>
        /// What a place has to know of the country round it before its heights can be told.
        ///
        /// The base of low cloud is a level of its own. It is where rising air gets damp enough, and the air under a sheet of cloud has been stirred together over a wide country: so it does not climb
        /// with the land. Mountains stand in the cloud, or look out of it. (It was told from the land 3.6 km round: over the foot of a range it rose by 2,700 m in 8 km, the sheet lay on the mountains like
        /// a carpet, and from the side that was a smooth mound of cloud several kilometres high.)
        ///
        /// And a deck of cloud gets shallower towards its edge, and lumpier. (Two thousand metres and more deep wherever there was one, a band of rain 7 km wide was a block with upright walls.) `_inner`: how
        /// much of the sky is full round a place; `_sheet`: how far what is there is one layer; `_deep`: how much of the deepest there can be it has. `_fogs`: how much fog there is round it: the base has come
        /// down to the ground before the fog begins, where there is hardly a cloud to show the way down.
        /// </summary>
        private void Level()
        {
            for (int i = 0; i < N; i++) _level[i] = OverLand(i);
            Mean(_level, _levelC); Smooth(_levelC, CW, CH, CCos, LevelReach, 2); Spread(_levelC, _level);
            for (int i = 0; i < N; i++) _level[i] += Country[i];
            for (int i = 0; i < N; i++)
            {
                float layered = Layer[i], cover = Cover[i];
                _inner[i] = cover; _fogs[i] = Fog[i];
                _sheet[i] = cover > 0.02f ? layered / cover * Ease(0.05f, 0.4f, layered) : 0f;
                _deep[i] = layered * Sat((HighDampF[i] - 0.3f) * 2f);
            }
            float near = 0.4f * Depth / R;
            Smooth(_inner, W, H, Cos, near, 2); Smooth(_fogs, W, H, Cos, near, 2); Smooth(_sheet, W, H, Cos, near, 2); Smooth(_deep, W, H, Cos, 1.5f * near, 2);
        }

        // The floor of the valleys: the lowest ground within a quarter of the weather's depth, evened a little. Fog is the coldest air there is, and it lies there with its top level; hills and slopes look out of it.
        private void Floors(float[] ground)
        {
            int far = (int)Math.Round(0.25f * Depth / (R * Step));
            var rows = new float[N];
            for (int y = 0; y < H; y++)
                for (int x = 0, wide = (int)Math.Min(Math.Round(far / Math.Max(Cos[y], 0.05f)), 32); x < W; x++)
                {
                    float least = ground[x + y * W];
                    for (int k = -wide; k <= wide; k++) least = Math.Min(least, ground[((x + k) & (W - 1)) + y * W]);
                    rows[x + y * W] = least;
                }
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float least = rows[x + y * W];
                    for (int k = Math.Max(y - far, 0), end = Math.Min(y + far, H - 1); k <= end; k++) least = Math.Min(least, rows[x + k * W]);
                    Floor[x + y * W] = least;
                }
            Smooth(Floor, W, H, Cos, (0.5f + 0.5f * far) * Step, 2);
        }
        private float OverLand(int i) { return Math.Max(BaseOver[i] * (1f - 0.45f * Layer[i]), 0.03f * Depth); }      // rain fills the air under a deep deck

        /// <summary>
        /// Metres over the low ground that no storm's top may go over: a little under where the game's air ends. (Over that a thruster or a
        /// parachute has nothing to work on, and our own rain and thunder are silent.) On most planets no storm comes near it. Where the hills are low for the size
        /// of the planet, as on the game's Pertam and on some of the Workshop's, the game's air ends low as well, and the storms spread out under that.
        /// </summary>
        public float Ends = float.MaxValue;

        // Depths that a cold front raises the lid by here: the same as in the step (GroundBand), from what that step found.
        private float Raises(int i)
        {
            float cold = Comes[i] > 0f ? Comes[i] / AirRules.ComesBy : 0f; cold *= cold; cold = cold * cold / (1f + cold * cold);
            return AirRules.FrontRaises * Math.Min(By.Instability, 1f) * cold * Sat(0.5f - 1.5f * Under[i]) * Damp[i] * Thins[i] * Richer[i];
        }

        /// <summary>
        /// How dry the air round the cloud is, 0 to 1 (Condition.Dry): by how full the low air is (rh) and the air above (high), never very dry in thick cloud or fog;
        /// a desert's air is dry, but not under fog (fogs: how much fog lies round about; on a small planet its nights are long enough for some). The step asks the same, to know where heaps rain (CellRule.RainsFrom).
        /// </summary>
        internal static float DryOf(float rh, float high, float cover, float fog, float arid, float fogs)
        {
            return Math.Max(Math.Min(1f - Sat(0.55f * rh + 0.45f * high), 1f - 0.55f * Math.Max(cover, fog)), 0.8f * arid * (1f - fogs));
        }

        /// <summary>How many times as deep as by the stirred air alone the ordinary heaps get over their base, by how dry the air round them is (the step and the conditions alike). Not over a desert, however damp a spell is there: the air sinks over it (arid, 0 to 1).</summary>
        internal static float Deeper(float dry, float arid)
        {
            return 1f + AirRules.LidMoist * Sat((0.5f - dry) * 5f) * (1f - arid);
        }

        // A low area surrounded by higher ground, close to the local floor.
        // A plain at sea level and an exposed mountainside are not basins.
        internal float Shelter(int i)
        {
            float h = Land.Height[i];
            return Ease(0.015f * Depth, 0.09f * Depth, Region[i] - Math.Max(h, 0f))
                * (1f - Ease(0.01f * Depth, 0.06f * Depth, h - Floor[i]));
        }

        // Only the graphical mist sees this small allowance for cold air
        // pooling below the weather cell. Never add moisture to the model.
        internal float MistHumidity(int i, float rh)
        {
            if (rh <= 0.72f || rh >= 1f || Ts[i] >= 15f) return Sat(rh);
            float wind2 = GroundE[i] * GroundE[i] + GroundN[i] * GroundN[i];
            float pool = Shelter(i) * (1f - Ease(4f, 36f, wind2)) * (1f - Ease(3f, 15f, Ts[i]));
            return Sat(rh + 0.08f * Ease(0.72f, 0.94f, rh) * pool);
        }

        internal static float LiftDust(float ratio, float loose, float amount, float rh, float shelter)
        {
            if (amount <= 0f || loose <= 0f || ratio <= 1f || rh >= 0.95f) return 0f;
            // At low settings require stronger gusts as well as less dust.
            // Bound the cubic before scaling so a very fast wind cannot
            // silently turn a 0.07 storm setting into a full-strength wall.
            // (Only well below a half: taken all the way up to 1 there was no dust left anywhere under a half.)
            ratio *= (0.45f + 0.55f * Ease(0.05f, 0.5f, amount)) * (1f - 0.45f * shelter);
            if (ratio <= 1f) return 0f;
            float dry = 1f - Ease(0.60f, 0.95f, rh);
            float lifted = Sat(loose * (ratio * ratio * ratio - ratio) / 12f);
            return Sat(lifted * amount * dry);
        }

        /// <summary>The weather as everything else is told of it: every number of every cell, from what the last step found.</summary>
        public void Tell(Condition[] cells)
        {
            if (!By.New) { TellBefore(cells); return; }
            Spread(CSteerE, _upE, windComponent: true);
            Spread(CSteerN, _upN, windComponent: true);
            Dips(); Level(); Arms();
            float D = Depth, tall = D / 5700f, perLid = By.LidHigh, lifts = 7f * (float)Math.Sqrt(Gravity / 9.81f / Math.Max(Density, 0.05f));
            Bands(cy =>
            {
                for (int i = cy * 4 * W, end = i + 4 * W; i < end; i++)
                {
                    Condition c;
                    float land = Math.Max(Region[i], 0f), cover = Cover[i], layered = Layer[i], fog = Fog[i], rises = Rises[i], high = HighCover[i], under = Under[i];
                    float east = CloudE[i], north = CloudN[i], wind = (float)Math.Sqrt(east * east + north * north), ge = GroundE[i], gn = GroundN[i], blow = (float)Math.Sqrt(ge * ge + gn * gn);
                    float warms = AirRules.Swing * By.Heat * AirHeats[i] * (Heat[i] - 0.3f), full = Full(Ts[i]), rh = Math.Min(Damp[i] * Thins[i] / full, 1f), fogs = Ease(0.04f, 0.3f, _fogs[i]);

                    // The air mass at the low ground's height, with nearly half of what the sun has put on the ground just now.
                    c.Air = Warm[i] + 0.45f * warms;
                    c.Freeze = land + (c.Air - Colder[i]) * D / 65f;                // (Conditions.FreezeHeight, from the land round here up)
                    float warm = Sat((c.Air - Colder[i] + 10f) / 40f);

                    // Heights: how far over the land the cloud would begin, and how deep it is; then the level its base keeps to (see Level). Only fog lies on the land itself, a shallow sheet by itself; or it fills the air between the land and a deck of layered cloud, which stays as high as it is.
                    float over = OverLand(i), country = Country[i], level = _level[i], floor = Floor[i] + 0.0026f * D, alone = fogs * (1f - _sheet[i]);
                    float dry = DryOf(rh, HighDampF[i], cover, fog, Arid[i], fogs);
                    float lid = level + Math.Max(Mixed[i] * AirRules.LidOver - over, 0.04f * D * (1f + cover)) * Deeper(dry, Arid[i]) * perLid; lid += (floor + 0.0374f * D - lid) * alone;
                    Over[i] = over + (0.0026f * D - over) * fogs;
                    c.Base = level + (floor - level) * (floor < level ? fogs : alone);      // (a high valley whose floor is over a deck's own level stands in the deck: the deck is not raised to it)
                    c.Top = Math.Max(0.5f * country + D * (0.80f + 0.30f * warm), Math.Max(level, c.Base) + 0.35f * D);
                    // (A lid that moist air has deepened (Deeper) still leaves an eighth of the depth over it, for what gets through to go on into.)
                    c.Lid = Math.Max(Math.Min(lid, c.Top - 0.12f * D), c.Base + 0.03f * D);
                    if (c.Top > Ends)
                        c.Top = Math.Max(Ends, c.Lid + 0.05f * D);
                    c.Lid = Math.Max(c.Lid, Math.Min(c.Lid + D * Raises(i) * perLid * (1f - fogs), c.Top - 0.15f * D));      // (before a cold front; and what breaks through there still has room over it)

                    // (Quite full only where the sky round about is full too, so that a sheet ends in lumps and gaps over a few kilometres and not in an upright wall.)
                    c.Low = Math.Max(Math.Min(cover, 0.92f + 0.08f * Ease(0.6f, 0.97f, _inner[i])), fog);
                    c.Steady = Sat(Steady[i] * By.Rain);
                    // (Where steady rain falls the cloud is at least as much of one piece as it rains hard: a band of rain can be narrower than what `_sheet` is evened out over.)
                    c.Layered = Math.Max(Math.Max(_sheet[i], c.Steady), 0.2f * Sat((TopFull[i] - 0.9f) * 5f) * (1f - Sat(rises)));
                    float deep = level + Math.Min(D * (0.06f + 0.65f * _deep[i]), 0.8f * (c.Top - level));
                    float deck = Math.Max(deep + (c.Lid - deep) * alone - c.Base, 0.03f * D), stands = 0.86f * Math.Max(c.Lid - c.Base, 0.02f * D); stands += (Math.Max(stands, 0.88f * deck) - stands) * c.Layered;
                    c.Deck = stands;

                    // Cold air over warm wet ground boils in open rings; a wide sheet under sinking air that nothing heats lies in closed ones.
                    float open = Sat(under * 1.5f) * Sat(AirWater[i] * 1.5f) * Sat((wind - 4f) / 6f), closed = Sat((cover - 0.5f) * 2.5f) * Sat(0.3f + Sinks[i] - under) * (1f - Sat(rises * 1.2f));
                    c.Open = open * (1f - closed) - closed * (1f - fogs);

                    c.Rising = rises;
                    c.Unstable = Breaks[i];
                    c.Rows = Ease(5f, 10f, wind) * (1f - Ease(24f, 36f, wind)) * Sat(rises * 1.5f) * (1f - Sat((rises - 1.6f) / 0.8f)) * (1f - c.Layered);
                    c.Dry = dry;

                    c.High = high;
                    c.HighDeep = D * (0.04f + 0.16f * high);
                    c.HighBase = Math.Max(Math.Min(0.5f * country + D * (0.72f + 0.08f * warm), c.Top - c.HighDeep), c.Base + deck + 0.02f * D);

                    float r = blow * (1f + 0.35f * Math.Min(rises, 1.5f)) / (lifts * (1f + Land.Rough[i])),     // (rising air brings the wind from higher up down in gusts)
                          loose = Land.Dust[i] * (1f - Sat(3f * Soil[i])) * (1f - Land.Frozen[i]);
                    c.Dust = r > 1f && loose > 0f && By.Dust > 0f ? LiftDust(r, loose, By.Dust, rh, Shelter(i)) : 0f;

                    c.Drizzle = Sat(Drizzle[i] * By.Rain);
                    c.Snow = Sat((1.5f - Ts[i]) * 0.5f);                            // (Land.Cold)

                    c.WindE = east; c.WindN = north;
                    c.ShearE = _upE[i] - 0.75f * east; c.ShearN = _upN[i] - 0.75f * north;
                    c.Press = Math.Max(Math.Min((PressLow[i] + _dips[i]) * 1000f, 100f), -100f);       // (held to its range: with every control at its most a low went a little past it)
                    Broken(i, ref c, stands, deck / D);
                    cells[i] = c;
                }
            });
        }
    }
}
