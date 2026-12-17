using System;
using System.Collections.Generic;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    // Where rock has a lower edge with air under it (an overhang, the mouth of a cave, an arch): found in the map of the tops RainTops has just made of what
    // stands straight over each place, where that goes down by metres from one place to the next. A cliff does that too, and is solid under its edge: so there the
    // ground itself is asked, out of the pieces the map was made from. Nothing is read anew, and the map is made only as the camera goes about.
    internal sealed partial class RainTopsMaker
    {
        private const float LipOver = 1.6f;         // metres: a lip with less air under it than this is left out
        private const int LipsWithin = 46;          // places from the middle of the map
        private const int LipsMost = 4000;

        /// <summary>
        /// The lips of these bodies of ground into `into`. `made`: the fine map, straight down, that has just been made of them. On the thread that made it. Under a lip the ground is read
        /// that the map had no need of, for `time` seconds at the most: false if that was not all of it; the next go has what this one read.
        /// </summary>
        public bool Lips(IReadOnlyList<RainGround> grounds, FallShadow.Ground made, double time, List<RainTops.Lip> into)
        {
            bool all = true;
            into.Clear();
            const int side = RainTops.Side, first = side / 2 - LipsWithin, last = side / 2 + LipsWithin;
            _now = Stopwatch.GetTimestamp();
            _reading = 0;
            _readingMost = (long)(time * Stopwatch.Frequency);
            _again = 0;
            foreach (RainGround ground in grounds)
            {
                if (ground.Gone || !LipWindow(ground, made, first - 1, last + 1, out Vector3D o, out Vector3D e, out Vector3D n))
                    continue;
                for (int j = first; j <= last; j++)
                for (int i = first; i <= last; i++)
                {
                    float high = made.High[j * side + i];
                    if (high <= RainTops.None + 1f)
                        continue;
                    for (int s = 0; s < 4; s++)
                    {
                        int di = s == 0 ? 1 : s == 1 ? -1 : 0, dj = s == 2 ? 1 : s == 3 ? -1 : 0;
                        // (The place next to it may have been given the upright side of the same rock for its top: that is a line half in and half out, met anywhere on its way down. So the
                        // lower of the two next ones is the ground beside it.)
                        float next = made.High[(j + dj) * side + i + di], floor = Math.Min(next, made.High[(j + 2 * dj) * side + i + 2 * di]);
                        if (high - next < LipOver || floor <= RainTops.None + 1f)
                            continue;
                        if (!Lip(made, o, e, n, i, j, di, dj, high + Fine.Sunk, floor + Fine.Sunk, out float far, out float under))
                            continue;
                        if (into.Count >= LipsMost)
                            return true;

                        // (Counted in the world, to the metre: the same lip has the same number whatever the map is counted from just then.)
                        Vector3 level = made.East * di + made.North * dj;
                        Vector3D at = made.At + (Vector3D)made.East * (made.FirstX + i + 0.5 + di * far) + (Vector3D)made.North * (made.FirstY + j + 0.5 + dj * far) + (Vector3D)made.Up * under;
                        into.Add(new RainTops.Lip
                        {
                            At = at, Out = level, Part = 1f, Floor = under - floor - Fine.Sunk,
                            Seed = EdgeDrips.Chance((uint)(int)Math.Floor(at.X), (uint)(int)Math.Floor(at.Y), (uint)(int)Math.Floor(at.Z), (uint)s),
                        });
                    }
                }

                all &= !_short;
            }

            return all;
        }

        /// <summary>
        /// Where a lip of `now` is one that was known before, the one that was known is put in its place. The map is counted from somewhere else once the camera has gone sixty
        /// metres, and all its places lie otherwise then: without this every drip would go to another place along the edge.
        /// </summary>
        internal static void Steady(RainTops.Lip[] before, List<RainTops.Lip> now)
        {
            if (before == null || before.Length == 0)
                return;
            var near = new Dictionary<Vector3I, List<int>>();
            for (int n = 0; n < before.Length; n++)
            {
                Vector3I cell = Vector3I.Floor(before[n].At * 0.5);
                if (!near.TryGetValue(cell, out List<int> there))
                    near[cell] = there = new List<int>();
                there.Add(n);
            }

            var taken = new HashSet<int>();
            int kept = 0;
            for (int n = 0; n < now.Count; n++)
            {
                int best = -1;
                double nearest = 1.2 * 1.2;
                Vector3I cell = Vector3I.Floor(now[n].At * 0.5 - 0.5);
                for (int c = 0; c < 8; c++)
                {
                    if (!near.TryGetValue(cell + new Vector3I(c & 1, c >> 1 & 1, c >> 2), out List<int> there))
                        continue;
                    foreach (int k in there)
                    {
                        double away = Vector3D.DistanceSquared(before[k].At, now[n].At);
                        if (away >= nearest || taken.Contains(k) || Vector3.Dot(before[k].Out, now[n].Out) < 0.7f)
                            continue;
                        nearest = away;
                        best = k;
                    }
                }

                if (best < 0)
                {
                    now[kept++] = now[n];
                    continue;
                }

                taken.Add(best);
                RainTops.Lip lip = before[best];
                lip.Floor = now[n].Floor;
                now[kept++] = lip;
            }

            now.RemoveRange(kept, now.Count - kept);
        }

        // From the place with the higher top towards the lower one, a quarter of a metre at a time: the furthest that still has rock over the lower one's floor, and where that rock ends below.
        private bool Lip(FallShadow.Ground made, Vector3D o, Vector3D e, Vector3D n, int i, int j, int di, int dj, float high, float floor, out float far, out float under)
        {
            far = under = 0f;
            bool found = false;
            for (int k = 0; k < 5; k++)
            {
                float along = k * 0.25f;
                double px = made.FirstX + i + 0.5 + di * along, py = made.FirstY + j + 0.5 + dj * along;
                _x = (float)(o.X + e.X * px + n.X * py);
                _y = (float)(o.Y + e.Y * px + n.Y * py);
                _z = (float)(o.Z + e.Z * px + n.Z * py);

                // Down to the rock, through it, and through the air under it as far as a drop is to be seen to fall. (Solid all the way: a cliff, or past the edge already.)
                float top = high + 0.5f, bottom = float.NaN, was = Between(top);
                bool clear = true;
                for (float h = top - 0.5f; h > floor && clear && !(h < bottom - LipOver); h -= 0.5f)
                {
                    float now = Between(h);
                    if (was >= 127f && now < 127f)
                        bottom = h + 0.5f * (127f - now) / Math.Max(was - now, 1e-3f);
                    clear = now < 127f || float.IsNaN(bottom);
                    was = now;
                }

                // (Nor where the underside goes up steeply: the water hangs where that begins. And the very skin of the rock, read between its samples, has holes in it.)
                if (float.IsNaN(bottom) || !clear || bottom - floor < LipOver || found && bottom > under + 0.4f)
                    break;
                far = along;
                under = bottom;
                found = true;
            }

            return found;
        }

        // Gets the pieces round the map ready to be asked, as Down does it: the ground's own measure of a place east, north and up of what the map is counted from.
        private bool LipWindow(RainGround ground, FallShadow.Ground made, int first, int last, out Vector3D o, out Vector3D e, out Vector3D n)
        {
            o = Vector3D.Transform(made.At, ground.Into);
            e = Vector3D.TransformNormal((Vector3D)made.East, ground.Into);
            n = Vector3D.TransformNormal((Vector3D)made.North, ground.Into);
            Vector3D rise = Vector3D.TransformNormal((Vector3D)made.Up, ground.Into);
            float low = float.MaxValue, high = float.MinValue;
            for (int j = first; j <= last; j++)
                for (int i = first; i <= last; i++)
                {
                    float at = made.High[j * RainTops.Side + i];
                    if (at <= RainTops.None + 1f)
                        continue;
                    low = Math.Min(low, at);
                    high = Math.Max(high, at);
                }

            if (high < low)
                return false;
            Vector3D min = new Vector3D(double.MaxValue), max = new Vector3D(double.MinValue);
            for (int c = 0; c < 8; c++)
            {
                Vector3D corner = o + e * (made.FirstX + ((c & 1) == 0 ? first : last + 1)) + n * (made.FirstY + ((c & 2) == 0 ? first : last + 1)) + rise * ((c & 4) == 0 ? low - 1f : high + 2f);
                min = Vector3D.Min(min, corner);
                max = Vector3D.Max(max, corner);
            }

            if (max.X < ground.Low.X || max.Y < ground.Low.Y || max.Z < ground.Low.Z || min.X > ground.Top.X || min.Y > ground.Top.Y || min.Z > ground.Top.Z)
                return false;
            _ground = ground;
            _lod = 0;
            _short = false;
            _first = Vector3I.Floor(min - 5.0) >> 4;
            _across = (Vector3I.Floor(max + 5.0) >> 4) - _first + 1;
            long pieces = (long)_across.X * _across.Y * _across.Z;
            if (pieces <= 0 || pieces > 400000)
                return false;
            if (_window.Length < pieces)
                _window = new RainGround.Piece[pieces];
            else
                Array.Clear(_window, 0, (int)pieces);
            o -= (Vector3D)(_first * RainGround.Piece.Wide);
            _dx = (float)rise.X;
            _dy = (float)rise.Y;
            _dz = (float)rise.Z;
            return true;
        }
    }
}
