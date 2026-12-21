using System;
using Sandbox.Game.Entities;
using VRageMath;

namespace WeatherSurfaces
{
    internal static partial class NearGround
    {
        internal struct Crest
        {
            public Vector3D Source;
            public float Powder;
            public int Site;
        }

        // Access under Gate only. The persistent coarse survey is independent
        // of the 12.5 m cells and never feeds particles, audio or accumulation.
        internal static class Ridges
        {
            private const int Width = 64, Count = Width * Width;
            private const float Spacing = 80f;
            private struct Site
            {
                public int X, Y;
                public bool Measured, Probe;
                public Vector3D Surface;
                public float Height, Target, Powder;
                public sbyte Material;
            }
            private static readonly Site[] Sites = new Site[Count];
            private static readonly int[] Picks = new int[128];
            private static int _pickCount, _sample, _ask, _frame;
            private static int _revision;
            internal static void Forget() { lock (Gate) _revision++; }
            private static long _body, _suspended;
            internal static void Suspend(long planet)
            {
                Clear();
                _suspended = planet;
            }
            private static Vector3D _base;
            private static Vector3 _axisX, _axisY;
            private static int _x, _y;
            internal static bool On => _body != 0;

            internal static void Clear()
            {
                if (On) Array.Clear(Sites, 0, Sites.Length);
                _suspended = 0;
                _body = _pickCount = _sample = _ask = _frame = 0;
            }

            private static int Index(int x, int y) => (x & 63) + ((y & 63) << 6);
            private static bool At(int x, int y, out float h)
            {
                ref Site s = ref Sites[Index(x, y)];
                h = s.Height;
                return s.Measured && s.X == x && s.Y == y;
            }

            // Require a convex wind profile or an abrupt drop on the lee
            // side. An unbroken tilted plane should never produce a crest.
            internal static float Exposure(float approach, float lee)
            {
                float crest = MathHelper.Clamp((approach + lee - 0.035f) / 0.24f, 0f, 1f);
                return crest * MathHelper.Clamp((lee + 0.025f) / 0.12f, 0f, 1f);
            }

            private static float SiteSupply(ref Site s, int dx, int dy, GroundRecord.Picture record, Vector3D middle)
            {
                s.Probe = false;
                int x = s.X, y = s.Y;
                if (!At(x - 1, y, out float west) || !At(x + 1, y, out float east)
                    || !At(x, y - 1, out float south) || !At(x, y + 1, out float north)
                    || !At(x - dx, y - dy, out float back) || !At(x + dx, y + dy, out float ahead))
                    return 0f;
                float run = dx * dy != 0 ? 1.414214f * Spacing : Spacing;
                float rise = (s.Height - back) / run, drop = (s.Height - ahead) / run;
                float exposed = Exposure(rise, drop);
                if (exposed <= 0f) return 0f;
                float scale = Cell / Spacing;
                float holds = Holds(west * scale, east * scale, south * scale, north * scale);
                if (holds <= 0f) return 0f;
                s.Probe = true;
                // Positive only on native snow or recorded dry, loose paint.
                Lying cover = GroundRecord.At(record, (Vector3)(s.Surface - middle), s.Height);
                return Available(cover, holds, s.Material > 0) * exposed;
            }

            internal static void Update(MyPlanet planet, Vector3D middle, Vector3D camera)
            {
                Resolved use = Resolved.Now;
                float range = PeakPlumes.CrestRange(use.HorizonPlumeKm);
                if (range <= use.SnowDriftFar * 0.65f)
                {
                    Clear();
                    return;
                }
                if (_suspended == planet.EntityId) return;
                if (_body != planet.EntityId || Vector3D.DistanceSquared(camera, _base) > 4096.0 * 4096.0)
                {
                    Clear();
                    _base = camera;
                    _axisX = _east;
                    _axisY = _north;
                    _body = planet.EntityId;
                }
                _x = (int)Math.Round(Vector3D.Dot(camera - _base, _axisX) / Spacing);
                _y = (int)Math.Round(Vector3D.Dot(camera - _base, _axisY) / Spacing);
                Vector3 wind = WeatherState.WindDirection;
                float ax = Vector3.Dot(wind, _axisX), ay = Vector3.Dot(wind, _axisY);
                int dx = Math.Abs(ax) > 0.38f ? Math.Sign(ax) : 0;
                int dy = Math.Abs(ay) > 0.38f ? Math.Sign(ay) : 0;
                var record = GroundRecord.Take();
                try
                {
                    if (record == null || record.Key != _body || (dx == 0 && dy == 0))
                    {
                        _pickCount = 0;
                        return;
                    }
                    // 64 probes at most during a cold survey. Existing cells
                    // move with their world location and need no new query.
                    for (int k = 0; k < 64; k++)
                    {
                        int i = _sample;
                        _sample = (_sample + 997) & (Count - 1);
                        int x = _x + (((i - _x + 32) & 63) - 32);
                        int y = _y + ((((i >> 6) - _y + 32) & 63) - 32);
                        if (Math.Abs(x - _x) * Spacing > range + Spacing ||
                            Math.Abs(y - _y) * Spacing > range + Spacing) continue;
                        ref Site s = ref Sites[i];
                        if (!s.Measured || s.X != x || s.Y != y)
                        {
                            Vector3D at = _base + (Vector3D)(_axisX * (x * Spacing) + _axisY * (y * Spacing));
                            Vector3D surface = planet.GetClosestSurfacePointGlobal(ref at);
                            s = new Site { Measured = true, X = x, Y = y, Surface = surface,
                                Height = (float)((surface - middle).Length() - record.By.LowRadius) };
                        }
                        s.Target = SiteSupply(ref s, dx, dy, record, middle);
                    }
                }
                finally { GroundRecord.Give(record); }
                if (++_frame % 6 == 0) Select(camera, range, use.SnowDriftFar);
            }

