using System;
using VRageMath;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        private static readonly NearGround.Crest[] RidgeSources = new NearGround.Crest[128 + CrestHistory.Capacity];
        private static readonly CrestHistory DrawnCrests = new CrestHistory();

        // Render-thread cache of confirmed, visible launch points. The survey
        // can move on (or shut down at altitude) without retiring those points.
        // Wind, lighting, view, distance and the near handoff are still live.
        internal sealed class CrestHistory
        {
            internal const int Capacity = 128;
            private readonly NearGround.Crest[] _entries = new NearGround.Crest[Capacity];
            private long _planet;
            private int _revision, _count;

            internal void Clear() => _count = 0;

            internal int Append(NearGround.Crest[] dest, int current, long planet, int revision, Vector3D camera)
            {
                if (_planet != planet || _revision != revision)
                {
                    Clear();
                    _planet = planet;
                    _revision = revision;
                }
                int total = current;
                for (int n = 0; n < _count && total < dest.Length; n++)
                {
                    // Leave the inner kilometre to the live snow survey.
                    if (Vector3D.DistanceSquared(camera, _entries[n].Source) >= 1000.0 * 1000.0)
                        dest[total++] = _entries[n];
                }
                return total;
            }

            internal void Remember(NearGround.Crest crest)
            {
                // The rolling grid reuses site numbers, so match in world space.
                int at = 0;
                while (at < _count && Vector3D.DistanceSquared(_entries[at].Source, crest.Source) > 60.0 * 60.0)
                    at++;
                if (at == _count && _count < Capacity) _count++;
                at = Math.Min(at, Capacity - 1);
                if (at > 0) Array.Copy(_entries, 0, _entries, 1, at);
                _entries[0] = crest;
            }
        }

        // Project a conservative box around the tilted ellipsoid. A near-plane
        // crossing must never discard a visible tile. Each mask word is an
        // exact 16-bit integer in a float, including the last bit of slot 63.
        private static float Extent(Vector3 axis, Vector3 a, Vector3 b, Vector3 c)
        {
            return Math.Abs(Vector3.Dot(axis, a)) + Math.Abs(Vector3.Dot(axis, b)) + Math.Abs(Vector3.Dot(axis, c));
        }

        private static int Edge(float p, float near, float far, float lens, int side, bool low)
        {
            float z = (p < 0f) == low ? near : far;
            float tile = 0.5f * side * (1f + p / (z * lens));
            return (int)Math.Floor(MathHelper.Clamp(tile, -2f, side + 2f)) + (low ? -1 : 1);
        }

        internal static bool BinRidge(Vector4[] rows, int index, Vector3 centre, Vector3 a, Vector3 b, Vector3 c,
            Vector3 right, Vector3 up, Vector3 back, float lensX, float lensY)
        {
            float z = -Vector3.Dot(centre, back), dz = Extent(back, a, b, c);
            if (z + dz <= 0f) return false;
            float near = Math.Max(z - dz, 0.001f), far = Math.Max(z + dz, near);
            float x = Vector3.Dot(centre, right), dx = Extent(right, a, b, c);
            float y = -Vector3.Dot(centre, up), dy = Extent(up, a, b, c);
            int left = Math.Max(0, Edge(x - dx, near, far, lensX, 64, true));
            int top = Math.Max(0, Edge(y - dy, near, far, lensY, 36, true));
            int last = Math.Min(63, Edge(x + dx, near, far, lensX, 64, false));
            int bottom = Math.Min(35, Edge(y + dy, near, far, lensY, 36, false));
            if (left > last || top > bottom) return false;
            float bit = 1 << (index & 15);
            for (int j = top; j <= bottom; j++)
                for (int i = left; i <= last; i++)
                {
                    ref Vector4 mask = ref rows[(j + 2) * 64 + i];
                    switch (index >> 4)
                    {
                        case 0: mask.X += bit; break;
                        case 1: mask.Y += bit; break;
                        case 2: mask.Z += bit; break;
                        case 3: mask.W += bit; break;
                    }
                }
            return true;
        }
    }
}
