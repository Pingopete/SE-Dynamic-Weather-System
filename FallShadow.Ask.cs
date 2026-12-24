using System;
using VRageMath;

namespace WeatherSurfaces
{
    // The shared shadow asked on the processor. The same sums as in Shaders\FallShadow.hlsl, and held against the plain
    // truth beside them by tools\shelter-check.ps1: the two are to be kept alike.
    internal static partial class FallShadow
    {
        private static readonly object AskGate = new object();
        private static State _said;                 // a copy of what was last handed over, made when the first one asks

        internal static State Said
        {
            get
            {
                lock (AskGate)
                    return _said ?? (_said = Mine.Copy());
            }
        }

        /// <summary>
        /// Gets ready to ask about many places. `toWorld`: the frame the places will be counted in (a grid's own WorldMatrix,
        /// for places in its own metres). `way`: which way of falling. `own`: the entity id of that grid (nought: none); a place
        /// in its own metres is then asked of that grid's blocks straight, however fast it goes and whatever moment `toWorld` is of.
        /// From any thread. What comes back never changes: it may be kept for an update or so, and asked from several threads at once.
        /// </summary>
        public static Asker Ask(in MatrixD toWorld, int way, long own = 0)
        {
            return new Asker(Said, toWorld, way, own);
        }

        /// <summary>For the checks outside the game: the same, of a state of their own.</summary>
        internal static Asker Ask(State state, in MatrixD toWorld, int way, long own = 0)
        {
            return new Asker(state, toWorld, way, own);
        }

        /// <summary>Ready to say how much of what falls reaches a place. All places and normals are in the frame it was made for, metres.</summary>
        internal sealed class Asker
        {
            private struct One
            {
                public Vector4 X, Y, Z;             // a place into this grid's cells
                public Vector3 Box, Up;             // how many cells it is each way; back up the fall, in its cells, the longest of the three 1
                public Vector3 Past;                // how the fall comes past it, in the frame asked in
                public int AtX, LastX, LastY, LastZ;
                public uint[] Paths;
                public long Id;
            }

            private struct Map
            {
                public float[] High;
                public Vector4 X, Y, Z;
                public float Place;
            }

            private readonly One[] _grids;
            private readonly ulong[] _cells;
            private readonly int _wide, _tall;
            private readonly Map _fine, _coarse;

            /// <summary>How the fall goes past the frame asked in, metres a second: past the grid itself, if it is one of those known here, and through the world if not.</summary>
            public readonly Vector3 Goes;

            /// <summary>False: nothing is known to stand anywhere, and every place in the air gets all of it.</summary>
            public readonly bool Any;

            /// <summary>Whether the blocks of the grid asked in are known here: the first second or so beside a grid they are not yet.</summary>
            public readonly bool OwnKnown;

            internal Asker(State state, in MatrixD toWorld, int way, long own)
            {
                Vector3 world = state.Goes[way];
                Goes = Into(world, toWorld);
                _grids = state.Blocks == null || state.Count == 0 ? Array.Empty<One>() : new One[state.Count];
                if (_grids.Length > 0)
                {
                    _cells = state.Blocks.Cells;
                    _wide = state.Blocks.X;
                    _tall = state.Blocks.Y;
                }

                for (int n = 0; n < _grids.Length; n++)
                {
                    ref Grid grid = ref state.Grids[n];
                    ref One one = ref _grids[n];
                    bool its = own != 0 && grid.Id == own;
                    LayGrid(its ? MatrixD.Identity : toWorld * grid.WorldInv, grid, out one.X, out one.Y, out one.Z);
                    one.Box = new Vector3(grid.Dims.X, grid.Dims.Y, grid.Dims.Z);
                    one.AtX = grid.AtX;
                    one.Paths = grid.Paths;
                    one.Id = grid.Id;
                    one.LastX = grid.Dims.X - 1;
                    one.LastY = grid.Dims.Y - 1;
                    one.LastZ = grid.Dims.Z - 1;
                    Vector3 past = world - grid.Velocity, local = (Vector3)Vector3D.TransformNormal((Vector3D)past, grid.WorldInv), up = -local;
                    float most = up.AbsMax();
                    one.Up = most < 1e-6f ? Vector3.Zero : up / most;
                    one.Past = its ? local : Into(past, toWorld);
                    if (its)
                    {
                        Goes = local;
                        OwnKnown = true;
                    }
                }

                if (state.Grounds[way * 2] != null)
                    _fine = Of(state.Grounds[way * 2], toWorld);
                if (state.Grounds[way * 2 + 1] != null)
                    _coarse = Of(state.Grounds[way * 2 + 1], toWorld);
                Any = _grids.Length > 0 || _fine.High != null || _coarse.High != null;
            }

