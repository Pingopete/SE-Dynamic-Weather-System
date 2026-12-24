using System;
using System.Diagnostics;
using Sandbox.Game.Entities;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The rain heard from under cover goes by how near the open is: loud, clear and from its own side at the mouth of a
    /// hangar, falling off and growing dull with the way the sound has to come, and deep inside only the drumming on the roof.
    ///
    /// Where a grid's map of rooms covers the head, the way is looked for in that (RainNearSearch). Where none does, in caves,
    /// under overhangs, under small grids, it goes by the way one came in and a few rays (RainNear.Rays.cs).
    ///
    /// One slider (WeatherState.IndoorRainNear): 0 is off, nothing is worked out and every sound is exactly as without this;
    /// at 1 the figures below hold, at 2 the fall in decibels, the dulling and the side are twice as much.
    ///
    /// Realistic Sound Plus already turns our rain down under cover (LocalWeatherSound.Listener), by how much of the sky is
    /// covered: about the same everywhere under a roof, the mouth of a hangar as well. The two are never put on top of each
    /// other. For our own interior voice this one takes the place of that, all of it at slider 1. The game's two rain loops
    /// RSP turns down itself, where we cannot take it back: for those the lower of the two holds.
    ///
    /// The game's thread alone.
    /// </summary>
    internal static partial class RainNear
    {
        internal const float EaseSeconds = 0.5f;        // how gently all of it follows
        internal const float MostDbSecond = 9f;         // and never faster than this: a door that opens is heard to open, with no jump
        internal const float LeastDb = -45f;
        internal const float DrumDb = -10f;             // the drumming right under a roof, against the rain at the mouth of an opening
        internal const float DrumFar = 4f;              // metres to the roof's top at which half of that is left
        internal const float DeckDb = 8f;               // less of it for every deck between
        internal const float DrumClear = 0.4f;
        internal const float Dullest = 700f, Clearest = 8000f;     // Hz: the low-pass of the interior voice with nothing and with all of the treble left
        internal const float SideMost = 0.6f;           // of the power moved to the side of a single opening (6 dB between the two)
        internal const float LandsMost = 0.6f;          // of the power that the rain landing outside has, in the mouth of an opening
        private static readonly long Slice = Stopwatch.Frequency / 33000;       // 0.03 ms at an update, for as long as a search runs
        private static readonly long Again = Stopwatch.Frequency / 2;

        /// <summary>What a place is to the ear, before any easing.</summary>
        internal struct Place
        {
            public float Open, Drum, Clear;     // power against that in the mouth of an opening; how much of the treble is left
            public Vector3 Towards;             // in the world, as long as it is sure
            public float Way;                   // metres to the nearest opening, for the status line
            public static Place Outside => new Place { Open = 1f, Clear = 1f };
        }

        private static readonly RainNearSearch Search = new RainNearSearch();
        private static float _dial, _db, _clear = 1f, _lands = 1f;
        private static Vector3 _towards;
        private static Place _wanted = Place.Outside;
        private static bool _known, _failed;
        private static string _by = "";

        internal static bool On => _dial > 0f;

        /// <summary>1 less the share of the power that is still the rain landing outside: what LocalWeatherSound's mix goes to under cover, as its angle (1: all interior).</summary>
        internal static float Under { get; private set; } = 1f;

        /// <summary>What the interior rain is to be multiplied by, before Realistic Sound Plus has its say.</summary>
        internal static float Gain { get; private set; } = 1f;

        /// <summary>The low-pass on the interior voice, Hz; 0: none at all.</summary>
        internal static float Cutoff { get; private set; }

        /// <summary>How much of the power goes to the right (or left, below 0) for the opening's side.</summary>
        internal static float Lean { get; private set; }

        /// <summary>The share of the power that is the rain landing outside.</summary>
        internal static float Lands => _lands * Math.Min(_dial, 1f);

        /// <summary>What the interior voice is to be multiplied by, where Realistic Sound Plus's muffling has already left `leaves` of it: that is given back as far as the slider is up.</summary>
        internal static float InPlaceOf(float leaves) => Gain * (float)Math.Pow(MathHelper.Clamp(leaves, 0.1f, 1f), -Math.Min(_dial, 1f));

        /// <summary>Of two that turn the same sound down for the same walls, only the lower holds: what is left to do for this one where the other has already done `done`.</summary>
        internal static float Rest(float gain, float done) => done >= 1f ? gain : Math.Min(gain / Math.Max(done, 0.001f), 1f);

        /// <summary>How loud the drumming on a roof is, by the metres to its top and the decks there are up to there, it among them. Below 0 metres: no roof that the rain falls on.</summary>
        internal static float Drumming(float up, int decks) =>
            up < 0f ? 0f : (float)Math.Pow(10.0, (DrumDb - DeckDb * Math.Max(decks - 1, 0)) / 10.0) / (1f + up * up / (DrumFar * DrumFar));

        /// <summary>The new figures of a place, taken on its way by Step.</summary>
        internal static void Take(Place place, float dial)
        {
            _dial = dial > 0f ? Math.Min(dial, 2f) : 0f;       // (not a number is 0 too)
            _wanted = place;
            if (!_known)
            {
                // (Come into the world, or the slider just moved up: nothing to come from.)
                _known = true;
                Aims(out _db, out _clear, out _lands);
                _towards = Sure(place);
            }
        }

        private static Vector3 Sure(Place place) => place.Open + place.Drum > 0f ? place.Towards * (place.Open / (place.Open + place.Drum)) : Vector3.Zero;

        private static void Aims(out float db, out float clear, out float lands)
        {
            float all = Math.Min(_wanted.Open + _wanted.Drum, 1f);
            db = Math.Max(10f * (float)Math.Log10(Math.Max(all, 1e-6f)), LeastDb);
            clear = _wanted.Open + _wanted.Drum > 0f ? (_wanted.Open * _wanted.Clear + _wanted.Drum * DrumClear) / (_wanted.Open + _wanted.Drum) : 0f;
            float near = MathHelper.Clamp((_wanted.Open - 0.45f) / 0.55f, 0f, 1f);
            lands = LandsMost * near * near * (3f - 2f * near);
        }

        /// <summary>Every update: the figures go on their way, and what the voices are to be set to is worked out. right, forward: the camera's.</summary>
        internal static void Step(float dt, Vector3 right, Vector3 forward, float sides)
        {
            if (!On)
            {
                Rests();
                return;
            }
            Aims(out float db, out float clear, out float lands);
            float part = 1f - (float)Math.Exp(-dt / EaseSeconds), most = MostDbSecond * dt / _dial;
            _db += MathHelper.Clamp((db - _db) * part, -most, most);
            _clear += (clear - _clear) * part;
            _lands += MathHelper.Clamp((lands - _lands) * part, -dt, dt);
            _towards += (Sure(_wanted) - _towards) * part;
            if (!_towards.IsValid() || float.IsNaN(_db) || float.IsNaN(_clear))
            {
                _known = false;
                Rests();
                return;
            }

            Gain = (float)Math.Pow(10.0, _db * _dial / 20.0);
            float behind = Math.Max(-Vector3.Dot(_towards, forward), 0f);
            Cutoff = Dullest * (float)Math.Pow(Clearest / Dullest, Math.Pow(MathHelper.Clamp(_clear, 0f, 1f), _dial)) * (1f - RainSides.Dulled * Math.Min(_dial, 1f) * behind);
            Lean = Vector3.Dot(_towards, right) * SideMost * _dial * MathHelper.Clamp(sides, 0f, 1f);
            Under = (float)(Math.Acos(Math.Sqrt(MathHelper.Clamp(Lands, 0f, 1f))) * 2.0 / Math.PI);
        }

        private static void Rests()
        {
            Gain = Under = 1f;
            Cutoff = Lean = 0f;
        }

        /// <summary>
        /// The sheets' side and the opening's as one: what of the power to move, for a voice whose sheets come to `sheets`, under
        /// the sound guard's ceiling. The more all of it comes in from one way, the less a sheet beyond the walls can draw it to
        /// another: in the mouth of a hangar little of it is left, under a roof on posts or deep inside, where it comes from all
        /// round, all of it.
        /// </summary>
        internal static float Sides(float sheets, float together)
        {
            if (!On || _towards == Vector3.Zero)
                return sheets;
            sheets *= 1f - Math.Min(_dial, 1f) * Math.Min(_towards.Length(), 1f);
            float room = together > 0.01f ? SoundGuard.Ceiling / together : 10f, most = MathHelper.Clamp(room * room - 1f, 0f, 0.85f);
            return MathHelper.Clamp(sheets + Lean, -most, most);
        }

        // ---- in the game ----------------------------------------------------------------------------------------------------

        private static Scene.NearView _view;
        private static Vector3I _startedAt;
        private static long _startedWhen, _startedFlood, _slowest;
        private static bool _startedChanged, _finished;
        private static Vector3I _searchMin, _facesMin;      // the map's low corner for the search under way, and for the one that is weighed
        private static int _heights = 9;
        private static Vector3D _heightsAt;
        private const double HeightStep = 12.0;

        /// <summary>
        /// Some twelve times a second, from LocalWeatherSound's own slow beat. where: 0 no rain, 1 it lands on them, 2 they are
        /// out of it. aboard: the grid whose sealed cockpit they sit in, or none.
        /// </summary>
        internal static void Measure(long now, Vector3D head, int where, MyCubeGrid aboard)
        {
            float dial = WeatherState.IndoorRainNear;
            if (!(dial > 0f) || _failed)
            {
                if (On)
                    Stop();
                return;
            }

            try
            {
                Trail(head, where);
                if (where != 2)
                {
                    _rays = false;
                    if (where == 1)
                    {
                        _by = "in the open";
                        Take(Place.Outside, dial);
                    }
                    else if (_known)
                        _dial = Math.Min(dial, 2f);
                    return;
                }

                if (!_known)
                    Take(new Place { Open = 0.05f, Clear = 0.3f }, dial);       // (nothing known yet: softly, and up from there)
                bool mapped = Scene.NearAt(head, aboard, ref _view);
                if (!mapped && aboard != null)
                {
                    // (Nothing over the ship but the sky: the rain drums on the canopy itself, as loud as ever.)
                    _rays = false;
                    _by = "canopy";
                    Take(Place.Outside, dial);
                    return;
                }

                _rays = !mapped;
                if (!mapped)
                {
                    Search.Drop();
                    _finished = false;
                    if (RaysSay(head, out Place seen))
                        Take(seen, dial);
                    return;
                }

                Vector3 at = _view.Local(head);
                var cell = new Vector3I((int)Math.Round(at.X), (int)Math.Round(at.Y), (int)Math.Round(at.Z));
                bool other = _view.Other;
                bool stale = other || _view.Flood != _startedFlood || _view.Changed != _startedChanged;
                if (stale || cell != _startedAt || (_view.Changed && now - _startedWhen > Again))
                {
                    // (One under way is let finish first, but for one of another grid: whoever runs would never hear of any.)
                    if (!Search.Running || other)
                        Start(now, head, cell, stale || _view.Changed);
                }

                if (_finished)
                {
                    Search.Weigh(at + (Vector3)(_view.Min - _facesMin), out float open, out float clear, out Vector3 towards, out float nearest);
                    float drum = Drumming(Search.RoofUp, Search.Decks);
                    if (aboard != null)
                    {
                        // (Under a roof in a closed cockpit: half of what is heard outside it, and duller.)
                        open *= 0.5f;
                        clear *= 0.6f;
                    }
                    else if (_view.Seat && Search.RoofUp >= 0f && Search.RoofUp <= 2f * _view.Cell)
                        drum = 1f;
                    _by = "by the rooms";
                    Take(new Place { Open = open, Clear = clear, Drum = drum, Way = nearest, Towards = (Vector3)Vector3D.TransformNormal(towards, _view.Grid.PositionComp.WorldMatrixRef) }, dial);
                }
            }
            catch (Exception ex)
            {
                _failed = true;
                Stop();
                Plugin.Log("Indoor rain by distance is off until the next start: " + ex.Message);
            }
        }

        private static void Start(long now, Vector3D head, Vector3I cell, bool forget)
        {
            if (_view.Other)
            {
                _finished = false;
                Search.Drop();
                _view.Other = false;
            }
            if (forget)
                Search.Forget();
            _startedAt = cell;
            _startedWhen = now;
            _startedFlood = _view.Flood;
            _startedChanged = _view.Changed;
            if (_heights > 8 && Vector3D.DistanceSquared(head, _heightsAt) > 36.0)
            {
                _heights = 0;
                _heightsAt = head;
            }
            _grid = _view.Grid;
            _searchMin = _view.Min;
            Search.Begin(_view.Map, _view.Dims, cell, _view.Cell, _view.UpWay, _view.Shut && !_view.Changed, WallsAt);
        }

        private static MyCubeGrid _grid;
        private static readonly Func<Vector3I, byte> WallsAt = cell => Scene.NearWalls(_grid, cell + _searchMin);

        // The ground's nine heights round the head: one an update, as the game has them (its own height map, so not what has been dug).
        private static void Heights()
        {
            if (_heights > 8 || _view.Grid == null)
                return;
            var planet = Planets.Under(Planets.Now)?.Planet;
            if (planet == null)
            {
                Search.GroundStep = 0f;
                _heights = 9;
                return;
            }
            Vector3 up = WeatherState.Up, a = Vector3.CalculatePerpendicularVector(up), b = Vector3.Cross(up, a);
            if (_heights == 0)
                Search.GroundStep = 0f;
            Vector3D place = _heightsAt + (Vector3D)(a * (_heights % 3 - 1) + b * (_heights / 3 - 1)) * HeightStep;
            Vector3D ground = planet.GetClosestSurfacePointGlobal(ref place);
            Search.Ground[_heights] = (float)Vector3D.Dot(ground - _heightsAt, up) / _view.Cell;
            if (++_heights <= 8)
                return;
            MatrixD to = _view.Grid.PositionComp.WorldMatrixNormalizedInv;
            Search.GroundAt = _view.Local(_heightsAt);
            Search.GroundA = (Vector3)Vector3D.TransformNormal((Vector3D)a, to);
            Search.GroundB = (Vector3)Vector3D.TransformNormal((Vector3D)b, to);
            Search.GroundUp = (Vector3)Vector3D.TransformNormal((Vector3D)up, to);
            Search.GroundStep = (float)HeightStep / _view.Cell;
            _startedAt = new Vector3I(int.MinValue, 0, 0);      // (and once more, knowing the ground)
        }

        /// <summary>Every update: a slice of the search or a ray, if there is any to do.</summary>
        internal static void Work(Vector3D head)
        {
            if (!On || _failed)
                return;
            try
            {
                if (_rays || _trailDue)
                    OneRay(head);
                if (_view.Grid == null || _view.Grid.Closed)
                    return;
                Heights();
                if (!Search.Running)
                    return;
                long began = Stopwatch.GetTimestamp();
                if (Search.Step(Slice))
                {
                    _finished = true;
                    _facesMin = _searchMin;
                }
                _slowest = Math.Max(_slowest, Stopwatch.GetTimestamp() - began);
            }
            catch (Exception ex)
            {
                _failed = true;
                Stop();
                Plugin.Log("Indoor rain by distance is off until the next start: " + ex.Message);
            }
        }

        internal static void Stop()
        {
            _dial = 0f;
            _known = _finished = _rays = false;
            _wanted = Place.Outside;
            _db = 0f;
            _clear = _lands = 1f;
            _towards = Vector3.Zero;
            _view = default(Scene.NearView);
            _grid = null;
            _heights = 9;
            _heightsAt = Vector3D.Zero;
            _startedAt = new Vector3I(int.MinValue, 0, 0);
            Search.GroundStep = 0f;
            Search.Drop();
            Rests();
            LoseTrail();
        }

        internal static string Status
        {
            get
            {
                if (!On)
                    return "";
                var c = System.Globalization.CultureInfo.InvariantCulture;
                return " | Open " + _wanted.Open.ToString("P0", c) + " (" + _by + ", " + _wanted.Way.ToString("0.0", c) + " m), roof " + _wanted.Drum.ToString("P0", c)
                    + ", " + (_db * _dial).ToString("0.0", c) + " dB, " + Cutoff.ToString("0", c) + " Hz, side " + Lean.ToString("+0.00;-0.00;0", c)
                    + (_rays ? "" : ", " + Search.Cells + " cells, slice at most " + (_slowest * 1000.0 / Stopwatch.Frequency).ToString("0.000", c) + " ms");
            }
        }
    }
}
