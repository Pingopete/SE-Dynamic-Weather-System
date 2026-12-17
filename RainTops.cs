using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage.Game.Voxels;
using VRage.Voxels;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What the ground keeps the rain off: for each of 128 by 128 places round the camera, how high the highest solid ground
    /// stands over it. Whatever is lower than that is in a cave, a tunnel, under an overhang or in the lee of a cliff, and no
    /// rain gets there. Read from the voxels as they are now, with all that has been dug and built in them: rain falls into
    /// an open pit, and not into the tunnel that leads off it.
    ///
    /// A place here is a line that rain comes down, not a spot on the ground. Rain leans with the wind, so over each place
    /// the ground is looked through along the rain's own way, and a cave mouth has its rain blown in on one side. A line is
    /// counted by where it crosses the height the map is counted from: what is `e` metres east of there, `n` north and `u`
    /// up is on the line that crosses at (e, n) + lean * u, where `lean` is how far rain goes sideways for each metre it falls.
    /// (FallShadow.LayGround has that for the shader and for the processor, and FallShadow.hlsl is how it is asked.)
    ///
    /// The places stand still in the world while the camera goes about among them, so the edge of a dry patch does not crawl.
    ///
    /// There are two maps for each way of falling that somebody goes by (FallShadow.Wanted): one by the metre for 64 m round
    /// the camera, and one of every fourth metre for 256 m, read more roughly and less often, for what is further off.
    /// (There was the near one alone. Drops are drawn out to six hundred metres, the volumes of rain further, and past the side
    /// of the map all of it fell through the ground: in a long tunnel, in the far end of a great cave.)
    ///
    /// Three threads: the game's own says which bodies of ground are in reach and hears from them when they are dug; a worker
    /// reads them, a few thousandths of a second at a time, and hands over a whole map or none; the drawing thread takes the newest
    /// ones (Hand). Nothing is read unless something is falling within reach, or somebody goes by the shadow all the same.
    /// </summary>
    internal static class RainTops
    {
        public const int Side = 128;                // places each way
        public const float None = -10000f;          // nothing solid over the place

        /// <summary>A place on the lower edge of rock that has air under it: a lip, where water drips (EdgeDrips.cs).</summary>
        internal struct Lip
        {
            public Vector3D At;         // in the world
            public Vector3 Out;         // the way out over the edge, level, length 1
            public float Part;          // how much of the edge it stands for, metres
            public float Floor;         // metres down to the ground under it
            public uint Seed;           // its own number, the same each time it is found
        }

        /// <summary>The lips of rock within the fine map of what stands straight over each place, as last made. Never changed once handed over.</summary>
        internal static Lip[] Lips => Volatile.Read(ref _lips);
        private static Lip[] _lips = new Lip[0];

        // What the drawing thread last said of a way of falling and the camera.
        private struct Asked
        {
            public Vector3D Camera;
            public Vector3 East, North, Up;
            public Vector2 Lean;
            public long Ticks;
        }

        // One of the maps, and how far it has got. The game's thread's own, but for what is handed over.
        private sealed class Map
        {
            public int Way;
            public RainTopsMaker.Scale Scale;
            public FallShadow.Ground Last;          // the last whole map, and what it was made for
            public Asked For;
            public long Began;
            public volatile bool Dug, Finished = true;      // (Dug: ground within reach has been changed since it was made, or other bodies are in reach)
            public Vector3D At;                     // what its places are counted from
            public Vector3 East, North, Up;
            public double TookMs;                   // how long the last go at it took

            public void Forget()
            {
                Last = null;
                Finished = true;
                Dug = false;
                At = Vector3D.Zero;
            }
        }

        private static readonly object Gate = new object();
        private static readonly Asked[] AskedOf = new Asked[FallShadow.Ways];
        private static readonly FallShadow.Ground[] Made = new FallShadow.Ground[FallShadow.Maps];      // the newest whole ones

        // (In the order they are gone by: each way's fine map and then its coarse one.)
        private static readonly Map[] All = Maps();

        private static Map[] Maps()
        {
            var maps = new Map[FallShadow.Maps];
            for (int m = 0; m < maps.Length; m++)
                maps[m] = new Map { Way = m / 2, Scale = (m & 1) == 0 ? RainTopsMaker.Fine : RainTopsMaker.Coarse };
            return maps;
        }

        // ---- the drawing thread ---------------------------------------------------------------------------------

        /// <summary>The most a drop is taken to lean for this map, across for one down: past it the edge of a dry place is drawn at this slant. (Snow leans four across in a fresh wind of six metres a second.)</summary>
        public const float LeanMost = 6f;

        /// <summary>How far east and north a drop goes for each metre it falls, from how fast the drops go (east, north, up, metres a second: RainDrops.Flow), held to LeanMost.</summary>
        public static Vector2 LeanOf(Vector3 flow)
        {
            var lean = new Vector2(flow.X, flow.Y) / Math.Max(-flow.Z, 0.05f);
            float most = lean.Length();
            return most > LeanMost ? lean * (LeanMost / most) : lean;
        }

        /// <summary>Once a frame, for each way of falling that somebody goes by: where the camera is, and how far it goes east and north for each metre down.</summary>
        public static void Ask(int way, Vector3D camera, Vector3 east, Vector3 north, Vector3 up, Vector2 lean)
        {
            lock (Gate)
                AskedOf[way] = new Asked { Camera = camera, East = east, North = north, Up = up, Lean = lean, Ticks = Stopwatch.GetTimestamp() };
        }

        /// <summary>Puts the newest maps into the shadow of what falls, for this frame of the drawing (FallShadow.OnFrame).</summary>
        public static void Hand(FallShadow.State into, Vector3 east, Vector3 up)
        {
            for (int m = 0; m < Made.Length; m++)
            {
                FallShadow.Ground made = Volatile.Read(ref Made[m]);

                // (Another planet, or carried half round this one: what is east there is not east here. The next map is made with the new one. And a way that is not gone by any more has no map kept up.)
                if (made == null || !FallShadow.Wanted(m / 2) || Vector3.Dot(made.East, east) < 0.9999f || Vector3.Dot(made.Up, up) < 0.9999f
                    || Vector3D.DistanceSquared(into.Camera, made.At) > 1000.0 * 1000.0)
                    continue;
                into.Grounds[m] = made;
            }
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
                foreach (Map map in All)
                    map.Dug = true;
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
        private static Map _working;                // the one being made, or not yet finished
        private static int _tick, _idle;
        private const double OneGo = 0.005;         // seconds of reading to a go
        private const int MostGrounds = 64;

        /// <summary>For the menu and the log.</summary>
        public static string Status = "Ground over the rain: not looked at yet.";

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

                // Only while somebody goes by it: while drops are drawn or are about to be, which is worked out by the drawing thread from the rain anywhere within reach of the camera; or while it is asked to be kept.
                if (session == null || !FallShadow.WantedAtAll)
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

                if (_work != null && !_work.IsCompleted)
                    return;
                long now = Stopwatch.GetTimestamp();
                var asked = new Asked[FallShadow.Ways];
                lock (Gate)
                    Array.Copy(AskedOf, asked, asked.Length);
                bool live = false, look = _tick++ % 30 == 0;
                for (int way = 0; way < asked.Length; way++)
                {
                    if (!FallShadow.Wanted(way) || asked[way].Ticks == 0 || now - asked[way].Ticks > Stopwatch.Frequency)
                        asked[way].Ticks = 0;       // (nothing is being drawn that would go by it)
                    else if (!live)
                    {
                        live = true;
                        if (look)
                            Look(asked[way]);
                    }
                }

                // The one that was begun goes on first; then the first that has to be made again, the fine ones before the coarse.
                if (_working != null && (_working.Finished || asked[_working.Way].Ticks == 0))
                {
                    _working.Finished = true;
                    _working = null;
                }

                for (int m = 0; m < All.Length && live && _working == null; m++)
                {
                    Map map = All[m < FallShadow.Ways ? m * 2 : (m - FallShadow.Ways) * 2 + 1];
                    if (asked[map.Way].Ticks != 0 && Due(map, asked[map.Way], now))
                        _working = map;
                }

                if (_working != null)
                    Begin(_working, asked[_working.Way], now);
            }
            catch (Exception ex)
            {
                Stop(ex);
            }
        }

        private static bool Due(Map map, in Asked asked, long now)
        {
            if (map.Last == null)
                return true;
            double since = (now - map.Began) / (double)Stopwatch.Frequency;
            if (since < map.Scale.AtMost)
                return false;
            return map.Dug || since > map.Scale.Again
                || Vector3D.DistanceSquared(asked.Camera, map.For.Camera) > map.Scale.Moved * map.Scale.Moved
                || (asked.Lean - map.For.Lean).LengthSquared() > map.Scale.Leant * map.Scale.Leant
                || Vector3.Dot(asked.East, map.Last.East) < 0.99999f || Vector3.Dot(asked.Up, map.Last.Up) < 0.99999f;
        }

        // Which bodies of ground are within reach: the planet, and whatever stands on it. Their own events say when they are dug.
        private static void Look(in Asked asked)
        {
            float reach = Side * 0.5f * RainTopsMaker.Coarse.Place + 16f + RainTopsMaker.Coarse.High * Math.Max(Math.Abs(asked.Lean.X), Math.Abs(asked.Lean.Y));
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
            foreach (Map map in All)
                map.Dug = true;
        }

        private static void Begin(Map map, in Asked asked, long now)
        {
            // What the places are counted from stays where it is while the camera goes about near it.
            if (map.At == Vector3D.Zero || Vector3D.DistanceSquared(asked.Camera, map.At) > 64.0 * 64.0
                || Vector3.Dot(asked.East, map.East) < 0.99999f || Vector3.Dot(asked.Up, map.Up) < 0.99999f)
            {
                map.At = asked.Camera;
                map.East = asked.East;
                map.North = asked.North;
                map.Up = asked.Up;
            }

            float place = map.Scale.Place;
            Vector3D gone = asked.Camera - map.At;
            double e = Vector3D.Dot(gone, (Vector3D)map.East), n = Vector3D.Dot(gone, (Vector3D)map.North), u = Vector3D.Dot(gone, (Vector3D)map.Up);
            var made = new FallShadow.Ground
            {
                At = map.At, East = map.East, North = map.North, Up = map.Up, Lean = asked.Lean, Place = place,
                FirstX = (int)Math.Floor((e + asked.Lean.X * u) / place) - Side / 2, FirstY = (int)Math.Floor((n + asked.Lean.Y * u) / place) - Side / 2,
            };
            if (map.Finished)
                map.Began = now;
            map.Dug = false;
            map.Finished = false;
            VoxelGround[] grounds = _grounds;
            Asked wanted = asked;
            _work = Task.Run(() => Work(map, made, grounds, wanted, (float)u));
        }

        // ---- the worker -----------------------------------------------------------------------------------------

        private static void Work(Map map, FallShadow.Ground made, VoxelGround[] grounds, Asked asked, float over)
        {
            long began = Stopwatch.GetTimestamp();
            try
            {
                Faults.Trip(Faults.RainTops);
                var high = new float[Side * Side];
                if (!Maker.Make(map.Scale, grounds, made.At, made.East, made.North, made.Up, made.Lean, made.FirstX, made.FirstY, over, OneGo, high))
                    return;         // (not all of it read yet: the next go has what this one read)

                made.High = high;
                if (map.Way == FallShadow.Straight && map.Scale == RainTopsMaker.Fine && WeatherState.EdgeDrips > 0f)
                {
                    var lips = new List<Lip>();
                    for (int goes = 0; goes < 20 && !Maker.Lips(grounds, made, OneGo, lips); goes++)
                        Thread.Sleep(10);       // (the game reads the same ground)
                    RainTopsMaker.Steady(Volatile.Read(ref _lips), lips);
                    Volatile.Write(ref _lips, lips.ToArray());
                }

                map.Last = made;
                map.For = asked;
                map.TookMs = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                Status = "Ground over the rain: read from " + grounds.Length + (grounds.Length == 1 ? " body" : " bodies") + " of ground, " + Maker.Pieces.ToString(CultureInfo.InvariantCulture)
                    + " pieces, the last look by the " + (map.Scale.Place > 1f ? map.Scale.Place.ToString("0", CultureInfo.InvariantCulture) + " metres " : "metre ") + map.TookMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms.";
                Volatile.Write(ref Made[Array.IndexOf(All, map)], made);
                map.Finished = true;
            }
            catch (Exception ex)
            {
                map.Finished = true;
                Stop(ex);
            }
        }

        private static void NoneMade()
        {
            for (int m = 0; m < Made.Length; m++)
                Volatile.Write(ref Made[m], null);
            Volatile.Write(ref _lips, new Lip[0]);
        }

        private static void Stop(Exception ex)
        {
            NoneMade();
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
            NoneMade();
            foreach (Map map in All)
                map.Forget();
            _working = null;
            _tick = _idle = 0;
        }

        /// <summary>Another world, or the plugin unloaded or loaded anew: the events are let go of and the worker has ended when this returns. Game thread.</summary>
        public static void Reset()
        {
            Let();
            _session = null;
            lock (Gate)
                Array.Clear(AskedOf, 0, AskedOf.Length);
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
    internal sealed partial class RainTopsMaker
    {
        /// <summary>How finely a map is made, and how often.</summary>
        internal sealed class Scale
        {
            public float Place;                         // metres from one place to the next
            public int Lod;                             // the ground is read by samples 2 to the power of this many metres apart
            public float High, Deep;                    // metres over and under the camera looked through so
            public int FarEvery;                        // and up to Far over it roughly, for every so manieth place
            public float Sunk;                          // metres taken off each top: within a place the ground goes up and down, and a drop just over it is not to be lost
            public int Least;                           // bodies of ground no larger than this many metres are left out
            public float Moved, Leant;                  // how far the camera may go, and the rain's lean change, before the map is made again (the edge of a dry place is then off the drops' own slant by at most this times its height over them)
            public double Again, AtMost;                // seconds: made again at least so often, and at most
        }

        // (The near one looks through a little more than the drops close by are drawn in. The far one is for what cannot be told to the metre from where the camera is.)
        internal static readonly Scale Fine = new Scale { Place = 1f, Lod = 0, High = 64f, Deep = 56f, FarEvery = 4, Sunk = 0.5f, Least = 0, Moved = 2f, Leant = 0.015f, Again = 2.0, AtMost = 0.15 };
        internal static readonly Scale Coarse = new Scale { Place = 4f, Lod = 2, High = 128f, Deep = 160f, FarEvery = 2, Sunk = 2f, Least = 64, Moved = 12f, Leant = 0.04f, Again = 10.0, AtMost = 1.0 };

        private const float Far = 576f;                 // how far up for a cliff or the roof of a great cave, roughly
        private const int FarLod = 3;                   // there by samples eight metres apart
        private const double Old = 15.0;                // seconds after which a piece still in use is read again, though nothing was said to have changed
        private const int KeptMost = 6000;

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

        private readonly float[] _far = new float[RainTops.Side * RainTops.Side];

        /// <summary>
        /// The map for these bodies of ground, or false if that took more reading than there was time for (seconds of it): asked again, it goes on from what
        /// was read. `at`: what heights and places are counted from; `over`: how high the camera is over that; `firstX`, `firstY`: the corner of the first place, counted in places.
        /// </summary>
        public bool Make(Scale scale, IReadOnlyList<RainGround> grounds, Vector3D at, Vector3 east, Vector3 north, Vector3 up, Vector2 lean, int firstX, int firstY, float over, double time, float[] into)
        {
            const int side = RainTops.Side;
            int every = scale.FarEvery, farSide = side / every;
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
                if (ground.Gone || (ground.Top - ground.Low).AbsMax() < scale.Least)
                    continue;

                // Far up first, and roughly: what is found there is higher than anything that could be found after.
                if ((ground.Top - ground.Low).AbsMax() > 1024)
                {
                    for (int k = 0; k < farSide * farSide; k++)
                        _far[k] = RainTops.None;
                    if (!Down(ground, FarLod, scale.Place * every, farSide, at, east, north, up, lean, firstX * scale.Place, firstY * scale.Place, over + Far, over + scale.High, _far))
                        return false;
                    for (int y = 0; y < side; y++)
                        for (int x = 0; x < side; x++)
                            into[y * side + x] = Math.Max(into[y * side + x], _far[y / every * farSide + x / every]);
                }

                if (!Down(ground, scale.Lod, scale.Place, side, at, east, north, up, lean, firstX * scale.Place, firstY * scale.Place, over + scale.High, over - scale.Deep, into))
                    return false;
                if (ground.Known.Count > KeptMost)
                    Thin(ground);
            }

            for (int k = 0; k < into.Length; k++)
            {
                if (into[k] > RainTops.None)
                    into[k] -= scale.Sunk;
            }

            return true;
        }

        private static readonly int[] Lods = { Fine.Lod, Coarse.Lod, FarLod };

        // What has been dug since it was read is not known any more.
        private static void Forget(RainGround ground)
        {
            while (ground.Changed.TryDequeue(out BoundingBoxI box))
            {
                foreach (int lod in Lods)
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

        // One body, gone down along a line every `every` metres from `high` to `low` (metres over `at`), for tops higher than those in `tops` already. `firstX`, `firstY`: metres.
        private bool Down(RainGround ground, int lod, float every, int side, Vector3D at, Vector3 east, Vector3 north, Vector3 up, Vector2 lean, float firstX, float firstY, float high, float low, float[] tops)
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
