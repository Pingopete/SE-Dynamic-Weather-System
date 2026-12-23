using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using static WeatherSurfaces.Globe;
using Which = System.Numerics.Vector<int>;
using V = System.Numerics.Vector<float>;
using Vector3 = VRageMath.Vector3;
using Vector4 = System.Numerics.Vector4;

namespace WeatherSurfaces
{
    // The slow parts of a step again, worked out for eight cells at a time.
    //
    // Every sum here is the one that stands in the model's own files (AirModel.Step.cs, AirModel.Winds.cs, Carry.cs), in the same
    // order, so that what comes out is the same number for number: there it is written to be read and changed, here to be quick. A
    // change of a rule is made there first and then here; tools\state-check.ps1 -New runs both beside each other and says in
    // which field they part. (Until it has been made here too, Plain = true runs the model as it stands there.)
    //
    // The processor does eight sums at once through System.Numerics.Vectors, which the game ships and uses itself. Where that is not
    // to be had, or goes by fours, the plain form runs.
    internal sealed unsafe partial class AirModel
    {
        /// <summary>For the checks, and while a rule is being changed: the plain form of every part, whatever the processor can do.</summary>
        public static bool Plain;

        private static readonly bool EightWide = Eight();

        /// <summary>The quick form runs.</summary>
        public static bool Wide => EightWide && !Plain;