            private static readonly float[] Score = new float[Picks.Length];

            private static void Select(Vector3D camera, float range, float local)
            {
                _pickCount = 0;
                for (int i = 0; i < Count; i++)
                {
                    ref Site s = ref Sites[i];
                    if (s.Target <= 0f && s.Powder <= 0f) continue;
                    s.Powder += 0.25f * (s.Target - s.Powder);
                    if (s.Powder < 0.01f && s.Target <= 0f) s.Powder = 0f;
                    if (s.Powder <= 0.02f) continue;
                    float d = (float)Vector3D.DistanceSquared(camera, s.Surface);
                    if (d >= (range + 180f) * (range + 180f) || d < 0.12f * local * local) continue;
                    float score = s.Powder / (160000f + d);
                    if (_pickCount == Picks.Length && Score[_pickCount - 1] >= score) continue;
                    int pos = Math.Min(_pickCount, Picks.Length - 1);
                    for (; pos > 0 && score > Score[pos - 1]; pos--)
                    {
                        Picks[pos] = Picks[pos - 1];
                        Score[pos] = Score[pos - 1];
                    }
                    Picks[pos] = i;
                    Score[pos] = score;
                    if (_pickCount < Picks.Length) _pickCount++;
                }
            }

            // Called after local requests have been queued. Use only spare
            // entries in the existing bounded, pinned native material reader.
            internal static int Append(int[] cells, Vector3I[] points, int count, ref MatrixD into)
            {
                int last = Math.Min(cells.Length, count + 6);
                for (int step = 0; step < 96 && count < last; ++step)
                {
                    int i = _ask;
                    _ask = (_ask + 811) & (Count - 1);
                    ref Site s = ref Sites[i];
                    if (!s.Probe || s.Material != 0 || Math.Abs(s.X - _x) >= 32 || Math.Abs(s.Y - _y) >= 32) continue;
                    cells[count] = ~i;
                    points[count++] = Vector3I.Round(Vector3D.Transform(s.Surface, into));
                }
                return count;
            }

            internal static void Verified(int index, Vector3I point, sbyte kind, ref MatrixD into)
            {
                ref Site s = ref Sites[index];
                if (On && s.Measured && Vector3I.Round(Vector3D.Transform(s.Surface, into)) == point)
                    s.Material = kind;
            }

            internal static void Edited(BoundingBoxI box, ref MatrixD into)
            {
                _revision++;
                if (!On) return;
                for (int i = 0; i < Count; ++i)
                {
                    ref Site s = ref Sites[i];
                    if (s.Measured && box.Contains(Vector3I.Round(Vector3D.Transform(s.Surface, into))) != ContainmentType.Disjoint)
                        s = default;
                }
            }

            internal static int Copy(Crest[] dest, long planet, out int revision)
            {
                lock (Gate)
                {
                    revision = _revision;
                    if (!_laid || !On || _body != planet || _body != _planet) return 0;
                    int count = 0;
                    for (int i = 0; i < _pickCount && count < dest.Length; ++i)
                    {
                        ref Site s = ref Sites[Picks[i]];
                        if (!s.Measured || s.Powder <= 0.02f) continue;
                        dest[count++] = new Crest { Source = s.Surface, Powder = s.Powder, Site = Picks[i] };
                    }
                    return count;
                }
            }
        }
    }
}
