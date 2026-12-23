using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Drops that fall from edges: the rim of a roof, a bridge, a rock overhang, wherever the dry place that the shared shadow of the fall
    /// (FallShadow) says is there comes to its end. Few, steady in place, each edge point in its own time.
    ///
    /// Where the edges are is in what that shadow is made of already (EdgeDrips.Find.cs, RainTops.Lips.cs): they are looked for on a thread of
    /// their own, only when that has changed or the camera has gone some metres. The face of a block's edge is then asked of the block itself,
    /// a few a game update (EdgeDrips.Face.cs), since the parts the shadow knows are up to six tenths of a metre wide.
    ///
    /// No drop is kept. When each edge point lets its drops go follows from its own number and a clock, and where a drop is from how long ago
    /// that was: so nothing is made, moved or given up, and a hot reload goes on with the same ones. How many points drip, and how often, goes by how
    /// wet things are: that comes up within seconds in rain and goes down over minutes after it, and with it the points fall silent one after another.
    ///
    /// What drips is the rain's water; the way it falls is handed in (Fall), so anything else that comes off an edge (snow sliding from a
    /// roof, dust) is another Fall with its own wetness and its own drawing.
    /// </summary>
    internal static partial class EdgeDrips
    {
        private const float GoesMost = 5f;                      // metres a second: what goes faster has its water blown off, and its edges would be late besides
        private const float SureWithin = 25f;                   // metres: nearer than this a point of a block's edge is not shown before its face has been looked for
        internal const int LiveMost = 1536;                     // drops at once, at the most
        private const float FallsFor = 5f;                      // seconds a drop is followed at the most
        private const float HangsFor = 0.7f, HangsWithin = 14f; // seconds it is seen to grow on the edge before it lets go, and how near one has to be for that

        // ---- what is known of the edges ---------------------------------------------------------------------------------

        /// <summary>The edges of one look, and how long a drop from each takes to come down on something. The edges are never changed once handed over; the times are, by the drawing thread.</summary>
        internal sealed class Found
        {
            public Edge[] Edges = new Edge[0];
            public float[] Lands = new float[0];        // seconds
            public int OfRock;
            public double TookMs;
        }

        private static Found _found = new Found();
        private static Task _work;
        private static int _round;                      // counts up when all of it is let go of: what a worker of before still hands over is then left
        private static int _idle;

        private static FallShadow.Blocks _blocksOf;     // what the last look was of
        private static RainTops.Lip[] _lipsOf;
        private static Vector3D _cameraOf;
        private static float _manyOf;
        private static readonly Dictionary<long, MatrixD> Lay = new Dictionary<long, MatrixD>();
        private static long _lookedAt;

        /// <summary>For the menu and the log.</summary>
        public static string Status = "Drips from edges: none yet.";

        /// <summary>How much drips just now, 0 to 1. (The drawing thread says it.)</summary>
        internal static volatile float Wet;

        /// <summary>Each game update: sees whether the edges are to be looked for anew, and asks a few blocks for their true faces.</summary>
        public static void Update()
        {
            try
            {
                if (WeatherState.EdgeDrips <= 0f || !WeatherState.ShelterEnabled || Wet <= 0f)
                {
                    bool off = WeatherState.EdgeDrips <= 0f || !WeatherState.ShelterEnabled;
                    if (_found.Edges.Length > 0 && (off || ++_idle > 600))
                        Let();
                    Status = off ? "Drips from edges: off." : "Drips from edges: none, nothing is wet here.";
                    return;
                }

                _idle = 0;
                if (Faults.Holds(Faults.EdgeDrips))
                    return;
                FallShadow.Keep(FallShadow.Straight);
                if (_work != null && !_work.IsCompleted)
                    return;
                FaceSome();
                long now = Stopwatch.GetTimestamp();
                if (now - _lookedAt < Stopwatch.Frequency)
                    return;
                FallShadow.State state = FallShadow.Said;
                RainTops.Lip[] lips = RainTops.Lips;
                if (!Anew(state, lips))
                    return;
                _lookedAt = now;
                float many = _manyOf;
                Vector3 up = WeatherState.Up;
                int round = _round;
                _work = Task.Run(() => Look(state, lips, up, many, round));
            }
            catch (Exception ex)
            {
                Stopped(ex);
            }
        }

        // Whether anything has changed that the edges go by; if so it is noted.
        private static bool Anew(FallShadow.State state, RainTops.Lip[] lips)
        {
            bool turned = false;
            for (int n = 0; n < state.Count && !turned; n++)
            {
                MatrixD now = state.Grids[n].WorldInv;
                turned = !Lay.TryGetValue(state.Grids[n].Id, out MatrixD was) || Vector3D.Dot(was.Right, now.Right) < 0.9986 || Vector3D.Dot(was.Up, now.Up) < 0.9986;      // (three degrees)
            }

            if (!turned && ReferenceEquals(state.Blocks, _blocksOf) && ReferenceEquals(lips, _lipsOf) && _manyOf == WeatherState.EdgeDrips && Vector3D.DistanceSquared(state.CameraThen, _cameraOf) < 64.0)
                return false;
            _blocksOf = state.Blocks;
            _lipsOf = lips;
            _manyOf = WeatherState.EdgeDrips;
            _cameraOf = state.CameraThen;
            Lay.Clear();
            for (int n = 0; n < state.Count; n++)
                Lay[state.Grids[n].Id] = state.Grids[n].WorldInv;
            return true;
        }

        // The worker.
        private static void Look(FallShadow.State state, RainTops.Lip[] lips, Vector3 up, float many, int round)
        {
            long began = Stopwatch.GetTimestamp();
            try
            {
                Faults.Trip(Faults.EdgeDrips);
                Found found = Made(Find(state, lips, up, many), state, up * -8f);
                found.TookMs = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                if (round != Volatile.Read(ref _round))
                    return;
                Volatile.Write(ref _found, found);
                Status = "Drips from edges: " + (found.Edges.Length - found.OfRock).ToString(CultureInfo.InvariantCulture) + " places on blocks and " + found.OfRock.ToString(CultureInfo.InvariantCulture)
                    + " on rock, found in " + found.TookMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms.";
            }
            catch (Exception ex)
            {
                Stopped(ex);
            }
        }

        /// <summary>Ready to be gone by: with the faces that are known already, and how long each drop takes to fall the way `goes`.</summary>
        internal static Found Made(List<Edge> edges, FallShadow.State state, Vector3 goes)
        {
            var found = new Found { Edges = edges.ToArray(), Lands = new float[edges.Count] };
            WithFaces(found.Edges);
            var places = new Places(state);
            FallShadow.Asker asks = FallShadow.Ask(state, MatrixD.CreateTranslation(state.CameraThen), FallShadow.Straight);
            for (int n = 0; n < found.Edges.Length; n++)
            {
                found.OfRock += found.Edges[n].Grid == 0 ? 1 : 0;
                found.Lands[n] = LandsAfter(found.Edges[n], ref places, asks, goes);
            }

            return found;
        }

        // (From the game's thread, the worker or the drawing: whichever it was, all that is known is left, and what is being looked for is not taken any more.)
        internal static void Stopped(Exception ex)
        {
            Interlocked.Increment(ref _round);
            Volatile.Write(ref _found, new Found());
            _blocksOf = null;
            string then = Faults.Stop(Faults.EdgeDrips, ex);
            Status = "Drips from edges: " + Faults.Says(Faults.EdgeDrips);
            Plugin.Log("Drips from edges stopped (all else goes on). " + then + " " + ex);
        }

        private static void Let()
        {
            Interlocked.Increment(ref _round);
            Volatile.Write(ref _found, new Found());
            _blocksOf = null;
            _lipsOf = null;
            _idle = 0;
            ForgetFaces();
        }

        /// <summary>Another world, or the plugin unloaded: the worker has ended when this returns, and nothing is known any more. Game thread.</summary>
        public static void Reset()
        {
            Task work = _work;
            _work = null;
            Let();
            try { work?.Wait(2000); } catch { }
            Lay.Clear();
            _known = false;
        }

        // ---- where a drop is --------------------------------------------------------------------------------------------

        /// <summary>The way something falls that has let go of an edge.</summary>
        internal struct Fall
        {
            public Vector3 Goes;        // through the world once it goes as fast as it ever will, metres a second along the world's axes: its fall, and the wind
            public float Sets;          // seconds in which it comes near to that

            public static Fall Of(Vector3 goes, Vector3 up)
            {
                return new Fall { Goes = goes, Sets = Math.Max(Math.Abs(Vector3.Dot(goes, up)) / 9.81f, 0.05f) };
            }

            /// <summary>How far it has come `seconds` after it let go of something that went along with `from`, and how fast it goes then.</summary>
            public Vector3 Gone(float seconds, Vector3 from, out Vector3 speed)
            {
                float still = (float)Math.Exp(-seconds / Sets);
                speed = Goes + (from - Goes) * still;
                return Goes * seconds + (from - Goes) * (Sets * (1f - still));
            }
        }

        /// <summary>Where the grids of a state are, for places in their own metres: from where the camera was as they were there.</summary>
        internal struct Places
        {
            private readonly FallShadow.State _state;
            private readonly MatrixD[] _out;
            private int _last;

            public Places(FallShadow.State state)
            {
                _state = state;
                _out = new MatrixD[state.Count];
                _last = -1;
                for (int n = 0; n < _out.Length; n++)
                {
                    _out[n] = MatrixD.Invert(state.Grids[n].WorldInv);
                    _out[n].Translation -= state.CameraThen;
                }
            }

            /// <summary>Where an edge is and how it goes along. False: its grid is no longer there, or goes too fast.</summary>
            public bool Of(in Edge edge, out Vector3 at, out Vector3 goes)
            {
                goes = Vector3.Zero;
                at = Vector3.Zero;
                if (edge.Grid == 0)
                {
                    at = (Vector3)(edge.At - _state.CameraThen);
                    return true;
                }

                if (_last < 0 || _state.Grids[_last].Id != edge.Grid)
                {
                    _last = -1;
                    for (int n = 0; n < _out.Length; n++)
                        _last = _state.Grids[n].Id == edge.Grid ? n : _last;
                    if (_last < 0)
                        return false;
                }

                at = (Vector3)Vector3D.Transform(edge.At, _out[_last]);
                goes = _state.Grids[_last].Velocity;
                return goes.LengthSquared() <= GoesMost * GoesMost;
            }
        }

        // How long a drop from an edge falls until it comes to something: a part of a block, or the ground. For one from rock the ground is as far down as it was found to be:
        // the map of the ground has that rock's own top there. `asks`: the shadow along FallShadow.Straight.
        internal static float LandsAfter(in Edge edge, ref Places places, FallShadow.Asker asks, Vector3 goes)
        {
            if (!places.Of(edge, out Vector3 at, out Vector3 along))
                return 0f;
            float length = asks.Goes.Length();
            Vector3 up = length > 1e-3f ? asks.Goes / -length : Vector3.Normalize(-goes);
            Fall fall = Fall.Of(goes, up);
            float free = Math.Max(edge.Part, 0.3f);
            const float step = 0.04f;
            for (float t = step; t < FallsFor; t += step)
            {
                Vector3 gone = fall.Gone(t, along, out _);
                float down = -Vector3.Dot(gone, up);
                if (edge.Grid == 0 ? down > edge.Floor : asks.OverGround(at + gone) < 0f)
                    return t;
                if (down > free && asks.Solid(at + gone))
                    return t;
            }

            return FallsFor;
        }

        // ---- each frame: the drawing thread ---------------------------------------------------------------------------------

        /// <summary>A drop as it is on this frame.</summary>
        internal struct Live
        {
            public Vector3 At;          // from the camera, world axes
            public Vector3 Goes;        // through the world
            public float Size;          // against a drop of rain: what comes off an edge has run together there first, and is larger
            public float Shows;         // 0 to 1
            public float Ago, Left;     // seconds since it let go, and until it lands (these and its own number: for the checks)
            public ulong Own;
        }

        internal static readonly Live[] Lives = new Live[LiveMost];
        internal static int LivesNow, PointsNow;
        internal static Found FoundNow => Volatile.Read(ref _found);

        private static double _clock;
        private static Vector3 _goes;
        private static volatile bool _known;
        private static float _soak;
        private static int _turn;
        private static readonly float[] Was = new float[64];        // how wet it was, each tenth of a second back: a drop goes by how wet it was when it let go
        private static double _wasAt;
        private static int _wasNow;

        private const float WetsIn = 10f, DriesIn = 110f;           // seconds to go two thirds of the way

        /// <summary>
        /// One frame on: how wet things are. `rain`: how hard it rains on them, 0 to 1 of the heaviest; `lies`: how wet the ground lies there, for the first frame there is;
        /// `thaws`: whether water runs (not in frost). `goes`: the way the rain falls through the world, metres a second east, north and up.
        /// </summary>
        internal static void Weather(float rain, float lies, bool thaws, Vector3 goes, float seconds)
        {
            rain = MathHelper.Clamp(rain, 0f, 1f);
            if (!_known)
            {
                _known = true;
                _soak = Math.Max(rain, MathHelper.Clamp(lies, 0f, 1f) * 0.25f);
                _goes = goes;
                for (int n = 0; n < Was.Length; n++)
                    Was[n] = Amount(_soak);
            }

            _soak += (rain - _soak) * (1f - (float)Math.Exp(-seconds / (rain > _soak ? WetsIn : DriesIn)));

            // (The wind as it comes over a second and a half. All the drops in the air go by the one that blows now, as if it had blown since they let go.)
            _goes += (goes - _goes) * (1f - (float)Math.Exp(-seconds / 1.5f));
            _clock += seconds;
            float now = thaws ? Amount(_soak) : 0f, most = now;
            while (_clock - _wasAt >= 0.1)
            {
                _wasAt = _clock - _wasAt > 10.0 ? _clock : _wasAt + 0.1;
                _wasNow = (_wasNow + 1) & 63;
                Was[_wasNow] = now;
            }

            foreach (float was in Was)
                most = Math.Max(most, was);
            Wet = most;
        }

        // How much of all the dripping there can be there is, for how wet it is: light rain makes an edge drip well already.
        private static float Amount(float soak)
        {
            return soak < 0.004f ? 0f : (float)Math.Pow(soak, 0.6);
        }

        private static float WetAgo(float seconds)
        {
            int back = Math.Max((int)(seconds * 10f), 0);
            return back > 63 ? 0f : Was[(_wasNow - back) & 63];
        }

        /// <summary>For the checks and the pictures: as if it had been that wet for long, at a time of the clock.</summary>
        internal static void Put(Found found, float wet, Vector3 goes, double clock)
        {
            Volatile.Write(ref _found, found);
            _known = true;
            _soak = wet;
            _goes = goes;
            _clock = _wasAt = clock;
            for (int n = 0; n < Was.Length; n++)
                Was[n] = Amount(wet);
            Wet = Amount(wet);
        }

        /// <summary>
        /// The drops of this frame that are in sight, into Lives. `east`, `north`, `up`: the world's ways at the camera; `right`, `over`, `ahead`: the camera's, with the
        /// tangents of half its field of view. Says how many there are.
        /// </summary>
        internal static int Drop(FallShadow.State state, Vector3 east, Vector3 north, Vector3 up, Vector3 right, Vector3 over, Vector3 ahead, Vector2 lens)
        {
            LivesNow = PointsNow = ShakenNow = SpentNow = 0;
            Found found = Volatile.Read(ref _found);
            Edge[] edges = found.Edges;
            if (edges.Length == 0 || Wet <= 0f)
                return 0;

            var places = new Places(state);
            Vector3 goes = east * _goes.X + north * _goes.Y + up * _goes.Z;
            Fall fall = Fall.Of(goes, up);

            // How long each falls is looked at again in turn, all of them in a second or so: the wind turns, and things are driven under them.
            if ((++_turn & 3) == 0)
            {
                FallShadow.Asker asks = FallShadow.Ask(state, MatrixD.CreateTranslation(state.CameraThen), FallShadow.Straight);
                int each = edges.Length / 16 + 1, first = (_turn >> 2 & 15) * each;
                for (int n = first; n < first + each && n < edges.Length; n++)
                    found.Lands[n] = LandsAfter(edges[n], ref places, asks, goes);
            }

            float sideX = (float)Math.Sqrt(1f + lens.X * lens.X), sideY = (float)Math.Sqrt(1f + lens.Y * lens.Y);
            for (int n = 0; n < edges.Length && LivesNow < LiveMost; n++)
            {
                ref Edge edge = ref edges[n];
                float rank = Share(Chance(edge.Seed, 11u, 0u, 0u));
                if (rank >= Wet || !places.Of(edge, out Vector3 at, out Vector3 along))
                    continue;
                float away = at.Length(), lands = found.Lands[n];
                if (away > Reach || !edge.Sure && away < SureWithin || lands <= 0f)
                    continue;

                // All of its way behind the camera, or past one side of the picture? (A straight line from the edge to where it lands, and a metre round it.)
                if (Past(at, at + fall.Gone(lands, along, out _), right, over, ahead, lens.X, lens.Y, sideX, sideY))
                    continue;

                PointsNow++;
                float fades = MathHelper.Clamp((1f - away / Reach) * 4f, 0f, 1f);
                int air = _shakes && along.LengthSquared() < GoesAlong * GoesAlong ? AirAt(state.CameraThen + at, lands) : -1;
                float every = 0.4f + 1f * Share(Chance(edge.Seed, 12u, 0u, 0u));
                float phase = Share(Chance(edge.Seed, 13u, 0u, 0u));
                double turns = _clock / every + phase;
                long from = (long)Math.Floor(turns - lands / every) - 1, to = (long)Math.Floor(turns + HangsFor / every);
                for (long k = from; k <= to && LivesNow < LiveMost; k++)
                {
                    // Each in its turn, and up to half of one later. In light rain, and as things dry, some turns go by with none.
                    uint its = Chance(edge.Seed, (uint)k, (uint)(k >> 32), 14u);
                    float ago = (float)((turns - k) * every) - 0.5f * every * Share(its);
                    if (ago >= lands || ago < -HangsFor)
                        continue;
                    float wet = WetAgo(ago);
                    if (rank >= wet || Share(Chance(its, 15u, 0u, 0u)) > 0.35f + 0.65f * wet)
                        continue;
                    if (air >= 0 && Spent(air, (k - (double)phase) * every + 0.5 * every * Share(its), its))
                        continue;
                    var live = new Live { Size = 1.5f + 0.7f * Share(Chance(its, 16u, 0u, 0u)), Shows = fades, Ago = ago, Left = lands - ago, Own = (ulong)edge.Seed << 32 | (uint)k << 1 };
                    if (ago < 0f)
                    {
                        // Still on the edge, growing.
                        if (away > HangsWithin)
                            continue;
                        float grown = 1f + ago / HangsFor;
                        live.At = at - up * (0.006f * grown);
                        live.Goes = along;
                        live.Size *= 0.25f + 0.75f * grown * grown;
                        live.Shows *= Math.Min(grown * 2f, 1f) * MathHelper.Clamp((HangsWithin - away) * 0.3f, 0f, 1f);
                    }
                    else
                        live.At = at + fall.Gone(ago, along, out live.Goes) - along * ago;      // (the edge itself has gone on since: it let go where that was then)
                    if (Vector3.Dot(live.At, ahead) > 0.15f)
                        Lives[LivesNow++] = live;
                }

                if (air >= 0)
                    ShakenOff(air, edge.Seed, rank, lands, fades, at, along, up, ahead, fall);
            }

            return LivesNow;
        }

        private static bool Past(Vector3 a, Vector3 b, Vector3 right, Vector3 over, Vector3 ahead, float lensX, float lensY, float sideX, float sideY)
        {
            float az = Vector3.Dot(a, ahead), bz = Vector3.Dot(b, ahead);
            if (az < 0f && bz < 0f)
                return true;
            float ax = Vector3.Dot(a, right), bx = Vector3.Dot(b, right), ay = Vector3.Dot(a, over), by = Vector3.Dot(b, over);
            return ax - lensX * az > sideX && bx - lensX * bz > sideX || -ax - lensX * az > sideX && -bx - lensX * bz > sideX
                || ay - lensY * az > sideY && by - lensY * bz > sideY || -ay - lensY * az > sideY && -by - lensY * bz > sideY;
        }
    }
}
