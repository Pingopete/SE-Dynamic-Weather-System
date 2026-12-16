using System;
using System.IO;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// How much of the rain going through each part of a block's cells its model stops: the share of the part's width that is
    /// covered, seen along each of the cell's three sides, the most of the three. (RainStops keeps that for each part of 0.6 m, at
    /// one of four levels.)
    ///
    /// A part used to count as solid if there were faces enough in it, so a girder of ten centimetres kept the rain off the whole
    /// 0.6 m round it, and a grating kept it off as a plate does. Here the faces are laid flat on the three sides of each part, in
    /// squares of an eighth of the part, and what they cover there is counted: a thin beam covers its own width. And a face whose
    /// material is cut out by a mask (grating, lattice, mesh: the game draws it only where the mask is at least a half) covers
    /// only as much as its mask is solid where it lies, read from the mask itself.
    ///
    /// Nothing here touches the game: it is given faces and masks, so the offline measure of every stock block uses the same code.
    /// </summary>
    internal static class BlockCover
    {
        /// <summary>Squares to a part's side, each way, in which what covers it is counted.</summary>
        public const int Sub = 8;

        /// <summary>The share of the rain going through a part that is stopped, for each of the four levels a part may have (the sky's shader has the same: StopLevels).</summary>
        public static readonly float[] Levels = { 0f, 0.25f, 0.6f, 1f };

        /// <summary>
        /// The level for a share of cover: one of the two it lies between, chosen part by part so that on the whole as much is covered as
        /// the share says (a girder that covers a third of each part is not taken for one that covers a half). `part`: which part, for the choice.
        /// </summary>
        public static int Level(float cover, int part)
        {
            if (cover <= 0.02f)
                return 0;
            if (cover >= 0.97f)
                return 3;
            int low = cover < Levels[1] ? 0 : cover < Levels[2] ? 1 : 2;
            float share = (cover - Levels[low]) / (Levels[low + 1] - Levels[low]);
            // (A number of its own for each part, evenly spread from 0 to 1.)
            uint h = (uint)part * 2654435761u;
            h ^= h >> 15;
            h *= 2246822519u;
            h ^= h >> 13;
            return (h & 0xFFFF) / 65536f < share ? low + 1 : low;
        }

        /// <summary>Two bits a part, 64 parts to a cell: the lower word parts 0 to 31, the upper 32 to 63.</summary>
        public static void Put(ulong[] cells, int cell, int part, int level)
        {
            int word = cell * 2 + (part >> 5), shift = (part & 31) * 2;
            ulong had = cells[word] >> shift & 3UL;
            if ((ulong)level > had)
                cells[word] = cells[word] & ~(3UL << shift) | (ulong)level << shift;
        }

        public static int Get(ulong[] cells, int cell, int part)
        {
            return (int)(cells[cell * 2 + (part >> 5)] >> ((part & 31) * 2) & 3UL);
        }

        /// <summary>The two words of a cell whose parts are solid where the bits of `solid` are set.</summary>
        public static void Solid(ulong solid, out ulong low, out ulong high)
        {
            low = Spread((uint)solid) * 3UL;
            high = Spread((uint)(solid >> 32)) * 3UL;
        }

        // Each bit of 32 to the lower of two.
        private static ulong Spread(uint bits)
        {
            ulong x = bits;
            x = (x | x << 16) & 0x0000FFFF0000FFFFUL;
            x = (x | x << 8) & 0x00FF00FF00FF00FFUL;
            x = (x | x << 4) & 0x0F0F0F0F0F0F0F0FUL;
            x = (x | x << 2) & 0x3333333333333333UL;
            x = (x | x << 1) & 0x5555555555555555UL;
            return x;
        }

        /// <summary>One block being measured.</summary>
        internal sealed class Measure
        {
            private readonly Vector3I _dims, _most;
            // For each part that has faces in it: for each of the three sides and each way a face may look along it, the squares; how much plain face
            // covers each (added), and how much rain the masked faces let by (taken one after another: grating over grating). The two ways are kept apart
            // and the more covered taken: a beam or a plate is seen once from above, by its top, not once by its top and again by its bottom.
            private readonly float[][] _plain, _let, _solid;      // (_solid: as _plain, but of faces with no mask only)
            private const int Squares = Sub * Sub;

            public Measure(Vector3I dims)
            {
                _dims = dims;
                _most = dims * 4 - 1;       // (four parts to a cell each way, as RainStops.Parts)
                int parts = dims.X * dims.Y * dims.Z * 64;
                _plain = new float[parts][];
                _let = new float[parts][];
                _solid = new float[parts][];
            }

            /// <summary>A face, its corners in parts from the block's lowest corner. `mask` null: solid all over; else its corners' places on the mask.</summary>
            public void Add(Vector3 a, Vector3 b, Vector3 c, Mask mask, Vector2 ua, Vector2 ub, Vector2 uc)
            {
                Vector3 out_ = Vector3.Cross(b - a, c - a);
                float area = 0.5f * out_.Length();
                if (area < 1e-7f)
                    return;
                Vector3 normal = out_ / (2f * area);

                // In pieces of two thirds of a square, each shared out among the four squares nearest its middle, by how near (so that a face
                // that covers a square covers it all, however its pieces fall). (A hair inwards: a panel that lies on the side of its cell is in that cell, not in the next.)
                float longest = (float)Math.Sqrt(Math.Max((b - a).LengthSquared(), Math.Max((c - b).LengthSquared(), (a - c).LengthSquared())));
                int cut = (int)Math.Ceiling(longest * Sub * 1.5f);
                cut = cut < 1 ? 1 : cut > 600 ? 600 : cut;
                Vector3 u = (b - a) / cut, v = (c - a) / cut, inwards = normal * 0.02f;
                Vector2 uu = (ub - ua) / cut, uv = (uc - ua) / cut;
                float each = area / (cut * cut);
                // (How wide a piece is on the mask, in its own texels: which of its smaller copies is read.)
                float onMask = mask == null ? 0f : (float)Math.Sqrt(Math.Abs(uu.X * uv.Y - uu.Y * uv.X) * 0.5f) * mask.Wide;
                var seen = new Vector3(Math.Abs(normal.X), Math.Abs(normal.Y), Math.Abs(normal.Z)) * (each * Squares);
                // (Which of the two ways it looks along each side: the first or the second half of a part's squares for that side.)
                int fx = normal.X < 0f ? Squares : 0, fy = (normal.Y < 0f ? Squares : 0) + 2 * Squares, fz = (normal.Z < 0f ? Squares : 0) + 4 * Squares;
                // (Squares of a side are numbered by the other two, in turn: along x by y and z, along y by z and x, along z by x and y.)

                for (int j = 0; j < cut; j++)
                    for (int i = 0; i < 2 * (cut - j) - 1; i++)
                    {
                        // (Pointing the one way and the other, in turn.)
                        float s, t;
                        if ((i & 1) == 0)
                        {
                            s = (i >> 1) + 1f / 3f;
                            t = j + 1f / 3f;
                        }
                        else
                        {
                            s = (i >> 1) + 2f / 3f;
                            t = j + 2f / 3f;
                        }

                        Vector3 p = a + u * s + v * t - inwards;
                        float solid = 1f;
                        if (mask != null)
                        {
                            solid = mask.Solid(ua + uu * s + uv * t, onMask);
                            if (solid <= 0f)
                                continue;
                        }

                        int x = (int)MathHelper.Clamp(p.X, 0f, _most.X), y = (int)MathHelper.Clamp(p.Y, 0f, _most.Y), z = (int)MathHelper.Clamp(p.Z, 0f, _most.Z);
                        int cell = (x >> 2) + _dims.X * ((y >> 2) + _dims.Y * (z >> 2));
                        int part = cell * 64 + (x & 3) + ((y & 3) << 2) + ((z & 3) << 4);
                        // A mask solid here counts as a plain face; one partly solid lets by its share, taken to the power of how much of the square
                        // it covers (a grating in many pieces over a square lets by what it lets by once, two gratings one over the other its share twice).
                        bool plain = solid >= 0.999f;
                        float[] squares = plain ? _plain[part] ?? (_plain[part] = new float[6 * Squares]) : _let[part] ?? (_let[part] = Ones());
                        float lets = plain ? 0f : (float)Math.Log(1f - solid);
                        Spread(squares, fx, p.Y - y, p.Z - z, seen.X, plain, lets);
                        Spread(squares, fy, p.Z - z, p.X - x, seen.Y, plain, lets);
                        Spread(squares, fz, p.X - x, p.Y - y, seen.Z, plain, lets);
                        if (mask == null)
                        {
                            float[] solidOnes = _solid[part] ?? (_solid[part] = new float[6 * Squares]);
                            Spread(solidOnes, fx, p.Y - y, p.Z - z, seen.X, true, 0f);
                            Spread(solidOnes, fy, p.Z - z, p.X - x, seen.Y, true, 0f);
                            Spread(solidOnes, fz, p.X - x, p.Y - y, seen.Z, true, 0f);
                        }
                    }
            }

            private static float[] Ones()
            {
                var squares = new float[6 * Squares];
                for (int n = 0; n < squares.Length; n++)
                    squares[n] = 1f;
                return squares;
            }

            // A piece's share of cover laid on the four squares nearest it, of one side and one way (`first`), by where it is across the part (0 to 1 each way).
            private static void Spread(float[] squares, int first, float across, float down, float seen, bool plain, float lets)
            {
                if (seen <= 0f)
                    return;
                float u = across * Sub - 0.5f, v = down * Sub - 0.5f;
                int u0 = (int)Math.Floor(u), v0 = (int)Math.Floor(v);
                float fu = u - u0, fv = v - v0;
                for (int k = 0; k < 4; k++)
                {
                    int su = u0 + (k & 1), sv = v0 + (k >> 1);
                    float w = ((k & 1) == 0 ? 1f - fu : fu) * ((k >> 1) == 0 ? 1f - fv : fv);
                    if (w <= 0f)
                        continue;
                    su = su < 0 ? 0 : su >= Sub ? Sub - 1 : su;
                    sv = sv < 0 ? 0 : sv >= Sub ? Sub - 1 : sv;
                    int at = first + su + Sub * sv;
                    if (plain)
                        squares[at] += seen * w;
                    else
                        squares[at] *= (float)Math.Exp(lets * seen * w);
                }
            }

            /// <summary>How much of the rain each part stops, the most of the three ways through it.</summary>
            public float Cover(int part)
            {
                float[] plain = _plain[part], let = _let[part], solid = _solid[part];
                if (plain == null && let == null)
                    return 0f;
                float most = 0f, mostPlain = 0f;
                for (int side = 0; side < 3; side++)
                {
                    float sum = 0f, sumPlain = 0f;
                    for (int n = 2 * side * Squares; n < (2 * side + 1) * Squares; n++)
                    {
                        float one = plain == null ? 0f : Math.Min(plain[n], 1f), other = plain == null ? 0f : Math.Min(plain[n + Squares], 1f);
                        if (solid != null)
                            sumPlain += Math.Max(Math.Min(solid[n], 1f), Math.Min(solid[n + Squares], 1f));
                        sum += Math.Max(1f - (1f - one) * (let == null ? 1f : let[n]), 1f - (1f - other) * (let == null ? 1f : let[n + Squares]));
                    }

                    most = Math.Max(most, sum / Squares);
                    mostPlain = Math.Max(mostPlain, sumPlain / Squares);
                }

                // A part that solid faces (with no mask: the bars of a grating do not count here) cover half of is solid. A sloping plate or pane goes through two or three parts of a column, each with a
                // share of it: taken as shares, one after the other, they would let a quarter of the rain through it. Of the parts it goes
                // through, one has at least half of it. (A beam of ten centimetres covers a sixth of its part, and is a share still.)
                return mostPlain >= 0.45f ? 1f : most;
            }

            /// <summary>The block's cells, two words each, from its lowest one on, x fastest.</summary>
            public ulong[] Cells()
            {
                int cells = _dims.X * _dims.Y * _dims.Z;
                var shape = new ulong[cells * 2];
                for (int n = 0; n < cells * 64; n++)
                {
                    int level = Level(Cover(n), n);
                    if (level > 0)
                        Put(shape, n >> 6, n & 63, level);
                }

                return shape;
            }
        }

        /// <summary>
        /// What of a mask is solid (at least a half, as the game's alpha-masked shader has it): a share for each texel, and halved copies
        /// of that down to one texel, each texel the share of solid ones it stands for. Never changed once made.
        /// </summary>
        internal sealed class Mask
        {
            public readonly int Wide;           // texels across the finest copy kept
            private readonly byte[][] _levels;  // finest first: 0 to 255, the share of solid texels
            private readonly int[] _w, _h;
            public readonly float Share;        // of the whole

            public Mask(byte[] solid, int wide, int high, float scale)
            {
                // (`scale`: how many of the texture's own texels a texel of `solid` is across, so that a piece's width on the mask picks the right copy.)
                var levels = new System.Collections.Generic.List<byte[]> { solid };
                var w = new System.Collections.Generic.List<int> { wide };
                var h = new System.Collections.Generic.List<int> { high };
                while (wide > 1 || high > 1)
                {
                    int nw = Math.Max(wide / 2, 1), nh = Math.Max(high / 2, 1);
                    byte[] from = levels[levels.Count - 1];
                    var to = new byte[nw * nh];
                    for (int y = 0; y < nh; y++)
                        for (int x = 0; x < nw; x++)
                        {
                            int x0 = Math.Min(x * 2, wide - 1), x1 = Math.Min(x * 2 + 1, wide - 1), y0 = Math.Min(y * 2, high - 1), y1 = Math.Min(y * 2 + 1, high - 1);
                            to[x + nw * y] = (byte)((from[x0 + wide * y0] + from[x1 + wide * y0] + from[x0 + wide * y1] + from[x1 + wide * y1] + 2) >> 2);
                        }

                    levels.Add(to);
                    w.Add(nw);
                    h.Add(nh);
                    wide = nw;
                    high = nh;
                }

                _levels = levels.ToArray();
                _w = w.ToArray();
                _h = h.ToArray();
                Wide = (int)(_w[0] * scale);
                Share = _levels[_levels.Length - 1][0] / 255f;
                _scale = scale;
            }

            private readonly float _scale;

            /// <summary>The share of the mask that is solid round a place on it, over about `across` of the texture's texels.</summary>
            public float Solid(Vector2 uv, float across)
            {
                float within = across / _scale;
                int level = within <= 1f ? 0 : Math.Min((int)Math.Floor(Math.Log(within, 2.0)), _levels.Length - 1);
                int w = _w[level], h = _h[level];
                double fx = uv.X - Math.Floor(uv.X), fy = uv.Y - Math.Floor(uv.Y);
                int x = Math.Min((int)(fx * w), w - 1), y = Math.Min((int)(fy * h), h - 1);
                return _levels[level][x + w * y] / 255f;
            }
        }

        /// <summary>
        /// Reads a mask from a DDS file: its red, as the game's shader reads it. Block compressed BC4 (the game's own masks), BC1 and BC3,
        /// and plain 8 and 32 bit ones. Read from the copy no finer than `finest` texels across (smaller copies are averages of the finer, so a
        /// texel there is solid by a half of the alpha it holds, not by a share of solid ones: good enough for the openings of grating and
        /// lattice, which are many texels wide). Null: a kind it cannot read.
        /// </summary>
        public static Mask ReadMask(Stream stream, int finest = 512)
        {
            var reader = new BinaryReader(stream);
            if (reader.ReadUInt32() != 0x20534444u)
                return null;
            byte[] head = reader.ReadBytes(124);
            int high = BitConverter.ToInt32(head, 8), wide = BitConverter.ToInt32(head, 12);
            int mips = Math.Max(BitConverter.ToInt32(head, 24), 1);
            uint flags = BitConverter.ToUInt32(head, 76), four = BitConverter.ToUInt32(head, 80);
            int bits = BitConverter.ToInt32(head, 84);
            uint redMask = BitConverter.ToUInt32(head, 88);
            uint caps2 = BitConverter.ToUInt32(head, 108);
            if ((caps2 & 0x200) != 0 || wide <= 0 || high <= 0)
                return null;        // (a cube of six faces)

            int kind;               // 1 BC1, 3 BC3, 4 BC4, 8 one byte a texel, 32 four bytes
            int redShift = 0;
            if ((flags & 4) != 0)
            {
                if (four == 0x30315844u)        // DX10
                {
                    byte[] more = reader.ReadBytes(20);
                    uint format = BitConverter.ToUInt32(more, 0);
                    kind = format == 80 || format == 81 ? 4 : format == 71 || format == 72 ? 1 : format == 77 || format == 78 ? 3 : format == 61 || format == 65 ? 8
                        : format == 28 || format == 29 ? 32 : format == 87 || format == 91 ? 33 : 0;
                }
                else
                    kind = four == 0x55344342u || four == 0x31495441u ? 4 : four == 0x31545844u ? 1 : four == 0x35545844u || four == 0x34545844u ? 3 : 0;
            }
            else if (bits == 8)
                kind = 8;
            else if (bits == 32)
            {
                kind = 32;
                for (redShift = 0; redShift < 32 && (redMask >> redShift & 1) == 0; redShift++) { }
                if (redShift >= 32)
                    redShift = 0;
            }
            else
                kind = 0;
            if (kind == 33)
            {
                kind = 32;
                redShift = 16;      // (B8G8R8A8)
            }

            if (kind == 0)
                return null;

            // Past the copies finer than wanted.
            int level = 0;
            while (level < mips - 1 && (wide > finest || high > finest))
            {
                reader.BaseStream.Seek(Size(kind, wide, high), SeekOrigin.Current);
                wide = Math.Max(wide / 2, 1);
                high = Math.Max(high / 2, 1);
                level++;
            }

            byte[] data = reader.ReadBytes((int)Size(kind, wide, high));
            if (data.Length < Size(kind, wide, high))
                return null;
            var red = new byte[wide * high];
            Decode(kind, redShift, data, wide, high, red);
            var solid = new byte[red.Length];
            for (int n = 0; n < red.Length; n++)
                solid[n] = red[n] >= 128 ? (byte)255 : (byte)0;
            return new Mask(solid, wide, high, 1 << level);
        }

        private static long Size(int kind, int wide, int high)
        {
            long blocks = (long)((wide + 3) / 4) * ((high + 3) / 4);
            return kind == 1 || kind == 4 ? blocks * 8 : kind == 3 ? blocks * 16 : kind == 8 ? (long)wide * high : (long)wide * high * 4;
        }

        private static void Decode(int kind, int redShift, byte[] data, int wide, int high, byte[] red)
        {
            if (kind == 8)
            {
                Array.Copy(data, red, red.Length);
                return;
            }

            if (kind == 32)
            {
                for (int n = 0; n < red.Length; n++)
                    red[n] = (byte)(BitConverter.ToUInt32(data, n * 4) >> redShift);
                return;
            }

            int across = (wide + 3) / 4, down = (high + 3) / 4, size = kind == 3 ? 16 : 8;
            var values = new byte[16];
            for (int by = 0; by < down; by++)
                for (int bx = 0; bx < across; bx++)
                {
                    int at = (bx + across * by) * size;
                    if (kind == 4)
                        Bc4(data, at, values);
                    else
                        Bc1Red(data, kind == 3 ? at + 8 : at, values);
                    for (int n = 0; n < 16; n++)
                    {
                        int x = bx * 4 + (n & 3), y = by * 4 + (n >> 2);
                        if (x < wide && y < high)
                            red[x + wide * y] = values[n];
                    }
                }
        }

        private static void Bc4(byte[] data, int at, byte[] values)
        {
            int r0 = data[at], r1 = data[at + 1];
            var table = new int[8];
            table[0] = r0;
            table[1] = r1;
            if (r0 > r1)
            {
                for (int n = 1; n < 7; n++)
                    table[n + 1] = ((7 - n) * r0 + n * r1) / 7;
            }
            else
            {
                for (int n = 1; n < 5; n++)
                    table[n + 1] = ((5 - n) * r0 + n * r1) / 5;
                table[6] = 0;
                table[7] = 255;
            }

            ulong indices = 0;
            for (int n = 0; n < 6; n++)
                indices |= (ulong)data[at + 2 + n] << (8 * n);
            for (int n = 0; n < 16; n++)
                values[n] = (byte)table[(int)(indices >> (3 * n) & 7)];
        }

        private static void Bc1Red(byte[] data, int at, byte[] values)
        {
            int c0 = data[at] | data[at + 1] << 8, c1 = data[at + 2] | data[at + 3] << 8;
            int r0 = (c0 >> 11) * 255 / 31, r1 = (c1 >> 11) * 255 / 31;
            var table = c0 > c1 ? new[] { r0, r1, (2 * r0 + r1) / 3, (r0 + 2 * r1) / 3 } : new[] { r0, r1, (r0 + r1) / 2, 0 };
            uint indices = BitConverter.ToUInt32(data, at + 4);
            for (int n = 0; n < 16; n++)
                values[n] = (byte)table[(int)(indices >> (2 * n) & 3)];
        }
    }
}
