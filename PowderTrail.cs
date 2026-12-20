using System;
using VRageMath;

namespace WeatherSurfaces
{
    // Material available to each passing parcel of air. The gust and the
    // small billows move with that parcel. The shaders still evaluate both at
    // full precision. This grid remembers only how much powder it passed over.
    internal sealed class PowderTrail
    {
        private const int Side = NearGround.Side;
        private const float Cell = NearGround.Cell;
        private float[] _air = new float[Side * Side], _next = new float[Side * Side];
        private int _x, _y;
        private Vector3D _drift;
        private double _time = double.NaN;
        public bool Active { get; private set; }

        public void Clear()
        {
            Active = false;
            _time = double.NaN;
        }

        public bool Step(Vector4[] ground, bool supply, int x, int y, Vector3 east, Vector3 north,
                         Vector3D drift, double seconds, float wind, float threshold, float strength, Vector3D anchor,
                         float maxGain = WindExposure.MaxGain)
        {
            bool had = Active;
            if (wind * (1f + maxGain) * (1f + strength) <= threshold || (!supply && !had))
            {
                Clear();
                return had;
            }

            // Backtrace through the previous grid, including any whole-cell shift
            // of the survey. A camera move is never part of the wind.
            double dt = seconds - _time;
            Vector3 moved = (Vector3)(drift - _drift);
            if (x == _x && y == _y && dt >= 0 && dt < 0.25 && moved.LengthSquared() < Cell * Cell / 16f)
                return false;

            float left = x - _x - Vector3.Dot(moved, east) / Cell;
            float down = y - _y - Vector3.Dot(moved, north) / Cell;
            // Thins to about a third in 1.5 weather seconds. Beyond three
            // lifetimes the residue is below the renderer's 5% cutoff.
            bool carry = had && dt >= 0 && dt < 4.5 && Math.Abs(left) < Side && Math.Abs(down) < Side;
            float keep = carry ? (float)Math.Exp(-dt / 1.5) : 0f;
            int dx = carry ? (int)Math.Floor(left) : 0, dy = carry ? (int)Math.Floor(down) : 0;
            float u = left - dx, v = down - dy;
            // A lull can pass over fresh powder without picking any up. Only
            // sample the field if a lull and a gust could straddle the threshold.
            float minimum = Gusts.Speed(wind, -1f, strength), maximum = Gusts.Speed(wind, 1f, strength);
            Vector3 origin = Gusts.Wrapped(anchor - drift, Gusts.Wrap);
            Vector3 up = Vector3.Cross(north, east);
            bool any = false, changed = false;
            for (int j = 0; j < Side; j++)
            {
                Vector3 first = origin + north * ((y + j - Side * 0.5f + 0.5f) * Cell);
                int row = j + dy;
                bool inside = carry && row >= 0 && row < Side - 1;
                for (int i = 0; i < Side; i++)
                {
                    int n = j * Side + i;
                    // Only measured terrain can emit. Advection below is independent
                    // of this test so detached powder may cross bare ground.
                    float lifted = supply && ground[n].X > NearGround.Unknown * 0.5f ? ground[n].Y : 0f;
                    if (lifted > 0f)
                    {
                        float gain = ground[n].Z, scale = 1f + gain;
                        if (maximum * scale <= threshold)
                            lifted = 0f;
                        else if (minimum * scale <= threshold)
                        {
                            Vector3 p = first + east * ((x + i - Side * 0.5f + 0.5f) * Cell) + up * ground[n].X;
                            if (Gusts.Speed(wind * scale, Gusts.LocalSignal(p, gain), strength) <= threshold)
                                lifted = 0f;
                        }
                    }
                    int column = i + dx;
                    if (inside && column >= 0 && column < Side - 1 && lifted < keep && ground[n].X > NearGround.Unknown * 0.5f)
                    {
                        int a = row * Side + column;
                        float r = MathHelper.Lerp(_air[a], _air[a + 1], u);
                        float s = MathHelper.Lerp(_air[a + Side], _air[a + Side + 1], u);
                        float from = MathHelper.Lerp(r, s, v) * keep;
                        // Keep the faint leading edge between fractional steps.
                        // Cutting each interpolation at 5% slows the visible puff.
                        if (from > lifted)
                            lifted = from;
                    }

                    // Never add the same powder again when it passes over
                    // another snowy cell. Never put it into the ground record.
                    _next[n] = lifted;
                    any |= lifted > 0.05f;
                    float floor = Math.Max(ground[n].Y, 0.05f);
                    if ((lifted > floor || (had && _air[n] > floor)) && (!had || lifted != _air[n]))
                        changed = true;
                }
            }

            float[] old = _air;
            _air = _next;
            _next = old;
            _x = x;
            _y = y;
            _drift = drift;
            _time = seconds;
            Active = any;
            return changed;
        }

        internal float At(int n) => Active && _air[n] > 0.05f ? _air[n] : 0f;

        public void AddTo(Vector4[] picture)
        {
            if (!Active)
                return;
            for (int n = 0; n < picture.Length; n++)
                if (_air[n] > 0.05f && _air[n] > picture[n].Y && picture[n].X > NearGround.Unknown * 0.5f)
                    picture[n].Y = _air[n];
        }
    }
}
