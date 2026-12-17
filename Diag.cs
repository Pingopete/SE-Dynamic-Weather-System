using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace WeatherSurfaces
{
    /// <summary>
    /// Light diagnostics for freezes.
    ///
    ///   - A short in-memory list of the last things the plugin did (menu clicks, commands,
    ///     shader steps, mapping passes). It costs almost nothing and is only written out when
    ///     something goes wrong.
    ///   - A stall check on the game thread: when the gap between two updates is long, the gap
    ///     and that list go to the game log.
    ///   - A watchdog thread: when the game thread has been stuck for several seconds it logs
    ///     what that thread is doing right then, so a hard hang still leaves an answer behind.
    ///   - From a second into such a gap the same thread looks twice a second at what the DRAWING thread is doing, and
    ///     writes down at the end what it was mostly seen in: the long hangs on going to another place (16 December, 26 and
    ///     41 s) had the game thread only waiting for that one.
    ///
    /// Everything lands in the normal game log with the [WeatherSurfaces] tag.
    /// </summary>
    internal static class Diag
    {
        private const int Capacity = 40;
        private const double StallSeconds = 1.5;       // gaps longer than this are logged once they end
        private const double HangSeconds = 5.0;        // stuck this long: log the game thread's stack now
        private const int MaxReports = 25;             // per load, so a bad session cannot flood the log

        private static readonly object Sync = new object();
        private static readonly string[] Ring = new string[Capacity];
        private static int _next;

        private static Thread _gameThread;
        private static Thread _watchdog;
        private static volatile bool _stop;
        private static long _lastTick;
        private static int _reports;
        private static int _stackLoggedForTick;
        private static long _lastStackTicks;

        // ---- the drawing thread during a gap (the watchdog's own, but for the two that Drawing writes) ----
        private const double SeenFrom = 1.0;            // seconds into a gap
        private const int SeenMost = 400, SeenReports = 12;
        private static volatile Thread _drawing;
        private static long _drawn;                     // frames begun
        private static readonly Dictionary<string, int> SeenIn = new Dictionary<string, int>(), SeenAt = new Dictionary<string, int>();
        private static int _seen, _seenReports, _collections;
        private static long _seenTick, _seenDrawn, _seenMemory;

        /// <summary>The drawing thread, as a frame begins.</summary>
        public static void Drawing()
        {
            if (!ReferenceEquals(_drawing, Thread.CurrentThread))
                _drawing = Thread.CurrentThread;
            Interlocked.Increment(ref _drawn);
        }

        // One look at the drawing thread while the game thread is in a gap; and when the gap is over, what was seen.
        private static void SeeDrawing(double stuck)
        {
            long tick = Interlocked.Read(ref _lastTick);
            if (_seen > 0 && tick != _seenTick)
                SaySeen();
            if (stuck < SeenFrom || tick == 0 || _drawing == null || _seen >= SeenMost || _seenReports >= SeenReports)
                return;

            if (_seen == 0)
            {
                _seenTick = tick;
                _seenDrawn = Interlocked.Read(ref _drawn);
                _seenMemory = GC.GetTotalMemory(false);
                _collections = GC.CollectionCount(2);
            }

            _seen++;
            string[] frames = CaptureStack(_drawing, 60).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string at = string.Join("\n", frames.Take(12));
            SeenAt[at] = SeenAt.TryGetValue(at, out int times) ? times + 1 : 1;
            foreach (string frame in frames.Distinct())
                SeenIn[frame] = SeenIn.TryGetValue(frame, out times) ? times + 1 : 1;
        }

        private static void SaySeen()
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("What the drawing thread did while the game thread waited: looked at ").Append(_seen).Append(" times; it began ")
                .Append(Interlocked.Read(ref _drawn) - _seenDrawn).Append(" frames meanwhile; managed memory ").Append((_seenMemory / 1048576.0).ToString("0", inv)).Append(" -> ")
                .Append((GC.GetTotalMemory(false) / 1048576.0).ToString("0", inv)).Append(" MB, ").Append(GC.CollectionCount(2) - _collections).AppendLine(" full collections.");
            sb.AppendLine("  In how many of those looks each of these was on its stack:");
            foreach (var one in SeenIn.OrderByDescending(o => o.Value).Take(40))
                sb.Append("    ").Append((100.0 * one.Value / _seen).ToString("0", inv).PadLeft(4)).Append(" %  ").AppendLine(one.Key.Trim());
            foreach (var one in SeenAt.OrderByDescending(o => o.Value).Take(3))
                sb.Append("  Seen ").Append(one.Value).AppendLine(" times at:").AppendLine(one.Key);
            _seen = 0;
            _seenReports++;
            SeenIn.Clear();
            SeenAt.Clear();
            Plugin.Log(sb.ToString().TrimEnd());
        }

        /// <summary>Notes that something happened. Safe from any thread.</summary>
        public static void Mark(string what)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + what;
            lock (Sync)
            {
                Ring[_next] = line;
                _next = (_next + 1) % Capacity;
            }
        }

        public static void Start()
        {
            _gameThread = Thread.CurrentThread;
            _stop = false;
            Interlocked.Exchange(ref _lastTick, Stopwatch.GetTimestamp());
            _watchdog = new Thread(Watch) { IsBackground = true, Name = "Weather Surfaces watchdog" };
            _watchdog.Start();
        }

        public static void Stop()
        {
            _stop = true;
        }

        /// <summary>Game thread, every update.</summary>
        public static void Tick()
        {
            long now = Stopwatch.GetTimestamp();
            long last = Interlocked.Exchange(ref _lastTick, now);
            _stackLoggedForTick = 0;
            _hitchLoggedForTick = 0;

            double gap = (now - last) / (double)Stopwatch.Frequency;
            if (gap < StallSeconds || last == 0 || _reports >= MaxReports)
                return;

            _reports++;
            Plugin.Log("The game thread stalled for " + gap.ToString("0.0", CultureInfo.InvariantCulture)
                + " s (between two plugin updates). Recent plugin activity, oldest first:\n" + Dump());
        }

        public static string Dump()
        {
            var sb = new StringBuilder();
            lock (Sync)
            {
                for (int i = 0; i < Capacity; i++)
                {
                    string line = Ring[(_next + i) % Capacity];
                    if (line != null)
                        sb.Append("    ").AppendLine(line);
                }
            }

            return sb.Length == 0 ? "    (nothing recorded)" : sb.ToString().TrimEnd();
        }

        private static void Watch()
        {
            try
            {
                while (!_stop)
                {
                    // Looking every 20 ms while hitches are being hunted (a few are caught, then it
                    // goes back to twice a second).
                    bool hunting = Perf.Enabled && _hitchStacks < MaxHitchStacks;
                    Thread.Sleep(hunting ? 20 : 500);
                    if (_stop)
                        return;

                    double stuck = (Stopwatch.GetTimestamp() - Interlocked.Read(ref _lastTick)) / (double)Stopwatch.Frequency;
                    SeeDrawing(stuck);

                    // A short stall: what is the game thread doing 90 ms into an update that should take 16?
                    if (hunting && stuck > 0.09 && stuck < 1.0 && _hitchLoggedForTick == 0 && Interlocked.Read(ref _lastTick) != 0)
                    {
                        _hitchLoggedForTick = 1;
                        _hitchStacks++;
                        Plugin.Log("Hitch: " + (stuck * 1000.0).ToString("0", CultureInfo.InvariantCulture) + " ms into a stalled game update, the game thread is in:\n" + CaptureStack(_gameThread, 30));
                    }

                    if (stuck < HangSeconds || _reports >= MaxReports)
                        continue;

                    // Said once when it has been stuck five seconds, and then again every twenty for as long as it stays
                    // stuck, with more of the stack. (It used to be said once and never again until the next update: the
                    // game hung for good while loading a world, long after the one report had been spent on an ordinary
                    // slow part of the load, and nothing was written about where it was.)
                    long nowTicks = Stopwatch.GetTimestamp();
                    if (_stackLoggedForTick != 0 && (nowTicks - _lastStackTicks) / (double)Stopwatch.Frequency < 20.0)
                        continue;

                    bool again = _stackLoggedForTick != 0;
                    _stackLoggedForTick = 1;
                    _lastStackTicks = nowTicks;
                    _reports++;
                    Plugin.Log("The game thread has not updated for " + stuck.ToString("0.0", CultureInfo.InvariantCulture)
                        + " s. It is currently in:\n" + CaptureStack(_gameThread, again ? 45 : 14)
                        + "\nRecent plugin activity, oldest first:\n" + Dump());
                }
            }
            catch (Exception ex)
            {
                Plugin.Log("Watchdog stopped: " + ex.Message);
            }
        }

        // Thread.Suspend / StackTrace(Thread) are obsolete because they can deadlock a healthy program; this is
        // only used once the game thread has already been stuck for seconds, and it is the only in-process way
        // on .NET Framework to see another thread's stack. (Same approach as the hot-reload hang recorder.)
#pragma warning disable 618
        private static string CaptureStack(Thread thread)
        {
            return CaptureStack(thread, 14);
        }

        private const int MaxHitchStacks = 8;
        private static int _hitchStacks, _hitchLoggedForTick;

        private static string CaptureStack(Thread thread, int most)
        {
            if (thread == null)
                return "    (game thread unknown)";

            bool suspended = false;
            try
            {
                thread.Suspend();
                suspended = true;
                var stack = new StackTrace(thread, false);
                thread.Resume();        // (before its names are looked up: that takes locks which the thread may hold)
                suspended = false;
                string[] frames = stack.ToString().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                var sb = new StringBuilder();
                for (int i = 0; i < frames.Length && i < most; i++)
                    sb.Append("    ").AppendLine(frames[i].Trim());
                return sb.ToString().TrimEnd();
            }
            catch (Exception ex)
            {
                return "    (could not capture: " + ex.GetType().Name + ": " + ex.Message + ")";
            }
            finally
            {
                if (suspended)
                {
                    try
                    {
                        thread.Resume();
                    }
                    catch
                    {
                    }
                }
            }
        }
#pragma warning restore 618
    }
}
