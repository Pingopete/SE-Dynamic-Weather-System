using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Finds which cells of a box of grid cells the outside air can reach.
    ///
    /// It floods inwards from every cell on the faces of the box, stepping between neighbouring
    /// cells unless the caller says the way is blocked. Whatever is left unreached is sealed
    /// off: the inside of closed rooms, and the solid blocks themselves.
    ///
    /// The work is cut into slices (<see cref="Step"/>) so a large base never stalls a frame.
    /// No game types in here, so it can be tested without the game.
    /// </summary>
    internal sealed class ShelterFlood
    {
        public const byte Sealed = 255;

        /// <summary>Open to the air round about, with a roof somewhere over it (Scene.CoverFromAbove): what falls is kept out as from a sealed cell, but for rain, which goes by where it lands (Shaders\FallLeft.hlsl).</summary>
        public const byte Covered = 254;

        /// <summary>Whether what falls is kept out of a cell of this kind.</summary>
        public static bool KeepsOut(byte cell)
        {
            return cell >= Covered;
        }

        private static readonly Vector3I[] Neighbours =
        {
            new Vector3I(1, 0, 0), new Vector3I(-1, 0, 0),
            new Vector3I(0, 1, 0), new Vector3I(0, -1, 0),
            new Vector3I(0, 0, 1), new Vector3I(0, 0, -1),
        };

        private byte[] _reached;
        private int[] _queue;
        private int _head;
        private int _tail;

        /// <summary>Grid cell at the low corner of the box.</summary>
        public Vector3I Min { get; private set; }

        /// <summary>Size of the box in cells.</summary>
        public Vector3I Dims { get; private set; }

        public bool Running { get; private set; }

        public int CellCount => Dims.X * Dims.Y * Dims.Z;

        public void Begin(Vector3I min, Vector3I dims)
        {
            Min = min;
            Dims = dims;

            // The two working arrays are kept and used again whenever they are big enough. (They used to be kept only
            // for a box of exactly the same number of cells: with grids of different sizes mapped in turn, that was
            // two new arrays of up to several megabytes for every map. Only the first `count` of each is ever used.)
            int count = dims.X * dims.Y * dims.Z;
            if (_reached == null || _reached.Length < count)
            {
                _reached = new byte[count];
                _queue = new int[count];
            }
            else
            {
                Array.Clear(_reached, 0, count);
            }

            _head = 0;
            _tail = 0;

            for (int z = 0; z < dims.Z; z++)
            {
                bool edgeZ = z == 0 || z == dims.Z - 1;
                for (int y = 0; y < dims.Y; y++)
                {
                    bool edgeY = edgeZ || y == 0 || y == dims.Y - 1;
                    for (int x = 0; x < dims.X; x++)
                    {
                        if (!edgeY && x != 0 && x != dims.X - 1)
                            continue;

                        int index = x + dims.X * (y + dims.Y * z);
                        _reached[index] = 1;
                        _queue[_tail++] = index;
                    }
                }
            }

            Running = true;
        }

        public void Cancel()
        {
            Running = false;
        }

        /// <summary>
        /// Continues the flood for at most <paramref name="budgetTicks"/> Stopwatch ticks
        /// (zero or less = no limit). Returns true once the flood has finished.
        /// </summary>
        public bool Step(Func<Vector3I, Vector3I, bool> blocked, long budgetTicks)
        {
            if (!Running)
                return true;

            long start = Stopwatch.GetTimestamp();
            int dx = Dims.X, dy = Dims.Y, dz = Dims.Z;
            int sinceCheck = 0;

            while (_head < _tail)
            {
                int index = _queue[_head++];
                int x = index % dx;
                int y = index / dx % dy;
                int z = index / (dx * dy);
                var cell = new Vector3I(x + Min.X, y + Min.Y, z + Min.Z);

                for (int n = 0; n < Neighbours.Length; n++)
                {
                    Vector3I offset = Neighbours[n];
                    int nx = x + offset.X, ny = y + offset.Y, nz = z + offset.Z;
                    if (nx < 0 || ny < 0 || nz < 0 || nx >= dx || ny >= dy || nz >= dz)
                        continue;

                    int neighbour = nx + dx * (ny + dy * nz);
                    if (_reached[neighbour] != 0 || blocked(cell, cell + offset))
                        continue;

                    _reached[neighbour] = 1;
                    _queue[_tail++] = neighbour;
                }

                if (budgetTicks > 0 && ++sinceCheck >= 64)
                {
                    sinceCheck = 0;
                    if (Stopwatch.GetTimestamp() - start > budgetTicks)
                        return false;
                }
            }

            Running = false;
            return true;
        }

        /// <summary>One byte per cell, x fastest then y then z: <see cref="Sealed"/> where the outside could not reach, 0 elsewhere.</summary>
        public byte[] BuildResult(out int sealedCells)
        {
            return BuildResult(null, out sealedCells);
        }

        /// <summary>
        /// The same, written into <paramref name="into"/> if that is an array of exactly the right size (every cell
        /// of it is written), and into a new one otherwise. For a caller that has an array from an earlier result
        /// which nothing else holds: a new one of up to several megabytes was made for every map before.
        /// </summary>
        public byte[] BuildResult(byte[] into, out int sealedCells)
        {
            int count = CellCount;
            byte[] result = into != null && into.Length == count ? into : new byte[count];
            sealedCells = 0;
            for (int i = 0; i < count; i++)
            {
                if (_reached[i] == 0)
                {
                    result[i] = Sealed;
                    sealedCells++;
                }
                else
                {
                    result[i] = 0;
                }
            }

            return result;
        }
    }

    internal static class ShelterMath
    {
        /// <summary>
        /// Builds the three rows the shader uses to turn a camera-relative world position into a
        /// position inside the sealed-room volume, measured in cells:
        /// <c>texel = (dot(row0.xyz, p) + row0.w, dot(row1.xyz, p) + row1.w, dot(row2.xyz, p) + row2.w)</c>.
        /// The camera's own position is folded in here in double precision, so the shader only
        /// ever handles small numbers.
        /// </summary>
        /// <param name="scale">Object-local metres to box units, per axis (for a grid: 1 / grid size).</param>
        /// <param name="offset">Added after scaling (for a grid: 0.5 - lowest cell, since cell i spans (i - 0.5) to (i + 0.5) grid sizes).</param>
        public static void BuildRows(ref MatrixD worldInv, Vector3D camera, Vector3D scale, Vector3D offset,
            out Vector4 row0, out Vector4 row1, out Vector4 row2)
        {
            Vector3D cameraLocal = Vector3D.Transform(camera, worldInv);

            row0 = new Vector4((float)(worldInv.M11 * scale.X), (float)(worldInv.M21 * scale.X), (float)(worldInv.M31 * scale.X),
                (float)(cameraLocal.X * scale.X + offset.X));
            row1 = new Vector4((float)(worldInv.M12 * scale.Y), (float)(worldInv.M22 * scale.Y), (float)(worldInv.M32 * scale.Y),
                (float)(cameraLocal.Y * scale.Y + offset.Y));
            row2 = new Vector4((float)(worldInv.M13 * scale.Z), (float)(worldInv.M23 * scale.Z), (float)(worldInv.M33 * scale.Z),
                (float)(cameraLocal.Z * scale.Z + offset.Z));
        }

        /// <summary>The same sum the shader does. Used by the self test.</summary>
        public static Vector3 Apply(Vector4 row0, Vector4 row1, Vector4 row2, Vector3 cameraRelative)
        {
            return new Vector3(
                row0.X * cameraRelative.X + row0.Y * cameraRelative.Y + row0.Z * cameraRelative.Z + row0.W,
                row1.X * cameraRelative.X + row1.Y * cameraRelative.Y + row1.Z * cameraRelative.Z + row1.W,
                row2.X * cameraRelative.X + row2.Y * cameraRelative.Y + row2.Z * cameraRelative.Z + row2.W);
        }
    }
}
