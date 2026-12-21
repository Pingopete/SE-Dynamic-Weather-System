using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The shape of the model's two maps and the sums every part does on them: where each cell lies on the planet, a
    /// coarse field spread over the fine map, the mean of a fine field over coarse cells, smoothing over a distance on
    /// the ground (the same in every direction, at the poles as at the equator), and carrying a field along a wind.
    ///
    /// Rows run from the map's north (the planet's +Y) to its south, columns round by longitude, as the maps the
    /// drawing gets always have. East, North and outward are NOT a right-handed set on this map: outward x East =
    /// -North and outward x North = +East. Every sum that turns a vector goes by that.
    /// </summary>
    internal static class Globe
    {
        public const int W = 512, H = 256, N = W * H;          // fine
        public const int CW = 128, CH = 64, CN = CW * CH;      // coarse: four fine cells to one each way
        public const int Ratio = 4;
        public const float Step = (float)(Math.PI / H);        // radians from one fine row to the next, and one column to the next at the equator
        public const float CStep = (float)(Math.PI / CH);

        public static readonly float[] Lat = new float[H], Sin = new float[H], Cos = new float[H], SinLon = new float[W], CosLon = new float[W];
        public static readonly float[] CLat = new float[CH], CSin = new float[CH], CCos = new float[CH], CSinLon = new float[CW], CCosLon = new float[CW];

        static Globe()
        {
            for (int y = 0; y < H; y++) { double a = (0.5 - (y + 0.5) / H) * Math.PI; Lat[y] = (float)a; Sin[y] = (float)Math.Sin(a); Cos[y] = (float)Math.Cos(a); }
            for (int x = 0; x < W; x++) { double a = (x + 0.5) / W * Math.PI * 2.0 - Math.PI; SinLon[x] = (float)Math.Sin(a); CosLon[x] = (float)Math.Cos(a); }
            for (int y = 0; y < CH; y++) { double a = (0.5 - (y + 0.5) / CH) * Math.PI; CLat[y] = (float)a; CSin[y] = (float)Math.Sin(a); CCos[y] = (float)Math.Cos(a); }
            for (int x = 0; x < CW; x++) { double a = (x + 0.5) / CW * Math.PI * 2.0 - Math.PI; CSinLon[x] = (float)Math.Sin(a); CCosLon[x] = (float)Math.Cos(a); }
            // the weights of a smooth (cubic B-spline) spread from the coarse map to the fine one, for the four places a fine cell can have in its coarse cell
            for (int k = 0; k < 4; k++)
            {
                double f = (k + 0.5) / 4 - 0.5; f = f < 0 ? f + 1 : f;
                double g = 1 - f;
                Spline[k * 4] = (float)(g * g * g / 6); Spline[k * 4 + 1] = (float)((3 * f * f * f - 6 * f * f + 4) / 6);
                Spline[k * 4 + 2] = (float)((3 * g * g * g - 6 * g * g + 4) / 6); Spline[k * 4 + 3] = (float)(f * f * f / 6);
            }
        }

        private static readonly float[] Spline = new float[16];

        public static Vector3 Way(int x, int y) { return new Vector3(Cos[y] * CosLon[x], Sin[y], Cos[y] * SinLon[x]); }
        public static Vector3 CWay(int x, int y) { return new Vector3(CCos[y] * CCosLon[x], CSin[y], CCos[y] * CSinLon[x]); }

        /// <summary>East and north at a direction (any east at the very pole).</summary>
        public static void Axes(Vector3 way, out Vector3 east, out Vector3 north)
        {
            float c = (float)Math.Sqrt(way.X * way.X + way.Z * way.Z);
            float cl = c > 1e-6f ? way.X / c : 1f, sl = c > 1e-6f ? way.Z / c : 0f;
            east = new Vector3(-sl, 0f, cl);
            north = new Vector3(-way.Y * cl, c, -way.Y * sl);
        }

        /// <summary>The place of a direction on a map of so many columns and rows, in cells, the middle of the first cell being 0.</summary>
        public static void Place(Vector3 way, int wide, int tall, out float x, out float y)
        {
            float lat = (float)Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)), lon = (float)Math.Atan2(way.Z, way.X);
            x = (lon + MathHelper.Pi) / MathHelper.TwoPi * wide - 0.5f;
            y = (0.5f - lat / MathHelper.Pi) * tall - 0.5f;
        }

        /// <summary>A field at a place between cells, evened between the nearest four. Past a pole it is read on the other side of it.</summary>
        public static float At(float[] field, int wide, int tall, float x, float y)
        {
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            float fx = x - x0, fy = y - y0;
            float a = Cell(field, wide, tall, x0, y0), b = Cell(field, wide, tall, x0 + 1, y0), c = Cell(field, wide, tall, x0, y0 + 1), d = Cell(field, wide, tall, x0 + 1, y0 + 1);
            return (a + (b - a) * fx) * (1f - fy) + (c + (d - c) * fx) * fy;
        }

        public static float Cell(float[] field, int wide, int tall, int x, int y)
        {
            if (y < 0) { y = -1 - y; x += wide / 2; }
            else if (y >= tall) { y = 2 * tall - 1 - y; x += wide / 2; }
            x %= wide; if (x < 0) x += wide;
            return field[x + y * wide];
        }

        public static float At(float[] field, int wide, int tall, Vector3 way)
        {
            Place(way, wide, tall, out float x, out float y);
            return At(field, wide, tall, x, y);
        }

        // ---- coarse to fine and back ------------------------------------------------------------------------------

        [ThreadStatic] private static float[] _spread;

        /// <summary>
        /// A coarse field spread smoothly over the fine map (a cubic B-spline: its slope has no creases, so a wind worked
        /// out from it has none). It evens the field out by a little (about half a coarse cell).
        /// </summary>
        public static unsafe void Spread(float[] coarse, float[] fine, bool windComponent = false)
        {
            float[] rows = _spread ?? (_spread = new float[(CH + 4) * W]);
            fixed (float* from = coarse, mid = rows, to = fine, w = Spline)
            {
                // along the rows, with two rows past each pole taken from the other side
                for (int cy = -2; cy < CH + 2; cy++)
                {
                    int sy = cy < 0 ? -1 - cy : cy >= CH ? 2 * CH - 1 - cy : cy, turn = sy == cy ? 0 : CW / 2;
                    float* s = from + sy * CW, t = mid + (cy + 2) * W;
                    for (int x = 0; x < W; x++)
                    {
                        int k = x & 3, b = (x >> 2) + (k < 2 ? -1 : 0);
                        float* q = w + k * 4;
                        t[x] = s[(b - 1 + turn) & (CW - 1)] * q[0] + s[(b + turn) & (CW - 1)] * q[1] + s[(b + 1 + turn) & (CW - 1)] * q[2] + s[(b + 2 + turn) & (CW - 1)] * q[3];
                    }
                    // Beyond either pole the half-turn in longitude reverses
                    // both local horizontal axes. Scalars keep their sign.
                    if (windComponent && turn != 0)
                        for (int x = 0; x < W; x++) t[x] = -t[x];
                }
                for (int y = 0; y < H; y++)
                {
                    int k = y & 3, b = (y >> 2) + (k < 2 ? -1 : 0);
                    float* q = w + k * 4;
                    float* r0 = mid + (b - 1 + 2) * W, r1 = r0 + W, r2 = r1 + W, r3 = r2 + W, t = to + y * W;
                    float q0 = q[0], q1 = q[1], q2 = q[2], q3 = q[3];
                    for (int x = 0; x < W; x++)
                        t[x] = r0[x] * q0 + r1[x] * q1 + r2[x] * q2 + r3[x] * q3;
                }
            }
        }

        /// <summary>The mean of a fine field over each coarse cell.</summary>
        public static unsafe void Mean(float[] fine, float[] coarse)
        {
            fixed (float* from = fine, to = coarse)
            {
                for (int cy = 0; cy < CH; cy++)
                {
                    float* a = from + cy * 4 * W, b = a + W, c = b + W, d = c + W, t = to + cy * CW;
                    for (int cx = 0; cx < CW; cx++, a += 4, b += 4, c += 4, d += 4)
                        t[cx] = (a[0] + a[1] + a[2] + a[3] + b[0] + b[1] + b[2] + b[3] + c[0] + c[1] + c[2] + c[3] + d[0] + d[1] + d[2] + d[3]) * 0.0625f;
                }
            }
        }

        // ---- smoothing over a distance -----------------------------------------------------------------------------

        /// <summary>
        /// Evens a field out over about `reach` radians on the ground: each pass is a two-sided fading average along the
        /// rows and then along the meridians, straight over the poles. Two passes are close to a bell curve of spread
        /// reach. Near a pole the same distance is many columns, and the average there runs right round.
        /// </summary>
        public static unsafe void Smooth(float[] field, int wide, int tall, float[] cos, float reach, int passes)
        {
            float step = (float)(Math.PI / tall);
            // A two-sided fading average exp(-d/l) has spread l x sqrt(2); so many passes of it, sqrt(2 x passes) x l.
            float l = reach / (float)Math.Sqrt(2.0 * passes);
            float ky = (float)Math.Exp(-step / l);
            fixed (float* f = field)
            {
                for (int n = 0; n < passes; n++)
                {
                    for (int y = 0; y < tall; y++)
                    {
                        float k = (float)Math.Exp(-step * Math.Max(cos[y], 1e-3f) / l);
                        Ring(f + y * wide, wide, k);
                    }
                    // Each pair of opposite meridians is one ring over both poles.
                    float* ring = stackalloc float[tall * 2];
                    for (int x = 0; x < wide / 2; x++)
                    {
                        float* a = f + x, b = f + x + wide / 2;
                        for (int y = 0; y < tall; y++) { ring[y] = a[y * wide]; ring[2 * tall - 1 - y] = b[y * wide]; }
                        Ring(ring, tall * 2, ky);
                        for (int y = 0; y < tall; y++) { a[y * wide] = ring[y]; b[y * wide] = ring[2 * tall - 1 - y]; }
                    }
                }
            }
        }

        // One closed ring of numbers, each replaced by the average of all of them, weighted by k to the power of how many
        // places off they are (round the ring as many times as it takes).
        private static unsafe void Ring(float* v, int n, float k)
        {
            float* ahead = stackalloc float[n];
            float whole = 1f / (1f - (float)Math.Pow(k, n)), norm = (1f - k) / (1f + k);
            float plus = 0f, minus = 0f;
            for (int i = 0; i < n; i++) plus = plus * k + v[i];
            for (int i = n - 1; i >= 0; i--) minus = minus * k + v[i];
            plus *= whole;      // what has come along from behind, at the last place: which is the one before the first
            minus *= whole;     // what comes back from ahead, at the first place: which is the one after the last
            for (int i = 0; i < n; i++) { plus = plus * k + v[i]; ahead[i] = plus; }
            for (int i = n - 1; i >= 0; i--) { minus = minus * k + v[i]; v[i] = (ahead[i] + minus - v[i]) * norm; }
        }
    }
}
