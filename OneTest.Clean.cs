using System;
using VRageMath;

namespace WeatherSurfaces
{
    // The clean parts of the test: the time of each frame and what it was spent on, by the game's own two times and our two clock reads round Present
    // (FrameLimits.cs), into memory laid out before the test begins. Nothing here asks the card, makes memory, takes a lock or writes.
    internal static partial class OneTest
    {
        internal sealed class CleanPart
        {
            internal const int Most = 16384;        // frames, and updates of the game: twenty seconds at 800 a second
            internal readonly string Name;
            internal readonly long[] At = new long[Most];
            internal readonly float[] Draw = new float[Most], Present = new float[Most], Stall = new float[Most], Between = new float[Most], Every = new float[Most], Busy = new float[Most];
            internal readonly bool[] Held = new bool[Most];
            internal volatile bool On;
            internal int Marks, Updates, Missed, Gc0, Gc1, Gc2;
            internal bool Behind, Clocked;
            internal float ClockLeast, ClockMost;
            internal double Moved, Turned;
            private bool _placed, _closed;
            private Vector3D _place;
            private Vector3 _way;

            internal CleanPart(string name)
            {
                Name = name;
                for (int n = 0; n < Most; n++) Draw[n] = Present[n] = Stall[n] = Between[n] = float.NaN;
            }

            internal int Frames => Math.Max(0, Marks - 1);

            internal void Begin(long now)
            {
                Gc0 = GC.CollectionCount(0);
                Gc1 = GC.CollectionCount(1);
                Gc2 = GC.CollectionCount(2);
                At[0] = now;
                Marks = 1;
                On = true;
            }

            internal void End()
            {
                if (!On) return;
                On = false;
                Close();
            }

            /// <summary>The collections since it began. (Also for a part that was broken off.)</summary>
            internal void Close()
            {
                On = false;
                if (_closed || Marks == 0) return;
                _closed = true;
                Gc0 = GC.CollectionCount(0) - Gc0;
                Gc1 = GC.CollectionCount(1) - Gc1;
                Gc2 = GC.CollectionCount(2) - Gc2;
            }

            /// <summary>Once through before it counts: what .NET itself lays down the first time some code runs is made now and not in the clean part.</summary>
            internal void Warm(Hands hands)
            {
                Note(hands);
                Note(hands);
                Clocked = Behind = _placed = false;
                Moved = Turned = 0.0;
            }

            internal void Note(Hands hands)
            {
                float clock = hands.Clock;
                ClockLeast = Clocked ? Math.Min(ClockLeast, clock) : clock;
                ClockMost = Clocked ? Math.Max(ClockMost, clock) : clock;
                Clocked = true;
                if (!hands.InFront) Behind = true;
                if (!hands.Camera(out Vector3D at, out Vector3 way)) return;
                if (!_placed)
                {
                    _placed = true;
                    _place = at;
                    _way = way;
                    return;
                }
                Moved = Math.Max(Moved, (at - _place).Length());
                Turned = Math.Max(Turned, Math.Acos(Math.Min(1.0, Math.Max(-1.0, Vector3.Dot(way, _way)))) * 180.0 / Math.PI);
            }
        }

        private static CleanPart Counted()
        {
            Run run = _run;
            if (run == null) return null;
            CleanPart part = run.Clean;
            return part.On ? part : null;
        }

        /// <summary>Drawing thread: a frame begins.</summary>
        internal static void CleanFrame(long now)
        {
            CleanPart part = Counted();
            if (part == null) return;
            if (part.Marks < CleanPart.Most) part.At[part.Marks++] = now;
            else part.Missed++;
        }

        /// <summary>Drawing thread, at the end of the frame that began last: what it waited for.</summary>
        internal static void CleanLimits(double draw, double present, double stall, double between)
        {
            CleanPart part = Counted();
            if (part == null || part.Missed > 0) return;
            int n = part.Marks - 1;
            part.Draw[n] = (float)draw;
            part.Present[n] = (float)present;
            part.Stall[n] = (float)stall;
            part.Between[n] = (float)between;
        }

        /// <summary>Game thread, once an update.</summary>
        internal static void CleanGame(double everyMs, double busyMs, bool held)
        {
            CleanPart part = Counted();
            if (part == null || part.Updates >= CleanPart.Most) return;
            int n = part.Updates++;
            part.Every[n] = (float)everyMs;
            part.Busy[n] = (float)busyMs;
            part.Held[n] = held;
        }
    }
}
