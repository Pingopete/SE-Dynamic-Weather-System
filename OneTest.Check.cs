using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // tools\one-test-check.ps1: the whole test outside the game, on a made-up clock with made-up frames whose answer is known. The plugin's own code runs as it
    // does in the game: Perf.FrameMark, PerfTrace.BeginFrame, the card's timers (on a device in software), FrameLimits, OneTest.Update.
    internal static partial class OneTest
    {
        internal sealed class MadeUp : Hands
        {
            internal string Block, OnScreen, Set = "cloudScale=8\nperfMaps=0\nskySpeed=1\n";
            internal object Card;
            internal bool IsDead, Front = true, Rains;
            internal float Speed = 1f;
            internal Vector3D Place;
            internal override string Blocked() => Block;
            internal override bool Falling => Rains;
            internal override bool Drops => Rains;
            internal override object Device => Card;
            internal override bool Dead => IsDead;
            internal override string Screen => OnScreen;
            internal override bool InFront => Front;
            internal override float Clock => Speed;
            internal override string Settings() => Set;
            internal override bool Camera(out Vector3D at, out Vector3 way) { at = Place; way = Vector3.Forward; return true; }
        }

        /// <summary>One run of the made-up game.</summary>
        internal sealed class Trying
        {
            internal readonly MadeUp Hands = new MadeUp();
            internal readonly Device Device;
            private readonly DeviceContext _context;
            private long _clock = Stopwatch.Frequency * 1000;
            private int _frame, _seed = 7;
            private double _sinceUpdate;
            internal double Slower;                             // ms more a frame from the walk on
            internal readonly double[] Cost = { 0.5, 2.0, 1.5, 0.3, 0.6, 0.3, 0.5, 2.5, 0.1, 3.0, 0.4 };        // ms on the card, by the parts of the frame (FrameLedger)
            internal const double Maps = 12.0;                  // more in every eighth frame: the cloud maps
            internal const double Timers = 0.1, Everything = 0.9;       // what the recording costs a frame, with the few timers and with all of it
            internal const double Draws = 5.0, Between = 0.2;
            internal long CleanBytes, CleanTimers, CleanRows, CleanFrames, OtherTimers, OtherRows;      // the count
            internal readonly List<double> Truth = new List<double>(4096);                  // (laid out beforehand: it stands inside what is counted) the frames of the first clean part as they were made
            internal int Holds;                                 // frames in which the hold was looked at
            internal string Amiss, Made;                        // (Made: in which clean frames memory was made: part, frame, bytes on the drawing thread and on the game's)

            internal Trying(Device device)
            {
                Device = device;
                _context = device.ImmediateContext;
                Hands.Card = device;
                Perf.TestClock = () => _clock;
                TestHands = Hands;
            }

            internal double Seconds => _clock / (double)Stopwatch.Frequency;
            private double Chance() { _seed = unchecked(_seed * 1103515245 + 12345); return ((_seed >> 16) & 0x7fff) / 32767.0 - 0.5; }

            /// <summary>What a trial saves a frame, ms (of the cloud maps: the whole of the eighth frame's work), in the parts of the frame its work is in.</summary>
            internal static double Saves(FrameTest.Trial trial) => trial.Key != null ? 0.6 : trial.Name == "surface effects" ? 1.2 : trial.Name == "lighting: all of ours" ? 0.8 : trial.Name == "bounce light refresh" ? 0.3
                : trial.Name == "cloud drawing" ? 1.4 : trial.Name == "cloud maps refresh" ? Maps / 8.0 : trial.Name == "air grid" ? 0.5 : trial.Name == "rain in the air" ? 0.4 : trial.Name == "falling rain and snow" ? 0.3 : trial.Name == "glass drops" ? 0.2
                : trial.Whole ? 5.0 + Maps / 8.0 : 0.0;

            private static FrameTest.Trial Now()
            {
                Run run = _run;
                if (run == null || run.At != 1 || !run.Counting) return null;
                int at = run.Course.At(PerfTrace.Ms(Perf.Tick() - run.Since));
                return at < 0 ? null : run.Course.Trials[run.Course.Holds[at].Mode];
            }

            /// <summary>One frame, and what the game thread does meanwhile.</summary>
            internal void Frame(bool inWorld = true)
            {
                long bytes = GC.GetAllocatedBytesForCurrentThread(), timers = GpuTime.Asked, rows = PerfTrace.Rows;
                bool clean = _run != null && _run.Counting && _run.At < _run.Steps.Length && _run.Steps[_run.At].Level == PerfTrace.Clean, first = clean && _run.At == 0;

                // ---- the drawing thread, as ShelterFeed.OnFrame has it ----
                Perf.FrameMark();
                PerfTrace.BeginFrame();
                GpuTime.NewFrame(Device);
                DeviceContext c = _context;
                GpuTime.Open(c);
                GpuTime.Close(c, "a made-up pass");
                GpuTime.Stage(c, "a point of the check's own");
                if (PerfTrace.On) GpuTime.Detail(c, "a made-up piece");

                int level = PerfTrace.Level;
                bool maps = _frame % 8 == 5;
                FrameTest.Trial trial = Now();
                double ms = 0.0, less = trial == null ? 0.0 : Saves(trial);
                if (trial != null)
                {
                    Holds++;
                    int held = trial.Held;
                    for (int bit = 1; bit <= FrameTest.Everything; bit <<= 1)
                        if (FrameTest.Skips(bit) != ((trial.Skip & bit) != 0)) Amiss = trial.Name + " leaves out other parts than its own";
                    for (int n = 0; n < PerfPage.All.Length; n++)
                        if (PerfPage.All[n].On && PerfPage.At(PerfPage.All[n]) != (held == n + 1 ? PerfPage.All[n].Last : Math.Min(Math.Max(PerfPage.All[n].Get(), 0), PerfPage.All[n].Last)))
                            Amiss = trial.Name + " has the row " + PerfPage.All[n].Key + " at another step";
                }
                else if (level != PerfTrace.Off && FrameTest.Skips(FrameTest.Everything)) Amiss = "a part is left out outside the holds";
                if (trial != null && FrameTest.Skips(FrameTest.Maps)) maps = false;
                if (trial != null && (trial.Whole || trial.Name == "cloud maps refresh")) less -= Maps / 8.0;
                for (int n = 0; n < Cost.Length; n++)
                {
                    double part = Cost[n] + 0.04 * Chance();
                    if (less != 0.0 && trial.Whole) part -= less * Cost[n] / 11.7;
                    else if (less != 0.0 && (trial.Card & 1 << n) != 0) part -= less / Bits(trial.Card);
                    if (n == 9 && maps) part += Maps;
                    ms += part;
                    if (level < PerfTrace.Costs) continue;
                    if (n < Stages.Length && Stages[n] != null) PerfTrace.Put("stage", Stages[n], part);
                    else if (n == 6) PerfTrace.Put("window", "shadow start to shadow end", part);
                    else if (n == 9) PerfTrace.Put("window", "sky start to sky end", part);
                    else if (n == 10) PerfTrace.Put("window", "sky end to next frame", part);
                }
                if (level >= PerfTrace.Costs)
                {
                    PerfTrace.Put("view", "altitude_m,radius_m,speed_m_s,width,height,cloud_here", 100, 60000, 0, 3440, 1440, 0);
                    PerfTrace.Put("direction", "x,y,z,up_dot,sun_dot,weather_speed", 0, 0, 1, 0, 0, Hands.Speed);
                    PerfTrace.Put("weather", "cover,low,rain,damp,warmth,ground", 0.4, 0.3, 0.1, 0.5, 12, 11);
                }
                if (level == PerfTrace.All)
                {
                    PerfTrace.Put("gpu", "the maps of the new cloud", 0.4 + (maps ? Maps : 0.0));
                    PerfTrace.Put("gpu", "the new drawing of the cloud: near rays and the planet's map", 1.4);
                    if (maps) PerfTrace.Put("detail", "domes L1", Maps - 1.0);
                    PerfTrace.Put("cpu", "draw: a made-up job", 0.7 + 0.1 * Chance());
                }
                ms += 0.2 * Chance() + (level == PerfTrace.All ? Everything : level == PerfTrace.Costs ? Timers : 0.0) + (_run != null && _run.At >= 3 ? Slower : 0.0);
                if (level != PerfTrace.Off) FrameLimits.Put(Draws, ms - Draws - Between, 0.0, ms - Draws);
                if (OneTest.Running) Line();

                long drawn = GC.GetAllocatedBytesForCurrentThread();

                // ---- the game thread: sixty updates a second ----
                _sinceUpdate += ms;
                _clock += (long)(ms / 1000.0 * Stopwatch.Frequency);
                while (_sinceUpdate >= 16.6)
                {
                    _sinceUpdate -= 16.6;
                    Perf.UpdateMark();
                    if (Awake) Update(inWorld);
                }
                _frame++;

                if (first) Truth.Add(ms);
                bool still = clean && _run != null && _run.Counting;     // (not the frame in which it ends, which sets the next part up)
                if (still)
                {
                    CleanFrames++;
                    long made = GC.GetAllocatedBytesForCurrentThread();
                    if (made != bytes) Made += " " + (_run.At + 1) + ":" + CleanFrames + ":" + (drawn - bytes) + "+" + (made - drawn);
                    CleanBytes += made - bytes;
                    CleanTimers += GpuTime.Asked - timers;
                    CleanRows += PerfTrace.Rows - rows;
                }
                else
                {
                    OtherTimers += GpuTime.Asked - timers;
                    OtherRows += PerfTrace.Rows - rows;
                }
            }

            private static readonly string[] Stages = { "setup and wait for geometry", "legacy geometry and materials", "instanced geometry and materials", "depth and decals", "foliage and occlusion", "resolve before lighting", null, "game lighting", "remaining resolve" };
            private static int Bits(int card) { int n = 0; for (; card != 0; card &= card - 1) n++; return n; }

            /// <summary>Frames until the test is in that part and has counted for so long (s), or is over.</summary>
            internal void To(int part, double seconds, bool quick = true)
            {
                // (To be quick, the clock jumps over the parts before it: a few frames of each are made, and no more.)
                for (int n = 0; n < 400 && quick && Running && _run.At < part; n++)
                {
                    for (int one = 0; one < 3; one++) Pace();
                    if (Running && _run.At < part) _clock += (long)((_run.Counting ? _run.Steps[_run.At].Ms : _run.Steps[_run.At].LeadMs) / 1000.0 * Stopwatch.Frequency);
                }
                for (int n = 0; n < 60000 && Running && !(_run.At > part || (_run.At == part && _run.Counting && PerfTrace.Ms(_clock - _run.Since) >= seconds * 1000.0)); n++) Pace();
            }

            // (The made-up seconds go by a hundred times as fast as the writer's own: it is let keep up, or rows would be lost for want of room, which is not what is looked at here.)
            internal void Pace(bool inWorld = true)
            {
                Frame(inWorld);
                Run run = _run;
                if (run == null) return;
                if (PerfTrace.Level >= PerfTrace.Costs)
                {
                    if (run.Session.Behind > 6000)
                        while (run.Session.Behind > 500) Thread.Sleep(0);
                }
                else if (run.At == 4 && !run.Counting)
                    for (int n = 0; n < 5000 && !run.Session.Asleep; n++) Thread.Sleep(run.Session.Behind > 0 ? 0 : 1);
                else if (run.At == 5) Thread.Sleep(1);
            }

            internal string Say;
            /// <summary>The writer's own work: until the report is written. Null: it never was.</summary>
            internal string Written()
            {
                var wait = Stopwatch.StartNew();
                while (_writing && wait.Elapsed.TotalSeconds < 60) Thread.Sleep(5);
                for (int n = 0; n < 3; n++) Update(true);
                Say = null;
                for (string said = PerfTrace.NextSaid(); said != null; said = PerfTrace.NextSaid()) Say = (Say == null ? "" : Say + " || ") + said;
                return Say;
            }
        }

        // Everything as it is in play: nothing skipped, nothing held, no timers, nobody listening.
        private static string Not()
        {
            var not = new List<string>();
            if (Running) not.Add("a test is still on");
            if (Awake) not.Add("it is still awake");
            if (PerfTrace.Level != PerfTrace.Off) not.Add("the recorder is on");
            if (Perf.Enabled || Perf.Quiet) not.Add("the timers are not as they were");
            if (FrameTest.Skips(FrameTest.Everything) || FrameTest.Material != 0) not.Add("a part is still left out");
            foreach (PerfPage.Control one in PerfPage.Every)
                if (one.On && PerfPage.At(one) != Math.Min(Math.Max(one.Get(), 0), one.Last)) not.Add("the row " + one.Key + " is still held");
            return not.Count == 0 ? null : string.Join(", ", not);
        }

        /// <summary>The check. Each line is a fault, or begins with "+" and tells what was measured.</summary>
        internal static List<string> Check(Device device, string folder, string show)
        {
            var said = new List<string>();
            TestFolder = folder;
            bool drawnNew = WeatherState.CloudDrawNew;
            WeatherState.CloudDrawNew = true;        // (as in play: all rows of the page are there)
            PerfPage.Files(folder);
            void Must(bool good, string what) { if (!good) Tell(what); }
            void Tell(string what) { said.Add(what); Console.WriteLine(what); }     // (as it goes: the whole takes minutes on a busy machine)
            string NewestOf(string end)
            {
                string[] all = Directory.GetFiles(folder, "test-*" + end);
                Array.Sort(all, StringComparer.Ordinal);
                return all.Length > 0 ? all[all.Length - 1] : null;
            }

            // ---- 0: nothing goes on while no test does ----
            var play = new Trying(device);
            for (int n = 0; n < 50; n++) play.Frame();
            long none = GC.GetAllocatedBytesForCurrentThread();
            for (int n = 0; n < 500; n++) play.Frame();
            none = GC.GetAllocatedBytesForCurrentThread() - none;
            Must(none == 0 && play.OtherTimers == 0 && play.OtherRows == 0, "with no test: " + none + " bytes made in 500 frames, " + play.OtherTimers + " card timers, " + play.OtherRows + " rows");
            Tell("+ no test: 500 frames made " + none + " bytes, asked " + play.OtherTimers + " card timers and wrote " + play.OtherRows + " rows");

            // ---- 1: the whole course ----
            double from = play.Seconds;
            string begins = Command(null);
            Must(begins.StartsWith("The test has begun", StringComparison.Ordinal), "it did not begin: " + begins);
            Must(Command("frame").StartsWith("Use /ws test", StringComparison.Ordinal) && Running, "an unknown word did something else than say how it is used");
            string line = Line();
            Must(line != null && line.Contains("part 1 of 5") && line.Contains("Stand still") && line.Contains("left"), "the line on the screen is not right: " + line);
            FrameTest.Course course = _run.Course;
            var lines = new HashSet<string>();
            int at = 0;
            for (int n = 0; n < 60000 && Running; n++)
            {
                play.Pace();
                if (!Running) break;
                lines.Add(Line());
                if (_run.At != at) { at = _run.At; Must(!FrameTest.Skips(FrameTest.Everything), "a part is left out as part " + (at + 1) + " begins"); }
            }
            double took = play.Seconds - from;
            Must(!Running, "it never ended");
            Must(took > 90 && took <= 150, "it took " + took.ToString("0.0") + " s; it is to take no more than two and a half minutes");
            string chat = play.Written();
            Must(Not() == null, "after the test: " + Not());
            Must(chat != null && chat.StartsWith("Test done: ", StringComparison.Ordinal) && !chat.Contains("||") && !chat.Contains("\n"), "the chat was to get one line: " + chat);
            Must(lines.Count > 100, "the line on the screen counted only " + lines.Count + " seconds down");
            Tell("+ the whole course: " + took.ToString("0.0") + " s, " + (course.Trials.Length - 1) + " trials in " + (course.DurationMs / 1000.0).ToString("0.0") + " s. Chat: " + chat);

            Must(play.CleanFrames > 1500 && play.CleanBytes == 0 && play.CleanTimers == 0 && play.CleanRows == 0, "the clean parts: " + play.CleanFrames + " frames made " + play.CleanBytes + " bytes, asked " + play.CleanTimers + " card timers, wrote " + play.CleanRows + " rows;" + play.Made);
            Must(play.Holds > 3000 && play.Amiss == null, "the holds: " + play.Amiss + " (" + play.Holds + " frames looked at)");
            Must(play.OtherTimers > 10000 && play.OtherRows > 100000, "the count itself is no good: outside the clean parts only " + play.OtherTimers + " timers and " + play.OtherRows + " rows");
            Tell("+ clean parts: " + play.CleanFrames + " frames made " + play.CleanBytes + " bytes, asked " + play.CleanTimers + " card timers and wrote " + play.CleanRows + " rows; the other parts asked " + play.OtherTimers + " and wrote " + play.OtherRows);

            string data = NewestOf(".tsv.gz"), words = NewestOf(".txt");
            Must(data != null && words != null, "the two files are not there");
            if (data == null || words == null) return said;
            string text = File.ReadAllText(words);
            OneTestReport report = OneTestReport.FromFile(data);
            Must(report.Text() == text, "the report made again from the file is another one");
            File.Copy(words, show, true);
            File.Copy(data, show + ".tsv.gz", true);        // (for tools\perf-report.js, which is to read it too)

            OneTestReport.Speed clean = report.CleanSpeed;
            double truth = 0.0;
            foreach (double ms in play.Truth) truth += ms;
            truth /= play.Truth.Count;
            Must(clean != null && Math.Abs(clean.Mean - truth) < 0.03, "the mean of the clean part is " + clean?.Mean + ", it was made as " + truth);
            Must(clean != null && clean.Every == 8 && clean.LongOf == 1, "every eighth frame was long, and it says " + clean?.LongOf + " of every " + clean?.Every);
            Must(clean != null && clean.LeftOut > 100 && clean.Settled < clean.Mean - 1.0, "settled frames and all frames are not told apart");
            Must(report.AgainSpeed != null && Math.Abs(report.AgainSpeed.Mean - truth) < 0.1, "the second clean part does not agree with the first");
            Must(report.Cause != null && report.Cause.Contains("redrawing the cloud maps") && report.Cause.Contains("domes L1"), "the cause of the long frames: " + report.Cause);
            Must(chat != null && chat.Contains("1 of every 8 frames is long") && chat.Contains((1000.0 / truth).ToString("0") + " frames a second"), "the chat does not say the speed and the long frames");
            Must(!new List<string>(report.Warnings).Exists(w => true), "it warns of something where nothing is wrong: " + string.Join(" / ", report.Warnings));
            Must(!new List<string>(report.Doubts).Exists(w => true), "it doubts figures that add up: " + string.Join(" / ", report.Doubts));
            int off = 0;
            foreach (FrameSums.Row row in report.Costs.Rows)
            {
                double is_ = Trying.Saves(report.Costs.Course.Trials[row.Mode]);
                if (row.Says == FrameSums.Verdict.Invalid || Math.Abs(row.Saved - is_) > Math.Max(0.15, 1.2 * row.Noise) || row.Noise > 0.35) { off++; Must(false, row.Name + " saves " + is_ + " and was given as " + row.Saved + " (" + row.Says + " " + row.Why + ")"); }
            }
            Must(report.Costs.Rows.Count >= 10, "only " + report.Costs.Rows.Count + " things were measured");
            string told = string.Join(" ", text.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            Must(System.Text.RegularExpressions.Regex.IsMatch(told, "with everything recorded, in part 3, 14\\.\\d\\d \\(\\+0\\.(8[5-9]|9[0-5])\\)"), "what the recording cost (0.9 ms) is not told");
            Must(text.Contains("There is no earlier test to compare with"), "the first test compares its settings with something");
            Must(File.Exists(Path.Combine(folder, "levels-last.txt")), "what the rows saved is not kept for the page");
            foreach (string line_ in text.Split('\n')) Must(line_.Length <= 200, "a line of the report is " + line_.Length + " letters long");

            // ---- 2: the clock stands, a setting changed, it rains ----
            Next(folder);
            // (Two younger tests that a loss of power left half written lie before the whole one: one of nothing but noughts, one that ends in the middle of its settings.)
            string half = Path.Combine(folder, "test-" + DateTime.Now.AddMinutes(-2).ToString("yyyyMMdd-HHmmss") + ".tsv.gz"), empty = Path.Combine(folder, "test-" + DateTime.Now.AddMinutes(-1).ToString("yyyyMMdd-HHmmss") + ".tsv.gz");
            File.WriteAllBytes(empty, new byte[4096]);
            using (var into = new StreamWriter(new System.IO.Compression.GZipStream(new FileStream(half, FileMode.Create), System.IO.Compression.CompressionMode.Compress)))
                into.Write("elapsed_ms\tframe\tthread\tkind\tname\ta\tb\tc\td\te\tf\n0\t1\t1\tstart\tcheck\n0\t1\t1\tsetting\tcloudScale=7\n");
            play = new Trying(device) { Slower = 2.0 };
            play.Hands.Speed = 0f;
            play.Hands.Rains = true;
            play.Hands.Set = "cloudScale=5\nperfMaps=0\nskySpeed=1\n";
            Command(null);
            List<FrameTest.Trial> second = new List<FrameTest.Trial>(_run.Course.Trials);
            Must(second.Exists(t => t.Name == "glass drops") && second.Exists(t => t.Name == "falling rain and snow"), "in rain the parts that draw it are not looked at");
            Must(_run.Course.DurationMs <= FrameTest.MostMs, "the course is " + _run.Course.DurationMs + " ms long");
            play.To(5, 99, false);
            for (int n = 0; n < 3000 && Running; n++) play.Pace();
            chat = play.Written();
            Must(chat != null && chat.Contains("THE WEATHER'S CLOCK STANDS STILL"), "it is not said loudly that the clock stands still: " + chat);
            text = File.ReadAllText(NewestOf(".txt"));
            Must(text.IndexOf("THE WEATHER'S CLOCK STANDS STILL", StringComparison.Ordinal) is int loud && loud > 0 && loud < text.IndexOf("WHAT WAS FOUND", StringComparison.Ordinal), "nor in the report, before the findings");
            Must(text.Contains("cloudScale: 8, now 5"), "what changed in the settings is not told");
            Must(text.Contains("got SLOWER"), "that the game got 2 ms slower meanwhile is not told");
            // (The rows of the page that had no time in the first test come first in the second.)
            var firstRows = new List<string>();
            foreach (FrameTest.Trial t in course.Trials) if (t.Key != null) firstRows.Add(t.Key);
            int again = second.FindAll(t => t.Key != null && firstRows.Contains(t.Key)).Count, waited = PerfPage.Trials().Count - firstRows.Count, all = second.FindAll(t => t.Key != null).Count;
            Must(all > 0 && again <= Math.Max(0, all - waited), "of the rows measured in the second test " + again + " were measured in the first, while others had to wait");
            Tell("+ rows of the page: " + firstRows.Count + " in a dry test, " + all + " in rain, " + again + " of them the same");

            // ---- 3: ended in the middle, in every way there is ----
            var ends = new List<KeyValuePair<string, Action<Trying>>>
            {
                new KeyValuePair<string, Action<Trying>>("you stopped it", t => Command("stop")),
                new KeyValuePair<string, Action<Trying>>("you stopped it", t => Command(null)),
                new KeyValuePair<string, Action<Trying>>("you left the world", t => { for (int n = 0; n < 5; n++) t.Pace(false); }),
                new KeyValuePair<string, Action<Trying>>("you died", t => { t.Hands.IsDead = true; Few(t); }),
                new KeyValuePair<string, Action<Trying>>("a menu was opened", t => { t.Hands.OnScreen = "Terminal"; Few(t); }),
                new KeyValuePair<string, Action<Trying>>("the plugin was reloaded", t => End("the plugin was reloaded", true)),
                new KeyValuePair<string, Action<Trying>>("the graphics device was lost", t => { t.Hands.Card = new object(); Few(t); }),
                new KeyValuePair<string, Action<Trying>>("the shaders", t => { t.Hands.Block = "the shaders are being reloaded"; Few(t); }),
                new KeyValuePair<string, Action<Trying>>("a row of the PERFORMANCE page", t => { bool was = WeatherState.CloudDrawNew; WeatherState.CloudDrawNew = !was; Few(t); WeatherState.CloudDrawNew = was; t.Frame(); }),
            };
            int where = 0;
            foreach (KeyValuePair<string, Action<Trying>> one in ends)
                for (int part = 0; part < 5; part += one.Key == "you left the world" || one.Key == "the plugin was reloaded" || where == 0 ? 1 : 4, where++)
                {
                    Next(folder);
                    play = new Trying(device);
                    Command(null);
                    play.To(part, part == 1 ? 1.9 : 3.0);       // (in the course: in the middle of the first trial)
                    if (part == 1) Must(FrameTest.Skips(FrameTest.Everything), "the end is not tried while something is left out");
                    one.Value(play);
                    Must(!Running, "it goes on after: " + one.Key + ", in part " + (part + 1));
                    if (Running) End("check", false);
                    play.Frame();
                    chat = play.Written();
                    string not = Not();
                    Must(not == null, one.Key + ", in part " + (part + 1) + ": " + not);
                    string file = NewestOf(".txt");
                    text = file == null ? "" : File.ReadAllText(file);
                    Must(chat != null && chat.StartsWith("Test ended early (" + one.Key, StringComparison.Ordinal) && text.Contains("The test was not finished: " + one.Key), one.Key + ", in part " + (part + 1) + ": it is not said: " + chat);
                    Must(OneTestReport.FromFile(NewestOf(".tsv.gz")).Text() == text, one.Key + ", in part " + (part + 1) + ": the file does not say what the report says");
                }
            Tell("+ ended in the middle " + where + " times, in " + ends.Count + " ways: everything back on and a report each time");

            // The file breaks off, in two ways: it cannot be written (one of its name lies there already), and it is as large as it may be. The test ends by itself, what there is gets written, and a new one can begin.
            foreach (bool full in new[] { false, true })
            {
                Next(folder);
                play = new Trying(device);
                Command(null);
                if (full) PerfTrace.Session.TestLimit = 1;
                else File.WriteAllText(Path.Combine(folder, _run.Stem + ".tsv.gz"), "in the way");
                play.To(1, 1.0);
                for (int n = 0; n < 3000 && Running; n++) { play.Frame(); Thread.Sleep(1); }
                string how = full ? "the data file reached its limit" : "the data file broke off";
                Must(!Running, "it goes on after: " + how);
                if (Running) End("check", false);
                play.Frame();
                var waits = Stopwatch.StartNew();
                while (_writing && waits.Elapsed.TotalSeconds < 5) Thread.Sleep(5);
                Must(!_writing, how + ": the next test is told for ever that this one is still being written");
                _writing = false;
                chat = play.Written();
                string not = Not(), file = NewestOf(".txt");
                Must(not == null, how + ": " + not);
                Must(chat != null && chat.StartsWith("Test ended early (" + how, StringComparison.Ordinal) && file != null && File.ReadAllText(file).Contains("The test was not finished: " + how), how + ": it is not said: " + chat);
                Tell("+ " + how + ". Chat: " + chat);
                PerfTrace.Session.TestLimit = 0;
                Next(folder);
                play = new Trying(device);
                begins = Command(null);
                Must(begins.StartsWith("The test has begun", StringComparison.Ordinal), how + ", and then no new one can begin: " + begins);
                play.To(0, 1.0);
                if (Running) End("check", false);
                play.Frame();
                play.Written();
            }

            // Ended by another thread while the drawing thread is in the middle of saying what a frame goes without, many times over: nothing may stay off.
            const int Rounds = 30;
            for (int round = 0; round < Rounds; round++)
            {
                Next(folder);
                play = new Trying(device);
                Command(null);
                play.To(1, 1.9);
                bool run = true;
                long calls = 0;
                var drawing = new Thread(() => { while (Volatile.Read(ref run)) { PerfTrace.BeginFrame(); Interlocked.Increment(ref calls); } }) { IsBackground = true };
                drawing.Start();
                while (Interlocked.Read(ref calls) < 20) Thread.Sleep(0);
                End("you stopped it", false);
                Volatile.Write(ref run, false);
                drawing.Join();
                string not = FrameTest.Skips(FrameTest.Everything) || PerfTrace.Level != PerfTrace.Off ? "a part stayed off, or the recorder on" : null;
                play.Written();
                not = not ?? Not();
                Must(not == null, "ended by another thread, round " + round + ": " + not);
                if (not != null) break;
            }
            Tell("+ ended " + Rounds + " times by another thread in the middle of a frame: nothing stayed off");

            // ---- 4: what is kept ----
            string[] others = { "flight-20261224-025734-466-ea4410d3.tsv", "test-notes.txt", "test-20200101-000000.txt.bak", "levels-last.txt" };
            foreach (string other in others) File.WriteAllText(Path.Combine(folder, other), "not ours to let go");
            Prune();
            int kept = Directory.GetFiles(folder, "test-????????-??????.tsv.gz").Length;
            Must(kept == Keep && Directory.GetFiles(folder, "test-????????-??????.txt").Length == Keep, kept + " tests are kept, and it was to be " + Keep);
            foreach (string other in others) Must(File.Exists(Path.Combine(folder, other)), "it let go of " + other + ", which it had not written");

            // ---- 5: it cannot begin ----
            play = new Trying(device);
            play.Hands.Block = "Open a world first.";
            Must(Command(null) == "Open a world first." && !Running && !Awake, "it began where it could not");
            Must(Command("stop") == "No test is running.", "stopping nothing says something else");

            WeatherState.CloudDrawNew = drawnNew;
            TestHands = null;
            TestFolder = null;
            Perf.TestClock = null;
            return said;
        }

        private static void Few(Trying t) { for (int n = 0; n < 5; n++) t.Pace(); }

        // The tests are named by the second they began in, and here a test takes less than one: those on the disc are set back.
        private static void Next(string folder)
        {
            foreach (string path in Directory.GetFiles(folder))
            {
                var match = Ours.Match(Path.GetFileName(path));
                if (!match.Success) continue;
                string stem = match.Groups[1].Value;
                DateTime when = DateTime.ParseExact(stem.Substring(5), "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture).AddMinutes(-5);
                File.Move(path, Path.Combine(folder, "moved-" + when.ToString("yyyyMMdd-HHmmss") + "." + match.Groups[2].Value));
            }
            foreach (string path in Directory.GetFiles(folder, "moved-*")) File.Move(path, Path.Combine(folder, "test-" + Path.GetFileName(path).Substring(6)));
        }
    }
}
