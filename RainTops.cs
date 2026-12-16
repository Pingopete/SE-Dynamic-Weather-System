using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Game.Voxels;
using VRage.Voxels;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// What the ground keeps the falling drops off: for each of 128 by 128 places a metre apart round the camera, how high
    /// over the camera the highest solid ground stands over it. A drop lower than that is in a cave, a tunnel, under an
    /// overhang or in the lee of a cliff, and is not there. Read from the voxels as they are now, with all that has been dug
    /// and built in them: rain falls into an open pit, and not into the tunnel that leads off it.
    ///
    /// A place here is a line that rain comes down, not a spot on the ground. Rain leans with the wind, so over each place
    /// the ground is looked through along the rain's own way, and a cave mouth has its rain blown in on one side. A line is
    /// counted by where it crosses the height of the camera: a drop that is `e` metres east of the camera, `n` north and `u`
    /// up (Sky.NoteFalls: fallsSide, fallsNorth, fallsUp) is on the line that crosses at (e, n) + lean * u, where `lean` is how far
    /// rain goes sideways for each metre it falls. In a shader:
    ///
    ///     float2 line = drop.en + lean * drop.u;
    ///     int2 at = (int2)floor((line - where.xy) / where.z);            // where.xy is the corner of the first place, not its middle
    ///     bool dry = where.w > 0.5 &amp;&amp; all(at >= 0) &amp;&amp; all(at &lt; 128) &amp;&amp; drop.u &lt; Tops.Load(int3(at, 0));
    ///
    /// The places stand still in the world while the camera goes about among them, so the edge of a dry patch does not crawl.
    ///
    /// Three threads: the game's own says which bodies of ground are in reach and hears from them when they are dug; a worker
    /// reads them, a few thousandths of a second at a time, and hands over a whole map or none; the drawing thread sends the newest
    /// one to the card and says where it lies for this frame. Nothing is read unless something is falling within reach.
    /// </summary>
    internal static class RainTops
    {
        public const int Side = 128;                // places each way
        public const float Place = 1f;              // metres from one to the next
        public const float None = -10000f;          // nothing solid over the place

        // A finished map. Never changed once it is handed over.
        private sealed class Made
        {
            public float[] High;                    // metres over `At`, None where nothing stands; the place furthest west and south first, east goes fastest
            public Vector3D At;                     // what the places are counted from: somewhere the camera was not long ago
            public Vector3 East, North, Up;
            public Vector2 Lean;
            public int FirstX, FirstY;              // the corner of the first place, whole metres east and north of At, where the lines cross At's own height
            public long Ticks;
        }

        // What the drawing thread last said of the rain and the camera.
        private struct Asked
        {
            public Vector3D Camera;
            public Vector3 East, North, Up;
            public Vector2 Lean;
            public long Ticks;
        }

        private static readonly object Gate = new object();
        private static Asked _asked;
        private static Made _made;

        // ---- the drawing thread ---------------------------------------------------------------------------------

        private static Texture2D _tops;
        private static ShaderResourceView _view;
        private static Vector4 _where;
        private static Made _sent;
        private static double _sentOver;
        private static readonly float[] Over = new float[Side * Side];

        /// <summary>How high over the camera the highest solid ground stands over each place (Texture2D&lt;float&gt;, metres, None where there is none). Null until the sky's pictures are made.</summary>
        public static ShaderResourceView View => _view;

        /// <summary>x, y = how far east and north of the camera the corner of the first place is (for lines counted by where they cross the camera's height), z = metres to a place, w = 1 when there is something to read.</summary>
        public static Vector4 Where => _where;

        /// <summary>How far east and north a drop goes for each metre it falls, as the map that is sent was made with: a drop is to be put on its line by this, and not by the lean of the moment, or the
        /// edge of a dry place would be where neither says (up to the change of lean that has the map made again, times the height).</summary>
        public static Vector2 Lean => _lean;

        private static Vector2 _lean;

        /// <summary>The most a drop is taken to lean for this map, across for one down: past it the edge of a dry place is drawn at this slant. (Snow leans four across in a fresh wind of six metres a second.)</summary>
        public const float LeanMost = 6f;

        /// <summary>How far east and north a drop goes for each metre it falls, from how fast the drops go (east, north, up, metres a second: RainDrops.Flow), held to LeanMost.</summary>
        public static Vector2 LeanOf(Vector3 flow)
        {
            var lean = new Vector2(flow.X, flow.Y) / Math.Max(-flow.Z, 0.05f);
            float most = lean.Length();
            return most > LeanMost ? lean * (LeanMost / most) : lean;
        }


        /// <summary>With the other pictures of the sky (Sky.cs).</summary>
        public static void Make(Device device)
        {
            Release();
            _tops = new Texture2D(device, new Texture2DDescription
            {
                Width = Side,
                Height = Side,
                ArraySize = 1,
                MipLevels = 1,
                Format = Format.R32_Float,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            });
            _view = new ShaderResourceView(device, _tops);
        }

        public static void Release()
        {
            _where = Vector4.Zero;
            _sent = null;
            ShaderResourceView view = _view;
            Texture2D tops = _tops;
            _view = null;
            _tops = null;
            try { view?.Dispose(); } catch { }
            try { tops?.Dispose(); } catch { }
        }

        /// <summary>
        /// Once a frame, when it is known how the rain leans and before any drop is asked about: says where the newest map lies for this
        /// frame, and sends it to the card if it is another one or the camera has gone up or down. `lean`: how far a drop goes east and north for each metre it falls, as it is drawn.
        /// </summary>
        public static void HandOver(DeviceContext context, Vector3D camera, Vector3 east, Vector3 north, Vector3 up, Vector2 lean)
        {
            lock (Gate)
                _asked = new Asked { Camera = camera, East = east, North = north, Up = up, Lean = lean, Ticks = Stopwatch.GetTimestamp() };

            _where = Vector4.Zero;
            Made made = Volatile.Read(ref _made);
            if (made == null || _tops == null || context == null)
                return;

            // (Another planet, or carried half round this one: what is east there is not east here. The next map is made with the new one.)
            if (Vector3.Dot(made.East, east) < 0.9999f || Vector3.Dot(made.Up, up) < 0.9999f)
                return;

            Vector3D gone = camera - made.At;
            double e = Vector3D.Dot(gone, (Vector3D)made.East), n = Vector3D.Dot(gone, (Vector3D)made.North), u = Vector3D.Dot(gone, (Vector3D)made.Up);
            if (Math.Abs(e) + Math.Abs(n) + Math.Abs(u) > 1000.0)
                return;

            if (!ReferenceEquals(made, _sent) || Math.Abs(u - _sentOver) > 0.002)
            {
                float down = (float)u;
                for (int k = 0; k < Over.Length; k++)
                {
                    float high = made.High[k];
                    Over[k] = high <= None ? None : high - down;
                }

                context.UpdateSubresource(Over, _tops, 0, Side * 4);
                _sent = made;
                _sentOver = u;
            }

            _where = new Vector4((float)(made.FirstX - (e + made.Lean.X * u)), (float)(made.FirstY - (n + made.Lean.Y * u)), Place, 1f);
            _lean = made.Lean;

        }

        // ---- the game's thread ----------------------------------------------------------------------------------

        // A planet, a boulder or an asteroid of the game's.
        private sealed class VoxelGround : RainGround
        {
            public readonly MyVoxelBase Voxel;
            public readonly VRage.Game.Voxels.IMyStorage Storage;
            private readonly MatrixD _placed;
            private MyStorageData _data;
            private bool _hooked;

            public VoxelGround(MyVoxelBase voxel, VRage.Game.Voxels.IMyStorage storage)
            {
                Voxel = voxel;
                Storage = storage;
                _placed = voxel.PositionComp.WorldMatrixInvScaled;

                // (As the game itself goes from a place to a voxel: MyVoxelBase.CountPointsInside.)
                MatrixD into = _placed;
                into.Translation += (Vector3D)(voxel.Size / 2) + (Vector3D)voxel.StorageMin;
                Into = into;
                Low = voxel.StorageMin;
                Top = voxel.StorageMin + voxel.Size;
            }

            public bool Is(MyVoxelBase voxel, VRage.Game.Voxels.IMyStorage storage)
            {
                return ReferenceEquals(voxel, Voxel) && ReferenceEquals(storage, Storage) && voxel.PositionComp.WorldMatrixInvScaled == _placed;
            }

            public void Hook()
            {
                if (_hooked)
                    return;
                Voxel.RangeChanged += Dug;
                _hooked = true;
            }

            public void Unhook()
            {
                if (!_hooked)
                    return;
                _hooked = false;
                try { Voxel.RangeChanged -= Dug; } catch { }
            }

            // (On whichever thread did the digging: nothing here but noting it down.)
            private void Dug(MyVoxelBase voxel, Vector3I min, Vector3I max, MyStorageDataTypeFlags what)
            {
                if ((what & MyStorageDataTypeFlags.Content) == 0)
                    return;
                Changed.Enqueue(new BoundingBoxI(min, max));
                _dug = true;
            }

            public override bool Read(int lod, Vector3I first, byte[] into)
            {
                return ReadStored(Storage, ref _data, lod, first, into);
            }
        }

        // Worker. The game reads its storages on threads of its own in just this way (the ore detector's MyDepositQuery): a pin holds off the closing of
        // it, and is not valid once the closing has begun; the reading itself takes the storage's locks, shared with whoever else is reading.
        // (Apart from the ground it is for, so that ShelterCheck.cs can try it on a storage of its own, outside the game.)
        internal static bool ReadStored(VRage.Game.Voxels.IMyStorage storage, ref MyStorageData data, int lod, Vector3I first, byte[] into)
        {
            if (data == null)
            {
                data = new MyStorageData(MyStorageDataTypeFlags.Content);
                data.Resize(new Vector3I(RainGround.Piece.Wide));
            }

            using (StoragePin pin = storage.Pin())
            {
                if (!pin.Valid || storage.Closed)
                    return false;
                storage.ReadRange(data, MyStorageDataTypeFlags.Content, lod, first, first + (RainGround.Piece.Wide - 1));
            }

            System.Buffer.BlockCopy(data[MyStorageDataTypeEnum.Content], 0, into, 0, RainGround.Piece.Count);
            return true;
        }

        private static readonly List<MyVoxelBase> Near = new List<MyVoxelBase>();
        private static RainTopsMaker Maker = new RainTopsMaker();
        private static VoxelGround[] _grounds = new VoxelGround[0];
        private static object _session;
        private static Task _work;
        private static volatile bool _dug, _finished = true;
        private static int _tick, _idle;
        private static Made _last;                  // what the last whole map was made for
        private static Asked _lastFor;
        private static bool _lookedElse;            // the bodies in reach are others than it was made with
        private static Vector3D _at;
        private static Vector3 _east, _north, _up;
        private static long _began;

        private const float Moved = 2f, Leant = 0.015f;         // how far the camera may go, and the rain's lean change, before the map is made again (the edge of a dry place is then off the drops' own slant by at most this times its height over them)

        private const double Again = 2.0, AtMost = 0.15;        // seconds: made again at least so often, and at most
        private const double OneGo = 0.005;                     // seconds of reading to a go
        private const int MostGrounds = 64;

        /// <summary>For the menu and the log.</summary>
        public static string Status = "Ground over the rain: not looked at yet.";

        // How long the last go at the last whole map took, milliseconds.
        private static double _tookMs;

        /// <summary>Each game update.</summary>
        public static void Update()
        {
            try
            {
                object session = MySession.Static;
                if (!ReferenceEquals(session, _session))
                {
                    if (_session != null)
                        Faults.Clear(Faults.RainTops);       // (the world it stopped in has been left)
                    Reset();
                    _session = session;
                }

                // Only while drops are drawn, or are about to be: that is worked out by the drawing thread, from the rain anywhere within reach of the camera.
                if (session == null || !Sky.FallsNear)
                {
                    if (_grounds.Length > 0 && ++_idle > 600)
                    {
                        Let();
                        Status = "Ground over the rain: not read, nothing is falling near by.";
                    }

                    return;
                }

                _idle = 0;
                if (Faults.Holds(Faults.RainTops))
                {
                    Status = "Ground over the rain: " + Faults.Says(Faults.RainTops);
                    return;
                }

                Asked asked;
                lock (Gate)
                    asked = _asked;
                long now = Stopwatch.GetTimestamp();
                if (asked.Ticks == 0 || now - asked.Ticks > Stopwatch.Frequency)
                    return;     // (nothing is being drawn that would read it)

                if (_work != null && !_work.IsCompleted)
                    return;
                if (_tick++ % 30 == 0)
                    Look(asked);

                if (Due(asked, now))
                    Begin(asked, now);
            }
            catch (Exception ex)
            {
                Stop(ex);
            }
        }

        private static bool Due(in Asked asked, long now)
        {
            if (!_finished)
                return true;        // (it goes on with what it had no time for)
            double since = (now - _began) / (double)Stopwatch.Frequency;
            if (_last == null)
                return true;
            if (since < AtMost)
                return false;
            return _dug || _lookedElse || since > Again
                || Vector3D.DistanceSquared(asked.Camera, _lastFor.Camera) > Moved * Moved
                || (asked.Lean - _lastFor.Lean).LengthSquared() > Leant * Leant
                || Vector3.Dot(asked.East, _last.East) < 0.99999f || Vector3.Dot(asked.Up, _last.Up) < 0.99999f;
        }

        // Which bodies of ground are within reach: the planet, and whatever stands on it. Their own events say when they are dug.
        private static void Look(in Asked asked)
        {
            float reach = Side * 0.5f + 16f + RainTopsMaker.High * Math.Max(Math.Abs(asked.Lean.X), Math.Abs(asked.Lean.Y));
            var box = new BoundingBoxD(asked.Camera - (Vector3D)new Vector3(reach), asked.Camera + (Vector3D)new Vector3(reach));
            Near.Clear();
            MyGamePruningStructure.GetAllVoxelMapsInBox(ref box, Near);

            // (More boulders than are worth the reading: the nearest.)
            if (Near.Count > MostGrounds)
            {
                Vector3D camera = asked.Camera;
                Near.Sort((one, two) => one.PositionComp.WorldAABB.DistanceSquared(camera).CompareTo(two.PositionComp.WorldAABB.DistanceSquared(camera)));
                Near.RemoveRange(MostGrounds, Near.Count - MostGrounds);
            }

            var found = new List<VoxelGround>();
            bool same = true;
            foreach (MyVoxelBase voxel in Near)
            {
                // (A planet's own pieces for the physics are in the list beside it: its storage is read once.)
                if (voxel == null || voxel.Closed || voxel.MarkedForClose || !ReferenceEquals(voxel.RootVoxel, voxel))
                    continue;
                VRage.Game.Voxels.IMyStorage storage = voxel.Storage;
                if (storage == null || storage.Closed)
                    continue;

                VoxelGround known = null;
                foreach (VoxelGround ground in _grounds)
                {
                    if (ground.Is(voxel, storage) && !ground.Gone)
                    {
                        known = ground;
                        break;
                    }
                }

                if (known == null)
                {
                    known = new VoxelGround(voxel, storage);
                    known.Hook();
                    same = false;
                }

                found.Add(known);
            }

            Near.Clear();
            if (same && found.Count == _grounds.Length)
                return;

            foreach (VoxelGround ground in _grounds)
            {
                if (!found.Contains(ground))
                    ground.Unhook();
            }

            _grounds = found.ToArray();
            _lookedElse = true;
        }

        private static void Begin(in Asked asked, long now)
        {
            // What the places are counted from stays where it is while the camera goes about near it.
            if (_at == Vector3D.Zero || Vector3D.DistanceSquared(asked.Camera, _at) > 64.0 * 64.0
                || Vector3.Dot(asked.East, _east) < 0.99999f || Vector3.Dot(asked.Up, _up) < 0.99999f)
            {
                _at = asked.Camera;
                _east = asked.East;
                _north = asked.North;
                _up = asked.Up;
            }

            Vector3D gone = asked.Camera - _at;
            double e = Vector3D.Dot(gone, (Vector3D)_east), n = Vector3D.Dot(gone, (Vector3D)_north), u = Vector3D.Dot(gone, (Vector3D)_up);
            var made = new Made
            {
                At = _at, East = _east, North = _north, Up = _up, Lean = asked.Lean,
                FirstX = (int)Math.Floor(e + asked.Lean.X * u) - Side / 2, FirstY = (int)Math.Floor(n + asked.Lean.Y * u) - Side / 2,
                Ticks = now,
            };
            if (_finished)
                _began = now;
            _dug = false;
            _lookedElse = false;
            _finished = false;
            VoxelGround[] grounds = _grounds;
            Asked wanted = asked;
            _work = Task.Run(() => Work(made, grounds, wanted, (float)u));
        }

        // ---- the worker -----------------------------------------------------------------------------------------

        private static void Work(Made made, VoxelGround[] grounds, Asked asked, float over)
        {
            long began = Stopwatch.GetTimestamp();
            try
            {
                Faults.Trip(Faults.RainTops);
                var high = new float[Side * Side];
                if (!Maker.Make(grounds, made.At, made.East, made.North, made.Up, made.Lean, made.FirstX, made.FirstY, over, OneGo, high))
                    return;         // (not all of it read yet: the next go has what this one read)

                made.High = high;
                _last = made;
                _lastFor = asked;
                _tookMs = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                Status = "Ground over the rain: read from " + grounds.Length + (grounds.Length == 1 ? " body" : " bodies") + " of ground, " + Maker.Pieces.ToString(CultureInfo.InvariantCulture)
                    + " pieces, the last look " + _tookMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms.";
                Volatile.Write(ref _made, made);
                _finished = true;
            }
            catch (Exception ex)
            {
                _finished = true;
                Stop(ex);
            }
        }

        private static void Stop(Exception ex)
        {
            Volatile.Write(ref _made, null);
            string then = Faults.Stop(Faults.RainTops, ex);
            Status = "Ground over the rain: " + Faults.Says(Faults.RainTops);
            Plugin.Log("Reading the ground over the rain stopped. " + then + " " + ex);
        }

        // Lets go of the ground that was being read, and of what is known of it. (Waits for the worker: a few thousandths of a second at most.)
        private static void Let()
        {
            try { _work?.Wait(2000); } catch { }
            _work = null;
            foreach (VoxelGround ground in _grounds)
                ground.Unhook();
            _grounds = new VoxelGround[0];
            Maker = new RainTopsMaker();        // (the old one still has hold of the last ground it went through, a whole planet)
            Volatile.Write(ref _made, null);
            _last = null;
            _finished = true;
            _dug = _lookedElse = false;
            _tick = _idle = 0;
            _at = Vector3D.Zero;
        }

        /// <summary>Another world, or the plugin unloaded or loaded anew: the events are let go of and the worker has ended when this returns. Game thread.</summary>
        public static void Reset()
        {
            Let();
            _session = null;
            lock (Gate)
                _asked = default;
        }
    }

    /// <summary>
    /// A body of solid ground that can be asked what is solid in it: one of the game's (RainTops), or the made-up one of
    /// tools\shelter-check.ps1.
    /// </summary>
    internal abstract class RainGround
    {
        /// <summary>What is known of sixteen samples each way.</summary>
        internal sealed class Piece
        {
            public const int Wide = 16, Count = Wide * Wide * Wide;
            public const byte Nothing = 0, All = 1, Some = 2;

            public byte Kind;
            public byte[] Full;         // how full it is at each sample, 127 and over solid; x goes fastest, then y (null where that is nothing or everything throughout)
            public long Read, Used;
        }

        /// <summary>From a place in the world to its own measure: a metre to one, with the samples at the whole numbers.</summary>
        public MatrixD Into;

        /// <summary>Its first sample, and the one past its last.</summary>
        public Vector3I Low, Top;

        /// <summary>Filled from any thread: what has been changed since it was read.</summary>
        internal readonly ConcurrentQueue<BoundingBoxI> Changed = new ConcurrentQueue<BoundingBoxI>();

        // (The maker's own, on its thread.)
        internal readonly Dictionary<long, Piece> Known = new Dictionary<long, Piece>();
        internal volatile bool Gone;

        /// <summary>How full it is at 16 x 16 x 16 samples from `first` on, 2^lod metres apart (so `first` is counted in those), x fastest. False if it can no longer be read.</summary>
        public abstract bool Read(int lod, Vector3I first, byte[] into);
    }

    /// <summary>
    /// Works out RainTops' map: goes down the line of each place, from high over the camera, until it meets something solid. What is read of
    /// the ground is kept in pieces of sixteen metres each way, and a piece with nothing in it is gone through in one step, so that most of
    /// the work is at the surface itself. One thread at a time.
    /// </summary>
    internal sealed class RainTopsMaker
    {
        public const float High = 64f, Deep = 56f;      // metres over and under the camera looked through finely: a little further than drops are drawn
        private const float Far = 576f;                 // and how far up for a cliff or the roof of a great cave, roughly
        private const int FarLod = 3, FarEvery = 4;     // there by samples eight metres apart, for every fourth place
        private const float Sunk = 0.5f;                // metres taken off each top: within a place of a metre the ground goes up and down, and a drop just over it is not to be lost
        private const double Old = 15.0;                // seconds after which a piece still in use is read again, though nothing was said to have changed
        private const int KeptMost = 4000;

        private RainGround _ground;
        private int _lod;
        private RainGround.Piece[] _window = new RainGround.Piece[0];
        private Vector3I _first, _across;               // which pieces the window holds
        private readonly byte[] _read = new byte[RainGround.Piece.Count];
        private static readonly RainGround.Piece Empty = new RainGround.Piece { Kind = RainGround.Piece.Nothing };
        private long _now, _reading, _readingMost;      // (ticks: what this go has spent on reading, and may)
        private int _again;
        private bool _short;                            // ran out of time

        // The line being gone down: where it is at height 0 and how it goes for each metre of height, in samples from the window's first.
        private float _x, _y, _z, _dx, _dy, _dz;

        /// <summary>How many pieces of ground have been read in all.</summary>
        public int Pieces;

        private float[] _far = new float[(RainTops.Side / FarEvery) * (RainTops.Side / FarEvery)];

        /// <summary>
        /// The map for these bodies of ground, or false if that took more reading than there was time for (seconds of it): asked again, it goes on from what
        /// was read. `at`: what heights and places are counted from; `over`: how high the camera is over that; `firstX`, `firstY`: the corner of the first place.
        /// </summary>
        public bool Make(IReadOnlyList<RainGround> grounds, Vector3D at, Vector3 east, Vector3 north, Vector3 up, Vector2 lean, int firstX, int firstY, float over, double time, float[] into)
        {
            const int side = RainTops.Side, farSide = side / FarEvery;
            _now = Stopwatch.GetTimestamp();
            _reading = 0;
            _readingMost = (long)(time * Stopwatch.Frequency);
            _again = 8;
            _short = false;
            for (int k = 0; k < into.Length; k++)
                into[k] = RainTops.None;

            foreach (RainGround ground in grounds)
            {
                Forget(ground);
                if (ground.Gone)
                    continue;

                // Far up first, and roughly: what is found there is higher than anything that could be found after.
                if ((ground.Top - ground.Low).AbsMax() > 1024)
                {
                    for (int k = 0; k < _far.Length; k++)
                        _far[k] = RainTops.None;
                    if (!Down(ground, FarLod, FarEvery, farSide, at, east, north, up, lean, firstX, firstY, over + Far, over + High, _far))
                        return false;
                    for (int y = 0; y < side; y++)
                        for (int x = 0; x < side; x++)
                            into[y * side + x] = Math.Max(into[y * side + x], _far[y / FarEvery * farSide + x / FarEvery]);
                }

                if (!Down(ground, 0, 1, side, at, east, north, up, lean, firstX, firstY, over + High, over - Deep, into))
                    return false;
                if (ground.Known.Count > KeptMost)
                    Thin(ground);
            }

            for (int k = 0; k < into.Length; k++)
            {
                if (into[k] > RainTops.None)
                    into[k] -= Sunk;
            }

            return true;
        }

        // What has been dug since it was read is not known any more.
        private static void Forget(RainGround ground)
        {
            while (ground.Changed.TryDequeue(out BoundingBoxI box))
            {
                foreach (int lod in new[] { 0, FarLod })
                {
                    // (A sample to each side more: what is dug may show at the sample beside it.)
                    Vector3I min = ((box.Min - 1) >> lod) >> 4, max = ((box.Max + 1) >> lod) >> 4;
                    Vector3I across = max - min + 1;
                    if ((long)across.X * across.Y * across.Z > 4096)
                    {
                        ground.Known.Clear();
                        break;
                    }

                    for (int z = min.Z; z <= max.Z; z++)
                        for (int y = min.Y; y <= max.Y; y++)
                            for (int x = min.X; x <= max.X; x++)
                                ground.Known.Remove(Key(lod, x, y, z));
                }
            }
        }

        // The pieces not used for longest are let go.
        private void Thin(RainGround ground)
        {
            long old = _now - 10 * Stopwatch.Frequency;
            var gone = new List<long>();
            foreach (KeyValuePair<long, RainGround.Piece> one in ground.Known)
            {
                if (one.Value.Used < old)
                    gone.Add(one.Key);
            }

            foreach (long key in gone)
                ground.Known.Remove(key);
        }

        private static long Key(int lod, int x, int y, int z)
        {
            return ((long)lod << 60) | ((long)(x & 0xFFFFF) << 40) | ((long)(y & 0xFFFFF) << 20) | (uint)(z & 0xFFFFF);
        }

        // One body, gone down along every `every`th line from `high` to `low` (metres over `at`), for tops higher than those in `tops` already.
        private bool Down(RainGround ground, int lod, int every, int side, Vector3D at, Vector3 east, Vector3 north, Vector3 up, Vector2 lean, int firstX, int firstY, float high, float low, float[] tops)
        {
            // Which lines can touch it at all, and how high up: from the corners of its box. (Most bodies are boulders, a few metres of the map.)
            MatrixD outOf = MatrixD.Invert(ground.Into);
            double x0 = double.MaxValue, x1 = double.MinValue, y0 = x0, y1 = x1, h0 = x0, h1 = x1;
            for (int c = 0; c < 8; c++)
            {
                var corner = new Vector3D((c & 1) == 0 ? ground.Low.X : ground.Top.X, (c & 2) == 0 ? ground.Low.Y : ground.Top.Y, (c & 4) == 0 ? ground.Low.Z : ground.Top.Z);
                Vector3D from = Vector3D.Transform(corner, outOf) - at;
                double h = Vector3D.Dot(from, (Vector3D)up);
                double x = Vector3D.Dot(from, (Vector3D)east) + lean.X * h, y = Vector3D.Dot(from, (Vector3D)north) + lean.Y * h;
                x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                h0 = Math.Min(h0, h); h1 = Math.Max(h1, h);
            }

            high = (float)Math.Min(high, h1 + 1.0);
            low = (float)Math.Max(low, h0 - 1.0);
            int i0 = Within((x0 - firstX) / every - 1.0, side), i1 = Within((x1 - firstX) / every + 1.0, side);
            int j0 = Within((y0 - firstY) / every - 1.0, side), j1 = Within((y1 - firstY) / every + 1.0, side);
            if (high <= low || i0 > i1 || j0 > j1 || x1 < firstX || y1 < firstY || x0 > firstX + side * every || y0 > firstY + side * every)
                return true;

            // The same in the ground's own measure, in samples of this size.
            double cell = 1 << lod;
            Vector3D o = Vector3D.Transform(at, ground.Into) / cell;
            Vector3D e = Vector3D.TransformNormal((Vector3D)east, ground.Into) / cell, n = Vector3D.TransformNormal((Vector3D)north, ground.Into) / cell;
            Vector3D rise = Vector3D.TransformNormal((Vector3D)up - (Vector3D)east * lean.X - (Vector3D)north * lean.Y, ground.Into) / cell;

            // The pieces of it that the lines go through.
            Vector3D min = new Vector3D(double.MaxValue), max = new Vector3D(double.MinValue);
            for (int c = 0; c < 8; c++)
            {
                Vector3D corner = o + e * (firstX + ((c & 1) == 0 ? i0 : i1 + 1) * every) + n * (firstY + ((c & 2) == 0 ? j0 : j1 + 1) * every) + rise * ((c & 4) == 0 ? low : high);
                min = Vector3D.Min(min, corner);
                max = Vector3D.Max(max, corner);
            }

            _ground = ground;
            _lod = lod;
            _first = Vector3I.Floor(min - 5.0) >> 4;
            _across = (Vector3I.Floor(max + 5.0) >> 4) - _first + 1;
            long pieces = (long)_across.X * _across.Y * _across.Z;
            if (pieces <= 0 || pieces > 400000)
                return true;
            if (_window.Length < pieces)
                _window = new RainGround.Piece[pieces];
            else
                Array.Clear(_window, 0, (int)pieces);
            o -= (Vector3D)(_first * RainGround.Piece.Wide);

            _dx = (float)rise.X;
            _dy = (float)rise.Y;
            _dz = (float)rise.Z;
            float step = 1f / Math.Max(Math.Abs(_dx), Math.Max(Math.Abs(_dy), Math.Abs(_dz)));      // metres of height to a sample, along whichever way it goes fastest: none is stepped over
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    double px = firstX + (i + 0.5) * every, py = firstY + (j + 0.5) * every;
                    _x = (float)(o.X + e.X * px + n.X * py);
                    _y = (float)(o.Y + e.Y * px + n.Y * py);
                    _z = (float)(o.Z + e.Z * px + n.Z * py);

                    int k = j * side + i;
                    float stop = Math.Max(low, tops[k]), h = high;
                    bool first = true;
                    while (h > stop)
                    {
                        // (The nearest sample: half is added, and the whole part taken.)
                        float qx = _x + _dx * h + 0.5f, qy = _y + _dy * h + 0.5f, qz = _z + _dz * h + 0.5f;
                        int vx = (int)qx, vy = (int)qy, vz = (int)qz;
                        RainGround.Piece piece = At(vx >> 4, vy >> 4, vz >> 4);
                        if (piece == null)
                            return false;

                        if (piece.Kind == RainGround.Piece.Nothing)
                        {
                            h -= Math.Min(Left(qx - (vx >> 4 << 4), -_dx), Math.Min(Left(qy - (vy >> 4 << 4), -_dy), Left(qz - (vz >> 4 << 4), -_dz))) + 0.01f * step;
                            first = false;
                            continue;
                        }

                        if (piece.Kind == RainGround.Piece.All || piece.Full[(vx & 15) + ((vy & 15) << 4) + ((vz & 15) << 8)] >= 127)
                        {
                            float top = first ? h : Exactly(h + step, step);
                            if (_short)
                                return false;
                            tops[k] = Math.Max(tops[k], top);
                            break;
                        }

                        h -= step;
                        first = false;
                    }
                }
            }

            return true;
        }

        private static int Within(double value, int side)
        {
            return value <= 0.0 ? 0 : value >= side - 1 ? side - 1 : (int)value;
        }

        // How many metres further down the line leaves a piece it is `from` samples into, going `by` samples for each metre.
        private static float Left(float from, float by)
        {
            return by > 1e-6f ? (RainGround.Piece.Wide - from) / by : by < -1e-6f ? from / -by : float.MaxValue;
        }

        // Where between two samples the line meets the ground: the samples say how full the ground is there, and between them it goes evenly (as the game itself takes it).
        private float Exactly(float above, float step)
        {
            float was = Between(above), h = above;
            if (was >= 127f)
                return above;
            for (int k = 0; k < 6; k++)
            {
                h -= 0.5f * step;
                float now = Between(h);
                if (now >= 127f)
                    return h + 0.5f * step * (now - 127f) / Math.Max(now - was, 1e-3f);
                was = now;
            }

            return above - step;
        }

        private float Between(float h)
        {
            float x = _x + _dx * h, y = _y + _dy * h, z = _z + _dz * h;
            int ix = (int)x, iy = (int)y, iz = (int)z;
            float fx = x - ix, fy = y - iy, fz = z - iz;
            float a = Mix(Full(ix, iy, iz), Full(ix + 1, iy, iz), fx), b = Mix(Full(ix, iy + 1, iz), Full(ix + 1, iy + 1, iz), fx);
            float c = Mix(Full(ix, iy, iz + 1), Full(ix + 1, iy, iz + 1), fx), d = Mix(Full(ix, iy + 1, iz + 1), Full(ix + 1, iy + 1, iz + 1), fx);
            return Mix(Mix(a, b, fy), Mix(c, d, fy), fz);
        }

        private static float Mix(float a, float b, float t)
        {
            return a + (b - a) * t;
        }

        private float Full(int x, int y, int z)
        {
            RainGround.Piece piece = At(x >> 4, y >> 4, z >> 4);
            if (piece == null)
            {
                _short = true;
                return 0f;
            }

            return piece.Full != null ? piece.Full[(x & 15) + ((y & 15) << 4) + ((z & 15) << 8)] : piece.Kind == RainGround.Piece.Nothing ? 0f : 255f;
        }

        // A piece of the window: from what is known, or read now if there is time (null if not).
        private RainGround.Piece At(int x, int y, int z)
        {
            if (x < 0 || y < 0 || z < 0 || x >= _across.X || y >= _across.Y || z >= _across.Z)
                return Empty;       // (cannot be, with the room left round it; it must not bring the worker down)
            int slot = x + _across.X * (y + _across.Y * z);
            return _window[slot] ?? (_window[slot] = Fetch(x + _first.X, y + _first.Y, z + _first.Z));
        }

        private RainGround.Piece Fetch(int x, int y, int z)
        {
            int wide = RainGround.Piece.Wide << _lod;
            if (_ground.Gone || (x + 1) * (long)wide <= _ground.Low.X || (y + 1) * (long)wide <= _ground.Low.Y || (z + 1) * (long)wide <= _ground.Low.Z
                || x * (long)wide >= _ground.Top.X || y * (long)wide >= _ground.Top.Y || z * (long)wide >= _ground.Top.Z)
                return Empty;

            long key = Key(_lod, x, y, z);
            if (_ground.Known.TryGetValue(key, out RainGround.Piece known))
            {
                known.Used = _now;

                // (The ground says when it is dug. Should it ever not, what is in use is gone over again by and by, a few pieces at each look.)
                if (_again <= 0 || _now - known.Read < (long)(Old * Stopwatch.Frequency))
                    return known;
                _again--;
            }
            else if (_reading > _readingMost)
            {
                return null;
            }

            long began = Stopwatch.GetTimestamp();
            if (!_ground.Read(_lod, new Vector3I(x, y, z) * RainGround.Piece.Wide, _read))
            {
                _ground.Gone = true;
                return Empty;
            }

            _reading += Stopwatch.GetTimestamp() - began;
            Pieces++;
            int solid = 0, part = 0;
            foreach (byte full in _read)
            {
                if (full >= 127)
                    solid++;
                if (full != 0 && full != 255)
                    part++;
            }

            var piece = new RainGround.Piece
            {
                Kind = solid == 0 ? RainGround.Piece.Nothing : solid == RainGround.Piece.Count ? RainGround.Piece.All : RainGround.Piece.Some,
                Read = Stopwatch.GetTimestamp(),
                Used = _now,
            };
            if (piece.Kind == RainGround.Piece.Some || part > 0)
                piece.Full = (byte[])_read.Clone();
            _ground.Known[key] = piece;
            return piece;
        }
    }
}
