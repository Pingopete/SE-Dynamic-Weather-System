using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Directional bounds in grid space, independent of wind, camera and grid transforms.
    /// Each cell has two bits per signed axis. 1 means clear all the way out, 2 means
    /// blocked, 0 means trace as usual. A partial block can never prove either answer.
    /// Built in slices on the game thread. Only the completed array goes to the renderer.
    /// </summary>
    internal sealed class RainPaths
    {
        private const int Empty = 1 << 12, Solid = 2 << 12;
        private readonly Vector3I _size;
        private readonly ushort[] _cells;
        private int _pass = -1, _cursor;

        public RainPaths(Vector3I size)
        {
            _size = size;
            _cells = new ushort[size.X * size.Y * size.Z];
        }

        public ushort[] Ready => _pass == 6 ? _cells : null;

        // The packed picture already includes shut doors. Another grid can repack it
        // between slices, so read by the current offset, never hold on to that picture.
        public bool Step(FallShadow.Blocks blocks, int atX, long until)
        {
            int xy = _size.X * _size.Y;
            while (_pass < 6)
            {
                int end = Math.Min(_cursor + 512, _cells.Length);
                if (_pass < 0)
                {
                    for (; _cursor < end; _cursor++)
                    {
                        int p = 2 * (atX + _cursor % _size.X + blocks.X * ((_cursor / _size.X) % _size.Y + blocks.Y * (_cursor / xy)));
                        ulong a = blocks.Cells[p], b = blocks.Cells[p + 1];
                        _cells[_cursor] = (ushort)((a | b) == 0 ? Empty : (a & b) == ulong.MaxValue ? Solid : 0);
                    }
                }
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

                bool edge = x == 0 || x == width - 1 || y == 0 || y == height - 1;
                int here = Empty, ahead = depth == 0 || edge ? 1 << shift : 0xffff;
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
                int answer = (ahead >> shift) & 1;
                if (layers <= 96 && (ahead & (Solid | (2 << shift))) != 0)
                    answer = 2;
                _cells[at] |= (ushort)(answer << shift);
            }
        }
    }
}
