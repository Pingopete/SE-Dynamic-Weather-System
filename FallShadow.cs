using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The one shared shadow of what falls: how much of the rain, the snow or the dust that falls along a given way reaches
    /// a place, past the blocks of the grids near the camera (RainStops.cs) and past the ground (RainTops.cs). The falling
    /// drops, the volumes of rain, the drops on glass and what lies on the ground all ask this, and so have one answer.
    ///
    /// Asked in a shader through Shaders\FallShadow.hlsl, which the sky's shaders and the game's own surface shaders both
    /// have; asked on the processor through Ask (FallShadow.Ask.cs). docs-research/refactor/shared-shadow.md is how to.
    ///
    /// What falls is not asked about by name, only by its way: a velocity through the world. Three are kept here: that of
    /// whatever is falling now, a slow mean of it, and straight down (what stands right over a place). Snow and dust need nothing more while they are what falls; something
    /// that falls beside the rain in a way of its own gets a number of its own (raise Ways here and in the shader, and have
    /// Flow give it its velocity).
    ///
    /// It is handed to the card once a frame, before anything is drawn (ShelterFeed.OnFrame), on the drawing thread. What it
    /// is made from is found out only while something falls near by, or while somebody asks for it to be kept (Keep).
    /// </summary>
    internal static partial class FallShadow
    {
        /// <summary>The slots it sits in, in the sky's shaders and the game's alike. The game uses constants 0 to 7 and textures up to 29. Must match FallShadow.hlsl.</summary>
        public const int ConstantSlot = 11, BlocksSlot = 84, GroundSlot = 85, PathsSlot = 86;

        /// <summary>The ways of falling: that of what is falling now, gusts and all, a slow mean of it, and straight down. Must match FALL_NOW, FALL_LASTING and FALL_STRAIGHT.</summary>
        public const int Falling = 0, Lasting = 1, Straight = 2, Ways = 3;

        /// <summary>Maps of the ground: a fine and a coarse one for each way.</summary>
        public const int Maps = Ways * 2;

        private const float Slowly = 45f;           // seconds in which a slow mean goes two thirds of the way to what is now: of how a ship goes
        // And that of the fall. It is of the wind without its gusts (Give): it was of the fall as it is at the camera, gusts and all, and the gusts take half a minute to go by, so the mean itself
        // went up and down with every one of them. All that is wet lies by it: the edge of every dry place on wall and floor went to and fro along with it for as long as the wind was gusty.
        private const float FallSlowly = 90f, FallSoonest = 5f;

        // ---- what it is made of -----------------------------------------------------------------------------------

        /// <summary>The pictures of what is solid in the grids near by, side by side (two words a cell, BlockCover.Put). Never changed once handed over.</summary>
        internal sealed class Blocks
        {
            public ulong[] Cells;
            public ulong[] Light;                   // the same for light: panes let most of it through (null: nobody goes by it)
            public uint[] Bright;                   // and the colour of each cell, red in the lowest byte
            public int X, Y, Z;
        }

        /// <summary>One of those grids.</summary>
        internal struct Grid
        {
            public long Id;                         // its entity id
            public MatrixD WorldInv;                // from the world to its own metres
            public double Size;                     // metres to a cell
            public Vector3I Min, Dims;
            public int AtX;                         // where it starts in the picture
            public uint[] Paths;                   // directional visibility in local cells, null until RainPaths finishes
            public int[] Occupied;                 // immutable cell addresses for the opt-in projection
            public bool Mobile, Surveying, Guard;
            public bool Beyond;                    // not among the so many that have light of their own (PerfPage.Grids; RainStops.Rank)
            public Vector3 CoverMin, CoverMax;
            public Vector3 Velocity;
            public Vector3 Slowly;                  // a slow mean of that while something falls: how it stood to what a fall has left on it
            public float Stands;                    // how long it has stood where it stands: 0 under way or just come to rest, 1 a minute and a half and more
        }

        /// <summary>A map of the ground along one way of falling. Never changed once handed over.</summary>
        internal sealed class Ground
        {
            public float[] High;                    // metres over `At`, RainTops.None where nothing stands; the place furthest west and south first, east goes fastest
            public float Place;                     // metres from one place to the next
            public Vector3D At;                     // what the places are counted from: somewhere the camera was not long ago
            public Vector3 East, North, Up;
            public Vector2 Lean;                    // how far east and north it falls for each metre down
            public int FirstX, FirstY;              // the corner of the first place, in places east and north of At, where the lines cross At's own height
        }

        /// <summary>All of it at one moment.</summary>
        internal sealed class State
        {
            public Vector3D Camera;                 // the camera of the frame: what the maps of the ground are laid out from
            public Vector3D CameraThen;             // and where it was at the moment the grids were where they are said to be here
            public Blocks Blocks;
            public int Count;
            public readonly Grid[] Grids = new Grid[RainStops.Most];
            public readonly Ground[] Grounds = new Ground[Maps];
            public readonly Vector3[] Goes = new Vector3[Ways];
            public float Keeps;                     // how far what a fall has left keeps to where it lands, 0 to 1 (WeatherState.WetKeeps; Shaders\FallLeft.hlsl)

            public State Copy()
            {
                var copy = new State { Camera = Camera, CameraThen = CameraThen, Blocks = Blocks, Count = Count, Keeps = Keeps };
                Array.Copy(Grids, copy.Grids, Grids.Length);
                Array.Copy(Grounds, copy.Grounds, Grounds.Length);
                Array.Copy(Goes, copy.Goes, Goes.Length);
                return copy;
            }

            public void Clear()
            {
                Blocks = null;
                Count = 0;
                Array.Clear(Grids, 0, Grids.Length);
                Array.Clear(Grounds, 0, Grounds.Length);
            }
        }

        // ---- who wants it, and which way things fall ----------------------------------------------------------------

        private static readonly long[] KeptAt = new long[Ways];

        /// <summary>
        /// Says that somebody goes by the shadow along this way: it is then found out for another ten seconds, whether or
        /// not anything is falling. Called again and again for as long as it is wanted, from any thread; it costs a note of the time.
        /// </summary>
        public static void Keep(int way)
        {
            Volatile.Write(ref KeptAt[way], Stopwatch.GetTimestamp());
        }

        /// <summary>The same for what goes by where a fall has landed (Shaders\FallLeft.hlsl): its slow mean, and what stands straight over a place. `wet`: there is something about that has fallen.</summary>
        public static void KeepLeft(bool wet)
        {
            if (!wet || WeatherState.WetKeeps <= 0f || !WeatherState.ShelterEnabled)
                return;
            Keep(Lasting);
            Keep(Straight);
        }

        /// <summary>Whether anything goes by the shadow along this way: the falling drops and the volumes of rain by that of what falls now, others as they say (Keep).</summary>
        public static bool Wanted(int way)
        {
            if (way == Falling && Sky.FallsNear)
                return true;
            long kept = Volatile.Read(ref KeptAt[way]);
            return kept != 0 && Stopwatch.GetTimestamp() - kept < 10 * Stopwatch.Frequency;
        }

        public static bool WantedAtAll
        {
            get
            {
                for (int way = 0; way < Ways; way++)
                {
                    if (Wanted(way))
                        return true;
                }

                return false;
            }
        }

        // (Each counted east, north and up: in the world's own axes a mean over a minute would be off by as much as the camera has gone round the planet.)
        private static readonly Vector3[] Flows = { new Vector3(0f, 0f, -1f), new Vector3(0f, 0f, -1f), new Vector3(0f, 0f, -8f) };
        private static Vector3 _steady;             // the way of it without the gusts
        private static float _fallen;               // for how long it has been falling, seconds; it runs out again, slower, when nothing falls

        /// <summary>For how long it has been falling, seconds, and whether it is.</summary>
        internal static float Fallen => _fallen;
        internal static bool FallsNow { get; private set; }

        internal static float FallenAfter(float had, float seconds, bool falls)
        {
            return falls ? Math.Min(had + seconds, 600f) : Math.Max(had - 0.5f * seconds, 0f);
        }

        /// <summary>The seconds that a mean of a fall takes to go two thirds of the way: a fresh one goes by all there has been of it, so that a shower that comes from another side than the last has its own dry places at once.</summary>
        internal static float SlowBy(float whole, float fallen) => MathHelper.Clamp(fallen, FallSoonest, whole);
        private static long _given, _easedAt;
        private static bool _lastingKnown;

        /// <summary>How what is falling goes through the world, metres a second east, north and up, as it is drawn (Sky.NoteFalls, each frame). `steady`: the same in the wind without its gusts.</summary>
        public static void Give(Vector3 flow, Vector3 steady)
        {
            Flows[Falling] = flow;
            _steady = steady;
            _given = Stopwatch.GetTimestamp();
        }

        private static float Flow(Vector3 east, Vector3 north, Vector3 up, bool falls)
        {
            long now = Stopwatch.GetTimestamp();

            // (The sky not being drawn, nobody has said how the drops go: then it is the fall of the material and the wind, as the weather has them.)
            if (_given == 0 || now - _given > Stopwatch.Frequency)
            {
                Vector3 through = WeatherState.GroundFlow;
                Flows[Falling] = new Vector3(Vector3.Dot(through, east), Vector3.Dot(through, north), Vector3.Dot(through, up));
                through = WeatherState.WindDirection * WeatherState.WindSpeedLand - up * WeatherState.FallSpeedNow;
                _steady = new Vector3(Vector3.Dot(through, east), Vector3.Dot(through, north), Vector3.Dot(through, up));
            }

            float seconds = _easedAt == 0 ? 0f : (float)Math.Min((now - _easedAt) / (double)Stopwatch.Frequency, 1.0);
            _easedAt = now;
            FallsNow = falls;
            _fallen = FallenAfter(_fallen, seconds, falls);
            Flows[Lasting] = Eased(Flows[Lasting], _steady, seconds, falls, ref _lastingKnown, SlowBy(FallSlowly, _fallen));
            return seconds;
        }

        // The slow mean goes on only while something falls: what a fall has wetted stays where that fall could reach.
        internal static Vector3 Eased(Vector3 had, Vector3 now, float seconds, bool falls, ref bool known, float slowly = Slowly)
        {
            if (!known)
            {
                known = falls;
                return now;
            }

            return falls ? had + (now - had) * (1f - (float)Math.Exp(-seconds / slowly)) : had;
        }

        // ---- how long each grid has stood where it is ---------------------------------------------------------------

        // What a fall has left on the ground takes a while to dry where a ship has come down, and stays wet under one that only goes by. So
        // a grid counts for that (Shaders\FallLeft.hlsl) by how long it has stood: all of it after this many seconds, and within a few seconds no more once it is off again.
        private const float StandsAfter = 90f, GoneAfter = 3f;
        private const float StirsAt = 0.2f;             // metres a second: slower than that is standing still
        private const double TurnedBy = 0.99996;        // (and so is turned by less than half a degree: the cosine of it)

        private struct Stood
        {
            public Vector3D Ahead, Over;            // how it lay when it was last seen to turn
            public Vector3 Slowly;
            public float Stands;
            public bool Known;
            public int Seen;
        }

        private static readonly Dictionary<long, Stood> Standing = new Dictionary<long, Stood>();
        private static readonly List<long> Left = new List<long>();
        private static int _standingRound;

        // Once a frame, for the grids of the frame. One met for the first time is taken to have stood there always, if it is not under way.
        internal static void Stand(State state, float seconds, bool falls)
        {
            _standingRound++;
            for (int n = 0; n < state.Count; n++)
            {
                ref Grid grid = ref state.Grids[n];
                bool had = Standing.TryGetValue(grid.Id, out Stood stood);
                MatrixD its = grid.WorldInv;

                // (Two of the grid's own ways in the world.)
                var ahead = new Vector3D(its.M13, its.M23, its.M33);
                var over = new Vector3D(its.M12, its.M22, its.M32);
                bool goes = grid.Velocity.LengthSquared() > StirsAt * StirsAt;
                if (!had)
                    stood = new Stood { Ahead = ahead, Over = over, Slowly = grid.Velocity, Stands = goes ? 0f : 1f };
                if (Vector3D.Dot(stood.Ahead, ahead) < TurnedBy || Vector3D.Dot(stood.Over, over) < TurnedBy)
                {
                    stood.Ahead = ahead;
                    stood.Over = over;
                    goes = true;
                }

                stood.Stands = goes ? Math.Max(stood.Stands - seconds / GoneAfter, 0f) : Math.Min(stood.Stands + seconds / StandsAfter, 1f);
                stood.Slowly = Eased(stood.Slowly, grid.Velocity, seconds, falls, ref stood.Known);
                stood.Seen = _standingRound;
                Standing[grid.Id] = stood;
                grid.Slowly = stood.Slowly;
                grid.Stands = stood.Stands;
            }

            // (One that has been away for some ten seconds is forgotten.)
            if ((_standingRound & 255) != 0 || Standing.Count <= state.Count)
                return;
            Left.Clear();
            foreach (KeyValuePair<long, Stood> one in Standing)
            {
                if (_standingRound - one.Value.Seen > 600)
                    Left.Add(one.Key);
            }

            foreach (long id in Left)
                Standing.Remove(id);
        }

        // ---- the drawing thread -------------------------------------------------------------------------------------

        private const int RowsAt = 1 + Ways, BoxesAt = RowsAt + RainStops.Most * 3, SpeedsAt = BoxesAt + RainStops.Most, MapsAt = SpeedsAt + RainStops.Most, LiesAt = MapsAt + Maps * 3, StandsAt = LiesAt + Maps, Vectors = StandsAt + RainStops.Most;
        private static readonly Vector4[] Numbers = new Vector4[Vectors];
        private static readonly State Mine = new State();
        /// <summary>What was handed to the card for this frame. Drawing thread only, and not to be kept: it is filled anew each frame.</summary>
        internal static State Drawn => Made ?? Mine;
        /// <summary>For the checks outside the game: this one instead.</summary>
        internal static State Made;
        private static Buffer _constants;
        private static Texture3D _blocks, _paths;
        private static ShaderResourceView _pathsView;
        private static readonly uint[][] SentPaths = new uint[RainStops.Most][];
        private static readonly int[] SentPathsAt = new int[RainStops.Most];
        private static bool _pathsFailed;
        private static Texture2D _ground;
        private static ShaderResourceView _blocksView, _groundView;
        private static Blocks _sentBlocks;
        private static readonly Ground[] SentGround = new Ground[Maps];

        /// <summary>How many grids the shadow is of, as last handed over, and whether there is any ground in it.</summary>
        public static int GridsNow { get; private set; }
        public static bool GroundNow { get; private set; }

        /// <summary>Once a frame, before anything is drawn: finds where everything stands for this frame and hands it to the card. Drawing thread. An error in it stops it alone. `device`: none, and the one the surfaces are drawn with is asked for.</summary>
        public static void OnFrame(Device device, Vector3D camera)
        {
            if (Faults.Holds(Faults.Shadow))
                return;

            try
            {
                Faults.Trip(Faults.Shadow);
                device = device ?? ShelterFeed.CurrentDevice();
                if (device == null)
                    return;
                long started = Perf.Now();
                Vector3 east = WeatherState.East, north = WeatherState.North, up = WeatherState.Up;
                bool falls = WeatherState.StormHere > 0.01f || Sky.FallsNear;
                float seconds = Flow(east, north, up, falls);
                lock (AskGate)
                {
                    _said = null;
                    Mine.Clear();
                    Mine.Camera = Mine.CameraThen = camera;
                    Mine.Keeps = WeatherState.WetKeeps;
                    for (int way = 0; way < Ways; way++)
                    {
                        Mine.Goes[way] = east * Flows[way].X + north * Flows[way].Y + up * Flows[way].Z;
                        if (Wanted(way))
                            RainTops.Ask(way, camera, east, north, up, RainTops.LeanOf(Flows[way]));
                    }

                    if (!Faults.RainStops.Stopped)
                        RainStops.Hand(Mine);
                    Stand(Mine, seconds, falls);
                    if (!Faults.RainTops.Stopped)
                        RainTops.Hand(Mine, east, up);
                }

                Send(device, device.ImmediateContext, Mine);
                RainDirections.Observe(Mine);
                if (PerfTrace.TestingFaces)
                    RainFaces.Observe(Mine);
                Perf.Took("draw: what keeps the rain off, to the graphics card", started, 2.0);
            }
            catch (Exception ex)
            {
                Release();
                Plugin.Log("The shadow of what falls stopped: rain goes through roofs and into caves meanwhile. " + Faults.Stop(Faults.Shadow, ex) + " " + ex);
            }
        }

        /// <summary>Hands one state of it to the card. An error with the blocks or with the ground stops that one alone, and the other is still gone by.</summary>
        internal static void Send(Device device, DeviceContext context, State state)
        {
            int grids = 0;
            if (state.Blocks != null && state.Count > 0)
            {
                try
                {
                    SendBlocks(device, context, state.Blocks);
                    grids = state.Count;
                }
                catch (Exception ex)
                {
                    ReleaseBlocks();
                    Plugin.Log("The map of the blocks that keep the rain off could not be given to the graphics card: rain goes through roofs meanwhile. " + Faults.Stop(Faults.RainStops, ex) + " " + ex);
                }
            }

            bool ground = false;
            try
            {
                for (int m = 0; m < Maps; m++)
                {
                    if (state.Grounds[m] == null)
                        continue;
                    SendGround(device, context, m, state.Grounds[m]);
                    ground = true;
                }
            }
            catch (Exception ex)
            {
                ground = false;
                ReleaseGround();
                Plugin.Log("The map of the ground that keeps the rain off could not be given to the graphics card: rain goes into caves meanwhile. " + Faults.Stop(Faults.RainTops, ex) + " " + ex);
            }

            GridsNow = grids;
            GroundNow = ground;
            Lay(Numbers, state, grids, ground);
            if (grids > 0 && !_pathsFailed)
            {
                try
                {
                    Numbers[1 + Lasting].W = SendPaths(device, context, state);
                }
                catch (Exception ex)
                {
                    _pathsFailed = true;
                    ReleasePaths();
                    Plugin.Log("Rain path cache unavailable. Using full traces. " + ex.Message);
                }
            }
            if (PerfTrace.TestingShelter)
            {
                // This reports readiness, not ray hits. The latter depend on
                // the actual pixel and wind direction, measured by the A/B.
                Vector3 flow = state.Goes[Lasting];
                PerfTrace.Put("rain_cache", "grids,ready_mask,wind_x,wind_y,wind_z,strength",
                    grids, Numbers[1 + Lasting].W, flow.X, flow.Y, flow.Z, state.Keeps);
            }

            if (_constants == null)
                _constants = GpuMemory.Made(new Buffer(device, new BufferDescription(Vectors * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "FallShadow.constants");
            context.UpdateSubresource(Numbers, _constants);
        }

        private static unsafe void SendBlocks(Device device, DeviceContext context, Blocks packed)
        {
            if (ReferenceEquals(packed, _sentBlocks) && _blocks != null)
                return;
            Texture3DDescription is_ = _blocks?.Description ?? default;
            if (_blocks == null || is_.Width != packed.X || is_.Height != packed.Y || is_.Depth != packed.Z)
            {
                ReleaseBlocks();
                _blocks = GpuMemory.Made(new Texture3D(device, new Texture3DDescription
                {
                    Width = packed.X, Height = packed.Y, Depth = packed.Z, MipLevels = 1, Format = Format.R32G32B32A32_UInt,
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                }), "FallShadow.blocks");
                _blocksView = new ShaderResourceView(device, _blocks);
            }

            fixed (ulong* cells = packed.Cells)
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)cells, packed.X * 16, packed.X * packed.Y * 16), _blocks, 0);
            _sentBlocks = packed;
        }

        private static void SendGround(Device device, DeviceContext context, int m, Ground made)
        {
            if (_ground == null)
            {
                _ground = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = RainTops.Side, Height = RainTops.Side, ArraySize = Maps, MipLevels = 1, Format = Format.R32_Float, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                }), "FallShadow.ground");
                _groundView = new ShaderResourceView(device, _ground);
                Array.Clear(SentGround, 0, SentGround.Length);
            }

            if (ReferenceEquals(made, SentGround[m]))
                return;
            context.UpdateSubresource(made.High, _ground, m, RainTops.Side * 4);
            SentGround[m] = made;
        }

        // The numbers for the shader, in the order of its constants.
        private static void Lay(Vector4[] into, State state, int grids, bool ground)
        {
            Array.Clear(into, 0, into.Length);
            double furthest = 0.0;
            for (int way = 0; way < Ways; way++)
                into[1 + way] = new Vector4(state.Goes[way], 0f);
            for (int n = 0; n < grids; n++)
            {
                ref Grid grid = ref state.Grids[n];
                LayGrid(MatrixD.CreateTranslation(state.CameraThen) * grid.WorldInv, grid, out into[RowsAt + n * 3], out into[RowsAt + n * 3 + 1], out into[RowsAt + n * 3 + 2]);
                into[BoxesAt + n] = new Vector4(grid.Dims.X, grid.Dims.Y, grid.Dims.Z, grid.AtX);
                into[SpeedsAt + n] = new Vector4(grid.Velocity, (float)(1.0 / grid.Size));
                into[StandsAt + n] = new Vector4(grid.Slowly, grid.Stands);
                var here = new Vector3(into[RowsAt + n * 3].W, into[RowsAt + n * 3 + 1].W, into[RowsAt + n * 3 + 2].W);
                Vector3 far = Vector3.Max(Vector3.Abs(here), Vector3.Abs(new Vector3(grid.Dims.X, grid.Dims.Y, grid.Dims.Z) - here));
                furthest = Math.Max(furthest, far.Length() * grid.Size);
            }

            for (int m = 0; m < Maps && ground; m++)
            {
                Ground made = state.Grounds[m];
                if (made == null)
                    continue;
                LayGround(MatrixD.CreateTranslation(state.Camera), made, out into[MapsAt + m * 3], out into[MapsAt + m * 3 + 1], out into[MapsAt + m * 3 + 2]);
                into[LiesAt + m] = new Vector4(1f, made.Place, 0f, 0f);
            }

            into[0] = new Vector4(grids, grids > 0 || ground ? 1f : 0f, (float)furthest, MathHelper.Clamp(state.Keeps, 0f, 1f));
        }

        // The rows that turn a place, counted in some frame of its own, into one of a grid's cells.
        // (A cell with index i has its middle at i times the cell's size in the grid's own measure, and so goes from half before to half past.)
        private static void LayGrid(in MatrixD toGrid, in Grid grid, out Vector4 x, out Vector4 y, out Vector4 z)
        {
            double size = grid.Size;
            x = new Vector4((float)(toGrid.M11 / size), (float)(toGrid.M21 / size), (float)(toGrid.M31 / size), (float)(toGrid.M41 / size + 0.5 - grid.Min.X));
            y = new Vector4((float)(toGrid.M12 / size), (float)(toGrid.M22 / size), (float)(toGrid.M32 / size), (float)(toGrid.M42 / size + 0.5 - grid.Min.Y));
            z = new Vector4((float)(toGrid.M13 / size), (float)(toGrid.M23 / size), (float)(toGrid.M33 / size), (float)(toGrid.M43 / size + 0.5 - grid.Min.Z));
        }

        // And into the place of a map of the ground that its line comes down, with how high it is over what the map's heights are counted from.
        private static void LayGround(in MatrixD toWorld, Ground made, out Vector4 x, out Vector4 y, out Vector4 z)
        {
            Vector3D up = made.Up, along = ((Vector3D)made.East + up * made.Lean.X) / made.Place, across = ((Vector3D)made.North + up * made.Lean.Y) / made.Place;
            Vector3D from = toWorld.Translation - made.At;
            x = Turned(along, toWorld, Vector3D.Dot(along, from) - made.FirstX);
            y = Turned(across, toWorld, Vector3D.Dot(across, from) - made.FirstY);
            z = Turned(up, toWorld, Vector3D.Dot(up, from));
        }

        private static Vector4 Turned(Vector3D way, in MatrixD frame, double at)
        {
            return new Vector4((float)(way.X * frame.M11 + way.Y * frame.M12 + way.Z * frame.M13), (float)(way.X * frame.M21 + way.Y * frame.M22 + way.Z * frame.M23), (float)(way.X * frame.M31 + way.Y * frame.M32 + way.Z * frame.M33), (float)at);
        }

        /// <summary>For tools\shelter-check.ps1: where each thing begins in the constants, in numbers, by the name the shader has for it.</summary>
        internal static readonly KeyValuePair<string, int>[] Places =
        {
            At("fallHead", 0), At("fallGoes", 1), At("fallRow", RowsAt), At("fallBox", BoxesAt), At("fallSpeed", SpeedsAt), At("fallMap", MapsAt), At("fallLies", LiesAt), At("fallStands", StandsAt),
        };

        private static KeyValuePair<string, int> At(string name, int vectors)
        {
            return new KeyValuePair<string, int>(name, vectors * 4);
        }

        /// <summary>Whether the grids lie as they did when `had` was noted (NoteWhere), within a tenth of a cell a hundred metres off. Of what was handed over last.</summary>
        internal static bool Unmoved(Vector4[] had)
        {
            for (int n = 0; n < had.Length; n++)
            {
                Vector4 off = Numbers[RowsAt + n] - had[n];
                if (Math.Abs(off.W) > 0.1f || Math.Abs(off.X) + Math.Abs(off.Y) + Math.Abs(off.Z) > 0.001f)
                    return false;
            }

            return true;
        }

        internal static void NoteWhere(Vector4[] into)
        {
            Array.Copy(Numbers, RowsAt, into, 0, into.Length);
        }

        /// <summary>Puts it in its slots for a stage of the drawing. Any context, any thread. Where there is nothing the slots are emptied, and the shader finds that everything reaches everywhere.</summary>
        public static void Bind(CommonShaderStage stage)
        {
            stage.SetConstantBuffer(ConstantSlot, _constants);
            stage.SetShaderResource(BlocksSlot, _blocksView);
            stage.SetShaderResource(GroundSlot, _groundView);
            stage.SetShaderResource(PathsSlot, _pathsView);
        }

        public static void Unbind(CommonShaderStage stage)
        {
            stage.SetConstantBuffer(ConstantSlot, null);
            stage.SetShaderResource(BlocksSlot, null);
            stage.SetShaderResource(GroundSlot, null);
            stage.SetShaderResource(PathsSlot, null);
        }

        // Never read a previous occupant's bounds, including while a door change is
        // being processed. The validity mask and block picture go up in the same frame.
        private static unsafe int SendPaths(Device device, DeviceContext context, State state)
        {
            int mask = 0;
            for (int n = 0; n < state.Count; n++)
            {
                ref Grid g = ref state.Grids[n];
                if (g.Paths == null)
                {
                    SentPaths[n] = null;
                    continue;
                }

                if (_paths == null)
                {
                    var desc = _blocks.Description;
                    desc.Format = Format.R32_UInt;
                    _paths = GpuMemory.Made(new Texture3D(device, desc), "FallShadow.paths");
                    _pathsView = new ShaderResourceView(device, _paths);
                }
                // A change on a neighbouring grid only affects this upload if the
                // packing moved it. A reordered entry also changes the array identity.
                if (!ReferenceEquals(SentPaths[n], g.Paths) || SentPathsAt[n] != g.AtX)
                {
                    int pitch = g.Dims.X * sizeof(uint);
                    var region = new ResourceRegion(g.AtX, 0, 0, g.AtX + g.Dims.X, g.Dims.Y, g.Dims.Z);
                    fixed (uint* cells = g.Paths)
                        context.UpdateSubresource(new SharpDX.DataBox((IntPtr)cells, pitch, pitch * g.Dims.Y), _paths, 0, region);
                    SentPaths[n] = g.Paths;
                    SentPathsAt[n] = g.AtX;
                }
                mask |= 1 << n;
            }
            for (int n = state.Count; n < SentPaths.Length; n++)
                SentPaths[n] = null;
            return mask;
        }

        private static void ReleasePaths()
        {
            Array.Clear(SentPaths, 0, SentPaths.Length);
            ShaderResourceView view = _pathsView;
            Texture3D texture = _paths;
            _pathsView = null;
            _paths = null;
            try { view?.Dispose(); } catch { }
            try { texture?.Dispose(); } catch { }
        }

        private static void ReleaseBlocks()
        {
            ReleasePaths();
            _sentBlocks = null;
            ShaderResourceView view = _blocksView;
            Texture3D texture = _blocks;
            _blocksView = null;
            _blocks = null;
            try { view?.Dispose(); } catch { }
            try { texture?.Dispose(); } catch { }
        }

        private static void ReleaseGround()
        {
            Array.Clear(SentGround, 0, SentGround.Length);
            ShaderResourceView view = _groundView;
            Texture2D texture = _ground;
            _groundView = null;
            _ground = null;
            try { view?.Dispose(); } catch { }
            try { texture?.Dispose(); } catch { }
        }

        /// <summary>Everything of it on the card, with the rest of the plugin's pictures. (Made again with the next frame that wants it.)</summary>
        public static void Release()
        {
            RainFaces.Release();
            RainDirections.Release();
            _pathsFailed = false;
            GridsNow = 0;
            GroundNow = false;
            ReleaseBlocks();
            ReleaseGround();
            Buffer constants = _constants;
            _constants = null;
            try { constants?.Dispose(); } catch { }
            lock (AskGate)
            {
                _said = null;
                Mine.Clear();
            }
        }
    }
}
