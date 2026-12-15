using System;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    /// <summary>
    /// Carrying a field along a wind on the fine map. First the paths: for each cell, the place its air was a step ago
    /// (worked out once and shared by every field the same wind carries). Then each field is read at those places.
    /// </summary>
    internal static class Carry
    {
        /// <summary>
        /// Where the air now at each cell was `dt` seconds ago, in cells (column, row; a row past a pole is on its other
        /// side). Half a step is taken back along the wind here, the wind is read again there, and the whole step is taken
        /// back from here with that wind: so a path round a low curves as the air does.
        /// </summary>
        public static unsafe void Paths(float[] windE, float[] windN, float radius, float dt, float[] fromX, float[] fromY, int y0, int y1)
        {
            float perRow = dt / radius / Step;          // cells north or south for a metre a second
            fixed (float* we = windE, wn = windN, px = fromX, py = fromY, cos = Cos)
            {
                for (int y = y0; y < y1; y++)
                {
                    float c = cos[y];
                    if (c < 0.2f)       // within twelve degrees of a pole: by directions, since columns crowd together there
                    {
                        for (int x = 0; x < W; x++)
                        {
                            int at = x + y * W;
                            Vector3 here = Way(x, y), e, n;
                            Axes(here, out e, out n);
                            Vector3 half = Vector3.Normalize(here - (e * we[at] + n * wn[at]) * (0.5f * dt / radius));
                            Place(half, W, H, out float hx, out float hy);
                            float ve = At(windE, W, H, hx, hy), vn = At(windN, W, H, hx, hy);
                            // (Read between cells whose own east and north point differently: near enough, but for the last row or two.)
                            Axes(half, out e, out n);
                            Vector3 was = Vector3.Normalize(here - (e * ve + n * vn) * (dt / radius));
                            Place(was, W, H, out float qx, out float qy);
                            px[at] = qx; py[at] = qy;
                        }
                        continue;
                    }

                    float perColumn = perRow / c;
                    for (int x = 0; x < W; x++)
                    {
                        int at = x + y * W;
                        float hx = x - we[at] * perColumn * 0.5f, hy = y + wn[at] * perRow * 0.5f;      // rows run from north to south
                        int ix = (int)(hx + 4096f) - 4096, iy = (int)hy;
                        if (iy < 0) iy = 0; else if (iy > H - 2) iy = H - 2;
                        float fx = hx - ix, fy = hy - iy;
                        int xa = ix & (W - 1), xb = (ix + 1) & (W - 1), ra = iy * W, rb = ra + W;
                        float w00 = (1f - fx) * (1f - fy), w10 = fx * (1f - fy), w01 = (1f - fx) * fy, w11 = fx * fy;
                        float ve = we[xa + ra] * w00 + we[xb + ra] * w10 + we[xa + rb] * w01 + we[xb + rb] * w11;
                        float vn = wn[xa + ra] * w00 + wn[xb + ra] * w10 + wn[xa + rb] * w01 + wn[xb + rb] * w11;
                        float cm = cos[iy] + (cos[iy + 1] - cos[iy]) * fy;
                        px[at] = x - ve * perRow / cm;
                        py[at] = y + vn * perRow;
                    }
                }
            }
        }

        // The row and the half turn for a row number that may lie past a pole.
        private static int Over(int y, out int turn)
        {
            turn = 0;
            if (y < 0) { y = -1 - y; turn = W / 2; }
            else if (y >= H) { y = 2 * H - 1 - y; turn = W / 2; }
            return y;
        }

        /// <summary>
        /// The field read at the places the air came from, off a smooth curve through the sixteen cells round each, held
        /// between the least and the most of the nearest four: so nothing is made that was not there.
        /// </summary>
        public static unsafe void Cubic(float[] field, float[] into, float[] fromX, float[] fromY, int y0, int y1)
        {
            fixed (float* f = field, to = into, px = fromX, py = fromY)
            {
                for (int at = y0 * W, end = y1 * W; at < end; at++)
                {
                    float sx = px[at], sy = py[at];
                    int ix = (int)(sx + 4096f) - 4096, iy = (int)(sy + 4096f) - 4096;
                    float fx = sx - ix, fy = sy - iy;
                    int xa, xb, xc, xd; float* ra, rb, rc, rd;
                    xb = ix & (W - 1); xa = (xb - 1) & (W - 1); xc = (xb + 1) & (W - 1); xd = (xb + 2) & (W - 1);
                    if (iy >= 1 && iy < H - 2)
                    {
                        rb = f + iy * W; ra = rb - W; rc = rb + W; rd = rc + W;
                        Read(ra, rb, rc, rd, xa, xb, xc, xd, xa, xb, xc, xd, xa, xb, xc, xd, xa, xb, xc, xd, fx, fy, to + at);
                    }
                    else
                    {
                        int ta, tb, tc, td;
                        ra = f + Over(iy - 1, out ta) * W; rb = f + Over(iy, out tb) * W; rc = f + Over(iy + 1, out tc) * W; rd = f + Over(iy + 2, out td) * W;
                        int m = W - 1;
                        Read(ra, rb, rc, rd, (xa + ta) & m, (xb + ta) & m, (xc + ta) & m, (xd + ta) & m, (xa + tb) & m, (xb + tb) & m, (xc + tb) & m, (xd + tb) & m,
                            (xa + tc) & m, (xb + tc) & m, (xc + tc) & m, (xd + tc) & m, (xa + td) & m, (xb + td) & m, (xc + td) & m, (xd + td) & m, fx, fy, to + at);
                    }
                }
            }
        }

        private static unsafe void Read(float* ra, float* rb, float* rc, float* rd, int a0, int a1, int a2, int a3, int b0, int b1, int b2, int b3,
            int c0, int c1, int c2, int c3, int d0, int d1, int d2, int d3, float fx, float fy, float* to)
        {
            float gx = 1f - fx, gy = 1f - fy;
            // (The curve through four evenly spaced points: Lagrange's.)
            float wx0 = -fx * gx * (gx + 1f) * (1f / 6f), wx1 = (fx + 1f) * gx * (gx + 1f) * 0.5f, wx2 = (fx + 1f) * fx * (gx + 1f) * 0.5f, wx3 = -(fx + 1f) * fx * gx * (1f / 6f);
            float wy0 = -fy * gy * (gy + 1f) * (1f / 6f), wy1 = (fy + 1f) * gy * (gy + 1f) * 0.5f, wy2 = (fy + 1f) * fy * (gy + 1f) * 0.5f, wy3 = -(fy + 1f) * fy * gy * (1f / 6f);
            float p = rb[b1], q = rb[b2], r = rc[c1], s = rc[c2];
            float v = (ra[a0] * wx0 + ra[a1] * wx1 + ra[a2] * wx2 + ra[a3] * wx3) * wy0 + (rb[b0] * wx0 + p * wx1 + q * wx2 + rb[b3] * wx3) * wy1
                + (rc[c0] * wx0 + r * wx1 + s * wx2 + rc[c3] * wx3) * wy2 + (rd[d0] * wx0 + rd[d1] * wx1 + rd[d2] * wx2 + rd[d3] * wx3) * wy3;
            float lo = p < q ? p : q, hi = p < q ? q : p, lo2 = r < s ? r : s, hi2 = r < s ? s : r;
            if (lo2 < lo) lo = lo2; if (hi2 > hi) hi = hi2;
            *to = v < lo ? lo : v > hi ? hi : v;
        }
    }
}
