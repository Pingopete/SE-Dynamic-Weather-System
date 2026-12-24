using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace WeatherSurfaces
{
    /// <summary>The parts of a frame on the card, first to last. Together they are the whole frame: each begins where the one before it ends.</summary>
    internal static class FrameLedger
    {
        internal static readonly string[] Names =
        {
            "setup, before the world is drawn", "older objects and terrain", "newer objects", "decals", "foliage and what is hidden", "resolve before lighting",
            "moon and cloud shadow on the ground", "game lighting", "between lighting and sky", "our sky", "end of the frame",
        };

        /// <summary>Which part a recorded span belongs to, or -1. tools/perf-report.js has the same list.</summary>
        internal static int Part(string kind, string name)
        {
            if (kind == "stage")
                switch (name)
                {
                    case "setup and wait for geometry": return 0;
                    case "legacy geometry and materials": return 1;
                    case "instanced geometry and materials": return 2;
                    case "depth and decals": return 3;
                    case "foliage and occlusion": return 4;
                    case "resolve before lighting": return 5;
                    case "game lighting": return 7;
                    case "remaining resolve": return 8;
                    case "after resolve to sky": return 8;
                }
            else if (kind == "window")
                switch (name)
                {
                    case "lighting start to shadow start": return 6;
                    case "shadow start to shadow end": return 6;
                    case "sky start to sky end": return 9;
                    case "sky end to next frame": return 10;
                }
            return -1;
        }
    }

    /// <summary>
    /// The sums of the second part of the test in the game: how long frames took in each hold, what each trial saved, and how far that
    /// can be trusted. Fed the recording's own rows as they are written, off the drawing thread, and worked out when it ends.
    /// tools/perf-report.js does the same sums from the file; tools/frame-test-check.ps1 holds the two against each other.
    ///
    /// A hold counts by the mean time of its settled frames, leaving out any that took over 1.75 times its middle one (a
    /// hitch) if there are but a few of them. Where long frames come all the time (the cloud maps redrawn three frames in eight, on the owner's PC of
    /// 23 December 2026: 683 frames were thrown away as hitches, and with them what the maps cost) they are the frame, and stay. (The mean and not the middle one: the cloud maps and the sky's light do their work in some frames and not in
    /// others.) A trial saves the mean of the full holds on either side, less its own. What the same sum gives with a full
    /// hold in the middle, where nothing was left out, is noise: the largest but a twentieth of those is how far one trial can
    /// be out by chance, and two trials together by that over the root of two. The +/- is that, or half of what the two trials
    /// differ by, whichever is more. A saving no larger than its +/- is not called one.
    ///
    /// The sum is done three times over: on the time the card spent in the parts of the frame the trial's work is done in
    /// (FrameTest.Trial.Card), on the whole frame's time, and on the drawing thread's own work. A trial is judged by the first.
    /// In real recordings the whole frame's time sways by a millisecond and more from one hold to the next with nothing
    /// changed, the card's time in one part by about a tenth of that, so most parts of ours would be lost in the whole frame's
    /// noise. "Everything of ours" is judged by the whole frame, which is what it is there to say. The drawing thread's work
    /// is given beside them: while the card holds the frame up, less of it cannot show in the frame's time at all.
    ///
    /// With everything of ours off the frame can come up against a frame cap: the owner's graphics driver holds every game to 117
    /// FPS, which the game knows nothing of. The drawing thread then stands in Present as if it waited for the card, and the card
    /// stands idle at the end of the frame. That time is counted as saved, or the cap would be given out as what our parts
    /// cost (Uncap). And where a cap holds the full picture up too, the trials show it: what they save on the card turns
    /// up as idle time at the end of the frame (Limits, in Finish).
    ///
    /// The words for it all are the report's (OneTest.Report.cs).
    /// </summary>
    internal sealed class FrameSums
    {
        internal const int Fewest = 8;
        private const double HitchTimes = 1.75;
        private const double PauseMs = 250.0;       // an update of the game that long, or that long after the one before it, is a pause or a stall and no part of the game's pace

        private FrameTest.Course _course;
        internal FrameTest.Course Course { get => _course; set => _course = value; }        // (a file says what its trials were before it says anything of them; needed when all is in)

        internal FrameSums(FrameTest.Course course = null) { _course = course ?? FrameTest.Frame; }

        internal enum Verdict { Saves, None, Slower, Invalid }

        internal sealed class Row
        {
            public string Name, Why, Key, HeldBy;
            public double Idle, Reach = double.NaN;     // (a frame cap held the frame up with the part off, HeldBy: how long the card stood idle, which is counted as saved, and what the frame would have taken without)
            public int Mode, Good;
            public Verdict Says;
            public bool OnCard;         // judged by its own parts of the frame on the card (Saved, First, Second and Noise are then those), else by the whole frame
            public double Saved = double.NaN, First = double.NaN, Second = double.NaN, Noise = double.NaN, Ms = double.NaN, Waits = double.NaN;
            public double Card = double.NaN, CardNoise = double.NaN, Frame = double.NaN, FrameNoise = double.NaN, Draw = double.NaN, DrawNoise = double.NaN;
            public readonly double[] Parts = new double[FrameLedger.Names.Length];
        }

        private sealed class Frame
        {
            public int Phase = -1, Mode;
            public double Offset, First, Length, Ms = double.NaN, Draw = double.NaN, Present = double.NaN, Stall = double.NaN, Between = double.NaN;
            public readonly double[] Parts = new double[FrameLedger.Names.Length];
            public double X = double.NaN, Y, Z, Speed = double.NaN, Clock = double.NaN, Rain = double.NaN, Cover = double.NaN, Size = double.NaN;
            public List<KeyValuePair<string, double>> Passes;       // our own passes on the card, in a frame of the full picture
            public Frame() { for (int n = 0; n < Parts.Length; n++) Parts[n] = double.NaN; }
            public bool Settled => Phase >= 0 && Offset >= First && Offset < Length - FrameTest.LastMs && Ms > 0.0;
            public double Waits => Present + Stall;
        }

        private sealed class HoldSum
        {
            public readonly List<Frame> Frames = new List<Frame>();
            public double Ms = double.NaN, Draw = double.NaN;
            public readonly double[] Parts = new double[FrameLedger.Names.Length];
            public HoldSum() { for (int n = 0; n < Parts.Length; n++) Parts[n] = double.NaN; }

            // The card's time in some parts of the frame together (a bit each).
            public double On(int card)
            {
                double sum = 0.0;
                for (int part = 0; part < Parts.Length; part++)
                    if ((card & 1 << part) != 0) sum += Parts[part];
                return card != 0 ? sum : double.NaN;
            }
        }

        private struct Update { public long Frame; public double Every, Busy, Held; }

        private readonly Dictionary<long, Frame> _frames = new Dictionary<long, Frame>();
        private readonly List<Update> _updates = new List<Update>();
        private readonly List<long> _refusedIn = new List<long>();
        private readonly HashSet<int> _refused = new HashSet<int>();
        private double _cap = double.NaN, _vsync, _held;

        // ---- what came of it ----
        internal readonly List<Row> Rows = new List<Row>();
        internal double FullMs = double.NaN, Null = double.NaN, DrawNull = double.NaN, Paced = double.NaN, Draw = double.NaN, Waits = double.NaN, Between = double.NaN, WaitShare = double.NaN, GameBusy = double.NaN, GameEvery = double.NaN;
        internal readonly double[] Ledger = new double[FrameLedger.Names.Length];
        internal int Holds, FullFrames, Hitches, Pauses, MemoryReadings, AllFrames, LongKept;
        internal double AllMs;              // the full picture's frames with no hitch left out
        internal double Cap => _cap;
        internal double Vsync => _vsync;
        internal double PushedLeast, PushedMost, FillMost, CardSize;        // bytes pushed out of the card into the PC's memory during the test, and how full the card was
        internal bool WeatherRan;
        internal string Limit = "";
        internal readonly List<KeyValuePair<string, double>> Ours = new List<KeyValuePair<string, double>>();

        private Frame Of(long id)
        {
            if (!_frames.TryGetValue(id, out Frame frame))
                _frames[id] = frame = new Frame();
            return frame;
        }

        /// <summary>One row of the recording. (The writer's thread, in the order they were made: answers from the card come some frames after their frame's own rows.)</summary>
        internal void Take(long id, string kind, string name, double a, double b, double c, double d, double e, double f)
        {
            switch (kind)
            {
                case "frame_test":
                case "levels_test":         // (recordings from before 24 December 2026)
                {
                    Frame frame = Of(id);
                    frame.Phase = (int)a;
                    frame.Mode = (int)b;
                    frame.Offset = c;
                    frame.First = d;
                    frame.Length = e;
                    break;
                }
                case "frame": Of(id).Ms = a; break;
                case "limits":
                {
                    Frame frame = Of(id);
                    frame.Draw = a;
                    frame.Present = b;
                    frame.Stall = c;
                    frame.Between = d;
                    _cap = e;
                    _vsync = f;
                    break;
                }
                case "game":
                    // (Sorted out when all is in: the game thread can say this a moment before the drawing thread has said what the frame is.)
                    _updates.Add(new Update { Frame = id, Every = a, Busy = b, Held = d });
                    break;
                case "stage":
                case "window":
                {
                    int part = FrameLedger.Part(kind, name);
                    if (part < 0 || !(a >= 0.0)) break;
                    Frame frame = Of(id);
                    frame.Parts[part] = double.IsNaN(frame.Parts[part]) ? a : frame.Parts[part] + a;
                    break;
                }
                case "gpu":
                {
                    // (The card's answers come some frames after the frame's own rows: what the frame was is known by now.)
                    if (!(a >= 0.0) || !_frames.TryGetValue(id, out Frame frame) || frame.Phase < 0 || frame.Mode != 0) break;
                    (frame.Passes ?? (frame.Passes = new List<KeyValuePair<string, double>>())).Add(new KeyValuePair<string, double>(name, a));
                    break;
                }
                case "view":
                {
                    Frame frame = Of(id);
                    frame.Speed = c;
                    frame.Size = d * 100000.0 + e;
                    break;
                }
                case "direction":
                {
                    Frame frame = Of(id);
                    frame.X = a;
                    frame.Y = b;
                    frame.Z = c;
                    frame.Clock = f;
                    break;
                }
                case "weather":
                {
                    Frame frame = Of(id);
                    frame.Cover = a;
                    frame.Rain = c;
                    break;
                }
                case "card_memory":
                    if (!(a >= 0.0) || !(e > 0.0)) break;
                    if (MemoryReadings++ == 0 || a < PushedLeast) PushedLeast = a;
                    PushedMost = Math.Max(PushedMost, a);
                    FillMost = Math.Max(FillMost, d);
                    CardSize = e;
                    break;
                case "frame_refused":
                    _refusedIn.Add(id);
                    break;
            }
        }

        internal static double Middle(List<double> values)
        {
            if (values.Count == 0) return double.NaN;
            values.Sort();
            int half = values.Count / 2;
            return values.Count % 2 == 1 ? values[half] : (values[half - 1] + values[half]) / 2.0;
        }

        private static double Mean(List<Frame> frames, Func<Frame, double> of)
        {
            double sum = 0.0;
            int count = 0;
            foreach (Frame frame in frames)
            {
                double value = of(frame);
                if (double.IsNaN(value)) continue;
                sum += value;
                count++;
            }
            return count > 0 ? sum / count : double.NaN;
        }

        // The value nine or nineteen twentieths of the way up (nearest rank, as the report has it).
        internal static double Rank(List<double> values, double share)
        {
            if (values.Count == 0) return double.NaN;
            values.Sort();
            return values[Math.Max((int)Math.Ceiling(values.Count * share) - 1, 0)];
        }

        internal void Finish()
        {
            int trials = _course.Trials.Length - 1;
            var holds = new HoldSum[4 * trials + 1];
            for (int n = 0; n < holds.Length; n++)
                holds[n] = new HoldSum();
            foreach (KeyValuePair<long, Frame> pair in _frames)
                if (pair.Value.Settled && pair.Value.Phase < holds.Length)
                    holds[pair.Value.Phase].Frames.Add(pair.Value);

            var fullMeans = new List<double>();
            var full = new List<Frame>();
            foreach (HoldSum hold in holds)
            {
                if (hold.Frames.Count == 0) continue;
                Holds++;
                var ms = new List<double>();
                foreach (Frame frame in hold.Frames) ms.Add(frame.Ms);
                double most = Middle(ms) * HitchTimes;
                foreach (Frame frame in hold.Frames) { AllMs += frame.Mode == 0 ? frame.Ms : 0.0; AllFrames += frame.Mode == 0 ? 1 : 0; }
                int over = hold.Frames.FindAll(frame => frame.Ms > most).Count;
                if (over <= Math.Max(2, hold.Frames.Count / 20)) Hitches += hold.Frames.RemoveAll(frame => frame.Ms > most);
                else LongKept += over;
                if (hold.Frames.Count >= Fewest)
                {
                    hold.Ms = Mean(hold.Frames, frame => frame.Ms);
                    hold.Draw = Mean(hold.Frames, frame => frame.Draw);
                    for (int part = 0; part < hold.Parts.Length; part++)
                    {
                        int which = part;
                        hold.Parts[part] = Mean(hold.Frames, frame => frame.Parts[which]);
                    }
                }
                if (hold.Frames[0].Mode != 0) continue;
                if (!double.IsNaN(hold.Ms)) fullMeans.Add(hold.Ms);
                full.AddRange(hold.Frames);
            }

            FullFrames = full.Count;
            AllMs = AllFrames > 0 ? AllMs / AllFrames : double.NaN;
            double sum = 0.0;
            foreach (double ms in fullMeans) sum += ms;
            FullMs = fullMeans.Count > 0 ? sum / fullMeans.Count : double.NaN;
            Null = NullOf(holds, hold => hold.Ms);
            DrawNull = NullOf(holds, hold => hold.Draw);

            for (int part = 0; part < Ledger.Length; part++)
            {
                int which = part;
                Ledger[part] = Mean(full, frame => frame.Parts[which]);
            }
            Draw = Mean(full, frame => frame.Draw);
            Waits = Mean(full, frame => frame.Waits);
            Between = Mean(full, frame => frame.Between);
            Paced = Mean(full, frame => double.IsNaN(frame.Draw + frame.Waits + frame.Between) ? double.NaN : frame.Ms);
            WaitShare = Mean(full, frame => double.IsNaN(frame.Waits) ? double.NaN : frame.Waits > 0.5 ? 1.0 : 0.0);
            var gameBusy = new List<double>();
            var gameEvery = new List<double>();
            foreach (Update update in _updates)
            {
                if (!_frames.TryGetValue(update.Frame, out Frame at) || at.Mode != 0 || at.Phase < 0) continue;
                if (update.Every >= PauseMs || update.Busy >= PauseMs)
                {
                    Pauses++;
                    continue;
                }
                if (update.Every > 0.0) gameEvery.Add(update.Every);
                if (update.Busy >= 0.0) gameBusy.Add(update.Busy);
                _held = Math.Max(_held, update.Held);
            }
            GameBusy = Mean(gameBusy);
            GameEvery = Mean(gameEvery);
            Limit = Limits(FullMs, Draw, Waits, Between, GameEvery, _cap, _vsync, _held > 0.5);
            foreach (long id in _refusedIn)
                if (_frames.TryGetValue(id, out Frame not) && not.Mode > 0) _refused.Add(not.Mode);

            // Our own passes: each one's time in the frames that were counted, over the frames the card answered for.
            var ours = new Dictionary<string, double>();
            var order = new List<string>();
            int carded = 0;
            foreach (Frame frame in full)
            {
                if (frame.Clock > 0.0) WeatherRan = true;
                if (frame.Passes == null) continue;
                carded++;
                foreach (KeyValuePair<string, double> pass in frame.Passes)
                {
                    if (!ours.TryGetValue(pass.Key, out double sofar)) order.Add(pass.Key);
                    ours[pass.Key] = sofar + pass.Value;
                }
            }
            foreach (string name in order)
                Ours.Add(new KeyValuePair<string, double>(name, ours[name] / carded));
            Ours.Sort((x, y) => y.Value != x.Value ? y.Value.CompareTo(x.Value) : string.CompareOrdinal(x.Key, y.Key));

            for (int mode = 1; mode <= trials; mode++)
                Rows.Add(Judge(mode, holds, trials));

            // Is it really the card? Where it is, a part that takes less of it makes the frame shorter. Where the frame is held to a cap that the game
            // does not know of, the card only stands idle for longer, which is in the last part of the frame or the first.
            double saved = 0.0, idle = 0.0;
            foreach (Row row in Rows)
                if (row.OnCard && (_course.Trials[row.Mode].Card & (FrameTest.Setup | FrameTest.End)) == 0 && row.Card > Math.Max(row.CardNoise, LeastTold))
                {
                    saved += row.Card;
                    idle += Idle(row.Parts);
                }
            if (Limit.StartsWith("the card", StringComparison.Ordinal) && saved > 0.0 && idle > 0.5 * saved)
                Limit = CapOf(FullMs, Waits, Between, _cap, _vsync);
            else if (Limit.StartsWith("the card", StringComparison.Ordinal))
                foreach (Row row in Rows)
                    if (_course.Trials[row.Mode].Whole) Uncap(row, holds, trials);
        }

        internal const double LeastTold = 0.3;

        // How much longer the card stood idle with a part off, from what the parts of the frame saved: nothing that is left out can make the first or the last longer.
        private static double Idle(double[] parts)
        {
            double first = parts[0], last = parts[parts.Length - 1];
            return (first < 0.0 ? -first : 0.0) + (last < 0.0 ? -last : 0.0);
        }

        // What holds a frame to an even pace while the drawing thread waits and the card has nothing to do.
        private static string CapOf(double ms, double waits, double between, double cap, double vsync)
        {
            return vsync > 0.0 ? "the screen's refresh (VSync is on)"
                : cap > 0.0 && between >= waits && ms < 1000.0 / cap * 1.05 ? "the game's frame cap of " + cap.ToString("0", CultureInfo.InvariantCulture)
                : "a frame cap outside the game (the graphics driver's), at about " + Fps(ms) + " FPS";
        }

        // A trial judged by the whole frame whose frame came up against a cap: the time the card stood idle is time saved.
        private void Uncap(Row row, HoldSum[] holds, int trials)
        {
            if (row.Says == Verdict.Invalid || row.OnCard) return;
            int first = 2 * row.Mode - 1, second = 4 * trials - first;
            double[] trial = { row.First, row.Second };
            double idle = 0.0, between = 0.0;
            int counted = 0, capped = 0;
            for (int go = 0; go < 2; go++)
            {
                if (double.IsNaN(trial[go])) continue;
                HoldSum before = holds[(go == 0 ? first : second) - 1], off = holds[go == 0 ? first : second], after = holds[(go == 0 ? first : second) + 1];
                var less = new double[off.Parts.Length];
                for (int part = 0; part < less.Length; part++) less[part] = (before.Parts[part] + after.Parts[part]) / 2.0 - off.Parts[part];
                double stood = Idle(less), least = Math.Max(0.5, 0.05 * off.Ms), waited = Mean(off.Frames, f => f.Waits), other = Mean(off.Frames, f => f.Between);
                counted++;
                between += double.IsNaN(other) ? 0.0 : other;
                // (The drawing thread had no wait: it is what held the frame up by then, and the frame's own time is the answer.)
                if (!(stood >= least) || !(waited + other >= least)) continue;
                trial[go] += stood;
                idle += stood;
                capped++;
            }
            if (capped == 0) return;
            Both(trial, Null, out row.Saved, out row.Noise);
            row.First = trial[0];
            row.Second = trial[1];
            row.Idle = idle / counted;
            row.Reach = row.Ms - row.Idle;
            row.HeldBy = CapOf(row.Ms, row.Waits, between / counted, _cap, _vsync);
            row.Says = Math.Abs(row.Saved) <= row.Noise ? Verdict.None : row.Saved > 0.0 ? Verdict.Saves : Verdict.Slower;
        }

        private static double Mean(List<double> values)
        {
            double sum = 0.0;
            foreach (double value in values) sum += value;
            return values.Count > 0 ? sum / values.Count : double.NaN;
        }

        // The noise of a sum: what it comes to with a full hold in the middle and the next full holds but one on either side, the largest but a twentieth.
        private static double NullOf(HoldSum[] holds, Func<HoldSum, double> of)
        {
            var nulls = new List<double>();
            for (int n = 2; n + 2 < holds.Length; n += 2)
            {
                double off = of(holds[n]) - (of(holds[n - 2]) + of(holds[n + 2])) / 2.0;
                if (!double.IsNaN(off)) nulls.Add(Math.Abs(off));
            }
            return nulls.Count >= 4 ? Rank(nulls, 0.95) : double.NaN;
        }

        // Two trials of the same thing (or one, the other not a number) as one figure and how far it can be trusted.
        private static void Both(double[] trial, double noise, out double saved, out double within)
        {
            bool first = !double.IsNaN(trial[0]), second = !double.IsNaN(trial[1]);
            saved = within = double.NaN;
            if (double.IsNaN(noise) || (!first && !second)) return;
            saved = first && second ? (trial[0] + trial[1]) / 2.0 : first ? trial[0] : trial[1];
            within = first && second ? Math.Max(noise / Math.Sqrt(2.0), Math.Abs(trial[0] - trial[1]) / 2.0) : noise;
        }

        private Row Judge(int mode, HoldSum[] holds, int trials)
        {
            FrameTest.Trial trial = _course.Trials[mode];
            var row = new Row { Mode = mode, Name = trial.Name, Key = trial.Key };
            for (int n = 0; n < row.Parts.Length; n++) row.Parts[n] = double.NaN;
            int first = 2 * mode - 1, second = 4 * trials - first;
            double ms = 0.0, waits = 0.0;
            var parts = new double[row.Parts.Length];
            var partsOf = new int[row.Parts.Length];
            double[] frame = { double.NaN, double.NaN }, card = { double.NaN, double.NaN }, draw = { double.NaN, double.NaN };
            for (int go = 0; go < 2; go++)
            {
                int at = go == 0 ? first : second;
                HoldSum before = holds[at - 1], off = holds[at], after = holds[at + 1];
                string why = Wrong(before, off, after);
                if (why != null)
                {
                    row.Why = row.Why ?? why;
                    continue;
                }

                frame[go] = (before.Ms + after.Ms) / 2.0 - off.Ms;
                card[go] = (before.On(trial.Card) + after.On(trial.Card)) / 2.0 - off.On(trial.Card);
                draw[go] = (before.Draw + after.Draw) / 2.0 - off.Draw;
                row.Good++;
                ms += off.Ms;
                waits += Mean(off.Frames, f => f.Waits);
                for (int part = 0; part < parts.Length; part++)
                {
                    double less = (before.Parts[part] + after.Parts[part]) / 2.0 - off.Parts[part];
                    if (double.IsNaN(less)) continue;
                    parts[part] += less;
                    partsOf[part]++;
                }
            }

            for (int part = 0; part < parts.Length; part++)
                if (partsOf[part] > 0) row.Parts[part] = parts[part] / partsOf[part];
            if (_refused.Contains(mode))
            {
                row.Why = "it could not be switched off here";
                row.Good = 0;
            }
            if (row.Good > 0)
            {
                Both(frame, Null, out row.Frame, out row.FrameNoise);
                Both(card, NullOf(holds, hold => hold.On(trial.Card)), out row.Card, out row.CardNoise);
                Both(draw, DrawNull, out row.Draw, out row.DrawNoise);
                // By the card's time in its own parts, if the card answered for them in every trial that counts; else by the whole frame.
                row.OnCard = !trial.Whole && !double.IsNaN(row.Card) && double.IsNaN(card[0]) == double.IsNaN(frame[0]) && double.IsNaN(card[1]) == double.IsNaN(frame[1]);
                row.Saved = row.OnCard ? row.Card : row.Frame;
                row.Noise = row.OnCard ? row.CardNoise : row.FrameNoise;
            }
            if (row.Good == 0 || double.IsNaN(row.Noise))
            {
                row.Says = Verdict.Invalid;
                row.Why = row.Why ?? "too few holds to know the noise";
                row.OnCard = false;
                row.Saved = row.Noise = row.Card = row.CardNoise = row.Frame = row.FrameNoise = row.Draw = row.DrawNoise = double.NaN;
                return row;
            }

            row.First = (row.OnCard ? card : frame)[0];
            row.Second = (row.OnCard ? card : frame)[1];
            row.Ms = ms / row.Good;
            row.Waits = waits / row.Good;
            row.Says = Math.Abs(row.Saved) <= row.Noise ? Verdict.None : row.Saved > 0.0 ? Verdict.Saves : Verdict.Slower;
            return row;
        }

        // Why a trial and the full holds round it cannot be set against each other, or null. (Only those three: what happened elsewhere in the test does not matter to it.)
        private static string Wrong(HoldSum before, HoldSum off, HoldSum after)
        {
            if (double.IsNaN(before.Ms) || double.IsNaN(off.Ms) || double.IsNaN(after.Ms))
                return "too few frames";
            Frame one = null;
            double speed = 0.0;
            int speeds = 0;
            double rainLow = double.MaxValue, rainHigh = double.MinValue, coverLow = double.MaxValue, coverHigh = double.MinValue;
            foreach (HoldSum hold in new[] { before, off, after })
                foreach (Frame frame in hold.Frames)
                {
                    if (!double.IsNaN(frame.X))
                    {
                        if (one == null) one = frame;
                        double x = frame.X - one.X, y = frame.Y - one.Y, z = frame.Z - one.Z;
                        if (Math.Sqrt(x * x + y * y + z * z) > 0.0175) return "the view turned";
                        if (!double.IsNaN(frame.Size) && !double.IsNaN(one.Size) && frame.Size != one.Size) return "the picture's size changed";
                    }
                    if (frame.Speed >= 0.0) { speed += frame.Speed; speeds++; }
                    if (!double.IsNaN(frame.Rain)) { rainLow = Math.Min(rainLow, frame.Rain); rainHigh = Math.Max(rainHigh, frame.Rain); }
                    if (!double.IsNaN(frame.Cover)) { coverLow = Math.Min(coverLow, frame.Cover); coverHigh = Math.Max(coverHigh, frame.Cover); }
                }
            if (one == null) return "the view is not known";
            if (speeds > 0 && speed / speeds > 0.5) return "the camera moved";      // (the mean: a head that sways is not a walk)
            return rainHigh - rainLow > 0.05 || coverHigh - coverLow > 0.05 ? "the weather changed" : null;
        }

        /// <summary>
        /// What holds a frame up, in words. `waits`: how long the drawing thread stood waiting for the card; `between`: how long it stood
        /// between two frames for anything else; `every`: how far apart the game thread's updates are.
        /// </summary>
        internal static string Limits(double ms, double draw, double waits, double between, double every, double cap, double vsync, bool held)
        {
            if (double.IsNaN(ms) || double.IsNaN(draw) || double.IsNaN(waits))
                return "not known: the waits were not measured";
            double least = Math.Max(0.5, 0.05 * ms);
            if (waits >= least && waits >= between)
                return vsync > 0.0 ? "the card, or the screen's refresh (VSync is on)" : "the card";
            if (between >= least)
                return cap > 0.0 && ms < 1000.0 / cap * 1.05 ? "the game's frame cap of " + cap.ToString("0", CultureInfo.InvariantCulture)
                    : held && Math.Abs(ms - every) < 0.1 * ms ? "the game thread: frames wait for its updates" : "a wait between frames that is neither the card nor drawing";
            return "the drawing thread";
        }

        /// <summary>A recording on the disc, for the checks. The course it followed, if it does not say so itself.</summary>
        internal static FrameSums FromFile(string path, FrameTest.Course course = null)
        {
            var sums = new FrameSums(course);
            bool head = true;
            foreach (string line in File.ReadLines(path))
            {
                if (head) { head = false; continue; }
                string[] at = line.Split('\t');
                if (at.Length != 11 || !long.TryParse(at[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) continue;
                sums.Take(id, at[3], at[4], Value(at[5]), Value(at[6]), Value(at[7]), Value(at[8]), Value(at[9]), Value(at[10]));
            }
            sums.Finish();
            return sums;
        }

        private static string Fps(double ms) => ms > 0.0 ? (1000.0 / ms).ToString("0", CultureInfo.InvariantCulture) : "-";
        private static double Value(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : double.NaN;
    }
}
