using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace WeatherSurfaces
{
    /// <summary>
    /// What came of a test (OneTest.cs), in plain words. It is fed every row of the data file as it is written and knows nothing else, so that the same
    /// report comes of the file later (FromFile), and of a recording made before there was this test, as far as that goes.
    ///
    /// What is taken from where: the game's own speed from the two clean parts alone, every frame counted, the long ones too. What a part costs from the
    /// course that leaves it out (FrameSums.cs). Why frames are long, and what lies in them, from the parts that record everything, whose times are the longer for it:
    /// the report says by how much.
    /// </summary>
    internal sealed class OneTestReport
    {
        // ---- the time of frames -------------------------------------------------------------------------------------------------

        /// <summary>A run of frames: how long they took, and whether the long ones among them come at an even beat.</summary>
        internal sealed class Speed
        {
            internal int Frames, LeftOut, Every, LongOf;
            internal double Mean = double.NaN, Mid = double.NaN, Tenth = double.NaN, Hundredth = double.NaN, Worst = double.NaN, Settled = double.NaN, Step = double.NaN;
            internal double Share, LongMs = double.NaN, ShortMs = double.NaN, Border = double.NaN;      // two kinds of frame, if there are: how many are long, how long each kind is
            internal string Pattern;
            internal bool Two => Share > 0.0;
            internal double Fps => 1000.0 / Mean;
            internal double Lost => Two ? Share * (LongMs - ShortMs) : 0.0;

            internal static Speed Of(List<double> ms)
            {
                var speed = new Speed { Frames = ms.Count };
                if (ms.Count < 20) return speed;
                var sorted = new List<double>(ms);
                double sum = 0.0, step = 0.0;
                for (int n = 0; n < ms.Count; n++)
                {
                    sum += ms[n];
                    if (n > 0) step += Math.Abs(ms[n] - ms[n - 1]);
                }
                speed.Mean = sum / ms.Count;
                speed.Step = step / (ms.Count - 1);
                speed.Mid = FrameSums.Middle(sorted);
                speed.Tenth = FrameSums.Rank(sorted, 0.9);
                speed.Hundredth = FrameSums.Rank(sorted, 0.99);
                speed.Worst = sorted[sorted.Count - 1];
                double settled = 0.0;
                int kept = 0;
                foreach (double one in ms)
                    if (one <= 1.75 * speed.Mid) { settled += one; kept++; }
                speed.LeftOut = ms.Count - kept;
                speed.Settled = kept > 0 ? settled / kept : double.NaN;
                speed.Border = Kinds(sorted, 4.0 * speed.Mid);
                if (double.IsNaN(speed.Border)) return speed;
                double longSum = 0.0;
                int longs = 0;
                foreach (double one in ms)
                    if (one > speed.Border) { longSum += one; longs++; }
                speed.Share = longs / (double)ms.Count;
                speed.LongMs = longSum / longs;
                speed.ShortMs = (sum - longSum) / (ms.Count - longs);
                speed.Beat(ms);
                return speed;
            }

            /// <summary>Where a sorted run falls into two kinds, short and long, that lie well apart; not a number if it does not.</summary>
            internal static double Kinds(List<double> sorted, double most)
            {
                int count = sorted.Count;
                double sum = 0.0, square = 0.0;
                foreach (double one in sorted) { double v = Math.Min(one, most); sum += v; square += v * v; }
                double mean = sum / count, spread = square / count - mean * mean;
                if (!(spread > 1e-9)) return double.NaN;
                double below = 0.0, best = 0.0;
                int at = -1;
                for (int n = 0; n < count - 1; n++)
                {
                    below += Math.Min(sorted[n], most);
                    int low = n + 1, high = count - low;
                    double apart = (sum - below) / high - below / low, between = (double)low * high / count / count * apart * apart;
                    if (between > best && sorted[n + 1] > sorted[n]) { best = between; at = n; }
                }
                if (at < 0) return double.NaN;
                double lows = 0.0;
                for (int n = 0; n <= at; n++) lows += Math.Min(sorted[n], most);
                double small = lows / (at + 1), large = (sum - lows) / (count - at - 1), share = (count - at - 1) / (double)count;
                return best >= 0.72 * spread && large >= 1.3 * small && large - small >= 1.5 && share >= 0.01 && share <= 0.65 ? (sorted[at] + sorted[at + 1]) / 2.0 : double.NaN;
            }

            // Every how many frames the long ones come again: the shortest beat at which a frame is of the same kind as the one that many before it, far oftener than chance has it.
            private void Beat(List<double> ms)
            {
                double p = Share;
                var fits = new double[41];
                double most = 0.0;
                for (int beat = 2; beat <= 40 && beat * 4 < ms.Count; beat++)
                {
                    int both = 0;
                    for (int n = beat; n < ms.Count; n++)
                        if (ms[n] > Border && ms[n - beat] > Border) both++;
                    fits[beat] = (both / (double)(ms.Count - beat) - p * p) / (p - p * p);
                    most = Math.Max(most, fits[beat]);
                }
                if (most < 0.5) return;
                for (int beat = 2; beat <= 40; beat++)
                    if (fits[beat] >= 0.5 && fits[beat] >= 0.85 * most) { Every = beat; break; }
                if (Every == 0) return;
                LongOf = Math.Max(1, (int)Math.Round(Share * Every));
                if (Every > 12) return;
                // Two rounds of it as they were, from where they repeat best.
                int from = 0, same = -1;
                for (int n = 0; n + 3 * Every <= ms.Count && same < 2 * Every; n++)
                {
                    int alike = 0;
                    for (int k = 0; k < 2 * Every; k++)
                        if (ms[n + k] > Border == ms[n + k + Every] > Border) alike++;
                    if (alike > same) { same = alike; from = n; }
                }
                var said = new StringBuilder();
                for (int n = from; n < from + 2 * Every && n < ms.Count; n++) said.Append(n > from ? " " : "").Append(ms[n].ToString("0", CultureInfo.InvariantCulture));
                Pattern = said.ToString();
            }
        }

        private sealed class Clean
        {
            internal readonly List<double> Ms = new List<double>(), Every = new List<double>(), Busy = new List<double>();
            internal double Draw, Present, Stall, Between, Whole;
            internal int Limits, Gc0 = -1, Gc1, Gc2, Vsync, Missed;
            internal bool Held, Behind;
            internal double Moved, Turned, ClockLeast = double.NaN, ClockMost = double.NaN, Cap;
            internal Speed Speed;
        }

        // ---- the parts that record everything -----------------------------------------------------------------------------------------

        private const int Cards = 0, Pieces = 1, Passes = 2, Jobs = 3, Kinds = 4;

        private sealed class Frame
        {
            internal int Part;
            internal float Ms = float.NaN;
            internal readonly float[] Parts = new float[FrameLedger.Names.Length];
            internal readonly float[][] Took = new float[Kinds][];
            internal bool Carded;
        }

        private sealed class Column
        {
            internal readonly double[] Sum = new double[6], Least = new double[6], Most = new double[6];
            internal readonly int[] Count = new int[6];
        }

        private readonly Dictionary<long, Frame> _frames = new Dictionary<long, Frame>();
        private readonly Dictionary<string, int>[] _names = new Dictionary<string, int>[Kinds];
        private readonly List<string>[] _order = new List<string>[Kinds];
        private readonly Dictionary<string, Column>[] _columns = { new Dictionary<string, Column>(StringComparer.Ordinal), new Dictionary<string, Column>(StringComparer.Ordinal), new Dictionary<string, Column>(StringComparer.Ordinal) };
        private readonly Clean[] _clean = { new Clean(), new Clean() };
        private readonly List<string> _says = new List<string>(), _changed = new List<string>();
        private readonly List<KeyValuePair<string, double[]>> _textures = new List<KeyValuePair<string, double[]>>();
        private readonly Dictionary<string, int> _missing = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly SortedDictionary<int, FrameTest.Trial> _trials = new SortedDictionary<int, FrameTest.Trial>();
        private readonly List<string> _notTimed = new List<string>();
        private string _build = "?", _stem, _ended = OneTest.Complete;
        private double _dropped;
        private bool _parts, _finished;
        private long _costsFrom = -1, _costsTo = long.MaxValue, _detailFrom = -1, _detailTo = long.MaxValue, _walkFrom = -1, _walkTo = long.MaxValue;
        private int _clockRows, _clockStood;        // frames in which everything was recorded, and those of them in which the weather's clock stood
        private double _clockLeast = double.NaN, _clockMost = double.NaN, _pushed = double.NaN, _fill, _size;

        internal readonly FrameSums Costs = new FrameSums();

        internal OneTestReport()
        {
            for (int n = 0; n < Kinds; n++)
            {
                _names[n] = new Dictionary<string, int>(StringComparer.Ordinal);
                _order[n] = new List<string>();
            }
        }

        private int PartOf(long id) => !_parts ? 0 : _detailFrom >= 0 && id >= _detailFrom && id < _detailTo ? 1 : _walkFrom >= 0 && id >= _walkFrom && id < _walkTo ? 2 : 0;

        /// <summary>One row of the file. (The writer's thread, in the order they are written.)</summary>
        internal void Take(long id, string kind, string name, double a, double b, double c, double d, double e, double f)
        {
            switch (kind)
            {
                case "start": _build = name; return;
                case "test": _stem = name; return;
                case "end": _dropped = double.IsNaN(a) ? 0 : a; return;
                case "part":
                    _parts = true;
                    if (name == "costs") _costsFrom = id;
                    else if (name == "detail") _detailFrom = id;
                    else if (name == "walk") _walkFrom = id;
                    return;
                case "part_end":
                    if (name == "costs") _costsTo = id;
                    else if (name == "detail") _detailTo = id;
                    else if (name == "walk") _walkTo = id;
                    return;
                case "trial":
                {
                    string[] at = name.Split('|');
                    if (at.Length < 6) return;
                    int.TryParse(at[2], out int card);
                    int.TryParse(at[3], out int skip);
                    int.TryParse(at[4], out int held);
                    _trials[(int)a] = new FrameTest.Trial(at[0], skip, 0, card, at[5], b > 0.5, held, at[1].Length > 0 ? at[1] : null);
                    return;
                }
                case "say": _says.Add(name); return;
                case "setting": return;
                case "setting_was": _changed.Add(name); return;
                case "texture": _textures.Add(new KeyValuePair<string, double[]>(name, new[] { a, b, c })); return;
                case "clean":
                {
                    Clean clean = _clean[name == "clean" ? 0 : 1];
                    clean.Ms.Add(a);
                    if (double.IsNaN(b + c + d + e)) return;
                    clean.Draw += b;
                    clean.Present += c;
                    clean.Stall += d;
                    clean.Between += e;
                    clean.Whole += a;
                    clean.Limits++;
                    return;
                }
                case "clean_game":
                {
                    Clean clean = _clean[name == "clean" ? 0 : 1];
                    if (a > 0.0) clean.Every.Add(a);
                    if (b >= 0.0) clean.Busy.Add(b);
                    clean.Held |= c > 0.5;
                    return;
                }
                case "clean_sum":
                {
                    Clean clean = _clean[name == "clean" ? 0 : 1];
                    clean.Gc0 = (int)a;
                    clean.Gc1 = (int)b;
                    clean.Gc2 = (int)c;
                    clean.Moved = d;
                    clean.Turned = e;
                    clean.ClockLeast = f;
                    Clocks(f);
                    return;
                }
                case "clean_more":
                {
                    Clean clean = _clean[name == "clean" ? 0 : 1];
                    clean.ClockMost = a;
                    clean.Cap = b;
                    clean.Vsync = (int)c;
                    clean.Behind = d > 0.5;
                    clean.Missed = (int)e;
                    Clocks(a);
                    return;
                }
                case "missing":
                    _missing.TryGetValue(name, out int times);
                    _missing[name] = times + 1;
                    return;
                case "direction":
                    if (!double.IsNaN(f)) { _clockRows++; if (f == 0.0) _clockStood++; }
                    if (f != 0.0) Clocks(f);
                    break;
                case "card_memory":
                    if (a >= 0.0) _pushed = double.IsNaN(_pushed) ? a : Math.Max(_pushed, a);
                    if (e > 0.0) { _fill = Math.Max(_fill, d); _size = e; }
                    break;
                case "frame_test":
                case "levels_test":
                    if (!_parts && !_trials.ContainsKey((int)b)) _trials[(int)b] = Known(name, (int)b, (int)f);
                    break;
            }

            // (What was asked for in the course may be answered some frames later, when the next part has begun: by its frame it belongs where it was asked.)
            if (!_parts || (id >= _costsFrom && id <= _costsTo && _costsFrom >= 0) || kind == "card_memory") Costs.Take(id, kind, name, a, b, c, d, e, f);
            if (_parts && PartOf(id) == 0) return;
            Detail(id, kind, name, a, b, c, d, e, f);
        }

        // A recording from before the file said what its trials were: by their names, as far as they are known.
        private static FrameTest.Trial Known(string name, int mode, int holds)
        {
            foreach (FrameTest.Trial one in FrameTest.Trials)
                if (one.Name == name) return one;
            int card = name.StartsWith("lighting", StringComparison.Ordinal) ? FrameTest.Lighting : name.StartsWith("surface", StringComparison.Ordinal) ? FrameTest.Older | FrameTest.Newer | FrameTest.Foliage : 0;
            return new FrameTest.Trial(name, mode, 0, card, "", mode > 0 && mode == (holds - 1) / 4);
        }

        private void Clocks(double speed)
        {
            if (double.IsNaN(speed)) return;
            _clockLeast = double.IsNaN(_clockLeast) ? speed : Math.Min(_clockLeast, speed);
            _clockMost = double.IsNaN(_clockMost) ? speed : Math.Max(_clockMost, speed);
        }

        private void Detail(long id, string kind, string name, double a, double b, double c, double d, double e, double f)
        {
            int which = kind == "gpu" ? Cards : kind == "detail" ? Pieces : kind == "pass" ? Passes : kind == "cpu" ? Jobs : -1;
            bool ledger = kind == "stage" || kind == "window";
            if (which < 0 && !ledger && kind != "frame")
            {
                if (kind == "limits" || kind == "game" || kind == "frame_test" || kind == "levels_test" || kind == "memory" || kind == "card_memory") return;
                Dictionary<string, Column> columns = _columns[PartOf(id)];
                string key = kind + "\t" + name;
                if (!columns.TryGetValue(key, out Column column))
                {
                    if (columns.Count > 600) return;        // (names with numbers in them)
                    columns[key] = column = new Column();
                }
                Add(column, 0, a); Add(column, 1, b); Add(column, 2, c); Add(column, 3, d); Add(column, 4, e); Add(column, 5, f);
                return;
            }

            if (!_frames.TryGetValue(id, out Frame frame)) _frames[id] = frame = new Frame { Part = PartOf(id) };
            if (kind == "frame") { frame.Ms = (float)a; return; }
            if (!(a >= 0.0)) return;
            if (ledger)
            {
                int part = FrameLedger.Part(kind, name);
                if (part < 0) return;
                frame.Parts[part] += (float)a;
                frame.Carded = true;
                return;
            }
            if (!_names[which].TryGetValue(name, out int at))
            {
                if (_order[which].Count >= 512) return;
                _names[which][name] = at = _order[which].Count;
                _order[which].Add(name);
            }
            float[] took = frame.Took[which];
            if (took == null || took.Length <= at) { Array.Resize(ref took, Math.Max(64, (at / 64 + 1) * 64)); frame.Took[which] = took; }
            took[at] += (float)a;
        }

        private static void Add(Column column, int n, double value)
        {
            if (double.IsNaN(value)) return;
            column.Least[n] = column.Count[n] == 0 ? value : Math.Min(column.Least[n], value);
            column.Most[n] = column.Count[n] == 0 ? value : Math.Max(column.Most[n], value);
            column.Sum[n] += value;
            column.Count[n]++;
        }

        // ---- worked out ------------------------------------------------------------------------------------------------------------------

        private sealed class Finding { internal double Weight; internal string Short, Long; }
        private readonly List<Finding> _found = new List<Finding>();
        private readonly List<string> _first = new List<string>(), _doubts = new List<string>();
        private Speed _still, _walked;
        private double _stillCard = double.NaN;
        private readonly double[] _ledger = new double[FrameLedger.Names.Length];
        private Speed Own => _clean[0].Speed;           // the game's own speed; null if there was no clean part
        private double OwnMs => Own != null ? Own.Mean : double.NaN;

        /// <summary>The clean parts' speed, for the check.</summary>
        internal Speed CleanSpeed => _clean[0].Speed;
        internal Speed AgainSpeed => _clean[1].Speed;
        internal string Cause { get; private set; }
        internal IEnumerable<string> Warnings => _first;
        internal IEnumerable<string> Doubts => _doubts;

        internal void Finish(string ended)
        {
            if (_finished) return;
            _finished = true;
            if (ended != null) _ended = ended;
            foreach (Clean clean in _clean)
                if (clean.Ms.Count >= 20) clean.Speed = Speed.Of(clean.Ms);
            if (_trials.Count > 1)
            {
                var list = new List<FrameTest.Trial>();
                foreach (KeyValuePair<int, FrameTest.Trial> one in _trials)
                {
                    while (list.Count < one.Key) list.Add(new FrameTest.Trial("?", 0, 0, 0, ""));
                    list.Add(one.Value);
                }
                Costs.Course = new FrameTest.Course(list.ToArray());
            }
            Costs.Finish();
            _still = SpeedOf(1);
            _walked = SpeedOf(2);
            if (!_parts) _still = SpeedOf(0);
            int carded = 0;
            double card = 0.0;
            foreach (Frame frame in _frames.Values)
            {
                if (frame.Part != (_parts ? 1 : 0) || !frame.Carded) continue;
                carded++;
                for (int n = 0; n < _ledger.Length; n++) { _ledger[n] += frame.Parts[n]; card += frame.Parts[n]; }
            }
            for (int n = 0; n < _ledger.Length; n++) _ledger[n] /= Math.Max(1, carded);
            if (carded > 0) _stillCard = card / carded;
            Doubt();
            Warn();
            Find();
        }

        private Speed SpeedOf(int part)
        {
            var ids = new List<long>();
            foreach (KeyValuePair<long, Frame> one in _frames)
                if (one.Value.Part == part && one.Value.Ms > 0f) ids.Add(one.Key);
            if (ids.Count < 20) return null;
            ids.Sort();
            return Speed.Of(ids.ConvertAll(id => (double)_frames[id].Ms));
        }

        private static string N(double value, string form = "0.0") => double.IsNaN(value) || double.IsInfinity(value) ? "-" : value.ToString(form, CultureInfo.InvariantCulture);
        private static string Fps(double ms) => ms > 0.0 ? N(1000.0 / ms, "0") : "-";

        // What cannot be right, said once, with what not to go by.
        private void Doubt()
        {
            Clean clean = _clean[0];
            if (Own != null && clean.Limits > 20)
            {
                double made = (clean.Draw + clean.Present + clean.Stall + clean.Between) / clean.Limits, took = clean.Whole / clean.Limits;
                if (Math.Abs(made - took) > Math.Max(0.5, 0.05 * took))
                    _doubts.Add("Drawing and waiting come to " + N(made) + " ms a frame, but the frames took " + N(took) + ". Trust the frame times, not what is said of what the drawing thread waits for: the game times that itself and leaves something out.");
            }
            double detail = _still?.Mean ?? double.NaN;
            if (!double.IsNaN(_stillCard) && !double.IsNaN(detail) && _stillCard > 1.05 * detail)
                _doubts.Add("The card's parts come to " + N(_stillCard) + " ms a frame while the frames took " + N(detail) + ". Trust the frame times. The parts on the card are too long together, most likely because the card works on two frames at once; go by which is larger, not by the figure.");
            FrameSums.Row all = All;
            if (Own != null && !double.IsNaN(Costs.FullMs) && Math.Abs(Costs.AllMs - Own.Mean) > Math.Max(1.5, 0.15 * Own.Mean))
                _doubts.Add("With nothing left out the frame took " + N(Costs.AllMs) + " ms in part 2 and " + N(Own.Mean) + " in part 1, with only a few card timers between them. The game itself changed meanwhile (what it was doing, or the view): trust the speed from part 1, and take the savings from part 2 as shares.");
            if (all != null && all.Says == FrameSums.Verdict.Saves && all.Saved > Costs.FullMs)
                _doubts.Add("\"Everything of ours\" seems to save more than the whole frame. Do not go by it.");
            if (_dropped > 0) _doubts.Add(N(_dropped, "0") + " rows were lost because the disc was too slow. The sums of the parts that record everything are too small by that much; the clean times are not touched by it.");
        }

        // (The tests there were before said it in another way; a recording ended by hand was as long as it was to be.)
        private bool Whole => _ended == OneTest.Complete || (!_parts && _ended != null && (_ended.EndsWith(" complete", StringComparison.Ordinal) || (_ended == "stop" && _trials.Count < 2)));

        private FrameSums.Row All => Costs.Rows.Count > 0 && Costs.Course.Trials[Costs.Rows[Costs.Rows.Count - 1].Mode].Whole ? Costs.Rows[Costs.Rows.Count - 1] : null;

        // What makes the whole test worth less, before anything else.
        private void Warn()
        {
            double stood = _clockRows > 0 ? _clockStood / (double)_clockRows : 0.0;
            if ((_clockLeast == 0.0 && _clockMost == 0.0) || (double.IsNaN(_clockLeast) && _clockStood > 0))
                _first.Add("THE WEATHER'S CLOCK STANDS STILL. Cloud does not move and nothing is worked out anew, so the plugin costs less than it does in play. Set the weather's speed back to 1 and test again.");
            else if (_clockLeast == 0.0 || stood > 0.05)
                _first.Add("THE WEATHER'S CLOCK STOOD STILL for a while during the test.");
            else if (_clockMost > 1.001)
                _first.Add("THE WEATHER'S CLOCK RUNS FAST, " + N(_clockMost, "0.#") + " times as fast as the game's. Cloud is worked out anew oftener than in play, so the plugin costs more than it does at speed 1.");
            else if (stood > 0.0)
                _first.Add("The weather's clock stood still for a moment (" + _clockStood + " of " + _clockRows + " frames).");
            else if (_clockLeast < 0.999)
                _first.Add("The weather's clock runs slowly (" + N(_clockLeast, "0.##") + " of the game's), so the plugin costs a little less than at speed 1.");
            if (_clean[0].Behind || _clean[1].Behind) _first.Add("THE GAME'S WINDOW WAS NOT IN FRONT for a while in a clean part. Windows and the game both slow a window behind others: do not go by the speed.");
            for (int n = 0; n < 2; n++)
                if (_clean[n].Speed != null && (_clean[n].Moved > 1.0 || _clean[n].Turned > 3.0))
                    _first.Add("You moved in " + (n == 0 ? "the first" : "the last") + " part, where you were to stand still (" + N(_clean[n].Moved, "0.0") + " m, turned " + N(_clean[n].Turned, "0") + " degrees). The speed is that of more than one view.");
            if (!Whole) _first.Add("The test was not finished: " + _ended + ". What there was up to then is below.");
            foreach (string line in _says)
                if (line.StartsWith("faults: ", StringComparison.Ordinal) && line.IndexOf("STOPPED", StringComparison.Ordinal) >= 0) _first.Add("A PART OF THE PLUGIN HAS STOPPED. " + line.Substring(8));
                else if (line.StartsWith("test switches: ", StringComparison.Ordinal)) _first.Add("A test switch is on, which makes the picture and its cost other than in play: " + line.Substring(15) + ".");
        }

        private void Found(double weight, string shortly, string fully) => _found.Add(new Finding { Weight = weight, Short = shortly, Long = fully });

        // Each with a weight in ms a frame, so that the worst comes first.
        private void Find()
        {
            double mean = !double.IsNaN(OwnMs) ? OwnMs : Costs.AllMs;
            Speed beat = Own ?? _still;
            Because(beat);
            if (beat != null && beat.Two)
            {
                string how = beat.Every > 0 ? beat.LongOf + " of every " + beat.Every + " frames " + (beat.LongOf == 1 ? "is" : "are") + " long" : N(100.0 * beat.Share, "0.#") + " in 100 frames are long, at no even beat";
                string text = Capital(how) + ": " + N(beat.LongMs) + " ms against " + N(beat.ShortMs) + ". Without them the frame would take " + N(beat.ShortMs) + " ms (" + Fps(beat.ShortMs) + " FPS), and this is felt as stutter more than the average shows.";
                if (beat.Pattern != null) text += " Frame by frame, in ms: " + beat.Pattern + " ...";
                text += Cause != null ? " " + Cause : " What is different in them could not be told.";
                Found(beat.Lost + 1.0, how + " (" + N(beat.LongMs, "0") + " ms against " + N(beat.ShortMs, "0") + ")" + (_causeShort != null ? ", from " + _causeShort : ""), text);
            }

            if (_pushed > GpuMemory.PushedOut.Much)
            {
                var out_ = _textures.FindAll(t => t.Value[2] > 0.5);
                string which = out_.Count > 0 ? " Of the large textures these lie there: " + Few(out_.ConvertAll(t => t.Key), 5) + "." : _textures.Count > 0 ? " All the large textures looked at are on the card, so it is something smaller." : "";
                Found(Math.Max(3.0, 0.2 * mean), GpuMemory.Size((long)_pushed) + " of the game's data was pushed out of the card's memory",
                    "THE CARD'S MEMORY IS OVER-FULL: " + GpuMemory.Size((long)_pushed) + " of the game's data lay in the PC's memory, which the card reads about ten times as slowly." + which
                    + " \"" + GameTextures.Label + "\" on the PERFORMANCE page gives the game's textures less room, which is the cure to try.");
            }

            FrameSums.Row largest = null;
            foreach (FrameSums.Row row in Costs.Rows)
                if (row != All && row.Key == null && row.Says == FrameSums.Verdict.Saves && (largest == null || row.Saved > largest.Saved)) largest = row;
            if (largest != null)
                Found(largest.Saved, largest.Name + " costs " + N(largest.Saved) + " ms a frame", "The dearest part of ours is \"" + largest.Name + "\": " + N(largest.Saved) + " +/- " + N(largest.Noise) + " ms a frame" + (largest.OnCard ? " of the card's time" : "")
                    + (mean > 0.0 ? ", " + N(100.0 * largest.Saved / mean, "0") + "% of it." : "."));
            FrameSums.Row best = null;
            foreach (FrameSums.Row row in Costs.Rows)
                if (row.Key != null && row.Says == FrameSums.Verdict.Saves && (best == null || row.Saved > best.Saved)) best = row;
            if (best != null)
                Found(0.5 * best.Saved, "\"" + best.Name + "\" would save " + N(best.Saved) + " ms", "Of the PERFORMANCE rows measured this time, \"" + best.Name + "\" would save most: " + N(best.Saved) + " +/- " + N(best.Noise) + " ms a frame.");
            FrameSums.Row slower = null;
            foreach (FrameSums.Row row in Costs.Rows)
                if (row.Says == FrameSums.Verdict.Slower && (slower == null || row.Saved < slower.Saved)) slower = row;
            if (slower != null)
                Found(-0.5 * slower.Saved, "\"" + slower.Name + "\" makes it slower", "\"" + slower.Name + "\" makes the frame " + N(-slower.Saved) + " +/- " + N(slower.Noise) + " ms LONGER, where it was to save time.");

            Speed again = _clean[1].Speed;
            if (Own != null && again != null)
            {
                double more = again.Mean - Own.Mean;
                if (Math.Abs(more) > Math.Max(0.5, 0.05 * Own.Mean))
                    Found(Math.Abs(more), "the game got " + N(Math.Abs(more)) + " ms " + (more > 0 ? "slower" : "faster") + " during the test", "The same view took " + N(again.Mean) + " ms a frame at the end of the test and " + N(Own.Mean) + " at its start: the game got "
                        + (more > 0 ? "SLOWER while it ran, and nothing of the test was on by then." : "faster while it ran. The savings of part 2 may be off by that much."));
            }

            Clean clean = _clean[0];
            if (clean.Busy.Count > 20)
            {
                double busy = Mean(clean.Busy), every = Mean(clean.Every);
                if (busy > 0.8 * Math.Max(every, 16.0)) Found(busy - 0.8 * 16.6, "the game thread is nearly full", "The game thread works " + N(busy) + " ms of every " + N(every) + ": the game itself (blocks, physics, scripts) is close to being what limits it.");
                var sorted = new List<double>(clean.Every);
                double worst = FrameSums.Rank(sorted, 1.0);
                if (worst > 100.0) Found(Math.Min(3.0, worst / 100.0), "the game stood still for " + N(worst, "0") + " ms once", "The longest the game thread went between two updates in part 1 was " + N(worst, "0") + " ms.");
            }
            if (clean.Gc2 > 0)
                Found(0.5 * clean.Gc2, clean.Gc2 + " full memory clean-ups in 20 s", "The game cleaned up all of its memory " + clean.Gc2 + (clean.Gc2 == 1 ? " time" : " times") + " in the twenty seconds of part 1; each can hold every thread up.");
            _found.Sort((x, y) => y.Weight.CompareTo(x.Weight));
        }

        private string _causeShort;

        // Why the long frames are long: the frames of the still part that recorded everything, those that were long against the others.
        private void Because(Speed beat)
        {
            if (beat == null || !beat.Two || _still == null) return;
            int part = _parts ? 1 : 0;
            var carded = new List<KeyValuePair<double, Frame>>();
            var timed = new List<KeyValuePair<double, Frame>>();
            foreach (Frame frame in _frames.Values)
            {
                if (frame.Part != part) continue;
                double card = 0.0;
                foreach (float one in frame.Parts) card += one;
                if (frame.Carded) carded.Add(new KeyValuePair<double, Frame>(card, frame));
                if (frame.Ms > 0f) timed.Add(new KeyValuePair<double, Frame>(frame.Ms, frame));
            }
            double wanted = _still.Two ? _still.LongMs - _still.ShortMs : beat.LongMs - beat.ShortMs;
            // First by the card's own time in a frame: what is drawn in one is on the screen a frame or two later, so the long frame is not the one with the long work.
            if (Split(carded, out List<Frame> with, out List<Frame> without, out double more) && more > 0.35 * wanted)
            {
                Most(with, without, Cards, out string name, out double by);
                Most(with, without, Pieces, out string piece, out double pieceBy);
                int section = -1;
                double sectionBy = 0.0;
                for (int n = 0; n < FrameLedger.Names.Length; n++)
                {
                    double off = 0.0, on = 0.0;
                    foreach (Frame frame in with) on += frame.Parts[n];
                    foreach (Frame frame in without) off += frame.Parts[n];
                    double diff = on / with.Count - off / without.Count;
                    if (diff > sectionBy) { sectionBy = diff; section = n; }
                }
                if (name != null && by > 0.4 * more)
                {
                    _causeShort = Plain(name);
                    Cause = "It is the card's work: in " + N(100.0 * with.Count / carded.Count, "0") + " of 100 frames it has " + N(more) + " ms more to do, " + N(by) + " of it " + Plain(name) + (piece != null && pieceBy > 0.4 * by ? " (mostly \"" + piece + "\")" : "") + ".";
                }
                else if (section >= 0)
                {
                    _causeShort = FrameLedger.Names[section];
                    Cause = "It is the card's work: in " + N(100.0 * with.Count / carded.Count, "0") + " of 100 frames it has " + N(more) + " ms more to do, " + N(sectionBy) + " of it in \"" + FrameLedger.Names[section] + "\", which is not one of our passes by name.";
                }
                return;
            }
            if (Split(timed, out with, out without, out more))
            {
                Most(with, without, Jobs, out string job, out double by);
                if (job != null && by > 0.35 * more)
                {
                    _causeShort = "\"" + job + "\" on the processor";
                    Cause = "It is work on the processor: \"" + job + "\" takes " + N(by) + " ms more in them, of " + N(more) + ".";
                }
                else Cause = "Neither the card nor any of our own work on the processor is longer in them, so it lies in the game itself or in what Windows does beside it.";
            }
        }

        private static bool Split(List<KeyValuePair<double, Frame>> all, out List<Frame> with, out List<Frame> without, out double more)
        {
            with = new List<Frame>();
            without = new List<Frame>();
            more = 0.0;
            if (all.Count < 40) return false;
            List<double> sorted = all.ConvertAll(one => one.Key);
            double border = Speed.Kinds(sorted, 4.0 * FrameSums.Middle(sorted));        // (Middle sorts it)
            if (double.IsNaN(border)) return false;
            double on = 0.0, off = 0.0;
            foreach (KeyValuePair<double, Frame> one in all)
                if (one.Key > border) { with.Add(one.Value); on += one.Key; }
                else { without.Add(one.Value); off += one.Key; }
            more = on / with.Count - off / without.Count;
            return true;
        }

        // Which of our jobs differs most between the two kinds of frame.
        private void Most(List<Frame> with, List<Frame> without, int kind, out string name, out double by)
        {
            name = null;
            by = 0.0;
            for (int n = 0; n < _order[kind].Count; n++)
            {
                double diff = Took(with, kind, n) - Took(without, kind, n);
                if (!(diff > by)) continue;
                by = diff;
                name = _order[kind][n];
            }
        }

        private static double Took(List<Frame> frames, int kind, int n)
        {
            double sum = 0.0;
            foreach (Frame frame in frames)
                if (frame.Took[kind] != null && frame.Took[kind].Length > n) sum += frame.Took[kind][n];
            return sum / Math.Max(1, frames.Count);
        }

        private static string Plain(string name) => name == "the maps of the new cloud" ? "redrawing the cloud maps" : name.StartsWith("the new drawing of the cloud", StringComparison.Ordinal) ? "drawing the cloud" : "\"" + name + "\"";
        private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text.Substring(1);
        private static string Few(List<string> names, int most) => string.Join(", ", names.GetRange(0, Math.Min(most, names.Count))) + (names.Count > most ? " and " + (names.Count - most) + " more" : "");

        private static double Mean(List<double> values)
        {
            double sum = 0.0;
            foreach (double value in values) sum += value;
            return values.Count > 0 ? sum / values.Count : double.NaN;
        }

        // ---- in words ----------------------------------------------------------------------------------------------------------------------

        /// <summary>The one line for the chat, without where the file is.</summary>
        internal string Chat
        {
            get
            {
                string speed = Own != null ? Fps(Own.Mean) + " frames a second (" + N(Own.Mean) + " ms)" : !double.IsNaN(Costs.AllMs) ? "about " + Fps(Costs.AllMs) + " frames a second, with the course running" : "too few frames to tell the speed";
                string worst = _first.Count > 0 && _first[0].StartsWith("THE WEATHER'S CLOCK", StringComparison.Ordinal) ? " " + _first[0].Substring(0, _first[0].IndexOf('.') + 1) : "";
                return (Whole ? "Test done: " : "Test ended early (" + _ended + "): ") + speed + "." + worst + (_found.Count > 0 ? " Largest finding: " + _found[0].Short + "." : " Nothing stands out.");
            }
        }

        /// <summary>The whole report, worst finding first.</summary>
        internal string Text()
        {
            var text = new StringBuilder();
            text.Append("WEATHER SURFACES TEST ").AppendLine(_stem ?? "(from an older recording)");
            text.AppendLine();
            Headline(text);
            if (_first.Count > 0)
            {
                text.AppendLine().AppendLine("READ THIS FIRST");
                foreach (string line in _first) Item(text, "  ! ", line);
            }

            text.AppendLine().AppendLine("WHAT WAS FOUND, the worst first");
            if (_found.Count == 0) text.AppendLine("  Nothing stands out.");
            for (int n = 0; n < _found.Count; n++) Item(text, "  " + (n + 1) + ". ", _found[n].Long);

            HowFast(text);
            HeldUp(text);
            CostsText(text);
            Where(text);
            Recording(text);
            Walking(text);
            State(text);
            if (_doubts.Count > 0)
            {
                text.AppendLine().AppendLine("WHAT NOT TO TRUST");
                foreach (string line in _doubts) Item(text, "  - ", line);
            }
            text.AppendLine().AppendLine("WHERE THE FIGURES COME FROM");
            Item(text, "  ", "The speed comes from parts 1 and 5 alone, in which nothing was recorded but the time of each frame (the line of text at the top of the screen was drawn in all parts). Savings come from part 2, which switches things off with a few card timers running. "
                + "Causes come from parts 3 and 4, which record everything and are slower for it. Every row is in the data file beside this one; its columns are explained at the head of PerfTrace.cs.");
            return text.ToString();
        }

        // A line broken at about 118 letters, its second line under the first's text.
        private static void Item(StringBuilder text, string head, string line)
        {
            string gap = new string(' ', head.Length);
            text.Append(head);
            int across = head.Length;
            foreach (string word in line.Split(' '))
            {
                if (across + word.Length > 118 && across > head.Length)
                {
                    text.AppendLine().Append(gap);
                    across = head.Length;
                }
                if (across > head.Length) { text.Append(' '); across++; }
                text.Append(word);
                across += word.Length;
            }
            text.AppendLine();
        }

        private void Headline(StringBuilder text)
        {
            if (Own == null)
            {
                Item(text, "  ", double.IsNaN(Costs.AllMs) ? "There were too few frames to tell the speed." : "About " + Fps(Costs.AllMs) + " frames a second, " + N(Costs.AllMs) + " ms a frame, all frames counted. (There is no clean part in it: this was measured with the course and its card timers running.)");
                return;
            }
            Item(text, "  ", Fps(Own.Mean) + " FRAMES A SECOND: " + N(Own.Mean) + " ms a frame on average, standing still, every frame counted and nothing recorded meanwhile.");
            FrameSums.Row all = All;
            if (all != null && all.Says == FrameSums.Verdict.Saves)
                Item(text, "  ", "Of that, all of Weather Surfaces together costs " + N(all.Saved) + " +/- " + N(all.Noise) + " ms.");
        }

        private void HowFast(StringBuilder text)
        {
            if (Own == null && _clean[1].Speed == null) return;
            text.AppendLine().AppendLine("HOW FAST (parts 1 and 5, nothing recorded)");
            text.AppendLine("                                         at the start    at the end");
            Speed a = Own, b = _clean[1].Speed;
            Two(text, "frames a second", a, b, s => 1000.0 / s.Mean, "0");
            Two(text, "mean of all frames, ms", a, b, s => s.Mean, "0.00");
            Two(text, "the middle frame", a, b, s => s.Mid, "0.00");
            Two(text, "one frame in ten takes longer than", a, b, s => s.Tenth, "0.00");
            Two(text, "one in a hundred takes longer than", a, b, s => s.Hundredth, "0.00");
            Two(text, "the longest", a, b, s => s.Worst, "0.0");
            Two(text, "from one frame to the next it changes by", a, b, s => s.Step, "0.00");
            Two(text, "settled frames alone (long ones left out)", a, b, s => s.Settled, "0.00");
            Two(text, "  how many that leaves out", a, b, s => s.LeftOut, "0");
            Two(text, "frames timed", a, b, s => s.Frames, "0");
            for (int n = 0; n < 2; n++)
            {
                Clean clean = _clean[n];
                if (clean.Speed == null) continue;
                text.Append(n == 0 ? "  at the start: " : "  at the end:   ").Append(clean.Speed.Two ? clean.Speed.Every > 0 ? clean.Speed.LongOf + " of every " + clean.Speed.Every + " frames long" : N(100.0 * clean.Speed.Share, "0.#") + "% of frames long, no even beat" : "the frames are even");
                if (clean.Gc0 >= 0) text.Append("; memory cleaned up ").Append(clean.Gc0).Append(" small, ").Append(clean.Gc1).Append(" medium, ").Append(clean.Gc2).Append(" full");
                text.AppendLine(".");
            }
        }

        private static void Two(StringBuilder text, string name, Speed a, Speed b, Func<Speed, double> of, string form)
        {
            text.Append("  ").Append(name.PadRight(41)).Append((a == null ? "-" : N(of(a), form)).PadLeft(10)).AppendLine((b == null ? "-" : N(of(b), form)).PadLeft(14));
        }

        private void HeldUp(StringBuilder text)
        {
            Clean clean = _clean[0];
            if (Own == null || clean.Limits < 20) return;
            double draw = clean.Draw / clean.Limits, waits = (clean.Present + clean.Stall) / clean.Limits, between = clean.Between / clean.Limits;
            string limit = FrameSums.Limits(Own.Mean, draw, waits, between, Mean(clean.Every), clean.Cap, clean.Vsync, clean.Held);
            // (Whether it is the card or a cap nobody told the game of shows only when something is left out.)
            if (limit.StartsWith("the card", StringComparison.Ordinal) && Costs.Limit.StartsWith("a frame cap", StringComparison.Ordinal)) limit = Costs.Limit;
            text.AppendLine().AppendLine("WHAT HOLDS THE FRAME UP");
            Item(text, "  ", Capital(limit) + ". The drawing thread draws for " + N(draw) + " ms a frame, waits " + N(waits) + " for the card and " + N(between) + " for anything else." + (limit == "the card" ? " With a card that took no time it could reach about " + Fps(draw + between) + " FPS." : ""));
            if (clean.Busy.Count > 0) Item(text, "  ", "The game thread works " + N(Mean(clean.Busy)) + " ms of every " + N(Mean(clean.Every)) + ".");
        }

        private void CostsText(StringBuilder text)
        {
            if (Costs.Rows.Count == 0 || double.IsNaN(Costs.FullMs)) return;
            text.AppendLine().AppendLine("WHAT EACH PART COSTS (part 2: ms a frame saved with it off, against " + N(Costs.AllMs) + " ms with all of it on)");
            text.AppendLine("     Saved   +/-");
            Rows(text, row => row.Key == null && row != All, null);
            FrameSums.Row all = All;
            if (all != null) Rows(text, row => row == all, null);
            if (Costs.Rows.Exists(row => row.Key != null))
            {
                text.AppendLine("  Rows of the PERFORMANCE page, at their lowest against what is set now:");
                Rows(text, row => row.Key != null, null);
                text.AppendLine("  (There is not time for every row in one test. The next one takes those that have waited longest.)");
            }
            if (all?.HeldBy != null)
                Item(text, "  ", "With everything of ours off the frame only came down to " + N(all.Ms) + " ms: " + all.HeldBy + ", held it there with the card idle for " + N(all.Idle) + " ms, which is counted as saved.");
            Item(text, "  ", "The parts overlap, so they do not add up. Frames counted: " + Costs.FullFrames + " with everything on, their mean " + N(Costs.FullMs) + " ms settled and " + N(Costs.AllMs) + " with the " + Costs.Hitches + " single hitches of all holds in it. "
                + FrameTest.StillRuns);
        }

        private void Rows(StringBuilder text, Predicate<FrameSums.Row> which, string none)
        {
            List<FrameSums.Row> rows = Costs.Rows.FindAll(which);
            rows.Sort((x, y) => (double.IsNaN(y.Saved) ? double.MinValue : y.Saved).CompareTo(double.IsNaN(x.Saved) ? double.MinValue : x.Saved));
            foreach (FrameSums.Row row in rows)
            {
                text.Append("  ").Append((row.Says == FrameSums.Verdict.Invalid ? "-" : N(row.Saved, "0.00")).PadLeft(8)).Append((row.Says == FrameSums.Verdict.Invalid ? "-" : N(row.Noise, "0.00")).PadLeft(6)).Append("  ").Append(row.Name);
                if (row.Says == FrameSums.Verdict.None) text.Append(": too little to be told from chance");
                else if (row.Says == FrameSums.Verdict.Invalid) text.Append(": not counted, ").Append(row.Why);
                else if (row.Says == FrameSums.Verdict.Slower) text.Append(": SLOWER so");
                if (row.Says != FrameSums.Verdict.Invalid && row.Good < 2) text.Append(" (one trial of two: ").Append(row.Why).Append(")");
                if (row.Says != FrameSums.Verdict.Invalid && row.Draw > Math.Max(row.DrawNoise, 0.2)) text.Append(" (and ").Append(N(row.Draw, "0.0")).Append(" ms of the drawing thread)");
                text.AppendLine();
            }
        }

        private void Where(StringBuilder text)
        {
            if (double.IsNaN(_stillCard) || _still == null) return;
            text.AppendLine().AppendLine("WHERE THE CARD'S TIME GOES (" + (_parts ? "part 3, everything recorded" : "the whole recording" + (_trials.Count > 1 ? ", also while parts were left out" : "")) + "; mean of all frames, ms)");
            for (int n = 0; n < _ledger.Length; n++)
                text.Append(N(_ledger[n], "0.00").PadLeft(10)).Append(N(100.0 * _ledger[n] / _stillCard, "0").PadLeft(5)).Append("%  ").AppendLine(FrameLedger.Names[n]);
            text.Append(N(_stillCard, "0.00").PadLeft(10)).Append("        together; the frames took ").Append(N(_still.Mean, "0.00")).AppendLine(". Time the card stands idle is in the first or the last of these.");
            var still = new List<Frame>();
            foreach (Frame frame in _frames.Values)
                if (frame.Part == (_parts ? 1 : 0) && frame.Carded) still.Add(frame);
            Largest(text, "  Our own passes on the card:", still, Cards, 12);
            Largest(text, "  Our own jobs on the processor:", still, Jobs, 8);
        }

        private void Largest(StringBuilder text, string title, List<Frame> frames, int kind, int most)
        {
            if (frames.Count == 0) return;
            var all = new List<KeyValuePair<string, double>>();
            for (int n = 0; n < _order[kind].Count; n++) all.Add(new KeyValuePair<string, double>(_order[kind][n], Took(frames, kind, n)));
            all.Sort((x, y) => y.Value.CompareTo(x.Value));
            if (all.Count == 0) return;
            text.AppendLine(title);
            for (int n = 0; n < all.Count && n < most && all[n].Value >= 0.005; n++) text.Append(N(all[n].Value, "0.00").PadLeft(10)).Append("  ").AppendLine(all[n].Key);
        }

        private void Recording(StringBuilder text)
        {
            if (Own == null) return;
            double own = _clean[1].Speed != null ? (Own.Mean + _clean[1].Speed.Mean) / 2.0 : Own.Mean;
            var said = new List<string>();
            if (!double.IsNaN(Costs.AllMs)) said.Add("with the few card timers of part 2 a frame took " + N(Costs.AllMs, "0.00") + " ms (" + Signed(Costs.AllMs - own) + ")");
            if (_still != null) said.Add("with everything recorded, in part 3, " + N(_still.Mean, "0.00") + " (" + Signed(_still.Mean - own) + ")");
            if (said.Count == 0) return;
            text.AppendLine().AppendLine("WHAT THE RECORDING ITSELF COST");
            Item(text, "  ", "The clean parts took " + N(own, "0.00") + " ms a frame; " + string.Join(", and ", said) + ". Whatever is under a tenth of a millisecond or so is chance.");
        }

        private static string Signed(double value) => double.IsNaN(value) ? "-" : value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);

        private void Walking(StringBuilder text)
        {
            if (_walked == null) return;
            text.AppendLine().AppendLine("WHILE YOU WALKED (part 4, everything recorded)");
            Item(text, "  ", N(_walked.Mean) + " ms a frame against " + N(_still?.Mean ?? double.NaN) + " standing still. One frame in a hundred took longer than " + N(_walked.Hundredth) + " ms, the longest " + N(_walked.Worst) + ".");
        }

        private string Range(string kind, int n, string form)
        {
            Column all = null;
            foreach (KeyValuePair<string, Column> one in _columns[_parts ? 1 : 0])
                if (one.Key.StartsWith(kind + "\t", StringComparison.Ordinal)) all = one.Value;
            if (all == null || all.Count[n] == 0) return null;
            string least = N(all.Least[n], form), most = N(all.Most[n], form);
            return least == most ? least : least + " to " + most;
        }

        private void State(StringBuilder text)
        {
            text.AppendLine().AppendLine("HOW THINGS STAND");
            string wind = Range("wind", 1, "0.0"), rain = Range("rain", 0, "0.00"), outflow = Range("outflow", 0, "0.00"), clock = Range("direction", 5, "0.##"), light = Range("flash_whole", 0, "0.##");
            if (wind != null)
                Item(text, "  ", "In part 3: wind " + wind + " m/s where you stood, gusts of strength " + Range("wind", 3, "0.00") + "; rain as drawn " + (rain ?? "-") + " of 1; the edge of a storm's cold air " + (outflow ?? "-") + " of 1; the weather's clock at " + (clock ?? "-") + " times the game's"
                    + (light != null ? "; the picture's light " + light + " thousandths" : "") + ".");
            foreach (string line in _says)
                if (line[0] != '+' && !line.StartsWith("test switches: ", StringComparison.Ordinal) && !line.StartsWith("page: ", StringComparison.Ordinal)) Item(text, "  ", Capital(line));
                else if (line.StartsWith("page: ", StringComparison.Ordinal)) Item(text, "  ", line.Substring(6));
            if (_size > 0.0 || !double.IsNaN(_pushed))
                Item(text, "  ", "The card's memory: up to " + GpuMemory.Size((long)_fill) + " of " + GpuMemory.Size((long)_size) + " filled by everybody together; pushed out of it: " + (double.IsNaN(_pushed) ? "not known" : GpuMemory.Size((long)_pushed)) + ".");
            if (_textures.Count > 0)
            {
                var gone = _textures.FindAll(t => t.Value[2] > 0.5);
                int unknown = _textures.FindAll(t => double.IsNaN(t.Value[1])).Count;
                Item(text, "  ", "Large textures looked at: " + _textures.Count + ". " + (gone.Count == 0 ? "All that answered lie on the card." : "NOT on the card: " + Few(gone.ConvertAll(t => t.Key), 8) + ".") + (unknown > 0 ? " " + unknown + " gave no answer." : ""));
            }
            if (_missing.Count > 0)
            {
                int all = 0;
                string most = null;
                foreach (KeyValuePair<string, int> one in _missing)
                {
                    all += one.Value;
                    if (most == null || one.Value > _missing[most]) most = one.Key;
                }
                Item(text, "  ", all + " single measurements gave no answer, most often \"" + most + "\" (" + _missing[most] + "). They are left out, not counted as nought.");
            }
            text.AppendLine().AppendLine("SETTINGS CHANGED SINCE THE LAST TEST");
            if (_changed.Count == 0) text.AppendLine("  There is no earlier test to compare with.");
            else if (_changed.Count == 1 && _changed[0] == "none") text.AppendLine("  None.");
            else
                foreach (string line in _changed) Item(text, "  ", line);
            if (_build != "?") text.Append("  (Build ").Append(_build).AppendLine(".)");
        }

        // ---- from the disc ------------------------------------------------------------------------------------------------------------------

        /// <summary>The report of a file on the disc, packed or not.</summary>
        internal static OneTestReport FromFile(string path)
        {
            var report = new OneTestReport();
            string ended = null;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (Stream open = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(stream, CompressionMode.Decompress) : (Stream)stream)
            using (var from = new StreamReader(open))
            {
                from.ReadLine();
                for (string line = from.ReadLine(); line != null; line = from.ReadLine())
                {
                    string[] at = line.Split('\t');
                    if (at.Length != 11 || !long.TryParse(at[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) continue;
                    if (at[3] == "end") ended = at[4];
                    report.Take(id, at[3], at[4], Value(at[5]), Value(at[6]), Value(at[7]), Value(at[8]), Value(at[9]), Value(at[10]));
                }
            }
            report.Finish(ended ?? "the file breaks off");
            return report;
        }

        private static double Value(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : double.NaN;
    }
}
