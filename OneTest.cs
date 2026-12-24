using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// THE test in the game: `/ws test`, or "Run test" on the PERFORMANCE page. Nothing to choose; the same again ends it. It takes its parts one after
    /// the other, a little under two and a half minutes in all:
    ///
    ///   1 clean     20 s   stand still          the time of each frame and nothing else, into memory laid out beforehand: no card timer, no row, no file
    ///   2 costs     40 to 72 s   stand still    parts of ours left out in turn and rows of the PERFORMANCE page at their lowest (FrameTest.cs), with the few card timers that needs
    ///   3 detail    15 s   stand still          every timer and every row there is
    ///   4 walk      15 s   as you like          the same
    ///   5 again     10 s   stand still          clean, as the first: did the game get slower meanwhile
    ///   6 state     about 1 s                   what lies on the card, faults, settings and what has changed since the last test, planet, weather, versions
    ///
    /// The game's own speed is told from 1 and 5 alone, savings from 2, causes from 3 and 4 (OneTest.Report.cs). The rows are PerfTrace.cs's; whoever wants
    /// one more adds a line to PerfRows.cs. No setting is touched. However it ends (stopped, a menu, another world, death, a hot reload, a lost device),
    /// everything is back on at once and what there is gets written.
    ///
    /// Outside a test nothing here runs: the threads of the game read one number (PerfTrace.Level, or Awake) and go on.
    ///
    /// The steps are taken on the drawing thread as a frame begins (FrameBegins), so that a part begins and ends between two frames; the game thread
    /// watches for what ends it (Update). Both go by Perf.Tick, which a check can replace.
    /// </summary>
    internal static partial class OneTest
    {
        internal const string Complete = "complete";
        internal const int Keep = 10;               // tests kept on the disc

        internal enum Part { Clean, Costs, Detail, Walk, Again }

        internal sealed class Step
        {
            internal readonly Part Part;
            internal readonly string Name, Says;
            internal readonly double LeadMs, Ms;    // thrown away at its start while things are set up and settle; and how long it counts

            internal Step(Part part, string name, double leadMs, double ms, string says)
            {
                Part = part;
                Name = name;
                LeadMs = leadMs;
                Ms = ms;
                Says = says;
            }

            internal int Level => Part == Part.Costs ? PerfTrace.Costs : Part == Part.Detail || Part == Part.Walk ? PerfTrace.All : PerfTrace.Clean;
        }

        private static Step[] Plan(FrameTest.Course course) => new[]
        {
            new Step(Part.Clean, "clean", 3000, 20000, "the frame rate. Stand still"),
            new Step(Part.Costs, "costs", 1000, course.DurationMs, "what each part costs. Stand still, the picture will change"),
            new Step(Part.Detail, "detail", 1000, 15000, "everything in detail. Stand still"),
            new Step(Part.Walk, "walk", 500, 15000, "WALK AND LOOK AROUND as you like"),
            new Step(Part.Again, "clean again", 2000, 10000, "the frame rate again. Stand still"),
        };

        private sealed class Run
        {
            internal FrameTest.Course Course;
            internal Step[] Steps;
            internal PerfTrace.Session Session;
            internal Hands Hands;
            internal object Device;
            internal string Stem;
            internal int[] Page;
            internal int Stopped;
            internal bool WasEnabled, WasQuiet;

            // Written by the drawing thread alone, under Gate when a part begins or ends.
            internal volatile int At;               // the step; Steps.Length: the state of things
            internal volatile bool Counting, Done;
            internal long Since;                    // when the step began, or its counting
            internal readonly object TinyGate = new object();
            internal TinyTest Tiny;
            internal volatile bool Ended;
            internal long Second;
            internal CleanPart First, Last;
            internal string[][] Texts;
            internal double[] Later;                // ms of all steps after each
            internal readonly List<string> State = new List<string>();
            internal readonly List<KeyValuePair<string, double[]>> Textures = new List<KeyValuePair<string, double[]>>();
            internal CleanPart Clean => At == 0 ? First : Last;
        }

        private static readonly object Gate = new object();
        private static Run _run;
        private static volatile bool _awake, _writing;

        /// <summary>A test runs, or its report is still being written or said.</summary>
        internal static bool Awake => _awake;
        internal static bool Running => Volatile.Read(ref _run) != null;

        /// <summary>For the check: what stands for the game, and where the files go.</summary>
        internal static Hands TestHands;
        internal static string TestFolder;
        internal static string Folder => TestFolder ?? Path.Combine(DataFolder.Weather, "tests");

        // ---- beginning and ending -----------------------------------------------------------------------------------------

        /// <summary>`/ws test`, `/ws test stop` and the button. The answer is for the chat.</summary>
        internal static string Command(string option)
        {
            if (option != null && option != "stop")
                return "Use /ws test. The same again, or /ws test stop, ends it.";
            if (Running)
            {
                End("you stopped it", false);
                return "The test has ended. Writing down what there is.";
            }
            if (option == "stop") return "No test is running.";
            if (_writing) return "The last test is still being written. Try again in a moment.";
            return Start();
        }

        private static string Start()
        {
            Hands hands = TestHands ?? InGame();
            string why = hands.Blocked();
            if (why != null) return why;
            hands.CloseMenu();
            FrameTest.Course course = FrameTest.For(PerfPage.Trials(), hands.Falling, hands.Drops);
            var run = new Run
            {
                Course = course,
                Steps = Plan(course),
                Hands = hands,
                Device = hands.Device,
                Page = PerfPage.Steps(),
                Stopped = StoppedParts(),
                WasEnabled = Perf.Enabled,
                WasQuiet = Perf.Quiet,
                Stem = "test-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture),
                First = new CleanPart("clean"),
                Last = new CleanPart("clean again"),
            };
            Words(run);
            run.First.Warm(hands);
            run.Session = new PerfTrace.Session(Path.Combine(Folder, run.Stem + ".tsv.gz"), true) { Flash = true, Reader = new OneTestReport() };
            string settings = hands.Settings();
            var head = new List<string>();
            Tell(head, "versions", hands.Versions);
            Tell(head, "page", () => "The PERFORMANCE page: " + (PerfPage.Stands() ?? "every row at full quality") + ".");
            run.Session.Head = put => WriteHead(run, settings, head, put);
            run.Session.Done = (ended, wrong) => Written(run, ended, wrong);
            run.Since = Perf.Tick();
            lock (Gate)
            {
                if (_run != null || !PerfTrace.Take(run.Session)) return "A test is running already.";
                FlashGrid.Again();
                Perf.Quiet = true;
                Perf.Enabled = false;
                _run = run;
                _awake = true;
                PerfTrace.Go(run.Session, PerfTrace.Clean);
            }
            double seconds = run.Later[0] / 1000.0 + (run.Steps[0].LeadMs + run.Steps[0].Ms) / 1000.0;
            return "The test has begun: about " + Clock(seconds) + ". Stand still and look at what you want measured; the line at the top of the screen says what to do. Your settings are not touched. /ws test stop ends it.";
        }

        private static string Clock(double seconds)
        {
            int whole = Math.Max(0, (int)Math.Ceiling(seconds));
            return (whole / 60).ToString(CultureInfo.InvariantCulture) + ":" + (whole % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        // Every line that can stand on the screen, made before the first part: a text put together while the clean timing runs would be memory of ours.
        private static void Words(Run run)
        {
            run.Texts = new string[run.Steps.Length][];
            run.Later = new double[run.Steps.Length];
            double later = 0.0;
            for (int n = run.Steps.Length - 1; n >= 0; n--)
            {
                Step step = run.Steps[n];
                run.Later[n] = later;
                later += step.LeadMs + step.Ms;
                run.Texts[n] = new string[(int)Math.Ceiling(later / 1000.0) + 2];
                for (int s = 0; s < run.Texts[n].Length; s++)
                    run.Texts[n][s] = "Weather test, part " + (n + 1) + " of " + run.Steps.Length + ": " + step.Says + ". " + Clock(s) + " left.";
            }
        }

        /// <summary>What stands on the screen now, or null.</summary>
        internal static string Line()
        {
            Run run = Volatile.Read(ref _run);
            if (run == null) return null;
            int at = run.At;
            if (at >= run.Steps.Length) return "Weather test: a moment more, then the report.";
            Step step = run.Steps[at];
            double inside = PerfTrace.Ms(Perf.Tick() - Volatile.Read(ref run.Since));
            double left = run.Later[at] + (run.Counting ? step.Ms - inside : step.LeadMs + step.Ms - inside);
            string[] texts = run.Texts[at];
            return texts[Math.Min(Math.Max((int)Math.Ceiling(left / 1000.0), 0), texts.Length - 1)];
        }

        private static int StoppedParts()
        {
            int stopped = 0;
            foreach (Faults.Part part in Faults.All)
                if (part.Stopped) stopped++;
            return stopped;
        }

        /// <summary>Ends the test, whatever part it is in. Any thread, though it is the game's that does it. Everything is back on when this returns; the file is written by the recorder's own thread.</summary>
        internal static void End(string why, bool unloading)
        {
            Run run;
            lock (Gate)
            {
                run = _run;
                if (run == null) return;
                run.Ended = true;
                _writing = true;
                _run = null;
                Back(run);
            }

            lock (run.TinyGate)
            {
                try { run.Tiny?.Dispose(); }
                catch (Exception) { }
                run.Tiny = null;
            }
            run.First.Close();
            run.Last.Close();
            // (Whatever is wrong with one line of the state, the file is written.)
            try { StateOf(run, unloading); }
            catch (Exception ex) { run.State.Add("state: not all of it could be told: " + ex.Message); }
            PerfTrace.Leave(run.Session, why, put => WriteLast(run, put));
        }

        private static void Back(Run run)
        {
            FrameTest.Clear();
            PerfPage.LetGo();
            Perf.Quiet = run.WasQuiet;
            Perf.Enabled = run.WasEnabled;
        }

        // ---- the drawing thread ---------------------------------------------------------------------------------------------

        /// <summary>Drawing thread, once a frame while a test runs, straight after the frame is counted and before anything of it is drawn.</summary>
        internal static void FrameBegins()
        {
            Run run = Volatile.Read(ref _run);
            if (run == null) return;
            long now = Perf.Tick();
            if (run.At >= run.Steps.Length)
            {
                StateFrame(run, now);
                return;
            }

            Step step = run.Steps[run.At];
            double inside = PerfTrace.Ms(now - run.Since);
            if (!run.Counting)
            {
                Enter(run, step);
                // (The last clean part waits until all before it is written: the writer must not run beside it.)
                if (inside < step.LeadMs || (step.Part == Part.Again && !run.Session.Asleep && inside < step.LeadMs + 5000.0)) return;
                lock (Gate)
                {
                    if (run.Ended) return;
                    Volatile.Write(ref run.Since, now);
                    run.Counting = true;
                }
                inside = 0.0;
                if (step.Level == PerfTrace.Clean) run.Clean.Begin(now);
                else PerfTrace.Put("part", step.Name, step.Ms);
            }
            else if (inside >= step.Ms)
            {
                if (step.Level == PerfTrace.Clean) run.Clean.End();
                else PerfTrace.Put("part_end", step.Name, step.Ms);
                lock (Gate)
                {
                    if (run.Ended) return;
                    run.Counting = false;
                    Volatile.Write(ref run.Since, now);
                    FrameTest.Clear();
                    PerfPage.LetGo();
                    run.At++;
                }
                if (run.At < run.Steps.Length) Enter(run, run.Steps[run.At]);
                return;
            }

            if (step.Part == Part.Costs) Leave(run, inside);
            else if (step.Level == PerfTrace.All) PerfRows.Frame(now, ref run.Second);
        }

        // Sets what is measured from here on. Said again in every frame of a part's lead: it costs nothing and mends itself.
        private static void Enter(Run run, Step step)
        {
            if (PerfTrace.Level == step.Level) return;
            lock (Gate)
            {
                if (run.Ended) return;
                Perf.Enabled = step.Level == PerfTrace.All;
                PerfTrace.Go(run.Session, step.Level);
            }
            if (step.Part == Part.Costs) TinyTest.Prepare();        // (its shaders, on another thread, long before they are wanted)
        }

        // What this frame goes without.
        private static void Leave(Run run, double elapsed)
        {
            int at = run.Course.At(elapsed);
            int skip = 0, held = 0;
            if (at >= 0)
            {
                FrameTest.Hold hold = run.Course.Holds[at];
                FrameTest.Trial trial = run.Course.Trials[hold.Mode];
                skip = trial.Skip;
                held = trial.Held;
                PerfTrace.Put("frame_test", trial.Name, at, hold.Mode, elapsed - hold.Start, hold.First, hold.Length, run.Course.Holds.Length);
            }
            FrameTest.Set(skip);
            PerfPage.Hold(held);
            // Ended by another thread since: nothing may stay off.
            if (!run.Ended) return;
            FrameTest.Clear();
            PerfPage.LetGo();
        }

        // ---- the game thread --------------------------------------------------------------------------------------------------

        /// <summary>Game thread, once an update while Awake: whether anything ends the test, and what the clean parts are to know of the world.</summary>
        internal static void Update(bool inWorld)
        {
            Run run = Volatile.Read(ref _run);
            if (run == null)
            {
                if (!_writing) _awake = false;      // (what is still to be said is said right after this)
                return;
            }

            string why = Why(run, inWorld);
            if (why != null || run.Done)
            {
                End(why ?? Complete, false);
                return;
            }

            if (run.Counting && run.At < run.Steps.Length && run.Steps[run.At].Level == PerfTrace.Clean)
                run.Clean.Note(run.Hands);
        }

        private static string Why(Run run, bool inWorld)
        {
            if (!inWorld) return "you left the world";
            if (run.Session.Broke is string broke) return broke;
            Hands hands = run.Hands;
            if (hands.Dead) return "you died";
            // (The chat it was asked for in, or our own menu, may still be closing.)
            if (run.At > 0 || run.Counting || PerfTrace.Ms(Perf.Tick() - Volatile.Read(ref run.Since)) > 2000.0)
            {
                string screen = hands.Screen;
                if (screen != null) return "a menu was opened (" + screen + ")";
            }
            if (!ReferenceEquals(hands.Device, run.Device)) return "the graphics device was lost or made anew";
            if (hands.Blocked() is string blocked) return blocked;
            if (StoppedParts() > run.Stopped) return "a part of the plugin stopped on an error";
            return !PerfPage.Same(run.Page) ? "a row of the PERFORMANCE page was moved" : null;
        }

        // ---- what stands for the game -------------------------------------------------------------------------------------------

        /// <summary>All the test asks of the game. The check gives it a made-up one.</summary>
        internal class Hands
        {
            internal virtual string Blocked() => null;          // why there can be no test now, or null
            internal virtual void CloseMenu() { }
            internal virtual bool Falling => true;              // rain or snow is in the air here
            internal virtual bool Drops => true;                // and there are drops on glass or visor to work out
            internal virtual object Device => null;
            internal virtual bool Dead => false;
            internal virtual string Screen => null;             // a screen before the world that is not the chat
            internal virtual bool InFront => true;
            internal virtual float Clock => 1f;                 // the weather's clock against the player's
            internal virtual bool Camera(out Vector3D at, out Vector3 way) { at = Vector3D.Zero; way = Vector3.Forward; return false; }
            internal virtual string Settings() => "";
            internal virtual string Versions() => "made up";
            internal virtual string LogFile => null;
        }
    }
}
