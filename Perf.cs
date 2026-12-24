using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace WeatherSurfaces
{
    /// <summary>
    /// Where the plugin's time goes. Each piece of regular work is timed; anything that takes
    /// longer than a few milliseconds in one go is written to the game log as it happens ("Slow:"),
    /// and every ten seconds a line gives the average and the worst of each piece, with how many
    /// garbage collections the game ran in that time. For finding what causes a hitch.
    /// Costs a few timer reads a frame.
    /// </summary>
    internal static class Perf
    {
        private sealed class Stat
        {
            public int Count;
            public double Total, Worst;
        }

        private static readonly object Sync = new object();
        private static readonly Dictionary<string, Stat> Stats = new Dictionary<string, Stat>();
        private static long _lastReport, _slowWindow;
        private static int _slowInWindow;
        private static int _gc0, _gc1, _gc2;

        /// <summary>On only while a test wants every timer (OneTest.cs, GameTest.cs). Off, each timer is one test and nothing is logged.</summary>
        public static volatile bool Enabled;

        /// <summary>The timers run for the test in the game (OneTest.cs): nothing of theirs goes to the log.</summary>
        public static volatile bool Quiet;

        public static long Now()
        {
            return Stopwatch.GetTimestamp();
        }

        /// <summary>A made-up clock, for the check that takes the test through its whole course outside the game.</summary>
        internal static Func<long> TestClock;

        /// <summary>The clock the test in the game goes by: the frame's and the update's marks, its parts, its rows.</summary>
        internal static long Tick() => TestClock != null ? TestClock() : Stopwatch.GetTimestamp();

        /// <summary>Records that `name` took from `started` until now. Logs it at once if it was over `slowMs`.</summary>
        public static void Took(string name, long started, double slowMs = 4.0)
        {
            if (!Enabled)
                return;

            long now = Stopwatch.GetTimestamp();
            double ms = (now - started) * 1000.0 / Stopwatch.Frequency;
            if (PerfTrace.On) PerfTrace.Put("cpu", name, ms);
            bool report = false;
            lock (Sync)
            {
                if (!Stats.TryGetValue(name, out Stat stat))
                    Stats[name] = stat = new Stat();
                stat.Count++;
                stat.Total += ms;
                if (ms > stat.Worst)
                    stat.Worst = ms;

                if (ms > slowMs && !Quiet)
                {
                    // At most eight of these a second, so a bad patch cannot flood the log.
                    if (now - _slowWindow > Stopwatch.Frequency)
                    {
                        _slowWindow = now;
                        _slowInWindow = 0;
                    }

                    report = _slowInWindow++ < 8;
                }
            }

            if (report)
                Plugin.Log("Slow: " + name + " took " + ms.ToString("0.0", CultureInfo.InvariantCulture) + " ms.");
        }

        // ---- gaps ----------------------------------------------------------------------------------------------
        //
        // A hitch is a frame, or a game update, that came much later than the ones before it. Each
        // one is written to the log as it happens, with how much of that wait was this plugin's own
        // work on that thread. If the plugin's share is small, the stall came from somewhere else.

        private static long _lastFrame, _lastUpdate, _renderSpent, _gameSpent;
        private static double _usualFrame = 16.0;
        private static int _gapGc0, _gapGc1, _gapGc2, _gapsLogged;
        private static long _gapWindow;

        /// <summary>Render thread: adds to the plugin's own share of the frame being drawn.</summary>
        public static void RenderSpent(long started)
        {
            if (!Enabled)
                return;

            System.Threading.Interlocked.Add(ref _renderSpent, Stopwatch.GetTimestamp() - started);
        }

        public static void GameSpent(long started)
        {
            if (!Enabled)
                return;

            long spent = Stopwatch.GetTimestamp() - started;
            _gameSpent += spent;
            if (PerfTrace.On) PerfTrace.Put("update", "plugin_ms", PerfTrace.Ms(spent));
            if (TestTally.On)
                TestTally.Update(spent * 1000.0 / Stopwatch.Frequency);
        }

        private static bool MayLogGap(long now)
        {
            if (Quiet)
                return false;

            if (now - _gapWindow > Stopwatch.Frequency * 10)
            {
                _gapWindow = now;
                _gapsLogged = 0;
            }

            return _gapsLogged++ < 12;
        }

        private static string CollectionsSince()
        {
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            string text = (g0 - _gapGc0) + " small, " + (g1 - _gapGc1) + " medium, " + (g2 - _gapGc2) + " full";
            _gapGc0 = g0;
            _gapGc1 = g1;
            _gapGc2 = g2;
            return text;
        }

        /// <summary>Render thread, once a frame, first thing.</summary>
        public static void FrameMark()
        {
            if (!Enabled && PerfTrace.Level == PerfTrace.Off)
                return;

            long now = Tick();
            long last = _lastFrame;
            _lastFrame = now;
            long spent = System.Threading.Interlocked.Exchange(ref _renderSpent, 0);
            PerfTrace.Next(now, last, spent);
            if (last == 0 || !Enabled)
                return;

            double ms = (now - last) * 1000.0 / Stopwatch.Frequency;
            if (TestTally.On)
                TestTally.Frame(ms, VRageRender.MyRenderProxy.GPUTimeSmooth);
            if (ms > 25.0 && ms > _usualFrame * 2.5 && ms < 5000.0)
            {
                if (MayLogGap(now))
                    Plugin.Log("Hitch: a frame took " + ms.ToString("0", CultureInfo.InvariantCulture) + " ms (usual " + _usualFrame.ToString("0.0", CultureInfo.InvariantCulture)
                        + "). This plugin's drawing work in it: " + (spent * 1000.0 / Stopwatch.Frequency).ToString("0.0", CultureInfo.InvariantCulture)
                        + " ms. Garbage collections since the last hitch: " + CollectionsSince() + ".");
            }
            else
            {
                _usualFrame += (ms - _usualFrame) * 0.05;
            }
        }

        /// <summary>Game thread, once an update, first thing.</summary>
        public static void UpdateMark()
        {
            if (!Enabled && PerfTrace.Level == PerfTrace.Off)
                return;

            long now = Tick();
            long last = _lastUpdate;
            _lastUpdate = now;
            long spent = _gameSpent;
            _gameSpent = 0;
            if (last == 0)
                return;

            double ms = (now - last) * 1000.0 / Stopwatch.Frequency;
            FrameLimits.Update(ms);
            if (!Enabled)
                return;
            if (ms > 40.0 && ms < 5000.0 && MayLogGap(now))
                Plugin.Log("Hitch: the game went " + ms.ToString("0", CultureInfo.InvariantCulture) + " ms between two updates (usual 16.7). This plugin's work in the update before: "
                    + (spent * 1000.0 / Stopwatch.Frequency).ToString("0.0", CultureInfo.InvariantCulture) + " ms.");

            if (ms > 100.0 && ms < 5000.0 && !Quiet)
                Scripts.LogSlowest();
        }

        /// <summary>Game thread, every update: the ten-second summary.</summary>
        public static void Report()
        {
            if (!Enabled)
                return;

            long now = Stopwatch.GetTimestamp();
            if (_lastReport == 0)
            {
                _lastReport = now;
                _gc0 = GC.CollectionCount(0);
                _gc1 = GC.CollectionCount(1);
                _gc2 = GC.CollectionCount(2);
                return;
            }

            if (now - _lastReport < Stopwatch.Frequency * 10)
                return;

            _lastReport = now;
            var text = new StringBuilder("Perf, last 10 s (average / worst ms, times run):");
            lock (Sync)
            {
                var names = new List<string>(Stats.Keys);
                names.Sort((a, b) => Stats[b].Worst.CompareTo(Stats[a].Worst));
                foreach (string name in names)
                {
                    Stat stat = Stats[name];
                    if (stat.Count == 0)
                        continue;

                    text.Append(' ').Append(name).Append(' ')
                        .Append((stat.Total / stat.Count).ToString("0.00", CultureInfo.InvariantCulture)).Append('/')
                        .Append(stat.Worst.ToString("0.0", CultureInfo.InvariantCulture)).Append(" x").Append(stat.Count).Append(';');
                }

                Stats.Clear();
            }

            int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
            text.Append(" Garbage collections: ").Append(gc0 - _gc0).Append(" small, ").Append(gc1 - _gc1).Append(" medium, ").Append(gc2 - _gc2).Append(" full.");
            _gc0 = gc0;
            _gc1 = gc1;
            _gc2 = gc2;
            if (!Quiet)
                Plugin.Log(text.ToString());
        }
    }
}
