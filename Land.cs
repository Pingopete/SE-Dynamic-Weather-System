using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Where the rain (or snow) has landed on the ground round the camera. A square of ground a few
    /// kilometres across, in cells of 150 m, each holding how wet (or how covered) the ground is
    /// there: it builds up while precipitation is landing on that cell, as fast as it is landing
    /// (the same sum as is drawn falling from the cloud, Sky.RainAt), and fades when it stops,
    /// at the build and fade times the surfaces use. The terrain is painted from it, so the
    /// ground is wet where a shower has passed and dry beside it, and a curtain of rain seen
    /// across a valley leaves a wet track behind it.
    ///
    /// The square is laid out flat on the ground where it was started, moves with the camera a
    /// whole cell at a time, and is laid out afresh when the camera has gone some kilometres
    /// (keeping what it held). A few cells are looked at each frame, all of them every second or so.
    /// </summary>
    internal static class Land
    {
        public const int Side = 32;
        public const float Cell = 150f;
        private const int PerFrame = 40;

        private static readonly float[] Wet = new float[Side * Side];
        private static readonly float[] Spare = new float[Side * Side];
        private static readonly long[] Seen = new long[Side * Side];
        private static Vector3D _anchor;
        private static Vector3 _east, _north;
        private static int _cx, _cy;
        private static bool _laid;
        private static int _next;

        /// <summary>The deepest anywhere on the square.</summary>
        public static float Most { get; private set; }

        public static bool Valid => _laid;
        public static Vector3 East => _east;
        public static Vector3 North => _north;

        /// <summary>The middle of the square in the world.</summary>
        public static Vector3D Middle => _anchor + (Vector3D)(_east * (_cx * Cell) + _north * (_cy * Cell));

        public static float At(int index)
        {
            return Wet[index];
        }

        public static void Reset()
        {
            _laid = false;
            Most = 0f;
            Array.Clear(Wet, 0, Wet.Length);
        }

        private static Vector3D Place(int i, int j)
        {
            return _anchor + (Vector3D)(_east * ((_cx + i + 0.5f - Side * 0.5f) * Cell) + _north * ((_cy + j + 0.5f - Side * 0.5f) * Cell));
        }

        // What the square as it is now holds at a place in the world, between its four nearest cells (0 outside it).
        private static float Held(float[] from, Vector3D place)
        {
            Vector3 d = (Vector3)(place - _anchor);
            float x = Vector3.Dot(d, _east) / Cell - _cx + Side * 0.5f - 0.5f, y = Vector3.Dot(d, _north) / Cell - _cy + Side * 0.5f - 0.5f;
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            if (x0 < 0 || y0 < 0 || x0 >= Side - 1 || y0 >= Side - 1)
                return 0f;
            float fx = x - x0, fy = y - y0;
            float top = from[x0 + y0 * Side] + (from[x0 + 1 + y0 * Side] - from[x0 + y0 * Side]) * fx;
            float bottom = from[x0 + (y0 + 1) * Side] + (from[x0 + 1 + (y0 + 1) * Side] - from[x0 + (y0 + 1) * Side]) * fx;
            return top + (bottom - top) * fy;
        }

        /// <summary>Once a frame: keeps the square under the camera and brings a few of its cells up to date.</summary>
        public static void Update(Vector3D camera)
        {
            try
            {
                bool wanted = WeatherState.SkyModel && WeatherState.SkyDrive && WeatherState.TerrainEnabled && WeatherState.Type != WeatherState.TypeDust && WeatherMap.HereValid;
                if (!wanted)
                {
                    if (_laid)
                        Reset();
                    return;
                }

                long now = Stopwatch.GetTimestamp();
                Vector3 up = WeatherState.Up;
                if (!_laid || Vector3D.DistanceSquared(camera, _anchor) > 5000.0 * 5000.0)
                {
                    // Laid out afresh, flat on the ground here: east and north as they are here.
                    bool had = _laid;
                    Vector3D oldAnchor = _anchor;
                    Vector3 oldEast = _east, oldNorth = _north;
                    int oldX = _cx, oldY = _cy;
                    Array.Copy(Wet, Spare, Wet.Length);

                    Vector3 east = WeatherState.East, north = WeatherState.North;
                    if (east.LengthSquared() < 0.5f || north.LengthSquared() < 0.5f)
                        return;

                    Vector3D[] places = null;
                    if (had)
                    {
                        // Where the new cells are, to carry over what the old square held there.
                        places = new Vector3D[Side * Side];
                        for (int j = 0; j < Side; j++)
                            for (int i = 0; i < Side; i++)
                                places[i + j * Side] = camera + (Vector3D)(east * ((i + 0.5f - Side * 0.5f) * Cell) + north * ((j + 0.5f - Side * 0.5f) * Cell));
                    }

                    if (had)
                    {
                        for (int n = 0; n < Wet.Length; n++)
                            Wet[n] = Held(Spare, places[n]);        // (still against the old layout: _anchor and the rest are changed below)
                    }
                    else
                    {
                        Array.Clear(Wet, 0, Wet.Length);
                    }

                    _anchor = camera;
                    _east = east;
                    _north = north;
                    _cx = 0;
                    _cy = 0;
                    _laid = true;
                    for (int n = 0; n < Seen.Length; n++)
                        Seen[n] = now;
                }

                // Moved along with the camera, a whole cell at a time.
                Vector3 off = (Vector3)(camera - _anchor);
                int wantX = (int)Math.Round(Vector3.Dot(off, _east) / Cell), wantY = (int)Math.Round(Vector3.Dot(off, _north) / Cell);
                int dx = wantX - _cx, dy = wantY - _cy;
                if (Math.Abs(dx) >= 2 || Math.Abs(dy) >= 2)
                {
                    Array.Copy(Wet, Spare, Wet.Length);
                    for (int j = 0; j < Side; j++)
                    {
                        for (int i = 0; i < Side; i++)
                        {
                            int si = i + dx, sj = j + dy;
                            Wet[i + j * Side] = si >= 0 && sj >= 0 && si < Side && sj < Side ? Spare[si + sj * Side] : 0f;
                        }
                    }

                    _cx = wantX;
                    _cy = wantY;
                }

                // A few cells brought up to date: what has landed on each since it was last looked at.
                float build = Math.Max(WeatherState.BuildNow, 1f), fade = Math.Max(WeatherState.FadeNow, 1f);
                bool snow = WeatherState.Type == WeatherState.TypeSnow;
                for (int k = 0; k < PerFrame; k++)
                {
                    int n = _next;
                    _next = (_next + 1) % (Side * Side);
                    float seconds = Math.Min((now - Seen[n]) / (float)Stopwatch.Frequency, 5f);
                    Seen[n] = now;

                    Vector3D place = Place(n % Side, n / Side);
                    float rate = 0f;
                    if (Sky.RainOnGround(place, out float falls, out float warmth))
                    {
                        // Snow lands and stays only on ground cold enough for it; rain falls only where it is too warm for snow.
                        float kind = snow ? MathHelper.Clamp((1.5f - warmth) / 2f, 0f, 1f) : MathHelper.Clamp((warmth + 0.5f) / 2f, 0f, 1f);
                        rate = falls * kind;
                    }

                    float held = Wet[n];
                    held += rate * seconds / build;
                    if (rate < 0.01f)
                        held -= seconds / fade;
                    Wet[n] = MathHelper.Clamp(held, 0f, 1f);
                }

                float most = 0f;
                for (int n = 0; n < Wet.Length; n++)
                    most = Math.Max(most, Wet[n]);
                Most = most;
            }
            catch (Exception ex)
            {
                Plugin.Log("Ground map of where the rain lands: " + ex.Message);
                Reset();
            }
        }
    }
}
