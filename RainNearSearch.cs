using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// How near the open is to a place under cover, by the way the sound has to go: from the listener's cell of a grid's map
    /// of rooms (Scene.cs, ShelterFlood) outward through whatever is not walled off, until cells are met on which the rain falls.
    ///
    /// Every face through which such a cell is met is a piece of an opening. What is kept of it is where it is, the corner
    /// behind which the way there leaves the listener's sight (none, for a face that is seen straight), and how far it is on
    /// from there. So the search is made once for a cell, in slices (Step), and as the listener moves about in it, the pieces
    /// are only weighed again from where the head is (Weigh): nothing goes by the steps of 2.5 metres.
    ///
    /// The weight of a piece that is seen is how much of the sky of the listener it fills (its solid angle, over the half of
    /// all directions): one over its way squared, but right near by as well, where that has no end; standing in the mouth of
    /// a hangar comes to one. Rooms of steel throw sound about, so it is let fall off more slowly far in (Echo). Round a
    /// corner half is lost, and more of the treble.
    ///
    /// No game types in here, so that it can be tested without the game. No memory is made after the start.
    /// </summary>
    internal sealed class RainNearSearch
    {
        internal const float Far = 36f;             // metres of way that are looked along
        private const float Fades = 10f;            // metres before that over which an opening is let go of, so that none drops out at a step
        internal const float Echo = 20f;            // metres after which what the walls throw back is as loud as what comes straight
        internal const float Corner = 0.5f;         // of the power, left after a corner
        internal const float CornerClear = 0.55f;   // and of the clearness
        internal const float ClearFar = 25f;        // metres in which the clearness falls to a third
        internal const int MostCells = 4000, MostFaces = 1024;
        private const int Reach = 15, Side = 32, All = Side * Side * Side;

        private struct Face
        {
            public Vector3 At, Leaves;      // cells of the map, counted from the middle of the cell at the box's low corner
            public float Rest;              // cells, from Leaves on to the face
            public byte Way, Bends;         // which of Ways one goes out by
        }

        // What each cell keeps of its search. Counted from the start, in a box of 32 cells a side.
        private readonly int[] _seen = new int[All];
        private readonly short[] _anchor = new short[All], _leaves = new short[All];
        private readonly float[] _path = new float[All];
        private readonly byte[] _bends = new byte[All];
        private readonly short[] _queue = new short[MostCells];
        // The walls of the cells round about, kept from one search to the next (a cell's place in here comes round again every 32).
        private readonly byte[] _walls = new byte[All];
        private readonly int[] _wallsOf = new int[All], _wallsWhen = new int[All];
        private int _search, _version = 1, _head, _tail, _count;
        private Face[] _found = new Face[MostFaces], _faces = new Face[MostFaces];
        private int _faceCount;

        private byte[] _map;
        private Vector3I _dims, _start;
        private float _cell, _farCells;
        private int _up;
        private bool _shut;
        private Func<Vector3I, byte> _wallsAt;

        internal static readonly Vector3I[] Ways =
        {
            new Vector3I(1, 0, 0), new Vector3I(-1, 0, 0), new Vector3I(0, 1, 0), new Vector3I(0, -1, 0), new Vector3I(0, 0, 1), new Vector3I(0, 0, -1),
        };

        internal bool Running { get; private set; }
        /// <summary>There is a finished search to weigh.</summary>
        internal bool Ready { get; private set; }
        internal int Faces => _count;
        internal int Cells { get; private set; }

        /// <summary>The roof over the start that the rain falls on: metres up to its top (below 0: none known), and how many decks there are on the way, the roof one of them.</summary>
        internal float RoofUp { get; private set; } = -1f;
        internal int Decks { get; private set; }

        // The ground, where it may stand higher than an opening of the map (which knows nothing of rock): nine heights round a place, along up.
        internal readonly float[] Ground = new float[9];
        internal Vector3 GroundAt, GroundA, GroundB, GroundUp;      // cells; the two ways across and up, of length one
        internal float GroundStep;                                  // cells between two of the heights; 0: nothing known of the ground

        /// <summary>The walls kept are of another state of the grid than now: they are asked for again.</summary>
        internal void Forget() => _version++;

        internal void Drop()
        {
            Running = Ready = false;
            _count = 0;
            RoofUp = -1f;
            Decks = 0;
            _map = null;
        }

        /// <summary>
        /// map: 0 where the rain falls, else roofed or closed off (ShelterFlood). start: the listener's cell in it. up: which of
        /// Ways is up. shut: a sealed room, only the roof is looked for. walls: which of the six sides of a cell its own block closes, a bit for each of Ways.
        /// </summary>
        internal void Begin(byte[] map, Vector3I dims, Vector3I start, float cell, int up, bool shut, Func<Vector3I, byte> walls)
        {
            _map = map;
            _dims = dims;
            _start = start;
            _cell = cell;
            _farCells = Far / cell;
            _up = up;
            _shut = shut;
            _wallsAt = walls;
            _search++;
            _head = _tail = _faceCount = 0;
            int at = Pack(0, 0, 0);
            _seen[at] = _search;
            _anchor[at] = _leaves[at] = (short)at;
            _path[at] = 0f;
            _bends[at] = 0;
            _queue[_tail++] = (short)at;
            Running = true;
        }

        private static int Pack(int x, int y, int z) => (x + 16) | (y + 16) << 5 | (z + 16) << 10;
        private static Vector3I Unpack(int at) => new Vector3I((at & 31) - 16, ((at >> 5) & 31) - 16, (at >> 10) - 16);

        private bool Inside(Vector3I c) => c.X >= 0 && c.Y >= 0 && c.Z >= 0 && c.X < _dims.X && c.Y < _dims.Y && c.Z < _dims.Z;
        private bool Open(Vector3I c) => !Inside(c) || _map[c.X + _dims.X * (c.Y + _dims.Y * c.Z)] == 0;     // (outside the box there is nothing of the grid)

        private byte Walls(Vector3I c)
        {
            int at = (c.X & 31) | (c.Y & 31) << 5 | (c.Z & 31) << 10;
            int which = c.X + 1024 * (c.Y + 1024 * c.Z);
            if (_wallsWhen[at] != _version || _wallsOf[at] != which)
            {
                _walls[at] = Inside(c) ? _wallsAt(c) : (byte)0;
                _wallsOf[at] = which;
                _wallsWhen[at] = _version;
            }
            return _walls[at];
        }

        private bool Blocked(Vector3I c, int way) => (Walls(c) >> way & 1) != 0 || (Walls(c + Ways[way]) >> (way ^ 1) & 1) != 0;

        // Whether one sees from the middle of one cell to that of another.
        private bool Sees(Vector3I from, Vector3I to)
        {
            Vector3I d = to - from, c = from;
            int ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z);
            int wx = d.X > 0 ? 0 : 1, wy = d.Y > 0 ? 2 : 3, wz = d.Z > 0 ? 4 : 5;
            // (The next wall of cells across an axis is met after (2n + 1) / 2a of the way: compared without dividing.)
            int nx = 1, ny = 1, nz = 1;
            const int never = int.MaxValue;
            while (c != to)
            {
                int tx = nx < 2 * ax ? nx * Math.Max(ay, 1) * Math.Max(az, 1) : never;
                int ty = ny < 2 * ay ? ny * Math.Max(ax, 1) * Math.Max(az, 1) : never;
                int tz = nz < 2 * az ? nz * Math.Max(ax, 1) * Math.Max(ay, 1) : never;
                int least = Math.Min(tx, Math.Min(ty, tz));
                bool x = tx == least, y = ty == least, z = tz == least;
                int one = x ? wx : y ? wy : wz, two = x ? (y ? wy : z ? wz : -1) : y && z ? wz : -1;
                if (two < 0)
                {
                    if (Blocked(c, one))
                        return false;
                }
                else if ((Blocked(c, one) || Blocked(c + Ways[one], two)) && (Blocked(c, two) || Blocked(c + Ways[two], one)))
                    return false;       // (through an edge between cells: by either side of it)
                c += Ways[one];
                if (two >= 0)
                    c += Ways[two];
                if (one == wx) nx += 2;
                if (one == wy || two == wy) ny += 2;
                if (one == wz || two == wz) nz += 2;
            }
            return true;
        }

        private bool UnderGround(Vector3 at)
        {
            if (!(GroundStep > 0f))
                return false;
            Vector3 off = at - GroundAt;
            float u = MathHelper.Clamp(Vector3.Dot(off, GroundA) / GroundStep + 1f, 0f, 1.999f), v = MathHelper.Clamp(Vector3.Dot(off, GroundB) / GroundStep + 1f, 0f, 1.999f);
            int i = (int)u, j = (int)v;
            u -= i;
            v -= j;
            float high = MathHelper.Lerp(MathHelper.Lerp(Ground[i + 3 * j], Ground[i + 1 + 3 * j], u), MathHelper.Lerp(Ground[i + 3 * j + 3], Ground[i + 4 + 3 * j], u), v);
            return Vector3.Dot(off, GroundUp) < high;
        }

        /// <summary>Goes on for so many Stopwatch ticks at the most (0: to the end). True when it is finished.</summary>
        internal bool Step(long budget)
        {
            if (!Running)
                return true;
            long began = Stopwatch.GetTimestamp();
            int looked = 0;
            while (_head < _tail && !_shut)
            {
                int at = _queue[_head++];
                Vector3I from = Unpack(at), cell = _start + from;
                for (int way = 0; way < 6; way++)
                {
                    Vector3I rel = from + Ways[way], next = cell + Ways[way];
                    if (Math.Abs(rel.X) > Reach || Math.Abs(rel.Y) > Reach || Math.Abs(rel.Z) > Reach)
                        continue;
                    int to = Pack(rel.X, rel.Y, rel.Z);
                    if (_seen[to] == _search || Blocked(cell, way))
                        continue;
                    if (Open(next))
                    {
                        Opens(at, from, way);
                        continue;
                    }
                    if (_tail >= MostCells)
                        continue;
                    Comes(at, from, to, rel);
                }
                if (budget > 0 && (++looked & 3) == 0 && Stopwatch.GetTimestamp() - began > budget)
                    return false;
            }
            Roof();
            Cells = _tail;
            Face[] was = _faces;
            _faces = _found;
            _found = was;
            _count = _faceCount;
            Running = false;
            Ready = true;
            return true;
        }

        // A cell is come to for the first time: seen from the start, or from the corner its neighbour is seen from, or the neighbour is a corner itself.
        private void Comes(int at, Vector3I from, int to, Vector3I rel)
        {
            int corner = Pack(0, 0, 0);
            if (!Sees(_start, _start + rel))
            {
                corner = _anchor[at];
                if (corner == Pack(0, 0, 0) || !Sees(_start + Unpack(corner), _start + rel))
                    corner = at;
            }
            float path = _path[corner] + ((Vector3)(rel - Unpack(corner))).Length();
            if (path > _farCells)
                return;
            _seen[to] = _search;
            _anchor[to] = (short)corner;
            _path[to] = path;
            bool straight = corner == Pack(0, 0, 0);
            _bends[to] = (byte)(straight ? 0 : Math.Min(_bends[corner] + 1, 9));
            _leaves[to] = straight ? (short)to : _leaves[corner];
            _queue[_tail++] = (short)to;
        }

        private void Opens(int at, Vector3I from, int way)
        {
            if (_faceCount >= MostFaces)
                return;
            Vector3 face = (Vector3)from + (Vector3)Ways[way] * 0.5f;
            if (UnderGround((Vector3)_start + face + (Vector3)Ways[way] * 0.5f))
                return;
            int corner = _anchor[at];
            bool straight = corner == Pack(0, 0, 0);
            Vector3 leaves = straight ? face : (Vector3)Unpack(_leaves[corner]);
            float path = _path[corner] + (face - (Vector3)Unpack(corner)).Length();
            if (path > _farCells)
                return;
            _found[_faceCount++] = new Face
            {
                At = (Vector3)_start + face, Leaves = (Vector3)_start + leaves, Rest = straight ? 0f : Math.Max(path - leaves.Length(), 0f),
                Way = (byte)way, Bends = _bends[at]
            };
        }

        // Straight up from the start to the first cell on which the rain falls.
        private void Roof()
        {
            RoofUp = -1f;
            Decks = 0;
            Vector3I cell = _start;
            bool was = false;
            for (int n = 0; n < Reach; n++)
            {
                bool shut = Blocked(cell, _up);
                if (shut && !was)
                    Decks++;
                was = shut;
                cell += Ways[_up];
                if (!Open(cell))
                    continue;
                if (UnderGround((Vector3)cell))
                    return;
                RoofUp = (n + 0.5f) * _cell;
                Decks = Math.Max(Decks, 1);
                return;
            }
        }

        /// <summary>
        /// The pieces weighed from where the head is (cells of the map, as Face.At). open: how open the place is, 1 in the
        /// mouth of an opening, 0 far from any. clear: how little of the treble is lost on the way. towards: the way it comes
        /// from, in the grid's own axes, as long as it is sure. nearest: metres of the shortest way (Far for none).
        /// </summary>
        internal void Weigh(Vector3 head, out float open, out float clear, out Vector3 towards, out float nearest)
        {
            float sum = 0f, kept = 0f, least = Far;
            Vector3 way = Vector3.Zero;
            for (int i = 0; i < _count; i++)
            {
                ref Face face = ref _faces[i];
                Vector3 to = face.Leaves - head;
                float straight = to.Length(), path = straight + face.Rest, weight, clears;
                int axis = face.Way >> 1;
                if (face.Bends != 0)
                    weight = 0.5f / Math.Max(path * path, 0.25f);
                else if (straight < 2.5f)
                {
                    // (Near by it is no point: it fills as much of the sky as it does, and its middle is the way through it.)
                    weight = Square(to, axis);
                    to += (Vector3)Ways[face.Way] * 0.5f;
                    straight = to.Length() * (1f + weight / MathHelper.TwoPi);
                }
                else
                    weight = Math.Abs(axis == 0 ? to.X : axis == 1 ? to.Y : to.Z) / (straight * straight * straight);
                float metres = path * _cell;
                weight *= (1f + metres / Echo) * MathHelper.Clamp((Far - metres) / Fades, 0f, 1f);
                clears = (float)Math.Exp(-metres / ClearFar);
                for (int n = 0; n < face.Bends; n++)
                {
                    weight *= Corner;
                    clears *= CornerClear;
                }
                sum += weight;
                kept += weight * clears;
                if (straight > 0.01f)
                    way += to * (weight / straight);
                least = Math.Min(least, metres);
            }
            open = Math.Min(sum / MathHelper.TwoPi, 1f);
            clear = sum > 0f ? kept / sum : 0f;
            towards = sum > 0f ? way / sum : Vector3.Zero;
            nearest = least;
        }

        // The solid angle of a square of side 1 about `to`, across an axis: exact, so that it comes to half of all directions where one stands in it.
        private static float Square(Vector3 to, int axis)
        {
            float a = axis == 0 ? to.Y : to.X, b = axis == 2 ? to.Y : to.Z, h = Math.Max(Math.Abs(axis == 0 ? to.X : axis == 1 ? to.Y : to.Z), 1e-3f);
            return Math.Abs(Quarter(a + 0.5f, b + 0.5f, h) - Quarter(a - 0.5f, b + 0.5f, h) - Quarter(a + 0.5f, b - 0.5f, h) + Quarter(a - 0.5f, b - 0.5f, h));
        }

        private static float Quarter(float a, float b, float h) => (float)Math.Atan(a * b / (h * Math.Sqrt(a * a + b * b + h * h)));
    }
}
