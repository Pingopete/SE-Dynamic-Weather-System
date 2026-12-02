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
                    Thread.Sleep(500);
                    if (_stop)
                        return;

                    double stuck = (Stopwatch.GetTimestamp() - Interlocked.Read(ref _lastTick)) / (double)Stopwatch.Frequency;
                    if (stuck < HangSeconds || _stackLoggedForTick != 0 || _reports >= MaxReports)
                        continue;

                    _stackLoggedForTick = 1;
                    _reports++;
                    Plugin.Log("The game thread has not updated for " + stuck.ToString("0.0", CultureInfo.InvariantCulture)
                        + " s. It is currently in:\n" + CaptureStack(_gameThread)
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
            if (thread == null)
                return "    (game thread unknown)";

            bool suspended = false;
            try
            {
                thread.Suspend();
                suspended = true;
                string[] frames = new StackTrace(thread, false).ToString().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                var sb = new StringBuilder();
                for (int i = 0; i < frames.Length && i < 14; i++)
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
