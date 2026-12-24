using System;
using System.Diagnostics;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    internal sealed unsafe partial class AirModel
    {
        // The last step's findings, which the conditions are told from. Not saved: FindOut works them out again after a load.
        public readonly float[] Ts = new float[N], Cover = new float[N], Fog = new float[N], Lift = new float[N], Rises = new float[N], Breaks = new float[N], Layer = new float[N], Sinks = new float[N], Steady = new float[N], Drizzle = new float[N], Showers = new float[N], Thunder = new float[N];
        public readonly float[] TopFull = new float[N], BaseOver = new float[N], HighCover = new float[N], Under = new float[N];

        public readonly double[] Ms = new double[12];
        private readonly Stopwatch _watch = new Stopwatch(); private double _at;
        private void Mark(int k) { double t = _watch.Elapsed.TotalMilliseconds; Ms[k] += t - _at; _at = t; }

        /// <summary>One step of the weather.</summary>
        public void Advance()
        {
            _watch.Restart(); _at = 0;
            Clock += Dt; Steps++; SinceKept++; Looked = false;
            Vector3 sun = Sun.At(Clock);
            if (Spent != null) { Hours(sun); Array.Copy(Damp, _dampWas, N); Array.Copy(HighDamp, _highWas, CN); Array.Clear(_heapsUp, 0, CN); }

            Pressure(); Mark(0);
            Push(); Mark(1);
            Winds(); Mark(2);
            Meetings(); GlideUp(); Mark(3);

            // Everything is read where its air was when the fields were last kept, and what has been put in since is added where it was put in.
            if (AirBooks.On) { Array.Copy(Damp, AirBooks.Before, N); AirBooks.Steps++; }
            float back = Dt * SinceKept;
            if (Wide) Bands(cy => PathsWide(CarryE, CarryN, R, back, _fromX, _fromY, cy * 4, cy * 4 + 4));
            else Bands(cy => Carry.Paths(CarryE, CarryN, R, back, _fromX, _fromY, cy * 4, cy * 4 + 4)); Mark(4);
            bool sides = Wide && (_side == null || SinceKept == 1);
            if (sides) { if (_side == null) _side = new float[N * 4]; Bands(cy => SideBySide(cy * 4, cy * 4 + 4)); }
            if (Wide) Bands(cy => CarryWide(cy * 4, cy * 4 + 4));
            else Bands(cy =>
            {
                Carry.Cubic(WarmKept, Warm, _fromX, _fromY, cy * 4, cy * 4 + 4);
                Carry.Cubic(DampKept, Damp, _fromX, _fromY, cy * 4, cy * 4 + 4);
                Carry.Cubic(ChillKept, Chill, _fromX, _fromY, cy * 4, cy * 4 + 4);
                for (int i = cy * 4 * W, end = i + 4 * W; i < end; i++)
                {
                    Warm[i] += WarmSince[i];
                    float q = Damp[i] + DampSince[i], c = Chill[i] + ChillSince[i];
                    Damp[i] = q < 0.05f ? 0.05f : q; Chill[i] = c < 0f ? 0f : c;
                }
            }); Mark(5);
            if (Spent != null) for (int i = 0; i < N; i++) Spend(0, i, Damp[i] - _dampWas[i]);
            CarryHigh(); Mark(6);
            if (Spent != null) for (int i = 0; i < CN; i++) SpentHigh[0][i] += HighDamp[i] - _highWas[i];
            SunOnAir(sun);
            Spread(HighDamp, HighDampF); Spread(HighWarm, HighWarmF); Spread(SunLag, SunLagF); Mark(7);

            // (What is on its way up, and what is still raised, goes along with the wind that carries the clouds.)
            if (Steps % 5 == 0) { Along(Loaded); Along(LoadedRise); }
            if (Steps % 5 == 2) Along(Raised);
            Rims();
            bool keep = SinceKept >= Hold;
            Array.Clear(CShow, 0, CN); Array.Clear(CLift, 0, CN); Array.Clear(CRain, 0, CN); Array.Clear(CHeat, 0, CN);
            Bands(cy => Ground(cy, sun, keep, Dt)); _begins = false; _finds++; Mark(8);
            if (keep) SinceKept = 0;
            HighAir();
            Mean(Damp, CDamp);
            LiveLows(); Mark(9);
        }

        // What the weather remembers of its rising air (saved with the state): how unstable the air was that is now on its way up a tower, how strongly it rises, and how far air is still raised as a layer (AirModel.Fronts.cs).
        public readonly float[] Loaded = new float[N], LoadedRise = new float[N];
        /// <summary>Rising air along the rim of the storms' cold air, 0 to 1: Rims.</summary>
        public readonly float[] Gust = new float[N];
        /// <summary>Of the steady rain that is told, what only comes of air blown up a slope.</summary>
        public readonly float[] Slopes = new float[N];
        private bool _begins;           // these begin at what the air gives at the moment (after a state of the older weather was taken up, which has none of them)

        // Where the cold air under storms ends it pushes the warm air up: by how steeply it ends there, all of it at GustEdge.
        private void Rims()
        {
            float edge = AirRules.TryGustEdge * (R > 60000f ? (float)Math.Pow(60000f / R, 0.66) : 1f), kn = 1000f / (2f * Step * R * edge);        // (on a larger planet the cells of the map are wider, and every edge in it flatter)
            Bands(cy =>
            {
                for (int y = cy * 4; y < cy * 4 + 4; y++)
                {
                    float ke = kn / Math.Max(Cos[y], 0.05f); int row = y * W, up = Math.Max(y - 1, 0) * W, down = Math.Min(y + 1, H - 1) * W;
                    for (int x = 0; x < W; x++)
                    {
                        float a = (Chill[((x + 1) & (W - 1)) + row] - Chill[((x - 1) & (W - 1)) + row]) * ke, b = (Chill[x + up] - Chill[x + down]) * kn;
                        Gust[x + row] = Math.Min((float)Math.Sqrt(a * a + b * b), 1f);
                    }
                }
            });
        }

        private static int SatHere(float px, float py) => ((int)Math.Round(px) & (W - 1)) + MathHelper.Clamp((int)Math.Round(py), 0, H - 1) * W;
        private void Along(float[] field)
        {
            float per = 5f * Dt / R / Step;      // (every fifth step, five steps' way: each reading between cells evens it out a little)
            Bands(cy =>
            {
                for (int y = cy * 4; y < cy * 4 + 4; y++)
                {
                    float wide = 1f / Math.Max(Cos[y], 0.05f);
                    for (int x = 0; x < W; x++)
                    {
                        int i = x + y * W;
                        _alongs[i] = At(field, W, H, x - MathHelper.Clamp(CloudE[i] * per * wide, -40f, 40f), y + CloudN[i] * per);
                    }
                }
            });
            Array.Copy(_alongs, field, N);
        }
        private readonly float[] _alongs = new float[N];
        public double Took; public long Taken;              // ms that the storms' own work took, and how often (for the checks)

        /// <summary>
        /// What the storms that stand do to the air, there and then: rain and cold dry air that comes down under them, in lobes and farther down the wind, and the warmth of that rain laid into the air above. After every step
        /// of a model, whoever steps it (WeatherMap.StormsTake).
        /// </summary>
        internal void StormsTook(CellSet set)
        {
            float per = Dt / Crossing, near = 1f - (float)Math.Exp(-Dt / 300.0), dries = 1f - (float)Math.Exp(-Dt / 900.0), draws = AirRules.DrawsWide > 0f ? AirRules.Draws : 0f;
            for (int n = 0; n < set.Count[2]; n++)
            {
                ref Cell cell = ref set.Cells[2][n];
                if (cell.Pool < 0.02f && cell.Rain < 0.05f || cell.Height < 0.3f * Depth) continue;
                float reach = 1.35f * Math.Max(1.4f * cell.PoolRadius, cell.Radius) / R, fell = 0f, lat = (float)Math.Asin(MathHelper.Clamp(cell.Way.Y, -1f, 1f));
                Place(cell.Way, W, H, out float px, out float py);
                Vector3 east = Conditions.East(cell.Way), north = Vector3.Cross(east, cell.Way); if (north.Y < 0f) north = -north;
                float turn1 = (cell.Draw & 1023u) * 0.0061359f, turn2 = ((cell.Draw >> 10) & 1023u) * 0.0061359f; int here = SatHere(px, py);
                float bE = GroundE[here], bN = GroundN[here], blow = (float)Math.Sqrt(bE * bE + bN * bN) + 0.1f, long1 = 0.3f * blow / (blow + 5f); bE /= blow; bN /= blow;
                int far = (int)(reach / Step) + 1, wide = Math.Min((int)(reach / (Step * Math.Max((float)Math.Cos(lat), 0.05f))) + 1, W / 2 - 1), mx = (int)Math.Round(px), my = (int)Math.Round(py);
                for (int y = Math.Max(my - far, 0); y <= Math.Min(my + far, H - 1); y++)
                    for (int dx = -wide; dx <= wide; dx++)
                    {
                        int x = (mx + dx) & (W - 1), i = x + y * W;
                        float off = (Globe.Way(x, y) - cell.Way).Length() * R;
                        float along = off / Math.Max(cell.PoolRadius, 1f);
                        if (along > 1.66f && off > 1.1f * Math.Max(cell.Radius, 1f)) continue;     // (out of reach however the lobes lie: along is never divided by more than 1.65)
                        if (off > 1f)
                        {
                            Vector3 to = (Globe.Way(x, y) - cell.Way) * (R / off); float e = Vector3.Dot(to, east), nn = Vector3.Dot(to, north), a = (float)Math.Atan2(nn, e);
                            along /= Math.Max(1f + long1 * (e * bE + nn * bN) + 0.16f * (float)Math.Sin(2f * a + turn1) + 0.12f * (float)Math.Sin(3f * a + turn2) + 0.07f * (float)Math.Sin(5f * a + turn1 + turn2), 0.4f);
                        }
                        float pool = cell.Pool * (1f - Ease(0.15f, 1f, along)), core = cell.Rain * (1f - Ease(0.6f, 1.1f, off / Math.Max(cell.Radius, 1f)));
                        if (pool <= 0f && core <= 0f) continue;
                        float q = Damp[i], ch = Chill[i], rs = Math.Min(q / Full(Ts[i]), 1f);
                        float dch = Math.Max(AirRules.TryPool * (0.35f + 0.65f * (1f - rs)) * 1.6f * pool - ch, 0f) * near, rains = q * Math.Min(3.2f * core * per, 0.5f), dq = -Math.Min((1f - draws) * rains + q * AirRules.TryDries * pool * dries, 0.5f * q);
                        fell += rains * Cos[y] * Step * Step * R * R;
                        if (AirRules.TryAloft > 0f)
                        {
                            int up = (y >> 2) * CW + (x >> 2);
                            float turned = q * Math.Min(AirRules.TryDries * pool * dries, 0.5f) * AirRules.TryAloft * 0.0625f / (3f * 0.25f * Full(HighWarm[up]));     // (three times as heavy air, that holds a quarter as much)
                            if (HighDamp[up] < 1.15f) HighDamp[up] = Math.Min(HighDamp[up] + turned, 1.15f);
                        }
                        Damp[i] = q + dq; Chill[i] = ch + dch;
                        // (Just after the fields were kept afresh what stands is what is kept: a state copied then has no more than that in it.)
                        if (SinceKept == 0) { DampKept[i] = q + dq; ChillKept[i] = ch + dch; } else { DampSince[i] += dq; ChillSince[i] += dch; }
                        Soil[i] = Math.Min(Soil[i] + 3f * Sat(3.2f * core) * per, 1f);
                    }
                if (draws > 0f) Drawn(cell.Way, lat, draws * fell);
                Warms(cell.Way, lat, fell * 2.5f / 3f / per);
            }
        }

        // The water that rains out of a storm has not lain under it: the tower draws in the low air from all round, and drier air from above sinks into its place. So what falls is taken from the country round the storm as far as
        // that inflow reaches (DrawsWide), from each place by what it holds: the same water as before, but the next storm beside this one finds less of it. `water`: g/kg times square metres.
        private void Drawn(Vector3 way, float lat, float water)
        {
            if (water <= 0f) return;
            float reach = Math.Max(AirRules.DrawsWide * Depth / R, 1.5f * Step), whole = 0f;
            Place(way, W, H, out float px, out float py);
            int far = (int)(reach / Step) + 1, wide = Math.Min((int)(reach / (Step * Math.Max((float)Math.Cos(lat), 0.05f))) + 1, W / 2 - 1), mx = (int)Math.Round(px), my = (int)Math.Round(py), y0 = Math.Max(my - far, 0), y1 = Math.Min(my + far, H - 1), n = 0;
            int most = (y1 - y0 + 1) * (2 * wide + 1);
            if (_warmsAt.Length < most) { _warmsAt = new int[most]; _warmsBy = new float[most]; }
            for (int y = y0; y <= y1; y++)
                for (int dx = -wide; dx <= wide; dx++)
                {
                    int i = ((mx + dx) & (W - 1)) + y * W;
                    float w = 1f - (Globe.Way(i & (W - 1), y) - way).LengthSquared() / (reach * reach);
                    if (w <= 0f) continue;
                    _warmsAt[n] = i; _warmsBy[n++] = w; whole += w * Damp[i] * Cos[y];
                }
            whole *= Step * Step * R * R;
            if (whole <= 0f) return;
            float share = Math.Min(water / whole, 0.25f);
            for (int k = 0; k < n; k++)
            {
                int i = _warmsAt[k]; float dq = -Damp[i] * share * _warmsBy[k];
                Damp[i] += dq;
                if (SinceKept == 0) DampKept[i] = Damp[i]; else DampSince[i] += dq;
            }
        }

        // The warmth of the water that has fallen, 2.5 K for each g/kg, laid into the three times as heavy air above: K a crossing, for the next step to put there. No air up there stays warmer than the air beside it: what a
        // storm heats rises and pushes out, what is round it sinks and is warmed by that, and it goes out as a wave at some 30 m/s, so within the storm's own time it lies over all the country round (WarmsWide). That is what one
        // storm does to the next: over the air beside it lies warmer air than before. (Laid all on the few square kilometres under the storm it was many K there, more than any air is worth, and a stone's throw off nothing.)
        private void Warms(Vector3 way, float lat, float warmth)
        {
            if (warmth <= 0f) return;
            float reach = Math.Max(AirRules.WarmsWide * Depth / R, 0.71f * CStep), whole = 0f;
            Place(way, CW, CH, out float px, out float py);
            int far = (int)(reach / CStep) + 1, wide = Math.Min((int)(reach / (CStep * Math.Max((float)Math.Cos(lat), 0.05f))) + 1, CW / 2 - 1), mx = (int)Math.Round(px), my = (int)Math.Round(py), y0 = Math.Max(my - far, 0), y1 = Math.Min(my + far, CH - 1), n = 0;
            int most = (y1 - y0 + 1) * (2 * wide + 1);
            if (_warmsAt.Length < most) { _warmsAt = new int[most]; _warmsBy = new float[most]; }
            for (int y = y0; y <= y1; y++)
                for (int dx = -wide; dx <= wide; dx++)
                {
                    int x = (mx + dx) & (CW - 1);
                    float w = 1f - (CWay(x, y) - way).LengthSquared() / (reach * reach);
                    if (w <= 0f) continue;
                    _warmsAt[n] = x + y * CW; _warmsBy[n++] = w; whole += w * CCos[y];
                }
            whole *= CStep * CStep * R * R;
            if (whole > 0f) for (int k = 0; k < n; k++) CShow[_warmsAt[k]] += warmth * _warmsBy[k] / whole;
        }
        private int[] _warmsAt = new int[256]; private float[] _warmsBy = new float[256];

        /// <summary>After a load, and for nothing else: what the last step found, worked out again from the saved state without moving it on.</summary>
        public void FindOut()
        {
            Pressure(); Push(); Winds(); Meetings(); GlideUp();
            Spread(HighDamp, HighDampF); Spread(HighWarm, HighWarmF); Spread(SunLag, SunLagF); Rims();
            var show = (float[])CShow.Clone(); var heat = (float[])CHeat.Clone();
            Vector3 sun = Sun.At(Clock);
            Bands(cy => Ground(cy, sun, false, 0f)); _begins = false; _finds++;
            Array.Copy(show, CShow, CN); Array.Copy(heat, CHeat, CN);
            Looked = true;
        }

        /// <summary>The findings are FindOut's, and not the last step's own: they are not quite the same numbers, since a step finds things out while it changes them. (Whoever makes the same conditions again has to know which they were told from: WeatherMap.KeepNew.cs.)</summary>
        public bool Looked;

        // The upper air on its own map, carried by the wind up there.
        private readonly float[] _highA = new float[CN], _highB = new float[CN];
        private void CarryHigh()
        {
            if (AirBooks.On) Array.Copy(HighDamp, AirBooks.HighBefore, CN);
            int every = Math.Max((int)AirRules.TryEvery, 1);
            if (every > 1 && Steps % every != 0) return;
            float per = Dt * every / R, go = AirRules.TryHighGo, back = AirRules.TryBack;
            Returns();
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW; Vector3 n = CWay(x, y);
                    float ue = CAlongE[i] * go, un = CAlongN[i] * go;
                    Vector3 e = new Vector3(-CSinLon[x], 0f, CCosLon[x]), u = new Vector3(-CSin[y] * CCosLon[x], CCos[y], -CSin[y] * CSinLon[x]);
                    Place(Vector3.Normalize(n - (e * (ue + _backE[i] * back) + u * (un + _backN[i] * back)) * per), CW, CH, out float px, out float py);
                    _highA[i] = Keen(HighDamp, px, py);
                    // (The warmth goes without the return flow: what that brings, and what its sinking and rising do to the warmth, cancel out.)
                    Place(Vector3.Normalize(n - (e * ue + u * un) * per), CW, CH, out px, out py);
                    _highB[i] = Keen(HighWarm, px, py);
                }
            Array.Copy(_highA, HighDamp, CN); Array.Copy(_highB, HighWarm, CN);
        }

        // A field of the coarse map at a place, off a smooth curve through the sixteen cells round it, held between the nearest four (Carry.Cubic).
        private static float Keen(float[] f, float x, float y)
        {
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y); float a = x - x0, b = y - y0, sum = 0f, lo = float.MaxValue, hi = float.MinValue;
            float ga = 1f - a, gb = 1f - b;
            for (int r = -1; r < 3; r++)
            {
                float wy = r == -1 ? -b * gb * (gb + 1f) / 6f : r == 0 ? (b + 1f) * gb * (gb + 1f) * 0.5f : r == 1 ? (b + 1f) * b * (gb + 1f) * 0.5f : -(b + 1f) * b * gb / 6f;
                for (int c = -1; c < 3; c++)
                {
                    float wx = c == -1 ? -a * ga * (ga + 1f) / 6f : c == 0 ? (a + 1f) * ga * (ga + 1f) * 0.5f : c == 1 ? (a + 1f) * a * (ga + 1f) * 0.5f : -(a + 1f) * a * ga / 6f, v = Cell(f, CW, CH, x0 + c, y0 + r);
                    sum += v * wx * wy;
                    if ((c == 0 || c == 1) && (r == 0 || r == 1)) { lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
                }
            }
            return sum < lo ? lo : sum > hi ? hi : sum;
        }

        // What flows across the lines of pressure low down comes back higher up: for each coarse cell, that flow turned round. (The planet's own share of it is what the winds that carry the air masses leave
        // out, WindRow; of the lows' it is the part of the low wind that goes with their push.)
        private readonly float[] _backE = new float[CN], _backN = new float[CN];
        private void Returns()
        {
            Array.Clear(_backE, 0, CN); Array.Clear(_backN, 0, CN);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = x + y * W, ci = (y >> 2) * CW + (x >> 2);
                    float le = 0.35f * GroundE[i] + 0.65f * CloudE[i], ln = 0.35f * GroundN[i] + 0.65f * CloudN[i], ae = CarryE[i] - le, an = CarryN[i] - ln;
                    _backE[ci] += ae * 0.0625f; _backN[ci] += an * 0.0625f;
                }
            if (AirBooks.On) for (int y = 0; y < CH; y++) for (int x = 0; x < CW; x++) { int i = x + y * CW; AirBooks.High[10][i] += _backE[i]; AirBooks.High[11][i] += _backN[i] * (y < CH / 2 ? 1f : -1f); }
        }

        // The sun of the hour as the air mass and the pressure feel it, and the warmth of the air above.
        private void SunOnAir(Vector3 sun)
        {
            float lag = Sun.Day > 0 ? 1f - (float)Math.Exp(-Dt / (0.05 * Sun.Day)) : 1f, tide = 1f - (float)Math.Exp(-Dt / Math.Min(0.4f * Crossing, 4000f));
            float take = Dt / (1.5f * Crossing), cools = AirRules.HighCools + By.StormsColder;
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW;
                    float now = (float)Math.PI * Math.Max(CCos[y] * (CCosLon[x] * sun.X + CSinLon[x] * sun.Z) + CSin[y] * sun.Y, 0f);
                    SunLag[i] += (now - SunLag[i]) * lag;
                    Tide[i] += (AirRules.Swing * (CHeat[i] - 0.18f) * 0.6f - Tide[i]) * tide;
                    if (Tally != null) { int b = Tallied.Belt(CLat[y]); Tally.CSum[b, 0] += CCos[y]; Tally.CSum[b, 1] += CCos[y] * (CLevel[i] - cools - AirRules.HighCoolsWarm * Sat((CLevel[i] + 5f) / 35f) - HighWarm[i]) / 1.5f; Tally.CSum[b, 2] += CCos[y] * CShow[i]; Tally.CSum[b, 5] += CCos[y] * HighWarm[i]; Tally.CSum[b, 6] += CCos[y] * CSmooth[i]; }
                    HighWarm[i] += (CLevel[i] - cools - AirRules.HighCoolsWarm * Sat((CLevel[i] + 5f) / 35f) - HighWarm[i]) * take + CShow[i] * Dt / Crossing;
                }
        }

        /// <summary>What sun, ground and air do to each other at every place of four rows: the heating of the ground, how high the air is stirred, cloud, rising air, rain, and what that does back. With dt = 0 it only looks.</summary>
        private void GroundBand(int cy, Vector3 sun, bool keep, float dt)
        {
            bool moves = dt > 0f, dayLong = Sun.Day > 0;
            float D = Depth, tall = D / 5700f, scale = AirRules.Scale * tall, perScale = 1f / scale, perD = 1f / D, heatBy = By.Heat, day = DayShare * AirRules.HourWarms * heatBy, per = dt / Crossing;
            float grow = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.07 * Sun.Day : 1200.0)) : 0f, sinks = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.06 * Sun.Day : 1200.0)) : 0f;
            float takes = per / AirRules.AirTakes, gives = per / AirRules.GivesOff, chillGone = dt / (2400f * (float)Math.Sqrt(tall)), dews = Math.Min(per * 16f, 0.5f), holds = Holds, swing = AirRules.Swing * heatBy, perFull = 1f / (AirRules.CloudFull - AirRules.CloudFrom);
            float perLid = By.LidHigh, lidWarms = By.LidWarms, perComes = 1f / AirRules.ComesBy, raisesBy = Math.Min(By.Instability, 1f), byBreaks = By.StormsWorth;
            float source = By.Moisture * By.Moisture * By.Moisture;       // (Moisture says how much water the ground has to give, and not how full it can fill the air)
            const float room = 0.86f;
            bool begins = _begins, writes = moves || begins;
            float climbs1 = begins ? 1f : 1f - (float)Math.Exp(-dt / (AirRules.TryClimb * tall)), climbs2 = begins ? 1f : 1f - (float)Math.Exp(-dt / (AirRules.TryRise * tall));
            float heldUp = begins ? 1f : 1f - (float)Math.Exp(-dt / (AirRules.TryHeldUp * tall)), heldDown = begins ? 1f : 1f - (float)Math.Exp(-dt / (AirRules.TryHeld * tall));
            float* say = stackalloc float[Tallied.Terms.Length];
            fixed (float* warmA = Warm, dampA = Damp, chillA = Chill, warmKept = WarmKept, dampKept = DampKept, chillKept = ChillKept, warmSince = WarmSince, dampSince = DampSince, chillSince = ChillSince, heatA = Heat, mixedA = Mixed, shadeA = Shade, soilA = Soil)
            fixed (float* water0 = Land.Water, airWater = AirWater, airHeats = AirHeats, answers = Answers, colder = Colder, richer = Richer, clime = Clime, mass = Mass, crags = Crags, aridA = Arid, riseE = RiseE, riseN = RiseN)
            fixed (float* glides0 = Glides, conv0 = Conv, front0 = Front, comes0 = Comes, cloudE = CloudE, cloudN = CloudN, groundE = GroundE, groundN = GroundN, highF = HighDampF, highWarm = HighWarmF, sunLag = SunLagF, sinLon = SinLon, cosLon = CosLon)
            fixed (float* outTs = Ts, outCover = Cover, outFog = Fog, outLift = Lift, outRises = Rises, outBreaks = Breaks, outSteady = Steady, outDrizzle = Drizzle, outShowers = Showers, outThunder = Thunder, outFull = TopFull, outBase = BaseOver, outHigh = HighCover, outUnder = Under, outLayer = Layer, outSinks = Sinks, outSlopes = Slopes)
                for (int y = cy * 4; y < cy * 4 + 4; y++)
                {
                    float sx = Cos[y] * sun.X, sz = Cos[y] * sun.Z, sy = Sin[y] * sun.Y, ny = Cos[y] * sun.Y, sinY = Sin[y];
                    for (int x = 0; x < W; x++)
                    {
                        int i = x + y * W, ci = cy * CW + (x >> 2);
                        float thins = Thins[i], t = warmA[i], q = dampA[i] * thins, ch = chillA[i], heats = airHeats[i], water = airWater[i];
                        water += (1f - water) * 0.6f * soilA[i];

                        // ---- the ground and the sun
                        // The sun on the ground stands against the slope's own upright, so that the side that faces it warms first in the morning and the other lies in shade; only while the sun is over the
                        // horizon there, and with the slope held to what a hillside can be (Steepest).
                        float up = sx * cosLon[x] + sz * sinLon[x] + sy;
                        if (up > 0f)
                        {
                            float gE = riseE[i], gN = riseN[i], g2 = gE * gE + gN * gN;
                            if (g2 > Steepest * Steepest) { float k = Steepest / Root(g2); gE *= k; gN *= k; g2 = Steepest * Steepest; }
                            float sunE = cosLon[x] * sun.Z - sinLon[x] * sun.X, sunN = ny - sinY * (cosLon[x] * sun.X + sinLon[x] * sun.Z);
                            up = (up - gE * sunE - gN * sunN) / Root(1f + g2); if (up < 0f) up = 0f;
                        }
                        else up = 0f;
                        float heat = heatA[i]; if (moves) heatA[i] = heat += (up * shadeA[i] - heat) * answers[i];
                        float ground = t - colder[i], warms = swing * heats * (heat - 0.3f), ts = ground + warms - ch, ta = ground + 0.45f * warms - ch;      // degrees at the ground, and in the stirred air over it
                        float full = Full(ts), rs = q / full, ra = q / Full(ta); if (rs > 1.2f) rs = 1.2f; if (ra > 1.2f) ra = 1.2f;                            // how full of water each is
                        float intoAir = heat * heats * (1f - 0.45f * water) * heatBy; CHeat[ci] += intoAir * 0.0625f;
                        float sunny = intoAir > 0.02f ? (intoAir - 0.02f) * (1f + 0.5f * crags[i]) : 0f; intoAir = intoAir > 0.12f ? intoAir - 0.12f : 0f;

                        // ---- air from elsewhere: colder or warmer than this ground asks for at this hour
                        float hour = sunLag[i] - clime[i]; if (hour > 0f) hour /= 1f + 0.35f * hour;
                        float climate = mass[i] + day * hour;
                        float under = (climate - t) * (1f / 7f); under = under > 1f ? 1f : under < -1f ? -1f : under;     // +1: cold air over ground that warms it, -1: warm air over cold ground

                        // ---- lift: air that runs together, fronts, slopes
                        float conv = conv0[i], lift = conv > 0f ? conv / (conv + 5f) : 0f, sink = conv < 0f ? -conv / (2f - conv) : 0f;
                        float front = front0[i]; front = front / (front + 3f);
                        // A cold front: the cold air that comes on throws up the warm air for some way before it, all the more the more water that holds; and behind the line it sinks and spreads.
                        float cold = comes0[i] > 0f ? comes0[i] * perComes : 0f; cold *= cold; cold = cold * cold / (1f + cold * cold);      // (so steeply that a cool wind off the sea is none)
                        float before = 0.5f - 1.5f * under; before = before < 0f ? 0f : before > 1f ? 1f : before;      // (which side of it this is)
                        float line = cold * before, pushes = AirRules.FrontLifts * line;
                        float slope = (cloudE[i] * riseE[i] + cloudN[i] * riseN[i]) * (1f / 1.5f); slope = slope > 1f ? 1f : slope < -1f ? -1f : slope;
                        float climbs = slope > 0f ? slope : 0f;
                        // Air that is lifted as a layer (it runs together, or warm air slides up over cold: Glides) stays up for a while when the lift has let go, and goes along with the wind. Air that would go on rising by
                        // itself refuses to rise as a layer: it goes into heaps and towers with sinking air between them. (Loaded: what it is worth for that, as it was a step ago.)
                        float glide = glides0[i], lifted = 1f - (1f - 0.8f * lift) * (1f - 0.9f * front) * (glide > 0f ? 1f - AirRules.TryGlide * glide : 1f), calm = 1f - Sat(AirRules.TryLayerCalm * Loaded[i]);
                        float held = Raised[i], to = lifted * calm; if (writes) Raised[i] = held += (to - held) * (to > held ? heldUp : heldDown); if (to > held) held = to;
                        float broad = 1f - (1f - (held > lifted ? held : lifted)) * (1f - 0.25f * climbs);
                        if (slope < 0f) sink -= 0.5f * slope; sink += AirRules.ColdSinks * cold * (1f - before); if (glide < 0f) sink -= AirRules.TryGlideSinks * glide; if (moves && sink > 0f) Raised[i] -= Raised[i] * Math.Min(sink * heldDown * AirRules.TryHeldSinks, 1f);
                        float arid = aridA[i]; broad *= 1f - 0.7f * arid; if (sink < 0.8f * arid) sink = 0.8f * arid;

                        // ---- how high the air is stirred
                        float reach = 0.06f + 0.40f * Root(intoAir) * (1f - 0.35f * water) + (under > 0f ? 0.12f * under : 0.03f * under) + 0.08f * broad - 0.10f * sink;
                        reach = D * (reach < 0.03f ? 0.03f : reach > 0.6f ? 0.6f : reach);
                        // Under a sheet that nearly closes the sky the night does not settle the air: the sheet's top cools, the cold sinks and keeps the air under it turning over, so that the sheet holds and
                        // thickens toward morning. Once the sun warms the ground through it that stops, and by day it thins and breaks. (How closed the sky is goes by the shade the last step left, which is
                        // saved: under 0.45 the sky is as good as closed, over 0.55 it is not. This step's cover is not known yet.)
                        float night = D * AirRules.SheetNight * Sat((0.55f - shadeA[i]) * 10f) * (1f - Sat(heat * 4f)); if (reach < night) reach = night;
                        float mixed = mixedA[i]; if (moves) mixedA[i] = mixed += (reach - mixed) * (reach > mixed ? grow : sinks);

                        // ---- rising air
                        // (What the sun stirs goes on growing with the depth it has stirred, which is greatest some hours after noon.)
                        float deepens = mixed * perD * AirRules.StirsDeep; if (deepens > 1.2f) deepens = 1.2f;
                        float bySun = 2.05f * sunny / Root(sunny + 0.1f) * (1f - AirRules.StirsLag + AirRules.StirsLag * deepens), stirs = bySun + (under > 0f ? 0.45f * under : 0f), rises = stirs + 1.3f * front + pushes + 0.5f * lift + 0.5f * climbs;
                        if (ch > 0.3f) rises /= 1f + 0.35f * ch;
                        rises += AirRules.TryGust * Gust[i];
                        rises *= By.Rising; if (rises > 3f) rises = 3f;

                        // ---- cloud: how full the air is at the top of the stirred layer. A deep stirred layer spreads its water and draws dry air in from above.
                        float high = highF[i], high1 = high > 1f ? 1f : high;
                        float act = rises * 1.4f; if (act > 1f) act = 1f;                    // (by day the base is where air off the warm ground condenses; at night what is left lies by the air's own fullness)
                        float rb = ra + (rs - ra) * act, baseOver = rb < 1f ? scale * (1f - rb) : 0f;
                        float thin = (mixed * perD - 0.2f) * 4f; thin = thin < 0f ? 0f : thin > 1f ? 1f : thin;
                        float top = ra + (0.5f - 0.3f * thin * (1f - high1)) * mixed * perScale * (ra < 1f ? 1f : 0f) + 0.22f * broad * (1f - AirRules.TryShare + AirRules.TryShare * ra * (1f / 0.7f)) + AirRules.TryFills * (held > AirRules.TryFillsFrom ? held - AirRules.TryFillsFrom : 0f) * ra * (1f - AirRules.TryFillsArid * arid) - 0.18f * sink - AirRules.AridDries * arid;
                        float cover = (top - AirRules.CloudFrom) * perFull; cover = cover <= 0f ? 0f : cover >= 1f ? 1f : cover * cover * (3f - 2f * cover);
                        // Heaps want air that rises: without it only air that is nearly full holds cloud.
                        float sheet = (top - AirRules.SheetFrom) * AirRules.SheetBy; sheet = sheet < 0f ? 0f : sheet > 1f ? 1f : sheet;
                        float holdsUp = 0.25f + 0.75f * act; if (sheet > holdsUp) holdsUp = sheet; cover *= holdsUp;
                        // Where the sun stirs it, air sinks between the heaps as much as rises in them. It comes from above and is as dry as the air there: under dry air the sky between heaps opens wide, under moist air less.
                        // So the sun breaks up what lay there in the morning. (By the fullness alone every place within twenty degrees of the equator closed over each noon, but for the deserts. The sheet of broad lift, below, is another thing.)
                        float goesUp = cover; cover *= 1f - AirRules.HeapsOpen * (1f - 0.7f * high1) * Sat(bySun * AirRules.HeapsOpenBy);
                        // Fog: the ground has cooled the air on it until it is full, and there is no wind to stir it.
                        float blow = Root(groundE[i] * groundE[i] + groundN[i] * groundN[i]);
                        float still = Sat((AirRules.FogStill - blow) * AirRules.FogStillBy), lies = rs + AirRules.FogNight * still * water * (1f - cover) * (1f - Sat(heat * 4f));      // (on a still, clear night the air that lies on wet ground cools further than the rest of it)
                        float fog = lies > 0.92f ? Sat((lies - 0.92f) * 12f) * (1f - act) * still * (1f - 0.5f * cover) * (1f - arid) : 0f;      // (with wind it lifts into low cloud; and the air that sinks over a desert leaves none, not even beside water)

                        // ---- what low air is worth, lifted, against the air above it
                        // (At night only the lowest of it cools with the ground: NightKept. The control Lid on heaps is so much warmer or colder air above.)
                        float over1 = (warms < 0f ? warms * (1f - AirRules.NightKept) : warms) - ch;
                        float worth = (t + over1 + (2.5f + AirRules.FrontFeeds * line) * q * richer[i]) - (highWarm[i] + 2.125f * Full(highWarm[i])) - AirRules.AridLid * arid - lidWarms, feeds = AirRules.DryEats + AirRules.DampFeeds * high1, breaks = worth > 0f && feeds > 0f ? worth * feeds * byBreaks / AirRules.BreaksBy : 0f;     // (dry air up there eats what rises through it)
                        breaks = breaks / Root(1f + breaks * breaks * (1f / 2.25f));       // (never over 1.5, and the hottest side of a planet is not all the same)
                        // (A storm goes by the air that went into it, some minutes ago, and not by the air of this moment.)
                        float loaded = Loaded[i]; if (writes) Loaded[i] = loaded += (breaks - loaded) * climbs1; breaks = loaded;

                        // ---- rain
                        float showery = 1f - 0.7f * Sat(breaks * (stirs + pushes) * 1.2f);      // (where the ground heats air that will rise by itself, lift breaks up into showers)
                        float moist = Sat((top - 0.72f) * 4f) * Sat((high - 0.35f) * 2.5f);
                        float layered = Sat(2.2f * (broad - 0.12f)) * Sat((top - 0.7f) * 4f) * showery; if (layered > cover) cover = layered; if (layered > goesUp) goesUp = layered;
                        float virga = (1f - 0.75f * Sat((baseOver / tall - 800f) * (1f / 1200f))) * (1f - 0.8f * arid);      // (what falls through deep or desert air dries up on the way)
                        float steady = Sat(AirRules.SteadyBy * (broad - 0.5f * (held > lifted ? held - lifted : 0f) - AirRules.SteadyFrom)) * moist * virga * showery;
                        // The share of the ground that has a shower on it, as the cells' own rule gives it: see CellShare.
                        // (How dry the air round the cloud is, as the conditions tell it: in moist air heaps grow higher and rain from lower down.)
                        float dry = DryOf(rs > 1f ? 1f : rs, high, cover, fog, arid, Ease(0.04f, 0.3f, fog));
                        // (What a front raises the lid by goes with the Thunderstorms control too: at 0 nothing breaks through there either.)
                        float lidOver = mixed * AirRules.LidOver; lidOver = baseOver + ((lidOver > baseOver + 0.04f * D ? lidOver - baseOver : 0.04f * D) * Deeper(dry, arid) + D * AirRules.FrontRaises * raisesBy * line * q * richer[i]) * perLid;
                        float thick = (lidOver - baseOver) * perD, showers = 0f, pours = 0f, thunder = 0f, deep = 0f; if (thick > 0.8f) thick = 0.8f;
                        if (rises > 0.35f && cover > 0.02f && breaks + thick > 0.12f)
                        {
                            // (A heap rains from lower down in moist air than in dry: CellRule.RainsFrom, by the same dryness the conditions tell. Its rain is seen once it stands Seen over that, and pours once it stands Grown over it.)
                            float u = breaks > 0.05f ? breaks : 0.05f, strong = 1f / (1.05f * rises), rainsFrom = CellRule.RainsFrom(dry), rains = rainsFrom + Grown;
                            // (How much of a shower's cloud stands over the lid: only that part warms the air above. A heap that rains under a high lid gives its warmth to the air under it.)
                            deep = thick < rains ? 1f - thick / rains : 0f;
                            showers = CellShare(0.42f * cover * virga, rainsFrom + Seen, thick, u, strong);
                            pours = CellShare(0.42f * cover * virga, rains, thick, u, strong);
                            thunder = CellShare(0.11f * cover * virga, Thunders(thick), thick, u, strong) * CellRule.GoesOn(breaks);     // (no lightning where nothing goes on rising by itself: the cells' own rule)
                        }
                        float drizzle = cover * Sat((top - AirRules.DrizzleFrom) * 6f) * (1f - steady) * Sat((mixed - 0.6f * baseOver) * perD * 16f) * (1f - Sat(pours * 6f)) * Sat((cover - AirRules.DrizzleClosed) * 8f);      // (from a closed sheet, and not where the sun has broken it up)

                        // (Fine rain out of a raised sheet that is lifted too little for steady rain.)
                        float fine = AirRules.TryFine * cover * Sat((layered - 0.3f) * 2.5f) * Sat((top - 0.75f) * 6f) * virga * (1f - steady) * (1f - Sat(pours * 6f)) * Sat((cover - AirRules.DrizzleClosed) * 8f); if (fine > drizzle) drizzle = fine;

                        // ---- the sun through the cloud, for the next step
                        float highCover = (high - AirRules.TryHighFrom) / (AirRules.TryHighFull - AirRules.TryHighFrom); highCover = highCover <= 0f ? 0f : highCover >= 1f ? 1f : 1f - Root(1f - highCover);      // (the usual rule for cloud in air that is not equally full everywhere)
                        highCover *= By.High; if (highCover > 1f) highCover = 1f;

                        // What air blown up a slope can no longer hold falls there; where that is much, it is told as steady rain too.
                        float slopeRain = AirRules.TrySlopeRain * Math.Max(cloudE[i] * riseE[i] + cloudN[i] * riseN[i], 0f) * Crossing / 4000f * Sat((top - 0.8f) * 5f), slopes = Sat((slopeRain - AirRules.TrySlopeShown) * (1f / 1.1f)) - steady;
                        if (slopes > 0f) { slopeRain -= 1.1f * slopes; steady += slopes; } else slopes = 0f;
                        outSlopes[i] = slopes;
                        outTs[i] = ts; outCover[i] = cover; outFog[i] = fog; outLift[i] = broad; outRises[i] = writes ? LoadedRise[i] += (rises - LoadedRise[i]) * climbs2 : LoadedRise[i]; outBreaks[i] = breaks; outSteady[i] = steady; outDrizzle[i] = drizzle; outShowers[i] = showers; outThunder[i] = thunder;
                        outFull[i] = top; outBase[i] = baseOver; outHigh[i] = highCover; outUnder[i] = under; outLayer[i] = layered; outSinks[i] = sink;
                        if (!moves) continue;

                        float over = cover > fog ? cover : fog;
                        shadeA[i] = 1f - 0.72f * (1f - (1f - over * (0.75f + 0.25f * broad)) * (1f - 0.35f * highCover));

                        // ---- what that does to the air
                        // (A storm's own rain and cold are the storm's to bring, where it stands: StormsTook. Here is what the heaps bring that rain under their lid, half as hard.)
                        float under1 = pours * (1f - deep), falls = (1.1f * steady + 1.6f * under1 + 0.12f * drizzle + slopeRain) * By.Rain;
                        // Heaps carry water up out of the low air; broad lift carries it up too, but what flows in below is as wet as what left.
                        // (Heaps with clear sky between them carry as much as if they stood close: what sinks between them is dry.)
                        float heaps = ra * 0.5f * rises * goesUp * (0.3f + breaks) * per, upward = heaps + ra * 4f * broad * broad * per;
                        CLift[ci] += upward * 0.0625f; CRain[ci] += (steady + 1.5f * under1) * 0.0625f;
                        float lost = (q * (falls + (top > 1f ? 1.5f * (top - 1f) : 0f)) + q * (1f - 0.7f * high1) * AirRules.Dries * (0.25f + intoAir + 0.8f * sink + (colder[i] > AirRules.HighLandFrom ? AirRules.HighLandDries * (colder[i] - AirRules.HighLandFrom) : 0f))) * per + heaps * full * 0.5f;
                        float can = full * holds, give = water * (0.4f + 0.1f * blow) * (AirRules.GivesDark + AirRules.GivesSun * heat) * gives * source; if (give > 1f) give = 1f;
                        float dq = (can > q ? (can - q) * give : 0f) - (q > full ? (q - full) * dews : 0f) - lost; if (q + dq < 0.05f) dq = 0.05f - q;
                        if (Spent != null && moves)
                        {
                            float stirred = q * (1f - 0.7f * high1) * AirRules.Dries * per;
                            Spend(1, i, can > q ? (can - q) * give : 0f); Spend(2, i, q > full ? -(q - full) * dews : 0f); Spend(3, i, -q * 1.1f * steady * By.Rain * per); Spend(4, i, -q * 1.6f * under1 * By.Rain * per); Spend(5, i, -q * 0.12f * drizzle * By.Rain * per);
                            Spend(6, i, top > 1f ? -q * 1.5f * (top - 1f) * per : 0f); Spend(7, i, -stirred * 0.25f); Spend(8, i, -stirred * intoAir); Spend(9, i, -stirred * 0.8f * sink); Spend(10, i, colder[i] > AirRules.HighLandFrom ? -stirred * AirRules.HighLandDries * (colder[i] - AirRules.HighLandFrom) : 0f); Spend(11, i, -heaps * full * 0.5f);
                            _heapsUp[ci] += heaps * 0.0625f;
                        }
                        float dt2 = (climate - t) * takes * (0.6f + 0.6f * heats);
                        float wet3 = under1 * 3f; if (wet3 > 1f) wet3 = 1f;
                        float dch = (wet3 * By.Rain * 9f * (0.35f + 0.65f * (1f - (rs > 1f ? 1f : rs))) - ch) * chillGone; if (ch + dch < 0f) dch = -ch;

                        if (AirBooks.On)
                        {
                            float[] b = AirBooks.Row; float pc = 1f / per, ent = q * (1f - 0.7f * high1) * AirRules.Dries;
                            b[0] = (can > q ? (can - q) * give : 0f) * pc; b[1] = (q > full ? (q - full) * dews : 0f) * pc; b[2] = q * 1.1f * steady * By.Rain; b[3] = q * 1.6f * under1 * By.Rain; b[4] = q * 0.12f * drizzle * By.Rain; b[1] += q * slopeRain * By.Rain;
                            b[5] = q * (top > 1f ? 1.5f * (top - 1f) : 0f); b[6] = ent * 0.25f; b[7] = ent * intoAir; b[8] = ent * 0.8f * sink; b[9] = ent * (colder[i] > AirRules.HighLandFrom ? AirRules.HighLandDries * (colder[i] - AirRules.HighLandFrom) : 0f);
                            b[10] = heaps * full * 0.5f * pc; b[11] = (q - AirBooks.Before[i] * thins) * pc;
                            b[12] = q; b[13] = full; b[14] = rs; b[15] = ra; b[16] = top; b[17] = (0.5f - 0.3f * thin * (1f - high1)) * mixed * perScale * (ra < 1f ? 1f : 0f); b[18] = 0.22f * broad; b[19] = 0.18f * sink; b[20] = AirRules.AridDries * arid;
                            b[21] = cover; b[22] = layered; b[23] = highCover; b[24] = high; b[25] = steady; b[26] = drizzle; b[27] = pours; b[28] = showers; b[29] = broad; b[30] = sink; b[31] = conv; b[32] = front; b[33] = climbs; b[34] = rises; b[35] = act; b[36] = mixed;
                            b[37] = t; b[38] = climate; b[39] = under; b[40] = blow; b[41] = heat; b[42] = fog; b[43] = heaps * pc; b[44] = (upward - heaps) * pc; b[45] = worth; b[46] = breaks; b[47] = highWarm[i]; b[48] = soilA[i];
                            b[49] = groundN[i] * (sinY > 0f ? 1f : -1f); b[50] = cloudE[i]; b[51] = cloudN[i] * (sinY > 0f ? 1f : -1f); b[52] = CAlongE[ci]; b[53] = CAlongN[ci] * (sinY > 0f ? 1f : -1f); b[54] = can;
                            float hourNow = (float)Math.Atan2(cosLon[x] * sun.Z - sinLon[x] * sun.X, cosLon[x] * sun.X + sinLon[x] * sun.Z);     // (the sun this far to the east)
                            AirBooks.Put(i, (int)Math.Floor((12.0 - hourNow * 12.0 / Math.PI + 48.5) % 24.0) % 24);
                        }
                        if (Tally != null)
                        {
                            float upperWorth = highWarm[i] + 2.125f * Full(highWarm[i]), moistK = (2.5f + AirRules.FrontFeeds * line) * q * richer[i];
                            say[0] = Cos[y]; say[1] = t; say[2] = ts; say[3] = q; say[4] = rs; say[5] = ra; say[6] = highWarm[i]; say[7] = high; say[8] = ch; say[9] = heat; say[10] = mixed * perD; say[11] = rises; say[12] = cover; say[13] = worth; say[14] = worth > 0f ? 1f : 0f; say[15] = breaks;
                            say[16] = CellRule.GoesOn(breaks); say[17] = breaks > 0.3f ? 1f : 0f; say[18] = thick; say[19] = pours; say[20] = thunder; say[21] = feeds; say[22] = line; say[23] = arid; say[24] = dt2 / per; say[25] = dch / per;
                            say[26] = (can > q ? (can - q) * give : 0f) / per; say[27] = q * falls; say[28] = heaps * full * 0.5f / per; say[29] = lost / per - q * falls - heaps * full * 0.5f / per; say[30] = t + over1 + moistK; say[31] = over1; say[32] = moistK; say[33] = upperWorth + AirRules.AridLid * arid + lidWarms;
                            say[34] = breaks > 0.3f && rises > 0.8f ? 1f : 0f; say[35] = steady; say[36] = highWarm[i] - (t + over1);
                            float hours = (float)Math.Atan2(-(cosLon[x] * sun.Z - sinLon[x] * sun.X), cosLon[x] * sun.X + sinLon[x] * sun.Z) * (12f / (float)Math.PI);
                            Tally.Put(i, (int)Math.Floor((12f + hours + 24.5f) % 24f) % 24, say);
                        }

                        q += dq; t += dt2; ch += dch; q /= thins; dq /= thins;
                        if (keep) { warmKept[i] = t; dampKept[i] = q; chillKept[i] = ch; warmSince[i] = 0f; dampSince[i] = 0f; chillSince[i] = 0f; }
                        else { warmSince[i] += dt2; dampSince[i] += dq; chillSince[i] += dch; }
                        warmA[i] = t; dampA[i] = q; chillA[i] = ch;
                        float soil = soilA[i]; soil += (Sat(falls) * 3f - soil * (0.25f + 0.8f * heat)) * per; soilA[i] = soil > 1f ? 1f : soil < 0f ? 0f : soil;
                    }
                }
        }

        private static float Root(float v) { return (float)Math.Sqrt(v); }

        // How much higher than where its rain begins (CellRule.RainsFrom) a cell has to be able to get, as a share of the weather depth, for the model to count it where its showers pour: one that only
        // just gets there rains little and late in its life. What the air loses to showers, and the cold they leave, go by that share. (It was 0.42 for all air: 0.26 and this.)
        private const float Grown = 0.16f;

        // And for its rain to be seen at the ground at all (a twentieth of the heaviest, over a fair part of the cell): that gives the model's share of showers, the share of the ground the
        // cells' own rain falls on (tools\falls-check.ps1, the map). Counted by Grown the model had half the cells' share.
        private const float Seen = 0.05f;

        // How high a cell must be able to get to thunder: 0.62 of the depth, and well through its lid, as the cells' own rule has it (CellRule.Shape, Charge). (By the height alone every heap under a lid as thick as that was counted.)
        private static float Thunders(float thick) { float through = 1.1f * thick + 0.08f; return through > 0.62f ? through : 0.62f; }

        // The share of the ground under cells that get so high (a share of the weather depth), of `most` where every cell would: the lid stands thick over the base, the air is u unstable and rises
        // so strongly (strong: 1 over it). Through the lid a cell gets on by what is left of its strength. The same sums for showers and for thunder, here and in AirModel.Wide.cs.
        private static float CellShare(float most, float height, float thick, float u, float strong)
        {
            const float room = 0.86f;
            if (height >= room) return 0f;
            float need = thick >= height ? height / thick : 1f - Log((room - height) / (room - thick)) / (1.6f * u), k = need * strong;
            return k < 4f ? most / (1f + k * k * k * (1f + 0.2f * (k - 1f))) : 0f;
        }

        // The steepest that the slope of a cell, ground evened over a kilometre or so, is taken to be when the sun falls on it: 0.7, some 35 degrees, as steep as a hillside stays covered.
        private const float Steepest = 0.7f;
        private static float Log(float v) { return (float)Math.Log(v); }

        // The air higher up: filled by what rises into it, emptied by rain, by sinking and by its own slow drying.
        private void HighAir()
        {
            // (What it dries towards goes by how full the planet's low air is on the mean: a dry planet, or thin air, has no water up there out of nothing.)
            float per = Dt / Crossing, rest = AirRules.TryHighRest;
            {
                double has = 0, could = 0;
                for (int i = 0; i < CN; i++) { has += CCos[i / CW] * CDamp[i]; could += CCos[i / CW] * Full(CWarm[i]); }
                rest *= Math.Min((float)(has / could) / AirRules.TryRestBy, 1f);
            }
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW;
                    float s = 0f; int j = x * 4 + y * 4 * W;
                    for (int r = 0; r < 4; r++, j += W) s += Conv[j] + Conv[j + 1] + Conv[j + 2] + Conv[j + 3];
                    float h = HighDamp[i], sinking = Math.Max(-s * 0.0625f, 0f) + AirRules.TryGlideDries * Math.Max(-_glideC[i], 0f);
                    if (Spent != null)
                    {
                        SpentHigh[1][i] += _heapsUp[i] * 4f * (1.15f - h); SpentHigh[2][i] += (CLift[i] - _heapsUp[i]) * 4f * (1.15f - h); SpentHigh[3][i] -= (h - rest) * per * AirRules.HighDries;
                        SpentHigh[4][i] -= 1.2f * CRain[i] * Math.Max(h - 0.3f, 0f) * per; SpentHigh[5][i] -= sinking / (1f + sinking) * (h - 0.1f) * per * 0.8f;
                    }
                    h += CLift[i] * AirRules.TryHighLift * (AirRules.TryHighTo - h) - (h - rest) * per * AirRules.HighDries - AirRules.TryHighRain * CRain[i] * Math.Max(h - 0.3f, 0f) * per - sinking / (1f + sinking) * (h - 0.1f) * per * AirRules.TryHighSink;
                    if (AirBooks.On)
                    {
                        float was = HighDamp[i], up = y < CH / 2 ? 1f : -1f; double[][] b = AirBooks.High;
                        b[0][i] += (was - AirBooks.HighBefore[i]) / per; b[1][i] += CLift[i] * AirRules.TryHighLift * (AirRules.TryHighTo - was) / per; b[2][i] += (was - rest) * AirRules.HighDries; b[3][i] += AirRules.TryHighRain * CRain[i] * Math.Max(was - 0.3f, 0f); b[4][i] += sinking / (1f + sinking) * (was - 0.1f) * AirRules.TryHighSink;
                        b[5][i] += was; b[6][i] += CAlongE[i]; b[7][i] += CAlongN[i] * up; b[8][i] += CSteerE[i]; b[9][i] += CSteerN[i] * up; b[12][i] += s * 0.0625f; b[13][i] += CAlongN[i] * CAlongN[i]; b[14][i] += was * was; b[15][i] += was * CAlongN[i] * up;
                    }

                    // (Where low air runs together it has to go up, and takes its water along: the other half of the sinking above. Broad lift, CLift, holds the strong and narrow of it, by its square, and next to nothing of the
                    // slow wide rising where the trade winds meet.)
                    if (AirRules.TryRuns > 0f && s > 0f)
                    {
                        float rising = s * 0.0625f, wet = Math.Min(1.6f * CDamp[i] / Full(CWarm[i]), AirRules.TryHighTo);
                        if (wet > h) h += rising / (1f + rising) * (wet - h) * per * AirRules.TryRuns;
                    }

                    HighDamp[i] = MathHelper.Clamp(h, 0f, 1.2f);
                    // Air that sinks is pressed together and warms: a lid over the belts of high pressure. Air that is lifted cools.
                    float lifting = Math.Max(s * 0.0625f, 0f) + AirRules.TryGlideDries * Math.Max(_glideC[i], 0f);
                    if (Tally != null) { int b = Tallied.Belt(CLat[y]); Tally.CSum[b, 3] += CCos[y] * AirRules.HighSinks * sinking / (1.5f + sinking) / 1.5f; Tally.CSum[b, 4] -= CCos[y] * AirRules.HighLifts * lifting / (3f + lifting) / 1.5f; }
                    HighWarm[i] += (AirRules.HighSinks * sinking / (1.5f + sinking) - AirRules.HighLifts * lifting / (3f + lifting)) * per / 1.5f;
                }
        }
    }
}
