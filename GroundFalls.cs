using System;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        /// <summary>
        /// What comes down on the ground anywhere on the planet, as it is drawn coming down: the rain and snow that land
        /// under the cloud's curtains and not under the cloud, since the wind leaves them behind as they fall.
        ///
        /// It is the sum that says how hard it rains where the camera is (FallsAt, in Sky.cs), done on a copy of the
        /// weather's maps, so that the ground record can ask about every cell of the planet: the two looks that took a
        /// thousand cells each are gone through once, beforehand, for all of them. It has no camera in it. What is only
        /// known near the camera (the card's own answer, the sheets the gusts make of a curtain) is left out, so ground is
        /// wetted by one rule wherever it is and whoever is there.
        ///
        /// One thread at a time.
        ///
        /// (This is the old cloud's rain, and is not asked where the new weather's cloud is the one drawn: GroundRecord.Asks.)
        /// </summary>
        internal sealed class GroundFalls
        {
            private const int Wide = WeatherMap.FineW, Tall = WeatherMap.FineH, Cells4 = Wide * Tall * 4;
            private readonly byte[] _maps = new byte[Cells4 * 3];
            private Vector4[] _near = new Vector4[0], _far = new Vector4[0];       // the second map averaged over the blocks it is read in: the smaller, then the larger
            private int _nearBlock, _farBlock;
            private Maps _look;
            private Resolved _use;
            private byte[] _puff;
            private float _drift, _low;

            private struct Maps : IMaps
            {
                public GroundFalls Of;

                public Vector4 Map(float u, float v, int plane) => Of.MapAt(u, v, plane);
                public Vector4 Lift(float u, float v, int block) => block <= 4 ? Of.LiftAt(Of._near, Of._nearBlock, u, v) : Of.LiftAt(Of._far, Of._farBlock, u, v);
            }

            /// <summary>For the check of the ground record: what comes down at a place, in place of what is drawn. Null in the game.</summary>
            internal static Func<Vector3, float> Pretend;

            /// <summary>Takes up the weather as it is being drawn now. False: there is none to go by (the sky has not been drawn yet, or its noise is not made).</summary>
            public bool Take(Resolved use)
            {
                if (Pretend != null)
                    return true;
                Task<byte[]> making = _puffMaking;
                if (!RainPlanet(out _, out _low) || making == null || making.Status != TaskStatus.RanToCompletion)
                    return false;

                // (The maps are slid along a little every frame by the thread that draws. A copy caught in the middle of that
                // has some of its cells a frame older than others, which is nothing to see.)
                System.Buffer.BlockCopy(Cells, 0, _maps, 0, _maps.Length);
                _use = use;
                _puff = making.Result;
                _drift = (float)Sky._drift;
                _look = new Maps { Of = this };
                _nearBlock = Math.Max(4 >> use.Planet.MapFiner, 1);
                _farBlock = Math.Max(16 >> use.Planet.MapFiner, 1);
                Blocks(ref _near, _nearBlock);
                Blocks(ref _far, _farBlock);
                return true;
            }

            /// <summary>How hard it comes down on the ground in a direction from the planet's middle, 0 to 1, rain or snow.</summary>
            public float On(Vector3 way)
            {
                if (Pretend != null)
                    return Pretend(way);
                float u = (float)(Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5), v = (float)(0.5 - Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / Math.PI);
                float ground = _low + LiftAt(_near, _nearBlock, u, v).X * WeatherMap.GroundLift;
                return Sat(FallsAt(_look, _use, _puff, way * ground, _low, _drift, out _, out _) * _use.PrecipDensity);
            }

            // (As Sky.MapAt reads the map that is drawn.)
            private Vector4 MapAt(float u, float v, int plane)
            {
                int start = plane * Cells4;
                float x = u * Wide - 0.5f, y = v * Tall - 0.5f;
                // (Written so that what is not a number comes to nought too: MathHelper.Clamp lets it through, and the bytes are read by
                // a pointer, where nobody could catch it. Across it does no harm: whatever whole number comes of it is brought into the row.)
                y = y > 0f ? Math.Min(y, Tall - 1.001f) : 0f;
                int x0 = (int)Math.Floor(x), y0 = (int)y;
                float fx = x - x0, fy = y - y0;
                int xa = ((x0 % Wide) + Wide) % Wide, xb = (xa + 1) % Wide, top = start + y0 * Wide * 4, under = top + Wide * 4;
                float a = (1f - fx) * (1f - fy) / 255f, b = fx * (1f - fy) / 255f, c = (1f - fx) * fy / 255f, d = fx * fy / 255f;
                fixed (byte* from = _maps)
                {
                    byte* p = from + top + xa * 4, q = from + top + xb * 4, r = from + under + xa * 4, s = from + under + xb * 4;
                    return new Vector4(p[0] * a + q[0] * b + r[0] * c + s[0] * d, p[1] * a + q[1] * b + r[1] * c + s[1] * d,
                        p[2] * a + q[2] * b + r[2] * c + s[2] * d, p[3] * a + q[3] * b + r[3] * c + s[3] * d);
                }
            }

            // (As Sky.LiftEased: between the averages of four blocks, eased from one to the next.)
            private Vector4 LiftAt(Vector4[] blocks, int block, float u, float v)
            {
                int wide = Wide / block, tall = Tall / block;
                float x = u * wide - 0.5f, y = v * tall - 0.5f;
                int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
                float fx = x - x0, fy = y - y0;
                fx = fx * fx * (3f - 2f * fx);
                fy = fy * fy * (3f - 2f * fy);
                int xa = ((x0 % wide) + wide) % wide, xb = (xa + 1) % wide;
                int top = Math.Min(Math.Max(y0, 0), tall - 1) * wide, under = Math.Min(Math.Max(y0 + 1, 0), tall - 1) * wide;
                return (blocks[top + xa] * (1f - fx) + blocks[top + xb] * fx) * (1f - fy) + (blocks[under + xa] * (1f - fx) + blocks[under + xb] * fx) * fy;
            }

            private void Blocks(ref Vector4[] into, int block)
            {
                int wide = Wide / block, tall = Tall / block;
                if (into.Length != wide * tall)
                    into = new Vector4[wide * tall];
                float share = 1f / (block * block * 255f);
                fixed (byte* from = _maps)
                {
                    for (int j = 0; j < tall; j++)
                    for (int i = 0; i < wide; i++)
                    {
                        int a = 0, b = 0, c = 0, d = 0;
                        for (int n = 0; n < block; n++)
                        {
                            byte* p = from + Cells4 + (i * block + (j * block + n) * Wide) * 4;
                            for (int m = 0; m < block; m++, p += 4)
                            {
                                a += p[0];
                                b += p[1];
                                c += p[2];
                                d += p[3];
                            }
                        }

                        into[i + j * wide] = new Vector4(a * share, b * share, c * share, d * share);
                    }
                }
            }
        }
    }
}
