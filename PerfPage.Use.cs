using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace WeatherSurfaces
{
    // How the rows of PerfPage.cs are used: what a control reads, the one slider over them all, the test that measures them
    // (OneTest.cs), and the figures it leaves beside the rows. Nobody who builds a control needs to change this file.
    internal static partial class PerfPage
    {
        internal sealed class Control
        {
            internal readonly string Key, Field;        // the name in the settings file; the field of WeatherState (and of Resolved)
            internal readonly Func<int> Get;
            internal readonly Action<int> Set;

            internal bool On;               // the control is there: its row is shown, and At gives what is set. Off: At gives 0, whatever a file says
            internal bool NearFarOnly;      // it acts only on the near and far clouds: no row, and no trial, with the classic ones
            internal string Section, Label, Hint;
            internal string[] Names;        // what the row shows at each step, from today's on
            internal float[] Values;        // and what each step means to the code that reads it
            internal int[] Quality;         // the row's step at each step of "Quality against speed"
            internal Func<int, string> Says;        // only for a row that is not for time (Apart): what stands beside it at a step, in place of what the test measured
            internal int Card, CatchUpMs;   // for the test: the parts of the frame on the card its work is done in (FrameTest: Setup, Older ...), and how much longer the picture needs to settle after it

            internal Control(string key, string field, Func<int> get, Action<int> set)
            {
                Key = key;
                Field = field;
                Get = get;
                Set = set;
            }

            internal int Last => Names.Length - 1;
            internal bool Shown => On && (!NearFarOnly || WeatherState.CloudDrawNew);
        }

        // ---- what the work reads --------------------------------------------------------------------------------------------

        /// <summary>
        /// The step a control is to work at in this frame: 0 is today's, Last the lowest. On any thread. It is the setting, held to its
        /// range, or for as long as the test holds the row down, the lowest. It can change from any frame to the next, both
        /// ways and by any number of steps, but never within a frame: the drawing thread notes the steps as the frame begins.
        /// (Outside the game, where no frame begins, it is what is set now.)
        /// </summary>
        internal static int At(Control control)
        {
            int[] frame = _frame;
            int n = Array.IndexOf(Every, control);
            return frame != null ? frame[n] : Work(n);
        }

        // The page's rows, all of them, in the order they stand: those the slider moves, then those it leaves alone.
        internal static readonly Control[] Every = Both(All, Apart);

        private static Control[] Both(Control[] first, Control[] then)
        {
            var both = new Control[first.Length + then.Length];
            first.CopyTo(both, 0);
            then.CopyTo(both, first.Length);
            return both;
        }

        private static volatile int[] _frame;       // the steps of this frame, in the order of Every. Never written to: a frame with other steps has another one

        /// <summary>Drawing thread, as a frame begins and before anything of it is drawn (PerfTrace.BeginFrame).</summary>
        internal static void NextFrame()
        {
            int[] frame = _frame;
            bool same = frame != null;
            for (int n = 0; n < Every.Length && same; n++)
                same = frame[n] == Work(n);
            if (same)
                return;
            frame = new int[Every.Length];
            for (int n = 0; n < Every.Length; n++)
                frame[n] = Work(n);
            _frame = frame;
        }

        private static int Work(int n)
        {
            Control control = Every[n];
            if (!control.On)
                return 0;
            int held = n < All.Length ? Volatile.Read(ref _held) : 0;
            return held == n + 1 ? control.Last : AsSet(control);
        }

        // What the row is set to, held to its range. (0 where there is no control yet.)
        private static int AsSet(Control control) => control.On ? Kept(control.Get(), control) : 0;

        /// <summary>The same as a value: every so many frames, one pixel in so many, metres (each control's Values).</summary>
        internal static float Value(Control control) => control.Values[At(control)];

        private static int Kept(int step, Control control) => step < 0 ? 0 : step > control.Last ? control.Last : step;

        // ---- "Quality against speed" ---------------------------------------------------------------------------------------

        internal const string QualityLabel = "Quality against speed", QualityHint = "Sets the rows below together, the least visible change first; Far cloud refresh stays at full. "
            + "Fully right puts them back as you had set them yourself. If you then change a row by hand, this shows \"own mix\". Right-click sets every row to full quality.";

        internal static int LastLevel => LevelNames.Length - 1;
        internal static string[] Levels => LevelNames;

        /// <summary>Whether any row is there for the slider to set.</summary>
        internal static bool Any
        {
            get
            {
                foreach (Control control in All)
                    if (control.On) return true;
                return false;
            }
        }

        private static int Level => Math.Min(Math.Max(WeatherState.PerfQuality, 0), LastLevel);
        private static int StepAt(Control control, int level) => Kept(control.Quality[level], control);

        /// <summary>Whether a row stands somewhere else than the slider puts it.</summary>
        internal static bool OwnMix
        {
            get
            {
                int level = Level;
                foreach (Control control in All)
                    if (control.On && AsSet(control) != StepAt(control, level)) return true;
                return false;
            }
        }

        internal static string LevelSaid => OwnMix ? "own mix" : LevelNames[Level];

        /// <summary>
        /// Moves the slider. Leaving the top, what the owner has set is noted (PerfOwn, saved with the rest); back at the top it is put
        /// back. Anywhere else the rows take their steps from the table. A row whose control is not there yet is left alone, at 0.
        /// </summary>
        internal static void SetLevel(int level)
        {
            level = Math.Min(Math.Max(level, 0), LastLevel);
            int was = Level;
            if (level == was)
                return;
            if (was == 0)
                WeatherState.PerfOwn = Noted();
            if (level == 0)
            {
                Put(WeatherState.PerfOwn);
                WeatherState.PerfOwn = string.Empty;
            }
            else
                foreach (Control control in All)
                    if (control.On) control.Set(StepAt(control, level));
            WeatherState.PerfQuality = level;
        }

        /// <summary>Every row at today's, and nothing noted.</summary>
        internal static void AllFull()
        {
            foreach (Control control in All)
                control.Set(0);
            WeatherState.PerfQuality = 0;
            WeatherState.PerfOwn = string.Empty;
        }

        // The rows that are not at 0, as "perfRain:2 perfAir:1".
        private static string Noted()
        {
            var text = new StringBuilder();
            foreach (Control control in All)
            {
                int step = AsSet(control);
                if (step > 0)
                    text.Append(text.Length > 0 ? " " : "").Append(control.Key).Append(':').Append(step.ToString(CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }

        private static void Put(string noted)
        {
            var steps = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string one in (noted ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int at = one.IndexOf(':');
                if (at > 0 && int.TryParse(one.Substring(at + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int step))
                    steps[one.Substring(0, at)] = step;
            }
            foreach (Control control in All)
                if (control.On)
                    control.Set(steps.TryGetValue(control.Key, out int step) ? Kept(step, control) : 0);
        }

        // ---- the test ------------------------------------------------------------------------------------------------------

        private static int _held;       // 0: nothing is held; n + 1: row n of All is held at its lowest

        internal static void Hold(int what) => Volatile.Write(ref _held, what);
        internal static void LetGo() => Volatile.Write(ref _held, 0);

        /// <summary>
        /// For the test in the game (OneTest.cs): a trial for each row that is shown and not at its lowest already, those that have not been measured for the longest first.
        /// There is not time for all of them in one test; the others come next time.
        /// </summary>
        internal static List<FrameTest.Trial> Trials()
        {
            var trials = new List<KeyValuePair<DateTime, FrameTest.Trial>>();
            for (int n = 0; n < All.Length; n++)
            {
                Control control = All[n];
                if (!control.Shown) continue;
                int now = AsSet(control);
                if (now >= control.Last) continue;
                string to = control.Names[control.Last];
                trials.Add(new KeyValuePair<DateTime, FrameTest.Trial>(MeasuredAt(control.Key), new FrameTest.Trial(control.Label + ": " + to, 0, control.CatchUpMs, control.Card, "At \"" + to + "\" in place of \"" + control.Names[now] + "\". " + control.Hint, held: n + 1, key: control.Key)));
            }
            // (In the page's own order among those as old as each other.)
            var sorted = new List<FrameTest.Trial>();
            while (trials.Count > 0)
            {
                int oldest = 0;
                for (int n = 1; n < trials.Count; n++)
                    if (trials[n].Key < trials[oldest].Key) oldest = n;
                sorted.Add(trials[oldest].Value);
                trials.RemoveAt(oldest);
            }
            return sorted;
        }

        private static DateTime MeasuredAt(string key) => Figures().TryGetValue(key, out Figure figure)
            && DateTime.TryParseExact(figure.When, WhenForm, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime when) ? when : DateTime.MinValue;

        private const string WhenForm = "d MMM yyyy, HH:mm";

        /// <summary>What every row of the page is set to, and last which clouds are drawn: the test ends if it changes, since what it measures against has gone.</summary>
        internal static int[] Steps()
        {
            var steps = new int[Every.Length + 1];
            for (int n = 0; n < Every.Length; n++) steps[n] = AsSet(Every[n]);
            steps[Every.Length] = WeatherState.CloudDrawNew ? 1 : 0;
            return steps;
        }

        /// <summary>Whether it still is. (Asked in every update of a test, the clean parts among them: no memory is made.)</summary>
        internal static bool Same(int[] steps)
        {
            for (int n = 0; n < Every.Length; n++)
                if (steps[n] != AsSet(Every[n])) return false;
            return steps[Every.Length] == (WeatherState.CloudDrawNew ? 1 : 0);
        }

        /// <summary>How the page stands, in words, for the test's report: what a frame cost is worth little without it. Null with every row at full quality.</summary>
        internal static string Stands()
        {
            var rows = new List<string>();
            foreach (Control control in Every)
                if (control.Shown && AsSet(control) > 0)
                    rows.Add(control.Label + " " + control.Names[AsSet(control)]);
            if (GameTextures.Stands() is string textures)
                rows.Add(textures);
            return rows.Count == 0 ? null : string.Join(", ", rows);
        }

        // ---- the figures beside the rows -----------------------------------------------------------------------------------

        private sealed class Figure
        {
            public double Saved, Noise, Whole;
            public string Says, When;
        }

        private const string FileName = "levels-last.txt";
        private static volatile Dictionary<string, Figure> _figures;
        private static string _folder = null;       // (a check points it elsewhere)
        private static string Folder => _folder ?? Path.Combine(DataFolder.Weather, "perf");
        internal static void Files(string folder) { _folder = folder; _figures = null; }

        /// <summary>The writer's thread, when a test has been worked out: keeps what each row saved, in the file and beside the rows. A row that was not counted keeps what it had. What went wrong, or null.</summary>
        internal static string Keep(FrameSums sums)
        {
            var figures = new Dictionary<string, Figure>(Figures(), StringComparer.Ordinal);
            string when = DateTime.Now.ToString(WhenForm, CultureInfo.InvariantCulture);
            bool any = false;
            foreach (FrameSums.Row row in sums.Rows)
                if (row.Key != null && row.Says != FrameSums.Verdict.Invalid)
                {
                    figures[row.Key] = new Figure { Saved = Math.Round(row.Saved, 3), Noise = Math.Round(row.Noise, 3), Whole = Math.Round(sums.FullMs, 3), Says = row.Says.ToString(), When = when };
                    any = true;
                }
            if (!any)
                return null;

            _figures = figures;
            var text = new StringBuilder();
            foreach (KeyValuePair<string, Figure> one in figures)
                text.Append(one.Key).Append('\t').Append(one.Value.Saved.ToString("0.000", CultureInfo.InvariantCulture)).Append('\t').Append(one.Value.Noise.ToString("0.000", CultureInfo.InvariantCulture)).Append('\t')
                    .Append(one.Value.Whole.ToString("0.000", CultureInfo.InvariantCulture)).Append('\t').Append(one.Value.Says).Append('\t').AppendLine(one.Value.When);
            try
            {
                Directory.CreateDirectory(Folder);
                string path = Path.Combine(Folder, FileName), beside = path + ".tmp";
                File.WriteAllText(beside, text.ToString(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(beside, path, null);
                else File.Move(beside, path);
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return "The figures beside the rows could not be saved: " + ex.Message;
            }
        }

        private static Dictionary<string, Figure> Figures()
        {
            Dictionary<string, Figure> figures = _figures;
            if (figures != null)
                return figures;
            figures = new Dictionary<string, Figure>(StringComparer.Ordinal);
            try
            {
                string path = Path.Combine(Folder, FileName);
                if (File.Exists(path))
                    foreach (string line in File.ReadAllLines(path))
                    {
                        string[] at = line.Split('\t');
                        if (at.Length == 6 && Number(at[1], out double saved) && Number(at[2], out double noise) && Number(at[3], out double whole))
                            figures[at[0]] = new Figure { Saved = saved, Noise = noise, Whole = whole, Says = at[4], When = at[5] };
                    }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            _figures = figures;
            return figures;
        }

        private static bool Number(string text, out double value) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        /// <summary>What stands at the right end of a row: what its lowest step saved when it was last measured. Empty if it never was.</summary>
        internal static string Beside(Control control)
        {
            if (control.Says != null)
                return control.Says(AsSet(control));
            if (!Figures().TryGetValue(control.Key, out Figure figure))
                return string.Empty;
            return figure.Says == nameof(FrameSums.Verdict.Saves) ? "saves " + Ms(figure.Saved) : figure.Says == nameof(FrameSums.Verdict.Slower) ? "adds " + Ms(-figure.Saved) : "no clear gain";
        }

        /// <summary>The same in full, for the row's hint.</summary>
        internal static string Measured(Control control)
        {
            if (control.Says != null)
                return "Not moved by \"" + QualityLabel + "\".";
            if (!Figures().TryGetValue(control.Key, out Figure figure))
                return "Not measured yet: /ws test does it, a few rows each time.";
            return "Last measured " + figure.When + ", at " + figure.Whole.ToString("0.0", CultureInfo.InvariantCulture) + " ms a frame: fully left saved " + figure.Saved.ToString("0.00", CultureInfo.InvariantCulture)
                + " +/- " + figure.Noise.ToString("0.00", CultureInfo.InvariantCulture) + " ms against what was set then.";
        }

        private static string Megabytes(long bytes) => (bytes / 1048576.0).ToString("0", CultureInfo.InvariantCulture) + " MB";

        private static string Ms(double value) => value.ToString("0.0", CultureInfo.InvariantCulture) + " ms";

        // ---- for the settings table's own check ----------------------------------------------------------------------------

        internal static List<string> Faults()
        {
            var faults = new List<string>();
            foreach (Control control in Apart)
                if (control.Names == null || control.Names.Length < 2 || control.Values == null || control.Values.Length != control.Names.Length || control.Says == null
                    || string.IsNullOrEmpty(control.Hint) || string.IsNullOrEmpty(control.Label) || string.IsNullOrEmpty(control.Section))
                    faults.Add(control.Key + ": a row apart needs at least two steps, a value for each name, a label, a hint, a section and something to say beside it");
            string section = null;
            var sections = new HashSet<string>(StringComparer.Ordinal);
            foreach (Control control in All)
            {
                if (control.Names == null || control.Names.Length < 2 || control.Values == null || control.Values.Length != control.Names.Length)
                {
                    faults.Add(control.Key + ": it needs at least two steps, and a value for each name");
                    continue;
                }
                bool right = control.Quality != null && control.Quality.Length == LevelNames.Length && control.Quality[0] == 0
                    && (control.Quality[LastLevel] == control.Last || control.Quality[LastLevel] == 0);     // (0 to the end: the slider leaves the row at full)
                for (int n = 1; right && n < LevelNames.Length; n++)
                    right = control.Quality[n] >= control.Quality[n - 1];
                if (!right)
                    faults.Add(control.Key + ": its Quality line must have " + LevelNames.Length + " steps, begin with 0, never go back and end with its last step, " + control.Last + ", or stay at 0");
                if (string.IsNullOrEmpty(control.Hint) || string.IsNullOrEmpty(control.Label) || control.Card == 0)
                    faults.Add(control.Key + ": it has no label, no hint or no part of the frame to be measured in");
                if (control.Section != section && !sections.Add(section = control.Section))
                    faults.Add(control.Key + ": the rows of its section do not stand together");
            }
            return faults;
        }
    }
}