            private static Vector3 Into(Vector3 world, in MatrixD frame)
            {
                return new Vector3((float)(world.X * frame.M11 + world.Y * frame.M12 + world.Z * frame.M13), (float)(world.X * frame.M21 + world.Y * frame.M22 + world.Z * frame.M23), (float)(world.X * frame.M31 + world.Y * frame.M32 + world.Z * frame.M33));
            }

            private static Map Of(Ground made, in MatrixD toWorld)
            {
                var map = new Map { High = made.High, Place = made.Place };
                LayGround(toWorld, made, out map.X, out map.Y, out map.Z);
                return map;
            }

            private static float Row(in Vector4 row, in Vector3 p)
            {
                return row.X * p.X + row.Y * p.Y + row.Z * p.Z + row.W;
            }

            /// <summary>How much of what falls reaches a place in the air, 0 to 1. (FallReaches in the shader.)</summary>
            public float Reaches(Vector3 place)
            {
                if (!Any)
                    return 1f;
                if (!PastGround(place, Vector3.Zero))
                    return 0f;
                float through = 1f;
                for (int n = 0; n < _grids.Length && through > 0f; n++)
                {
                    ref One one = ref _grids[n];
                    through *= 1f - OnLine(one, Row(one.X, place), Row(one.Y, place), Row(one.Z, place));
                }

                return through;
            }

            /// <summary>
            /// How much of it reaches a place on a surface, `normal` its way out (length 1). The face itself does not stand in the way. One that
            /// is turned away from the fall gets none, unless `turned` is true: then only what stands over it counts, and the caller weighs the rest. (FallReachesOn in the shader.)
            /// </summary>
            public float Reaches(Vector3 place, Vector3 normal, bool turned = false)
            {
                if (Any && !PastGround(place, normal))
                    return 0f;
                float through = 1f;
                Vector3 past = Goes;
                bool found = false;
                for (int n = 0; n < _grids.Length && through > 0f; n++)
                {
                    ref One one = ref _grids[n];
                    float x = Row(one.X, place), y = Row(one.Y, place), z = Row(one.Z, place);
                    if (x > -0.4f && y > -0.4f && z > -0.4f && x < one.Box.X + 0.4f && y < one.Box.Y + 0.4f && z < one.Box.Z + 0.4f)
                    {
                        if (!found && !OwnKnown)
                            past = one.Past;
                        found = true;
                        var leaves = new Vector3(one.X.X * normal.X + one.X.Y * normal.Y + one.X.Z * normal.Z, one.Y.X * normal.X + one.Y.Y * normal.Y + one.Y.Z * normal.Z, one.Z.X * normal.X + one.Z.Y * normal.Y + one.Z.Z * normal.Z);
                        leaves.Normalize();
                        x += leaves.X * 0.03125f;
                        y += leaves.Y * 0.03125f;
                        z += leaves.Z * 0.03125f;
                        for (int k = 0; k < 3 && LevelAt(one, x, y, z) > 0; k++)
                        {
                            x += leaves.X * 0.125f;
                            y += leaves.Y * 0.125f;
                            z += leaves.Z * 0.125f;
                        }
                    }

                    through *= 1f - OnLine(one, x, y, z);
                }

                return turned ? through : through * MathHelper.Clamp(-10f * Vector3.Dot(normal, past) / Math.Max(past.Length(), 1e-3f), 0f, 1f);
            }

            /// <summary>Whether a place is inside something solid of a grid (a part of a cell that is more than half taken up).</summary>
            public bool Solid(Vector3 place)
            {
                for (int n = 0; n < _grids.Length; n++)
                {
                    ref One one = ref _grids[n];
                    if (LevelAt(one, Row(one.X, place), Row(one.Y, place), Row(one.Z, place)) >= 2)
                        return true;
                }

                return false;
            }

            /// <summary>How much of it gets past the blocks alone, for a place in the air.</summary>
            public float PastBlocks(Vector3 place)
            {
                float through = 1f;
                for (int n = 0; n < _grids.Length && through > 0f; n++)
                {
                    ref One one = ref _grids[n];
                    through *= 1f - OnLine(one, Row(one.X, place), Row(one.Y, place), Row(one.Z, place));
                }

                return through;
            }

            /// <summary>Whether the blocks of this grid are known here (an entity id).</summary>
            public bool Knows(long id)
            {
                for (int n = 0; n < _grids.Length; n++)
                    if (_grids[n].Id == id)
                        return true;
                return false;
            }

