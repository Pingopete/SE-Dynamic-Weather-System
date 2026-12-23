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
                if (AirRules.TryDampLow > 0f) DampLow(back, cy);
                Carry.Cubic(WarmKept, Warm, _fromX, _fromY, cy * 4, cy * 4 + 4);
                if (AirRules.TryDampLow <= 0f) Carry.Cubic(DampKept, Damp, _fromX, _fromY, cy * 4, cy * 4 + 4);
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
            if (AirRules.TryEven > 0f)
            {
                Array.Copy(HighWarm, _highA, CN); Smooth(_highA, CW, CH, CCos, AirRules.TryEvenBy, 2);
                float part = 1f - (float)Math.Exp(-AirRules.TryEven * Dt / Crossing);
                for (int i = 0; i < CN; i++) { float turned = _fC[i] * R / AirRules.TryWave; HighWarm[i] += (_highA[i] - HighWarm[i]) * part / (1f + turned * turned); }
            }
            Spread(HighDamp, HighDampF); Spread(HighWarm, HighWarmF); Spread(SunLag, SunLagF); Mark(7);

            if (AirRules.TryCarried > 0f && Steps % 5 == 0) { Along(Loaded); Along(LoadedRise); }
            if (AirRules.TryHeld > 0f && Steps % 5 == 2) Along(Raised);
            bool keep = SinceKept >= Hold;
            Array.Clear(CShow, 0, CN); Array.Clear(CLift, 0, CN); Array.Clear(CRain, 0, CN); Array.Clear(CHeat, 0, CN);
            Bands(cy => GroundBand(cy, sun, keep, Dt)); Mark(8);
            if (keep) SinceKept = 0;
            HighAir();
            Mean(Damp, CDamp);
            LiveLows(); Mark(9);
        }

        public readonly float[] Loaded = new float[N];      // (trial TryClimb: how unstable the air was that is now on its way up)
        public readonly float[] LoadedRise = new float[N], Gust = new float[N];      // (trials TryRise, TryGust)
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
        public double FellAll, ShownAll; public long WetAsked, WetCapped;     // (g/kg x m2 of the low air that storms rained; the area x crossings that their warming was reckoned for)
        public double Took; public long Taken;              // (trial: ms that the storms' own work took, and how often)

        /// <summary>Trial TryStorms: what the storms that stand do to the air, where they stand: rain and cold dry air that comes down under them, and the warmth they bring up.</summary>
        internal void StormsTook(CellSet set)
        {
            float per = Dt / Crossing, near = 1f - (float)Math.Exp(-Dt / 300.0), dries = 1f - (float)Math.Exp(-Dt / 900.0), unit = CStep * CStep * R * R;
            if (AirRules.TryGustEdge > 0f)
            {
                float kn = 1000f / (2f * Step * R * AirRules.TryGustEdge);
                for (int y = 0; y < H; y++)
                {
                    float ke = kn / Math.Max(Cos[y], 0.05f); int row = y * W, up = Math.Max(y - 1, 0) * W, down = Math.Min(y + 1, H - 1) * W;
                    for (int x = 0; x < W; x++)
                    {
                        float a = (Chill[((x + 1) & (W - 1)) + row] - Chill[((x - 1) & (W - 1)) + row]) * ke, b = (Chill[x + up] - Chill[x + down]) * kn;
                        Gust[x + row] = Math.Min((float)Math.Sqrt(a * a + b * b), 1f);
                    }
                }
            }
            else if (AirRules.TryGust > 0f) { float left = (float)Math.Exp(-Dt / AirRules.TryGustLasts); for (int i = 0; i < N; i++) Gust[i] *= left; }
            float fell = 0f;
            for (int n = 0; n < set.Count[2]; n++)
            {
                ref Cell cell = ref set.Cells[2][n];
                if (cell.Pool < 0.02f && cell.Rain < 0.05f || cell.Height < 0.3f * Depth) continue;
                float reach = Math.Max((AirRules.TryGust > 0f ? 1.4f : 1f) * cell.PoolRadius, cell.Radius) / R, lat = (float)Math.Asin(MathHelper.Clamp(cell.Way.Y, -1f, 1f));
                Place(cell.Way, W, H, out float px, out float py);
                Vector3 east = Conditions.East(cell.Way), north = Vector3.Cross(east, cell.Way); if (north.Y < 0f) north = -north;
                float turn1 = (cell.Draw & 1023u) * 0.0061359f, turn2 = ((cell.Draw >> 10) & 1023u) * 0.0061359f; int here = SatHere(px, py);
                float bE = GroundE[here], bN = GroundN[here], blow = (float)Math.Sqrt(bE * bE + bN * bN) + 0.1f, long1 = 0.3f * blow / (blow + 5f); bE /= blow; bN /= blow;
                if (AirRules.TryLobes > 0f) reach *= 1.35f;
                float throws = 1f;
                if (AirRules.TryGustTurn > 0f)
                {
                    // (Where the wind is much the same all the way up, the cold air runs away under what it throws up, and few new towers come of it; where it changes much with height the two keep together, and storms stand in lines.)
                    Place(cell.Way, CW, CH, out float qx, out float qy); int at = ((int)Math.Round(qx) & (CW - 1)) + MathHelper.Clamp((int)Math.Round(qy), 0, CH - 1) * CW;
                    float sE = CAlongE[at] - bE * blow, sN = CAlongN[at] - bN * blow; throws = 1f - AirRules.TryGustTurn * (1f - Ease(4f, 16f, (float)Math.Sqrt(sE * sE + sN * sN)));
                }
                int far = (int)(reach / Step) + 1, wide = Math.Min((int)(reach / (Step * Math.Max((float)Math.Cos(lat), 0.05f))) + 1, W / 2 - 1), mx = (int)Math.Round(px), my = (int)Math.Round(py);
                for (int y = Math.Max(my - far, 0); y <= Math.Min(my + far, H - 1); y++)
                    for (int dx = -wide; dx <= wide; dx++)
                    {
                        int x = (mx + dx) & (W - 1), i = x + y * W;
                        float off = (Globe.Way(x, y) - cell.Way).Length() * R;
                        float along = off / Math.Max(cell.PoolRadius, 1f);
                        if (AirRules.TryLobes > 0f && off > 1f)
                        {
                            Vector3 to = (Globe.Way(x, y) - cell.Way) * (R / off); float e = Vector3.Dot(to, east), nn = Vector3.Dot(to, north), a = (float)Math.Atan2(nn, e);
                            along /= Math.Max(1f + long1 * (e * bE + nn * bN) + 0.16f * (float)Math.Sin(2f * a + turn1) + 0.12f * (float)Math.Sin(3f * a + turn2) + 0.07f * (float)Math.Sin(5f * a + turn1 + turn2), 0.4f);
                        }
                        float pool = cell.Pool * (1f - Ease(AirRules.TryLobes > 0f ? 0.15f : 0.6f, 1f, along)), core = cell.Rain * (1f - Ease(0.6f, 1.1f, off / Math.Max(cell.Radius, 1f)));
                        if (AirRules.TryGust > 0f && AirRules.TryGustEdge <= 0f) { float o = along, g = throws * cell.Pool * Ease(0.8f, 1f, o) * (1f - Ease(1.1f, 1.4f, o)); if (g > Gust[i]) Gust[i] = g; }
                        if (pool <= 0f && core <= 0f) continue;
                        float q = Damp[i], ch = Chill[i], rs = Math.Min(q / Full(Ts[i]), 1f);
                        float dch = Math.Max(AirRules.TryPool * (0.35f + 0.65f * (1f - rs)) * 1.6f * pool - ch, 0f) * near, dq = -q * Math.Min(3.2f * core * per + AirRules.TryDries * pool * dries, 0.5f);
                        if (AirRules.TryChokes > 0f) { float gone = Math.Min(AirRules.TryChokes * dries * pool, 1f); Loaded[i] -= Loaded[i] * gone; LoadedRise[i] -= LoadedRise[i] * gone; }      // (the cold air under it cuts off what was on its way up)
                        fell += q * Math.Min(3.2f * core * per, 0.5f) * Cos[y] * Step * Step * R * R; WetAsked++; if (3.2f * core * per + AirRules.TryDries * pool * dries >= 0.5f) WetCapped++;
                        Damp[i] = q + dq; DampSince[i] += dq; Chill[i] = ch + dch; ChillSince[i] += dch;
                        Soil[i] = Math.Min(Soil[i] + 3f * Sat(3.2f * core) * per, 1f);
                    }
                Place(cell.Way, CW, CH, out px, out py);
                int ci = ((int)Math.Round(px) & (CW - 1)) + MathHelper.Clamp((int)Math.Round(py), 0, CH - 1) * CW;
                if (AirRules.TryBooks > 0f)
                {
                    // (2.5 K for each g/kg that falls, laid into the three times as heavy air above; in HighWarms' units, which are taken off again where it is added.)
                    CShow[ci] += AirRules.TryBooks * fell * 2.5f / 3f / per / AirRules.HighWarms / (unit * Math.Max(CCos[ci / CW], 0.05f)); fell = 0f;
                    continue;
                }
                FellAll += fell; fell = 0f; ShownAll += Math.Min(3.1416f * cell.Radius * cell.Radius * cell.Rain * CellRule.GoesOn(Breaks[here]) / (unit * Math.Max(CCos[ci / CW], 0.05f)), 3f) * per * unit * Math.Max(CCos[ci / CW], 0.05f);
                CShow[ci] += Math.Min(3.1416f * cell.Radius * cell.Radius * cell.Rain * CellRule.GoesOn(Breaks[here]) / (unit * Math.Max(CCos[ci / CW], 0.05f)), 3f);
            }
        }

        /// <summary>After a load, and for nothing else: what the last step found, worked out again from the saved state without moving it on.</summary>
        public void FindOut()
        {
            Pressure(); Push(); Winds(); Meetings(); GlideUp();
            Spread(HighDamp, HighDampF); Spread(HighWarm, HighWarmF); Spread(SunLag, SunLagF);
            var show = (float[])CShow.Clone(); var heat = (float[])CHeat.Clone();
            Vector3 sun = Sun.At(Clock);
            Bands(cy => GroundBand(cy, sun, false, 0f));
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
            int every = (int)AirRules.TryEvery;
            if (every > 1 && Steps % every != 0) return;
            float per = Dt * every / R, go = AirRules.TryHighGo, back = AirRules.TryBack;
            bool returns = back != 0f, round = AirRules.TryAloft > 0f; if (returns) Returns(); if (round) LowsAloft();
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW; Vector3 n = CWay(x, y);
                    float ue = CAlongE[i] * go, un = CAlongN[i] * go;
                    if (returns) { ue += _backE[i] * back; un += _backN[i] * back; }
                    if (round) { ue += _lowE[i] * AirRules.TryAloft; un += _lowN[i] * AirRules.TryAloft; }
                    Vector3 e = new Vector3(-CSinLon[x], 0f, CCosLon[x]), u = new Vector3(-CSin[y] * CCosLon[x], CCos[y], -CSin[y] * CSinLon[x]);
                    Vector3 was = Vector3.Normalize(n - (e * ue + u * un) * per);
                    Place(was, CW, CH, out float px, out float py);
                    if (AirRules.TryKeen > 0f) { _highA[i] = Keen(HighDamp, px, py); _highB[i] = Keen(HighWarm, px, py); }
                    else { _highA[i] = At(HighDamp, CW, CH, px, py); _highB[i] = At(HighWarm, CW, CH, px, py); }
                    if (returns && AirRules.TryBackWarm < 1f || round)
                    {
                        was = Vector3.Normalize(n - (e * (CAlongE[i] * go + _backE[i] * back * AirRules.TryBackWarm + _lowE[i] * AirRules.TryAloft * AirRules.TryAloftWarm) + u * (CAlongN[i] * go + _backN[i] * back * AirRules.TryBackWarm + _lowN[i] * AirRules.TryAloft * AirRules.TryAloftWarm)) * per);
                        Place(was, CW, CH, out px, out py);
                        _highB[i] = AirRules.TryKeen > 0f ? Keen(HighWarm, px, py) : At(HighWarm, CW, CH, px, py);
                    }
                    if (AirRules.TryFreeze > 0f) _highA[i] *= (float)Math.Exp(AirRules.WetSteep * AirRules.TryFreeze * (_highB[i] - HighWarm[i]));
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
            float lows = AirRules.TryBackLows;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = x + y * W, ci = (y >> 2) * CW + (x >> 2);
                    float le = 0.35f * GroundE[i] + 0.65f * CloudE[i], ln = 0.35f * GroundN[i] + 0.65f * CloudN[i], ae = CarryE[i] - le, an = CarryN[i] - ln;
                    if (lows > 0f)
                    {
                        float fe = ForceE[i], fn = ForceN[i], f2 = fe * fe + fn * fn;
                        if (f2 > 1e-12f) { float k = -lows * Math.Max(CarryE[i] * fe + CarryN[i] * fn, 0f) / f2; ae += fe * k; an += fn * k; }
                    }
                    _backE[ci] += ae * 0.0625f; _backN[ci] += an * 0.0625f;
                }
            if (AirBooks.On) for (int y = 0; y < CH; y++) for (int x = 0; x < CW; x++) { int i = x + y * CW; AirBooks.High[10][i] += _backE[i]; AirBooks.High[11][i] += _backN[i] * (y < CH / 2 ? 1f : -1f); }
        }

        // The sun of the hour as the air mass and the pressure feel it, and the warmth of the air above.
        private void SunOnAir(Vector3 sun)
        {
            float lag = Sun.Day > 0 ? 1f - (float)Math.Exp(-Dt / (0.05 * Sun.Day)) : 1f, tide = 1f - (float)Math.Exp(-Dt / Math.Min(0.4f * Crossing, 4000f));
            float take = Dt / (1.5f * Crossing);
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW;
                    float now = (float)Math.PI * Math.Max(CCos[y] * (CCosLon[x] * sun.X + CSinLon[x] * sun.Z) + CSin[y] * sun.Y, 0f);
                    SunLag[i] += (now - SunLag[i]) * lag;
                    Tide[i] += (AirRules.Swing * (CHeat[i] - 0.18f) * 0.6f - Tide[i]) * tide;
                    if (Tally != null) { int b = Tallied.Belt(CLat[y]); Tally.CSum[b, 0] += CCos[y]; Tally.CSum[b, 1] += CCos[y] * (CSmooth[i] - AirRules.HighCools - AirRules.HighCoolsWarm * Sat((CSmooth[i] + 5f) / 35f) - HighWarm[i]) / 1.5f; Tally.CSum[b, 2] += CCos[y] * AirRules.HighWarms * CShow[i]; Tally.CSum[b, 5] += CCos[y] * HighWarm[i]; Tally.CSum[b, 6] += CCos[y] * CSmooth[i]; }
                    if (AirRules.TryCools > 0f)
                    {
                        // The sky takes its warmth from the air above everywhere alike. Only the lows of the middle latitudes tie it to the ground under it; and dry air that is much warmer than it mixes up into it.
                        float turned = _fC[i] * R / AirRules.TryWave, ties = Math.Max(turned * turned / (1f + turned * turned), 0f), asks = CSmooth[i] - AirRules.HighCools - AirRules.HighCoolsWarm * Sat((CSmooth[i] + 5f) / 35f);
                        ties = AirRules.TryHolds + (1f - AirRules.TryHolds) * ties;
                        HighWarm[i] += (asks - HighWarm[i]) * take * ties - AirRules.TryCools * (1f - ties) * Dt / Crossing + (AirRules.HighWarms * CShow[i] + AirRules.TrySteadyWarms * CRain[i]) * Dt / Crossing + Math.Max(CSmooth[i] - 14f - HighWarm[i], 0f) * take * 3f;
                    }
                    else
                    HighWarm[i] += (CLevel[i] - AirRules.HighCools - AirRules.HighCoolsWarm * Sat((CLevel[i] + 5f) / 35f) - HighWarm[i]) * take + (AirRules.HighWarms * CShow[i] + AirRules.TrySteadyWarms * CRain[i]) * Dt / Crossing;
                }
        }

        /// <summary>What sun, ground and air do to each other at every place of four rows: the heating of the ground, how high the air is stirred, cloud, rising air, rain, and what that does back. With dt = 0 it only looks.</summary>
        private void GroundBand(int cy, Vector3 sun, bool keep, float dt)
        {
            if (Wide && Tally == null && !AirRules.Trying) { GroundWide(cy, sun, keep, dt); return; }        // (the same sums, eight at a time: AirModel.Wide.cs. So are the other two of these.)
            bool moves = dt > 0f, dayLong = Sun.Day > 0;
            float D = Depth, tall = D / 5700f, scale = AirRules.Scale * tall, perScale = 1f / scale, perD = 1f / D, heatBy = By.Heat, day = DayShare * AirRules.HourWarms * heatBy, per = dt / Crossing;
            float grow = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.07 * Sun.Day : 1200.0)) : 0f, sinks = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.06 * Sun.Day : 1200.0)) : 0f;
            float takes = per / AirRules.AirTakes, gives = per / AirRules.GivesOff, chillGone = dt / (2400f * (float)Math.Sqrt(tall)), dews = Math.Min(per * 16f, 0.5f), holds = Holds, swing = AirRules.Swing * heatBy, perFull = 1f / (AirRules.CloudFull - AirRules.CloudFrom);
            float perLid = By.LidHigh, lidWarms = By.LidWarms, keeps = AirRules.StormsKeep * Math.Min(By.Rising, 1f), perComes = 1f / AirRules.ComesBy, raisesBy = Math.Min(By.Instability, 1f), byBreaks = By.StormsWorth, storms = By.Storms;
            float source = AirRules.TrySource > 0f ? By.Moisture * By.Moisture * By.Moisture : 1f;
            const float room = 0.86f;
            float climbs1 = AirRules.TryClimb > 0f ? 1f - (float)Math.Exp(-dt / (AirRules.TryClimb * tall)) : 1f; bool own = AirRules.TryStorms > 0f; float climbs2 = AirRules.TryRise > 0f ? 1f - (float)Math.Exp(-dt / (AirRules.TryRise * tall)) : 1f;
            float heldUp = AirRules.TryHeld > 0f ? 1f - (float)Math.Exp(-dt / (AirRules.TryHeldUp * tall)) : 1f, heldDown = AirRules.TryHeld > 0f ? 1f - (float)Math.Exp(-dt / (AirRules.TryHeld * tall)) : 1f;
            float* say = stackalloc float[Tallied.Terms.Length];
            fixed (float* warmA = Warm, dampA = Damp, chillA = Chill, warmKept = WarmKept, dampKept = DampKept, chillKept = ChillKept, warmSince = WarmSince, dampSince = DampSince, chillSince = ChillSince, heatA = Heat, mixedA = Mixed, shadeA = Shade, soilA = Soil)
            fixed (float* water0 = Land.Water, airWater = AirWater, airHeats = AirHeats, answers = Answers, colder = Colder, richer = Richer, clime = Clime, mass = Mass, crags = Crags, aridA = Arid, riseE = RiseE, riseN = RiseN)
            fixed (float* glides0 = Glides, conv0 = Conv, front0 = Front, comes0 = Comes, cloudE = CloudE, cloudN = CloudN, groundE = GroundE, groundN = GroundN, highF = HighDampF, highWarm = HighWarmF, sunLag = SunLagF, sinLon = SinLon, cosLon = CosLon)
            fixed (float* outTs = Ts, outCover = Cover, outFog = Fog, outLift = Lift, outRises = Rises, outBreaks = Breaks, outSteady = Steady, outDrizzle = Drizzle, outShowers = Showers, outThunder = Thunder, outFull = TopFull, outBase = BaseOver, outHigh = HighCover, outUnder = Under, outLayer = Layer, outSinks = Sinks)
                for (int y = cy * 4; y < cy * 4 + 4; y++)
                {
                    float sx = Cos[y] * sun.X, sz = Cos[y] * sun.Z, sy = Sin[y] * sun.Y, ny = Cos[y] * sun.Y, sinY = Sin[y];
                    for (int x = 0; x < W; x++)
                    {
                        int i = x + y * W, ci = cy * CW + (x >> 2);
                        float thins = AirRules.TryThins > 0f ? Thins[i] : 1f, t = warmA[i], q = dampA[i] * thins, ch = chillA[i], heats = airHeats[i], water = airWater[i];
                        water += (1f - water) * AirRules.TrySoil * soilA[i];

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
                        float over2 = 1f; if (AirRules.TryRound > 0f) { float w2 = cloudE[i] * cloudE[i] + cloudN[i] * cloudN[i]; over2 = w2 / (w2 + AirRules.TryRound * AirRules.TryRound); }     // (what share of it the wind takes over the hills: a weak one goes round them)
                        float slope = (cloudE[i] * riseE[i] + cloudN[i] * riseN[i]) * (1f / 1.5f) * AirRules.TrySlope * over2; slope = slope > 1f ? 1f : slope < -1f ? -1f : slope;
                        float climbs = slope > 0f ? slope : 0f;
                        float glide = glides0[i], lifted = 1f - (1f - 0.8f * lift) * (1f - 0.9f * front) * (glide > 0f ? 1f - AirRules.TryGlide * glide : 1f), held = lifted, calm = AirRules.TryLayerCalm > 0f ? 1f - Sat(AirRules.TryLayerCalm * Loaded[i]) : 1f;      // (Loaded: what the air is worth for rising by itself, as it was a step ago)
                        if (AirRules.TryHeld > 0f && AirRules.TryHeldFronts > 0f) held = lifted = 1f - (1f - lifted) / (1f - 0.8f * lift * AirRules.TryHeldFronts);
                        if (AirRules.TryHeld > 0f) { held = Raised[i]; float to = lifted * calm; if (moves) Raised[i] = held += (to - held) * (to > held ? heldUp : heldDown); if (to > held) held = to; }
                        float broad = AirRules.TryHeld > 0f || AirRules.TryGlide > 0f ? 1f - (1f - (held > lifted ? held : lifted)) * (1f - 0.8f * lift * AirRules.TryHeldFronts) * (1f - AirRules.TryClimbs * climbs) : 1f - (1f - 0.8f * lift) * (1f - 0.9f * front) * (1f - AirRules.TryClimbs * climbs);
                        if (slope < 0f) sink -= 0.5f * slope; sink += AirRules.ColdSinks * cold * (1f - before); if (glide < 0f) sink -= AirRules.TryGlideSinks * glide; if (AirRules.TryHeld > 0f && moves && sink > 0f) Raised[i] -= Raised[i] * Math.Min(sink * heldDown * AirRules.TryHeldSinks, 1f);
                        float arid = aridA[i] * AirRules.TryArid; broad *= 1f - 0.7f * arid; if (sink < 0.8f * arid) sink = 0.8f * arid;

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
                        if (AirRules.TryGust > 0f) rises += AirRules.TryGust * Gust[i];
                        rises *= By.Rising; if (rises > 3f) rises = 3f;

                        // ---- cloud: how full the air is at the top of the stirred layer. A deep stirred layer spreads its water and draws dry air in from above.
                        float high = highF[i], high1 = high > 1f ? 1f : high;
                        float act = rises * 1.4f; if (act > 1f) act = 1f;                    // (by day the base is where air off the warm ground condenses; at night what is left lies by the air's own fullness)
                        float rb = ra + (rs - ra) * act, baseOver = rb < 1f ? scale * (1f - rb) : 0f;
                        float thin = (mixed * perD - 0.2f) * 4f; thin = thin < 0f ? 0f : thin > 1f ? 1f : thin;
                        float top = ra + AirRules.TryHighTells * (high1 - 0.45f) + (0.5f - 0.3f * thin * (1f - high1)) * mixed * perScale * (ra < 1f ? 1f : 0f) + 0.22f * broad + AirRules.TryFills * (held > AirRules.TryFillsFrom ? held - AirRules.TryFillsFrom : 0f) * ra * (1f - AirRules.TryFillsArid * arid) - 0.18f * sink - AirRules.AridDries * arid;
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
                        float capped = 0f;
                        if (AirRules.TryLid > 0f)
                        {
                            // The lid: so many K are wanted to get through it. The stirred air wears it away from below as it deepens; lift thins it; air that sinks makes it firmer.
                            float worn = mixed * perD / AirRules.TryLidWorn, raised = 1f - (1f - Sat(AirRules.TryLidLift * (broad - 0.08f))) * (1f - line) * (1f - Sat(Gust[i]));
                            capped = (AirRules.TryLid * (1f - (worn > 1f ? 1f : worn)) + AirRules.TryLid * AirRules.TryLidSinks * sink) * (1f - raised);
                        }
                        float worth = (t + over1 + (2.5f + AirRules.FrontFeeds * line) * q * richer[i]) - (highWarm[i] + 2.125f * Full(highWarm[i])) - AirRules.AridLid * arid - lidWarms - capped + AirRules.TryLineCools * line, feeds = AirRules.DryEats + AirRules.DampFeeds * high1, breaks = worth > 0f && feeds > 0f ? worth * feeds * byBreaks / AirRules.BreaksBy : 0f;     // (dry air up there eats what rises through it)
                        breaks = breaks / Root(1f + breaks * breaks * (1f / 2.25f));       // (never over 1.5, and the hottest side of a planet is not all the same)
                        if (AirRules.TryClimb > 0f)
                        {
                            float loaded = Loaded[i]; if (moves) Loaded[i] = loaded += (breaks - loaded) * climbs1;
                            breaks = loaded;
                        }
                        // (Where what is through the lid goes on by itself, air goes on rising with no sun to stir it.)
                        float goes = CellRule.GoesOn(breaks) * keeps; if (rises < goes) rises = goes;

                        // ---- rain
                        float showery = 1f - 0.7f * Sat(breaks * (stirs + pushes) * 1.2f);      // (where the ground heats air that will rise by itself, lift breaks up into showers)
                        float moist = Sat((top - 0.72f) * 4f) * Sat((high - 0.35f) * 2.5f);
                        float layered = Sat(2.2f * (broad - 0.12f)) * Sat((top - 0.7f) * 4f) * showery; if (layered > cover) cover = layered; if (layered > goesUp) goesUp = layered;
                        float virga = (1f - 0.75f * Sat((baseOver / tall - 800f) * (1f / 1200f))) * (1f - 0.8f * arid);      // (what falls through deep or desert air dries up on the way)
                        float steady = Sat(AirRules.SteadyBy * ((AirRules.TryHeld > 0f ? broad - 0.5f * (held > lifted ? held - lifted : 0f) : broad) - AirRules.SteadyFrom)) * moist * virga * showery;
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
                            thunder = CellShare(0.11f * cover * virga, Thunders(thick), thick, u, strong) * CellRule.GoesOn(breaks) * storms;     // (no lightning where nothing goes on rising by itself: the cells' own rule)
                        }
                        float drizzle = cover * Sat((top - AirRules.DrizzleFrom) * 6f) * (1f - steady) * Sat((mixed - 0.6f * baseOver) * perD * 16f) * (1f - Sat(pours * 6f)) * Sat((cover - AirRules.DrizzleClosed) * 8f);      // (from a closed sheet, and not where the sun has broken it up)

                        if (AirRules.TryFine > 0f)
                        {
                            float fine = AirRules.TryFine * cover * Sat((layered - 0.3f) * 2.5f) * Sat((top - 0.75f) * 6f) * virga * (1f - steady) * (1f - Sat(pours * 6f)) * Sat((cover - AirRules.DrizzleClosed) * 8f); if (fine > drizzle) drizzle = fine;
                        }

                        // ---- the sun through the cloud, for the next step
                        float highCover = (high - AirRules.TryHighFrom) / (AirRules.TryHighFull - AirRules.TryHighFrom); highCover = highCover <= 0f ? 0f : highCover >= 1f ? 1f : AirRules.TryHighRoot > 0f ? 1f - Root(1f - highCover) : highCover * highCover * (3f - 2f * highCover);
                        highCover *= By.High; if (highCover > 1f) highCover = 1f;

                        float slopeRain = AirRules.TrySlopeRain * over2 * Math.Max(cloudE[i] * riseE[i] + cloudN[i] * riseN[i], 0f) * Crossing / 4000f * Sat((top - 0.8f) * 5f);
                        if (AirRules.TrySlopeShown > 0f) { float all = Sat((slopeRain - AirRules.TrySlopeShown) * (1f / 1.1f)); if (all > steady) { slopeRain -= 1.1f * (all - steady); steady = all; } }
                        outTs[i] = ts; outCover[i] = cover; outFog[i] = fog; outLift[i] = broad; outRises[i] = AirRules.TryRise > 0f ? moves ? LoadedRise[i] += (rises - LoadedRise[i]) * climbs2 : LoadedRise[i] : rises; outBreaks[i] = breaks; outSteady[i] = steady; outDrizzle[i] = drizzle; outShowers[i] = showers; outThunder[i] = thunder;
                        outFull[i] = top; outBase[i] = baseOver; outHigh[i] = highCover; outUnder[i] = under; outLayer[i] = layered; outSinks[i] = sink;
                        if (!moves) continue;

                        float over = cover > fog ? cover : fog;
                        shadeA[i] = 1f - 0.72f * (1f - (1f - over * (0.75f + 0.25f * broad)) * (1f - 0.35f * highCover));

                        // ---- what that does to the air
                        // (What the air loses and how it is cooled go by where the showers pour, not by all the ground where a little of their rain is seen.)
                        float under1 = own ? pours * (1f - deep) : pours, falls = (1.1f * steady + 3.2f * under1 * (own ? 0.5f : 0.5f + 0.5f * deep) + 0.12f * drizzle + slopeRain) * By.Rain * AirRules.TryRainDries;     // (a heap that rains under its lid rains half as hard as a tower)
                        // Heaps carry water up out of the low air; broad lift carries it up too, but what flows in below is as wet as what left.
                        // (Heaps with clear sky between them carry as much as if they stood close: what sinks between them is dry.)
                        float heaps = ra * 0.5f * rises * goesUp * (0.3f + breaks) * per, upward = heaps + ra * 4f * broad * broad * per;
                        CLift[ci] += upward * 0.0625f; CRain[ci] += (steady + 1.5f * under1) * 0.0625f; if (!own) CShow[ci] += pours * deep * 0.0625f;
                        float lost = (q * (falls + (top > 1f ? 1.5f * (top - 1f) : 0f)) + q * (1f - 0.7f * high1) * AirRules.Dries * (0.25f + intoAir + (0.8f + AirRules.TrySinks) * sink + (colder[i] > AirRules.HighLandFrom ? AirRules.HighLandDries * (colder[i] - AirRules.HighLandFrom) : 0f))) * per + heaps * full * AirRules.TryVents;
                        float can = full * holds, give = water * (0.4f + 0.1f * blow) * (AirRules.GivesDark + AirRules.GivesSun * heat) * gives * source; if (give > 1f) give = 1f;
                        float dq = (can > q ? (can - q) * give : 0f) - (q > full ? (q - full) * dews : 0f) - lost; if (q + dq < 0.05f) dq = 0.05f - q;
                        if (Spent != null && moves)
                        {
                            float stirred = q * (1f - 0.7f * high1) * AirRules.Dries * per;
                            Spend(1, i, can > q ? (can - q) * give : 0f); Spend(2, i, q > full ? -(q - full) * dews : 0f); Spend(3, i, -q * 1.1f * steady * By.Rain * per); Spend(4, i, -q * 3.2f * pours * (0.5f + 0.5f * deep) * By.Rain * per); Spend(5, i, -q * 0.12f * drizzle * By.Rain * per);
                            Spend(6, i, top > 1f ? -q * 1.5f * (top - 1f) * per : 0f); Spend(7, i, -stirred * 0.25f); Spend(8, i, -stirred * intoAir); Spend(9, i, -stirred * 0.8f * sink); Spend(10, i, colder[i] > AirRules.HighLandFrom ? -stirred * AirRules.HighLandDries * (colder[i] - AirRules.HighLandFrom) : 0f); Spend(11, i, -heaps * full * 0.5f);
                            _heapsUp[ci] += heaps * 0.0625f;
                        }
                        float dt2 = (climate - t) * takes * (0.6f + 0.6f * heats);
                        float wet3 = under1 * 3f; if (wet3 > 1f) wet3 = 1f;
                        float dch = (wet3 * By.Rain * 9f * (0.35f + 0.65f * (1f - (rs > 1f ? 1f : rs))) - ch) * chillGone; if (ch + dch < 0f) dch = -ch;

                        if (AirBooks.On)
                        {
                            float[] b = AirBooks.Row; float pc = 1f / per, ent = q * (1f - 0.7f * high1) * AirRules.Dries;
                            b[0] = (can > q ? (can - q) * give : 0f) * pc; b[1] = (q > full ? (q - full) * dews : 0f) * pc; b[2] = q * 1.1f * steady * By.Rain; b[3] = q * 3.2f * pours * (0.5f + 0.5f * deep) * By.Rain; b[4] = q * 0.12f * drizzle * By.Rain; b[1] += q * slopeRain * By.Rain;
                            b[5] = q * (top > 1f ? 1.5f * (top - 1f) : 0f); b[6] = ent * 0.25f; b[7] = ent * intoAir; b[8] = ent * 0.8f * sink; b[9] = ent * (colder[i] > AirRules.HighLandFrom ? AirRules.HighLandDries * (colder[i] - AirRules.HighLandFrom) : 0f);
                            b[10] = heaps * full * AirRules.TryVents * pc; b[11] = (q - AirBooks.Before[i] * thins) * pc;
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

                        if (AirRules.TryConvWets != 0f) { float runs = conv0[i]; runs = runs > 6f ? 6f : runs < -6f ? -6f : runs; dq += q * runs * AirRules.TryConvWets * per; }
                        q += dq; t += dt2; ch += dch; if (thins != 1f) { q /= thins; dq /= thins; }
                        if (keep) { warmKept[i] = t; dampKept[i] = q; chillKept[i] = ch; warmSince[i] = 0f; dampSince[i] = 0f; chillSince[i] = 0f; }
                        else { warmSince[i] += dt2; dampSince[i] += dq; chillSince[i] += dch; }
                        warmA[i] = t; dampA[i] = q; chillA[i] = ch;
                        float soil = soilA[i]; soil += (Sat(falls / AirRules.TryRainDries) * 3f - soil * (0.25f + 0.8f * heat) * AirRules.TrySoilDries) * per; soilA[i] = soil > 1f ? 1f : soil < 0f ? 0f : soil;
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
            float per = Dt / Crossing, rest = AirRules.TryHighRest;
            if (AirRules.TryRestBy > 0f)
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
                    float h = HighDamp[i], sinking = Math.Max(-s * 0.0625f, 0f); if (AirRules.TryGlideDries > 0f) sinking += AirRules.TryGlideDries * Math.Max(-_glideC[i], 0f);
                    if (Spent != null)
                    {
                        SpentHigh[1][i] += _heapsUp[i] * 4f * (1.15f - h); SpentHigh[2][i] += (CLift[i] - _heapsUp[i]) * 4f * (1.15f - h); SpentHigh[3][i] -= (h - 0.25f) * per * AirRules.HighDries;
                        SpentHigh[4][i] -= 1.2f * CRain[i] * Math.Max(h - 0.3f, 0f) * per; SpentHigh[5][i] -= sinking / (1f + sinking) * (h - 0.1f) * per * 0.8f;
                    }
                    h += CLift[i] * AirRules.TryHighLift * (AirRules.TryHighTo - h) - (h - rest) * per * AirRules.HighDries - AirRules.TryHighRain * AirRules.TryRainDries * CRain[i] * Math.Max(h - 0.3f, 0f) * per - sinking / (1f + sinking) * (h - 0.1f) * per * AirRules.TryHighSink;
                    if (AirBooks.On)
                    {
                        float was = HighDamp[i], up = y < CH / 2 ? 1f : -1f; double[][] b = AirBooks.High;
                        b[0][i] += (was - AirBooks.HighBefore[i]) / per; b[1][i] += CLift[i] * AirRules.TryHighLift * (AirRules.TryHighTo - was) / per; b[2][i] += (was - AirRules.TryHighRest) * AirRules.HighDries; b[3][i] += AirRules.TryHighRain * CRain[i] * Math.Max(was - 0.3f, 0f); b[4][i] += sinking / (1f + sinking) * (was - 0.1f) * AirRules.TryHighSink;
                        b[5][i] += was; b[6][i] += CAlongE[i]; b[7][i] += CAlongN[i] * up; b[8][i] += CSteerE[i]; b[9][i] += CSteerN[i] * up; b[12][i] += s * 0.0625f; b[13][i] += CAlongN[i] * CAlongN[i]; b[14][i] += was * was; b[15][i] += was * CAlongN[i] * up;
                    }

                    HighDamp[i] = MathHelper.Clamp(h, 0f, 1.2f);
                    // Air that sinks is pressed together and warms: a lid over the belts of high pressure. Air that is lifted cools.
                    float lifting = Math.Max(s * 0.0625f, 0f); if (AirRules.TryGlideDries > 0f) lifting += AirRules.TryGlideDries * Math.Max(_glideC[i], 0f);
                    if (Tally != null) { int b = Tallied.Belt(CLat[y]); Tally.CSum[b, 3] += CCos[y] * AirRules.HighSinks * sinking / (1.5f + sinking) / 1.5f; Tally.CSum[b, 4] -= CCos[y] * AirRules.HighLifts * lifting / (3f + lifting) / 1.5f; }
                    HighWarm[i] += (AirRules.HighSinks * sinking / (1.5f + sinking) - AirRules.HighLifts * lifting / (3f + lifting)) * per / 1.5f;
                }
        }
    }
}
