using System;
using Sandbox.Game.Entities;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// How high the ground really is, all round the camera: a square of the planet's own surface
    /// some twelve hundred metres across, in cells of twelve and a half metres, asked of the game.
    ///
    /// For what lies ON the ground and has to follow it: snow blown along it. The weather model's
    /// idea of the ground is far too rough for that (a cell of its map is most of a kilometre),
    /// and what is on the screen says only where the nearest thing on each line of sight is: the
    /// ground behind a rise is not on it, and a tree is. This is the ground itself.
    ///
    /// Kept as heights over a level (the planet's radius where the square was laid out), in a
    /// square laid flat there and moved along with the camera a whole cell at a time. The game is
    /// asked for a hundred and sixty cells each update, round and round, so the whole of it is
    /// gone over about once a second; a cell not yet asked about is marked as not known.
    /// </summary>
    internal static class NearGround
    {
        public const int Side = 96;
        public const float Cell = 12.5f;
        public const float Unknown = -10000f;
        private const int PerUpdate = 160;

        private static readonly object Gate = new object();
        private static readonly float[] High = new float[Side * Side];
        private static readonly float[] Spare = new float[Side * Side];
        private static Vector3D _anchor;
        private static Vector3 _east, _north;
        private static double _level;
        private static int _cx, _cy, _next, _version;
        private static bool _laid;

        public static void Reset()
        {
            lock (Gate)
            {
                _laid = false;
                _version++;
            }
        }

        private const int Again = 4;       // how many places already known are asked about again each update
        private static bool _allKnown;

        /// <summary>Each game update: keeps the square under the camera and asks the game about some more of it.</summary>
        public static void Update(MyPlanet planet, Vector3D middle, Vector3D camera)
        {
            try
            {
                if (planet == null || WeatherState.SnowDrift <= 0.001f)
                    return;

                lock (Gate)
                {
                    double far = Cell * (Side + 1.0);
                    if (!_laid || Vector3D.DistanceSquared(camera, _anchor) > far * far)
                    {
                        Vector3 east = WeatherState.East, north = WeatherState.North;
                        if (east.LengthSquared() < 0.5f || north.LengthSquared() < 0.5f)
                            return;
                        _anchor = camera;
                        _east = east;
                        _north = north;
                        _level = (camera - middle).Length();
                        _cx = _cy = 0;
                        _next = 0;
                        for (int n = 0; n < High.Length; n++)
                            High[n] = Unknown;
                        _laid = true;
                        _allKnown = false;
                        _version++;
                    }

                    // Moved along with the camera, a whole cell at a time; what comes in at the edge is not known yet.
                    Vector3 off = (Vector3)(camera - _anchor);
                    int wantX = (int)Math.Round(Vector3.Dot(off, _east) / Cell), wantY = (int)Math.Round(Vector3.Dot(off, _north) / Cell);
                    int dx = wantX - _cx, dy = wantY - _cy;
                    if (Math.Abs(dx) >= 2 || Math.Abs(dy) >= 2)
                    {
                        Array.Copy(High, Spare, High.Length);
                        for (int j = 0; j < Side; j++)
                        {
                            for (int i = 0; i < Side; i++)
                            {
                                int si = i + dx, sj = j + dy;
                                High[i + j * Side] = si >= 0 && sj >= 0 && si < Side && sj < Side ? Spare[si + sj * Side] : Unknown;
                            }
                        }

                        _cx = wantX;
                        _cy = wantY;
                        _allKnown = false;
                        _version++;
                    }

                    // Some more of it asked about: what is not known yet (the new edge) as fast as before, and what is known
                    // only a few each update, round and round. (Half of what was asked each update, eighty places, went to
                    // places already known, for as long as the game ran: the ground does not change under them, so that was
                    // nearly five thousand questions a second to the game for the same answers, with the drawing kept
                    // waiting for them. Four a update still goes round the whole square in under a minute.)
                    float average = planet.AverageRadius;
                    int asked = 0, again = 0;
                    bool changed = false;
                    for (int look = 0; look < High.Length && asked < PerUpdate; look++)
                    {
                        int n = (_next + look) % High.Length;
                        bool known = High[n] > Unknown * 0.5f;
                        if (known && again >= Again)
                        {
                            if (_allKnown)
                                break;
                            continue;
                        }

                        Vector3D place = _anchor + (Vector3D)(_east * ((_cx + n % Side - Side * 0.5f + 0.5f) * Cell) + _north * ((_cy + n / Side - Side * 0.5f + 0.5f) * Cell));
                        Vector3 outward = (Vector3)(Vector3D.Normalize(place - middle) * average);
                        Vector3D surface = planet.GetClosestSurfacePointLocal(ref outward);
                        float high = (float)(surface.Length() - _level);
                        changed |= Math.Abs(high - High[n]) > 0.01f;
                        High[n] = high;
                        asked++;
                        if (known)
                        {
                            again++;
                            if (again == Again)
                                _next = (n + 1) % High.Length;
                        }
                    }

                    // (All known, if a whole look round found nothing more to ask than the few asked again.)
                    _allKnown = asked <= again;
                    if (changed)
                        _version++;     // (only then: the drawing sends the whole square to the card again each time this moves on)
                }
            }
            catch (Exception ex)
            {
                Plugin.Log("Ground near the camera: " + ex.Message);
                Reset();
            }
        }

        /// <summary>
        /// For the drawing: the heights (copied only if they have changed since `version`), the middle of the square in the
        /// world, which way east and north run along it, and the level the heights are over. False if there is none.
        /// </summary>
        public static bool Read(float[] into, ref int version, out Vector3D centre, out Vector3 east, out Vector3 north, out float level)
        {
            lock (Gate)
            {
                centre = _anchor + (Vector3D)(_east * (_cx * Cell) + _north * (_cy * Cell));
                east = _east;
                north = _north;
                level = (float)_level;
                if (!_laid)
                    return false;
                if (version != _version)
                {
                    Array.Copy(High, into, High.Length);
                    version = _version;
                }

                return true;
            }
        }
    }
}