            /// <summary>
            /// The same for something that comes another way: `goes` is how it goes past the frame asked in, metres a second (Goes is how the fall itself does), and what
            /// another grid meets is that with the same turn in it. `further`: it begins a part further out from the face, for lines that go nearly along a
            /// slanting one: that is known here as steps, and such a line would touch them. A face turned away counts like any other. The ground is asked along the fall.
            /// </summary>
            public float ReachesBy(Vector3 place, Vector3 normal, Vector3 goes, bool further)
            {
                if (!Any)
                    return 1f;
                if (!PastGround(place, normal))
                    return 0f;
                Vector3 turn = goes - Goes;
                float through = 1f;
                for (int n = 0; n < _grids.Length && through > 0f; n++)
                {
                    One one = _grids[n];
                    Vector3 up = -(one.Past + turn);
                    one.Up = new Vector3(one.X.X * up.X + one.X.Y * up.Y + one.X.Z * up.Z, one.Y.X * up.X + one.Y.Y * up.Y + one.Y.Z * up.Z, one.Z.X * up.X + one.Z.Y * up.Y + one.Z.Z * up.Z);
                    float most = one.Up.AbsMax();
                    one.Up = most < 1e-6f ? Vector3.Zero : one.Up / most;
                    float x = Row(one.X, place), y = Row(one.Y, place), z = Row(one.Z, place);
                    if (x > -0.4f && y > -0.4f && z > -0.4f && x < one.Box.X + 0.4f && y < one.Box.Y + 0.4f && z < one.Box.Z + 0.4f)
                    {
                        var leaves = new Vector3(one.X.X * normal.X + one.X.Y * normal.Y + one.X.Z * normal.Z, one.Y.X * normal.X + one.Y.Y * normal.Y + one.Y.Z * normal.Z, one.Z.X * normal.X + one.Z.Y * normal.Y + one.Z.Z * normal.Z);
                        leaves.Normalize();
                        x += leaves.X * 0.03125f;
                        y += leaves.Y * 0.03125f;
                        z += leaves.Z * 0.03125f;
                        leaves *= 0.125f;
                        for (int k = 0; k < 3 && LevelAt(one, x, y, z) > 0; k++)
                        {
                            x += leaves.X;
                            y += leaves.Y;
                            z += leaves.Z;
                        }

                        if (further && LevelAt(one, x + leaves.X, y + leaves.Y, z + leaves.Z) == 0)
                        {
                            x += leaves.X;
                            y += leaves.Y;
                            z += leaves.Z;
                        }
                    }

                    through *= 1f - OnLine(one, x, y, z);
                }

                return through;
            }

            /// <summary>How high a place is over the highest ground on its line, metres (for FallShadow.Straight, over or under it), or EdgeDrips.FloorNone where the fine map does not say.</summary>
            public float OverGround(Vector3 place)
            {
                if (_fine.High == null)
                    return EdgeDrips.FloorNone;
                float x = Row(_fine.X, place), y = Row(_fine.Y, place);
                if (!(x >= 0f && y >= 0f && x < RainTops.Side && y < RainTops.Side))
                    return EdgeDrips.FloorNone;
                float high = _fine.High[(int)y * RainTops.Side + (int)x];
                return high <= RainTops.None + 1f ? EdgeDrips.FloorNone : Row(_fine.Z, place) - high - RainTopsMaker.Fine.Sunk;
            }

            /// <summary>Past the ground alone, along the fall. (A way with no map of the ground says yes to everything.)</summary>
            public bool PastGround(in Vector3 place, in Vector3 normal)
            {
                bool past;
                if (_fine.High != null && On(_fine, place, normal, out past))
                    return past;
                return _coarse.High == null || !On(_coarse, place, normal, out past) || past;
            }

            // False: the place is past the sides of this map.
            private static bool On(in Map map, in Vector3 place, in Vector3 normal, out bool past)
            {
                Vector3 p = place + normal * map.Place;
                float x = Row(map.X, p), y = Row(map.Y, p);
                past = true;
                if (!(x >= 0f && y >= 0f && x < RainTops.Side && y < RainTops.Side))
                    return false;
                past = map.High[(int)y * RainTops.Side + (int)x] <= Row(map.Z, p);
                return true;
            }

            private int LevelAt(in One one, float x, float y, float z)
            {
                if (!(x >= 0f && y >= 0f && z >= 0f && x < one.Box.X && y < one.Box.Y && z < one.Box.Z))
                    return 0;
                int cx = (int)x, cy = (int)y, cz = (int)z;
                int part = Held((x - cx) * 4f, 3) + Held((y - cy) * 4f, 3) * 4 + Held((z - cz) * 4f, 3) * 16;
                return (int)(_cells[2 * (cx + one.AtX + _wide * (cy + _tall * cz)) + (part >> 5)] >> ((part & 31) * 2)) & 3;
            }

