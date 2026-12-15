using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What has landed on the ground, and where: rain as wet ground, snow as lying snow, each kept
    /// for itself.
    ///
    /// It belongs to the ground, not to the camera. Each cell of ground is asked what is falling
    /// on it (the same sum as is drawn falling from the cloud, Sky.RainOnGround) and how cold it is
    /// there (the weather model's ground): what falls on freezing ground lies as snow, what falls on
    /// warmer ground wets it, and near freezing some of each. So a cloud seen across a valley,
    /// snowing on a mountain while the camera stands in the dry, whitens that mountain where its
    /// curtain comes down, and leaves the line of where it has been; and the valley under the same
    /// cloud, too warm for snow, is wet. Wet ground dries in the time the surfaces fade over, a
    /// matter of minutes. Snow goes by how warm the ground under it is, on the planet's own clock
    /// (SnowLasts): hours on warm ground, weeks on frozen, and at the poles it stays.
    ///
    /// Kept as two squares laid flat on the ground: a near one of 150 m cells, some five
    /// kilometres across, and a far one of 2000 m cells, sixty-four kilometres across, for
    /// mountains seen at a distance and from the air. Each moves along with the camera a whole cell at a time,
    /// keeping what it holds, and is laid out afresh when the camera has gone a long way (keeping
    /// what it held where the two overlap). A few cells of each are looked at every frame, all of
    /// them every second or so, each at a different spot within its cell every time, so a narrow
    /// curtain is not missed by a wide cell. The terrain is painted from the two.
    ///
    /// Ground that comes into a square for the first time does not begin bare. The weather model
    /// keeps the same two things for the whole planet, coarsely, all the time (WeatherMap.LaidAt):
    /// new cells begin from what it has for them. So country a storm crossed while nobody was near
    /// has its snow on it when the camera gets there; the squares are the sharp view of it, kept
    /// up from the curtains as drawn while it is in sight.
    /// </summary>
    internal static class Land
    {
        public const int Side = 32;
        public const float Cell = 150f, FarCell = 2000f;     // (the far square: sixty-four kilometres across. It was under thirty, and seen from the air the snow on a range stopped at a line fourteen kilometres off.)
        private const int PerFrame = 40;
        private static readonly Random Rng = new Random(771);

        /// <summary>How much of what falls on ground this warm is snow: all of it at freezing or under, none a degree or two over, some of each between.</summary>
        public static float Cold(float warmth)
        {
            return MathHelper.Clamp((1.5f - warmth) / 2f, 0f, 1f);
        }

        /// <summary>
        /// How long a full cover of snow lasts on ground this warm with nothing more falling on it, in seconds of the
        /// planet's own time (the clock the weather and the day run on, not the player's).
        ///
        /// As snow goes in the world. On ground above freezing it melts, faster in proportion to how far above: a fresh
        /// cover some ten centimetres deep loses about four tenths of itself a day for each degree, so it is gone in two or
        /// three days at one degree, half a day at five, and a few hours on ground at ten or twenty: snow that falls
        /// somewhere warm is gone by the afternoon. On frozen ground it does not melt at all. It only goes off slowly into
        /// the air, a few hundredths of it a day just under freezing and less the colder it is: a month at freezing, three
        /// months at ten degrees of frost, and at the poles it is there for good.
        /// </summary>
        public static float SnowLasts(float warmth)
        {
            float aDay = 0.03f * (float)Math.Exp(Math.Min(warmth, 0f) / 10f) + 0.4f * Math.Max(warmth, 0f);
            return 86400f / aDay;
        }

        /// <summary>
        /// How much can come to lie where it falls this hard (0 to 1): light rain leaves ground damp and a flurry leaves a
        /// dusting, however long they go on; only the heaviest soaks the ground or blankets it. So what is drawn on the
        /// ground has the shape of the curtain that laid it: full under its core, thinning away under its edges, and
        /// not one flat patch with a line round it.
        /// </summary>
        public static float Reach(float falls)
        {
            return (float)Math.Pow(MathHelper.Clamp(falls, 0f, 1f), 0.6);
        }

        /// <summary>
        /// One layer on the ground, moved on by so many seconds with this much falling on it: it builds towards what that
        /// fall can leave (faster the harder it falls), keeps what a heavier fall left it for as long as anything is still
        /// falling, and goes when nothing is (`fade` seconds for all of it).
        /// </summary>
        /// <remarks>
        /// `piles`: the layer is snow, which goes on piling up for as long as it falls: a light fall takes longer to cover
        /// the ground than a heavy one, in proportion, but it gets there. (Wet ground does not: light rain only ever leaves
        /// it damp.) Snow was held to what its rate of fall could leave as wet ground is, and an ordinary steady snowfall,
        /// the kind seen falling all round, never laid enough to show on the ground at all.
        /// </remarks>
        public static float Lands(float level, float falls, float seconds, float build, float fade, bool piles = false)
        {
            float reach = piles ? (falls >= 0.01f ? 1f : 0f) : Reach(falls);
            if (level < reach)
                level = Math.Min(level + falls * seconds / build, reach);
            else if (falls < 0.01f)
                level -= seconds / fade;
            return MathHelper.Clamp(level, 0f, 1f);
        }

        internal sealed class Level
        {
            public float Cell;
            private readonly float[] _wet = new float[Side * Side], _snow = new float[Side * Side];
            private readonly float[] _spareWet = new float[Side * Side], _spareSnow = new float[Side * Side];
            private readonly float[] _rains = new float[Side * Side], _snows = new float[Side * Side];     // what is falling on each cell, over its last few looks
            private readonly long[] _seen = new long[Side * Side];
            private Vector3D _anchor;
            private int _cx, _cy, _next;

            /// <summary>The wider square round this one, if there is one: ground new to this square begins from what that one holds there.</summary>
            public Level Wider;

            public Vector3 East, North;
            public bool Laid;
            public float Most;

            public Level(float cell)
            {
                Cell = cell;
            }

            /// <summary>The middle of the square in the world.</summary>
            public Vector3D Middle => _anchor + (Vector3D)(East * (_cx * Cell) + North * (_cy * Cell));

            /// <summary>A cell as the shader takes it, one number for both: the snow in its whole part (0 to 1023), the wet in its fraction.</summary>
            public float Packed(int n)
            {
                return (float)Math.Floor(_snow[n] * 1023f) + Math.Min(_wet[n], 0.999f);
            }

            public void Reset()
            {
                Laid = false;
                Most = 0f;
                Array.Clear(_wet, 0, _wet.Length);
                Array.Clear(_snow, 0, _snow.Length);
            }

            private Vector3D Place(float i, float j)
            {
                return _anchor + (Vector3D)(East * ((_cx + i - Side * 0.5f) * Cell) + North * ((_cy + j - Side * 0.5f) * Cell));
            }

            // What the square as it is now holds at a place in the world, between its four nearest cells. False outside it.
            private bool Held(float[] wets, float[] snows, Vector3D place, out float wet, out float snow)
            {
                wet = snow = 0f;
                Vector3 d = (Vector3)(place - _anchor);
                float x = Vector3.Dot(d, East) / Cell - _cx + Side * 0.5f - 0.5f, y = Vector3.Dot(d, North) / Cell - _cy + Side * 0.5f - 0.5f;
                int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
                if (x0 < 0 || y0 < 0 || x0 >= Side - 1 || y0 >= Side - 1)
                    return false;
                float fx = x - x0, fy = y - y0;
                wet = Mixed(wets, x0, y0, fx, fy);
                snow = Mixed(snows, x0, y0, fx, fy);
                return true;
            }

            private static float Mixed(float[] from, int x0, int y0, float fx, float fy)
            {
                float top = from[x0 + y0 * Side] + (from[x0 + 1 + y0 * Side] - from[x0 + y0 * Side]) * fx;
                float bottom = from[x0 + (y0 + 1) * Side] + (from[x0 + 1 + (y0 + 1) * Side] - from[x0 + (y0 + 1) * Side]) * fx;
                return top + (bottom - top) * fy;
            }

            // A cell new to the square begins from what is already known of the ground there. From the wider square, if it
            // reaches: that has been kept up from the same curtains, as drawn, all the while, so ground coming into the near
            // square as the camera walks towards it looks the same a moment after as it did a moment before. (It used to
            // begin from the weather model's own record, which is coarser and goes by the model's rain and not by the
            // curtains as drawn: the two disagreed, and walking up to a mountain the snow on it changed, or appeared, along
            // a line a couple of kilometres ahead.) Only ground beyond the widest square begins from the model's record:
            // country nobody has been near.
            private void Begun(int n, Vector3D place)
            {
                if (Wider != null && Wider.Laid && Wider.Held(Wider._wet, Wider._snow, place, out float wideWet, out float wideSnow))
                {
                    _wet[n] = MathHelper.Clamp(wideWet, 0f, 1f);
                    _snow[n] = MathHelper.Clamp(wideSnow, 0f, 1f);
                    return;
                }

                Sky.LaidOnGround(place, out float wet, out float snow);
                _wet[n] = MathHelper.Clamp(wet, 0f, 1f);
                _snow[n] = MathHelper.Clamp(snow, 0f, 1f);
            }

            public void Update(Vector3D camera, long now)
            {
                double relay = Cell * (Side + 1.0);
                if (!Laid || Vector3D.DistanceSquared(camera, _anchor) > relay * relay)
                {
                    // Laid out afresh, flat on the ground here: east and north as they are here.
                    Vector3 east = WeatherState.East, north = WeatherState.North;
                    if (east.LengthSquared() < 0.5f || north.LengthSquared() < 0.5f)
                        return;

                    // What the old square held where the new cells are, where it reached (asked against the old layout,
                    // which is changed below); and for the rest, what the planet has kept.
                    bool was = Laid;
                    Array.Copy(_wet, _spareWet, _wet.Length);
                    Array.Copy(_snow, _spareSnow, _snow.Length);
                    for (int j = 0; j < Side; j++)
                    {
                        for (int i = 0; i < Side; i++)
                        {
                            Vector3D place = camera + (Vector3D)(east * ((i + 0.5f - Side * 0.5f) * Cell) + north * ((j + 0.5f - Side * 0.5f) * Cell));
                            if (was && Held(_spareWet, _spareSnow, place, out float wet, out float snow))
                            {
                                _wet[i + j * Side] = wet;
                                _snow[i + j * Side] = snow;
                            }
                            else
                            {
                                Begun(i + j * Side, place);
                            }
                        }
                    }

                    Array.Clear(_rains, 0, _rains.Length);
                    Array.Clear(_snows, 0, _snows.Length);
                    _anchor = camera;
                    East = east;
                    North = north;
                    _cx = 0;
                    _cy = 0;
                    Laid = true;
                    for (int n = 0; n < _seen.Length; n++)
                        _seen[n] = now;
                }

                // Moved along with the camera, a whole cell at a time.
                Vector3 off = (Vector3)(camera - _anchor);
                int wantX = (int)Math.Round(Vector3.Dot(off, East) / Cell), wantY = (int)Math.Round(Vector3.Dot(off, North) / Cell);
                int dx = wantX - _cx, dy = wantY - _cy;
                if (Math.Abs(dx) >= 2 || Math.Abs(dy) >= 2)
                {
                    Array.Copy(_wet, _spareWet, _wet.Length);
                    Array.Copy(_snow, _spareSnow, _snow.Length);
                    Array.Clear(_rains, 0, _rains.Length);
                    Array.Clear(_snows, 0, _snows.Length);
                    _cx = wantX;
                    _cy = wantY;
                    for (int j = 0; j < Side; j++)
                    {
                        for (int i = 0; i < Side; i++)
                        {
                            int si = i + dx, sj = j + dy;
                            if (si >= 0 && sj >= 0 && si < Side && sj < Side)
                            {
                                _wet[i + j * Side] = _spareWet[si + sj * Side];
                                _snow[i + j * Side] = _spareSnow[si + sj * Side];
                            }
                            else
                            {
                                // (Ground new to the square: it begins from what the planet has kept for it.)
                                Begun(i + j * Side, Place(i + 0.5f, j + 0.5f));
                            }
                        }
                    }
                }

                // A few cells brought up to date: what has landed on each since it was last looked at.
                float build = Math.Max(WeatherState.BuildNow, 1f), fade = Math.Max(WeatherState.DryingNow, 1f);
                float clock = Math.Max(WeatherState.SpeedNow, 0f);      // seconds of the planet's time to one of the player's
                for (int k = 0; k < PerFrame; k++)
                {
                    int n = _next;
                    _next = (_next + 1) % (Side * Side);
                    float seconds = Math.Min((now - _seen[n]) / (float)Stopwatch.Frequency, 5f);
                    _seen[n] = now;

                    // (Somewhere in the cell, a different spot each time: so what the cell holds is what fell on the whole of it.)
                    Vector3D place = Place(n % Side + (float)Rng.NextDouble(), n / Side + (float)Rng.NextDouble());
                    float rains = 0f, snows = 0f, warmth = 10f;
                    if (Sky.RainOnGround(place, out float falls, out warmth))
                    {
                        float cold = Cold(warmth);
                        snows = falls * cold;
                        rains = falls * (1f - cold);
                    }

                    // (Over the last few looks, each at another spot in the cell: what is falling on the cell as a whole.
                    // One look can land in a gap between two sheets of rain, or on the one dense streak in the cell.)
                    _rains[n] += (rains - _rains[n]) * 0.35f;
                    _snows[n] += (snows - _snows[n]) * 0.35f;
                    _wet[n] = Lands(_wet[n], _rains[n], seconds, build, fade);
                    _snow[n] = Lands(_snow[n], _snows[n], seconds, build, SnowLasts(warmth) / Math.Max(clock, 1e-4f), true);
                }

                float most = 0f;
                for (int n = 0; n < _wet.Length; n++)
                    most = Math.Max(most, Math.Max(_wet[n], _snow[n]));
                Most = most;
            }
        }

        public static readonly Level Near = new Level(Cell), Far = new Level(FarCell);

        /// <summary>The deepest anywhere, wet or snow, near or far.</summary>
        public static float Most => Math.Max(Near.Most, Far.Most);

        public static bool Valid => Near.Laid;

        public static void Reset()
        {
            Near.Reset();
            Far.Reset();
        }

        /// <summary>Once a frame: keeps the squares under the camera and brings a few of their cells up to date.</summary>
        public static void Update(Vector3D camera)
        {
            try
            {
                // (The planet's own ground, so whatever body it is looked at from: its snow is seen from its moon too. The ground
                // of the moon is never painted: Planets.Terrain.)
                bool wanted = WeatherState.SkyModel && WeatherState.SkyDrive && WeatherState.TerrainEnabled && Materials.Now.LiesOnGround && WeatherMap.UnderKnown;
                if (!wanted)
                {
                    if (Near.Laid || Far.Laid)
                        Reset();
                    return;
                }

                // The far square is made as wide as what is asked to be seen: out to where the snow and the wet are set to be
                // drawn to, and the stretch they fade out over beyond that. (Laid out afresh, from what the planet has kept, if
                // that is changed by much.)
                float reach = (Resolved.Now.SnowPaintFar + Resolved.Now.SnowPaintFade) * 1000f;
                float wide = MathHelper.Clamp(reach * 2.1f / Side, 300f, 10000f);
                if (Math.Abs(wide - Far.Cell) > 0.08f * Far.Cell)
                {
                    Far.Reset();
                    Far.Cell = wide;
                }

                long now = Stopwatch.GetTimestamp();
                Near.Wider = Far;
                Far.Update(camera, now);
                Near.Update(camera, now);
            }
            catch (Exception ex)
            {
                Plugin.Log("Ground map of where rain and snow land: " + ex.Message);
                Reset();
            }
        }
    }
}
