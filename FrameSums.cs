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
    /// The sums of a `/ws perf frame` recording: how long frames took in each hold, what each trial saved, and how far that
    /// can be trusted. Fed the recording's own rows as they are written, off the drawing thread, and worked out when it ends.
    /// tools/perf-report.js does the same sums from the file; tools/frame-test-check.ps1 holds the two against each other.
    ///
    /// A hold counts by the mean time of its settled frames, leaving out any that took over 1.75 times its middle one (a
    /// hitch). (The mean and not the middle one: the cloud maps and the sky's light do their work in some frames and not in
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
    /// The sums of `/ws perf levels` are the same, over the trials of its own course (PerfPage.Course).
    /// </summary>
    internal sealed class FrameSums
    {
        internal const int Fewest = 8, MostSaid = 5;
        private const double HitchTimes = 1.75;
        private const double PauseMs = 250.0;       // an update of the game that long, or that long after the one before it, is a pause or a stall and no part of the game's pace

        private readonly FrameTest.Course _course;
        internal bool Levels => _course.Levels;
        internal string Stands;             // how the PERFORMANCE page stood as the test began; null: every row at full quality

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
        internal int Holds, FullFrames, Hitches, Pauses, MemoryReadings;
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
                case "levels_test":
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
                Hitches += hold.Frames.RemoveAll(frame => frame.Ms > most);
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
                Limit = Cap(FullMs, Waits, Between, _cap, _vsync);
            else if (Limit.StartsWith("the card", StringComparison.Ordinal))
                foreach (Row row in Rows)
                    if (_course.Trials[row.Mode].Whole) Uncap(row, holds, trials);
        }

        private const double LeastTold = 0.3;

        // How much longer the card stood idle with a part off, from what the parts of the frame saved: nothing that is left out can make the first or the last longer.
        private static double Idle(double[] parts)
        {
            double first = parts[0], last = parts[parts.Length - 1];
            return (first < 0.0 ? -first : 0.0) + (last < 0.0 ? -last : 0.0);
        }

        // What holds a frame to an even pace while the drawing thread waits and the card has nothing to do.
        private static string Cap(double ms, double waits, double between, double cap, double vsync)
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
            row.HeldBy = Cap(row.Ms, row.Waits, between / counted, _cap, _vsync);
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

        // ---- in words -----------------------------------------------------------------------------------------------------

        private static string N(double value, string format = "0.00") => double.IsNaN(value) ? "-" : value.ToString(format, CultureInfo.InvariantCulture);
        private static string Fps(double ms) => ms > 0.0 ? (1000.0 / ms).ToString("0", CultureInfo.InvariantCulture) : "-";
        private static string Signed(double value) => double.IsNaN(value) ? "-" : value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);

        private string LimitLine()
        {
            string line = "Held up by " + Limit + ".";
            if (double.IsNaN(Draw)) return line;
            line += " The drawing thread draws for " + N(Draw, "0.0") + " ms a frame and waits " + (Limit.StartsWith("a frame cap", StringComparison.Ordinal) ? "" : "for the card ") + "for " + N(Waits, "0.0") + ".";
            if (Limit.StartsWith("the card", StringComparison.Ordinal) && Draw > 0.0)
                line += " With a card that took no time it could reach about " + Fps(Draw + Math.Max(Between, 0.0)) + " FPS.";
            if (!double.IsNaN(GameBusy))
                line += " The game thread takes " + N(GameBusy, "0.0") + " ms of each " + N(GameEvery, "0.0") + (Pauses > 0 ? ", with " + Pauses + (Pauses == 1 ? " pause" : " pauses") + " left out." : ".");
            return line;
        }

        private string MemoryLine()
        {
            if (MemoryReadings == 0) return "The card's memory: not read.";
            string card = " The card held up to " + GpuMemory.Size((long)FillMost) + " of " + GpuMemory.Size((long)CardSize) + ", everybody's data together; Windows begins to push things out at about " + GpuMemory.Size(CardGauge.UsableOf((long)CardSize)) + ".";
            return PushedMost > GpuMemory.PushedOut.Much
                ? "THE CARD'S MEMORY: " + GpuMemory.Size((long)PushedLeast) + " to " + GpuMemory.Size((long)PushedMost) + " of the game's data was pushed out into the PC's memory during the test. Whatever is drawn with it is much slower: do not compare this table with others." + card
                : "The card's memory: nothing to speak of was pushed out of it (at most " + N(PushedMost / 1048576.0, "0") + " MB)." + card;
        }

        /// <summary>For the chat, a line to a message.</summary>
        internal string[] Chat(string file, string ended)
        {
            var said = new List<string>();
            if (double.IsNaN(FullMs))
            {
                said.Add(Title + ": too few frames to say anything (" + ended + ").");
                return said.ToArray();
            }

            bool whole = ended == "frame complete" || ended == "levels complete";
            said.Add(Title + (whole ? "" : " (stopped early: " + ended + ")") + ": " + N(FullMs, "0.0") + " ms a frame, " + Fps(FullMs) + " FPS" + (Levels ? " as set now." : "."));
            if (Stands != null)
                said.Add("Not at full quality on the PERFORMANCE page: " + Stands + ".");
            if (PushedMost > GpuMemory.PushedOut.Much)
                said.Add("Up to " + GpuMemory.Size((long)PushedMost) + " of the game's data was pushed out of the card into the PC's memory meanwhile. The picture is slower than it should be, and these figures are not worth much. /ws memory test says what it is.");
            said.Add(LimitLine());
            // Held up by anything but the card (a frame cap, the drawing or the game thread) or with VSync on, time saved on the card does not shorten the frame.
            bool shows = Limit == "the card", known = !Limit.StartsWith("not known", StringComparison.Ordinal);
            int most = Levels ? MostRows : MostSaid;
            string together = Levels ? "All rows at their lowest save " : "Everything of ours off saves ";
            var saves = Rows.FindAll(row => row.Says == Verdict.Saves && row.Name != PerfPage.NothingChanged);
            saves.Sort((x, y) => y.Saved.CompareTo(x.Saved));
            Row all = Rows[Rows.Count - 1];
            // (Where the frame cannot show it, what little it did fall by is not the answer.)
            bool allOnCard = !shows && known && all.Says != Verdict.Invalid && all.Card > all.CardNoise && all.Card > 1.5 * all.Frame;
            if (saves.Remove(all) && !allOnCard)
                said.Add(together + N(all.Saved) + " +/- " + N(all.Noise) + " ms a frame (" + (all.HeldBy == null ? Fps(all.Ms) + " FPS" : "to " + N(all.Reach, "0.0") + " ms") + ")." + Capped(all));
            else if (allOnCard)
                said.Add(together + N(all.Card) + " +/- " + N(all.CardNoise) + " ms on the card. The frame does not show it here.");
            if (saves.Count > 0)
                said.Add(shows || !known ? Each + ", by the card's time where it works:" : Each + ", by the card's time where it works. The frame cannot show these while the card is not what holds it up:");
            for (int n = 0; n < saves.Count && n < most; n++)
                said.Add("  " + N(saves[n].Saved) + " +/- " + N(saves[n].Noise) + " ms  " + saves[n].Name + (saves[n].OnCard ? "" : " (by the whole frame)") + (saves[n].Good < 2 ? " (one trial only)" : ""));
            if (saves.Count > most)
                said.Add("  and " + (saves.Count - most) + " smaller, in the file.");
            // (A part judged by the whole frame that shows nothing, where the frame could not have shown it, is not said to cost nothing.)
            Predicate<Row> blind = row => !shows && known && !row.OnCard && row.Says == Verdict.None;
            List(said, "No clear difference: ", row => row.Says == Verdict.None && !blind(row) && !(allOnCard && row == all) && row.Name != PerfPage.NothingChanged, null);
            List(said, "Cannot be told while the card is not what holds the frame up: ", row => blind(row) && !(allOnCard && row == all), null);
            List(said, Levels ? "Slower at the lowest: " : "Slower with it off: ", row => row.Says == Verdict.Slower && !(allOnCard && row == all) && row.Name != PerfPage.NothingChanged, row => N(-row.Saved) + " +/- " + N(row.Noise) + " ms");
            List(said, "Not counted: ", row => row.Says == Verdict.Invalid, row => row.Why);
            // Less work for the drawing thread, which the frame's time cannot show while the thread only waits for the card the longer.
            var lighter = Rows.FindAll(row => row.Says != Verdict.Invalid && row.Draw > row.DrawNoise);
            lighter.Sort((x, y) => y.Draw.CompareTo(x.Draw));
            if (lighter.Count > 3) lighter.RemoveRange(3, lighter.Count - 3);
            if (lighter.Count > 0)
                said.Add((Limit.StartsWith("the card", StringComparison.Ordinal) ? "Less work for the drawing thread, hidden while the card holds the frame up: " : "Less work for the drawing thread: ")
                    + string.Join(", ", lighter.ConvertAll(row => row.Name + " " + N(row.Draw) + " +/- " + N(row.DrawNoise) + " ms")) + ".");
            if (WeatherRan) said.Add("The weather clock was running. Stop it (speed 0) for a steadier result.");
            if (Levels) said.Add("The figures now stand beside the rows of the PERFORMANCE page.");
            if (file != null) said.Add("The savings overlap, so do not add them up. Full table in perf\\" + file + ".");
            return said.ToArray();
        }

        private const int MostRows = 12;        // (every row of the page)
        private string Title => Levels ? "Performance levels" : "Frame test";
        private string Each => Levels ? "Each row at its lowest" : "Each part";

        // What a cap did to a trial, for the line that gives its saving; nothing if none did.
        private static string Capped(Row row) => row.HeldBy == null ? "" : " The frame only came down to " + N(row.Ms, "0.0") + " ms: " + row.HeldBy + " held it there, with the card idle for "
            + N(row.Idle, "0.0") + " ms, which is counted as saved. Without the cap the card could draw about " + Fps(row.Reach) + " FPS.";

        private void List(List<string> said, string title, Predicate<Row> which, Func<Row, string> more)
        {
            var names = new List<string>();
            foreach (Row row in Rows)
                if (which(row))
                    names.Add(row.Name + (more != null ? " (" + more(row) + ")" : ""));
            if (names.Count > 0) said.Add(title + string.Join(", ", names) + ".");
        }

        /// <summary>The whole table, for the file beside the recording.</summary>
        internal string Table(string flight, string ended)
        {
            var text = new StringBuilder();
            text.Append(Title).Append(" of ").Append(flight).Append(" (").Append(ended).AppendLine(")");
            text.AppendLine().Append("Full picture: ").Append(N(FullMs)).Append(" ms a frame, ").Append(Fps(FullMs)).Append(" FPS, from ").Append(FullFrames).Append(" settled frames. ")
                .Append(Holds).Append(" of ").Append(_course.Holds.Length).Append(" holds seen, ").Append(Hitches).AppendLine(" hitches left out.");
            text.Append("The PERFORMANCE page as set: ").Append(Stands ?? "every row at full quality").AppendLine(".");
            if (LightFew.Said != null) text.AppendLine(LightFew.Said);
            text.AppendLine(MemoryLine());
            text.AppendLine(LimitLine());
            if (!double.IsNaN(WaitShare))
                text.Append("The drawing thread waited for the card for over half a millisecond in ").Append(N(100.0 * WaitShare, "0")).Append("% of frames. Other waits between frames: ").Append(N(Between)).AppendLine(" ms.");
            if (!double.IsNaN(Paced))
            {
                // The game's own two times and our two clock reads round Present are to make up the frame between them.
                double made = Draw + Waits + Between;
                text.Append("Check of that: drawing ").Append(N(Draw)).Append(" + waiting for the card ").Append(N(Waits)).Append(" + other waits ").Append(N(Between)).Append(" = ").Append(N(made))
                    .Append(" ms, and the frames themselves took ").Append(N(Paced)).Append(Math.Abs(made - Paced) <= 0.3 ? "." : ". THESE DO NOT AGREE: do not trust what is said above of what holds the frame up.");
                Row last = Rows.Count > 0 ? Rows[Rows.Count - 1] : null;
                if (last != null && !double.IsNaN(last.Waits))
                    text.Append(Levels ? " With all rows at their lowest" : " With everything of ours off").Append(" the drawing thread still waited ").Append(N(last.Waits)).Append(" ms for the card.");
                text.AppendLine();
            }
            if (WeatherRan) text.AppendLine("The weather clock was running during the test.");

            text.AppendLine().AppendLine("WHERE THE FRAME GOES on the card, first to last (mean ms, full picture)");
            double sum = 0.0;
            for (int part = 0; part < Ledger.Length; part++)
            {
                if (!double.IsNaN(Ledger[part])) sum += Ledger[part];
                text.Append(N(Ledger[part]).PadLeft(8)).Append(double.IsNaN(Ledger[part]) ? "       " : (100.0 * Ledger[part] / FullMs).ToString("0", CultureInfo.InvariantCulture).PadLeft(5) + "% ").Append(' ').AppendLine(FrameLedger.Names[part]);
            }
            text.Append(N(sum).PadLeft(8)).Append("        together. Not measured: ").Append(N(FullMs - sum)).AppendLine(" ms.");
            text.AppendLine("Time the card stands idle, waiting for work, is in the first or the last of these.");

            text.AppendLine().AppendLine(Levels ? "WHAT EACH ROW SAVES AT ITS LOWEST (ms, against what was set, in two trials)" : "WHAT EACH PART OF OURS COSTS (ms saved with it off, in two trials)");
            text.AppendLine("   Saved     +/-   Trial 1   Trial 2  By     Frame     +/-  Frame ms     Waits   Drawing     +/-  " + (Levels ? "Held at" : "Left out"));
            var rows = new List<Row>(Rows);
            rows.Sort((x, y) => (double.IsNaN(y.Saved) ? double.MinValue : y.Saved).CompareTo(double.IsNaN(x.Saved) ? double.MinValue : x.Saved));
            foreach (Row row in rows)
            {
                text.Append(Signed(row.Saved).PadLeft(8)).Append(N(row.Noise).PadLeft(8)).Append(Signed(row.First).PadLeft(10)).Append(Signed(row.Second).PadLeft(10))
                    .Append(row.Says == Verdict.Invalid ? "  -    " : row.OnCard ? "  card " : row.HeldBy != null ? "  uncap" : "  frame").Append(Signed(row.Frame).PadLeft(8)).Append(N(row.FrameNoise).PadLeft(8))
                    .Append(N(row.Ms).PadLeft(10)).Append(N(row.Waits).PadLeft(10)).Append(Signed(row.Draw).PadLeft(10)).Append(N(row.DrawNoise).PadLeft(8)).Append("  ").Append(row.Name);
                if (row.Says == Verdict.None) text.Append(": no clear difference");
                else if (row.Says == Verdict.Invalid) text.Append(": not counted, ").Append(row.Why);
                else if (row.Says == Verdict.Slower) text.Append(Levels ? ": slower at its lowest" : ": slower with it off");
                if (row.Says != Verdict.Invalid && row.Good < 2) text.Append(" (one trial only, ").Append(row.Why).Append(")");
                text.AppendLine();
                string from = From(row);
                if (from.Length > 0) text.Append(' ', 101).AppendLine(from);
                if (row.HeldBy != null) text.Append(' ', 100).AppendLine(Capped(row));
            }
            string off = Levels ? "with the row at its lowest" : "with the part off";
            text.AppendLine("Saved, by card: the card's time in the parts of the frame the part's work is done in, which is steady from hold to hold. By frame: the whole frame's time. By uncap: that, and the time the card stood idle because a frame cap held the frame up.");
            text.AppendLine("Frame: what the whole frame's time fell by, as a cross-check. It sways far more from hold to hold, so a small part does not show in it.");
            text.AppendLine("Drawing: how much less the drawing thread worked " + off + ". While the card holds the frame up this cannot show in the frame's time: the thread only waits the longer.");
            text.AppendLine("Waits: how long the drawing thread still waited for the card " + off + ". Near nought, something else holds the frame up by then and the card gained more than is shown.");
            text.Append("Noise: the same sum with nothing left out comes to at most ").Append(N(Null)).Append(" ms for the whole frame and ").Append(N(DrawNull))
                .AppendLine(" for the drawing thread, nineteen times in twenty; each part's +/- is from the same sum over its own parts of the frame. A saving within its +/- is no clear difference.");
            if (Limit != "the card" && !Limit.StartsWith("not known", StringComparison.Ordinal))
                text.AppendLine("The frame is not held up by the card alone here, so time saved on the card does not shorten it: read the savings as time on the card, not as frame rate.");
            text.AppendLine("The parts overlap, so they do not add up.");

            text.AppendLine().AppendLine(Levels ? "WHAT WAS HELD" : "WHAT WAS LEFT OUT");
            for (int mode = 1; mode < _course.Trials.Length; mode++)
                text.Append("  ").Append(_course.Trials[mode].Name).Append(": ").AppendLine(_course.Trials[mode].Says);
            if (!Levels) text.AppendLine(FrameTest.StillRuns);

            if (Ours.Count > 0)
            {
                text.AppendLine().AppendLine("OUR OWN PASSES ON THE CARD (mean ms a frame, full picture; inside the parts above)");
                foreach (KeyValuePair<string, double> one in Ours)
                    text.Append(one.Value.ToString("0.000", CultureInfo.InvariantCulture).PadLeft(9)).Append("  ").AppendLine(one.Key);
            }
            return text.ToString();
        }

        // Which parts of the frame a saving came out of, the largest three.
        private static string From(Row row)
        {
            var parts = new List<int>();
            for (int n = 0; n < row.Parts.Length; n++)
                if (Math.Abs(row.Parts[n]) >= 0.05) parts.Add(n);
            parts.Sort((x, y) => Math.Abs(row.Parts[y]).CompareTo(Math.Abs(row.Parts[x])));
            var said = new List<string>();
            for (int n = 0; n < parts.Count && n < 3; n++)
                said.Add(FrameLedger.Names[parts[n]] + " " + Signed(row.Parts[parts[n]]));
            return said.Count > 0 ? "from: " + string.Join(", ", said) : "";
        }

        /// <summary>For the checks, and for a flight that is on the disc already.</summary>
        internal static FrameSums FromFile(string path) => FromCourse(path, null);

        internal static FrameSums FromCourse(string path, FrameTest.Course course)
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

        private static double Value(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : double.NaN;
    }
}