        private static bool Eight()
        {
            try
            {
                return Asked();
            }
            catch (Exception)
            {
                return false;       // (the assembly is not there)
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Asked()
        {
            return Vector.IsHardwareAccelerated && V.Count == 8;
        }

        // ---- small sums ------------------------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static V Of(float* at) { return *(V*)at; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Into(float* at, V v) { *(V*)at = v; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static V Sat8(V v) { return Vector.Min(Vector.Max(v, V.Zero), V.One); }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static V If(Which which, V then, V otherwise) { return Vector.ConditionalSelect(which, then, otherwise); }

        // Full (AirModel.cs) for eight at once. `hand` is room for twenty-four numbers.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static V Full8(V t, float* table, float* hand)
        {
            V at = Vector.Min(Vector.Max((t + new V(70f)) * new V(10f), V.Zero), new V(1400f));
            Which k = Vector.ConvertToInt32(at);
            int* ks = (int*)hand;
            *(Which*)ks = k;
            float* lo = hand + 8, hi = hand + 16;
            float* p = table + ks[0]; lo[0] = p[0]; hi[0] = p[1];
            p = table + ks[1]; lo[1] = p[0]; hi[1] = p[1];
            p = table + ks[2]; lo[2] = p[0]; hi[2] = p[1];
            p = table + ks[3]; lo[3] = p[0]; hi[3] = p[1];
            p = table + ks[4]; lo[4] = p[0]; hi[4] = p[1];
            p = table + ks[5]; lo[5] = p[0]; hi[5] = p[1];
            p = table + ks[6]; lo[6] = p[0]; hi[6] = p[1];
            p = table + ks[7]; lo[7] = p[0]; hi[7] = p[1];
            V a = Of(lo), b = Of(hi);
            return a + (b - a) * (at - Vector.ConvertToSingle(k));
        }

        // Eight cells' worth added to the sums of the two coarse cells they lie in, one after another as the plain form adds them.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Add8(float* sums, V v, float* hand)
        {
            Into(hand, v);
            float a = sums[0], b = sums[1];
            a += hand[0]; b += hand[4];
            a += hand[1]; b += hand[5];
            a += hand[2]; b += hand[6];
            a += hand[3]; b += hand[7];
            sums[0] = a; sums[1] = b;
        }

        // (The physics of every cell, GroundBand, stand in AirModel.WideGround.cs.)

        // ---- the winds, and where they meet (WindRow and MeetRow, AirModel.Winds.cs) ----------------------------------

        // A row with its last number again before its first, and its first after its last: so the neighbours to the west and to the east of
        // any eight cells lie in one piece. (Gives back where the row begins in it.)
        private static float* Ringed(float* row, float* room)
        {
            for (int x = 0; x < W; x += 8)
                Into(room + 8 + x, Of(row + x));
            room[7] = row[W - 1];
            room[8 + W] = row[0];
            return room + 8;
        }

        // For the rows that have a row to both sides of them: the two at the poles go by the plain form.
        private void WindWide(int y)
        {
            float chillPer = 1000f / R, wind = By.Wind, pe = 1f / (2f * Step * Math.Max(Cos[y], 0.02f)), pn = 1f / (2f * Step), cosY = Cos[y], sinSpin = Sin[y] * _spin.Y;
            int row = y * W;
            V one = V.One, tiny = new V(1e-12f), vPe = new V(pe), vPn = new V(pn), vChill = new V(chillPer), vWind = new V(wind), vRub = new V(AirRules.Rub), vMore = new V(AirRules.RubMore), vCos = new V(cosY), vSpinX = new V(_spin.X), vSpinZ = new V(_spin.Z), vSpinY = new V(sinSpin);
            float* room = stackalloc float[2 * (W + 16)];
            fixed (float* press = PressLow, chill = Chill, forceE = ForceE, forceN = ForceN, turn = Turn, drag = Drag, groundE = GroundE, groundN = GroundN, cloudE = CloudE, cloudN = CloudN, carryE = CarryE, carryN = CarryN, cosLon = CosLon, sinLon = SinLon)
            {
                float* pr = Ringed(press + row, room), cr = Ringed(chill + row, room + W + 16);
                for (int x = 0; x < W; x += 8)
                {
                    int i = x + row;
                    V be = -(Of(pr + x + 1) - Of(pr + x - 1)) * vPe, bn = -(Of(press + i - W) - Of(press + i + W)) * vPn;
                    V ge = Of(forceE + i) + be, gn = Of(forceN + i) + bn, f = Of(turn + i), rub = vRub * Of(drag + i);
                    V chillE = -(Of(cr + x + 1) - Of(cr + x - 1)) * vPe * vChill, chillN = -(Of(chill + i - W) - Of(chill + i + W)) * vPn * vChill, out2 = chillE * chillE + chillN * chillN;
                    Which pushes = Vector.GreaterThan(out2, new V(1e-4f));
                    V k = new V(1.1e-3f) / (one + new V(0.3f) * Vector.SquareRoot(out2));
                    V se = If(pushes, ge + chillE * k, ge), sn = If(pushes, gn + chillN * k, gn);
                    V g = Vector.SquareRoot(se * se + sn * sn);
                    V s = g / Vector.SquareRoot(rub * rub + f * f + vMore * g + tiny), rr = rub + vMore * s, den = vWind / (rr * rr + f * f + tiny);
                    V groundEast = (rr * se - f * sn) * den, groundNorth = (rr * sn + f * se) * den;
                    Into(groundE + i, groundEast); Into(groundN + i, groundNorth);
                    V rc = rr * new V(AirRules.RubCloud); den = vWind / (rc * rc + f * f + new V(1e-9f));
                    V ce = (rc * ge - f * gn) * den, cn = (rc * gn + f * ge) * den, cap = one / (one + (ce * ce + cn * cn) * new V(1f / 3600f));
                    ce *= cap; cn *= cap;
                    Into(cloudE + i, ce); Into(cloudN + i, cn);
                    V bf = vCos * (Of(cosLon + x) * vSpinX + Of(sinLon + x) * vSpinZ) + vSpinY, back = vWind * (new V(0.35f) * rr / (rr * rr + bf * bf + tiny) + new V(0.65f) * cap * rc / (rc * rc + bf * bf + tiny));
                    Into(carryE + i, groundEast * new V(0.35f) + ce * new V(0.65f) - be * back);
                    Into(carryN + i, groundNorth * new V(0.35f) + cn * new V(0.65f) - bn * back);
                }
            }
        }

        private void MeetWide(int y)
        {
            int row = y * W;
            float cos = Math.Max(Cos[y], 0.05f), pe = 1f / (2f * Step * cos), pn = 1f / (2f * Step), tan = Sin[y] / cos, to = Crossing / R;
            V one = V.One, vPe = new V(pe), vPn = new V(pn), vTan = new V(tan), vTo = new V(to), sharp = new V(150f * 150f);
            float* room = stackalloc float[3 * (W + 16)];
            fixed (float* groundE = GroundE, groundN = GroundN, warm = Warm, conv = Conv, front = Front, comes = Comes)
            {
                float* er = Ringed(groundE + row, room), nr = Ringed(groundN + row, room + W + 16), wr = Ringed(warm + row, room + 2 * (W + 16));
                for (int x = 0; x < W; x += 8)
                {
                    int i = x + row;
                    V ux = (Of(er + x + 1) - Of(er + x - 1)) * vPe, vx = (Of(nr + x + 1) - Of(nr + x - 1)) * vPe, uy = (Of(groundE + i - W) - Of(groundE + i + W)) * vPn, vy = (Of(groundN + i - W) - Of(groundN + i + W)) * vPn;
                    V tx = (Of(wr + x + 1) - Of(wr + x - 1)) * vPe, ty = (Of(warm + i - W) - Of(warm + i + W)) * vPn, s2 = tx * tx + ty * ty;
                    Into(conv + i, -(ux + vy - Of(groundN + i) * vTan) * vTo);
                    V f = -(tx * tx * ux + ty * ty * vy + tx * ty * (vx + uy)) * vTo / (s2 + one);
                    Into(front + i, If(Vector.GreaterThan(f, V.Zero), f * s2 / (s2 + sharp), V.Zero));
                    V brings = (Of(groundE + i) * tx + Of(groundN + i) * ty) * vTo; Into(comes + i, If(Vector.GreaterThan(brings, V.Zero), brings, brings * new V(AirRules.WarmCounts)));
                }
            }
        }

        // ---- the lows' push on the air (Push, AirModel.Winds.cs) ---------------------------------------------------------

        private void PushWide()
        {
            V two = new V(2f), one = V.One;
            int* columns = stackalloc int[W];
            for (int x = 0; x < W; x++) columns[x] = x;
            Which round = new Which(W - 1);
            fixed (float* forceE = ForceE, forceN = ForceN, turnA = Turn, cosLon = CosLon, sinLon = SinLon)
            {
                V spinX = new V(_spin.X), spinZ = new V(_spin.Z);
                for (int y = 0; y < H; y++)
                {
                    V cosY = new V(Cos[y]), sinY = new V(Sin[y] * _spin.Y);
                    for (int x = 0; x < W; x += 8)
                    {
                        int i = x + y * W;
                        Into(forceE + i, V.Zero); Into(forceN + i, V.Zero);
                        Into(turnA + i, cosY * (Of(cosLon + x) * spinX + Of(sinLon + x) * spinZ) + sinY);
                    }
                }

                for (int n = 0; n < LowCount; n++)
                {
                    ref Low low = ref Lows[n];
                    float turn = LowsTurn(ref low, out float push);
                    float size = low.Size * Sizes, reach = AirRules.LowReach * size, per = 1f / (size * size), whole = 1f / (AirRules.LowReach * AirRules.LowReach);
                    Vector3 c = low.At; float lat = (float)Math.Asin(VRageMath.MathHelper.Clamp(c.Y, -1f, 1f)), lon = (float)Math.Atan2(c.Z, c.X);
                    int y0 = Math.Max((int)((0.5f - (lat + reach) / Math.PI) * H), 0), y1 = Math.Min((int)((0.5f - (lat - reach) / Math.PI) * H) + 1, H - 1);
                    float span = Math.Abs(lat) + reach >= 1.5f ? (float)Math.PI : (float)Math.Asin(Math.Min(Math.Sin(reach) / Math.Cos(lat), 1.0));
                    int mid = (int)((lon / (2f * Math.PI) + 0.5f) * W), half = Math.Min((int)(span / (2f * Math.PI) * W) + 2, W / 2);
                    // (By eights that begin where the map's columns do. Only the columns that the plain form goes through are touched.)
                    Which from = new Which((mid - half) & (W - 1)), many = new Which(2 * half);
                    int first = (mid - half) & ~7, eights = Math.Min((mid + half - first + 7) >> 3, W / 8);
                    V vX = new V(c.X), vZ = new V(c.Z), vPer = new V(per), vWhole = new V(whole), vPush = new V(push * 2.216f), vSize = new V(size), vTurn = new V(turn);
                    for (int y = y0; y <= y1; y++)
                    {
                        V cosY = new V(Cos[y]), sinY = new V(Sin[y]), sinC = new V(Sin[y] * c.Y), cosC = new V(Cos[y] * c.Y);
                        for (int e = 0; e < eights; e++)
                        {
                            int x = (first + e * 8) & (W - 1), i = x + y * W;
                            V cosX = Of(cosLon + x), sinX = Of(sinLon + x), along = vX * cosX + vZ * sinX, dot = cosY * along + sinC;
                            V x2 = (two - two * dot) * vPer, w = one - x2 * vWhole;
                            Which inside = Vector.BitwiseAnd(Vector.GreaterThan(w, V.Zero), Vector.LessThan(Vector.BitwiseAnd(*(Which*)(columns + x) - from, round), many));
                            if (inside == Which.Zero) continue;
                            w *= w;
                            V g = vPush / (one + x2) * w / vSize, was = Of(turnA + i);
                            Into(forceE + i, Of(forceE + i) + If(inside, g * (vZ * cosX - vX * sinX), V.Zero));
                            Into(forceN + i, Of(forceN + i) + If(inside, g * (cosC - sinY * along), V.Zero));
                            Into(turnA + i, was + If(inside, (vTurn - was) * w, V.Zero));
                        }
                    }
                }
            }
        }

        // ---- smoothing (Globe.Smooth) -----------------------------------------------------------------------------------

        // (It stands before the one of Globe for whoever calls Smooth in this class. The fine map's by as many threads as the model has: no two rings share a number.)
        private void Smooth(float[] field, int wide, int tall, float[] cos, float reach, int passes)
        {
            if (Wide) SmoothWide(field, wide, tall, cos, reach, passes, wide == W ? Threads : 1);
            else Globe.Smooth(field, wide, tall, cos, reach, passes);
        }

        // Eight rings at a time: first eight rows, each with its own fading, and then eight pairs of opposite meridians.
        private static void SmoothWide(float[] field, int wide, int tall, float[] cos, float reach, int passes, int threads)
        {
            float step = (float)(Math.PI / tall), l = reach / (float)Math.Sqrt(2.0 * passes);
            for (int n = 0; n < passes; n++)
            {
                if (threads <= 1) { AlongRows(field, wide, tall, cos, step, l, 0, tall); AlongMeridians(field, wide, tall, step, l, 0, wide / 2); continue; }
                Parallel.For(0, threads, part => AlongRows(field, wide, tall, cos, step, l, tall / 8 * part / threads * 8, tall / 8 * (part + 1) / threads * 8));
                Parallel.For(0, threads, part => AlongMeridians(field, wide, tall, step, l, wide / 16 * part / threads * 8, wide / 16 * (part + 1) / threads * 8));
            }
        }

        private static void AlongRows(float[] field, int wide, int tall, float[] cos, float step, float l, int y0, int y1)
        {
            float* ring = stackalloc float[wide * 8], ahead = stackalloc float[wide * 8], ks = stackalloc float[8];
            fixed (float* f = field)
                    for (int y = y0; y < y1; y += 8)
                    {
                        for (int r = 0; r < 8; r++)
                        {
                            float* from = f + (y + r) * wide, to = ring + r;
                            for (int x = 0; x < wide; x++) to[x * 8] = from[x];
                            ks[r] = (float)Math.Exp(-step * Math.Max(cos[y + r], 1e-3f) / l);
                        }

                        Rings(ring, ahead, wide, ks);
                        for (int r = 0; r < 8; r++)
                        {
                            float* to = f + (y + r) * wide, from = ring + r;
                            for (int x = 0; x < wide; x++) to[x] = from[x * 8];
                        }
                    }
        }

        private static void AlongMeridians(float[] field, int wide, int tall, float step, float l, int x0, int x1)
        {
            float* ring = stackalloc float[tall * 16], ahead = stackalloc float[tall * 16], ks = stackalloc float[8];
            float ky = (float)Math.Exp(-step / l);
            for (int r = 0; r < 8; r++) ks[r] = ky;
            fixed (float* f = field)
                    for (int x = x0; x < x1; x += 8)
                    {
                        float* a = f + x, b = f + x + wide / 2;
                        for (int y = 0; y < tall; y++) { Into(ring + y * 8, Of(a + y * wide)); Into(ring + (2 * tall - 1 - y) * 8, Of(b + y * wide)); }
                        Rings(ring, ahead, tall * 2, ks);
                        for (int y = 0; y < tall; y++) { Into(a + y * wide, Of(ring + y * 8)); Into(b + y * wide, Of(ring + (2 * tall - 1 - y) * 8)); }
                    }
        }

        private static void Rings(float* v, float* ahead, int n, float* ks)
        {
            float* wholes = stackalloc float[8], norms = stackalloc float[8];
            for (int r = 0; r < 8; r++) { wholes[r] = 1f / (1f - (float)Math.Pow(ks[r], n)); norms[r] = (1f - ks[r]) / (1f + ks[r]); }
            V k = Of(ks), norm = Of(norms), plus = V.Zero, minus = V.Zero;
            for (int i = 0; i < n; i++) plus = plus * k + Of(v + i * 8);
            for (int i = n - 1; i >= 0; i--) minus = minus * k + Of(v + i * 8);
            plus *= Of(wholes); minus *= Of(wholes);
            for (int i = 0; i < n; i++) { plus = plus * k + Of(v + i * 8); Into(ahead + i * 8, plus); }
            for (int i = n - 1; i >= 0; i--) { V one = Of(v + i * 8); minus = minus * k + one; Into(v + i * 8, (Of(ahead + i * 8) + minus - one) * norm); }
        }

        // ---- where the air came from (Carry.Paths, Carry.cs) -------------------------------------------------------------

        // For a row far enough from the poles; those within twelve degrees of one go by the plain form.
        private static void PathsWide(float[] windE, float[] windN, float radius, float dt, float[] fromX, float[] fromY, int y0, int y1)
        {
            float perRow = dt / radius / Step;
            float* hand = stackalloc float[8 * 12];
            int* ixs = (int*)hand, iys = (int*)(hand + 8);
            float* e00 = hand + 16, e10 = hand + 24, e01 = hand + 32, e11 = hand + 40, n00 = hand + 48, n10 = hand + 56, n01 = hand + 64, n11 = hand + 72, ca = hand + 80, cb = hand + 88;
            float* columns = stackalloc float[W];
            for (int x = 0; x < W; x++) columns[x] = x;
            V half = new V(0.5f), one = V.One, far = new V(4096f), vPerRow = new V(perRow);
            Which far1 = new Which(4096), last = new Which(H - 2);
            fixed (float* we = windE, wn = windN, px = fromX, py = fromY, cos = Cos)
                for (int y = y0; y < y1; y++)
                {
                    float c = cos[y];
                    if (c < 0.2f) { Carry.Paths(windE, windN, radius, dt, fromX, fromY, y, y + 1); continue; }
                    V vY = new V(y), vPerColumn = new V(perRow / c);
                    for (int x = 0; x < W; x += 8)
                    {
                        int at = x + y * W;
                        V column = Of(columns + x), hx = column - Of(we + at) * vPerColumn * half, hy = vY + Of(wn + at) * vPerRow * half;
                        Which ix = Vector.ConvertToInt32(hx + far) - far1, iy = Vector.Min(Vector.Max(Vector.ConvertToInt32(hy), Which.Zero), last);
                        V fx = hx - Vector.ConvertToSingle(ix), fy = hy - Vector.ConvertToSingle(iy);
                        *(Which*)ixs = ix; *(Which*)iys = iy;
                        for (int n = 0; n < 8; n++)
                        {
                            int xa = ixs[n] & (W - 1), xb = (ixs[n] + 1) & (W - 1), row = iys[n];
                            float* ea = we + row * W, eb = ea + W, na = wn + row * W, nb = na + W;
                            e00[n] = ea[xa]; e10[n] = ea[xb]; e01[n] = eb[xa]; e11[n] = eb[xb];
                            n00[n] = na[xa]; n10[n] = na[xb]; n01[n] = nb[xa]; n11[n] = nb[xb];
                            ca[n] = cos[row]; cb[n] = cos[row + 1];
                        }

                        V w00 = (one - fx) * (one - fy), w10 = fx * (one - fy), w01 = (one - fx) * fy, w11 = fx * fy;
                        V ve = Of(e00) * w00 + Of(e10) * w10 + Of(e01) * w01 + Of(e11) * w11;
                        V vn = Of(n00) * w00 + Of(n10) * w10 + Of(n01) * w01 + Of(n11) * w11;
                        V cm = Of(ca) + (Of(cb) - Of(ca)) * fy;
                        Into(px + at, column - ve * vPerRow / cm);
                        Into(py + at, vY + vn * vPerRow);
                    }
                }
        }

        // ---- carrying three fields at once (Carry.Cubic, Carry.cs) -----------------------------------------------------

        // The three fields that are carried lie here side by side, cell by cell: warmth, water, chill and nothing. So the sixteen cells
        // round a place are sixteen readings and not forty-eight, and how much each counts for is worked out once.
        // (Laid out afresh at the first step after the fields were kept; and a model put back from a kept state has none yet.)
        private float[] _side;

        private void SideBySide(int y0, int y1)
        {
            fixed (float* to = _side, warm = WarmKept, damp = DampKept, chill = ChillKept)
                for (int i = y0 * W, end = y1 * W; i < end; i++)
                {
                    float* at = to + i * 4;
                    at[0] = warm[i]; at[1] = damp[i]; at[2] = chill[i]; at[3] = 0f;
                }
        }

        private static int Past(int y, out int turn)
        {
            turn = 0;
            if (y < 0) { y = -1 - y; turn = W / 2; }
            else if (y >= H) { y = 2 * H - 1 - y; turn = W / 2; }
            return y;
        }

        // Cubic for the three of them, and what has been put in since added to each, as Advance does.
        private void CarryWide(int y0, int y1)
        {
            const int m = W - 1;
            fixed (float* side = _side, px = _fromX, py = _fromY, warm = Warm, damp = Damp, chill = Chill, warmSince = WarmSince, dampSince = DampSince, chillSince = ChillSince)
            {
                Vector4* f = (Vector4*)side;
                for (int at = y0 * W, end = y1 * W; at < end; at++)
                {
                    float sx = px[at], sy = py[at];
                    int ix = (int)(sx + 4096f) - 4096, iy = (int)(sy + 4096f) - 4096;
                    float fx = sx - ix, fy = sy - iy;
                    int b0 = ix & m, a0 = (b0 - 1) & m, c0 = (b0 + 1) & m, d0 = (b0 + 2) & m;
                    float gx = 1f - fx, gy = 1f - fy;
                    float wx0 = -fx * gx * (gx + 1f) * (1f / 6f), wx1 = (fx + 1f) * gx * (gx + 1f) * 0.5f, wx2 = (fx + 1f) * fx * (gx + 1f) * 0.5f, wx3 = -(fx + 1f) * fx * gx * (1f / 6f);
                    float wy0 = -fy * gy * (gy + 1f) * (1f / 6f), wy1 = (fy + 1f) * gy * (gy + 1f) * 0.5f, wy2 = (fy + 1f) * fy * (gy + 1f) * 0.5f, wy3 = -(fy + 1f) * fy * gy * (1f / 6f);
                    Vector4 p, q, r, s, v;
                    if (iy >= 1 && iy < H - 2)
                    {
                        Vector4* rb = f + iy * W, ra = rb - W, rc = rb + W, rd = rc + W;
                        p = rb[b0]; q = rb[c0]; r = rc[b0]; s = rc[c0];
                        v = (ra[a0] * wx0 + ra[b0] * wx1 + ra[c0] * wx2 + ra[d0] * wx3) * wy0 + (rb[a0] * wx0 + p * wx1 + q * wx2 + rb[d0] * wx3) * wy1
                            + (rc[a0] * wx0 + r * wx1 + s * wx2 + rc[d0] * wx3) * wy2 + (rd[a0] * wx0 + rd[b0] * wx1 + rd[c0] * wx2 + rd[d0] * wx3) * wy3;
                    }
                    else
                    {
                        Vector4* ra = f + Past(iy - 1, out int ta) * W, rb = f + Past(iy, out int tb) * W, rc = f + Past(iy + 1, out int tc) * W, rd = f + Past(iy + 2, out int td) * W;
                        p = rb[(b0 + tb) & m]; q = rb[(c0 + tb) & m]; r = rc[(b0 + tc) & m]; s = rc[(c0 + tc) & m];
                        v = (ra[(a0 + ta) & m] * wx0 + ra[(b0 + ta) & m] * wx1 + ra[(c0 + ta) & m] * wx2 + ra[(d0 + ta) & m] * wx3) * wy0 + (rb[(a0 + tb) & m] * wx0 + p * wx1 + q * wx2 + rb[(d0 + tb) & m] * wx3) * wy1
                            + (rc[(a0 + tc) & m] * wx0 + r * wx1 + s * wx2 + rc[(d0 + tc) & m] * wx3) * wy2 + (rd[(a0 + td) & m] * wx0 + rd[(b0 + td) & m] * wx1 + rd[(c0 + td) & m] * wx2 + rd[(d0 + td) & m] * wx3) * wy3;
                    }

                    Vector4 lo = Vector4.Min(Vector4.Min(p, q), Vector4.Min(r, s)), hi = Vector4.Max(Vector4.Max(p, q), Vector4.Max(r, s));
                    v = Vector4.Min(Vector4.Max(v, lo), hi);
                    float w1 = v.Y + dampSince[at], w2 = v.Z + chillSince[at];
                    warm[at] = v.X + warmSince[at]; damp[at] = w1 < 0.05f ? 0.05f : w1; chill[at] = w2 < 0f ? 0f : w2;
                }
            }
        }
    }
}
