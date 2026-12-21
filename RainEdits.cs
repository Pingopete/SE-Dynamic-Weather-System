using System.Collections.Generic;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    // All block events in a window share its FIRST deadline. Take swaps
    // buffers so that damage arriving mid-repair starts a separate batch.
    internal sealed class RainEdits
    {
        internal sealed class Batch
        {
            public readonly HashSet<Vector3I> Cells = new HashSet<Vector3I>();
            public bool Guard, Topology;
            public Vector3I Low, High;
            public void Include(Vector3I a, Vector3I b)
            {
                Low = Guard ? Vector3I.Min(Low, a) : a;
                High = Guard ? Vector3I.Max(High, b) : b;
                Guard = true;
            }
        }

        private Batch _pending;
        private long _due;
        public bool Ready(long now) { lock (this) return _pending != null && now >= _due; }
        public bool Any { get { lock (this) return _pending != null; } }

        private Batch Start(long now)
        {
            if (_pending == null)
            {
                _pending = new Batch();
                _due = now + 5 * Stopwatch.Frequency;
            }
            return _pending;
        }

        // Split or merge can change cell ownership without individual events.
        // Debounce those along with all ordinary damage in the same window.
        public void Topology(long now)
        {
            lock (this) Start(now).Topology = true;
        }

        public void Mark(Vector3I min, Vector3I max, bool added, long now)
        {
            lock (this)
            {
                Start(now);
                if (_pending.Topology) return;
                if (added) _pending.Include(min, max);
                for (int z = min.Z; z <= max.Z; ++z)
                    for (int y = min.Y; y <= max.Y; ++y)
                        for (int x = min.X; x <= max.X; ++x)
                            _pending.Cells.Add(new Vector3I(x, y, z));
            }
        }

        public Batch Take()
        {
            lock (this)
            {
                var batch = _pending;
                _pending = null;
                return batch;
            }
        }

        public void Cover(Batch applying, Vector3I min, out bool guard, out Vector3 low, out Vector3 high)
        {
            lock (this)
            {
                bool a = applying?.Guard == true, b = _pending?.Guard == true;
                guard = a || b;
                low = high = Vector3.Zero;
                if (!guard) return;
                Vector3I lo = a && b ? Vector3I.Min(applying.Low, _pending.Low) : a ? applying.Low : _pending.Low;
                Vector3I hi = a && b ? Vector3I.Max(applying.High, _pending.High) : a ? applying.High : _pending.High;
                low = lo - min;
                high = hi - min + 1;
            }
        }
    }
}
