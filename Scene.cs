using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using VRage.Game.Entity;
using HarmonyLib;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Game-thread model of what is around the camera, kept deliberately small:
    ///
    ///   - the ground: one build-up record for everything that is not a tracked object
    ///     (terrain, far grids, loose items);
    ///   - a handful of nearby grids, each with its own build-up record and its own sealed-room
    ///     map;
    ///   - the local character, with its own record.
    ///
    /// Each record is six numbers for each of water, snow and dust (see <see cref="DepositRecord"/>).
    /// Nothing is tracked per block. The render side gets a short table of boxes each frame; a pixel
    /// finds the box it is in and uses that object's record and map.
    ///
    /// Sealed-room maps are worked out here with the same block-by-block airtightness rules the
    /// game uses for pressurisation, one grid at a time, a millisecond per frame, and packed
    /// side by side into one 3D texture.
    /// </summary>
    internal static partial class Scene
    {
        public const int MaxEntries = 8;
        private const int MaxGrids = 6;

        /// <summary>Largest box mapped along any axis, in cells. Bigger grids are mapped in a window around the camera.</summary>
        private const int MaxAxis = 192;
        private const int MaxAtlasWidth = 2048;
        private const long MaxAtlasBytes = 96L * 1024 * 1024;
        private const double SearchRadius = 150.0;
        private const int RetrackTicks = 30;
        private const int DepositTicks = 6;
        private const int ShareTicks = 15;

        /// <summary>Marks a character's entry in the table (in place of a map offset).</summary>
        public const float CharacterEntry = -2f;
        private const float CharacterMargin = 0.35f;

        private static readonly long StepBudget = Stopwatch.Frequency / 1000;   // 1 ms of flood per frame
        private static readonly long RefreshDelay = Stopwatch.Frequency * 3;    // rest before a grid that has changed is mapped again

        // A grid is mapped again only when something its map depends on has changed (see TrackedGrid.Changed); and,
        // in case a change was ever missed, once in this long whether or not anything has. (Every grid used to be
        // mapped again three seconds after its last map was done, for ever: about a millisecond of every update, and
        // the result thrown away because nothing was different.)
        private static readonly long SafetyDelay = Stopwatch.Frequency * 60;
        private const int ChangeTicks = 10;     // how often the doors and the rest are looked at for changes, in updates

        internal struct Entry
        {
            public MatrixD WorldInv;
            public Vector3D Scale;   // local metres -> box units, per axis
            public Vector3D Offset;  // added after scaling
            public Vector3 Size;     // box size in those units
            public float AtlasX;     // where this grid's sealed-room map starts in the atlas, or -1
            public BuiltUp Built;    // how wet each of its sides is, and how much snow and dust lies on it

            /// <summary>Velocity of the falling material relative to this object, world axes, m/s (wind + fall - the object's own motion).</summary>
            public Vector3 Flow;

            /// <summary>Rain drops on this object: how far they have been carried so far (object frame, metres, wrapped), the length of that path, and how fast they are being carried now.</summary>
            public Vector3 Moved;
            public float Path;
            public Vector3 Rate;

            /// <summary>The same for medium and small drops. (The three above are for large ones.)</summary>
            public Vector3 MovedM, RateM, MovedS, RateS;
            public float PathM, PathS;

            /// <summary>Which entity this is, and "up" and the air past it in its own frame. For the rain drop simulation.</summary>
            public long Id;
            public Vector3 UpLocal, AirLocal;

            /// <summary>
            /// The camera is being carried along with this object (a ship being flown, say). Positions on
            /// it are then worked out from where the camera was when this entry was taken, not where it
            /// is at the moment of drawing: see <see cref="Frame.CameraThen"/>.
            /// </summary>
            public bool Rides;

            /// <summary>The player is seated in or flying this grid.</summary>
            public bool Own;
        }

        internal sealed class Atlas
        {
            public byte[] Data;
            public int X, Y, Z;
            public int Version;
        }

        internal sealed class Frame
        {
            public readonly Entry[] Entries = new Entry[MaxEntries];
            public int Count;
            public Vector3 GroundRow0, GroundRow1, GroundRow2;

            /// <summary>The same flow for anything standing still: wind + fall.</summary>
            public Vector3 GroundFlow;

            /// <summary>Rain drops on anything standing still, world axes: see <see cref="Entry.Moved"/>.</summary>
            public Vector3 GroundMoved;
            public float GroundPath;
            public Vector3 GroundRate;
            public Vector3 GroundMovedM, GroundRateM, GroundMovedS, GroundRateS;
            public float GroundPathM, GroundPathS;

            /// <summary>A clock for how drops come and go, in seconds that pass faster the harder it rains (wrapped), and how fast it is running.</summary>
            public float Supply, SupplyRate;

            /// <summary>Which way the surface the camera is looking at faces, world axes; zero when not known. For the rain drop simulation.</summary>
            public Vector3 ViewedNormal;

            /// <summary>
            /// Where the camera was at the moment the entries were taken. An entry's place and the camera's
            /// place must come from the same moment. The game draws a moving ship where it is at draw time,
            /// up to one update later than the entry was taken, by a different amount every frame; pairing
            /// the old ship position with the new camera position put everything on the ship in the wrong
            /// place by the ship's speed times that gap, which showed as the rain jumping about in flight.
            /// For an object the camera rides on, the camera's place within it hardly changes, so the
            /// pair taken together is right whatever the gap.
            /// </summary>
            public Vector3D CameraThen;

            /// <summary>Which way the surfaces around the camera really face, one map for each level of the drop simulation; null when that is switched off, and an entry is null until it is built.</summary>
            public SurfaceMap[] Surfaces;

            /// <summary>All the glass of the grids followed now (Scene.Glass.cs); null until there is any list. The array is never changed, only replaced.</summary>
            public GlassList[] Glass;

            /// <summary>Stopwatch time the drop travel was last added up, so the render side can carry it on to the moment it draws.</summary>
            public long MotionTicks;

            /// <summary>What has built up on everything that is not a tracked object (the ground frame's sides: east, up and north first), and the deepest of any material on anything.</summary>
            public BuiltUp GroundBuilt;
            public float MaxDepth;
            public Atlas Atlas;

            /// <summary>Centre of the planet the camera is on, and how far out its terrain can reach. Radius 0 = not on a planet.</summary>
            public Vector3D PlanetCentre;
            public float PlanetRadius;
        }

        private sealed class TrackedGrid
        {
            public MyCubeGrid Grid;
            public DepositRecord Record;

            /// <summary>Latest flood result, one byte per cell: <see cref="ShelterFlood.Sealed"/> where outside air cannot reach.</summary>
            public byte[] Map;

            /// <summary>
            /// Per cell, how much of the grid's build-up reaches it, 0 to 1. Open cells creep up to 1 while
            /// a storm is delivering; sealed cells creep down to 0. This is what makes a room that has just
            /// been opened fill gradually, and one that has just been closed clear gradually.
            /// </summary>
            public float[] Share;
            public long LastShare;

            /// <summary>Per cell: <see cref="KindAir"/>, <see cref="KindSolid"/> or <see cref="KindPane"/>.</summary>
            public byte[] Kind;
            public Vector3I MapMin;
            public Vector3I MapDims;
            public int SealedCells;
            public long LastFlood;
            public long LastSeen;
            public int AtlasX = -1;
            public double Volume;

            /// <summary>
            /// Something the map depends on has changed since the map was last begun, so it is to be worked out again:
            /// a block built, ground down, damaged or removed (the game says so, see <see cref="Hook"/>), or a door
            /// opened or closed, the mapped box moved, or the way up turned (looked at a few times a second, see
            /// <see cref="NoteChanges"/>). True to begin with: nothing is known of a grid just come upon.
            /// </summary>
            public volatile bool Changed = true;

            /// <summary>Where this grid's glass is (Scene.Glass.cs), when that was last looked up, and whether a block has changed since.</summary>
            public GlassList Glass;
            public long GlassMade;
            public volatile bool GlassChanged = true;

            /// <summary>The grid's doors as they were when the map was last begun, and what they and the rest came to then (see <see cref="Fingerprint"/>).</summary>
            public readonly List<Sandbox.ModAPI.IMyDoor> Doors = new List<Sandbox.ModAPI.IMyDoor>();
            public long Print;

            /// <summary>Whether the game has been asked to say when this grid's blocks change, and what it was given to call.</summary>
            public bool Hooked;
            public readonly Action<MySlimBlock> OnBlock;
            public readonly Action<MyCubeGrid, MyCubeGrid> OnGrids;

            public TrackedGrid()
            {
                OnBlock = BlockChanged;
                OnGrids = GridsChanged;
            }

            // Called by the game, on whichever thread it changes blocks on: all it does is leave a note.
            private void BlockChanged(MySlimBlock block)
            {
                Changed = true;
                GlassChanged = true;
            }

            private void GridsChanged(MyCubeGrid one, MyCubeGrid other)
            {
                Changed = true;
                GlassChanged = true;
            }
        }

        // Asks the game to say when a tracked grid's blocks change: one added or removed, one welded up, ground down
        // or damaged (a block seals only once it is built up to its last stage), the grid split or merged. Taken back
        // again (Unhook) the moment the grid stops being tracked, and for every grid when the plugin is unloaded or
        // reloaded: a call left behind would be into a copy of the plugin that is no longer there.
        private static void Hook(TrackedGrid tracked)
        {
            if (tracked.Hooked || tracked.Grid == null)
                return;

            // (Marked first: if one of these were ever to fail, Unhook still takes back whichever were given.)
            tracked.Hooked = true;
            tracked.Changed = true;     // whatever happened while nothing was listening
            try
            {
                MyCubeGrid grid = tracked.Grid;
                grid.OnBlockAdded += tracked.OnBlock;
                grid.OnBlockRemoved += tracked.OnBlock;
                grid.OnBlockIntegrityChanged += tracked.OnBlock;
                grid.OnGridSplit += tracked.OnGrids;
                grid.OnGridMerge += tracked.OnGrids;
            }
            catch (Exception ex)
            {
                Plugin.Log("Sealed rooms: could not listen for changes to a grid (" + ex.Message + "); it is mapped again every minute all the same.");
            }
        }

        private static void Unhook(TrackedGrid tracked)
        {
            if (!tracked.Hooked || tracked.Grid == null)
                return;

            tracked.Hooked = false;
            MyCubeGrid grid = tracked.Grid;
            try { grid.OnBlockAdded -= tracked.OnBlock; } catch { }
            try { grid.OnBlockRemoved -= tracked.OnBlock; } catch { }
            try { grid.OnBlockIntegrityChanged -= tracked.OnBlock; } catch { }
            try { grid.OnGridSplit -= tracked.OnGrids; } catch { }
            try { grid.OnGridMerge -= tracked.OnGrids; } catch { }
        }

        private static readonly object Sync = new object();
        private static readonly Frame Shared = new Frame();
        private static readonly List<TrackedGrid> Tracked = new List<TrackedGrid>();

        /// <summary>Game thread: the grids being tracked now, nearest first.</summary>
        internal static void GetTrackedGrids(List<MyCubeGrid> into)
        {
            foreach (TrackedGrid tracked in Tracked)
            {
                if (tracked.Grid != null && !tracked.Grid.Closed)
                    into.Add(tracked.Grid);
            }
        }
        private static readonly Dictionary<long, DepositRecord> Records = new Dictionary<long, DepositRecord>();

        /// <summary>Grids that recently dropped out of the tracked set, with their maps, kept for a couple of minutes.</summary>
        private static readonly Dictionary<long, TrackedGrid> Known = new Dictionary<long, TrackedGrid>();
        private static readonly long KnownLifetime = Stopwatch.Frequency * 120;
        private static readonly DepositRecord Ground = new DepositRecord();
        private static readonly List<MyEntity> Nearby = new List<MyEntity>();
        private static readonly List<KeyValuePair<double, MyCubeGrid>> Candidates = new List<KeyValuePair<double, MyCubeGrid>>();
        private static readonly ShelterFlood Flood = new ShelterFlood();
        private static readonly Func<Vector3I, Vector3I, bool> BlockedDelegate = IsBlocked;

        /// <summary>How far rain drops have been carried on one object. Added up every update; never worked out from the clock.</summary>
        private sealed class DropTravel
        {
            // One of each per drop size (WeatherState.DropLarge, DropMedium, DropSmall).
            public Vector3 Flow;
            public bool HasFlow;
            public readonly Vector3D[] Moved = new Vector3D[WeatherState.DropSizes];
            public readonly double[] Path = new double[WeatherState.DropSizes];
            public long LastSeen;
        }

        private static readonly MyEntity[] EntryEntities = new MyEntity[MaxEntries];
        private static bool _cameraHooked;

        /// <summary>Whether CameraSent is called as the camera goes to the renderer.</summary>
        internal static bool CameraHooked => _cameraHooked;

        /// <summary>
        /// Hooks the moment the game hands the camera to the renderer for a frame. See <see cref="CameraSent"/>.
        /// </summary>
        public static bool ApplyCameraHook(Harmony harmony)
        {
            try
            {
                var method = AccessTools.Method(AccessTools.TypeByName("VRageRender.MyRenderProxy"), "SetCameraViewMatrix");
                if (method == null)
                {
                    Plugin.Log("Camera hook not found; rain on a ship in flight may shift with its speed.");
                    return false;
                }

                harmony.Patch(method, postfix: new HarmonyMethod(typeof(Scene), nameof(CameraSent)));
                _cameraHooked = true;
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log("Camera hook failed: " + ex.Message);
                return false;
            }
        }

        // The renderer draws a frame from a camera and a set of object positions that the game sends
        // together. To place a pixel on a ship, the shader needs that ship's position and the camera's
        // position as a pair from one such moment; then, for a ship the camera rides on, it does not
        // matter which frame the renderer is actually drawing, because the camera's place within the
        // ship is the same in all of them. This is that moment: the camera is being sent, and every
        // tracked object is where it will be sent as. (Taking the camera in the plugin's own update
        // instead was one game update out of step with the ship, which shifted all the rain on a
        // moving ship by its speed times one update.)
        private static void CameraSent(Vector3D cameraPosition)
        {
            try
            {
                lock (Sync)
                {
                    Shared.CameraThen = cameraPosition;
                    for (int i = 0; i < Shared.Count; i++)
                    {
                        MyEntity entity = EntryEntities[i];
                        if (entity != null && !entity.Closed && entity.PositionComp != null)
                            Shared.Entries[i].WorldInv = entity.PositionComp.WorldMatrixNormalizedInv;
                    }
                }

                RainStops.CameraSent(cameraPosition);
            }
            catch
            {
                // Never let this reach the game's camera code.
            }
        }

        private static Vector3D _cameraThen;
        private static Vector3 _cameraVelocity;
        private static long _cameraTicks;
        private const double TravelWrap = 2048.0;
        private const double SupplyWrap = 1024.0;
        private static double _supply;
        private static readonly Dictionary<long, DropTravel> Travels = new Dictionary<long, DropTravel>();
        private static readonly DropTravel GroundTravel = new DropTravel();
        private static readonly List<long> StaleTravels = new List<long>();
        private static long _lastTravel;

        private static DepositRecord _character;
        private static long _characterId;
        private static TrackedGrid _floodTarget;
        private static MyCubeGrid _floodGrid;
        private static Atlas _atlas;
        private static bool _atlasDirty;
        private static int _atlasVersion;
        private static int _tick;
        private static long _lastDeposit;
        private static long _floodStarted;
        private static double _lastFloodSeconds;
        private static bool _idle = true;
        private static object _session;
        private static Vector3D _planetCentre;
        private static float _planetRadius;
        private static int _idlePlanet;      // updates since the planet was last looked for while idle

        /// <summary>Deepest ground value of the material in use, for the shader's fallback path when the table is not reaching it.</summary>
        public static float FallbackAmount;

        /// <summary>Whether the tracking of the scene is asleep (nothing falling here and nothing built up). For the ground fault view's words.</summary>
        public static bool Idle => _idle;

        /// <summary>Render thread: copies the current table.</summary>
        public static void CopyFrame(Frame destination)
        {
            lock (Sync)
            {
                Array.Copy(Shared.Entries, destination.Entries, MaxEntries);
                destination.Count = Shared.Count;
                destination.GroundRow0 = Shared.GroundRow0;
                destination.GroundRow1 = Shared.GroundRow1;
                destination.GroundRow2 = Shared.GroundRow2;
                destination.GroundBuilt = Shared.GroundBuilt;
                destination.MaxDepth = Shared.MaxDepth;
                destination.Atlas = Shared.Atlas;
                destination.PlanetCentre = Shared.PlanetCentre;
                destination.PlanetRadius = Shared.PlanetRadius;
                destination.GroundFlow = Shared.GroundFlow;
                destination.GroundMoved = Shared.GroundMoved;
                destination.GroundPath = Shared.GroundPath;
                destination.GroundRate = Shared.GroundRate;
                destination.GroundMovedM = Shared.GroundMovedM; destination.GroundPathM = Shared.GroundPathM; destination.GroundRateM = Shared.GroundRateM;
                destination.GroundMovedS = Shared.GroundMovedS; destination.GroundPathS = Shared.GroundPathS; destination.GroundRateS = Shared.GroundRateS;
                destination.Supply = Shared.Supply;
                destination.ViewedNormal = Shared.ViewedNormal;
                destination.CameraThen = Shared.CameraThen;
                destination.Surfaces = Shared.Surfaces;
                destination.Glass = Shared.Glass;
                destination.SupplyRate = Shared.SupplyRate;
                destination.MotionTicks = Shared.MotionTicks;
            }
        }

        public static void Update()
        {
            try
            {
                var camera = MySector.MainCamera;
                object session = MySession.Static;
                if (session == null || camera == null)
                {
                    Reset();
                    return;
                }

                long now = Stopwatch.GetTimestamp();
                if (!ReferenceEquals(session, _session))
                {
                    // Entity ids mean nothing in another world. What lay on the things of this one is taken up from it (Scene.Keep.cs).
                    Reset();
                    _session = session;
                    Keep(now);
                }

                DropGone(now);
                float deepest = DeepestRecord();
                // (Awake for a few seconds after a world is taken up, whatever there is: the grids round the camera are found only
                // while awake, and until they are, what lies on them counts for nothing here.)
                // (And while drops land on glass for any other cause than rain: in cloud, and with the test control. Asleep, no grid was handed to the
                // drawing thread, and there was no glass for them to be on.)
                bool wanted = WeatherState.StrengthHere > 0f || WeatherState.DebugView || deepest > 0f || now < _wakeUntil || ShelterFeed.DropsWanted > 0f || ShelterFeed.DropLevel > 0f;
                if (!wanted)
                {
                    if (!_idle)
                        GoIdle();
                    _lastDeposit = now;

                    // Which planet this is still has to be said while nothing is going on here. The ground is painted with
                    // what lies on it (GroundRecord) only where it is this planet's ground, and that is judged from the centre and
                    // radius given out below. They were found, and given out, only further down, past this way out: so from
                    // the loading of a world (or of this plugin) until something first fell on the camera, the radius was 0,
                    // no ground passed, and snow a storm had laid on the mountains was not drawn at all, and then all of it
                    // appeared at once.
                    if (++_idlePlanet >= 30 || _planetRadius <= 0f)
                    {
                        _idlePlanet = 0;
                        FindPlanet(camera.Position);
                        lock (Sync)
                        {
                            Shared.PlanetCentre = _planetCentre;
                            Shared.PlanetRadius = _planetRadius;
                        }
                    }

                    return;
                }

                _idle = false;
                Vector3D cameraPosition = camera.Position;

                DropClosedGrids();
                long t;
                if (_tick++ % RetrackTicks == 0)
                {
                    t = Perf.Now();
                    Retrack(cameraPosition, now);
                    Perf.Took("scene: finding grids", t);
                }

                if (_tick % DepositTicks == 0)
                {
                    float seconds = _lastDeposit == 0 ? 0f : (float)((now - _lastDeposit) / (double)Stopwatch.Frequency);
                    _lastDeposit = now;
                    t = Perf.Now();
                    Deposit(Math.Min(seconds, 1f), now);
                    Perf.Took("scene: build-up", t);
                }

                if (WeatherState.ShelterEnabled)
                {
                    t = Perf.Now();
                    StepFlood(cameraPosition, now);
                    Perf.Took("scene: room maps (a slice)", t);
                    if (_tick % ShareTicks == 0)
                    {
                        t = Perf.Now();
                        UpdateShares(now);
                        Perf.Took("scene: room shares", t);
                    }
                }
                else
                {
                    CancelFlood();
                }

                if (_atlasDirty)
                {
                    t = Perf.Now();
                    RebuildAtlas();
                    Perf.Took("scene: packing room maps", t);
                }

                if (_tick % 10 == 0)
                {
                    t = Perf.Now();
                    FindViewedSurface(camera.Position, camera.ForwardVector);
                    Perf.Took("scene: viewed surface", t);
                }

                t = Perf.Now();
                UpdateGlass(now);
                Perf.Took("scene: where the glass is", t);

                t = Perf.Now();
                UpdateSurfaceMap(cameraPosition, now);
                Perf.Took("scene: surface maps", t);

                t = Perf.Now();
                Publish();
                Perf.Took("scene: hand-over", t);
            }
            catch (Exception ex)
            {
                Plugin.Log("Scene tracking failed: " + ex);
                Reset();
            }
        }

        public static void Reset()
        {
            CancelFlood();
            // (Also the way out on unloading or reloading the plugin: nothing of the game's may be left calling into this copy.)
            foreach (TrackedGrid tracked in Tracked)
                Unhook(tracked);
            Tracked.Clear();
            Known.Clear();
            Records.Clear();
            Travels.Clear();
            _lastTravel = 0;
            Ground.Clear();
            _character = null;
            _characterId = 0;
            _atlas = null;
            _atlasDirty = false;
            _spareMap = _spareKind = _spareBlock = null;
            _glassFor = null;
            GlassBlocks.Clear();
            _session = null;
            _lastDeposit = 0;
            GoIdle();
        }

        /// <summary>Covers everything tracked to this amount in the material in use, over whatever else lies there; with 0, clears all of them of everything.</summary>
        public static void SetAll(float value)
        {
            Cover(Ground, value);
            if (_character != null)
                Cover(_character, value);
            foreach (DepositRecord record in Records.Values)
                Cover(record, value);
            _idle = false;
        }

        private static void Cover(DepositRecord record, float value)
        {
            if (value > 0f)
                record.Of(Materials.Now).Set(value);
            else
                record.Clear();
        }

        // How much there is of each on the side that has the most of it, in words for the status lines.
        private static string Amounts(DepositRecord record)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            return "wet " + record.Wet.Max.ToString("0.00", c) + ", snow " + record.Snow.Max.ToString("0.00", c) + ", dust " + record.Dust.Max.ToString("0.00", c);
        }

        public static string Status()
        {
            if (_idle)
                return "Idle: nothing falling and nothing built up.";

            int maps = 0, cells = 0;
            foreach (TrackedGrid tracked in Tracked)
            {
                if (tracked.Map != null)
                {
                    maps++;
                    cells += tracked.SealedCells;
                }
            }

            string text = "Tracking " + Tracked.Count + " grid" + (Tracked.Count == 1 ? "" : "s")
                + (_character != null ? " and you" : "") + ". Built up on the ground here: " + Amounts(Ground) + "."
                + (Tracked.Count > 0 ? " On the nearest grid: " + Amounts(Tracked[0].Record) + "." : "")
                + (_character != null ? " On you: " + Amounts(_character) + "." : "");

            if (!WeatherState.ShelterEnabled)
                return text + "\nSealed-room test is off.";

            return text + "\nSealed maps " + maps + "/" + Tracked.Count + ", " + cells + " sealed or solid cells"
                + (Flood.Running ? ", mapping" : "") + ", last pass " + _lastFloodSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s"
                + "\n" + ShelterHere();
        }

        private static string _lastProbe = "";
        private static int _probeTick;

        /// <summary>
        /// Game thread, every update. Once a second, works out what the sealed-room maps say about
        /// where the camera is and about the block it is looking at, and writes it to the game log
        /// when it changes. For tracking down things indoors that are rained on.
        /// </summary>
        public static void ProbeToLog()
        {
            if (++_probeTick % 60 != 0 || !Materials.Now.Water || WeatherState.StrengthHere <= 0f)
                return;

            try
            {
                var camera = MySector.MainCamera;
                if (camera == null)
                    return;

                string text = ShelterAt(camera.Position, "Where you stand:") + " " + LookedAt(camera.Position, camera.ForwardVector) + " " + LeakFrom(camera.Position);
                if (text != _lastProbe)
                {
                    _lastProbe = text;
                    Plugin.Log("Probe: " + text);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log("Probe failed: " + ex.Message);
            }
        }

        private static Vector3I _leakCell = new Vector3I(int.MinValue, 0, 0);
        private static long _leakGrid;
        private static string _leakText = "";
        private static readonly Dictionary<Vector3I, Vector3I> LeakFromCell = new Dictionary<Vector3I, Vector3I>();
        private static readonly Queue<Vector3I> LeakQueue = new Queue<Vector3I>();

        private static readonly Vector3I[] LeakSteps =
        {
            new Vector3I(1, 0, 0), new Vector3I(-1, 0, 0), new Vector3I(0, 1, 0), new Vector3I(0, -1, 0), new Vector3I(0, 0, 1), new Vector3I(0, 0, -1),
        };

        // For the largest tracked grid the camera is inside: what the game itself says about the air
        // there, and, if this plugin counts the spot as open, the shortest way the outside air gets
        // in by this plugin's rules, as the blocks it passes on the way. Worked out again only when
        // the camera moves to another cell.
        private static string LeakFrom(Vector3D here)
        {
            TrackedGrid on = null;
            foreach (TrackedGrid tracked in Tracked)
            {
                if (tracked.Grid == null || tracked.Grid.Closed || tracked.Map == null)
                    continue;

                Vector3 local = (Vector3)Vector3D.Transform(here, tracked.Grid.PositionComp.WorldMatrixNormalizedInv);
                if (tracked.Grid.PositionComp.LocalAABB.Contains(local) == ContainmentType.Disjoint)
                    continue;

                if (on == null || tracked.Grid.BlocksCount > on.Grid.BlocksCount)
                    on = tracked;
            }

            if (on == null)
                return "";

            MyCubeGrid grid = on.Grid;
            Vector3I start = grid.WorldToGridInteger(here);
            if (start == _leakCell && grid.EntityId == _leakGrid)
                return _leakText;

            _leakCell = start;
            _leakGrid = grid.EntityId;

            string game;
            try
            {
                var gas = grid.GridSystems != null ? grid.GridSystems.GasSystem : null;
                var block = gas != null ? gas.GetSafeOxygenBlock(here) : null;
                game = gas == null ? "the game has no airtightness for this grid (switched off in the world?)"
                    : block == null || block.Room == null ? "the game has no room at this spot"
                    : block.Room.IsAirtight ? "the game says this room IS airtight" : "the game says this room is NOT airtight";
            }
            catch (Exception ex)
            {
                game = "the game's answer could not be read (" + ex.Message + ")";
            }

            var text = new System.Text.StringBuilder("On \"" + grid.DisplayName + "\": " + game + ".");

            Vector3I min = on.MapMin, dims = on.MapDims;
            Vector3I at = start - min;
            bool insideMap = at.X >= 0 && at.Y >= 0 && at.Z >= 0 && at.X < dims.X && at.Y < dims.Y && at.Z < dims.Z;
            if (!insideMap || on.Map[at.X + dims.X * (at.Y + dims.Y * at.Z)] == ShelterFlood.Sealed)
                return _leakText = text.ToString();

            // Breadth first from the camera's cell to the edge of the map, by the same rule the maps are made with.
            MyCubeGrid before = _floodGrid;
            _floodGrid = grid;
            try
            {
                LeakFromCell.Clear();
                LeakQueue.Clear();
                LeakFromCell[start] = start;
                LeakQueue.Enqueue(start);
                Vector3I exit = start;
                bool found = false;
                while (LeakQueue.Count > 0 && LeakFromCell.Count < 400000 && !found)
                {
                    Vector3I cell = LeakQueue.Dequeue();
                    Vector3I rel = cell - min;
                    if (rel.X <= 0 || rel.Y <= 0 || rel.Z <= 0 || rel.X >= dims.X - 1 || rel.Y >= dims.Y - 1 || rel.Z >= dims.Z - 1)
                    {
                        exit = cell;
                        found = true;
                        break;
                    }

                    foreach (Vector3I step in LeakSteps)
                    {
                        Vector3I next = cell + step;
                        if (LeakFromCell.ContainsKey(next) || IsBlocked(cell, next))
                            continue;

                        LeakFromCell[next] = cell;
                        LeakQueue.Enqueue(next);
                    }
                }

                if (!found)
                    return _leakText = text.Append(" No way out was found from here within the search limit.").ToString();

                var path = new List<Vector3I>();
                for (Vector3I cell = exit; ; cell = LeakFromCell[cell])
                {
                    path.Add(cell);
                    if (cell == start)
                        break;
                }

                path.Reverse();
                text.Append(" Outside air reaches you in ").Append(path.Count - 1).Append(" cells. Blocks on the way, from you outwards:");
                string last = null;
                int named = 0;
                foreach (Vector3I cell in path)
                {
                    MySlimBlock block = grid.GetCubeBlock(cell);
                    if (block == null || block.BlockDefinition == null)
                        continue;

                    string name = block.BlockDefinition.Id.SubtypeName;
                    if (string.IsNullOrEmpty(name))
                        name = block.BlockDefinition.Id.TypeId.ToString();
                    name += " at " + cell.X + "," + cell.Y + "," + cell.Z + (block.BuildLevelRatio < 1f ? " (not fully built)" : "");
                    if (name == last)
                        continue;

                    last = name;
                    text.Append(named++ == 0 ? " " : "; ").Append(name);
                    if (named >= 12)
                        break;
                }

                if (named == 0)
                    text.Append(" none (open air all the way)");
                text.Append(". You are at ").Append(start.X).Append(',').Append(start.Y).Append(',').Append(start.Z).Append('.');
                return _leakText = text.ToString();
            }
            finally
            {
                _floodGrid = before;
                LeakFromCell.Clear();
                LeakQueue.Clear();
            }
        }

        // The nearest block within 8 m along the line of sight, on any tracked grid, and what the maps
        // say about the spot just in front of it.
        private static string LookedAt(Vector3D from, Vector3 forward)
        {
            Vector3D to = from + (Vector3D)forward * 8.0;
            MySlimBlock best = null;
            TrackedGrid bestOn = null;
            double bestAway = double.MaxValue;
            foreach (TrackedGrid tracked in Tracked)
            {
                if (tracked.Grid == null || tracked.Grid.Closed)
                    continue;

                Vector3I? hit = tracked.Grid.RayCastBlocks(from, to);
                if (!hit.HasValue)
                    continue;

                MySlimBlock block = tracked.Grid.GetCubeBlock(hit.Value);
                if (block == null)
                    continue;

                double away = Vector3D.Distance(tracked.Grid.GridIntegerToWorld(hit.Value), from);
                if (away < bestAway)
                {
                    bestAway = away;
                    best = block;
                    bestOn = tracked;
                }
            }

            if (best == null)
                return "Looking at: no block within 8 m.";

            string name = best.BlockDefinition != null ? best.BlockDefinition.Id.SubtypeName : "?";
            if (string.IsNullOrEmpty(name) && best.BlockDefinition != null)
                name = best.BlockDefinition.Id.TypeId.ToString();
            Vector3D front = from + (Vector3D)forward * Math.Max(bestAway - bestOn.Grid.GridSize * 0.75, 0.2);
            return "Looking at: block \"" + name + "\" on \"" + bestOn.Grid.DisplayName + "\" (" + (bestOn.Grid.IsStatic ? "static" : "mobile") + ", "
                + bestOn.Grid.GridSizeEnum + " grid), " + bestAway.ToString("0.0", CultureInfo.InvariantCulture) + " m away, "
                + (IsPane(best) ? "counted as a window pane" : "not a window pane") + ". " + ShelterAt(front, "Just in front of it:");
        }

        // What the sealed-room maps say about the spot the camera is at, grid by grid. For finding
        // out why something indoors is being rained on: the room may not count as sealed (some gap
        // the outside air gets in by), or the grid's map may not have fitted.
        private static string ShelterHere()
        {
            var camera = MySector.MainCamera;
            return camera == null ? "Where you stand: no camera." : ShelterAt(camera.Position, "Where you stand:");
        }

        private static string ShelterAt(Vector3D here, string label)
        {
            try
            {
                var text = new System.Text.StringBuilder(label);
                int inside = 0;
                foreach (TrackedGrid tracked in Tracked)
                {
                    if (tracked.Grid == null || tracked.Grid.Closed)
                        continue;

                    BoundingBox box = tracked.Grid.PositionComp.LocalAABB;
                    Vector3 local = (Vector3)Vector3D.Transform(here, tracked.Grid.PositionComp.WorldMatrixNormalizedInv);
                    if (box.Contains(local) == ContainmentType.Disjoint)
                        continue;

                    inside++;
                    text.Append(inside == 1 ? " " : "; ").Append('"').Append(tracked.Grid.DisplayName).Append("\" ");
                    if (tracked.Map == null)
                    {
                        text.Append("has no room map yet");
                        continue;
                    }

                    Vector3I cell = tracked.Grid.WorldToGridInteger(here) - tracked.MapMin;
                    Vector3I dims = tracked.MapDims;
                    if (cell.X < 0 || cell.Y < 0 || cell.Z < 0 || cell.X >= dims.X || cell.Y >= dims.Y || cell.Z >= dims.Z)
                        text.Append("outside its map");
                    else
                        text.Append(tracked.Map[cell.X + dims.X * (cell.Y + dims.Y * cell.Z)] == ShelterFlood.Sealed ? "SEALED or under cover here" : "OPEN to the weather here");

                    if (tracked.AtlasX < 0)
                        text.Append(" (map not sent to the shader: did not fit)");
                }

                return inside == 0 ? label + " inside no tracked grid's box." : text.Append('.').ToString();
            }
            catch (Exception ex)
            {
                return label + " " + ex.Message;
            }
        }

        // ---- tracking ------------------------------------------------------------------------------------------

        private static void GoIdle()
        {
            _idle = true;
            FallbackAmount = 0f;
            lock (Sync)
            {
                Shared.Count = 0;
                Shared.MaxDepth = 0f;
                Shared.GroundBuilt = new BuiltUp();
            }
        }

        private static float DeepestRecord()
        {
            float deepest = Ground.Max;
            if (_character != null)
                deepest = Math.Max(deepest, _character.Max);
            foreach (TrackedGrid tracked in Tracked)
                deepest = Math.Max(deepest, tracked.Record.Max);
            return deepest;
        }

        private static void DropClosedGrids()
        {
            for (int i = Tracked.Count - 1; i >= 0; i--)
            {
                MyCubeGrid grid = Tracked[i].Grid;
                if (grid.Closed || grid.MarkedForClose || grid.Physics == null)
                {
                    if (ReferenceEquals(Tracked[i], _floodTarget))
                        CancelFlood();
                    if (Tracked[i].Map != null)
                        _atlasDirty = true;
                    Unhook(Tracked[i]);
                    Tracked.RemoveAt(i);
                }
            }
        }

        // The grids nearest the camera, the one it is inside first. Small boxes sort first so that a
        // ship parked inside a hangar is found before the hangar.
        private static MyCubeGrid _ownGrid;

        private static MyCubeGrid OwnGrid()
        {
            try
            {
                MyEntity seat = MySession.Static?.LocalCharacter?.GetTopMostParent();
                if (seat is MyCubeGrid seated)
                    return seated;

                return (MySession.Static?.ControlledEntity?.Entity as MyEntity)?.GetTopMostParent() as MyCubeGrid;
            }
            catch
            {
                return null;
            }
        }

        private static void Retrack(Vector3D cameraPosition, long now)
        {
            FindPlanet(cameraPosition);
            int before = Tracked.Count;

            Nearby.Clear();
            Candidates.Clear();
            var sphere = new BoundingSphereD(cameraPosition, SearchRadius);
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, Nearby);

            // The grid the player is seated in or flying always comes first. Beside a large base, with
            // more than six grids about, a small ship used to be squeezed out of the tracked set: its
            // glass then lost its real drops and showed only the plain stand-in ones.
            _ownGrid = OwnGrid();

            foreach (MyEntity entity in Nearby)
            {
                if (!(entity is MyCubeGrid grid) || grid.Physics == null || grid.MarkedForClose || grid.Closed)
                    continue;

                Vector3 local = (Vector3)Vector3D.Transform(cameraPosition, grid.PositionComp.WorldMatrixNormalizedInv);
                BoundingBox box = grid.PositionComp.LocalAABB;
                box.Inflate(grid.GridSize);
                double distance = box.Distance(local);
                // Inside: larger grids first (negative scores). Outside: nearer first.
                Candidates.Add(new KeyValuePair<double, MyCubeGrid>(ReferenceEquals(grid, _ownGrid) ? double.MinValue : (distance <= 0.0 ? -grid.BlocksCount : distance), grid));
            }

            Nearby.Clear();
            Candidates.Sort((a, b) => a.Key.CompareTo(b.Key));

            var keep = new List<TrackedGrid>(MaxGrids);
            for (int i = 0; i < Candidates.Count && keep.Count < MaxGrids; i++)
            {
                MyCubeGrid grid = Candidates[i].Value;
                TrackedGrid existing = Tracked.Find(t => ReferenceEquals(t.Grid, grid));
                if (existing == null && Known.TryGetValue(grid.EntityId, out TrackedGrid known) && ReferenceEquals(known.Grid, grid))
                {
                    // Seen a moment ago: pick up its map and room shares where they were left, rather than
                    // starting again (which would make a half-filled room jump to full or empty).
                    existing = known;
                    Known.Remove(grid.EntityId);
                    RecordFor(grid.EntityId, now);
                    existing.LastShare = now;
                    existing.AtlasX = -1;
                    _atlasDirty = true;
                }

                if (existing == null)
                {
                    existing = new TrackedGrid { Grid = grid, Record = RecordFor(grid.EntityId, now) };
                    _atlasDirty = true;
                }

                Vector3 size = grid.PositionComp.LocalAABB.Size;
                existing.Volume = (double)size.X * size.Y * size.Z;
                keep.Add(existing);
            }

            foreach (TrackedGrid old in Tracked)
            {
                if (!keep.Contains(old))
                {
                    if (ReferenceEquals(old, _floodTarget))
                        CancelFlood();
                    if (old.Map != null)
                        _atlasDirty = true;

                    // Out of the tracked set, but remembered for a while in case it comes straight back.
                    Unhook(old);
                    old.LastSeen = now;
                    old.Record.LastTicks = now;
                    Known[old.Grid.EntityId] = old;
                }
            }

            if (Known.Count > 0)
                ForgetOldGrids(now);

            keep.Sort((a, b) => a.Volume.CompareTo(b.Volume));
            Tracked.Clear();
            Tracked.AddRange(keep);
            Candidates.Clear();

            // From here on the game says when their blocks change. (Nothing for one it is telling already. One that was
            // out of the tracked set for a while was not listened to meanwhile, and is taken as changed. Done only once
            // they are in the tracked set, which is where Reset looks for what to take back.)
            foreach (TrackedGrid tracked in Tracked)
                Hook(tracked);

            if (Tracked.Count != before)
                Diag.Mark("scene: tracking " + Tracked.Count + " grids (was " + before + ")");

            if (Records.Count > 512)
                PruneRecords();
        }

        private static void ForgetOldGrids(long now)
        {
            List<long> remove = null;
            foreach (KeyValuePair<long, TrackedGrid> pair in Known)
            {
                MyCubeGrid grid = pair.Value.Grid;
                if (grid.Closed || grid.MarkedForClose || now - pair.Value.LastSeen > KnownLifetime)
                    (remove ?? (remove = new List<long>())).Add(pair.Key);
            }

            if (remove == null)
                return;

            foreach (long id in remove)
                Known.Remove(id);
        }

        // The ground's build-up belongs to the planet whose weather it is: the sky planet of this update's record
        // (Planets.cs), from any distance at which there is one, so the snow and wet seen from high above do not all
        // go at once on the way up and all come back at once on the way down. Terrain anywhere else (a moon under
        // that planet's sky, a body with no air, an asteroid) is left alone.
        private static void FindPlanet(Vector3D cameraPosition)
        {
            Planets.Terrain(Planets.Now, out Vector3D centre, out _planetRadius);
            if (_planetRadius > 0f)
                _planetCentre = centre;
        }

        // A record outlives tracking, so a grid that drops out of range and comes back keeps what it had,
        // less the fade for the time it was away.
        private static DepositRecord RecordFor(long entityId, long now)
        {
            if (Records.TryGetValue(entityId, out DepositRecord record))
            {
                if (record.LastTicks != 0)
                    record.Away(OnThing(WeatherHere(), WeatherState.Air.Length(), false), (float)((now - record.LastTicks) / (double)Stopwatch.Frequency));
            }
            else
            {
                record = new DepositRecord();
                Records[entityId] = record;
            }

            record.LastTicks = now;
            return record;
        }

        private static void PruneRecords()
        {
            var remove = new List<long>();
            foreach (KeyValuePair<long, DepositRecord> pair in Records)
            {
                if (pair.Value.Max <= 0f && !ReferenceEquals(pair.Value, _character) && !Tracked.Exists(t => ReferenceEquals(t.Record, pair.Value)))
                    remove.Add(pair.Key);
            }

            foreach (long id in remove)
                Records.Remove(id);
        }

        // ---- build-up ------------------------------------------------------------------------------------------

        /// <summary>
        /// What the weather is doing to surfaces here just now, as anything standing still meets it, world axes. Each
        /// material by its own fall speed, its own time to cover a surface and its own time to go from one again, whichever
        /// of them is falling.
        /// </summary>
        internal static Weathering WeatherHere()
        {
            // (Snow that melts is water where it is warm enough for that: the same degree and a half either side of freezing
            // that what falls goes by. In the cold, and in thin air, it goes straight off into the air. How warm it is here is
            // the weather model's to say; with that off, what snow there is only thins away, as it did.)
            float thaws = WeatherMap.HereValid ? (1f - Land.Cold(WeatherMap.HereWarmth)) * WeatherState.WeatherAir : 0f;
            float washes = Resolved.Now.RainWashes;
            return new Weathering
            {
                Rain = ComingHere(Materials.Rain),
                Snow = ComingHere(Materials.Snow),
                Dust = DustAir.OnThings(ComingHere(Materials.Dust)),
                WashesSnow = Materials.Snow.WashedBy * washes,
                WashesDust = Materials.Dust.WashedBy * washes,
                LeavesWet = Materials.Snow.LeavesWet * thaws,
            };
        }

        private static Coming ComingHere(Material material)
        {
            // Nothing arrives where there is no air to carry it, and what has built up goes up to
            // five times sooner in vacuum (still by patches shrinking, never by fading through).
            return new Coming
            {
                Flow = WeatherState.FlowOf(material),
                Strength = WeatherState.StormHere * WeatherState.ShareOf(material),
                FallSpeed = WeatherState.FallOf(material),
                Build = WeatherState.BuildOf(material),
                Fade = WeatherState.FadeOf(material) / (1f + 4f * (1f - WeatherState.WeatherAir)),
            };
        }

        /// <summary>
        /// The same as one thing meets it: with the thing's own motion taken off each flow, and in the thing's own frame.
        /// Out of the weather, nothing new reaches it; what it has on it goes as it goes on a thing (see OnThing).
        /// </summary>
        internal static Weathering Meets(Weathering weather, Vector3 velocity, in MatrixD inverse, bool sheltered)
        {
            weather = OnThing(weather, (WeatherState.Air - velocity).Length(), sheltered);
            Meets(ref weather.Rain, velocity, inverse, sheltered);
            Meets(ref weather.Snow, velocity, inverse, sheltered);
            Meets(ref weather.Dust, velocity, inverse, sheltered);
            return weather;
        }

        /// <summary>
        /// How long what lies on a thing (a ship, a block, the player, a tool in hand) lasts, against the ground's time that
        /// WeatherHere gives: a thin layer on metal, going by the warmth and by the air going past it (WeatherState.ThingFadeOf),
        /// and in a sealed room melting within minutes into water that then dries as wet does. The amount goes down at that pace,
        /// side by side; what is drawn of it is patches that shrink, never a cover fading through.
        /// </summary>
        internal static Weathering OnThing(Weathering weather, float airPast, bool sheltered)
        {
            if (!WeatherState.FadeAuto)
                return weather;
            weather.Snow.Fade = WeatherState.ThingFadeOf(Materials.Snow, airPast, sheltered) / (sheltered ? 1f : 1f + 4f * (1f - WeatherState.WeatherAir));
            if (sheltered)
                weather.LeavesWet = Materials.Snow.LeavesWet;
            return weather;
        }

        private static void Meets(ref Coming coming, Vector3 velocity, in MatrixD inverse, bool sheltered)
        {
            coming.Flow = (Vector3)Vector3D.TransformNormal((Vector3D)(coming.Flow - velocity), inverse);
            if (sheltered)
                coming.Strength = 0f;
        }

        private static Vector3 InGroundFrame(Vector3 way)
        {
            // Ground frame: X east, Y up, Z north.
            return new Vector3(Vector3.Dot(way, WeatherState.East), Vector3.Dot(way, WeatherState.Up), Vector3.Dot(way, WeatherState.North));
        }

        private static void Deposit(float seconds, long now)
        {
            Weathering weather = WeatherHere();

            Weathering onGround = weather;
            onGround.Rain.Flow = InGroundFrame(weather.Rain.Flow);
            onGround.Snow.Flow = InGroundFrame(weather.Snow.Flow);
            onGround.Dust.Flow = InGroundFrame(weather.Dust.Flow);
            // (After a hot reload, the seconds between are made up first, with nothing landing: Scene.Keep.cs.)
            float away = Ground.LastTicks != 0 ? (float)((now - Ground.LastTicks) / (double)Stopwatch.Frequency) - seconds : 0f;
            if (away > 1f)
                Ground.Away(onGround, away);
            Ground.Step(onGround, seconds);
            Ground.LastTicks = now;
            FallbackAmount = Ground.Of(Materials.Now).Max;

            foreach (TrackedGrid tracked in Tracked)
            {
                MyCubeGrid grid = tracked.Grid;
                // A ship parked inside another grid's sealed hangar gets nothing new; what it carries in fades.
                bool sheltered = IsSealedAt(grid.PositionComp.WorldAABB.Center, tracked);
                tracked.Record.Step(Meets(weather, grid.Physics.LinearVelocity, grid.PositionComp.WorldMatrixNormalizedInv, sheltered), seconds);
                tracked.Record.LastTicks = now;
            }

            MyCharacter character = MySession.Static.LocalCharacter;
            if (character == null || character.Closed || character.MarkedForClose)
            {
                _character = null;
                _characterId = 0;
                return;
            }

            if (_character == null || _characterId != character.EntityId)
            {
                _characterId = character.EntityId;
                _character = RecordFor(_characterId, now);
            }

            // Seated in a cockpit the character rides with the ship, so take the velocity from whatever carries it.
            MyEntity carrier = character.GetTopMostParent();
            Vector3 velocity = carrier?.Physics != null ? carrier.Physics.LinearVelocity : Vector3.Zero;
            bool indoors = IsSealedAt(character.PositionComp.WorldAABB.Center, null);
            _character.Step(Meets(weather, velocity, character.PositionComp.WorldMatrixNormalizedInv, indoors), seconds);
            _character.LastTicks = now;
        }

        /// <summary>Whether a place in the world is inside a sealed room of any tracked grid. Call from the game's own update, as the rest here is.</summary>
        public static bool SealedAt(Vector3D world)
        {
            try
            {
                return IsSealedAt(world, null);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsSealedAt(Vector3D world, TrackedGrid except)
        {
            if (!WeatherState.ShelterEnabled)
                return false;

            foreach (TrackedGrid tracked in Tracked)
            {
                if (tracked.Map == null || ReferenceEquals(tracked, except))
                    continue;

                Vector3I cell = tracked.Grid.WorldToGridInteger(world) - tracked.MapMin;
                Vector3I dims = tracked.MapDims;
                if (cell.X < 0 || cell.Y < 0 || cell.Z < 0 || cell.X >= dims.X || cell.Y >= dims.Y || cell.Z >= dims.Z)
                    continue;

                if (tracked.Map[cell.X + dims.X * (cell.Y + dims.Y * cell.Z)] == ShelterFlood.Sealed)
                    return true;
            }

            return false;
        }

        // ---- sealed-room maps ----------------------------------------------------------------------------------

        private static void StepFlood(Vector3D cameraPosition, long now)
        {
            if (_classifying)
            {
                if (StepClassify())
                    FinishFlood(now);
                return;
            }

            if (!Flood.Running)
            {
                // A few times a second: have a grid's doors, its box or its way up changed since its map was begun?
                // (Its blocks the game tells of as they change: see Hook.)
                if (_tick % ChangeTicks == 0)
                {
                    foreach (TrackedGrid tracked in Tracked)
                        NoteChanges(tracked, cameraPosition);
                }

                // Which grid next: one with no map yet before any other; then the one mapped longest ago among those
                // that have changed and have had their rest, or that have gone a minute without being looked at.
                // (It used to be any grid at all whose last map was three seconds old: every grid, over and over.)
                TrackedGrid next = null;
                foreach (TrackedGrid tracked in Tracked)
                {
                    if (tracked.Map == null)
                    {
                        next = tracked;
                        break;
                    }

                    long since = now - tracked.LastFlood;
                    bool due = (tracked.Changed && since > RefreshDelay) || since > SafetyDelay;
                    if (due && (next == null || tracked.LastFlood < next.LastFlood))
                        next = tracked;
                }

                if (next == null)
                    return;

                BeginFlood(next, cameraPosition, now);
            }

            if (Flood.Step(BlockedDelegate, StepBudget))
                BeginClassify();
        }

        // The box of cells a grid's map covers, as things stand: the whole grid, or for a very large one a window round the camera.
        private static void FloodBox(MyCubeGrid grid, Vector3D cameraPosition, out Vector3I min, out Vector3I dims)
        {
            // One spare cell all round, so the outside air has a way around the grid.
            min = grid.Min - Vector3I.One;
            Vector3I max = grid.Max + Vector3I.One;
            Vector3I cameraCell = grid.WorldToGridInteger(cameraPosition);
            ClampAxis(ref min.X, ref max.X, cameraCell.X);
            ClampAxis(ref min.Y, ref max.Y, cameraCell.Y);
            ClampAxis(ref min.Z, ref max.Z, cameraCell.Z);
            dims = max - min + Vector3I.One;
        }

        // What a map depends on besides which blocks stand where, boiled down to one number: whether each door is
        // shut (a door seals only when shut), and for cover from above whether that is on and which of the grid's
        // axes is up. Taken when a map is begun, and compared a few times a second after.
        private static long Fingerprint(TrackedGrid tracked)
        {
            long print = 17;
            List<Sandbox.ModAPI.IMyDoor> doors = tracked.Doors;
            for (int i = 0; i < doors.Count; i++)
            {
                Sandbox.ModAPI.IMyDoor door = doors[i];
                print = print * 31 + (int)door.Status * 2 + (door.IsFullyClosed ? 1 : 0);
            }

            // (The same reckoning as CoverFromAbove: a ship that rolls over is roofed by another side of itself.)
            MyCubeGrid grid = tracked.Grid;
            int roof = 0;
            if (WeatherState.RoofShelter && grid.GridSizeEnum == VRage.Game.MyCubeSize.Large)
            {
                Vector3 up = (Vector3)Vector3D.TransformNormal((Vector3D)WeatherState.Up, grid.PositionComp.WorldMatrixNormalizedInv);
                float ax = Math.Abs(up.X), ay = Math.Abs(up.Y), az = Math.Abs(up.Z);
                int axis = ax >= ay && ax >= az ? 0 : (ay >= az ? 1 : 2);
                bool upIsHigh = (axis == 0 ? up.X : axis == 1 ? up.Y : up.Z) > 0f;
                roof = 1 + axis * 2 + (upIsHigh ? 1 : 0);
            }

            return print * 31 + roof;
        }

        // Game thread, a few times a second for each tracked grid that is not being mapped: marks it as changed if
        // a door has opened or shut, the box its map covers has moved (blocks added at its edge, or for a very large
        // grid the camera has moved along it), or its way up has turned. Cheap: a look at each door, no more.
        private static void NoteChanges(TrackedGrid tracked, Vector3D cameraPosition)
        {
            if (tracked.Changed || tracked.Map == null)
                return;

            try
            {
                MyCubeGrid grid = tracked.Grid;
                if (grid == null || grid.Closed || grid.MarkedForClose)
                    return;

                FloodBox(grid, cameraPosition, out Vector3I min, out Vector3I dims);
                if (min != tracked.MapMin || dims != tracked.MapDims || Fingerprint(tracked) != tracked.Print)
                    tracked.Changed = true;
            }
            catch
            {
                // (A door that has gone, say: the map is to be made again in any case.)
                tracked.Changed = true;
            }
        }

        private static void BeginFlood(TrackedGrid target, Vector3D cameraPosition, long now)
        {
            MyCubeGrid grid = target.Grid;
            FloodBox(grid, cameraPosition, out Vector3I min, out Vector3I dims);

            // What this map is made from, noted before it is begun: anything that changes from here on (the map takes
            // several updates to make) marks the grid as changed again, and it is mapped once more after its rest.
            target.Changed = false;
            target.Doors.Clear();
            try
            {
                foreach (MyCubeBlock fat in grid.GetFatBlocks())
                {
                    if (fat is Sandbox.ModAPI.IMyDoor door)
                        target.Doors.Add(door);
                }

                target.Print = Fingerprint(target);
            }
            catch
            {
                // (The doors could not be read: nothing to compare with, so the grid is simply mapped again after its rest.)
                target.Doors.Clear();
                target.Changed = true;
            }

            _floodTarget = target;
            _floodGrid = grid;
            _floodStarted = now;
            Flood.Begin(min, dims);
        }

        private static void ClampAxis(ref int min, ref int max, int centre)
        {
            if (max - min + 1 <= MaxAxis)
                return;

            int low = Math.Max(min, Math.Min(centre - MaxAxis / 2, max - MaxAxis + 1));
            min = low;
            max = low + MaxAxis - 1;
        }

        private static void CancelFlood()
        {
            Flood.Cancel();
            // (A map given up part-way was never made: its grid still wants one, whatever was noted when it was begun.)
            if (_floodTarget != null)
                _floodTarget.Changed = true;
            _floodTarget = null;
            _floodGrid = null;
            _classifying = false;
            _pendingMap = null;
            _pendingKind = null;
            ClassifyBlocks.Clear();
        }

        // ---- what kind of cell is it? --------------------------------------------------------------------------
        //
        // The flood says which cells the outside air reaches. The shader also needs to know which cells are
        // simply block, so that it can look THROUGH them to the space a surface really faces:
        //   - a slanted or corner window pane crosses the middle of its own cell; what matters is the cell
        //     beyond, and for a corner pane that may be two cells away, past a neighbouring window;
        //   - a pane is see-through, so the layer on its outer side shows from indoors. That must only happen
        //     for real window panes, not for every block with a bit of glass on its room side (a ceiling
        //     light, an inset terrarium), where the far side of the glass is the block's own insides.

        public const byte KindAir = 0;
        public const byte KindSolid = 1;
        public const byte KindPane = 2;

        private static readonly List<MySlimBlock> ClassifyBlocks = new List<MySlimBlock>();
        private static readonly Dictionary<MyCubeBlockDefinition, bool> PaneDefinitions = new Dictionary<MyCubeBlockDefinition, bool>();

        private static bool _classifying;
        private static byte[] _pendingMap;
        private static byte[] _pendingKind;
        private static byte[] _pendingBlock;    // per cell: 1 where any block at all stands (for cover from above)
        private static int _pendingSealed;
        private static int _classifyIndex;

        private static void BeginClassify()
        {
            // The arrays a map is worked out in are used again where they can be: those of the last map that turned out
            // no different from the one its grid already had (the usual case for the once-a-minute check), which were
            // never handed to anything else. (Three new arrays of a byte a cell, megabytes for a large base, were made
            // for every map before.) One that is taken up as a grid's map is not used again: the grid keeps it.
            byte[] spareMap = _spareMap, spareKind = _spareKind, spareBlock = _spareBlock;
            _spareMap = _spareKind = _spareBlock = null;
            _pendingMap = Flood.BuildResult(spareMap, out _pendingSealed);
            _pendingKind = Cleared(spareKind, _pendingMap.Length);
            // Cover from above is worked out for large-block grids only. A small-block grid is a
            // vehicle or a fitting, not a building: a scaffold of small trusses hung in front of a
            // row of windows was "roofing" them cell by cell, and its 0.5 m cells made the answer
            // flicker with every small change of view.
            _pendingBlock = WeatherState.RoofShelter && _floodGrid.GridSizeEnum == VRage.Game.MyCubeSize.Large ? Cleared(spareBlock, _pendingMap.Length) : null;
            _classifyIndex = 0;

            // Work from a copy of the block list: this is spread over several frames and the grid may change meanwhile.
            ClassifyBlocks.Clear();
            ClassifyBlocks.AddRange(_floodGrid.GetBlocks());
            _classifying = true;
        }

        // Arrays from a map that was thrown away, for the next one to be worked out in (see BeginClassify). Game thread only.
        private static byte[] _spareMap, _spareKind, _spareBlock;

        // An array of that many zeros: the spare one if it is the right size, or a new one.
        private static byte[] Cleared(byte[] spare, int count)
        {
            if (spare == null || spare.Length != count)
                return new byte[count];

            Array.Clear(spare, 0, count);
            return spare;
        }

        /// <summary>Continues for one time slice. True when every block has been looked at.</summary>
        private static bool StepClassify()
        {
            long start = Stopwatch.GetTimestamp();
            Vector3I boxMin = Flood.Min;
            Vector3I dims = Flood.Dims;

            while (_classifyIndex < ClassifyBlocks.Count)
            {
                MySlimBlock block = ClassifyBlocks[_classifyIndex++];
                try
                {
                    // Only panes need marking as a kind: the shader treats a solid block's cell and a sealed
                    // room's air the same way, so nothing is gained by telling those two apart. Every
                    // block is noted as standing in its cells, for working out what is under cover.
                    bool pane = IsPane(block);
                    bool roofs = _pendingBlock != null && KeepsWeatherOff(block);
                    if (!pane && !roofs)
                        continue;

                    Vector3I min = block.Min, max = block.Max;
                    for (int z = min.Z; z <= max.Z; z++)
                    for (int y = min.Y; y <= max.Y; y++)
                    for (int x = min.X; x <= max.X; x++)
                    {
                        int lx = x - boxMin.X, ly = y - boxMin.Y, lz = z - boxMin.Z;
                        if (lx < 0 || ly < 0 || lz < 0 || lx >= dims.X || ly >= dims.Y || lz >= dims.Z)
                            continue;

                        int at = lx + dims.X * (ly + dims.Y * lz);
                        if (pane)
                            _pendingKind[at] = KindPane;
                        if (roofs)
                            _pendingBlock[at] = 1;
                    }
                }
                catch
                {
                    // A block that went away mid-pass: leave its cells as air.
                }

                if ((_classifyIndex & 15) == 0 && Stopwatch.GetTimestamp() - start > StepBudget)
                    return false;
            }

            ClassifyBlocks.Clear();
            _classifying = false;
            CoverFromAbove();
            return true;
        }

        // Weather comes from above. A room need not be airtight to keep it off: a roof does. (The
        // sealed-room test alone left any room with a gap the game counts as a leak, armour panels
        // for walls, a conveyor tube through one, wide open to rain.) So every cell with a block
        // anywhere above it, along whichever of the grid's axes points most nearly up, is marked
        // the same as a sealed one. Wind-driven weather coming in under an overhang is not allowed for.
        private static void CoverFromAbove()
        {
            byte[] blocks = _pendingBlock;
            _pendingBlock = null;
            MyCubeGrid grid = _floodGrid;
            if (blocks == null || grid == null || _pendingMap == null)
                return;

            Vector3 up = (Vector3)Vector3D.TransformNormal((Vector3D)WeatherState.Up, grid.PositionComp.WorldMatrixNormalizedInv);
            float ax = Math.Abs(up.X), ay = Math.Abs(up.Y), az = Math.Abs(up.Z);
            int axis = ax >= ay && ax >= az ? 0 : (ay >= az ? 1 : 2);
            bool upIsHigh = (axis == 0 ? up.X : axis == 1 ? up.Y : up.Z) > 0f;

            Vector3I dims = Flood.Dims;
            int along = axis == 0 ? dims.X : axis == 1 ? dims.Y : dims.Z;
            int acrossA = axis == 0 ? dims.Y : dims.X;
            int acrossB = axis == 2 ? dims.Y : dims.Z;
            int stride = axis == 0 ? 1 : axis == 1 ? dims.X : dims.X * dims.Y;

            for (int b = 0; b < acrossB; b++)
            for (int a = 0; a < acrossA; a++)
            {
                // The first cell of this column, at its low end along the axis.
                int first = axis == 0 ? dims.X * (a + dims.Y * b) : axis == 1 ? a + dims.X * dims.Y * b : a + dims.X * b;
                bool covered = false;
                for (int n = 0; n < along; n++)
                {
                    int at = first + (upIsHigh ? along - 1 - n : n) * stride;

                    // The covering block's own cell counts as covered too. A thin ceiling panel lies on
                    // the top face of the very cell it roofs, so leaving that cell out left the top
                    // 2.5 m of such a room in the rain. The top of the roof is still in the weather:
                    // a surface is judged by the cell it faces, and a roof's top faces the cell above.
                    if (blocks[at] != 0)
                        covered = true;

                    if (covered && _pendingMap[at] != ShelterFlood.Sealed)
                    {
                        _pendingMap[at] = ShelterFlood.Sealed;
                        _pendingSealed++;
                    }
                }
            }

            // (Done with: nothing else ever saw it, so the next map can be worked out in it.)
            _spareBlock = blocks;
        }

        private static readonly Dictionary<MyCubeBlockDefinition, bool> RoofDefinitions = new Dictionary<MyCubeBlockDefinition, bool>();

        private static readonly string[] OpenWork =
        {
            // (Not plain "Light": that is also in the name of every light armour block and panel.)
            "Truss", "Railing", "Catwalk", "Grated", "Ladder", "Fence", "Cage", "Scaffold", "Stairs", "Bars", "Antenna",
            // (A grate in a duct, AirDuctGrate. Measured from the game's own models, 16 December: the faces of its model cover only 52% of the
            // cell seen through its face and 4 to 5% seen from the sides. The industrial girders, LargeGridBeamBlock and the rest, and
            // ConveyorFrameMedium, look open but are not: their models cover 97 to 100% of the cell seen from above, so they stay roofs.)
            "Grate",


            "InteriorLight", "ReflectorLight", "SmallLight", "Spotlight", "Searchlight", "Lamp", "ConveyorTube", "Pipe", "Neon",
            "ButtonPanel", "LCDPanel", "Wheel", "Suspension", "CameraBlock", "SensorBlock", "SoundBlock",
        };

        // Does this block keep the weather off what is under it? Anything solid does. Open work
        // (trusses, railings, catwalks and grating, ladders, tubes) and small fittings do not: rain
        // falls through or past them. Told apart by name; nothing in a block's definition says how
        // much of its cell it fills.
        internal static bool KeepsWeatherOff(MySlimBlock block)
        {
            MyCubeBlockDefinition definition = block.BlockDefinition;
            if (definition == null)
                return false;

            if (!RoofDefinitions.TryGetValue(definition, out bool roofs))
            {
                string name = (definition.Id.SubtypeName ?? string.Empty) + " " + definition.Id.TypeId;
                roofs = true;
                foreach (string open in OpenWork)
                {
                    if (name.IndexOf(open, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        roofs = false;
                        break;
                    }
                }

                RoofDefinitions[definition] = roofs;
            }

            return roofs;
        }

        // Thin glass with the weather right behind it. Windows and cockpits are known by name; for any other block with glass in it, its
        // model is looked at: whether one can see through (Scene.Glass.cs). Bulletproof glass, the modular bridge, viewports and doors with
        // a pane in them go by no such name, nor need the windows of mods: from indoors they never showed any rain.
        private static bool IsPane(MySlimBlock block)
        {
            MyCubeBlockDefinition definition = block.BlockDefinition;
            if (definition == null)
                return false;

            if (!PaneDefinitions.TryGetValue(definition, out bool pane))
            {
                string name = definition.Id.SubtypeName ?? string.Empty;
                pane = name.IndexOf("Window", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("Cockpit", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("Canopy", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!pane && block.FatBlock != null)
                {
                    // (Half built, a block has another model, with no glass in it yet: it is looked at again.)
                    if (!block.IsFullIntegrity && block.BuildLevelRatio < 1f)
                        return false;
                    try { pane = SeenThrough(block); }
                    catch { pane = false; }
                }

                PaneDefinitions[definition] = pane;
            }

            return pane;
        }

        private static void FinishFlood(long now)
        {
            TrackedGrid target = _floodTarget;
            byte[] data = _pendingMap;
            byte[] kind = _pendingKind;
            int sealedCells = _pendingSealed;
            _floodTarget = null;
            _floodGrid = null;
            _pendingMap = null;
            _pendingKind = null;
            if (target == null || data == null || kind == null)
                return;

            _lastFloodSeconds = (now - _floodStarted) / (double)Stopwatch.Frequency;
            target.LastFlood = now;
            if (target.Map == null)
                Diag.Mark("scene: first sealed-room map for a grid, " + Flood.Dims.X + "x" + Flood.Dims.Y + "x" + Flood.Dims.Z
                    + " cells in " + _lastFloodSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s");

            bool sameBox = target.Map != null && target.MapMin == Flood.Min && target.MapDims == Flood.Dims;
            if (sameBox && Same(target.Map, data) && target.Kind != null && Same(target.Kind, kind))
            {
                // No different: thrown away, and its arrays kept for the next map to be worked out in.
                _spareMap = data;
                _spareKind = kind;
                return;
            }

            if (target.Kind == null || !Same(target.Kind, kind))
                _atlasDirty = true;

            target.Map = data;
            target.Kind = kind;
            target.MapMin = Flood.Min;
            target.MapDims = Flood.Dims;
            target.SealedCells = sealedCells;

            if (!sameBox || target.Share == null || target.Share.Length != data.Length)
            {
                // First sight of this grid (or its mapped box moved): take things as they are. What is open
                // now shares fully in the grid's build-up, what is sealed has none.
                target.Share = new float[data.Length];
                for (int i = 0; i < data.Length; i++)
                    target.Share[i] = data[i] == ShelterFlood.Sealed ? 0f : 1f;
                target.LastShare = now;
                _atlasDirty = true;
            }

            // Otherwise nothing jumps: UpdateShares moves each changed cell towards its new state over time.
        }

        // A few times a second: open cells gain their share at the build rate while the storm delivers,
        // sealed cells lose it at the fade rate. Open cells keep what they have when the storm stops;
        // the grid's own record does the fading then. (The share is of everything on the grid alike, so a room that has
        // been closed clears at the rate of whatever there is most of: snow in it outlasts the wet.)
        private static void UpdateShares(long now)
        {
            float intensity = WeatherState.StormHere;
            float build = Math.Max(WeatherState.BuildOf(Materials.Now), 0.1f);

            foreach (TrackedGrid tracked in Tracked)
            {
                float[] share = tracked.Share;
                byte[] map = tracked.Map;
                if (share == null || map == null || share.Length != map.Length)
                    continue;

                float seconds = Math.Min((float)((now - tracked.LastShare) / (double)Stopwatch.Frequency), 1f);
                tracked.LastShare = now;
                if (seconds <= 0f)
                    continue;

                float gain = intensity * seconds / build;
                // (Sealed cells clear at the pace of what lies in a sealed room: snow melts within minutes there.)
                float loss = seconds / Math.Max(WeatherState.ThingFadeOf(tracked.Record.Mostly(), 0f, true), 0.1f);
                bool changed = false;

                // The maps are packed again only when a cell would come out as a different byte: a share moves a
                // little at every pass, but the byte it is packed as (254 steps from none to all) only now and then,
                // and never for a cell that is packed as a pane or as solid whatever its share. (Any share moving at
                // all used to have every map packed again and sent to the graphics card, four times a second for as
                // long as a room was filling or clearing.)
                byte[] kind = tracked.Kind;
                if (kind != null && kind.Length != share.Length)
                    kind = null;

                for (int i = 0; i < share.Length; i++)
                {
                    float value = share[i], moved;
                    if (map[i] == ShelterFlood.Sealed)
                    {
                        if (value <= 0f)
                            continue;
                        moved = Math.Max(0f, value - loss);
                    }
                    else if (value < 1f && gain > 0f)
                    {
                        moved = Math.Min(1f, value + gain);
                    }
                    else
                    {
                        continue;
                    }

                    share[i] = moved;
                    if (!changed && (kind == null || kind[i] == KindAir) && ShareByte(moved) != ShareByte(value))
                        changed = true;
                }

                if (changed)
                    _atlasDirty = true;
            }
        }

        // The byte an air cell is packed as, from its share of the build-up: 0 = shares fully, 253 = gets none.
        private static byte ShareByte(float share)
        {
            return (byte)(253f - share * 253f + 0.5f);
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
                return false;

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                    return false;
            }

            return true;
        }

        // All maps side by side along X in one 3D texture.
        private static void RebuildAtlas()
        {
            _atlasDirty = false;

            int width = 0, height = 1, depth = 1;
            foreach (TrackedGrid tracked in Tracked)
            {
                tracked.AtlasX = -1;
                if (tracked.Map == null)
                    continue;

                int newHeight = Math.Max(height, tracked.MapDims.Y);
                int newDepth = Math.Max(depth, tracked.MapDims.Z);
                int newWidth = width + tracked.MapDims.X;
                if (newWidth > MaxAtlasWidth || (long)newWidth * newHeight * newDepth > MaxAtlasBytes)
                    continue; // does not fit: this grid goes without a map

                tracked.AtlasX = width;
                width = newWidth;
                height = newHeight;
                depth = newDepth;
            }

            if (width == 0)
            {
                _atlas = null;
                return;
            }

            // One byte per cell (must match WS_MapAt and friends in Overlay.hlsli):
            //   0..253  air; how much of the build-up is kept OUT. 0 = shares fully (also what the shader
            //           reads outside any map), 253 = gets none (a sealed room).
            //   254     a window pane's cell: looked through, and see-through from the other side
            //   255     solid block: looked through
            var data = new byte[width * height * depth];
            foreach (TrackedGrid tracked in Tracked)
            {
                if (tracked.AtlasX < 0)
                    continue;

                Vector3I dims = tracked.MapDims;
                float[] share = tracked.Share;
                byte[] kind = tracked.Kind;
                for (int z = 0; z < dims.Z; z++)
                {
                    for (int y = 0; y < dims.Y; y++)
                    {
                        int source = dims.X * (y + dims.Y * z);
                        int target = tracked.AtlasX + width * (y + height * z);
                        for (int x = 0; x < dims.X; x++)
                        {
                            byte cellKind = kind != null ? kind[source + x] : KindAir;
                            data[target + x] = cellKind == KindSolid ? (byte)255
                                : cellKind == KindPane ? (byte)254
                                : ShareByte(share[source + x]);
                        }
                    }
                }
            }

            Atlas previous = _atlas;
            _atlas = new Atlas { Data = data, X = width, Y = height, Z = depth, Version = ++_atlasVersion };
            if (previous == null || previous.X != width || previous.Y != height || previous.Z != depth)
                Diag.Mark("scene: sealed-room maps packed, " + width + "x" + height + "x" + depth + " (" + (data.Length / 1024) + " KB)");
        }

        // Can air not pass between these two neighbouring cells? Mirrors the game's own rule
        // (MyCubeGridGasContext.IsAirtightBetweenPositions), which is internal.
        private static bool IsBlocked(Vector3I from, Vector3I to)
        {
            try
            {
                MyCubeGrid grid = _floodGrid;
                MySlimBlock a = grid.GetCubeBlock(from);
                MySlimBlock b = grid.GetCubeBlock(to);

                if (a == b)
                    return a != null && AirtightByDefinition(a) == true;

                Vector3I step = to - from;
                if (a != null && MyGridGasSystem.IsAirtightBlock(a, from, new Vector3(step.X, step.Y, step.Z)))
                    return true;

                return b != null && MyGridGasSystem.IsAirtightBlock(b, to, new Vector3(-step.X, -step.Y, -step.Z));
            }
            catch
            {
                // An unusual block the pressurisation tables do not cover: treat it as open.
                return false;
            }
        }

        private static bool? AirtightByDefinition(MySlimBlock block)
        {
            MyCubeBlockDefinition definition = block.BlockDefinition;
            if (definition == null)
                return false;

            // A block that is not built up to its final stage does not seal.
            var models = definition.BuildProgressModels;
            if (models != null && models.Length != 0 && block.BuildLevelRatio < models[models.Length - 1].BuildRatioUpperBound)
                return false;

            return definition.IsAirTight;
        }

        // ---- hand-over to the render side ----------------------------------------------------------------------

        private static void Publish()
        {
            MyCharacter character = _character != null ? MySession.Static.LocalCharacter : null;

            // The camera's own velocity, to tell which objects it is riding on.
            Vector3D cameraNow = MySector.MainCamera != null ? MySector.MainCamera.Position : _cameraThen;
            long cameraTicks = Stopwatch.GetTimestamp();
            double cameraSeconds = (cameraTicks - _cameraTicks) / (double)Stopwatch.Frequency;
            if (_cameraTicks != 0 && cameraSeconds > 0.001 && cameraSeconds < 0.25)
                _cameraVelocity = (Vector3)((cameraNow - _cameraThen) / cameraSeconds);
            else
                _cameraVelocity = Vector3.Zero;
            _cameraThen = cameraNow;
            _cameraTicks = cameraTicks;

            // Rain drops: time since their travel was last added up. A long gap (a hitch, a pause) counts as a short one.
            long travelNow = Stopwatch.GetTimestamp();
            float travelSeconds = _lastTravel == 0 ? 0f : (float)Math.Min((travelNow - _lastTravel) / (double)Stopwatch.Frequency, 0.1);
            _lastTravel = travelNow;
            if (_tick % 600 == 0)
                DropStaleTravels(travelNow);

            lock (Sync)
            {
                int count = 0;

                if (character != null && !character.Closed)
                {
                    BoundingBox box = character.PositionComp.LocalAABB;
                    box.Inflate(CharacterMargin);
                    Vector3 size = box.Size;
                    if (size.X > 0.01f && size.Y > 0.01f && size.Z > 0.01f)
                    {
                        ref Entry entry = ref Shared.Entries[count++];
                        EntryEntities[count - 1] = character;
                        entry.WorldInv = character.PositionComp.WorldMatrixNormalizedInv;
                        entry.Scale = new Vector3D(1.0 / size.X, 1.0 / size.Y, 1.0 / size.Z);
                        entry.Offset = new Vector3D(-box.Min.X / size.X, -box.Min.Y / size.Y, -box.Min.Z / size.Z);
                        entry.Size = Vector3.One;
                        entry.AtlasX = CharacterEntry;
                        entry.Built = _character.Handed();

                        MyEntity carrier = character.GetTopMostParent();
                        Vector3 carrierVelocity = carrier?.Physics != null ? carrier.Physics.LinearVelocity : Vector3.Zero;
                        entry.Flow = WeatherState.GroundFlow - carrierVelocity;
                        Carry(ref entry, character.EntityId, carrierVelocity, travelSeconds, travelNow);
                    }
                }

                foreach (TrackedGrid tracked in Tracked)
                {
                    if (count >= MaxEntries)
                        break;

                    MyCubeGrid grid = tracked.Grid;
                    Vector3I min = tracked.Map != null ? tracked.MapMin : grid.Min - Vector3I.One;
                    Vector3I dims = tracked.Map != null ? tracked.MapDims : grid.Max - grid.Min + new Vector3I(3, 3, 3);
                    double scale = 1.0 / grid.GridSize;

                    ref Entry entry = ref Shared.Entries[count++];
                    EntryEntities[count - 1] = grid;
                    entry.Own = ReferenceEquals(grid, _ownGrid);
                    entry.WorldInv = grid.PositionComp.WorldMatrixNormalizedInv;
                    entry.Scale = new Vector3D(scale);
                    // A cell with index i is centred on i * gridSize in grid space, so it spans (i - 0.5) to (i + 0.5).
                    entry.Offset = new Vector3D(0.5 - min.X, 0.5 - min.Y, 0.5 - min.Z);
                    entry.Size = new Vector3(dims.X, dims.Y, dims.Z);
                    entry.AtlasX = tracked.Map != null && WeatherState.ShelterEnabled ? tracked.AtlasX : -1f;
                    entry.Built = tracked.Record.Handed();
                    entry.Flow = WeatherState.GroundFlow - grid.Physics.LinearVelocity;
                    Carry(ref entry, grid.EntityId, grid.Physics.LinearVelocity, travelSeconds, travelNow);
                }

                Shared.Count = count;
                Shared.GroundRow0 = WeatherState.East;
                Shared.GroundRow1 = WeatherState.Up;
                Shared.GroundRow2 = WeatherState.North;
                Shared.GroundBuilt = Ground.Handed();
                Shared.MaxDepth = DeepestRecord();
                Shared.Atlas = WeatherState.ShelterEnabled ? _atlas : null;
                Shared.PlanetCentre = _planetCentre;
                Shared.PlanetRadius = _planetRadius;
                Shared.GroundFlow = WeatherState.GroundFlow;

                Shared.GroundRate = WeatherState.DropRate(WeatherState.Up, WeatherState.Air, WeatherState.DropLarge);
                Shared.GroundRateM = WeatherState.DropRate(WeatherState.Up, WeatherState.Air, WeatherState.DropMedium);
                Shared.GroundRateS = WeatherState.DropRate(WeatherState.Up, WeatherState.Air, WeatherState.DropSmall);
                Add(GroundTravel, WeatherState.DropLarge, Shared.GroundRate, travelSeconds, travelNow, out Shared.GroundMoved, out Shared.GroundPath);
                Add(GroundTravel, WeatherState.DropMedium, Shared.GroundRateM, travelSeconds, travelNow, out Shared.GroundMovedM, out Shared.GroundPathM);
                Add(GroundTravel, WeatherState.DropSmall, Shared.GroundRateS, travelSeconds, travelNow, out Shared.GroundMovedS, out Shared.GroundPathS);

                // Drops come and go on a clock that runs faster the harder it rains. Added up like the
                // travel, so a change of intensity changes its pace, never its reading.
                Shared.SupplyRate = 0.3f + WeatherState.StrengthHere;
                _supply += Shared.SupplyRate * travelSeconds;
                _supply -= SupplyWrap * Math.Floor(_supply / SupplyWrap);
                Shared.Supply = (float)_supply;
                Shared.MotionTicks = travelNow;
                if (!_cameraHooked)
                    Shared.CameraThen = cameraNow;
            }
        }

        // Rain drops on one object: work out what carries them now, in the object's own frame, and
        // add this update's share to how far they have been carried.
        private static void Carry(ref Entry entry, long entityId, Vector3 velocity, float seconds, long now)
        {
            Vector3 up = (Vector3)Vector3D.TransformNormal((Vector3D)WeatherState.Up, entry.WorldInv);
            Vector3 air = (Vector3)Vector3D.TransformNormal((Vector3D)(WeatherState.Air - velocity), entry.WorldInv);
entry.Id = entityId;

            // Which way the rain is coming at this object decides which of its faces rain reaches. Ease
            // it over a second and a half, so that reversing a ship or tipping its nose does not switch
            // the drops on a pane off in one frame: the water already there takes time to go.
            if (!Travels.TryGetValue(entityId, out DropTravel flowing))
                Travels[entityId] = flowing = new DropTravel();
            if (!flowing.HasFlow)
            {
                flowing.Flow = entry.Flow;
                flowing.HasFlow = true;
            }
            flowing.Flow += (entry.Flow - flowing.Flow) * Math.Min(1f, seconds / 1.5f);
            entry.Flow = flowing.Flow;
            // Riding: moving, and the camera is moving with it.
            float pace = velocity.Length();
            // Told mainly by place: the camera is inside this object's box (or within a couple of
            // metres of it), and only loosely by matching speed. The camera's speed is worked out from
            // two positions a frame apart and is noisy; a tight match on it failed on odd frames, and
            // on those frames everything on the ship was placed the other way, which showed as a
            // faint doubled, shifted copy of the rain in flight.
            Vector3D cameraCell = Vector3D.Transform(_cameraThen, entry.WorldInv) * entry.Scale + entry.Offset;
            Vector3D slack = entry.Scale * 2.0;
            bool within = cameraCell.X > -slack.X && cameraCell.Y > -slack.Y && cameraCell.Z > -slack.Z
                && cameraCell.X < entry.Size.X + slack.X && cameraCell.Y < entry.Size.Y + slack.Y && cameraCell.Z < entry.Size.Z + slack.Z;
            entry.Rides = pace > 0.3f && within && (velocity - _cameraVelocity).Length() < 3f + 0.5f * pace;
            entry.UpLocal = up;
            entry.AirLocal = air * WeatherState.AirScale;
            entry.Rate = WeatherState.DropRate(up, air, WeatherState.DropLarge);
            entry.RateM = WeatherState.DropRate(up, air, WeatherState.DropMedium);
            entry.RateS = WeatherState.DropRate(up, air, WeatherState.DropSmall);

            if (!Travels.TryGetValue(entityId, out DropTravel travel))
                Travels[entityId] = travel = new DropTravel();

            Add(travel, WeatherState.DropLarge, entry.Rate, seconds, now, out entry.Moved, out entry.Path);
            Add(travel, WeatherState.DropMedium, entry.RateM, seconds, now, out entry.MovedM, out entry.PathM);
            Add(travel, WeatherState.DropSmall, entry.RateS, seconds, now, out entry.MovedS, out entry.PathS);
        }

        private static void Add(DropTravel travel, int size, Vector3 rate, float seconds, long now, out Vector3 movedNow, out float pathNow)
        {
            // Kept within a couple of kilometres so the shader's single-precision numbers stay
            // good to a fraction of a millimetre. Wrapping shows as one rearrangement of the
            // drops, after more than half an hour of them running.
            Vector3D moved = travel.Moved[size] + (Vector3D)rate * seconds;
            moved.X -= TravelWrap * Math.Round(moved.X / TravelWrap);
            moved.Y -= TravelWrap * Math.Round(moved.Y / TravelWrap);
            moved.Z -= TravelWrap * Math.Round(moved.Z / TravelWrap);
            travel.Moved[size] = moved;

            double path = travel.Path[size] + rate.Length() * seconds;
            path -= TravelWrap * Math.Floor(path / TravelWrap);
            travel.Path[size] = path;
            travel.LastSeen = now;

            movedNow = (Vector3)moved;
            pathNow = (float)path;
        }

        private static void DropStaleTravels(long now)
        {
            StaleTravels.Clear();
            foreach (KeyValuePair<long, DropTravel> pair in Travels)
            {
                if (now - pair.Value.LastSeen > KnownLifetime)
                    StaleTravels.Add(pair.Key);
            }

            foreach (long key in StaleTravels)
                Travels.Remove(key);
        }

        private static readonly List<Sandbox.Engine.Physics.MyPhysics.HitInfo> ViewHits = new List<Sandbox.Engine.Physics.MyPhysics.HitInfo>();
        private static Vector3 _viewedNormal;
        private static string _viewedBy = "";

        /// <summary>What the search for the viewed surface's slant last found, for the menu.</summary>
        public static string ViewedStatus = "Viewed surface: not looked for yet.";

        // The rain drop simulation lays its water onto three flat maps, one per grid axis, and knows
        // nothing of how a surface really slants. For the one surface that matters most, the pane the
        // camera is looking through, find the slant here so drops on it can be pushed along the glass
        // the way they really would be. A line is cast both out from the camera and back towards it
        // (the camera is often inside the cockpit's own collision shape, which a line starting inside
        // does not hit), and the nearest hit within a few metres is taken.
        private static void FindViewedSurface(Vector3D camera, Vector3 forward)
        {
            try
            {
                Vector3D far = camera + (Vector3D)forward * 4.0;
                Vector3 normal = Vector3.Zero;
                double best = double.MaxValue;

                // First choice: the block models themselves, triangle by triangle. This sees the glass
                // as it is drawn, slant and all, where the collision shapes used below are often a
                // plain box around the block (a cockpit canopy at 45 degrees came back as a flat face).
                string found = "none";

                // Along the line of sight, both out from the camera and back towards it, step from one
                // triangle to the next and take the nearest one that is GLASS. Anything else on the way
                // (a seat, a dashboard, the inside of a cockpit's shell) is passed over: from the pilot's
                // seat the first thing in the way is usually part of the cockpit, not its canopy. Only if
                // no glass is found at all is the nearest other triangle used.
                Vector3 local = Vector3.Zero, otherNormal = Vector3.Zero, otherLocal = Vector3.Zero;
                double otherBest = double.MaxValue;
                foreach (TrackedGrid tracked in Tracked)
                for (int way = 0; way < 2; way++)
                {
                    MyCubeGrid grid = tracked.Grid;
                    if (grid == null || grid.Closed)
                        continue;

                    Vector3D from = way == 0 ? camera : far, to = way == 0 ? far : camera;
                    Vector3D along = Vector3D.Normalize(to - from);

                    for (int step = 0; step < 10 && Vector3D.DistanceSquared(from, to) > 0.0025; step++)
                    {
                        var sight = new LineD(from, to);
                        if (!grid.GetIntersectionWithLine(ref sight, out VRage.Game.Models.MyIntersectionResultLineTriangleEx? triangle, VRage.Game.Components.IntersectionFlags.ALL_TRIANGLES) || !triangle.HasValue)
                            break;

                        Vector3D point = triangle.Value.IntersectionPointInWorldSpace;
                        double distance = Vector3D.Distance(point, camera);

                        bool glass = false;
                        try
                        {
                            var model = (triangle.Value.Entity as MyEntity)?.Model;
                            glass = model != null && model.GetDrawTechnique(triangle.Value.Triangle.TriangleIndex) == VRageRender.Import.MyMeshDrawTechnique.GLASS;
                        }
                        catch
                        {
                            glass = false;
                        }

                        if (distance > 0.05)
                        {
                            Vector3 hitNormal = triangle.Value.NormalInWorldSpace;
                            Vector3 hitLocal = (Vector3)Vector3D.TransformNormal((Vector3D)hitNormal, grid.PositionComp.WorldMatrixNormalizedInv);
                            if (glass && distance < best)
                            {
                                best = distance;
                                normal = hitNormal;
                                local = hitLocal;
                                found = "glass";
                            }
                            else if (!glass && distance < otherBest)
                            {
                                otherBest = distance;
                                otherNormal = hitNormal;
                                otherLocal = hitLocal;
                            }
                        }

                        if (glass)
                            break;

                        from = point + along * 0.03;
                    }
                }

                if (found == "none" && otherNormal.LengthSquared() > 0.5f)
                {
                    normal = otherNormal;
                    local = otherLocal;
                    found = "model (no glass in the way)";
                }

                bool fromModel = normal.LengthSquared() > 0.5f;

                for (int pass = 0; pass < 2 && !fromModel; pass++)
                {
                    ViewHits.Clear();
                    if (pass == 0)
                        Sandbox.Engine.Physics.MyPhysics.CastRay(camera, far, ViewHits, 0);
                    else
                        Sandbox.Engine.Physics.MyPhysics.CastRay(far, camera, ViewHits, 0);

                    foreach (Sandbox.Engine.Physics.MyPhysics.HitInfo hit in ViewHits)
                    {
                        double distance = Vector3D.Distance(hit.Position, camera);
                        if (distance > 0.15 && distance < best)
                        {
                            best = distance;
                            normal = hit.HkHitInfo.Normal;
                            found = "collision shape";
                        }
                    }
                }

                _viewedNormal = normal.LengthSquared() > 0.5f ? Vector3.Normalize(normal) : Vector3.Zero;

                ViewedStatus = found == "none" ? "Viewed surface: not found." : "Viewed surface: slant from " + found
                    + (found != "collision shape" ? ", facing (" + local.X.ToString("0.00", CultureInfo.InvariantCulture) + ", " + local.Y.ToString("0.00", CultureInfo.InvariantCulture) + ", " + local.Z.ToString("0.00", CultureInfo.InvariantCulture) + ") in its grid." : ".");
                if (found != _viewedBy)
                {
                    _viewedBy = found;
                    Plugin.Log("Slant of the viewed surface now from: " + found + ". " + ViewedStatus);
                }
            }
            catch
            {
                _viewedNormal = Vector3.Zero;
            }

            lock (Sync)
                Shared.ViewedNormal = _viewedNormal;
        }

        /// <summary>
        /// Which way the surfaces near the camera really face, for the rain drop simulation.
        ///
        /// The simulation lays its water on three flat maps, one per grid axis, and left to itself
        /// treats every surface as facing squarely along one of them. This is a coarse companion to
        /// each water map (cells of about 3 cm) holding the true direction of the surface there,
        /// taken from the triangles of the block models themselves, with glass given the say where
        /// glass and something else share a cell, and between two panes the one nearer the camera. A drop
        /// then runs down the real slope of a slanted pane and is pushed up it by a head wind, on every
        /// pane at once, in view or not.
        ///
        /// It says how a drop runs and nothing else. (It also said how much rain lands there, by the one way it
        /// gave for each cell. But a pane has two faces, and every window in the game has both of them in its
        /// model, the same one always first: a window built the other way round was taken to look away from the
        /// rain, and got a twelfth of what the one beside it got. And panes behind one another share a cell.)
        ///
        /// Blocks with a model of their own are read (cockpits, windows, doors, machines). Plain
        /// armour is not: it has no model of its own, and stays as "faces along its axis".
        /// </summary>
        internal sealed class SurfaceMap
        {
            public long Grid;
            public int N;               // cells across one map; a power of two
            public float Cell;          // metres per cell; the map repeats every N cells, like the water maps
            public Vector3[][] Normals; // per axis, per cell: the direction faced, in the grid's frame; zero = not known
            public byte[][] Kinds;      // per axis, per cell: 0 nothing recorded, 1 some block's model, 2 glass
            public int Blocks, Triangles, GlassCells;
            public double Milliseconds;
        }

        private const int SurfaceCells = 128;
        private static SurfaceMap[] _surfaces;
        private static long _surfaceTicks;
        private static int _surfaceNext;
        private static readonly float[][] SurfaceNear = new float[3][];      // while a map is made: how far from the camera, along the axis, what each cell holds is

        /// <summary>What the last surface map took to build, for the menu.</summary>
        public static string SurfaceStatus = "Detailed surfaces: off.";

        // One triangle of a block's model, in the block's own frame. Read once per model and kept:
        // asking the model for its triangles one by one is slow, and every block of a kind shares them.
        internal struct ModelTriangle
        {
            public Vector3 A, B, C;
            public float Size;      // its longest side
            public bool Glass;
        }

        private static readonly Dictionary<VRage.Game.Models.MyModel, ModelTriangle[]> ModelTriangles = new Dictionary<VRage.Game.Models.MyModel, ModelTriangle[]>();

        private static ModelTriangle[] TrianglesOf(VRage.Game.Models.MyModel model)
        {
            if (ModelTriangles.TryGetValue(model, out ModelTriangle[] known))
                return known;

            ModelTriangle[] triangles;
            try
            {
                int count = model.GetTrianglesCount();
                triangles = new ModelTriangle[count];
                for (int t = 0; t < count; t++)
                {
                    VRage.Game.Models.MyTriangleVertexIndices corners = model.GetTriangle(t);
                    Vector3 a = model.GetVertex(corners.I0), b = model.GetVertex(corners.I1), c = model.GetVertex(corners.I2);
                    triangles[t] = new ModelTriangle
                    {
                        A = a, B = b, C = c,
                        Size = (float)Math.Sqrt(Math.Max((b - a).LengthSquared(), Math.Max((c - b).LengthSquared(), (a - c).LengthSquared()))),
                        Glass = model.GetDrawTechnique(t) == VRageRender.Import.MyMeshDrawTechnique.GLASS,
                    };
                }
            }
            catch
            {
                triangles = new ModelTriangle[0];
            }

            ModelTriangles[model] = triangles;
            return triangles;
        }

        // A surface map being made. It is made a millisecond at a time, over as many updates as it takes.
        private sealed class SurfaceBuild
        {
            public int Level;
            public SurfaceMap Map;
            public MyCubeGrid Grid;
            public Vector3 Eye;
            public float Cell, Reach;
            public bool GlassOnly;
            public readonly List<KeyValuePair<ModelTriangle[], Matrix>> Parts = new List<KeyValuePair<ModelTriangle[], Matrix>>();     // the models near enough, each with its place on the grid
            public int NextPart, NextTriangle;
            public long Ticks;
        }

        private static SurfaceBuild _building;
        private static readonly long SurfaceSlice = Stopwatch.Frequency / 1000;     // 1 ms an update
        private static readonly Vector3[] SurfaceEye = new Vector3[DropSim.Levels];
        private static readonly long[] SurfaceMade = new long[DropSim.Levels];

        // Two sets of arrays for each level, used in turn: the render thread may still be reading the
        // set last handed over while the next is being filled. (Fresh arrays every time were large
        // enough to be a steady load on the game's garbage collector.)
        private static readonly Vector3[][][][] SurfaceNormals = new Vector3[DropSim.Levels][][][];
        private static readonly byte[][][][] SurfaceKinds = new byte[DropSim.Levels][][][];
        private static readonly int[] SurfaceTurn = new int[DropSim.Levels];

        // Kept up for the grid the simulation is on, while it rains. A level's map is made again only
        // when it is needed: the first time, when the camera has moved a good part of the way to its
        // edge, or after twenty seconds (blocks get built and ground down). Making one walks every
        // model triangle of every block in reach, which took 10 to 120 ms in one go and was a visible
        // hitch every second; it is now spread out a millisecond an update, nearest level first.
        private static void UpdateSurfaceMap(Vector3D camera, long now)
        {
            if (!WeatherState.RainDetailedSurfaces || ShelterFeed.DropsWanted <= 0f && ShelterFeed.DropLevel <= 0f)
            {
                if (_surfaces != null || !WeatherState.RainDetailedSurfaces)
                    SurfaceStatus = WeatherState.RainDetailedSurfaces ? "Detailed surfaces: waiting for rain." : "Detailed surfaces: off.";
                _surfaces = null;
                _building = null;
                lock (Sync)
                    Shared.Surfaces = null;
                return;
            }

            long wanted = ShelterFeed.SimGrid;
            MyCubeGrid grid = null;
            foreach (TrackedGrid tracked in Tracked)
                if (tracked.Grid != null && !tracked.Grid.Closed && tracked.Grid.EntityId == wanted)
                    grid = tracked.Grid;

            if (grid == null)
            {
                _building = null;
                return;
            }

            if (_building != null && !ReferenceEquals(_building.Grid, grid))
                _building = null;

            if (_building == null)
            {
                Vector3 eye = (Vector3)Vector3D.Transform(camera, grid.PositionComp.WorldMatrixNormalizedInv);
                int due = -1;
                for (int level = 0; level < DropSim.Levels && due < 0; level++)
                {
                    bool have = _surfaces != null && _surfaces[level] != null && _surfaces[level].Grid == grid.EntityId;
                    Vector3 moved = eye - SurfaceEye[level];
                    float far = Math.Max(Math.Abs(moved.X), Math.Max(Math.Abs(moved.Y), Math.Abs(moved.Z)));
                    if (!have || far > 0.10f * DropSim.Reach * DropSim.Scales[level] || now - SurfaceMade[level] > Stopwatch.Frequency * 20)
                        due = level;
                }

                if (due < 0)
                    return;

                BeginSurfaceBuild(due, grid, eye);
            }

            if (StepSurfaceBuild())
                FinishSurfaceBuild(now);
        }

        private static void BeginSurfaceBuild(int level, MyCubeGrid grid, Vector3 eye)
        {
            int n = SurfaceCells;
            if (SurfaceNormals[level] == null)
            {
                SurfaceNormals[level] = new Vector3[2][][];
                SurfaceKinds[level] = new byte[2][][];
                for (int turn = 0; turn < 2; turn++)
                {
                    SurfaceNormals[level][turn] = new[] { new Vector3[n * n], new Vector3[n * n], new Vector3[n * n] };
                    SurfaceKinds[level][turn] = new[] { new byte[n * n], new byte[n * n], new byte[n * n] };
                }
            }

            int use = SurfaceTurn[level] = 1 - SurfaceTurn[level];
            for (int axis = 0; axis < 3; axis++)
            {
                Array.Clear(SurfaceNormals[level][use][axis], 0, n * n);
                Array.Clear(SurfaceKinds[level][use][axis], 0, n * n);
                if (SurfaceNear[axis] == null)
                    SurfaceNear[axis] = new float[n * n];
            }

            var build = new SurfaceBuild
            {
                Level = level,
                Grid = grid,
                Eye = eye,
                Cell = DropSim.Period * DropSim.Scales[level] / n,
                Reach = DropSim.Reach * DropSim.Scales[level] * 1.12f,   // a little past the square in use, so it still serves when the camera has moved some
            };
            build.Map = new SurfaceMap { Grid = grid.EntityId, N = n, Cell = build.Cell, Normals = SurfaceNormals[level][use], Kinds = SurfaceKinds[level][use] };

            // What is near enough to matter, noted now: the making is spread over many updates. With drops on glass only, the glass alone: a
            // cockpit's panes are some hundreds of triangles out of twenty thousand.
            build.GlassOnly = WeatherState.RainGlassOnly;
            MatrixD toGrid = grid.PositionComp.WorldMatrixNormalizedInv;
            foreach (MyCubeBlock fat in grid.GetFatBlocks())
                if (fat != null && !fat.Closed)
                    AddSurfaces(build, fat, ref toGrid, 0);

            _building = build;
        }

        private static void AddSurfaces(SurfaceBuild build, MyEntity entity, ref MatrixD toGrid, int deep)
        {
            VRage.Game.Models.MyModel model = entity.Model;
            if (model != null)
            {
                Vector3 centre = (Vector3)Vector3D.Transform(entity.PositionComp.WorldVolume.Center, ref toGrid);
                float size = (float)entity.PositionComp.WorldVolume.Radius, reach = build.Reach;
                Vector3 eye = build.Eye;
                if (Math.Abs(centre.X - eye.X) <= reach + size && Math.Abs(centre.Y - eye.Y) <= reach + size && Math.Abs(centre.Z - eye.Z) <= reach + size)
                {
                    ModelTriangle[] triangles = build.GlassOnly ? GlassOf(model)?.Triangles : TrianglesOf(model);
                    if (triangles != null && triangles.Length > 0)
                        build.Parts.Add(new KeyValuePair<ModelTriangle[], Matrix>(triangles, PlaceIn(entity, ref toGrid)));
                }
            }

            if (deep < 3 && entity.Subparts != null)
                foreach (KeyValuePair<string, MyEntitySubpart> part in entity.Subparts)
                    if (part.Value != null && !part.Value.Closed)
                        AddSurfaces(build, part.Value, ref toGrid, deep + 1);
        }

        /// <summary>Continues the map being made for one time slice. True when it is finished.</summary>
        private static bool StepSurfaceBuild()
        {
            SurfaceBuild build = _building;
            SurfaceMap map = build.Map;
            long started = Stopwatch.GetTimestamp();
            int n = map.N;
            float cell = build.Cell, reach = build.Reach;
            Vector3 eye = build.Eye;
            int checkedAt = 0;

            while (build.NextPart < build.Parts.Count)
            {
                ModelTriangle[] triangles = build.Parts[build.NextPart].Key;
                Matrix toGrid = build.Parts[build.NextPart].Value;
                if (build.NextTriangle == 0)
                    map.Blocks++;

                for (; build.NextTriangle < triangles.Length; build.NextTriangle++)
                {
                    if ((++checkedAt & 127) == 0 && Stopwatch.GetTimestamp() - started > SurfaceSlice)
                    {
                        build.Ticks += Stopwatch.GetTimestamp() - started;
                        return false;
                    }

                    ModelTriangle triangle = triangles[build.NextTriangle];

                    // Anything but glass that is much smaller than a cell cannot be told from its neighbours.
                    if (!triangle.Glass && triangle.Size < cell * 0.5f)
                        continue;

                    Vector3 a = Vector3.Transform(triangle.A, toGrid);
                    Vector3 b = Vector3.Transform(triangle.B, toGrid);
                    Vector3 c = Vector3.Transform(triangle.C, toGrid);

                    Vector3 normal = Vector3.Cross(b - a, c - a);
                    float area2 = normal.Length();
                    if (area2 < 1e-7f)
                        continue;
                    normal /= area2;

                    // The map this triangle's pixels read: the axis it faces most squarely, with the
                    // same slight preference among the axes as the shader has.
                    float fx = Math.Abs(normal.X), fy = Math.Abs(normal.Y) * 1.03f, fz = Math.Abs(normal.Z) * 1.06f;
                    int axis = fx >= fy && fx >= fz ? 0 : (fy >= fz ? 1 : 2);

                    Vector2 pa = SurfaceAcross(a, axis), pb = SurfaceAcross(b, axis), pc = SurfaceAcross(c, axis);
                    Vector2 middle = SurfaceAcross(eye, axis);
                    float minX = Math.Min(pa.X, Math.Min(pb.X, pc.X)), maxX = Math.Max(pa.X, Math.Max(pb.X, pc.X));
                    float minY = Math.Min(pa.Y, Math.Min(pb.Y, pc.Y)), maxY = Math.Max(pa.Y, Math.Max(pb.Y, pc.Y));
                    if (maxX < middle.X - reach || minX > middle.X + reach || maxY < middle.Y - reach || minY > middle.Y + reach)
                        continue;

                    bool glass = triangle.Glass;

                    byte rank = glass ? (byte)2 : (byte)1;
                    map.Triangles++;

                    int x0 = (int)Math.Floor(Math.Max(minX, middle.X - reach) / cell), x1 = (int)Math.Floor(Math.Min(maxX, middle.X + reach) / cell);
                    int y0 = (int)Math.Floor(Math.Max(minY, middle.Y - reach) / cell), y1 = (int)Math.Floor(Math.Min(maxY, middle.Y + reach) / cell);
                    bool small = x1 - x0 <= 1 && y1 - y0 <= 1;
                    byte[] kinds = map.Kinds[axis];
                    Vector3[] normals = map.Normals[axis];
                    float[] nears = SurfaceNear[axis];
                    Vector3 away = (a + b + c) / 3f - eye;
                    float near = Math.Abs(axis == 0 ? away.X : axis == 1 ? away.Y : away.Z);

                    for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        // A triangle smaller than a cell counts for the cells it touches; a larger one
                        // only for cells whose middle it covers.
                        if (!small && !Covers(pa, pb, pc, (x + 0.5f) * cell, (y + 0.5f) * cell))
                            continue;

                        int at = (x & (n - 1)) + (y & (n - 1)) * n;
                        if (rank > kinds[at] || rank == kinds[at] && near < nears[at])
                        {
                            if (glass && kinds[at] != 2)
                                map.GlassCells++;
                            kinds[at] = rank;
                            normals[at] = normal;
                            nears[at] = near;
                        }
                    }
                }

                build.NextPart++;
                build.NextTriangle = 0;
            }

            build.Ticks += Stopwatch.GetTimestamp() - started;
            return true;
        }

        private static void FinishSurfaceBuild(long now)
        {
            SurfaceBuild build = _building;
            _building = null;
            SurfaceMap map = build.Map;
            map.Milliseconds = build.Ticks * 1000.0 / Stopwatch.Frequency;
            SurfaceEye[build.Level] = build.Eye;
            SurfaceMade[build.Level] = now;

            // A new outer array each time: the render thread may be reading the old one.
            var maps = new SurfaceMap[DropSim.Levels];
            if (_surfaces != null)
                Array.Copy(_surfaces, maps, maps.Length);
            maps[build.Level] = map;
            _surfaces = maps;
            lock (Sync)
                Shared.Surfaces = maps;

            var status = new System.Text.StringBuilder("Detailed surfaces (made when needed, 1 ms an update):");
            string[] names = { " near ", "; mid ", "; far " };
            for (int i = 0; i < maps.Length; i++)
            {
                status.Append(names[Math.Min(i, 2)]);
                if (maps[i] == null || maps[i].Grid != build.Grid.EntityId)
                    status.Append("not made yet");
                else
                    status.Append(maps[i].Milliseconds.ToString("0.0", CultureInfo.InvariantCulture)).Append(" ms in all (").Append(maps[i].Blocks).Append(" models, ").Append(maps[i].GlassCells).Append(" glass cells)");
            }

            SurfaceStatus = status.Append('.').ToString();
        }

        private static Vector2 SurfaceAcross(Vector3 v, int axis)
        {
            return axis == 0 ? new Vector2(v.Y, v.Z) : axis == 1 ? new Vector2(v.X, v.Z) : new Vector2(v.X, v.Y);
        }

        private static bool Covers(Vector2 a, Vector2 b, Vector2 c, float x, float y)
        {
            float d1 = (x - b.X) * (a.Y - b.Y) - (a.X - b.X) * (y - b.Y);
            float d2 = (x - c.X) * (b.Y - c.Y) - (b.X - c.X) * (y - c.Y);
            float d3 = (x - a.X) * (c.Y - a.Y) - (c.X - a.X) * (y - a.Y);
            bool negative = d1 < 0f || d2 < 0f || d3 < 0f;
            bool positive = d1 > 0f || d2 > 0f || d3 > 0f;
            return !(negative && positive);
        }
    }
}
