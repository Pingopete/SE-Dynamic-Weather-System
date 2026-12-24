using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>The underside of one thing, once made never changed: its lowest triangles only, in its own metres. A block model, a whole grid, a wheel. Many things may share one. (SnowDeepCarve.Shapes.cs makes and lets go of them.)</summary>
    internal sealed class CarveSkin
    {
        public Buffer Vertices;         // R32G32B32_FLOAT, 12 bytes each
        public Buffer Indices;          // R32_UINT, three to a triangle, either way round
        public int Many;                // indices
        public Vector3 Low, High;       // its bounds, its own metres
    }

    /// <summary>A round bar with round ends: a bone with what is on it.</summary>
    internal struct CarveBone
    {
        public Vector3 A, B;
        public float Radius;
    }

    /// <summary>Something that may be in the snow, as the game's thread hands it over: where it stands in the world, now.</summary>
    internal struct CarveThing
    {
        public long Id;                 // the same from one look to the next, and nobody else's: the entity's, or made from it and the number of the subpart
        public long Whose;              // the entity the snow pushed away is told by: the grid a wheel hangs on, else Id's
        public CarveSkin Skin;          // or null: it is made of bones
        public int First, Many;         // which of the set's bones, in the thing's own metres
        public MatrixD At;              // from its own metres to the world (no scale)
        public float Leaves;            // the share of the snow under it that stays, pressed hard, though it stands on the ground: 0.06 a tyre, 0.10 a boot, 0.04 all else
        public bool Wades;              // somebody's body: counts from 30 cm of snow, wholly from 60 (SnowWades, Shaders\SnowCarved.hlsli); shallower the prints have it alone
    }

    /// <summary>All of them at one look. Made on the game's thread, never changed once given (SnowDeepCarve.Give).</summary>
    internal sealed class CarveSet
    {
        public CarveThing[] Things = new CarveThing[SnowDeepCarve.ThingsMost];
        public CarveBone[] Bones = new CarveBone[SnowDeepCarve.BonesMost];
        public int Many, BonesMany;
    }

    /// <summary>One thing that has moved since it was last carved, for the drawing thread: in frame metres, floats (row vectors: a place times Now).</summary>
    internal struct CarveBody
    {
        public long Id, Whose;
        public CarveSkin Skin;
        public Matrix Now, Then;        // from its own metres to the frame's; Then: where it was last carved (the same as Now if it is new here, or has jumped)
        public int First, Many;         // which of SnowDeepCarve.BonesNow and BonesThen, both in frame metres
        public Vector3 Low, High;       // bounds of both places together, frame metres (of the corners of its box: somewhat more than it needs)
        public float Moved;             // how far any of it has gone since Then, metres, at the most
        public float Leaves;
        public bool Wades, New;
        internal int Of;                // which thing of the set
        internal int Waited;            // for how many frames there has been no room for it: who has waited longest comes first
    }

    /// <summary>What one thing pushed away of late: told some frames late, for whoever wants it. Nobody does yet.</summary>
    internal struct CarveShift
    {
        public long Whose;
        public float Litres;            // of snow as it lay
        public float Seconds;           // in so long
        public Vector3D At;             // the middle of where, in the world
    }

    /// <summary>
    /// 3D snow, carving: what moves through the snow leaves the trail of its own underside (docs-research/refactor/snow3d/CARVE.md, "Carving").
    ///
    ///   SnowDeepCarve.cs          this: what the two halves hand each other, the order, and that an error stops this part alone
    ///   SnowDeepCarve.Shapes.cs   SHAPES: which things are in the snow, their undersides, where they stand
    ///   SnowDeepCarve.Map.cs      CARVING: the carved map (Shaders\Snow3dCarve.hlsl, and SnowCarved.hlsli, by which it is read)
    ///   SnowDeepCarveStubs.cs     outside the game: made-up things and a made-up carved map
    ///
    /// It hangs on "3D snow" and on the dial of the footprints: at 0 nothing of it runs and nothing is held.
    /// </summary>
    internal static partial class SnowDeepCarve
    {
        internal const int ThingsMost = 128, BonesMost = 256;
        private const float Still = 0.003f;             // metres: what has moved less is not carved again
        private const float JumpFrom = 8f;              // metres between two looks: further is another place, not a way through the snow

        /// <summary>SnowCarvedAt (Shaders\SnowCarved.hlsli has its shape), or null: the sheet is then drawn without. CARVING sets it.</summary>
        internal static ShaderResourceView View;

        /// <summary>Metres of snow that have come down or blown in since the start: what was carved has so much more in it. CARVING counts it; a thing that stands still is carved again after each centimetre.</summary>
        internal static double Filled;

        internal static bool On => SnowDeep.On && WeatherState.Snow3DPrints > 0f && !Faults.SnowCarve.Stopped;

        // ---- from the game's thread to the drawing thread -----------------------------------------------------------

        private static CarveSet _given, _spare;
        private static CarveSet _set;                   // the one the drawing thread goes by
        private static HashSet<long> _takes = new HashSet<long>();

        /// <summary>One to fill: an old one, emptied, or a new one. Game thread.</summary>
        internal static CarveSet Empty()
        {
            CarveSet set = Interlocked.Exchange(ref _spare, null) ?? new CarveSet();
            set.Many = set.BonesMany = 0;
            return set;
        }

        /// <summary>The things as they stand now, all of them. What was given and not yet taken is lost, and nothing with it: how far each has gone is reckoned from where it was last carved.</summary>
        internal static void Give(CarveSet set)
        {
            CarveSet old = Interlocked.Exchange(ref _given, set);
            if (old != null)
                Interlocked.CompareExchange(ref _spare, old, null);
        }

        /// <summary>Whether this thing leaves its trail by its shape: its print or its track need not be made then (SnowDeepPrints.Walk.cs asks, game thread). False while its shape is not ready, while it finds no room at all, or if this part has failed: the prints stand in.</summary>
        internal static bool Takes(long id) => View != null && On && Volatile.Read(ref _takes).Contains(id) && !NoRoomFor(id);

        /// <summary>It is too large to be carved, even alone and with the widest cells (any thread).</summary>
        internal static bool NoRoomFor(long id) => Volatile.Read(ref _noRoom).Contains(id);
        private static HashSet<long> _noRoom = new HashSet<long>();     // never changed once there
        private static bool _noRoomOther;

        /// <summary>SHAPES says which those are, whenever that has changed: a new set each time, by entity.</summary>
        internal static void TakesNow(HashSet<long> which) => Volatile.Write(ref _takes, which);

        // ---- on the drawing thread: how far each has gone ------------------------------------------------------------

        private sealed class Was
        {
            public MatrixD At;
            public CarveSkin Skin;          // the underside it was carved with: with another it is carved again where it stands
            public CarveBone[] Bones;
            public double Filled;
            public long Seen;
            public int Waited;              // frames, since it was last carved
            public bool NoRoom;             // and there would be none with nothing else beside it
        }

        private static readonly Dictionary<long, Was> Places = new Dictionary<long, Was>();
        private static readonly List<long> Gone = new List<long>();
        private static readonly List<CarveBody> Bodies = new List<CarveBody>();
        internal static readonly CarveBone[] BonesNow = new CarveBone[BonesMost], BonesThen = new CarveBone[BonesMost];
        private static long _looks;

        /// <summary>From a thing's own metres to the frame's.</summary>
        internal static Matrix In(SnowFrame frame, in MatrixD at)
        {
            Vector3 x = frame.WayIn((Vector3)at.Right), y = frame.WayIn((Vector3)at.Up), z = frame.WayIn((Vector3)at.Backward), o = frame.In(at.Translation);
            return new Matrix(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, o.X, o.Y, o.Z, 1f);
        }

        /// <summary>Those that have moved since they were last carved, nearest to the eye first, in the frame's metres. Whoever carves one says so (Done); one that has no room in this frame is left for the next (Waits), and has gone further then.</summary>
        internal static List<CarveBody> Moved(SnowFrame frame)
        {
            Bodies.Clear();
            CarveSet set = Interlocked.Exchange(ref _given, null);
            if (set != null)
            {
                CarveSet old = _set;
                _set = set;
                if (old != null)
                    Interlocked.CompareExchange(ref _spare, old, null);
                _looks++;
            }

            set = _set;
            if (set == null)
                return Bodies;
            for (int n = 0; n < set.Many; n++)
            {
                ref CarveThing one = ref set.Things[n];
                if (one.Skin == null && one.Many == 0)
                    continue;
                bool known = Places.TryGetValue(one.Id, out Was was) && was.At.Translation != Vector3D.Zero && (was.Bones?.Length ?? 0) == one.Many;
                if (was != null)
                    was.Seen = _looks;
                var body = new CarveBody { Id = one.Id, Whose = one.Whose, Skin = one.Skin, First = one.First, Many = one.Many, Leaves = one.Leaves, Wades = one.Wades, Of = n, Now = In(frame, one.At), Low = new Vector3(1e9f), High = new Vector3(-1e9f) };
                if (known && (was.At.Translation - one.At.Translation).LengthSquared() > JumpFrom * JumpFrom)
                    known = false;
                body.New = !known;
                body.Then = known ? In(frame, was.At) : body.Now;
                if (one.Skin != null)
                    for (int c = 0; c < 8; c++)
                    {
                        Vector3 at = new Vector3((c & 1) == 0 ? one.Skin.Low.X : one.Skin.High.X, (c & 2) == 0 ? one.Skin.Low.Y : one.Skin.High.Y, (c & 4) == 0 ? one.Skin.Low.Z : one.Skin.High.Z);
                        Reach(ref body, Vector3.Transform(at, body.Now), Vector3.Transform(at, body.Then), 0f);
                    }

                for (int b = 0; b < one.Many; b++)
                {
                    ref CarveBone bone = ref set.Bones[one.First + b];
                    CarveBone then = known ? was.Bones[b] : bone;
                    ref CarveBone now_ = ref BonesNow[one.First + b], then_ = ref BonesThen[one.First + b];
                    now_ = new CarveBone { A = Vector3.Transform(bone.A, body.Now), B = Vector3.Transform(bone.B, body.Now), Radius = bone.Radius };
                    then_ = new CarveBone { A = Vector3.Transform(then.A, body.Then), B = Vector3.Transform(then.B, body.Then), Radius = then.Radius };
                    Reach(ref body, now_.A, then_.A, bone.Radius);
                    Reach(ref body, now_.B, then_.B, bone.Radius);
                }

                // (One that waits has never been carved here, or has gone on: it stays in the list until it is.)
                if (body.Moved < Still && !body.New && was.Waited == 0 && Filled - was.Filled < 0.01 && ReferenceEquals(was.Skin, one.Skin))
                    continue;
                body.Waited = was?.Waited ?? 0;
                Bodies.Add(body);
            }

            Vector3 eye = frame.Eye;
            float Off(in CarveBody b) => (Vector3.Clamp(eye, b.Low, b.High) - eye).LengthSquared();
            Bodies.Sort((a, b) => Off(a).CompareTo(Off(b)));
            // (Forgotten once nobody has given it for a while.)
            if (Places.Count > set.Many + 32)
            {
                Gone.Clear();
                foreach (KeyValuePair<long, Was> one in Places)
                    if (one.Value.Seen < _looks - 60)
                        Gone.Add(one.Key);
                foreach (long id in Gone)
                    Places.Remove(id);
            }

            return Bodies;
        }

        private static void Reach(ref CarveBody body, Vector3 now, Vector3 then, float radius)
        {
            body.Low = Vector3.Min(body.Low, Vector3.Min(now, then) - radius);
            body.High = Vector3.Max(body.High, Vector3.Max(now, then) + radius);
            body.Moved = Math.Max(body.Moved, (now - then).Length());
        }

        /// <summary>It has been carved from Then to Now: the next time it starts from here.</summary>
        internal static void Done(in CarveBody body)
        {
            Was was = FromHere(body);
            was.Waited = 0;
            _noRoomOther |= was.NoRoom;
            was.NoRoom = false;
        }

        private static Was FromHere(in CarveBody body)
        {
            ref CarveThing one = ref _set.Things[body.Of];
            if (!Places.TryGetValue(body.Id, out Was was))
                Places.Add(body.Id, was = new Was());
            was.At = one.At;
            was.Skin = one.Skin;
            was.Filled = Filled;
            was.Seen = _looks;
            if (one.Many > 0)
            {
                if (was.Bones == null || was.Bones.Length != one.Many)
                    was.Bones = new CarveBone[one.Many];
                Array.Copy(_set.Bones, one.First, was.Bones, 0, one.Many);
            }
            else
                was.Bones = null;
            return was;
        }

        /// <summary>There was no room for it in this frame. `never`: nor would there be with nothing else beside it.</summary>
        internal static void Waits(in CarveBody body, bool never)
        {
            // (New here: its way begins where it stands now, whenever its turn comes.)
            Was was = body.New ? FromHere(body) : Places[body.Id];
            was.Waited++;
            _noRoomOther |= never && !was.NoRoom;
            was.NoRoom |= never;
        }

        /// <summary>After all Done and Waits of a frame: which have no room at all, for whoever makes their prints instead.</summary>
        internal static void NoRoomNow()
        {
            if (!_noRoomOther)
                return;
            _noRoomOther = false;
            var which = new HashSet<long>();
            foreach (KeyValuePair<long, Was> one in Places)
                if (one.Value.NoRoom)
                    which.Add(one.Key);
            Volatile.Write(ref _noRoom, which);
        }

        /// <summary>For how many frames it has waited now. (For the checks.)</summary>
        internal static int WaitedOf(long id) => Places.TryGetValue(id, out Was was) ? was.Waited : 0;

        // ---- the snow that was pushed away ---------------------------------------------------------------------------

        private static CarveShift[] _shifted = new CarveShift[0];

        /// <summary>How much each thing has pushed away of late (any thread; never changed once told). Nobody goes by it yet: a plough that slows down may, later.</summary>
        internal static CarveShift[] Shifted => Volatile.Read(ref _shifted);

        /// <summary>CARVING tells it: a new list each time.</summary>
        internal static void ShiftedNow(CarveShift[] what) => Volatile.Write(ref _shifted, what);

        // ---- what SnowDeep.cs calls: each by itself, so that an error here stops nothing else --------------------------

        /// <summary>Once an update, game thread, after the prints.</summary>
        internal static void Update()
        {
            if (!SnowDeep.On || WeatherState.Snow3DPrints <= 0f || Faults.Holds(Faults.SnowCarve))
                return;
            SnowFrame frame = SnowDeep.Now;
            long started = Perf.Now();
            try
            {
                KeepWithWorld();
                if (frame == null)
                    return;
                Faults.Trip(Faults.SnowCarve);
                Look(frame);
            }
            catch (Exception ex)
            {
                Stopped(ex, "looking for what is in the snow");
            }

            Perf.Took("update: shapes in the snow", started, 0.3);
        }

        /// <summary>Once a frame, drawing thread, immediate context, after the prints and before the numbers of the frame go to the card.</summary>
        internal static void Step(Device device, DeviceContext context, SnowFrame frame)
        {
            if (frame.Prints <= 0f || Faults.Holds(Faults.SnowCarve))
            {
                // (Once, and not in every frame that it rests; again only if the game's thread was in the middle of a look then.)
                if (!_letGo || _known || _forget)
                    Release();
                return;
            }

            try
            {
                lock (Own)
                {
                    if (_forget && SnowDeep.On)
                        Release();
                    _letGo = false;
                    Shape(device, context, frame);
                    Carve(device, context, frame);
                }
            }
            catch (Exception ex)
            {
                Stopped(ex, "a frame");
                Release();
            }
        }

        private static void Stopped(Exception ex, string at) => Plugin.Log("Carving in the snow stopped at " + at + ". " + Faults.Stop(Faults.SnowCarve, ex) + " " + ex);

        /// <summary>This part's row of the numbers: s_spare[3].</summary>
        internal static void Fill(ref SnowNumbers numbers, SnowFrame frame) => numbers.SparePrints = new Vector4(View != null ? 1f : 0f, View != null && Wading ? 1f : 0f, 0f, 0f);

        /// <summary>People's bodies are carved, so the prints of their boots go out from 30 cm of snow on. SHAPES sets it once it can give bones, and tells no one: it holds from the first carved map on.</summary>
        internal static bool Wading;

        /// <summary>How many times all of it has been let go of. (For the check.)</summary>
        internal static int LetGoes;
        private static volatile bool _letGo;            // and nothing has been made since

        internal static void Shaders(List<string[]> into) => MapShaders(into);

        /// <summary>All of it on the card is let go of. May be called when there is nothing. (What is remembered in the world stays until Reset.)</summary>
        internal static void Release()
        {
            lock (Own)
            {
                LetGoes++;
                ReleaseMap();
                ReleaseShapes();
                Places.Clear();
                Volatile.Write(ref _noRoom, new HashSet<long>());
                if (_forget)
                    ResetMap();
                _forget = false;
                _letGo = true;
            }
        }

        /// <summary>At unload, and on another world.</summary>
        internal static void Reset()
        {
            Release();
            lock (Own)
                ResetMap();
            _brought = null;
            SavedWith.Target = null;
            _visited = false;
            ResetShapes();
            _given = _spare = _set = null;
            _takes = new HashSet<long>();
            _shifted = new CarveShift[0];
        }

        internal static string Status => View == null ? "nothing carved" : ShapesStatus + ", " + MapStatus;

        /// <summary>For the test in the game (PerfRows.cs; game thread).</summary>
        internal static void Test(StringBuilder into)
        {
            into.AppendLine((Faults.SnowCarve.Stopped ? Faults.Brief(Faults.SnowCarve) : Status) + "; " + (_set?.Many ?? 0).ToString(CultureInfo.InvariantCulture) + " things given");
            foreach (CarveShift one in Shifted)
                into.AppendLine("  " + one.Whose + " pushed away " + one.Litres.ToString("0", CultureInfo.InvariantCulture) + " litres in " + one.Seconds.ToString("0.00", CultureInfo.InvariantCulture) + " s");
            TestShapes(into);
            TestMap(into);
        }
    }
}
