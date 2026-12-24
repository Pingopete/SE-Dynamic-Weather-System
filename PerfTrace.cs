using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace WeatherSurfaces
{
    // The recorder of the one test (OneTest.cs): numeric rows, handed over by the game's threads and written by a thread of its own. Nobody who
    // hands one over opens a file, waits for the card or makes a text.
    //
    // THE FILE. Tab-separated, one row to a line, packed (.gz) when the test writes it; the first line names the columns:
    //
    //   elapsed_ms  frame  thread  kind  name  a  b  c  d  e  f
    //
    // An empty cell is a number that was not known. Where a kind has several numbers its name lists what a to f are, by commas. The kinds:
    //
    //   start, end          name: the build; why it ended                     a: load number; rows dropped
    //   part, part_end      name: clean, costs, detail, walk, clean again     a: how long it was to last, ms. Only frames between the two count
    //   clean               name: the part. One row a frame of a clean part (kept in memory, written when all is over)
    //                       a: the frame's time  b: drawing  c: standing in Present  d: held up by the card  e: other waits, all ms
    //   clean_game          name: the part. One row an update of the game     a: time since the last  b: its own work, ms  c: 1 if frames wait for it
    //   clean_sum           name: the part   a, b, c: collections of the three kinds  d: metres moved  e: degrees turned  f: the clock's speed (least)
    //   clean_more          name: the part   a: the clock's speed (most)  b: frame cap  c: VSync  d: 1 if the window was not in front  e: frames not kept
    //   frame_test          name: what is left out or held (FrameTest)        a: hold  b: trial  c: ms into the hold  d: ms thrown away  e: its length  f: how many holds
    //   trial               name: what a trial was, "name|key|card|skip|held|what it says"   a: trial  b: 1 if judged by the whole frame
    //   frame, limits, game the frame's time, what it waited for, the game thread (costs, detail, walk)
    //   stage, window       a: ms on the card between two points of the frame (costs, detail, walk)
    //   gpu, detail, pass   a: ms on the card of one of our passes, a part of one, one of the game's passes (detail, walk)
    //   cpu, update         a: ms of one of our jobs on a thread of the game's; all of them in one update
    //   setting             name: "key=value", every setting as the test began
    //   setting_was         name: "key: before, now", what has changed since the test before
    //   say                 name: "about: a line of text" (what the card holds, the planet, the weather, faults ...)
    //   texture             name: a large texture   a: bytes   b: ms of the small reading test   c: 1 if it lies in the PC's memory
    //   memory, card_memory once a second, bytes
    //   any other           rows of the parts themselves, and those of PerfRows.cs: the name says what the numbers are
    //
    // tools/perf-report.js reads it, OneTestReport.FromFile makes the test's report of it again.
    internal static class PerfTrace
    {
        /// <summary>What is measured now. Off: nothing, in every ordinary frame. Clean: the time of each frame, into memory (OneTest.Clean.cs). Costs: the few card timers that tell where the frame goes. All: everything.</summary>
        internal const int Off = 0, Clean = 1, Costs = 2, All = 3;

        private static Session _active;
        private static volatile int _level;
        private static volatile string _status = "No recording yet.";
        private static long _frame, _rows;

        internal static int Level => _level;
        internal static bool On => _level == All;
        internal static bool Timed => _level >= Costs;
        internal static long Frame => Interlocked.Read(ref _frame);
        internal static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        /// <summary>Rows taken since the plugin was loaded: for the check that counts them.</summary>
        internal static long Rows => Interlocked.Read(ref _rows);

        // Optional breakdowns inside an existing CPU call. Zero is the disabled
        // sentinel so a normal frame never pays for these clock reads or trace writes.
        internal static void Leg(ref long start, string label)
        {
            if (start == 0) return;
            long now = Perf.Now();
            Put("cpu", label, Ms(now - start));
            start = now;
        }

        // ---- who starts and ends it ---------------------------------------------------------------------------------------

        /// <summary>For the checks outside the game: everything, into a plain file in that folder, until Stop.</summary>
        internal static string Start(string directory, bool flash = false)
        {
            var s = new Session(Path.Combine(directory, NewName()), false) { Flash = flash, WasEnabled = Perf.Enabled };
            if (Interlocked.CompareExchange(ref _active, s, null) != null) return "Already recording.";
            if (flash) FlashGrid.Again();
            Perf.Enabled = true;
            _level = All;
            s.Begin();
            return "Recording to " + s.Name + ".";
        }

        internal static string Stop(string reason)
        {
            Session s = Volatile.Read(ref _active);
            if (s == null || !ReferenceEquals(Interlocked.CompareExchange(ref _active, null, s), s)) return _status;
            _level = Off;
            Perf.Enabled = s.WasEnabled;
            _status = "Finishing " + s.Name;
            s.Finish(reason, null);
            return "Recording stopped. " + s.Name + " (dropped " + s.Dropped + ")";
        }

        private static string NewName() => "flight-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tsv";

        /// <summary>The test takes the recorder. Nothing is opened or begun before the test asks for more than the clean timing, or ends. False: it is taken.</summary>
        internal static bool Take(Session s) => Interlocked.CompareExchange(ref _active, s, null) == null;

        /// <summary>The test says what is measured from here on. Only while the recorder is that test's.</summary>
        internal static void Go(Session s, int level)
        {
            if (!ReferenceEquals(Volatile.Read(ref _active), s)) return;
            if (level >= Costs) s.Begin();
            s.Rest(level < Costs);
            _level = level;
        }

        /// <summary>The test lets it go: nothing is measured any more, and the writer ends with what `last` still has to say.</summary>
        internal static void Leave(Session s, string reason, Action<Session.Writes> last)
        {
            if (!ReferenceEquals(Interlocked.CompareExchange(ref _active, null, s), s)) return;
            _level = Off;
            s.Begin();
            s.Finish(reason, last);
        }

        internal static bool TakingFlash => _level == All && Volatile.Read(ref _active)?.Flash == true;

        /// <summary>The overlay's switch for this frame: how the shelter is looked up, and what the test leaves out just now (FrameTest.Material).</summary>
        internal static int MaterialMode() => RainDirections.Selector | FrameTest.Material;

        // ---- rows ---------------------------------------------------------------------------------------------------------

        // FrameMark runs before any passes. A frame's interval is known at the NEXT mark.
        internal static void Next(long now, long previous, long spent)
        {
            long id = Interlocked.Increment(ref _frame);
            if (_level == Clean)
            {
                OneTest.CleanFrame(now);
                return;
            }
            Session s = Volatile.Read(ref _active);
            if (s == null || previous < s.Started) return;
            Put("frame", "interval_ms,render_hooks_ms,gen0,gen1,gen2", Ms(now - previous), Ms(spent),
                GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), frame: id - 1);
        }

        /// <summary>Drawing thread, once a frame, straight after the frame is counted and before anything of it is drawn.</summary>
        internal static void BeginFrame()
        {
            if (_level != Off) OneTest.FrameBegins();
            // (The PERFORMANCE page's steps for this frame, as set or as held just now.)
            PerfPage.NextFrame();
        }

        internal static void Put(string kind, string name, double a = double.NaN, double b = double.NaN,
            double c = double.NaN, double d = double.NaN, double e = double.NaN, double f = double.NaN, long frame = -1)
        {
            if (_level < Costs) return;
            var s = Volatile.Read(ref _active);
            if (s == null) return;
            long id = frame < 0 ? Frame : frame;
            if (id < s.FirstFrame) return; // stale GPU answers from a previous session
            s.Add(new Entry { Frame = id, Kind = kind, Name = name, A = a, B = b, C = c, D = d, E = e, F = f });
        }

        internal struct Entry
        {
            public long Frame, Tick;
            public int Thread;
            public string Kind, Name;
            public double A, B, C, D, E, F;
        }

        internal sealed class Session
        {
            /// <summary>A row written by the writer itself: before the first of the game's, or after the last.</summary>
            internal delegate void Writes(string kind, string name, double a = double.NaN, double b = double.NaN, double c = double.NaN, double d = double.NaN, double e = double.NaN, double f = double.NaN, long frame = 0);

            internal bool Flash, WasEnabled;
            internal readonly long Started = Perf.Tick(), FirstFrame = PerfTrace.Frame + 1;
            internal readonly string Path, Name;

            /// <summary>The writer's thread: what stands at the head of the file, every row as it is written, and what is done when the file is closed (why it ended, what went wrong or null; the answer is for the log).</summary>
            internal Action<Writes> Head;
            internal OneTestReport Reader;
            internal Func<string, string, string> Done;

            private readonly bool _packed;
            private readonly object _gate = new object();
            private Entry[] _pending = new Entry[8192], _batch = new Entry[8192];
            private int _count;
            private bool _begun, _resting;
            private volatile bool _dry = true;
            private string _end;
            private volatile string _broke;
            private Action<Writes> _last;
            internal int Dropped;
            private const string Columns = "elapsed_ms\tframe\tthread\tkind\tname\ta\tb\tc\td\te\tf";
            private const long Limit = 512L * 1024 * 1024;

            /// <summary>For the check: a smaller one. 0: none.</summary>
            internal static long TestLimit;

            internal Session(string path, bool packed)
            {
                Path = path;
                Name = System.IO.Path.GetFileName(path);
                _packed = packed;
            }

            /// <summary>Why nothing more can be written, or null. The test that this is of ends by it (OneTest.Why), and the writer waits for that: what the test says at its end belongs in the report too.</summary>
            internal string Broke => _broke;

            // The writer's thread. Gives why the test ended. (What is handed over meanwhile is lost.)
            private string Over(string why)
            {
                lock (_gate)
                {
                    _broke = why;
                    Dropped += _count;
                    _count = 0;
                    while (_end == null) Monitor.Wait(_gate);
                    return _end;
                }
            }

            /// <summary>Everything handed over so far is written, and the writer sleeps until it is woken.</summary>
            internal bool Asleep => !_begun || (_resting && _dry);

            /// <summary>For the check, whose made-up seconds go by faster than the writer looks up: how many rows are still to be written, and the writer is woken for them.</summary>
            internal int Behind { get { lock (_gate) { if (_count > 0) Monitor.Pulse(_gate); return _count; } } }

            internal void Begin()
            {
                lock (_gate)
                {
                    if (_begun) return;
                    _begun = true;
                }
                new Thread(Write) { IsBackground = true, Name = "Weather Surfaces performance log", Priority = Perf.TestClock == null ? ThreadPriority.BelowNormal : ThreadPriority.Normal }.Start();       // (under the game's threads; a check has no game, and waits for it)
            }

            internal void Rest(bool rest)
            {
                lock (_gate)
                {
                    if (_resting == rest) return;
                    _resting = rest;
                    _dry = false;
                    Monitor.Pulse(_gate);
                }
            }

            internal void Add(Entry row)
            {
                Interlocked.Increment(ref _rows);
                lock (_gate)
                {
                    if (_end != null || _broke != null) return;
                    if (_count == _pending.Length) { Dropped++; return; }
                    row.Tick = Perf.Tick();
                    row.Thread = Thread.CurrentThread.ManagedThreadId;
                    _pending[_count++] = row;
                }
            }

            internal void Finish(string reason, Action<Writes> last)
            {
                lock (_gate) { _last = last; _end = reason; Monitor.Pulse(_gate); }
            }

            // No per-sample numeric strings on the .NET Framework. Four fractional digits in ms.
            private readonly char[] _digits = new char[32];
            private void Number(TextWriter writer, double value)
            {
                if (double.IsNaN(value) || Math.Abs(value) > 9e14) return;
                long n = (long)Math.Round(Math.Abs(value) * 10000);
                if (value < 0 && n != 0) writer.Write('-');
                int pos = _digits.Length;
                if (n % 10000 != 0)
                {
                    for (int i = 0; i < 4; i++, n /= 10) _digits[--pos] = (char)('0' + n % 10);
                    _digits[--pos] = '.';
                }
                else n /= 10000;
                do { _digits[--pos] = (char)('0' + n % 10); n /= 10; } while (n != 0);
                writer.Write(_digits, pos, _digits.Length - pos);
            }

            private void Line(TextWriter w, in Entry r)
            {
                Number(w, Ms(r.Tick - Started)); w.Write('\t'); Number(w, r.Frame); w.Write('\t');
                Number(w, r.Thread); w.Write('\t'); w.Write(r.Kind); w.Write('\t'); w.Write(r.Name);
                w.Write('\t'); Number(w, r.A); w.Write('\t'); Number(w, r.B); w.Write('\t'); Number(w, r.C);
                w.Write('\t'); Number(w, r.D); w.Write('\t'); Number(w, r.E); w.Write('\t'); Number(w, r.F);
                w.Write('\n');
                Reader?.Take(r.Frame, r.Kind, r.Name, r.A, r.B, r.C, r.D, r.E, r.F);
            }

            private static string Plain(string text) => text == null ? "" : text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

            private void Write()
            {
                string end = null, wrong = null;
                TextWriter to = TextWriter.Null;
                bool headed = false, lasted = false;
                Writes own = (kind, name, a, b, c, d, e, f, frame) =>
                {
                    var row = new Entry { Tick = Perf.Tick(), Frame = frame > 0 ? frame : Frame, Kind = kind, Name = Plain(name), A = a, B = b, C = c, D = d, E = e, F = f };
                    try { Line(to, in row); }
                    catch (IOException ex) when (lasted && wrong == null)
                    {
                        // (It broke off among the last rows: the report still gets them all.)
                        wrong = ex.Message;
                        to = TextWriter.Null;
                        Line(to, in row);
                    }
                };
                void First()
                {
                    headed = true;
                    own("start", Plugin.BuildStamp ?? "offline", Plugin.LoadGeneration);
                    Head?.Invoke(own);
                }

                void Last()
                {
                    lasted = true;
                    _last?.Invoke(own);
                    own("end", end, Dropped);
                }

                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path) ?? ".");
                    using (var output = new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536))
                    using (Stream into = _packed ? new GZipStream(output, CompressionLevel.Fastest) : (Stream)output)
                    using (var w = new StreamWriter(into, new UTF8Encoding(false), 32768))
                    {
                        to = w;
                        w.Write(Columns);
                        w.Write('\n');
                        First();
                        long lastMemory = 0;
                        while (true)
                        {
                            int n;
                            bool rests;
                            lock (_gate)
                            {
                                // (While the clean timing runs this thread does not so much as look up.)
                                if (_end == null && _count == 0 && _resting && _dry)
                                    while (_end == null && _resting) Monitor.Wait(_gate);
                                else if (_end == null && !_resting) Monitor.Wait(_gate, 200);
                                var swap = _pending; _pending = _batch; _batch = swap;
                                n = _count; _count = 0; end = _end;
                                rests = _resting;
                            }
                            for (int i = 0; i < n; i++) Line(w, in _batch[i]);
                            GpuMemory.Reading m = rests ? null : GpuMemory.Last;
                            if (m != null && lastMemory != m.Stamp)
                            {
                                lastMemory = m.Stamp;
                                own("memory", "own_bytes,local_bytes,budget_bytes,shared_bytes,private_bytes,age_ms", m.Ours, m.Card ? m.LocalUsed : -1, m.Card ? m.LocalBudget : -1,
                                    m.Card ? m.SharedUsed : -1, m.Private, Ms(Stopwatch.GetTimestamp() - m.Stamp));
                                // Where our data really lies, by Windows' own count (CardGauge.cs): what is in the PC's memory and was not put there on purpose was pushed out of the card.
                                own("card_memory", "pushed_out_bytes,own_card_bytes,own_pc_bytes,card_fill_bytes,card_size_bytes,game_textures_bytes", m.True.There ? m.Pushed : -1, m.True.There ? m.True.Card : -1,
                                    m.True.There ? m.True.Main : -1, m.True.There ? m.True.Fill : -1, m.True.There ? m.True.Size : -1, GameTextures.Now);
                            }
                            if (n > 0) w.Flush();
                            if (rests && n == 0) _dry = true;
                            if (end == null && output.Position < (TestLimit > 0 ? TestLimit : Limit)) continue;
                            if (end == null && Done != null)
                                end = Over("the data file reached its limit of " + (Limit >> 20) + " MB");
                            else if (end == null)
                            {
                                end = "size limit";
                                lock (_gate) { _end = end; Dropped += _count; }
                            }
                            Last();
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    wrong = ex.Message;
                }
                if (wrong != null && Done != null)
                {
                    end = Over("the data file broke off");
                    // (Nothing goes into the file any more, but the report is made of what the reader is told.)
                    to = TextWriter.Null;
                    try
                    {
                        if (!headed) First();
                        if (!lasted) Last();
                    }
                    catch (Exception) { }
                }
                string result = wrong != null ? "Recording failed: " + wrong : "Saved " + Name + " (" + end + ", dropped " + Dropped + ").";
                // (A plain recording whose file broke lets go by itself. The test sees to its own end.)
                if (Done == null && ReferenceEquals(Interlocked.CompareExchange(ref _active, null, this), this))
                {
                    _level = Off;
                    Perf.Enabled = WasEnabled;
                }
                try { if (Done != null) result = Done(end, wrong) ?? result; }
                catch (Exception ex) { result += " " + ex.Message; }
                _status = result;
                try { Plugin.Log(result); } catch { }
            }
        }

        // ---- what is said in the chat --------------------------------------------------------------------------------------

        private static readonly ConcurrentQueue<string> Said = new ConcurrentQueue<string>();
        internal static void Say(string text) => Said.Enqueue(text);

        /// <summary>Game thread: the next line for the chat, or null.</summary>
        internal static string NextSaid() => Said.TryDequeue(out string text) ? text : null;
    }
}
