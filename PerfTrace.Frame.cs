using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace WeatherSurfaces
{
    // The frame test and the watch (`/ws perf frame`, `/ws perf watch`): both are recordings like any other, with something added.
    internal static partial class PerfTrace
    {
        // What the writer has to say, for the game thread to put in the chat.
        private static readonly ConcurrentQueue<string> Said = new ConcurrentQueue<string>();
        internal static void Say(string text) => Said.Enqueue(text);

        /// <summary>Game thread: the next line for the chat, or null.</summary>
        internal static string NextSaid() => Said.TryDequeue(out string text) ? text : null;

        // Whoever takes a recording away from _active puts everything back as it was, before anything else.
        private static void Restore(Session s)
        {
            FrameTest.Clear();
            PerfPage.LetGo();
            Perf.Quiet = false;
            Perf.Enabled = s.WasEnabled;
        }

        // ---- the frame test -----------------------------------------------------------------------------------------------

        private static string BeginFrameTest(string directory) => Open(directory, new Session { Frames = true, Course = FrameTest.Frame, Stopped = StoppedParts() });

        // `/ws perf levels`: the same test, with the rows of the PERFORMANCE page held at their lowest in turn in place of parts left out (PerfPage.cs).
        private static string BeginLevelsTest(string directory)
        {
            FrameTest.Course course = PerfPage.Course(out string why);
            return course == null ? why : Open(directory, new Session { Frames = true, Course = course, Stamp = PerfPage.Stamp(), Stopped = StoppedParts() });
        }

        private static int StoppedParts()
        {
            int stopped = 0;
            foreach (Faults.Part part in Faults.All)
                if (part.Stopped) stopped++;
            return stopped;
        }

        /// <summary>Drawing thread, once a frame, straight after the frame is counted and before anything of it is drawn: what it goes without.</summary>
        internal static void BeginFrame()
        {
            Session s = Volatile.Read(ref _active);
            if (s != null && s.Frames) Leave(s);     // (else whoever ended the test cleared it)
            // (The PERFORMANCE page's steps for this frame, as set or as held just now.)
            PerfPage.NextFrame();
        }

        private static void Leave(Session s)
        {
            int skip = 0, held = 0;
            if (Frame >= s.FirstFrame)
            {
                double elapsed = Ms(Stopwatch.GetTimestamp() - s.Started);
                int at = s.Course.At(elapsed);
                if (at >= 0)
                {
                    FrameTest.Hold hold = s.Course.Holds[at];
                    FrameTest.Trial trial = s.Course.Trials[hold.Mode];
                    skip = trial.Skip;
                    held = trial.Held;
                    s.Add(new Entry { Frame = Frame, Kind = s.Course.Levels ? "levels_test" : "frame_test", Name = trial.Name, A = at, B = hold.Mode,
                        C = elapsed - hold.Start, D = hold.First, E = hold.Length, F = s.Course.Holds.Length });
                }
            }
            FrameTest.Set(skip);
            PerfPage.Hold(held);
            // Ended by another thread since it was read above: nothing may stay off.
            if (ReferenceEquals(Volatile.Read(ref _active), s)) return;
            FrameTest.Clear();
            PerfPage.LetGo();
        }

        private static string CheckFrameTest(Session s)
        {
            string kind = s.Course.Levels ? "levels" : "frame";
            if (!ShaderInstaller.CanTestMaterials || !ShelterFeed.Ready) return Finish(s, kind + " interrupted: the shaders are being reloaded");
            if (StoppedParts() > s.Stopped) return Finish(s, kind + " interrupted: a part of the plugin stopped on an error");
            if (s.Course.Levels && s.Stamp != PerfPage.Stamp()) return Finish(s, "levels interrupted: a row of the page was moved");
            return Ms(Stopwatch.GetTimestamp() - s.Started) < s.Course.DurationMs ? null : Finish(s, kind + " complete");
        }

        /// <summary>Game thread, when no world is open: a test of the frame has nothing left to look at, and a watch is not to go on into the next world unasked.</summary>
        internal static string LeftWorld()
        {
            Session s = Volatile.Read(ref _active);
            return s != null && (s.Frames || s.Watching) ? Finish(s, "world closed") : null;
        }

        private sealed partial class Session
        {
            internal int Stopped;
            internal FrameTest.Course Course;
            internal string Stamp;
            internal readonly string Stands = PerfPage.Stands();

            private void Sum(FrameSums sums, int count)
            {
                for (int i = 0; i < count; i++)
                {
                    ref Entry r = ref _batch[i];
                    sums.Take(r.Frame, r.Kind, r.Name, r.A, r.B, r.C, r.D, r.E, r.F);
                }
            }

            // Off the drawing thread and the game thread. The recording is on the disc by now, whatever becomes of this.
            private static string Tell(FrameSums sums, string path, string ended)
            {
                try
                {
                    sums.Finish();
                    string file = Path.GetFileNameWithoutExtension(path) + ".txt", saved = file, trouble = "";
                    try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(path) ?? ".", file), sums.Table(Path.GetFileName(path), ended), new UTF8Encoding(false)); }
                    catch (Exception ex)
                    {
                        saved = null;
                        trouble = "The table could not be saved: " + ex.Message;
                    }
                    string figures = sums.Levels ? PerfPage.Keep(sums) : null;
                    foreach (string line in sums.Chat(saved, ended)) Say(line);
                    if (saved == null) Say(trouble);
                    if (figures != null) Say(figures);
                    return saved != null ? "Table saved in " + file + "." : trouble;
                }
                catch (Exception ex)
                {
                    Say("The test could not be worked out: " + ex.Message);
                    return "Table failed: " + ex.Message;
                }
            }
        }

        // ---- the watch ----------------------------------------------------------------------------------------------------

        private static string Watch(Session s, string word)
        {
            if (s != null && s.Watching) return word == "on" ? "Already watching." : Finish(s, "stop");
            if (word == "off") return "The watch is not on.";
            if (s != null) return "Already recording. Use /ws perf stop first.";
            return BeginWatching(Path.Combine(DataFolder.Weather, "perf"));
        }

        private static string BeginWatching(string directory) => Open(directory, new Session { Watching = true });

        /// <summary>The ten-second summaries were asked for in so many words, while a watch keeps them out of the log or a recording would end them.</summary>
        internal static void Aloud()
        {
            Session s = Volatile.Read(ref _active);
            if (s != null) s.WasEnabled = true;
            Perf.Quiet = false;
        }

        private sealed partial class Session
        {
            // Room for over twenty seconds at 80 frames a second (some 155 rows a frame): 23 MB, taken once as the watch begins.
            internal const int Kept = 262144;
            internal const double BeforeMs = 20000, AfterMs = 10000, BetweenFilesMs = 120000;
            private const int AtOnce = 20000;

            private void BeginWatch(string directory)
            {
                if (!WasEnabled) Perf.Quiet = true;
                var ring = new Entry[Kept];
                new Thread(() => Look(directory, ring)) { IsBackground = true, Name = "Weather Surfaces frame watch", Priority = ThreadPriority.BelowNormal }.Start();
            }

            private void Look(string directory, Entry[] ring)
            {
                var rule = new FrameWatch();
                long head = 0, next = 0, zero = 0, until = 0, lastFile = 0, lastMemory = 0;
                StreamWriter file = null;
                string name = null;
                try
                {
                    while (true)
                    {
                        int n;
                        string end;
                        lock (_gate)
                        {
                            if (_end == null) Monitor.Wait(_gate, file != null ? 50 : 200);
                            var swap = _pending; _pending = _batch; _batch = swap;
                            n = _count; _count = 0; end = _end;
                        }
                        for (int i = 0; i < n; i++)
                        {
                            ref Entry r = ref _batch[i];
                            ring[head++ % Kept] = r;
                            rule.Take(r.Frame, Ms(r.Tick - Started), r.Kind, r.Name, r.A, r.B, r.C);
                        }

                        // (And once a second whether anything of the game's was pushed out of the card: the first thing to ask when the ground gets slower.)
                        GpuMemory.Reading memory = GpuMemory.Last;
                        if (memory != null && memory.Stamp != lastMemory)
                        {
                            lastMemory = memory.Stamp;
                            ring[head++ % Kept] = CardMemory(memory);
                        }

                        long now = Stopwatch.GetTimestamp();
                        FrameWatch.Slower found = end == null ? rule.Check(Ms(now - Started)) : null;
                        if (found != null)
                        {
                            string says = found.Says();
                            if (file != null)
                                says += " It is in the file being saved.";
                            else if (lastFile != 0 && Ms(now - lastFile) < BetweenFilesMs)
                                says += " Not saved: a file was, less than two minutes ago.";
                            else
                                try
                                {
                                    next = Math.Max(0, head - Kept);
                                    long from = now - (long)(BeforeMs / 1000.0 * Stopwatch.Frequency);
                                    while (next < head && ring[next % Kept].Tick < from) next++;
                                    zero = next < head ? ring[next % Kept].Tick : now;
                                    until = now + (long)(AfterMs / 1000.0 * Stopwatch.Frequency);
                                    lastFile = now;
                                    name = NewName();
                                    Directory.CreateDirectory(directory);
                                    file = new StreamWriter(new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536), new UTF8Encoding(false), 32768);
                                    file.WriteLine(Head);
                                    Line(file, new Entry { Tick = zero, Frame = next < head ? ring[next % Kept].Frame : Frame, Kind = "start",
                                        Name = Plugin.BuildStamp ?? "offline", A = Plugin.LoadGeneration }, zero);
                                    Line(file, new Entry { Tick = now, Frame = Frame, Kind = "watch", Name = found.Part, A = found.Was, B = found.Is,
                                        C = found.FrameWas, D = found.FrameIs, E = found.Turned, F = found.Moved }, zero);
                                    says += " Saving the last 20 seconds and the next 10.";
                                }
                                catch (Exception ex)
                                {
                                    says += " It could not be saved: " + ex.Message;
                                    Close(ref file);
                                }
                            Say(says);
                        }

                        if (file != null)
                            try
                            {
                                next = Math.Max(next, head - Kept);
                                bool done = false;
                                for (int i = 0; next < head && (end != null || i < AtOnce); i++, next++)
                                {
                                    ref Entry r = ref ring[next % Kept];
                                    if (r.Tick > until) { done = true; break; }
                                    Line(file, in r, zero);
                                }
                                if (done || end != null || (next == head && now > until))
                                {
                                    Line(file, new Entry { Tick = Math.Min(now, until), Frame = Frame, Kind = "end", Name = end ?? "watch", A = Dropped }, zero);
                                    file.Flush();
                                    Close(ref file);
                                    Say("Watch: saved in perf\\" + name + ".");
                                    _status = "Saved " + name + ".";
                                }
                            }
                            catch (Exception ex)
                            {
                                Say("Watch: the file could not be saved: " + ex.Message);
                                Close(ref file);
                            }

                        if (end == null) continue;
                        _status = lastFile != 0 ? "The watch has ended. Its last file is " + name + "." : "The watch has ended. It saved nothing.";
                        break;
                    }
                }
                catch (Exception ex)
                {
                    Close(ref file);
                    _status = "The watch stopped: " + ex.Message;
                    Say(_status);
                }

                if (ReferenceEquals(Interlocked.CompareExchange(ref _active, null, this), this)) Restore(this);
                try { Plugin.Log(_status); } catch { }
            }

            private static void Close(ref StreamWriter file)
            {
                try { file?.Dispose(); } catch { }
                file = null;
            }
        }
    }
}
