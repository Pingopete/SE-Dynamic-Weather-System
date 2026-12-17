using System;
using System.Collections.Generic;
using VRageMath;

namespace WeatherSurfaces
{
    // Where water comes off an edge: the lower edges of whatever keeps the rain off, found in what is known already of the shadow of the fall. No
    // pass of its own looks for them: the parts of the blocks (RainStops' cells, in FallShadow.State) have their edges in them, and of the ground
    // RainTops finds the lips of rock as it makes its map of what stands straight over each place.
    internal static partial class EdgeDrips
    {
        /// <summary>One place that water drips from.</summary>
        internal struct Edge
        {
            public long Grid;           // the grid it is on (an entity id), 0 for rock
            public Vector3D At;         // in that grid's own metres, or in the world for rock
            public Vector3 Out;         // the way out over the edge, length 1, in the same frame
            public float Part;          // how large a piece of the edge it stands for, metres: the true edge is no further from At than that
            public float Floor;         // metres straight down to the ground under it, or FloorNone if that is not known
            public uint Seed;           // its own number, the same each time it is found
            public bool Sure;           // the very face of it is known (EdgeDrips.Face.cs), or looking for that came to nothing
        }

        public const float FloorNone = 1000f;
        internal const float Reach = 60f;                       // metres round the camera that edges are looked for in
        internal const float FallsFree = 1.1f;                  // an edge with something closer under it than this drips on nothing worth seeing
        private const float Apart = 0.6f;                       // metres of edge to one that drips, with the setting at 1
        private const float Along = 0.09f;                      // an edge that looks uphill by more than this (a sine) has its water go the other way
        internal const int EdgesMost = 1500;

        internal static uint Chance(uint a, uint b, uint c, uint d)
        {
            uint h = a * 0x8DA6B343u ^ b * 0xD8163841u ^ c * 0xCB1AB31Fu ^ d * 0x165667B1u;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            h *= 0x297A2D39u;
            return h ^ (h >> 15);
        }

        internal static float Share(uint seed)
        {
            return (seed >> 8) * (1f / 16777216f);
        }

        // How much of an edge so far off drips: all that the setting asks for within twenty metres, and fewer further off, where single drops are not told apart.
        private static float Keeps(float metres, float many, float away)
        {
            return metres / Apart * many * Math.Min(1f, 20f / Math.Max(away, 1f));
        }

        /// <summary>The edges round the camera of a state of the shadow: `lips`, those of rock, as RainTops has them. Any thread; nothing of the game is asked.</summary>
        internal static List<Edge> Find(FallShadow.State state, RainTops.Lip[] lips, Vector3 up, float many)
        {
            var found = new List<Edge>();
            if (many <= 0f)
                return found;

            // What stands straight over a place, and how high it is over the ground: in the world's axes, from where the camera was as the grids were taken.
            FallShadow.Asker over = FallShadow.Ask(state, MatrixD.CreateTranslation(state.CameraThen), FallShadow.Straight);
            for (int n = 0; n < state.Count && state.Blocks != null; n++)
                OfGrid(state, n, over, up, many, found);
            if (lips != null)
            {
                foreach (RainTops.Lip lip in lips)
                {
                    var from = (Vector3)(lip.At - state.CameraThen);
                    float away = from.Length();
                    float keeps = Keeps(lip.Part, many, away);
                    if (away > Reach || Share(Own(lip.Seed, 0)) > keeps || over.Solid(from) || over.PastBlocks(from + lip.Out * 0.3f) < 0.5f)
                        continue;
                    Vector3 along = Vector3.Cross(lip.Out, up);
                    for (int more = 0; more < PartMost; more++)
                    {
                        uint seed = Own(lip.Seed, more);
                        if (Share(seed) <= keeps - more)
                            found.Add(new Edge { At = lip.At + (Vector3D)along * ((Share(Chance(seed, 3u, 1u, 4u)) - 0.5) * lip.Part), Out = lip.Out, Floor = lip.Floor, Seed = seed, Sure = true });
                    }
                }
            }

            // (More than there is room for: the furthest are left out.)
            if (found.Count > EdgesMost)
            {
                var far = new Dictionary<long, MatrixD>();
                for (int n = 0; n < state.Count; n++)
                    far[state.Grids[n].Id] = MatrixD.Invert(state.Grids[n].WorldInv);
                Func<Edge, double> away = edge => Vector3D.DistanceSquared(edge.Grid == 0 ? edge.At : Vector3D.Transform(edge.At, far[edge.Grid]), state.CameraThen);
                found.Sort((one, two) => away(one).CompareTo(away(two)));
                found.RemoveRange(EdgesMost, found.Count - EdgesMost);
            }

            return found;
        }

