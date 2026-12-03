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
    /// Each record is six numbers (see <see cref="DepositRecord"/>). Nothing is tracked per
    /// block. The render side gets a short table of boxes each frame; a pixel finds the box it
    /// is in and uses that object's record and map.
    ///
    /// Sealed-room maps are worked out here with the same block-by-block airtightness rules the
    /// game uses for pressurisation, one grid at a time, a millisecond per frame, and packed
    /// side by side into one 3D texture.
    /// </summary>
    internal static class Scene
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
        private static readonly long RefreshDelay = Stopwatch.Frequency * 3;    // rest before a grid is mapped again

        internal struct Entry
        {
            public MatrixD WorldInv;
            public Vector3D Scale;   // local metres -> box units, per axis
            public Vector3D Offset;  // added after scaling
            public Vector3 Size;     // box size in those units
            public float AtlasX;     // where this grid's sealed-room map starts in the atlas, or -1
            public float PX, PY, PZ, NX, NY, NZ;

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

            /// <summary>Stopwatch time the drop travel was last added up, so the render side can carry it on to the moment it draws.</summary>
            public long MotionTicks;
            public float GPX, GPY, GPZ, GNX, GNY, GNZ;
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
        }

        private static readonly object Sync = new object();
        private static readonly Frame Shared = new Frame();
        private static readonly List<TrackedGrid> Tracked = new List<TrackedGrid>();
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

        /// <summary>Deepest ground value, for the shader's fallback path when the table is not reaching it.</summary>
        public static float FallbackAmount;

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
                destination.GPX = Shared.GPX; destination.GPY = Shared.GPY; destination.GPZ = Shared.GPZ;
                destination.GNX = Shared.GNX; destination.GNY = Shared.GNY; destination.GNZ = Shared.GNZ;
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

                if (!ReferenceEquals(session, _session))
                {
                    // Entity ids mean nothing in another world.
                    Reset();
                    _session = session;
                }

                long now = Stopwatch.GetTimestamp();
                float deepest = DeepestRecord();
                bool wanted = WeatherState.Intensity > 0f || WeatherState.DebugView || deepest > 0f;
                if (!wanted)
                {
                    if (!_idle)
                        GoIdle();
                    _lastDeposit = now;
                    return;
                }

                _idle = false;
                Vector3D cameraPosition = camera.Position;

                DropClosedGrids();
                if (_tick++ % RetrackTicks == 0)
                    Retrack(cameraPosition, now);

                if (_tick % DepositTicks == 0)
                {
                    float seconds = _lastDeposit == 0 ? 0f : (float)((now - _lastDeposit) / (double)Stopwatch.Frequency);
                    _lastDeposit = now;
                    Deposit(Math.Min(seconds, 1f), now);
                }

                if (WeatherState.ShelterEnabled)
                {
                    StepFlood(cameraPosition, now);
                    if (_tick % ShareTicks == 0)
                        UpdateShares(now);
                }
                else
                {
                    CancelFlood();
                }

                if (_atlasDirty)
                    RebuildAtlas();

                if (_tick % 10 == 0)
                    FindViewedSurface(camera.Position, camera.ForwardVector);
                UpdateSurfaceMap(cameraPosition, now);

                Publish();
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
            Tracked.Clear();
            Known.Clear();
            Records.Clear();
            Travels.Clear();
            _lastTravel = 0;
            Ground.Set(0f);
            _character = null;
            _characterId = 0;
            _atlas = null;
            _atlasDirty = false;
            _session = null;
            _lastDeposit = 0;
            GoIdle();
        }

        /// <summary>Sets every record to fully covered, or clears them all.</summary>
        public static void SetAll(float value)
        {
            Ground.Set(value);
            _character?.Set(value);
            foreach (DepositRecord record in Records.Values)
                record.Set(value);
            _idle = false;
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
                + (_character != null ? " and you" : "") + ". Ground " + Ground.Max.ToString("0.00", CultureInfo.InvariantCulture) + ".";

            if (!WeatherState.ShelterEnabled)
                return text + "\nSealed-room test is off.";

            return text + "\nSealed maps " + maps + "/" + Tracked.Count + ", " + cells + " sealed or solid cells"
                + (Flood.Running ? ", mapping" : "") + ", last pass " + _lastFloodSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s";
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
                Shared.GPX = Shared.GPY = Shared.GPZ = Shared.GNX = Shared.GNY = Shared.GNZ = 0f;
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

        // The ground's build-up belongs to the planet the camera is on. Terrain anywhere else
        // (another planet or a moon in the sky, an asteroid) is left alone.
        private static void FindPlanet(Vector3D cameraPosition)
        {
            _planetRadius = 0f;

            MyPlanet planet = MyGamePruningStructure.GetClosestPlanet(cameraPosition);
            if (planet == null)
                return;

            Vector3D centre = planet.PositionComp.GetPosition();
            float reach = Math.Max(planet.MaximumRadius, planet.AtmosphereRadius);
            if (Vector3D.Distance(cameraPosition, centre) > reach * 1.3)
                return; // well out in space: not "on" it

            _planetCentre = centre;
            _planetRadius = planet.MaximumRadius * 1.02f;
        }

        // A record outlives tracking, so a grid that drops out of range and comes back keeps what it had,
        // less the fade for the time it was away.
        private static DepositRecord RecordFor(long entityId, long now)
        {
            if (Records.TryGetValue(entityId, out DepositRecord record))
            {
                if (record.LastTicks != 0)
                    record.Fade((float)((now - record.LastTicks) / (double)Stopwatch.Frequency), WeatherState.FadeSeconds);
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

        private static void Deposit(float seconds, long now)
        {
            // Nothing arrives where there is no air to carry it, and what has built up goes up to
            // five times sooner in vacuum (still by patches shrinking, never by fading through).
            float intensity = WeatherState.StormHere;
            float fall = WeatherState.FallSpeedNow;
            float build = WeatherState.BuildSeconds;
            float fade = WeatherState.FadeSeconds / (1f + 4f * (1f - WeatherState.AirPressure));
            Vector3 groundFlow = WeatherState.GroundFlow;

            // Ground frame: X east, Y up, Z north.
            var groundLocal = new Vector3(
                Vector3.Dot(groundFlow, WeatherState.East), Vector3.Dot(groundFlow, WeatherState.Up), Vector3.Dot(groundFlow, WeatherState.North));
            Ground.Integrate(groundLocal, intensity, fall, seconds, build, fade);
            Ground.LastTicks = now;
            FallbackAmount = Ground.Max;

            foreach (TrackedGrid tracked in Tracked)
            {
                MyCubeGrid grid = tracked.Grid;
                Vector3 flow = groundFlow - grid.Physics.LinearVelocity;
                Vector3 local = (Vector3)Vector3D.TransformNormal((Vector3D)flow, grid.PositionComp.WorldMatrixNormalizedInv);
                // A ship parked inside another grid's sealed hangar gets nothing new; what it carries in fades.
                bool sheltered = IsSealedAt(grid.PositionComp.WorldAABB.Center, tracked);
                tracked.Record.Integrate(local, sheltered ? 0f : intensity, fall, seconds, build, fade);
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
            Vector3 characterLocal = (Vector3)Vector3D.TransformNormal((Vector3D)(groundFlow - velocity), character.PositionComp.WorldMatrixNormalizedInv);
            bool indoors = IsSealedAt(character.PositionComp.WorldAABB.Center, null);
            _character.Integrate(characterLocal, indoors ? 0f : intensity, fall, seconds, build, fade);
            _character.LastTicks = now;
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
                TrackedGrid next = null;
                foreach (TrackedGrid tracked in Tracked)
                {
                    if (tracked.Map == null)
                    {
                        next = tracked;
                        break;
                    }

                    if (now - tracked.LastFlood > RefreshDelay && (next == null || tracked.LastFlood < next.LastFlood))
                        next = tracked;
                }

                if (next == null)
                    return;

                BeginFlood(next, cameraPosition, now);
            }

            if (Flood.Step(BlockedDelegate, StepBudget))
                BeginClassify();
        }

        private static void BeginFlood(TrackedGrid target, Vector3D cameraPosition, long now)
        {
            MyCubeGrid grid = target.Grid;

            // One spare cell all round, so the outside air has a way around the grid.
            Vector3I min = grid.Min - Vector3I.One;
            Vector3I max = grid.Max + Vector3I.One;
            Vector3I cameraCell = grid.WorldToGridInteger(cameraPosition);
            ClampAxis(ref min.X, ref max.X, cameraCell.X);
            ClampAxis(ref min.Y, ref max.Y, cameraCell.Y);
            ClampAxis(ref min.Z, ref max.Z, cameraCell.Z);

            _floodTarget = target;
            _floodGrid = grid;
            _floodStarted = now;
            Flood.Begin(min, max - min + Vector3I.One);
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
        private static int _pendingSealed;
        private static int _classifyIndex;

        private static void BeginClassify()
        {
            _pendingMap = Flood.BuildResult(out _pendingSealed);
            _pendingKind = new byte[_pendingMap.Length];
            _classifyIndex = 0;

            // Work from a copy of the block list: this is spread over several frames and the grid may change meanwhile.
            ClassifyBlocks.Clear();
            ClassifyBlocks.AddRange(_floodGrid.GetBlocks());
            _classifying = true;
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
                    // Only panes need marking for now: the shader treats a solid block's cell and a sealed
                    // room's air the same way, so nothing is gained by telling those two apart.
                    if (!IsPane(block))
                        continue;

                    Vector3I min = block.Min, max = block.Max;
                    for (int z = min.Z; z <= max.Z; z++)
                    for (int y = min.Y; y <= max.Y; y++)
                    for (int x = min.X; x <= max.X; x++)
                    {
                        int lx = x - boxMin.X, ly = y - boxMin.Y, lz = z - boxMin.Z;
                        if (lx < 0 || ly < 0 || lz < 0 || lx >= dims.X || ly >= dims.Y || lz >= dims.Z)
                            continue;

                        _pendingKind[lx + dims.X * (ly + dims.Y * lz)] = KindPane;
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
            return true;
        }

        // Thin glass with the weather right behind it: window blocks of every shape, and cockpit canopies.
        // Told apart by name, because nothing in a block's definition says how thick its glass is.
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
                return;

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
        // the grid's own record does the fading then.
        private static void UpdateShares(long now)
        {
            float intensity = WeatherState.StormHere;
            float build = Math.Max(WeatherState.BuildSeconds, 0.1f);
            float fade = Math.Max(WeatherState.FadeSeconds, 0.1f);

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
                float loss = seconds / fade;
                bool changed = false;

                for (int i = 0; i < share.Length; i++)
                {
                    float value = share[i];
                    if (map[i] == ShelterFlood.Sealed)
                    {
                        if (value <= 0f)
                            continue;
                        share[i] = Math.Max(0f, value - loss);
                        changed = true;
                    }
                    else if (value < 1f && gain > 0f)
                    {
                        share[i] = Math.Min(1f, value + gain);
                        changed = true;
                    }
                }

                if (changed)
                    _atlasDirty = true;
            }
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
                                : (byte)(253f - share[source + x] * 253f + 0.5f);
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
                        SetDepths(ref entry, _character);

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
                    SetDepths(ref entry, tracked.Record);
                    entry.Flow = WeatherState.GroundFlow - grid.Physics.LinearVelocity;
                    Carry(ref entry, grid.EntityId, grid.Physics.LinearVelocity, travelSeconds, travelNow);
                }

                Shared.Count = count;
                Shared.GroundRow0 = WeatherState.East;
                Shared.GroundRow1 = WeatherState.Up;
                Shared.GroundRow2 = WeatherState.North;
                Shared.GPX = Ground.Sides[0]; Shared.GPY = Ground.Sides[1]; Shared.GPZ = Ground.Sides[2];
                Shared.GNX = Ground.Sides[3]; Shared.GNY = Ground.Sides[4]; Shared.GNZ = Ground.Sides[5];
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
                Shared.SupplyRate = 0.3f + WeatherState.Intensity;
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
        /// glass and something else share a cell. A drop then runs down the real slope of a slanted
        /// pane and is pushed up it by a head wind, on every pane at once, in view or not.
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
            public int Blocks, Triangles, GlassCells;
            public double Milliseconds;
        }

        private const int SurfaceCells = 128;
        private static SurfaceMap[] _surfaces;
        private static long _surfaceTicks;
        private static int _surfaceNext;
        private static byte[][] _surfaceRank;

        /// <summary>What the last surface map took to build, for the menu.</summary>
        public static string SurfaceStatus = "Detailed surfaces: off.";

        // Rebuilt every few seconds while it rains, for the grid the simulation is on: one level of
        // the simulation each second, in turn, so no single update carries all three. The cost is
        // measured and shown, because it depends entirely on how many modelled blocks are close by.
        private static void UpdateSurfaceMap(Vector3D camera, long now)
        {
            if (!WeatherState.RainDetailedSurfaces || WeatherState.Type != WeatherState.TypeRain || WeatherState.Intensity <= 0f)
            {
                if (_surfaces != null || !WeatherState.RainDetailedSurfaces)
                    SurfaceStatus = WeatherState.RainDetailedSurfaces ? "Detailed surfaces: waiting for rain." : "Detailed surfaces: off.";
                _surfaces = null;
                lock (Sync)
                    Shared.Surfaces = null;
                return;
            }

            if (_surfaceTicks != 0 && now - _surfaceTicks < Stopwatch.Frequency)
                return;

            long wanted = ShelterFeed.SimGrid;
            MyCubeGrid grid = null;
            foreach (TrackedGrid tracked in Tracked)
            {
                if (tracked.Grid != null && !tracked.Grid.Closed && tracked.Grid.EntityId == wanted)
                    grid = tracked.Grid;
            }

            if (grid == null)
                return;

            _surfaceTicks = now;
            long started = Stopwatch.GetTimestamp();

            // A level's map covers that level's square, with cells as much larger as the level is.
            int level = _surfaceNext;
            _surfaceNext = (_surfaceNext + 1) % DropSim.Levels;
            int n = SurfaceCells;
            float cell = DropSim.Period * DropSim.Scales[level] / n;
            float reach = DropSim.Reach * DropSim.Scales[level];
            var map = new SurfaceMap { Grid = grid.EntityId, N = n, Cell = cell, Normals = new[] { new Vector3[n * n], new Vector3[n * n], new Vector3[n * n] } };
            if (_surfaceRank == null)
                _surfaceRank = new[] { new byte[n * n], new byte[n * n], new byte[n * n] };
            for (int axis = 0; axis < 3; axis++)
                Array.Clear(_surfaceRank[axis], 0, n * n);

            Vector3 eye = (Vector3)Vector3D.Transform(camera, grid.PositionComp.WorldMatrixNormalizedInv);
            float gridSize = grid.GridSize;

            foreach (MySlimBlock slim in grid.GetBlocks())
            {
                MyCubeBlock fat = slim.FatBlock;
                if (fat == null || fat.Closed || fat.Model == null)
                    continue;

                // Near enough to matter?
                Vector3 centre = (Vector3)fat.PositionComp.LocalMatrixRef.Translation;
                float size = fat.PositionComp.LocalVolume.Radius;
                if (Math.Abs(centre.X - eye.X) > reach + size || Math.Abs(centre.Y - eye.Y) > reach + size || Math.Abs(centre.Z - eye.Z) > reach + size)
                    continue;

                VRage.Game.Models.MyModel model = fat.Model;
                Matrix toGrid = (Matrix)fat.PositionComp.LocalMatrixRef;
                int count;
                try
                {
                    count = model.GetTrianglesCount();
                }
                catch
                {
                    continue;
                }

                map.Blocks++;
                for (int t = 0; t < count; t++)
                {
                    VRage.Game.Models.MyTriangleVertexIndices corners = model.GetTriangle(t);
                    Vector3 a = Vector3.Transform(model.GetVertex(corners.I0), toGrid);
                    Vector3 b = Vector3.Transform(model.GetVertex(corners.I1), toGrid);
                    Vector3 c = Vector3.Transform(model.GetVertex(corners.I2), toGrid);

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

                    bool glass = model.GetDrawTechnique(t) == VRageRender.Import.MyMeshDrawTechnique.GLASS;
                    byte rank = glass ? (byte)2 : (byte)1;
                    map.Triangles++;

                    int x0 = (int)Math.Floor(Math.Max(minX, middle.X - reach) / cell), x1 = (int)Math.Floor(Math.Min(maxX, middle.X + reach) / cell);
                    int y0 = (int)Math.Floor(Math.Max(minY, middle.Y - reach) / cell), y1 = (int)Math.Floor(Math.Min(maxY, middle.Y + reach) / cell);
                    bool small = x1 - x0 <= 1 && y1 - y0 <= 1;

                    for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        // A triangle smaller than a cell counts for the cells it touches; a larger one
                        // only for cells whose middle it covers.
                        if (!small && !Covers(pa, pb, pc, (x + 0.5f) * cell, (y + 0.5f) * cell))
                            continue;

                        int at = (x & (n - 1)) + (y & (n - 1)) * n;
                        if (rank > _surfaceRank[axis][at])
                        {
                            if (glass && _surfaceRank[axis][at] < 2)
                                map.GlassCells++;
                            _surfaceRank[axis][at] = rank;
                            map.Normals[axis][at] = normal;
                        }
                    }
                }
            }

            map.Milliseconds = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            // A new array each time: the render thread may be reading the old one.
            var maps = new SurfaceMap[DropSim.Levels];
            if (_surfaces != null)
                Array.Copy(_surfaces, maps, maps.Length);
            maps[level] = map;
            _surfaces = maps;
            lock (Sync)
                Shared.Surfaces = maps;

            var status = new System.Text.StringBuilder("Detailed surfaces, one level a second:");
            string[] names = { " near ", "; mid ", "; far " };
            for (int i = 0; i < maps.Length; i++)
            {
                status.Append(names[Math.Min(i, 2)]);
                if (maps[i] == null || maps[i].Grid != grid.EntityId)
                    status.Append("not built yet");
                else
                    status.Append(maps[i].Milliseconds.ToString("0.0", CultureInfo.InvariantCulture)).Append(" ms (").Append(maps[i].Blocks).Append(" blocks, ").Append(maps[i].GlassCells).Append(" glass cells)");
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

        private static void SetDepths(ref Entry entry, DepositRecord record)
        {
            entry.PX = record.Sides[0]; entry.PY = record.Sides[1]; entry.PZ = record.Sides[2];
            entry.NX = record.Sides[3]; entry.NY = record.Sides[4]; entry.NZ = record.Sides[5];
        }
    }
}
