using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace WeatherSurfaces
{
    // One optional recording per logic generation. Render and game hooks only enqueue numeric
    // events. No file I/O, waits for GPU results or formatting under the producer lock.
    internal static partial class PerfTrace
    {
        private static Session _active;
        private static volatile string _status = "No recording yet.";
        private static long _frame;
        internal static bool On => Volatile.Read(ref _active) != null;
        internal static long Frame => Interlocked.Read(ref _frame);
        internal static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        // Optional breakdowns inside an existing CPU call. Zero is the disabled
        // sentinel so a normal frame never pays for these clock reads or trace writes.
        internal static void Leg(ref long start, string label)
        {
            if (start == 0) return;
            long now = Perf.Now();
            Put("cpu", label, Ms(now - start));
            start = now;
        }

        internal static string Command(string option, string[] args)
        {
            Session s = Volatile.Read(ref _active);
            if (option == "watch") return Watch(s, args.Length > 2 ? args[2].ToLowerInvariant() : null);
            // The watch makes way for a recording: it need not be stopped first.
            string ended = "";
            if (s != null && s.Watching && option != "mark" && option != "status" && option != "stop")
            {
                Finish(s, "a recording began");
                ended = "The watch has ended. ";
                s = null;
            }
            return ended + Order(option, args, s);
        }

        private static string Order(string option, string[] args, Session s)
        {
            switch (option)
            {
                case "start":
                    if (s != null) return "Already recording " + s.Name;
                    return Start(Path.Combine(DataFolder.Weather, "perf"));
                case "directions":
                case "pixels":
                case "faces":
                case "shelter":
                case "materials":
                    if (s != null) return "Already recording. Use /ws perf stop first.";
                    if (!ShaderInstaller.CanTestMaterials || !ShelterFeed.Ready)
                        return "Wait for the built-in overlay and shader reload to finish before testing materials.";
                    if (option == "pixels" && !RainPixels.Supported)
                        return "Pixel capture unavailable. See the Weather Surfaces log for the missing render hooks.";
                    return Begin(Path.Combine(DataFolder.Weather, "perf"), true, option == "shelter",
                        option == "faces" || option == "pixels", option == "pixels", option == "directions");
                case "flash":
                    if (s != null) return "Already recording. Use /ws perf stop first.";
                    return StartFlash(Path.Combine(DataFolder.Weather, "perf"));
                case "frame":
                    if (s != null) return "Already recording. Use /ws perf stop first.";
                    if (!ShaderInstaller.CanTestMaterials || !ShelterFeed.Ready)
                        return "Wait for the built-in overlay and shader reload to finish before testing the frame.";
                    return BeginFrameTest(Path.Combine(DataFolder.Weather, "perf"));
                case "levels":
                    if (s != null) return "Already recording. Use /ws perf stop first.";
                    if (!ShaderInstaller.CanTestMaterials || !ShelterFeed.Ready)
                        return "Wait for the built-in overlay and shader reload to finish before testing the PERFORMANCE page.";
                    return BeginLevelsTest(Path.Combine(DataFolder.Weather, "perf"));
                case "mark":
                    if (s == null) return "Start with /ws perf start.";
                    string label = args.Length > 2 ? string.Join(" ", args, 2, args.Length - 2) : "mark";
                    label = label.Substring(0, Math.Min(100, label.Length)).Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
                    s.Add(new Entry { Frame = Frame, Kind = "mark", Name = label });
                    return "Marked " + label;
                case "status":
                    return s == null ? _status : s.Watching ? "Watching for a part of the frame that gets slower (dropped " + s.Dropped + ")." : "Recording " + s.Name + " (dropped " + s.Dropped + ")";
                case "stop":
                    return Stop("stop");
                default:
                    return "Use /ws perf frame, levels, watch, start, flash, materials, mark <text>, status, stop, on or off.";
            }
        }

        internal static string Start(string directory) => Begin(directory, false);

        private static string Begin(string directory, bool materials, bool shelter = false, bool faces = false, bool pixels = false, bool directions = false)
            => Open(directory, new Session { Materials = materials, Shelter = shelter, Faces = faces, Pixels = pixels, Directions = directions });

        /// <summary>Ten seconds, with the light of the finished sky picture by parts, frame by frame (FlashGrid.cs).</summary>
        internal static string StartFlash(string directory)
        {
            FlashGrid.Again();
            return Open(directory, new Session { Flash = true });
        }

        private static string Open(string directory, Session s)
        {
            if (Interlocked.CompareExchange(ref _active, s, null) != null) return "Already recording.";
            try
            {
                Perf.Enabled = true;
                s.Begin(directory);
                if (s.Flash)
                    return "Recording the flash for ten seconds. Hold the view at which the sky flashes. Cancel with /ws perf stop.";
                if (s.Watching)
                    return "Watching. When a part of the frame gets slower and stays so, it is said here and saved with the 20 seconds before it. It times every frame as a recording does, so end it when done: /ws perf watch off. Leaving the world ends it too.";
                if (s.Frames)
                    return (s.Course.Levels ? "Performance levels started. Hold this view for " : "Frame test started. Hold this view for ") + Math.Ceiling(s.Course.DurationMs / 1000.0).ToString("0", CultureInfo.InvariantCulture)
                        + (s.Course.Levels ? " seconds. Each row of the PERFORMANCE page goes to its lowest for a second and comes back by itself. Your settings are not touched. Cancel with /ws perf stop."
                            : " seconds. Parts of the picture switch off for a second each and come back by themselves. Cancel with /ws perf stop.");
                if (s.Directions)
                    return "Comparing rain shadows with normal rendering for 59 seconds. Keep this view still. Cancel with /ws perf stop.";
                if (s.Pixels)
                    return "Counting rain map hits and fallback reasons. Hold this view for 9 seconds. Cancel with /ws perf stop.";
                if (s.Faces)
                    return "Block wetness test started. Hold this view for 59 seconds. Surface maps alternate with normal rendering. Cancel with /ws perf stop.";
                if (s.Materials)
                    return (s.Shelter ? "Shelter" : "Material") + " test started. Hold this view for 59 seconds. Effects switch off briefly and return automatically. Cancel with /ws perf stop.";
                return "Recording to WeatherSurfaces\\perf\\" + s.Name + ". Use /ws perf stop to finish.";
            }
            catch
            {
                if (ReferenceEquals(Interlocked.CompareExchange(ref _active, null, s), s)) Restore(s);
                throw;
            }
        }

        // The test belongs to this recording alone. Nothing is written to
        // settings or carried across stop, writer failure or hot reload.
        internal const double FlashMs = 10000;
        internal static bool TakingFlash => Volatile.Read(ref _active)?.Flash == true;
        internal static bool TestingShelter => Volatile.Read(ref _active)?.Shelter == true;
        internal static bool TestingFaces => Volatile.Read(ref _active)?.Faces == true;
        internal static bool TestingDirections => Volatile.Read(ref _active)?.Directions == true;
        internal static long PixelSession
        {
            get
            {
                var s = Volatile.Read(ref _active);
                return s != null && s.Pixels && Frame >= s.FirstFrame ? s.Started : 0;
            }
        }

        internal static int MaterialMode()
        {
            var s = Volatile.Read(ref _active);
            // Bit 4 selects projection, independent of the low four material switches.
            // Only explicit comparisons with the old trace need its original path.
            if (s != null && s.Frames) return RainDirections.Selector | FrameTest.Material;
            if (s == null || !s.Materials || Frame < s.FirstFrame) return RainDirections.Selector;
            double elapsed = Ms(Stopwatch.GetTimestamp() - s.Started);
            if (s.Pixels) return elapsed >= 500 && elapsed < 7000 ? RainFaces.Selector : 0;
            int mode = MaterialTest.At(elapsed, out int phase);
            s.Add(new Entry { Frame = Frame, Kind = "material", Name = s.Directions ? (mode == 0 ? "trace reference" : "wind projection") :
                s.Faces ? (mode == 0 ? "pixel reference" : "surface map") : (s.Shelter ? MaterialTest.ShelterNames : MaterialTest.Names)[mode],
                A = phase, B = mode, C = elapsed - phase * MaterialTest.HoldMs });
            if (s.Faces) return mode == 0 ? 0 : RainFaces.Selector;
            if (s.Directions) return mode == 0 ? 0 : RainDirections.Selector;
            return s.Shelter ? MaterialTest.ShelterMode(mode) : (RainDirections.Selector | mode);
        }

        internal static string CheckMaterialTest()
        {
            var s = Volatile.Read(ref _active);
            if (s != null && s.Flash && Ms(Stopwatch.GetTimestamp() - s.Started) >= FlashMs) return Finish(s, "flash complete");
            if (s != null && s.Frames) return CheckFrameTest(s);
            if (s == null || !s.Materials) return null;
            if (!ShaderInstaller.CanTestMaterials || !ShelterFeed.Ready)
                return Finish(s, "material test interrupted");
            if (Ms(Stopwatch.GetTimestamp() - s.Started) < (s.Pixels ? 9000 : MaterialTest.DurationMs)) return null;
            if (s.Pixels) return Finish(s, "pixels complete");
            if (s.Directions) return Finish(s, "directions complete");
            return Finish(s, s.Faces ? "faces complete" : s.Shelter ? "shelter complete" : "materials complete");
        }

        internal static string Stop(string reason) => Finish(Volatile.Read(ref _active), reason);

        private static string Finish(Session s, string reason)
        {
            if (s == null || !ReferenceEquals(Interlocked.CompareExchange(ref _active, null, s), s)) return _status;
            Restore(s);
            _status = s.Watching ? "The watch is ending." : "Finishing " + s.Name;
            s.Finish(reason);
            if (s.Watching) return "The watch has ended.";
            return "Recording stopped. " + s.Name + " (dropped " + s.Dropped + ")";
        }

        // FrameMark runs before any passes. A frame's interval is known at the NEXT mark.
        internal static void Next(long now, long previous, long spent)
        {
            long id = Interlocked.Increment(ref _frame);
            Session s = Volatile.Read(ref _active);
            if (s == null || previous < s.Started) return;
            Put("frame", "interval_ms,render_hooks_ms,gen0,gen1,gen2", Ms(now - previous), Ms(spent),
                GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), frame: id - 1);
        }

        internal static void Put(string kind, string name, double a = double.NaN, double b = double.NaN,
            double c = double.NaN, double d = double.NaN, double e = double.NaN, double f = double.NaN, long frame = -1)
        {
            var s = Volatile.Read(ref _active);
            if (s == null) return;
            if (MemoryTest.Running && kind == "stage" && name == "legacy geometry and materials") MemoryTest.Ground(a);
            long id = frame < 0 ? Frame : frame;
            if (id < s.FirstFrame) return; // stale GPU answers from a previous session
            s.Add(new Entry { Frame = id, Kind = kind, Name = name, A = a, B = b, C = c, D = d, E = e, F = f });
        }

        private struct Entry
        {
            public long Frame, Tick;
            public int Thread;
            public string Kind, Name;
            public double A, B, C, D, E, F;
        }

        private sealed partial class Session
        {
            internal bool Flash, Materials, Shelter, Faces, Pixels, Directions, Frames, Watching;
            internal readonly long Started = Stopwatch.GetTimestamp(), FirstFrame = Frame + 1;
            internal bool WasEnabled = Perf.Enabled;
            internal readonly string Name = NewName();
            private static string NewName() => "flight-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tsv";
            private readonly object _gate = new object();
            private Entry[] _pending = new Entry[8192], _batch = new Entry[8192];
            private int _count;
            private string _end;
            internal int Dropped;
            private const string Head = "elapsed_ms\tframe\tthread\tkind\tname\ta\tb\tc\td\te\tf";
            private const long Limit = 256L * 1024 * 1024;

            internal void Begin(string directory)
            {
                if (Watching)
                {
                    BeginWatch(directory);
                    return;
                }
                Directory.CreateDirectory(directory);
                var output = new FileStream(Path.Combine(directory, Name), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536);
                try
                {
                    Add(new Entry { Frame = Frame, Kind = "start", Name = Plugin.BuildStamp ?? "offline", A = Plugin.LoadGeneration });
                    // (The air worked out over several frames and the rain carried on are the first to ask after when something flashes. The frame tests say it at the head of their table.)
                    if (Flash)
                        Add(new Entry { Frame = Frame, Kind = "mark", Name = "PERFORMANCE page: " + (Stands ?? "full quality") });
                    new Thread(() => Write(output)) { IsBackground = true, Name = "Weather Surfaces performance log",
                        Priority = ThreadPriority.BelowNormal }.Start();
                }
                catch { output.Dispose(); throw; }
            }

            internal void Add(Entry row)
            {
                lock (_gate)
                {
                    if (_end != null) return;
                    if (_count == _pending.Length) { Dropped++; return; }
                    row.Tick = Stopwatch.GetTimestamp();
                    row.Thread = Thread.CurrentThread.ManagedThreadId;
                    _pending[_count++] = row;
                }
            }

            internal void Finish(string reason)
            {
                lock (_gate) { _end = reason; Monitor.Pulse(_gate); }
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

            private void Line(TextWriter w, in Entry r) => Line(w, in r, Started);

            private void Line(TextWriter w, in Entry r, long zero)
            {
                Number(w, Ms(r.Tick - zero)); w.Write('\t'); Number(w, r.Frame); w.Write('\t');
                Number(w, r.Thread); w.Write('\t'); w.Write(r.Kind); w.Write('\t'); w.Write(r.Name);
                w.Write('\t'); Number(w, r.A); w.Write('\t'); Number(w, r.B); w.Write('\t'); Number(w, r.C);
                w.Write('\t'); Number(w, r.D); w.Write('\t'); Number(w, r.E); w.Write('\t'); Number(w, r.F);
                w.WriteLine();
            }

            // Where our data really lies, by Windows' own count (CardGauge.cs): what is in the PC's memory and was not put there on purpose was pushed out of the card.
            private static Entry CardMemory(GpuMemory.Reading m) => new Entry { Tick = Stopwatch.GetTimestamp(), Frame = PerfTrace.Frame, Kind = "card_memory",
                Name = "pushed_out_bytes,own_card_bytes,own_pc_bytes,card_fill_bytes,card_size_bytes,game_textures_bytes",
                A = m.True.There ? m.Pushed : -1, B = m.True.There ? m.True.Card : -1, C = m.True.There ? m.True.Main : -1, D = m.True.There ? m.True.Fill : -1, E = m.True.There ? m.True.Size : -1, F = GameTextures.Now };

            private void Write(FileStream output)
            {
                string result, end = null;
                FrameSums sums = Frames ? new FrameSums(Course) { Stands = Stands } : null;
                try
                {
                    using (output)
                    using (var w = new StreamWriter(output, new UTF8Encoding(false), 32768))
                    {
                        w.WriteLine(Head);
                        long lastMemory = 0;
                        while (true)
                        {
                            int n;
                            lock (_gate)
                            {
                                if (_end == null) Monitor.Wait(_gate, 200);
                                var swap = _pending; _pending = _batch; _batch = swap;
                                n = _count; _count = 0; end = _end;
                            }
                            for (int i = 0; i < n; i++) Line(w, in _batch[i]);
                            if (sums != null) Sum(sums, n);
                            var m = GpuMemory.Last;
                            if (m != null && lastMemory != m.Stamp)
                            {
                                lastMemory = m.Stamp;
                                Line(w, new Entry { Tick = Stopwatch.GetTimestamp(), Frame = Frame, Kind = "memory",
                                    Name = "own_bytes,local_bytes,budget_bytes,shared_bytes,private_bytes,age_ms",
                                    A = m.Ours, B = m.Card ? m.LocalUsed : -1, C = m.Card ? m.LocalBudget : -1,
                                    D = m.Card ? m.SharedUsed : -1, E = m.Private, F = Ms(Stopwatch.GetTimestamp() - m.Stamp) });
                                Entry card = CardMemory(m);
                                Line(w, card);
                                sums?.Take(card.Frame, card.Kind, card.Name, card.A, card.B, card.C, card.D, card.E, card.F);
                            }
                            w.Flush();
                            if (end == null && output.Position < Limit) continue;
                            if (end == null)
                            {
                                end = "size limit";
                                lock (_gate) { _end = end; Dropped += _count; }
                            }
                            Line(w, new Entry { Tick = Stopwatch.GetTimestamp(), Frame = Frame, Kind = "end", Name = end, A = Dropped });
                            result = "Saved " + Name + " (" + end + ", dropped " + Dropped + ").";
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    result = "Recording failed: " + ex.Message;
                    if (sums != null) Say("The test ended. " + result);
                    sums = null;
                }
                if (ReferenceEquals(Interlocked.CompareExchange(ref _active, null, this), this)) Restore(this);
                if (sums != null) result += " " + Tell(sums, output.Name, end);
                _status = result;
                try { Plugin.Log(result); } catch { }
            }
        }
    }
}
