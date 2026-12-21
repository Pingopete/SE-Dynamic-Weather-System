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
    /// </summary>
    internal sealed class FrameSums
    {
        internal const int Fewest = 8, MostSaid = 5;
        private const double HitchTimes = 1.75;

        internal enum Verdict { Saves, None, Slower, Invalid }

        internal sealed class Row
        {
            public string Name, Why;
            public int Mode, Good;
            public Verdict Says;
            public double Saved = double.NaN, First = double.NaN, Second = double.NaN, Noise = double.NaN, Ms = double.NaN, Waits = double.NaN;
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
            public double Ms = double.NaN;
        }

        private struct Update { public long Frame; public double Every, Busy, Held; }

        private readonly Dictionary<long, Frame> _frames = new Dictionary<long, Frame>();
        private readonly List<Update> _updates = new List<Update>();
        private readonly List<long> _refusedIn = new List<long>();
        private readonly HashSet<int> _refused = new HashSet<int>();
        private double _cap = double.NaN, _vsync, _held;

        // ---- what came of it ----
        internal readonly List<Row> Rows = new List<Row>();
        internal double FullMs = double.NaN, Null = double.NaN, Draw = double.NaN, Waits = double.NaN, Between = double.NaN, WaitShare = double.NaN, GameBusy = double.NaN, GameEvery = double.NaN;
        internal readonly double[] Ledger = new double[FrameLedger.Names.Length];
        internal int Holds, FullFrames, Hitches;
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
            int trials = FrameTest.Trials.Length - 1;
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
                    hold.Ms = Mean(hold.Frames, frame => frame.Ms);
                if (hold.Frames[0].Mode != 0) continue;
                if (!double.IsNaN(hold.Ms)) fullMeans.Add(hold.Ms);
                full.AddRange(hold.Frames);
            }

            FullFrames = full.Count;
            double sum = 0.0;
            foreach (double ms in fullMeans) sum += ms;
            FullMs = fullMeans.Count > 0 ? sum / fullMeans.Count : double.NaN;
            var nulls = new List<double>();
            for (int n = 2; n + 2 < holds.Length; n += 2)
            {
                double off = holds[n].Ms - (holds[n - 2].Ms + holds[n + 2].Ms) / 2.0;
                if (!double.IsNaN(off)) nulls.Add(Math.Abs(off));
            }
            Null = nulls.Count >= 4 ? Rank(nulls, 0.95) : double.NaN;

            for (int part = 0; part < Ledger.Length; part++)
            {
                int which = part;
                Ledger[part] = Mean(full, frame => frame.Parts[which]);
            }
            Draw = Mean(full, frame => frame.Draw);
            Waits = Mean(full, frame => frame.Waits);
            Between = Mean(full, frame => frame.Between);
            WaitShare = Mean(full, frame => double.IsNaN(frame.Waits) ? double.NaN : frame.Waits > 0.5 ? 1.0 : 0.0);
            var gameBusy = new List<double>();
            var gameEvery = new List<double>();
            foreach (Update update in _updates)
            {
                if (!_frames.TryGetValue(update.Frame, out Frame at) || at.Mode != 0 || at.Phase < 0) continue;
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
        }

        private static double Mean(List<double> values)
        {
            double sum = 0.0;
            foreach (double value in values) sum += value;
            return values.Count > 0 ? sum / values.Count : double.NaN;
        }

        private Row Judge(int mode, HoldSum[] holds, int trials)
        {
            var row = new Row { Mode = mode, Name = FrameTest.Trials[mode].Name };
            for (int n = 0; n < row.Parts.Length; n++) row.Parts[n] = double.NaN;
            int first = 2 * mode - 1, second = 4 * trials - first;
            double ms = 0.0, waits = 0.0;
            var parts = new double[row.Parts.Length];
            var partsOf = new int[row.Parts.Length];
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

                double saved = (before.Ms + after.Ms) / 2.0 - off.Ms;
                if (go == 0) row.First = saved;
                else row.Second = saved;
                row.Good++;
                ms += off.Ms;
                waits += Mean(off.Frames, frame => frame.Waits);
                for (int part = 0; part < parts.Length; part++)
                {
                    int which = part;
                    double less = (Mean(before.Frames, f => f.Parts[which]) + Mean(after.Frames, f => f.Parts[which])) / 2.0 - Mean(off.Frames, f => f.Parts[which]);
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
            if (row.Good == 0 || double.IsNaN(Null))
            {
                row.Says = Verdict.Invalid;
                row.Why = row.Why ?? "too few holds to know the noise";
                return row;
            }

            row.Ms = ms / row.Good;
            row.Waits = waits / row.Good;
            row.Saved = row.Good == 2 ? (row.First + row.Second) / 2.0 : double.IsNaN(row.First) ? row.Second : row.First;
            row.Noise = row.Good == 2 ? Math.Max(Null / Math.Sqrt(2.0), Math.Abs(row.First - row.Second) / 2.0) : Null;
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
            line += " The drawing thread draws for " + N(Draw, "0.0") + " ms a frame and waits for the card for " + N(Waits, "0.0") + ".";
            if (Limit.StartsWith("the card", StringComparison.Ordinal) && Draw > 0.0)
                line += " With a card that took no time it could reach about " + Fps(Draw + Math.Max(Between, 0.0)) + " FPS.";
            if (!double.IsNaN(GameBusy))
                line += " The game thread takes " + N(GameBusy, "0.0") + " ms of each " + N(GameEvery, "0.0") + ".";
            return line;
        }

        /// <summary>For the chat, a line to a message.</summary>
        internal string[] Chat(string file, string ended)
        {
            var said = new List<string>();
            if (double.IsNaN(FullMs))
            {
                said.Add("Frame test: too few frames to say anything (" + ended + ").");
                return said.ToArray();
            }

            bool whole = ended == "frame complete";
            said.Add("Frame test" + (whole ? "" : " (stopped early: " + ended + ")") + ": " + N(FullMs, "0.0") + " ms a frame, " + Fps(FullMs) + " FPS.");
            said.Add(LimitLine());
            var saves = Rows.FindAll(row => row.Says == Verdict.Saves);
            saves.Sort((x, y) => y.Saved.CompareTo(x.Saved));
            Row all = Rows[Rows.Count - 1];
            if (saves.Remove(all))
                said.Add("Everything of ours off saves " + N(all.Saved) + " +/- " + N(all.Noise) + " ms (" + Fps(all.Ms) + " FPS).");
            for (int n = 0; n < saves.Count && n < MostSaid; n++)
                said.Add("  " + N(saves[n].Saved) + " +/- " + N(saves[n].Noise) + " ms  " + saves[n].Name + (saves[n].Good < 2 ? " (one trial only)" : ""));
            if (saves.Count > MostSaid)
                said.Add("  and " + (saves.Count - MostSaid) + " smaller, in the file.");
            List(said, "No clear difference: ", Verdict.None, false);
            List(said, "Slower with it off: ", Verdict.Slower, false);
            List(said, "Not counted: ", Verdict.Invalid, true);
            if (WeatherRan) said.Add("The weather clock was running. Stop it (speed 0) for a steadier result.");
            if (file != null) said.Add("The savings overlap, so do not add them up. Full table in perf\\" + file + ".");
            return said.ToArray();
        }

        private void List(List<string> said, string title, Verdict verdict, bool why)
        {
            var names = new List<string>();
            foreach (Row row in Rows)
                if (row.Says == verdict)
                    names.Add(row.Name + (why ? " (" + row.Why + ")" : verdict == Verdict.Slower ? " (" + N(-row.Saved) + " +/- " + N(row.Noise) + " ms)" : ""));
            if (names.Count > 0) said.Add(title + string.Join(", ", names) + ".");
        }

        /// <summary>The whole table, for the file beside the recording.</summary>
        internal string Table(string flight, string ended)
        {
            var text = new StringBuilder();
            text.Append("Frame test of ").Append(flight).Append(" (").Append(ended).AppendLine(")");
            text.AppendLine().Append("Full picture: ").Append(N(FullMs)).Append(" ms a frame, ").Append(Fps(FullMs)).Append(" FPS, from ").Append(FullFrames).Append(" settled frames. ")
                .Append(Holds).Append(" of ").Append(FrameTest.Holds.Length).Append(" holds seen, ").Append(Hitches).AppendLine(" hitches left out.");
            text.AppendLine(LimitLine());
            if (!double.IsNaN(WaitShare))
                text.Append("The drawing thread waited for the card for over half a millisecond in ").Append(N(100.0 * WaitShare, "0")).Append("% of frames. Other waits between frames: ").Append(N(Between)).AppendLine(" ms.");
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

            text.AppendLine().AppendLine("WHAT EACH PART OF OURS COSTS (ms of a frame saved with it off, in two trials)");
            text.AppendLine("   Saved     +/-   Trial 1   Trial 2     Frame     Waits  Left out");
            var rows = new List<Row>(Rows);
            rows.Sort((x, y) => (double.IsNaN(y.Saved) ? double.MinValue : y.Saved).CompareTo(double.IsNaN(x.Saved) ? double.MinValue : x.Saved));
            foreach (Row row in rows)
            {
                text.Append(Signed(row.Saved).PadLeft(8)).Append(N(row.Noise).PadLeft(8)).Append(Signed(row.First).PadLeft(10)).Append(Signed(row.Second).PadLeft(10))
                    .Append(N(row.Ms).PadLeft(10)).Append(N(row.Waits).PadLeft(10)).Append("  ").Append(row.Name);
                if (row.Says == Verdict.None) text.Append(": no clear difference");
                else if (row.Says == Verdict.Invalid) text.Append(": not counted, ").Append(row.Why);
                else if (row.Says == Verdict.Slower) text.Append(": slower with it off");
                if (row.Says != Verdict.Invalid && row.Good < 2) text.Append(" (one trial only, ").Append(row.Why).Append(")");
                text.AppendLine();
                string from = From(row);
                if (from.Length > 0) text.Append(' ', 60).AppendLine(from);
            }
            text.AppendLine("Waits: how long the drawing thread still waited for the card with the part off. Near nought, something else holds the frame up by then and the card gained more than is shown.");
            text.Append("Noise: the same sum with nothing left out comes to at most ").Append(N(Null)).AppendLine(" ms, nineteen times in twenty. A saving within its +/- is no clear difference.");
            text.AppendLine("The parts overlap, so they do not add up.");

            text.AppendLine().AppendLine("WHAT WAS LEFT OUT");
            for (int mode = 1; mode < FrameTest.Trials.Length; mode++)
                text.Append("  ").Append(FrameTest.Trials[mode].Name).Append(": ").AppendLine(FrameTest.Trials[mode].Says);
            text.AppendLine(FrameTest.StillRuns);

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
        internal static FrameSums FromFile(string path)
        {
            var sums = new FrameSums();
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
