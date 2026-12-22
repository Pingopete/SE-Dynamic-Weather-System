using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Directional bounds in grid space, independent of wind, camera and grid transforms.
    /// Each cell has two bits per signed axis and two per octant. 1 means clear
    /// all the way out, 2 means blocked, 0 means trace. Bits 12-13 record whether
    /// the whole cell is empty or solid. A partial block alone proves neither.
    /// Bits 14 and 15: this cell and every one straight up (down) from it in the grid are empty.
    /// Built in slices on the game thread. Only the completed array goes to the renderer.
    /// </summary>
    internal sealed class RainPaths
    {
        private const int Axes = 6, Passes = Axes + 8;
        private const uint Empty = 1 << 12, Solid = 2 << 12;
        private readonly Vector3I _size;
        private readonly uint[] _cells;
        private int _pass = -1, _cursor;

        public RainPaths(Vector3I size)
        {
            _size = size;
            _cells = new uint[size.X * size.Y * size.Z];
        }

        public uint[] Ready => _pass == Passes ? _cells : null;

        // The packed picture already includes shut doors. Another grid can repack it
        // between slices, so read by the current offset, never hold on to that picture.
        public bool Step(FallShadow.Blocks blocks, int atX, long until)
        {
            int xy = _size.X * _size.Y;
            while (_pass < Passes)
            {
                int end = Math.Min(_cursor + 512, _cells.Length);
                if (_pass < 0)
                {
                    for (; _cursor < end; _cursor++)
                    {
                        int p = 2 * (atX + _cursor % _size.X + blocks.X * ((_cursor / _size.X) % _size.Y + blocks.Y * (_cursor / xy)));
                        ulong a = blocks.Cells[p], b = blocks.Cells[p + 1];
                        _cells[_cursor] = (a | b) == 0 ? Empty : (a & b) == ulong.MaxValue ? Solid : 0u;
                    }
                }
                else if (_pass >= Axes)
                    Octant(end, _pass - Axes);
                else
                {
                    switch (_pass / 2)
                    {
                        case 0: Sweep(end, _size.X, 1, _size.Y, _size.X, _size.Z, xy); break;
                        case 1: Sweep(end, _size.Y, _size.X, _size.X, 1, _size.Z, xy); break;
                        default: Sweep(end, _size.Z, xy, _size.X, 1, _size.Y, _size.X); break;
                    }
                }

                if (_cursor == _cells.Length)
                {
                    _cursor = 0;
                    _pass++;
                }
                if (Stopwatch.GetTimestamp() >= until)
                    break;
            }
            return Ready != null;
        }

        // In each octant a straight line can only enter one of seven forward
        // neighbours. Sweep from the outer corner inwards. Intersecting all
        // seven answers also admits diagonal cracks and grazing contacts.
        // 1 = no obstruction anywhere ahead. 2 = no route out even through
        // every partial cell. Uncertain cells retain the original ray walk.
        private void Octant(int end, int octant)
        {
            int w = _size.X, h = _size.Y, d = _size.Z, plane = w * h;
            int dx = (octant & 1) == 0 ? 1 : -1;
            int dy = (octant & 2) == 0 ? w : -w;
            int dz = (octant & 4) == 0 ? plane : -plane;
            int shift = 16 + 2 * octant;
            for (; _cursor < end; _cursor++)
            {
                int x = _cursor % w, y = _cursor / w % h, z = _cursor / plane;
                int at = (dx > 0 ? w - 1 - x : x) + w * ((dy > 0 ? h - 1 - y : y) + h * (dz > 0 ? d - 1 - z : z));
                uint value = _cells[at];
                if ((value & Solid) != 0)
                {
                    _cells[at] |= 2u << shift;
                    continue;
                }
                // Outside the grid is open. The only way to prove blocked
                // here is if every reachable successor is blocked too.
                uint answer = (value & Empty) != 0 ? 3u : 2u;
                if (x == 0 || y == 0 || z == 0)
                    answer &= 1u;
                if (x != 0) answer &= _cells[at + dx] >> shift;
                if (y != 0) answer &= _cells[at + dy] >> shift;
                if (z != 0) answer &= _cells[at + dz] >> shift;
                if (x != 0 && y != 0) answer &= _cells[at + dx + dy] >> shift;
                if (x != 0 && z != 0) answer &= _cells[at + dx + dz] >> shift;
                if (y != 0 && z != 0) answer &= _cells[at + dy + dz] >> shift;
                if (x != 0 && y != 0 && z != 0) answer &= _cells[at + dx + dy + dz] >> shift;
                _cells[at] |= answer << shift;
            }
        }

        // A ray whose largest component is along this axis moves at most one cell
        // sideways in either direction before the next layer. Require agreement over
        // the entire 3x3 footprint, including diagonals. Outside the grid is open.
        private void Sweep(int end, int layers, int step, int width, int dx, int height, int dy)
        {
            int plane = width * height, shift = _pass * 2;
            bool positive = (_pass & 1) == 0;
            int next = positive ? step : -step;
            for (; _cursor < end; _cursor++)
            {
                int x = _cursor % width, y = _cursor / width % height, depth = _cursor / plane;
                int at = (positive ? layers - 1 - depth : depth) * step + x * dx + y * dy;
                if ((_cells[at] & Empty) == 0)
                    continue;
                if (_pass / 2 == 1 && (depth == 0 || (_cells[at + next] & 1u << 12 + _pass) != 0))
                    _cells[at] |= 1u << 12 + _pass;

                bool edge = x == 0 || x == width - 1 || y == 0 || y == height - 1;
                uint here = Empty, ahead = depth == 0 || edge ? 1u << shift : 0xffffu;
                int left = x == 0 ? 0 : -dx, right = x == width - 1 ? 0 : dx;
                for (int row = at - (y == 0 ? 0 : dy); row <= at + (y == height - 1 ? 0 : dy); row += dy)
                {
                    here &= _cells[row + left] & _cells[row] & _cells[row + right];
                    if (depth != 0)
                        ahead &= _cells[row + next + left] & _cells[row + next] & _cells[row + next + right];
                }

                if (here == 0)
                    continue;
                // Only use a blocked result on short grids, well inside the reference
                // walk's 500-step limit. A missed shortcut just takes that walk.
                uint answer = (ahead >> shift) & 1;
                if (layers <= 96 && (ahead & (Solid | (2u << shift))) != 0)
                    answer = 2;
                _cells[at] |= answer << shift;
            }
        }
    }
}
