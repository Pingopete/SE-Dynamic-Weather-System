using System;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    internal sealed unsafe partial class AirModel
    {
        /// <summary>
        /// Pressure over the whole planet but for the lows: the belts, air warmer or colder than its belt, and the ground's
        /// daily warmth. Kept so that its slope for a radian is the push on the air in m/s2, whatever the planet's size: the
        /// same picture on a planet twice as large then has the same winds.
        /// </summary>
        private readonly float[] _upSmooth = new float[CN]; public readonly float[] CLevel = new float[CN];
        // (trial TryMoistBy) How ready a place is for a low that lives on rain: low air that is worth more than the air above it, and moist air up there, so that what rises goes on and is not eaten.
        private static float Rainy(float warm, float damp, float upWarm, float upDamp) { return Sat((warm + 2.5f * damp - upWarm - 2.125f * Full(upWarm)) * 0.1f + 0.5f) * Sat((upDamp - 0.35f) * 3f); }

        private void Pressure()
        {
            Mean(Warm, CWarm);
            Array.Copy(CWarm, CSmooth, CN);
            Smooth(CSmooth, CW, CH, CCos, 0.07f, 2);
            if (AirRules.TryUpWind > 0f) { Array.Copy(HighWarm, _upSmooth, CN); Smooth(_upSmooth, CW, CH, CCos, 0.07f, 2); }
            // (trial TryLevel) Where the planet turns the air little no slope of warmth stays in the air higher up: waves even it out over all that country at once. So up there it is as warm as the country far round has made it, and not as the ground right under it.
            Array.Copy(CSmooth, CLevel, CN);
            if (AirRules.TryLevel > 0f)
            {
                Smooth(CLevel, CW, CH, CCos, AirRules.TryLevel, 2);
                for (int i = 0; i < CN; i++) { float turned = _fC[i] * R / AirRules.TryWave; turned *= turned; CLevel[i] = CSmooth[i] + (CLevel[i] - CSmooth[i]) / (1f + turned * turned); }
            }

            // The mean of each belt of latitude about the sun's axis, in thirty-six belts, eased between.
            Array.Clear(_zone, 0, _zone.Length); Array.Clear(_zoneN, 0, _zoneN.Length);
            double all = 0, area = 0;
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW; float at = (_latC[i] / (float)Math.PI + 0.5f) * 35.999f; int k = (int)at; float f = at - k, w = CCos[y];
                    _zone[k] += CSmooth[i] * w * (1f - f); _zoneN[k] += w * (1f - f); _zone[k + 1] += CSmooth[i] * w * f; _zoneN[k + 1] += w * f;
                    all += CSmooth[i] * w; area += w;
                }
            float globe = (float)(all / area);
            for (int k = 0; k < 38; k++) _zone[k] = _zoneN[k] > 0f ? _zone[k] / _zoneN[k] : globe;

            bool released = Release();
            for (int i = 0; i < CN; i++)
            {
                float at = (_latC[i] / (float)Math.PI + 0.5f) * 35.999f; int k = (int)at; float f = at - k;
                float zone = _zone[k] + (_zone[k + 1] - _zone[k]) * f;
                float warmer = CSmooth[i] - (globe + (zone - globe) * BeltShare);         // where there are belts they already stand for the warmth of their latitude
                warmer /= (float)Math.Sqrt(1f + warmer * warmer / (AirRules.WarmMost * AirRules.WarmMost));
                CPress[i] = _beltC[i] - AirRules.WarmLow * (warmer + Tide[i] + (released ? _released[i] : 0f));
                CPressUp[i] = AirRules.WarmHigh * (AirRules.TryUpWind > 0f ? CSmooth[i] + (AirRules.TryUpSlope * _upSmooth[i] - CSmooth[i]) * AirRules.TryUpWind : CLevel[i]) + 0.4f * CPress[i];
            }

            Spread(CPress, PressLow);
            Spread(CPressUp, PressUp);

            // The wind higher up on the coarse map: what steers the lows and carries the upper air.
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW;
                    int l = (x - 1) & (CW - 1), r = (x + 1) & (CW - 1), turn = (x + CW / 2) & (CW - 1);
                    float ge = (CPressUp[r + y * CW] - CPressUp[l + y * CW]) / (2f * CStep * CCos[y]);
                    float up = y > 0 ? CPressUp[x + (y - 1) * CW] : CPressUp[turn], down = y < CH - 1 ? CPressUp[x + (y + 1) * CW] : CPressUp[turn + y * CW];
                    float gn = (up - down) / (2f * CStep);
                    if (AirRules.TryFlatTropics > 0f)
                    {
                        // What part of its warmth's slope the air higher up can keep: where the planet's turning is weak it runs level at once.
                        float edge = Belts > 0f ? (float)Math.Sin(AirRules.TryFlatTropics * Math.PI / (2.0 * Belts)) * 2f * SpinRate * By.Spin : 0f, keeps = Belts > 0f ? _fC[i] * _fC[i] * _fC[i] * _fC[i] / (_fC[i] * _fC[i] * _fC[i] * _fC[i] + edge * edge * edge * edge) : 1f;
                        float te = (CSmooth[r + y * CW] - CSmooth[l + y * CW]) / (2f * CStep * CCos[y]), tu = y > 0 ? CSmooth[x + (y - 1) * CW] : CSmooth[turn], td = y < CH - 1 ? CSmooth[x + (y + 1) * CW] : CSmooth[turn + y * CW], tn = (tu - td) / (2f * CStep);
                        ge -= AirRules.WarmHigh * te * (1f - keeps); gn -= AirRules.WarmHigh * tn * (1f - keeps);
                    }
                    Balance(-ge, -gn, _fC[i], AirRules.RubUpper, AirRules.RubUpperMore, out float ve, out float vn);
                    // (Bounded with the control in it: multiplied after, Wind at 3 let it blow at 120 m/s up there and tore every tower over.)
                    float soft = By.Wind / (float)Math.Sqrt(1f + By.Wind * By.Wind * (ve * ve + vn * vn) / (40f * 40f));
                    CSteerE[i] = ve * soft; CSteerN[i] = vn * soft;
                    // The upper air itself goes only along the lines of pressure: what flows across them up there sinks and comes back below.
                    float g = (float)Math.Sqrt(ge * ge + gn * gn), s = (float)Math.Sqrt(ve * ve + vn * vn), rub = AirRules.RubUpper + AirRules.RubUpperMore * s, across = rub / (rub * rub + _fC[i] * _fC[i] + 1e-12f);
                    CAlongE[i] = (ve + ge * across) * soft; CAlongN[i] = (vn + gn * across) * soft;
                }
        }

        /// <summary>
        /// The steady wind for a push on the air: push, rubbing and turning in balance. With no turning it goes straight
        /// with the push; with much, along the lines of pressure. On this map outward x east = -north.
        /// </summary>
        public static void Balance(float ge, float gn, float f, float rub, float more, out float ve, out float vn)
        {
            float g = (float)Math.Sqrt(ge * ge + gn * gn);
            float s = g / (float)Math.Sqrt(rub * rub + f * f + more * g + 1e-12f);      // near enough the speed, for how much it rubs
            float r = rub + more * s, d = 1f / (r * r + f * f + 1e-12f);
            ve = (r * ge - f * gn) * d; vn = (r * gn + f * ge) * d;
        }

        // A wind of the coarse map at a direction, as a way in the world: east and north of neighbouring cells point differently near a pole, so it is put together as a vector.
        private static Vector3 WindAt(float[] e, float[] n, Vector3 way)
        {
            Place(way, CW, CH, out float x, out float y);
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y); float fx = x - x0, fy = y - y0;
            Vector3 sum = Vector3.Zero;
            for (int k = 0; k < 4; k++)
            {
                int cx = x0 + (k & 1), cy = y0 + (k >> 1); float w = ((k & 1) == 0 ? 1f - fx : fx) * ((k >> 1) == 0 ? 1f - fy : fy);
                if (cy < 0) { cy = -1 - cy; cx += CW / 2; } else if (cy >= CH) { cy = 2 * CH - 1 - cy; cx += CW / 2; }
                cx &= CW - 1; int i = cx + cy * CW;
                sum += (new Vector3(-CSinLon[cx], 0f, CCosLon[cx]) * e[i] + new Vector3(-CSin[cy] * CCosLon[cx], CCos[cy], -CSin[cy] * CSinLon[cx]) * n[i]) * w;
            }
            return sum - way * Vector3.Dot(sum, way);
        }

        // ---- the lows ---------------------------------------------------------------------------------------------

        private float LowsTurn(ref Low low, out float push)
        {
            float f = Vector3.Dot(low.At, _spin);
            float turn = low.Way * Math.Max(Math.Abs(f), AirRules.TurnLeast * Math.Min(By.Spin, 2f) * (SpinRate > 0f ? 1f : 0f));
            float v = low.Want * Ease(0f, 1f, low.Grown) * By.LowsStrength, r = AirRules.Rub + AirRules.RubMore * v;
            push = v * (float)Math.Sqrt(r * r + turn * turn);
            return turn;
        }

        // The push of every low on the air, and the turning of the air: the planet's own, and within a low's reach the low's.
        private void Push()
        {
            if (Wide) { PushWide(); return; }
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = x + y * W; ForceE[i] = 0f; ForceN[i] = 0f;
                    Turn[i] = Cos[y] * (CosLon[x] * _spin.X + SinLon[x] * _spin.Z) + Sin[y] * _spin.Y;
                }

            for (int n = 0; n < LowCount; n++)
            {
                ref Low low = ref Lows[n];
                float turn = LowsTurn(ref low, out float push);
                float size = low.Size * Sizes, reach = AirRules.LowReach * size, per = 1f / (size * size), whole = 1f / (AirRules.LowReach * AirRules.LowReach);
                Vector3 c = low.At; float lat = (float)Math.Asin(MathHelper.Clamp(c.Y, -1f, 1f)), lon = (float)Math.Atan2(c.Z, c.X);
                int y0 = Math.Max((int)((0.5f - (lat + reach) / Math.PI) * H), 0), y1 = Math.Min((int)((0.5f - (lat - reach) / Math.PI) * H) + 1, H - 1);
                float span = Math.Abs(lat) + reach >= 1.5f ? (float)Math.PI : (float)Math.Asin(Math.Min(Math.Sin(reach) / Math.Cos(lat), 1.0));
                int mid = (int)((lon / (2f * Math.PI) + 0.5f) * W), half = Math.Min((int)(span / (2f * Math.PI) * W) + 2, W / 2);
                for (int y = y0; y <= y1; y++)
                    for (int dx = -half; dx < half; dx++)
                    {
                        int x = (mid + dx) & (W - 1), i = x + y * W;
                        float along = c.X * CosLon[x] + c.Z * SinLon[x], dot = Cos[y] * along + Sin[y] * c.Y;
                        float x2 = (2f - 2f * dot) * per;       // (the distance from its middle in sizes, squared)
                        float w = 1f - x2 * whole;
                        if (w <= 0f) continue;
                        w *= w;
                        // Strongest, `push`, at one size from the middle; even slope inside; nothing past its reach.
                        float g = push * 2.216f / (1f + x2) * w / size;
                        ForceE[i] += g * (c.Z * CosLon[x] - c.X * SinLon[x]);
                        ForceN[i] += g * (Cos[y] * c.Y - Sin[y] * along);
                        Turn[i] += (turn - Turn[i]) * w;
                    }
            }
        }

        /// <summary>Wind at the ground and at cloud height, from all that pushes the air, and the wind that carries the air masses.</summary>
        private void Winds()
        {
            Bands(cy => { for (int y = cy * 4; y < cy * 4 + 4; y++) WindRow(y); });
        }

        private void WindRow(int y)
        {
            if (Wide && y > 0 && y < H - 1) { WindWide(y); return; }
            float chillPer = 1000f / R, wind = By.Wind;      // K a radian to K a kilometre
            int up = y > 0 ? (y - 1) * W : 0, down = y < H - 1 ? (y + 1) * W : y * W, tu = y > 0 ? 0 : W / 2, td = y < H - 1 ? 0 : W / 2, row = y * W;
            float pe = 1f / (2f * Step * Math.Max(Cos[y], 0.02f)), pn = 1f / (2f * Step), cosY = Cos[y], sinSpin = Sin[y] * _spin.Y;
            fixed (float* press = PressLow, chill = Chill, forceE = ForceE, forceN = ForceN, turn = Turn, drag = Drag, groundE = GroundE, groundN = GroundN, cloudE = CloudE, cloudN = CloudN, carryE = CarryE, carryN = CarryN)
                for (int x = 0; x < W; x++)
                {
                    int i = x + row, l = ((x - 1) & (W - 1)) + row, r = ((x + 1) & (W - 1)) + row, u = ((x + tu) & (W - 1)) + up, d = ((x + td) & (W - 1)) + down;
                    float be = -(press[r] - press[l]) * pe, bn = -(press[u] - press[d]) * pn;        // the planet-wide push
                    float ge = forceE[i] + be, gn = forceN[i] + bn, f = turn[i], rub = AirRules.Rub * drag[i];
                    // Rain-cooled air pushes out along the ground under the warm.
                    float chillE = -(chill[r] - chill[l]) * pe * chillPer, chillN = -(chill[u] - chill[d]) * pn * chillPer, out2 = chillE * chillE + chillN * chillN;
                    float se = ge, sn = gn;
                    if (out2 > 1e-4f) { float k = 1.1e-3f / (1f + 0.3f * (float)Math.Sqrt(out2)); se += chillE * k; sn += chillN * k; }
                    float g = (float)Math.Sqrt(se * se + sn * sn);
                    float s = g / (float)Math.Sqrt(rub * rub + f * f + AirRules.RubMore * g + 1e-12f), rr = rub + AirRules.RubMore * s, den = wind / (rr * rr + f * f + 1e-12f);
                    groundE[i] = (rr * se - f * sn) * den; groundN[i] = (rr * sn + f * se) * den;
                    float rc = rr * AirRules.RubCloud; den = wind / (rc * rc + f * f + 1e-9f);
                    float ce = (rc * ge - f * gn) * den, cn = (rc * gn + f * ge) * den, cap = 1f / (1f + (ce * ce + cn * cn) * (1f / 3600f));
                    cloudE[i] = ce *= cap; cloudN[i] = cn *= cap;
                    // What carries the air masses: mostly the wind at cloud height; but not the part of the planet-wide flow that goes across the lines of pressure, since
                    // what goes one way near the ground comes back higher up, and the air mass is all of it. (With it, the cold side of a planet without spin would spread over the warm one.)
                    float bf = cosY * (CosLon[x] * _spin.X + SinLon[x] * _spin.Z) + sinSpin, back = wind * (0.35f * rr / (rr * rr + bf * bf + 1e-12f) + 0.65f * cap * rc / (rc * rc + bf * bf + 1e-12f));
                    carryE[i] = groundE[i] * 0.35f + ce * 0.65f - be * back;
                    carryN[i] = groundN[i] * 0.35f + cn * 0.65f - bn * back;
                }
        }

        /// <summary>
        /// Where air at the ground runs together (as a number the same for every size of planet: the rate, times a crossing),
        /// and where the wind is squeezing a boundary between warm and cold air together.
        /// </summary>
        private void Meetings()
        {
            Bands(cy => { for (int y = cy * 4; y < cy * 4 + 4; y++) MeetRow(y); });
            // Broad lift needs room: what runs together over less than about a third of the weather's depth only stirs.
            Smooth(Conv, W, H, Cos, Math.Max(0.35f * Depth / R, 1f * Step), 1);
            Smooth(Front, W, H, Cos, Math.Max(0.2f * Depth / R, 0.7f * Step), 1);
            // (What a cold front throws up is the air for some way before it, and what sinks is the air for some way behind.)
            Smooth(Comes, W, H, Cos, Math.Max(AirRules.FrontWide * Depth / R, Step), 1);
        }

        private void MeetRow(int y)
        {
            if (Wide && y > 0 && y < H - 1) { MeetWide(y); return; }
            int up = y > 0 ? y - 1 : 0, down = y < H - 1 ? y + 1 : H - 1, tu = y > 0 ? 0 : W / 2, td = y < H - 1 ? 0 : W / 2, row = y * W;
            float cos = Math.Max(Cos[y], 0.05f), pe = 1f / (2f * Step * cos), pn = 1f / (2f * Step), tan = Sin[y] / cos;
            float cu = y > 0 ? 1f : -1f, cd = y < H - 1 ? 1f : -1f;     // over a pole east and north point the other way
            float to = Crossing / R;
            fixed (float* groundE = GroundE, groundN = GroundN, warm = Warm, conv = Conv, front = Front, comes = Comes)
                for (int x = 0; x < W; x++)
                {
                    int i = x + row, l = ((x - 1) & (W - 1)) + row, r = ((x + 1) & (W - 1)) + row, u = ((x + tu) & (W - 1)) + up * W, d = ((x + td) & (W - 1)) + down * W;
                    float ux = (groundE[r] - groundE[l]) * pe, vx = (groundN[r] - groundN[l]) * pe, uy = (groundE[u] * cu - groundE[d] * cd) * pn, vy = (groundN[u] * cu - groundN[d] * cd) * pn;
                    float tx = (warm[r] - warm[l]) * pe, ty = (warm[u] - warm[d]) * pn, s2 = tx * tx + ty * ty;
                    conv[i] = -(ux + vy - groundN[i] * tan) * to;
                    float f = -(tx * tx * ux + ty * ty * vy + tx * ty * (vx + uy)) * to / (s2 + 1f);
                    // Sharp: against a hundred and fifty degrees a radian, four times what the climate has by itself.
                    front[i] = f > 0f ? f * s2 / (s2 + 150f * 150f) : 0f;
                    float brings = (groundE[i] * tx + groundN[i] * ty) * to; comes[i] = brings > 0f ? brings : brings * AirRules.WarmCounts;
                }
        }

        // ---- what the lows do ------------------------------------------------------------------------------------

        private static readonly float[] RingCos = { 1f, 0.7071068f, 0f, -0.7071068f, -1f, -0.7071068f, 0f, 0.7071068f }, RingSin = { 0f, 0.7071068f, 1f, 0.7071068f, 0f, -0.7071068f, -1f, -0.7071068f };

        private float RainyAt(Vector3 at, float warm, float damp) { Place(at, CW, CH, out float x, out float y); return Rainy(warm, damp, At(HighWarm, CW, CH, x, y), At(HighDamp, CW, CH, x, y)); }

        private void LiveLows()
        {
            int keep = 0;
            for (int n = 0; n < LowCount; n++)
            {
                Low low = Lows[n];
                float size = low.Size * Sizes;
                Axes(low.At, out Vector3 east, out Vector3 north);
                // What it has to feed on: how much warmer one side of it is than the other, and how warm and wet its air is.
                float sum1 = 0f, damp = 0f, warm = 0f, heat = 0f;
                for (int ring = 0; ring < 3; ring++)
                {
                    float d = size * (1f + 0.75f * ring), a = 0f, b = 0f;
                    for (int k = 0; k < 8; k++)
                    {
                        Vector3 p = Vector3.Normalize(low.At + (east * RingCos[k] + north * RingSin[k]) * d);
                        Place(p, W, H, out float px, out float py);
                        float t = At(Warm, W, H, px, py);
                        a += t * RingCos[k]; b += t * RingSin[k];
                        if (ring < 2) { int i = Math.Min(Math.Max((int)(py + 0.5f), 0), H - 1) * W + (((int)(px + 0.5f)) & (W - 1)); warm += t / 16f; damp += Damp[i] / 16f; heat += (Heat[i] * AirHeats[i] * (1f - 0.5f * AirWater[i])) / 16f; }
                    }
                    sum1 += (float)Math.Sqrt(a * a + b * b) * 0.25f / 3f;
                }
                float contrast = sum1 / 4f, moist = AirRules.TryMoistBy > 0f ? RainyAt(low.At, warm, damp) : Sat((warm - 20f) / 8f) * Sat((damp - 8f) / 5f), hot = Sat((heat - 0.25f) / 0.35f);
                float fed = low.Contrast * Math.Min(contrast, 1.6f) + low.Moist * 1.3f * moist + low.Heat * 0.9f * hot;
                // Its own air is wound up and mixed as it turns: after some three turns there is little left in it to feed on.
                float used = low.Turns / AirRules.LowMixes; fed *= (float)Math.Exp(-used * used);
                low.Fed = fed;
                float v = Math.Max(low.Want * low.Grown * By.LowsStrength * By.Wind, 8f), turn = 6.2832f * size * R / v;      // seconds for its wind to go round once
                low.Turns += Dt / turn; low.Age += Dt;
                low.Grown += low.Grown * (AirRules.LowGrows * fed * (1f - low.Grown) - AirRules.LowFades) * Dt / turn;
                low.Grown = Math.Min(low.Grown, 1f);

                Vector3 go = WindAt(CSteerE, CSteerN, low.At) * AirRules.Steer;
                if (AirRules.TrySteerRound > 0f)
                {
                    Vector3 round = Vector3.Zero; for (int k = 0; k < 8; k++) round += WindAt(CSteerE, CSteerN, Vector3.Normalize(low.At + (east * RingCos[k] + north * RingSin[k]) * size * 2.5f));
                    round -= low.At * Vector3.Dot(round, low.At); go += (round * (AirRules.Steer / 8f) - go) * AirRules.TrySteerRound;
                }
                if (AirRules.TryLowSteer > 0f && low.Moist > 0f)
                {
                    // One that lives on rain in warm wet air has no wind higher up to lean on: it goes with the low wind round it (its own wind cancels round the ring).
                    Vector3 by = Vector3.Zero;
                    for (int k = 0; k < 8; k++)
                    {
                        Vector3 p = Vector3.Normalize(low.At + (east * RingCos[k] + north * RingSin[k]) * size * 2.5f); Place(p, W, H, out float px, out float py); Axes(p, out Vector3 pe, out Vector3 pn);
                        by += (pe * At(CarryE, W, H, px, py) + pn * At(CarryN, W, H, px, py)) / 8f;
                    }
                    by -= low.At * Vector3.Dot(by, low.At); go += (by - go) * AirRules.TryLowSteer * low.Moist;
                }
                go *= 1f / (float)Math.Sqrt(1f + go.LengthSquared() / (14f * 14f));
                if (AirRules.TryStalls > 0f) go *= 1f - AirRules.TryStalls * (1f - low.Moist) * (1f - (float)Math.Exp(-used * used));
                float lat = Vector3.Dot(low.At, Sun.Axis); Vector3 poleward = Sun.Axis * Math.Sign(lat); poleward -= low.At * Vector3.Dot(poleward, low.At);
                go += poleward * (AirRules.LowDrift * low.Grown * BeltShare * (1f - Ease(0.7f, 0.9f, Math.Abs(lat))));
                low.At = Vector3.Normalize(low.At + go * (Dt / R));
                low.Best = Math.Max(low.Best, low.Want * Ease(0f, 1f, low.Grown));
                if (low.Grown > 0.06f) Lows[keep++] = low; else Died?.Invoke(low);
            }
            LowCount = keep;
            Bear();
        }

        /// <summary>
        /// How many times as many lows have to be born for so many times as many to be there at a time. Those that are there take the room of those
        /// to come, so twice the births made only 1.65 times the lows, and the control's middle did not go where its number said. Counted on the stock
        /// planet over 200 hours at each value (tools\marks-count.ps1); at 1 it is 1, to the bit.
        /// </summary>
        private static float BirthsFor(float times) => times <= 0f ? 0f : times * (1f + 0.2f * ((float)Math.Pow(times, 1.7) - 1f));

        /// <summary>New lows: how ready each part of the planet is for one, and the draw for whether, where and how large. Two draws a step whatever comes of them, and more when one is born.</summary>
        private void Bear()
        {
            // The chance is the same whatever the step: so many in a crossing for so much ready ground.
            double sum = 0; float per = AirRules.Births * Dt / Crossing / (4f * (float)Math.PI) * BirthsFor(By.LowsLikely);
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW, l = (x - 1) & (CW - 1), r = (x + 1) & (CW - 1), turn = (x + CW / 2) & (CW - 1);
                    float te = (CWarm[r + y * CW] - CWarm[l + y * CW]) / (2f * CStep * Math.Max(CCos[y], 0.1f));
                    float tn = ((y > 0 ? CWarm[x + (y - 1) * CW] : CWarm[turn]) - (y < CH - 1 ? CWarm[x + (y + 1) * CW] : CWarm[turn + y * CW])) / (2f * CStep);
                    float contrast = (float)Math.Sqrt(te * te + tn * tn) / 55f, sinLat = Math.Abs((float)Math.Sin(_latC[i]));
                    float spins = SpinRate > 0f ? Sat((sinLat - 0.12f) / 0.3f) * Sat((1f - sinLat) / 0.08f) : 0.3f;
                    float front = Math.Min(contrast * contrast, 4f) * spins;
                    // Down the far side of high ground: the wind higher up goes down the slope at so many m/s.
                    float lee = Sat(-(CSteerE[i] * _cRiseE[i] + CSteerN[i] * _cRiseN[i]) / 1.2f) * Sat(contrast * 1.5f) * spins;
                    float moist = (AirRules.TryMoistBy > 0f ? Rainy(CWarm[i], CDamp[i], HighWarm[i], HighDamp[i]) : Sat((CWarm[i] - 21f) / 7f) * Sat((CDamp[i] - 9f) / 5f)) * Sat((sinLat - 0.05f) / 0.12f);
                    float hot = Sat((CHeat[i] - 0.4f) / 0.3f) * Sat((CWarm[i] - 18f) / 10f);
                    float rate = front + 0.8f * lee + AirRules.TryMoistBorn * moist + 0.3f * hot;
                    if (rate > 0f)
                    {
                        Vector3 n = CWay(x, y);
                        for (int k = 0; k < LowCount && rate > 0f; k++)
                        {
                            float d2 = (n - Lows[k].At).LengthSquared() / (Lows[k].Size * Lows[k].Size * Sizes * Sizes + 1e-9f);
                            if (d2 < 36f) rate *= Sat((d2 - 5f) / 20f);
                        }
                    }
                    CRate[i] = rate; _kindA[i] = front + 0.8f * lee; _kindB[i] = AirRules.TryMoistBorn * moist; _kindC[i] = 0.3f * hot;
                    sum += rate * CCos[y] * CStep * CStep;
                }
            double want = Draw(), where = Draw(); ReadyFor = sum;
            if (want >= sum * per || LowCount >= Lows.Length) return;
            double pick = where * sum;
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW; pick -= CRate[i] * CCos[y] * CStep * CStep;
                    if (pick > 0) continue;
                    Vector3 at = CWay(x, y); Axes(at, out Vector3 e, out Vector3 n);
                    at = Vector3.Normalize(at + e * (float)((Draw() - 0.5) * CStep * CCos[y]) + n * (float)((Draw() - 0.5) * CStep));
                    float all = _kindA[i] + _kindB[i] + _kindC[i] + 1e-6f, a = _kindA[i] / all, b = _kindB[i] / all, c = _kindC[i] / all;
                    float f = Vector3.Dot(at, _spin);
                    var low = new Low { At = at, Born = at, Contrast = a, Moist = b, Heat = c, Grown = 0.2f };
                    low.Size = MathHelper.Clamp(AirRules.LowSize * (float)Math.Exp(AirRules.LowSpread * Bell()) * (a + AirRules.TryMoistSize * b + 0.8f * c), 0.02f * AirRules.TryRoom, 0.16f * AirRules.TryRoom);
                    low.Want = MathHelper.Clamp(AirRules.LowWind * (float)Math.Exp(AirRules.LowWindSpread * Bell()) * (a + AirRules.TryMoistWind * b + 0.5f * c), 4f, 34f);
                    low.Way = Math.Abs(f) > 1e-7f ? Math.Sign(f) : Draw() < 0.5 ? -1f : 1f;
                    Lows[LowCount++] = low; BornSoFar++;
                    return;
                }
        }
        public double ReadyFor; public long BornSoFar; public Action<Low> Died;
        private readonly float[] _kindA = new float[CN], _kindB = new float[CN], _kindC = new float[CN];
    }
}