        // The numbers of the points of one piece of an edge: as a rule there is one at the most, and with the setting high there are some.
        private const int PartMost = 5;

        private static uint Own(uint seed, int more)
        {
            return Chance(seed, (uint)more, 77u, 5u);
        }

        // The parts of one grid: six tenths of a metre each way of a large one, or an eighth of a metre of a small one.
        private static void OfGrid(FallShadow.State state, int which, FallShadow.Asker over, Vector3 up, float many, List<Edge> found)
        {
            FallShadow.Grid grid = state.Grids[which];
            if (grid.Velocity.LengthSquared() > GoesMost * GoesMost)
                return;
            ulong[] cells = state.Blocks.Cells;
            int wide = state.Blocks.X, tall = state.Blocks.Y;
            float size = (float)grid.Size, part = size * 0.25f;
            var dims = new Vector3I(grid.Dims.X * 4, grid.Dims.Y * 4, grid.Dims.Z * 4);

            // Which of its own ways is nearest to down, and the four that go along.
            var down = (Vector3)Vector3D.TransformNormal(-(Vector3D)up, grid.WorldInv);
            int axis = Math.Abs(down.X) > Math.Abs(down.Y) ? (Math.Abs(down.X) > Math.Abs(down.Z) ? 0 : 2) : Math.Abs(down.Y) > Math.Abs(down.Z) ? 1 : 2;
            Vector3I falls = Vector3I.Zero;
            falls[axis] = down.GetDim(axis) > 0f ? 1 : -1;
            var sides = new Vector3I[4];
            int sidesNow = 0;
            for (int a = 0; a < 3; a++)
            {
                if (a == axis)
                    continue;
                for (int s = -1; s <= 1; s += 2)
                {
                    Vector3I side = Vector3I.Zero;
                    side[a] = s;
                    if (Vector3.Dot((Vector3)side, down) > -Along)
                        sides[sidesNow++] = side;
                }
            }

            Func<Vector3I, int> level = p =>
            {
                if (p.X < 0 || p.Y < 0 || p.Z < 0 || p.X >= dims.X || p.Y >= dims.Y || p.Z >= dims.Z)
                    return 0;
                int cell = (p.X >> 2) + grid.AtX + wide * ((p.Y >> 2) + tall * (p.Z >> 2)), at = (p.X & 3) + ((p.Y & 3) << 2) + ((p.Z & 3) << 4);
                return (int)(cells[2 * cell + (at >> 5)] >> ((at & 31) * 2)) & 3;
            };

            // The cells within reach of the camera. (Of a small grid only those near by: its edges are short and its parts many.)
            MatrixD world = MatrixD.Invert(grid.WorldInv);
            float reach = size < 1f ? Reach * 0.5f : Reach;
            Vector3D here = Vector3D.Transform(state.CameraThen, grid.WorldInv) / size + 0.5 - (Vector3D)(Vector3)grid.Min;
            int free = Math.Max((int)Math.Ceiling(FallsFree / part), 1);
            uint seedOf = (uint)grid.Id ^ (uint)(grid.Id >> 32);
            Vector3I low = Vector3I.Max(Vector3I.Floor(here - reach / size), Vector3I.Zero), high = Vector3I.Min(Vector3I.Floor(here + reach / size), grid.Dims - 1);
            for (int cz = low.Z; cz <= high.Z; cz++)
            for (int cy = low.Y; cy <= high.Y; cy++)
            for (int cx = low.X; cx <= high.X; cx++)
            {
                int cell = 2 * (cx + grid.AtX + wide * (cy + tall * cz));
                if ((cells[cell] | cells[cell + 1]) == 0)
                    continue;
                for (int q = 0; q < 64; q++)
                {
                    var p = new Vector3I(cx * 4 + (q & 3), cy * 4 + (q >> 2 & 3), cz * 4 + (q >> 4));
                    if (level(p) < 2 || level(p + falls) != 0)
                        continue;
                    for (int s = 0; s < sidesNow; s++)
                    {
                        // Open beside it, and beside and under: its outer edge. And open under what is behind it: else the water runs on down there.
                        Vector3I side = sides[s];
                        if (level(p + side) != 0 || level(p + side + falls) != 0 || level(p - side + falls) != 0)
                            continue;

                        // Nor where the next part along the edge is lower: the water runs on along it, down the side of a sloping roof to its foot.
                        Vector3I next = new Vector3I(side.Y * falls.Z - side.Z * falls.Y, side.Z * falls.X - side.X * falls.Z, side.X * falls.Y - side.Y * falls.X);
                        if (level(p + next + falls) >= 2 || level(p - next + falls) >= 2)
                            continue;

                        // (Its number goes by its place in the grid, not in the piece of it that is known just now.)
                        Vector3I its = p + grid.Min * 4;
                        uint seed = Chance(seedOf, (uint)its.X, (uint)its.Y, (uint)its.Z ^ (uint)(side.X * 9 + side.Y * 3 + side.Z + 16) << 24);
                        Vector3 local = (((Vector3)p + 0.5f) * 0.25f - 0.5f + (Vector3)grid.Min) * size;
                        var from = (Vector3)(Vector3D.Transform((Vector3D)local, world) - state.CameraThen);
                        float away = from.Length();
                        float keeps = Keeps(part, many, away);
                        if (away > reach || Share(Own(seed, 0)) > keeps)
                            continue;

                        bool clear = true;
                        for (int k = 2; k <= free && clear; k++)
                            clear = level(p + falls * k) == 0 && level(p + side + falls * k) == 0;
                        if (!clear)
                            continue;

                        // Does it rain on it? The top of the solid this is the foot of has the open sky over it, and so has the air beside it: here the dry place ends.
                        Vector3I top = p - falls;
                        for (int k = 0; k < 400 && level(top) >= 2; k++)
                            top -= falls;
                        Vector3 steps = (Vector3)(top - p) * part, beside = (Vector3)side * part;
                        if (over.Reaches(from + (Vector3)Vector3D.TransformNormal((Vector3D)steps, world)) < 0.5f || over.Reaches(from + (Vector3)Vector3D.TransformNormal((Vector3D)beside, world)) < 0.5f)
                            continue;

                        // Somewhere along its own piece of the edge, at the foot of its outer side.
                        Vector3 along = (Vector3)next;
                        Vector3 at = local + (Vector3)side * (part * 0.5f + 0.01f) + (Vector3)falls * (part * 0.5f);

                        // (A wall that stands on the ground has an edge at its foot, with nothing solid of a block under it.)
                        float floor = over.OverGround((Vector3)(Vector3D.Transform((Vector3D)at, world) - state.CameraThen));
                        if (floor < FallsFree)
                            continue;
                        for (int more = 0; more < PartMost; more++)
                        {
                            uint own = Own(seed, more);
                            if (Share(own) <= keeps - more)
                                found.Add(new Edge { Grid = grid.Id, At = at + along * ((Share(Chance(own, 3u, 1u, 4u)) - 0.5f) * part), Out = (Vector3)side, Part = part, Seed = own, Floor = floor });
                        }

                        break;      // (a corner drips once)
                    }
                }
            }
        }
    }
}
