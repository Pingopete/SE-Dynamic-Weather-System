using System;
using VRageMath;

namespace WeatherSurfaces
{
    // A short terrain profile along the horizontal wind. Both slopes sample the
    // same surveyed heights as the snow. The distant sample can shelter a flat
    // patch just past a ridge. The last sample distinguishes a crest from a ramp.
    internal readonly struct WindExposure
    {
        private const int Side = NearGround.Side;
        internal const float MaxGain = 0.42f;
        private readonly Vector2 _flow;
        private readonly Tap _up, _far, _down;

        internal WindExposure(Vector2 flow)
        {
            _flow = flow;
            _up = new Tap(flow * -4f);
            _far = new Tap(flow * -12f);
            _down = new Tap(flow * 4f);
        }

        // A turn of about two degrees moves the longest probe less than half a cell.
        public bool Turned(Vector2 flow) => (flow - _flow).LengthSquared() > 0.0012f;

        public float At(Vector4[] grid, int n)
        {
            float h = grid[n].X;
            if (h <= NearGround.Unknown * 0.5f)
                return 0f;
            int i = n % Side, j = n / Side;
            float near = _up.Rise(grid, i, j, h) / (4f * NearGround.Cell);
            float far = _far.Rise(grid, i, j, h) / (12f * NearGround.Cell);
            float behind = _down.Rise(grid, i, j, h) / (4f * NearGround.Cell);
            return Gain(near, far, behind);
        }

        public static float Gain(float near, float far, float behind)
        {
            // The wind strengthens on a rising approach, most where the ground
            // falls away on the other side. A higher upwind obstacle takes priority.
            float rise = MathHelper.Clamp(near + far, 0f, 1f);
            float crest = MathHelper.Clamp(2f * behind, 0f, rise);
            float lee = MathHelper.Clamp(-2f * Math.Min(near, far), 0f, 1f);
            return (0.25f * rise + (MaxGain - 0.25f) * crest) * (1f - lee) - 0.5f * lee;
        }

        private readonly struct Tap
        {
            private readonly int _x, _y;
            private readonly float _u, _v;

            public Tap(Vector2 offset)
            {
                _x = (int)Math.Floor(offset.X);
                _y = (int)Math.Floor(offset.Y);
                _u = offset.X - _x;
                _v = offset.Y - _y;
            }

            // Bilinear at the same fractional offset at each cell. Outside the
            // survey, or while it fills, a missing probe is neutral.
            public float Rise(Vector4[] grid, int x, int y, float here)
            {
                x += _x;
                y += _y;
                if ((uint)x >= Side - 1 || (uint)y >= Side - 1)
                    return 0f;
                int a = y * Side + x;
                float p = grid[a].X, q = grid[a + 1].X, r = grid[a + Side].X, s = grid[a + Side + 1].X;
                if (Math.Min(Math.Min(p, q), Math.Min(r, s)) <= NearGround.Unknown * 0.5f)
                    return 0f;
                return here - MathHelper.Lerp(MathHelper.Lerp(p, q, _u), MathHelper.Lerp(r, s, _u), _v);
            }
        }
    }
}