            private static int Held(float value, int last)
            {
                int whole = value < 0f ? 0 : (int)value;        // (under nought it is the first in any case)
                return whole > last ? last : whole;
            }

            // One over how fast the line goes that way; and where that is next to nothing it goes straight, a little beside the border between two parts of a cell (FallSolidOnLine tells why).
            private static float Straight(ref float at, ref float way)
            {
                if (Math.Abs(way) >= 0.002f)
                    return 1f / way;
                float part = at * 4f, whole = (float)Math.Floor(part);
                at = (whole + Math.Min(Math.Max(part - whole, 0.01f), 0.99f)) * 0.25f;
                way = 0f;
                return 1e7f;
            }

            // FallSolidOnLine, from the place on and as far as the box goes.
            private float OnLine(in One one, float x, float y, float z)
            {
                float wx = one.Up.X, wy = one.Up.Y, wz = one.Up.Z;
                float px = Straight(ref x, ref wx), py = Straight(ref y, ref wy), pz = Straight(ref z, ref wz);
                float ax = -x * px, bx = (one.Box.X - x) * px, ay = -y * py, by = (one.Box.Y - y) * py, az = -z * pz, bz = (one.Box.Z - z) * pz;
                float t = Math.Max(Math.Max(Math.Min(ax, bx), Math.Min(ay, by)), Math.Max(Math.Min(az, bz), 0f)), end = Math.Min(Math.Min(Math.Max(ax, bx), Math.Max(ay, by)), Math.Max(az, bz));
                if (!(t < end))
                    return 0f;
                float through = 1f;
                int hx = px > 0f ? 1 : 0, hy = py > 0f ? 1 : 0, hz = pz > 0f ? 1 : 0;
                // The same immutable directional map as the material shader. Reuse
                // only clear space and solid cells. A partial material must still
                // attenuate the ray, including any spray reaching the other face.
                uint[] paths = one.Paths;
                uint clear = 1u << (16 + 2 * ((1 - hx) + 2 * (1 - hy) + 4 * (1 - hz)));
                if (wx < 0 && hx != 0 || wy < 0 && hy != 0 || wz < 0 && hz != 0)
                    paths = null;
                for (int n = 0; n < 500 && t < end; n++)
                {
                    float on = t + 5e-4f;
                    int cx = Held(x + wx * on, one.LastX), cy = Held(y + wy * on, one.LastY), cz = Held(z + wz * on, one.LastZ);
                    uint path = paths == null ? 0u : paths[cx + (one.LastX + 1) * (cy + (one.LastY + 1) * cz)];
                    if ((path & clear) != 0)
                        break;
                    float leaves = Math.Min((cx + hx - x) * px, Math.Min((cy + hy - y) * py, (cz + hz - z) * pz));
                    if ((path & 4096u) != 0)
                    {
                        t = Math.Max(leaves, t + 1e-3f);
                        continue;
                    }
                    if ((path & 8192u) != 0 && t < leaves)
                        return 1f;
                    int at = 2 * (cx + one.AtX + _wide * (cy + _tall * cz));
                    ulong low = _cells[at], high = _cells[at + 1];
                    if ((low | high) != 0)
                    {
                        float stop = Math.Min(leaves, end);
                        for (int k = 0; k < 12 && t < stop; k++)
                        {
                            on = t + 5e-4f;
                            int qx = Held((x + wx * on - cx) * 4f, 3), qy = Held((y + wy * on - cy) * 4f, 3), qz = Held((z + wz * on - cz) * 4f, 3);
                            int part = qx + qy * 4 + qz * 16, level = (int)((part < 32 ? low : high) >> ((part & 31) * 2)) & 3;
                            if (level == 3)
                                return 1f;
                            float next = Math.Max(Math.Min((cx + (qx + hx) * 0.25f - x) * px, Math.Min((cy + (qy + hy) * 0.25f - y) * py, (cz + (qz + hz) * 0.25f - z) * pz)), t + 1e-3f);
                            if (level > 0)
                                through *= (float)Math.Pow(1.0 - BlockCover.Levels[level], 4.0 * (Math.Min(next, end) - t));
                            t = next;
                        }

                        if (through < 0.02f)
                            return 1f;
                    }

                    t = Math.Max(leaves, t + 1e-3f);
                }

                return 1f - through;
            }
        }
    }
}
