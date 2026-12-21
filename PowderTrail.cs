using System;
using VRageMath;

namespace WeatherSurfaces
{
    // Material available to each passing parcel of air. The gust and the
    // small billows move with that parcel. The shaders still evaluate both at
    // full precision. This grid transports powder and its launch properties.
    internal sealed class PowderTrail
    {
        private const int Side = NearGround.Side;
        private const float Cell = NearGround.Cell;
        // Interpolate the moments of powder mass, height, launch exposure and age.
        // Empty valley cells must never pull a suspended plume down to their floor.
        private Vector4[] _air = new Vector4[Side * Side], _next = new Vector4[Side * Side];
        private int _x, _y;
        private Vector3D _drift;
        private double _time = double.NaN, _blendSeconds;
        private int _shiftX, _shiftY;
        public bool Active { get; private set; }

        public void Clear()
        {
            Active = false;
            _time = double.NaN;
            _blendSeconds = 0.0;
        }

        public bool Step(Vector4[] ground, bool supply, int x, int y, Vector3 east, Vector3 north,
                         Vector3D drift, double seconds, float wind, float threshold, float strength, Vector3D anchor,
                         float maxGain = WindExposure.MaxGain, float lifetime = 1f, float follow = 0.5f)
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
            float decay = 1.5f * MathHelper.Clamp(lifetime, 0.25f, 4f);
            bool carry = had && dt >= 0 && dt < 3 * decay && Math.Abs(left) < Side && Math.Abs(down) < Side;
            float keep = carry ? (float)Math.Exp(-dt / decay) : 0f;
            float ageStep = carry ? (float)dt / (3f * decay) : 0f;
            float settling = carry ? (float)dt * 0.72f : 0f;
            // Follow the drop in proportion to horizontal travel, independent of
            // the camera and update rate. Ease into the lower slope. Even at
            // maximum follow a cliff can take at most one metre per metre blown.
            float eastward = Vector3.Dot(moved, east), northward = Vector3.Dot(moved, north);
            float travel = carry && dt > 0 ? (float)Math.Sqrt(eastward * eastward + northward * northward) : 0f;
            follow = MathHelper.Clamp(follow, 0f, 1f);
            float maxDrop = travel * follow * follow;
            float approach = 1f - (float)Math.Exp(-travel * follow / Cell);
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
                    float baseHeight = ground[n].X, exposure = ground[n].Z, ageMass = 0f;
                    int column = i + dx;
                    if (inside && column >= 0 && column < Side - 1 && ground[n].X > NearGround.Unknown * 0.5f)
                    {
                        int a = row * Side + column;
                        Vector4 r = Mix(_air[a], _air[a + 1], u);
                        Vector4 s = Mix(_air[a + Side], _air[a + Side + 1], u);
                        Vector4 from = Mix(r, s, v);
                        if (from.X > 0.00001f)
                        {
                            float high = from.Y / from.X - settling;
                            high -= Math.Min(maxDrop, Math.Max(0f, high - baseHeight) * approach);
                            float passing = from.X * keep;
                            // Keep a crest's wind exposure while suspended. Snow
                            // hitting a steep wall cannot teleport up its face.
                            if (high >= baseHeight - Cell && (passing > lifted || (passing > 0.05f && high > baseHeight + 2f)))
                            {
                                if (high > baseHeight)
                                {
                                    baseHeight = high;
                                    exposure = Math.Max(exposure, from.Z / from.X);
                                }
                                lifted = passing;
                            }
                            // Only the surviving mass ages. Fresh powder replenishing a
                            // parcel starts at zero age and a wall interrupts transport.
                            if (high >= ground[n].X - Cell)
                                ageMass = Math.Min(passing, lifted) * Math.Min(1f, from.W / from.X + ageStep);
                        }
                    }

