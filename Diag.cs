using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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
    ///   - Trails: the game thread, the drawing thread and the weather's stepping thread each write where they are as they
    ///     enter the big steps of the plugin (Trail.At: two writes into a small ring, no lock). Nobody is ever stopped to be
    ///     looked at. (Until 17 December the watchdog took stacks by Thread.Suspend; at 20:43 it suspended the drawing thread
    ///     in the middle of the cloud map's plan and never came back from reading its stack, and a one-second stall became a
    ///     freeze for good: docs-research/refactor/hangs/2026-12-17-2043-threads.txt.)
    ///   - A watchdog thread. Each time the game thread stops updating is a "spell". From a second into a spell the
    ///     watchdog notes twice a second where the drawing thread's trail stands; from five seconds it writes the three
    ///     trails, the frames begun and the memory, again while the spell lasts; and when the game updates again it writes
    ///     one line with how long the spell was (a short one gets the recent plugin activity with it).
    ///   - What is said is counted per spell, and the spells are counted per load, with loading (no world yet at the
    ///     last update) and play counted apart: on 17 December the 82-s world load spent the old per-session count.
    ///   - A spell of play that reaches five seconds is also written straight to a file of its own,
    ///     %APPDATA%\SpaceEngineers\WeatherSurfaces\hang-&lt;time&gt;.txt (a loading spell only from two minutes on), in
    ///     case it is the game log that is locked; the game log itself is written from a thread of its own, so the
    ///     watchdog never waits on it.
    ///   - Video memory (GpuMemory.cs): the card's use and budget, what was pushed out to system memory and the plugin's own
    ///     textures and buffers, read every five seconds on a thread of its own; once a minute in play, at once when the card
    ///     is full, and in every hang report and spell's end line (at the start, now, and the highest in the minute before).
    ///
    /// While the game runs well this costs one comparison per update, a few trail writes per frame and a look at a clock
    /// twice a second.
    /// </summary>
    internal static class Diag
    {
        private const int Capacity = 40;
        private const double StallSeconds = 1.5;       // spells longer than this get their end line
        private const double HangSeconds = 5.0;        // stuck this long: the trails are written
        private const double SeenFrom = 1.0;           // from this far into a spell the drawing thread's trail is sampled

        // Per spell: hang reports at 5, 25, 45, 65, 85 s, then every minute, at most this many. Its end line always.
        private const int ReportsPerSpell = 9;
        private const int SeenMost = 400;              // samples of the drawing trail per spell
        // Per load, play and loading apart: spells that reach five seconds, and shorter stalls (one line each).
        private const int PlayHangSpells = 30, LoadHangSpells = 12;
        private const int PlayStalls = 40, LoadStalls = 15;
        private const double FileLoadingFrom = 120.0;  // a loading spell writes its file only past this

        private static readonly object Sync = new object();
        private static readonly string[] Ring = new string[Capacity];
        private static int _next;

        private static Thread _watchdog;
        private static volatile bool _stop;
        private static long _lastTick;
        private static volatile bool _inWorld;           // as of the last update
        private static int _hitchLoggedForTick;

        // Gaps that ended, put down by the game thread (only gaps of a second and a half or more), said by the watchdog.
        private static readonly ConcurrentQueue<KeyValuePair<long, double>> Ended = new ConcurrentQueue<KeyValuePair<long, double>>();

        /// <summary>Where the hang files go. (A check outside the game points it somewhere else.)</summary>
        internal static string HangFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers", "WeatherSurfaces");

        // ---- trails ----

        /// <summary>
        /// Where one thread is: the last steps it entered, with when. Written by that thread only, read by the watchdog
        /// without a lock (a torn read costs a wrong age on one line, nothing else).
        /// </summary>
        internal sealed class Trail
        {
            private const int Size = 16;
            public readonly string Name;
            private readonly string[] _where = new string[Size];
            private readonly long[] _at = new long[Size];
            private readonly bool[] _done = new bool[Size];
            private int _next;

            public Trail(string name)
            {
                Name = name;
            }

            /// <summary>Entering `where` (a literal: nothing is made), or with done, having finished it. The same again only moves its time.</summary>
            public void At(string where, bool done = false)
            {
                int n = _next, last = (n - 1) & (Size - 1);
                long now = Stopwatch.GetTimestamp();
                if (n > 0 && ReferenceEquals(_where[last], where) && _done[last] == done)
                {
                    Volatile.Write(ref _at[last], now);
                    return;
                }

                _at[n & (Size - 1)] = now;
                _where[n & (Size - 1)] = where;
                _done[n & (Size - 1)] = done;
                Volatile.Write(ref _next, n + 1);
            }

            /// <summary>The last step (only during a spell: it makes a string).</summary>
            public string Last
            {
                get
                {
                    int n = Volatile.Read(ref _next);
                    return n == 0 ? null : (_done[(n - 1) & (Size - 1)] ? "done: " : "") + _where[(n - 1) & (Size - 1)];
                }
            }

            /// <summary>The trail, oldest first, each with how long ago it was entered.</summary>
            public string Tell(int most)
            {
                int n = Volatile.Read(ref _next);
                if (n == 0)
                    return "  The " + Name + " has written nothing yet.";
                long now = Stopwatch.GetTimestamp();
                var sb = new StringBuilder();
                sb.Append("  The ").Append(Name).AppendLine(", the last steps it entered (seconds ago):");
                for (int i = Math.Max(0, n - Math.Min(most, Size)); i < n; i++)
                    sb.Append("    ").Append(((now - Volatile.Read(ref _at[i & (Size - 1)])) / (double)Stopwatch.Frequency).ToString("0.000", CultureInfo.InvariantCulture).PadLeft(9))
                        .Append(_done[i & (Size - 1)] ? "  done: " : "  ").AppendLine(_where[i & (Size - 1)]);
                return sb.ToString().TrimEnd();
            }
        }

        /// <summary>The game thread (Plugin.Update), the drawing thread (each frame of the plugin's drawing), the weather's stepping thread.</summary>
        public static readonly Trail Game = new Trail("game thread"), Draw = new Trail("drawing thread"), Weather = new Trail("weather stepping thread");

        private static long _drawn;                     // frames begun

        /// <summary>The drawing thread, as a frame begins.</summary>
        public static void Drawing()
        {
            Interlocked.Increment(ref _drawn);
            Draw.At("frame begun (ShelterFeed.OnFrame)");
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
            _stop = false;
            Interlocked.Exchange(ref _lastTick, Stopwatch.GetTimestamp());
            _watchdog = new Thread(Watch) { IsBackground = true, Name = "Weather Surfaces watchdog" };
            _watchdog.Start();
            _writer = new Thread(WriteLog) { IsBackground = true, Name = "Weather Surfaces watchdog log" };
            _writer.Start();
            GpuMemory.Start();
        }

        public static void Stop()
        {
            _stop = true;
            GpuMemory.Stop();
        }

        /// <summary>Whether a world was loaded and running at the last update.</summary>
        internal static bool InWorld => _inWorld;

        /// <summary>Game thread, every update; inWorld: a world is loaded and running.</summary>
        public static void Tick(bool inWorld)
        {
            long now = Stopwatch.GetTimestamp();
            long last = Interlocked.Exchange(ref _lastTick, now);
            _inWorld = inWorld;
            _hitchLoggedForTick = 0;
            Game.At("Plugin.Update begun");

            if (last == 0 || now - last < (long)(StallSeconds * Stopwatch.Frequency))
                return;
            Ended.Enqueue(new KeyValuePair<long, double>(last, (now - last) / (double)Stopwatch.Frequency));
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

        // ---- one spell: the game thread not updating since Start (the watchdog's own) ----
        private sealed class Spell
        {
            public long Start;                  // the last update before it
            public bool Loading;                // no world at that update
            public DateTime Began;
            public long Drawn;                  // frames begun by then
            public long Managed;
            public int Collections;
            public GpuMemory.Reading Card, CardBefore;   // video memory at the start, and the highest in the minute before
            public int Reports;
            public bool Counted;                // against the per-load count of hang spells
            public double LastReport;           // seconds into the spell
            public string File;                 // once it is being written to
            public StringBuilder Kept;          // what was said, for a file not yet begun
            public int Seen;
            public readonly Dictionary<string, int> SeenAt = new Dictionary<string, int>();
        }

        private static Spell _spell;
        private static int _playHangs, _loadHangs, _playStalls, _loadStalls;
        private const int MaxHitches = 8;
        private static int _hitches;

        private static void Watch()
        {
            try
            {
                while (!_stop)
                {
                    // Looking every 20 ms while hitches are being hunted (a few are caught, then it
                    // goes back to twice a second).
                    bool hunting = Perf.Enabled && !Perf.Quiet && _hitches < MaxHitches;
                    Thread.Sleep(hunting ? 20 : 500);
                    if (_stop)
                        return;

                    long tick = Interlocked.Read(ref _lastTick);
                    while (Ended.TryDequeue(out var ended))
                        End(ended.Key, ended.Value);
                    if (_spell != null && _spell.Start != tick)
                        End(_spell.Start, -1);          // (over before a second and a half; nothing to say)
                    if (tick == 0)
                        continue;

                    double stuck = (Stopwatch.GetTimestamp() - tick) / (double)Stopwatch.Frequency;

                    // A short stall: where is the game thread 90 ms into an update that should take 16?
                    if (hunting && stuck > 0.09 && stuck < 1.0 && _hitchLoggedForTick == 0)
                    {
                        _hitchLoggedForTick = 1;
                        _hitches++;
                        Say("Hitch: " + (stuck * 1000.0).ToString("0", CultureInfo.InvariantCulture) + " ms into a stalled game update.\n" + Game.Tell(6) + "\n" + Draw.Tell(6));
                    }

                    if (stuck < SeenFrom)
                        continue;
                    if (_spell == null)
                        _spell = new Spell
                        {
                            Start = tick, Loading = !_inWorld, Began = DateTime.Now.AddSeconds(-stuck), Drawn = Interlocked.Read(ref _drawn),
                            Managed = GC.GetTotalMemory(false), Collections = GC.CollectionCount(2),
                            Card = GpuMemory.Last, CardBefore = GpuMemory.Peak(),
                        };

                    if (_spell.Seen < SeenMost)
                    {
                        string at = Draw.Last ?? "(nothing yet)";
                        _spell.Seen++;
                        _spell.SeenAt[at] = _spell.SeenAt.TryGetValue(at, out int times) ? times + 1 : 1;
                    }

                    if (stuck >= HangSeconds)
                        Report(_spell, stuck);
                }
            }
            catch (Exception ex)
            {
                Say("Watchdog stopped: " + ex);
            }
        }

        // Whether this spell may still be written about (it is counted once it has its first hang report).
        private static bool HangsLeft(Spell spell)
        {
            return spell.Counted || (spell.Loading ? _loadHangs < LoadHangSpells : _playHangs < PlayHangSpells);
        }

        private static void Report(Spell spell, double stuck)
        {
            if (spell.Reports >= ReportsPerSpell)
                return;
            if (spell.Reports > 0 && stuck - spell.LastReport < (spell.Reports < 5 ? 20.0 : 60.0))
                return;
            if (!spell.Counted)
            {
                if (!HangsLeft(spell))
                    return;
                spell.Counted = true;
                if (spell.Loading)
                    _loadHangs++;
                else
                    _playHangs++;
            }

            bool again = spell.Reports > 0;
            spell.Reports++;
            spell.LastReport = stuck;
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("The game thread has not updated for ").Append(stuck.ToString("0.0", inv)).Append(" s (")
                .Append(spell.Loading ? "loading" : "in play").Append(", report ").Append(spell.Reports).Append(" of at most ").Append(ReportsPerSpell)
                .Append("). The drawing thread began ").Append(Interlocked.Read(ref _drawn) - spell.Drawn).Append(" frames since. ").AppendLine(Memory());
            sb.AppendLine(GpuMemory.TellSpell(spell.Card, spell.CardBefore));
            if (!again)
                sb.Append("  The plugin's own largest on the card: ").AppendLine(GpuMemory.OwnTop.Length == 0 ? "none counted" : GpuMemory.OwnTop);
            sb.AppendLine(Game.Tell(again ? 4 : 8)).AppendLine(Draw.Tell(again ? 8 : 16)).AppendLine(Weather.Tell(again ? 4 : 8));
            if (!again)
                sb.AppendLine("  Recent plugin activity, oldest first:").AppendLine(Dump());
            string text = sb.ToString().TrimEnd();

            if (spell.File == null && (!spell.Loading || stuck >= FileLoadingFrom))
            {
                spell.File = Path.Combine(HangFolder, "hang-" + spell.Began.ToString("yyyy-MM-dd_HH-mm-ss", inv) + (spell.Loading ? "-loading" : "") + ".txt");
                ToFile(spell.File, "Weather Surfaces: the game thread stopped updating at " + spell.Began.ToString("HH:mm:ss", inv)
                    + (spell.Kept != null ? ". What was said before this file was begun:\n" + spell.Kept : "."));
                spell.Kept = null;
            }

            if (spell.File != null)
                ToFile(spell.File, DateTime.Now.ToString("HH:mm:ss", inv) + "  " + text);
            else
                (spell.Kept ?? (spell.Kept = new StringBuilder())).AppendLine(text);
            Say(text);
        }

        // A spell is over (seconds < 0: it was shorter than a second and a half, or its length is unknown).
        private static void End(long start, double seconds)
        {
            Spell spell = _spell != null && _spell.Start == start ? _spell : null;
            if (spell != null)
                _spell = null;
            if (seconds < 0)
                return;

            var inv = CultureInfo.InvariantCulture;
            bool loading = spell != null ? spell.Loading : !_inWorld;
            string line;
            if (spell != null && spell.Reports > 0)
            {
                line = "The game thread is updating again after " + seconds.ToString("0.0", inv) + " s (" + (loading ? "loading" : "in play")
                    + "; " + spell.Reports + " hang report" + (spell.Reports == 1 ? "" : "s") + "; the drawing thread began "
                    + (Interlocked.Read(ref _drawn) - spell.Drawn) + " frames meanwhile).\n" + GpuMemory.TellSpell(spell.Card, spell.CardBefore);
            }
            else
            {
                if (loading ? _loadStalls >= LoadStalls : _playStalls >= PlayStalls)
                    return;
                if (loading)
                    _loadStalls++;
                else
                    _playStalls++;
                line = "The game thread stalled for " + seconds.ToString("0.0", inv) + " s (" + (loading ? "loading" : "in play")
                    + ", between two plugin updates). Recent plugin activity, oldest first:\n" + Dump();
                if (spell != null)
                    line += "\n" + GpuMemory.TellSpell(spell.Card, spell.CardBefore);
            }

            if (spell != null && spell.Seen > 0 && spell.Counted)
                line += "\n" + Seen(spell);
            if (spell != null && spell.File != null)
                ToFile(spell.File, DateTime.Now.ToString("HH:mm:ss", inv) + "  " + line);
            Say(line);
        }

        private static string Seen(Spell spell)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("Where the drawing thread's trail stood while the game thread waited (sampled ").Append(spell.Seen).Append(" times); managed memory ")
                .Append((spell.Managed / 1048576.0).ToString("0", inv)).Append(" -> ").Append((GC.GetTotalMemory(false) / 1048576.0).ToString("0", inv)).Append(" MB, ")
                .Append(GC.CollectionCount(2) - spell.Collections).AppendLine(" full collections:");
            foreach (var one in spell.SeenAt.OrderByDescending(o => o.Value).Take(12))
                sb.Append("    ").Append((100.0 * one.Value / spell.Seen).ToString("0", inv).PadLeft(4)).Append(" %  ").AppendLine(one.Key);
            return sb.ToString().TrimEnd();
        }

        private static string Memory()
        {
            var inv = CultureInfo.InvariantCulture;
            string own;
            try
            {
                using (var self = Process.GetCurrentProcess())
                    own = (self.PrivateMemorySize64 / 1048576.0).ToString("0", inv) + " MB";
            }
            catch (Exception ex)
            {
                own = "(" + ex.GetType().Name + ")";
            }

            return "Process private memory " + own + ", managed " + (GC.GetTotalMemory(false) / 1048576.0).ToString("0", inv) + " MB.";
        }

        // ---- writing: a file straight away, the game log from a thread of its own ----
        private static readonly BlockingCollection<string> ToLog = new BlockingCollection<string>();
        private static Thread _writer;
        private static int _fileFailures;

        private static void ToFile(string path, string text)
        {
            if (_fileFailures >= 3)
                return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, text.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n\r\n");
            }
            catch (Exception ex)
            {
                _fileFailures++;
                ToLog.TryAdd("Could not write " + path + ": " + ex.Message);
            }
        }

        // To the game log (never waited for here).
        internal static void Say(string line)
        {
            ToLog.TryAdd(line);
        }

        private static void WriteLog()
        {
            while (true)
            {
                try
                {
                    if (ToLog.TryTake(out string line, 500))
                        Plugin.Log(line);
                    else if (_stop)
                        return;
                }
                catch
                {
                }
            }
        }
    }
}
