using System;
using System.Diagnostics;
using System.Globalization;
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
                string[] frames = new StackTrace(thread, false).ToString().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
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