                    // Never add the same powder again when it passes over
                    // another snowy cell. Never put it into the ground record.
                    _next[n] = new Vector4(lifted, lifted * baseHeight, lifted * exposure, ageMass);
                    any |= lifted > 0.05f;
                    if ((lifted > 0.05f || (had && _air[n].X > 0.05f)) && (!had || _next[n] != _air[n]))
                        changed = true;
                }
            }

            // After swapping, _next still holds the previous transport step.
            // Retain its grid offset so a camera move cannot drag it sideways.
            _shiftX = x - _x;
            _shiftY = y - _y;
            _blendSeconds = carry && changed && any && dt > 0.0 && dt <= 0.5 ? Math.Min(dt, 0.25) : 0.0;
            Vector4[] old = _air;
            _air = _next;
            _next = old;
            _x = x;
            _y = y;
            _drift = drift;
            _time = seconds;
            Active = any;
            return changed;
        }

        // One vertical layer per column. Never average a crest and a valley
        // into a third, fictitious height during transport or display blending.
        // Keep the upper contribution until it fades below the visible cutoff.
        private const float Separate = Cell * 1.25f;

        private static Vector4 Mix(Vector4 a, Vector4 b, float t)
        {
            if (a.X > 0f && b.X > 0f)
            {
                float gap = a.Y * b.X - b.Y * a.X;
                if (Math.Abs(gap) > Separate * a.X * b.X)
                {
                    Vector4 upper = gap > 0f ? a * (1f - t) : b * t;
                    return upper.X > 0.05f ? upper : (gap > 0f ? b * t : a * (1f - t));
                }
            }
            return Vector4.Lerp(a, b, t);
        }

        internal float At(int n) => Active && _air[n].X > 0.05f ? _air[n].X : 0f;

        internal Vector4 Layer(int n, Vector4 cell)
        {
            return Layer(Active ? _air[n] : Vector4.Zero, cell);
        }

        private static Vector4 Layer(Vector4 parcel, Vector4 cell)
        {
            cell.W = 0f;
            float mass = parcel.X;
            if (mass <= 0.05f || cell.X <= NearGround.Unknown * 0.5f)
                return cell;
            cell.W = parcel.W;
            float h = parcel.Y / mass;
            if (h > cell.X + 0.05f || mass > cell.Y)
            {
                cell.X = Math.Max(cell.X, h);
                cell.Y = mass;
                cell.Z = parcel.Z / mass;
            }
            return cell;
        }

        internal float Blend(double now)
            => _blendSeconds > 0.0 ? MathHelper.Clamp((float)((now - _time) / _blendSeconds), 0f, 1f) : 1f;

        // Blend the conserved moments before dividing by mass. Otherwise
        // an empty cell pulls a plume down into the valley as it fades.
        public void AddTo(Vector4[] picture, float blend = 1f)
        {
            if (!Active)
                return;
            for (int n = 0; n < _air.Length; n++)
            {
                Vector4 parcel = _air[n];
                if (blend < 1f)
                {
                    int x = n % Side + _shiftX, y = n / Side + _shiftY;
                    if ((uint)x < Side && (uint)y < Side)
                        parcel = Mix(_next[y * Side + x], parcel, blend);
                }
                picture[n] = Layer(parcel, picture[n]);
            }
            Feather(picture);
        }

        // The GPU linearly filters all four texels, including the heights of
        // empty cells. Give a suspended edge a dry border at its own height,
        // then leave any remaining discontinuity dry on both sides. This
        // affects only the display copy, never supply or future transport.
        internal static void Feather(Vector4[] picture)
        {
            bool cliff = false;
            for (int y = 1; y < Side - 1; y++)
            for (int n = y * Side + 1; n < (y + 1) * Side - 1; n++)
            {
                if (picture[n].Y <= 0.05f) continue;
                float h = picture[n].X;
                for (int row = n - Side; row <= n + Side; row += Side)
                for (int i = row - 1; i <= row + 1; i++)
                {
                    if (picture[i].X >= h - Separate || picture[i].X <= NearGround.Unknown * 0.5f) continue;
                    picture[i] = new Vector4(h, 0f, picture[n].Z, 0f);
                    cliff = true;
                }
            }
            if (!cliff) return;
            for (int y = 1; y < Side - 1; y++)
            for (int n = y * Side + 1; n < (y + 1) * Side - 1; n++)
            {
                if (picture[n].Y <= 0.05f) continue;
                float top = picture[n].X + Separate;
                for (int row = n - Side; row <= n + Side; row += Side)
                    if (picture[row - 1].X > top || picture[row].X > top || picture[row + 1].X > top)
                    {
                        picture[n].Y = picture[n].W = 0f;
                        break;
                    }
            }
        }
    }
}
