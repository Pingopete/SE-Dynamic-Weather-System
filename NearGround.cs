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
    internal static partial class NearGround
    {
        public const int Side = 96;
        public const float Cell = 12.5f;
        // Distinct from measured valleys, including those over 5 km below
        // the survey plane. Remain finite under bilinear interpolation.
        public const float Unknown = -1e8f;
        private const int PerUpdate = 160;

        private static readonly object Gate = new object();
        // Height, liftable snow and local wind gain travel in a single filtered sample.
        private static readonly Vector4 Empty = new Vector4(Unknown, 0f, 0f, 0f);
        private static readonly Vector4[] High = new Vector4[Side * Side];
        private static readonly Vector4[] Spare = new Vector4[Side * Side];
        private static readonly PowderTrail Trail = new PowderTrail();
        private static float _lastTrailBlend = 1f;
        private static long _planet, _picture;
        private static int _loose, _nextCover, _remaining;
        private static Vector3D _anchor;
        private static Vector3 _east, _north;
        private static double _level;
        private static int _cx, _cy, _next, _version;
        private static bool _laid;
        private static WindExposure _wind;
        private static int _nextWind, _windRemaining;
        private static float _windMax, _sweepMax;
        internal static bool Enabled => WeatherState.TerrainEnabled && (WeatherState.SnowDrift > 0.001f || WeatherState.WindMap != 0);

        public static void Reset()
        {
            lock (Gate)
            {
                if (!_laid)
                    return;
                _laid = false;
                Ridges.Clear();
                Native.Reset();
                _version++;
            }
        }

        private const int Again = 4;       // how many places already known are asked about again each update
        private static bool _allKnown;

        // At most half a grid of ground can be visible in the drifting layer.
        // Start filling a whole grid out so descent has time to populate it.
        internal static bool InReach(double distanceSquared, float maxRadius, float ridgeRange = 0f)
        {
            double outer = (double)maxRadius + Math.Max(Side * Cell, ridgeRange);
            return distanceSquared <= outer * outer;
        }

        /// <summary>Each game update: keeps the square under the camera and asks the game about some more of it.</summary>
        public static void Update(MyPlanet planet, Vector3D middle, Vector3D camera)
        {
            try
            {
                if (planet == null || !Enabled)
                {
                    Reset();
                    return;
                }

                lock (Gate)
                {
                    double far = Cell * (Side + 1.0);
                    if (!_laid || planet.EntityId != _planet || Vector3D.DistanceSquared(camera, _anchor) > far * far)
                    {
                        Vector3 east = WeatherState.East, north = WeatherState.North;
                        if (east.LengthSquared() < 0.5f || north.LengthSquared() < 0.5f)
                            return;
                        _anchor = camera;
                        _east = east;
                        _north = north;
                        _level = (camera - middle).Length();
                        _cx = _cy = 0;
                        _planet = planet.EntityId;
                        _next = _loose = _nextCover = 0;
                        Trail.Clear();
                        Native.Reset();
                        _windMax = 0f;
                        _windRemaining = High.Length;
                        _remaining = High.Length;
                        for (int n = 0; n < High.Length; n++)
                            High[n] = Empty;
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
                        _loose = Native.Snowy = 0;
                        _remaining = High.Length;
                        for (int j = 0; j < Side; j++)
                        {
                            for (int i = 0; i < Side; i++)
                            {
                                int si = i + dx, sj = j + dy;
                                Vector4 sample = si >= 0 && sj >= 0 && si < Side && sj < Side ? Spare[si + sj * Side] : Empty;
                                High[i + j * Side] = sample;
                                if (sample.Y > 0f)
                                    _loose++;
                                if (sample.W > 0f) Native.Snowy++;
                            }
                        }

                        _windRemaining = High.Length;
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
                    int asked = 0, again = 0, start = _next;
                    bool changed = false;
                    for (int look = 0; look < High.Length && asked < PerUpdate; look++)
                    {
                        int n = (start + look) % High.Length;
                        bool known = High[n].X > Unknown * 0.5f;
                        if (known && again >= Again)
                        {
                            if (_allKnown)
                                break;
                            continue;
                        }

                        Vector3D place = Place(n);
                        Vector3 outward = (Vector3)(Vector3D.Normalize(place - middle) * average);
                        Vector3D surface = planet.GetClosestSurfacePointLocal(ref outward);
                        float high = (float)(surface.Length() - _level);
                        if (Math.Abs(high - High[n].X) > 0.01f)
                        {
                            if (known) Native.Invalidate(n);
                            changed = true;
                        }
                        High[n].X = high;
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
                        _remaining = High.Length;
                    bool moved = Math.Abs(dx) >= 2 || Math.Abs(dy) >= 2;
                    try { Ridges.Update(planet, middle, camera); }
                    catch (Exception ex)
                    {
                        Ridges.Suspend(planet.EntityId);
                        Plugin.Log("Distant snow survey suspended on this planet: " + ex.Message);
                    }
                    bool cleared = Native.Update(planet, middle, camera, changed || moved);
                    changed |= RefreshWind(changed) || cleared;
                    changed |= RefreshSnow(middle);
                    if (_loose > 0 || Trail.Active)
                    {
                        Vector3D drift = Gusts.Travel(out double seconds, out float strength);
                        Resolved use = Resolved.Now;
                        float wind = Materials.Now.SnowBlows ? WeatherState.WindSpeedSteady * use.SnowDriftLikely : 0f;
                        changed |= Trail.Step(High, _loose > 0, _cx, _cy, _east, _north, drift, seconds,
                            wind, use.SnowDriftWind, strength, _anchor, _windMax, use.SnowDriftLife);
                    }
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

        private static Vector3D Place(int n) => _anchor + (Vector3D)(_east * ((_cx + n % Side - Side * 0.5f + 0.5f) * Cell) + _north * ((_cy + n / Side - Side * 0.5f + 0.5f) * Cell));

        // Heights and wind direction change far less often than the gusts.
        // Spread the work across updates. Avoid uploading wind-only changes
        // when there is no powder for the renderer to lift.
        private static bool _showWind;
        private static bool RefreshWind(bool heightsChanged)
        {
            Vector3 wind = WeatherState.WindDirection;
            Vector2 flow = new Vector2(Vector3.Dot(wind, _east), Vector3.Dot(wind, _north));
            if (_wind.Turned(flow))
            {
                _wind = new WindExposure(flow);
                _windRemaining = High.Length;
            }
            if (heightsChanged)
                _windRemaining = High.Length;
            if (_windRemaining == High.Length)
                _sweepMax = 0f;
            int count = Math.Min(4 * Side, _windRemaining);
            _windRemaining -= count;
            bool changed = false;
            for (int k = 0; k < count; k++)
            {
                int n = _nextWind;
                if (++_nextWind == High.Length)
                    _nextWind = 0;
                float gain = _wind.At(High, n);
                if (gain > _sweepMax)
                    _sweepMax = gain;
                if (High[n].Z != gain)
                {
                    High[n].Z = gain;
                    changed = true;
                }
            }
            // Keep the previous bound until all old values have been visited.
            _windMax = _windRemaining == 0 ? _sweepMax : Math.Max(_sweepMax, _windMax);
            bool newlyVisible = !_showWind && WeatherState.WindMap != 0;
            _showWind = WeatherState.WindMap != 0;
            return newlyVisible || (changed && (_showWind || _loose > 0 || Trail.Active));
        }

        // On the game thread, with the camera's existing height measurement.
        // Without a snow grid only the three points along this profile are needed.
        internal static float WindAt(MyPlanet planet, Vector3D ground, Vector3D middle, double radius)
        {
            if (Enabled)
            {
                if (!_laid || _planet != planet.EntityId)
                    return 0f;
                Vector3 centre = _east * (_cx * Cell) + _north * (_cy * Cell);
                return Sample(High, (Vector3)(ground - _anchor) - centre, _east, _north).Z;
            }

            float Slope(float metres)
            {
                Vector3D point = ground + (Vector3D)WeatherState.WindDirection * metres;
                double height = (planet.GetClosestSurfacePointGlobal(ref point) - middle).Length();
                return (float)(radius - height) / Math.Abs(metres);
            }
            return WindExposure.Gain(Slope(-4 * Cell), Slope(-12 * Cell), Slope(4 * Cell));
        }

        // Follow the same slope limits as the snow overlay. Never treat an
        // unknown neighbour as a cliff or let it supply material.
        internal static float Holds(float west, float east, float south, float north)
        {
            if (Math.Min(Math.Min(west, east), Math.Min(south, north)) < Unknown * 0.5f)
                return 0f;
            float dx = (east - west) / (2f * Cell), dy = (north - south) / (2f * Cell);
            float up = 1f / (float)Math.Sqrt(1f + dx * dx + dy * dy);
            Material snow = Materials.Snow;
            return MathHelper.Clamp((up - snow.SlopeNone) / (snow.SlopeFull - snow.SlopeNone), 0f, 1f);
        }

        // Limit pickup by visible coverage at the scale of a survey cell.
        // WS_Layer uses this same average across the smaller surface patches.
        internal static float Supply(float snow, float powder, float holds)
        {
            float t = MathHelper.Clamp((snow * holds - 0.2f) / (0.62f - 0.2f), 0f, 1f);
            return Math.Min(t * t * (3f - 2f * t), powder * holds * 2.5f);
        }

        internal static float Available(Lying cover, float holds, bool native)
        {
            // A visible layer of settled snow covers the native surface too.
            // Never count buried powder a second time or lift wet native snow.
            if (native && cover.Snow < 0.2f && cover.Wet < 0.01f && cover.Dust < 0.2f)
                return holds;
            return Supply(cover.Snow, cover.LooseSnow, holds);
        }

        private static bool RefreshSnow(Vector3D middle)
        {
            GroundRecord.Picture record = GroundRecord.Take();
            try
            {
                if (record == null || record.Key != _planet || (!record.HasLooseSnow && Native.Snowy == 0))
                {
                    if (_loose == 0)
                        return false;
                    for (int n = 0; n < High.Length; n++)
                        High[n].Y = 0f;
                    _loose = 0;
                    return true;
                }

                // Two rows per update, only while the terrain or record changes.
                // Keep moving even when records arrive faster than a full sweep.
                if (_picture != record.Number)
                {
                    _picture = record.Number;
                    _remaining = High.Length;
                }
                bool changed = false;
                int count = Math.Min(2 * Side, _remaining);
                _remaining -= count;
                for (int i = 0; i < count; i++)
                {
                    int n = _nextCover;
                    _nextCover = (n + 1) % High.Length;
                    float loose = 0f;
                    if (High[n].X > Unknown * 0.5f && n >= Side && n < High.Length - Side && n % Side != 0 && n % Side != Side - 1)
                    {
                        float holds = Holds(High[n - 1].X, High[n + 1].X, High[n - Side].X, High[n + Side].X);
                        if (holds > 0f && (record.HasLooseSnow || High[n].W > 0f))
                        {
                            float height = (float)(_level - record.By.LowRadius) + High[n].X;
                            Lying cover = GroundRecord.At(record, (Vector3)(Place(n) - middle), height);
                            loose = Available(cover, holds, High[n].W > 0f);
                        }
                    }

                    // Avoid uploading the whole texture for imperceptible changes.
                    loose = loose > 0.05f ? (float)Math.Round(loose * 255f) / 255f : 0f;
                    if (loose == High[n].Y)
                        continue;
                    if (High[n].Y > 0f) _loose--;
                    if (loose > 0f) _loose++;
                    High[n].Y = loose;
                    changed = true;
                }
                return changed;
            }
            finally
            {
                GroundRecord.Give(record);
            }
        }

        // Sample the uploaded grid as OverGround does. The visor and local
        // deposition must see the same slope and supply as the visible flakes.
        internal static Vector4 Sample(Vector4[] grid, Vector3 offset, Vector3 east, Vector3 north) =>
            Sample(grid, offset, east, north, null);

        internal static bool PowderAt(Vector3D position, out Vector4 sample, out float level)
        {
            lock (Gate)
            {
                level = (float)_level;
                sample = Empty;
                if (!_laid || (_loose == 0 && !Trail.Active))
                    return false;
                Vector3 centre = _east * (_cx * Cell) + _north * (_cy * Cell);
                sample = Sample(High, (Vector3)(position - _anchor) - centre, _east, _north, Trail);
                return sample.Y > 0.05f;
            }
        }

        private static Vector4 Sample(Vector4[] grid, Vector3 offset, Vector3 east, Vector3 north, PowderTrail trail)
        {
            float x = Vector3.Dot(offset, east) / Cell + (Side - 1) * 0.5f;
            float y = Vector3.Dot(offset, north) / Cell + (Side - 1) * 0.5f;
            if (!(x >= 0f && x < Side - 1 && y >= 0f && y < Side - 1))
                return Empty;
            int n = (int)x + (int)y * Side;
            float u = x - (int)x, v = y - (int)y;
            Vector4 ReadCell(int i)
            {
                Vector4 cell = grid[i];
                if (trail != null)
                    cell = trail.Layer(i, cell);
                return cell;
            }
            Vector4 sample = Vector4.Lerp(Vector4.Lerp(ReadCell(n), ReadCell(n + 1), u),
                Vector4.Lerp(ReadCell(n + Side), ReadCell(n + Side + 1), u), v);
            return sample.X < -3000f ? Empty : sample;
        }

        /// <summary>
        /// For the drawing: the heights (copied only if they have changed since `version`), the middle of the square in the
        /// world, which way east and north run along it, and the level the heights are over. False if there is none.
        /// </summary>
        public static bool Read(Vector4[] into, ref int version, out Vector3D centre, out Vector3 east, out Vector3 north, out float level, out bool loose, out float windMax)
        {
            lock (Gate)
            {
                centre = _anchor + (Vector3D)(_east * (_cx * Cell) + _north * (_cy * Cell));
                east = _east;
                north = _north;
                level = (float)_level;
                windMax = _windMax;
                loose = _laid && (_loose > 0 || Trail.Active);
                if (!_laid)
                    return false;
                // Advance only the display between transport steps. Keep the
                // actual ground, deposition, shadows and physics at their own cadence.
                Gusts.Travel(out double now, out _);
                float blend = Trail.Blend(now);
                if (blend != _lastTrailBlend)
                {
                    _lastTrailBlend = blend;
                    _version++;
                }
                if (version != _version)
                {
                    Array.Copy(High, into, High.Length);
                    // Keep the measured terrain for dust and the ground wind view.
                    // Only the first half follows the airborne base over a cliff.
                    if (into.Length >= 2 * High.Length)
                        Array.Copy(High, 0, into, High.Length, High.Length);
                    Trail.AddTo(into, blend);
                    // W belongs to the native survey only on the CPU. Expose
                    // the pre-transport source separately for the lift view.
                    for (int n = 0; n < High.Length; n++)
                        into[n].W = High[n].Y;
                    version = _version;
                }

                return true;
            }
        }
    }
}
