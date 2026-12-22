using System;
using System.Collections.Generic;
using System.Globalization;

namespace WeatherSurfaces
{
    /// <summary>
    /// The rule of `/ws perf watch`: which part of a frame has got slower, and stays so. Fed the recorder's rows off the
    /// drawing thread, a frame at a time as the card's answers for it come in.
    ///
    /// A part has got slower when its middle time over the last second is over 1.8 times its middle time over the 25 seconds
    /// before, and over 2 ms more, for two seconds on end. The quickest tenth of its frames must have gone up as well: a few
    /// long frames among ordinary ones are a hitch and not a state. Having said so of a part it says no more of it for two minutes.
    ///
    /// A turned view trips that rule by itself, so like is held against like: what the part took the last time the view pointed
    /// within twelve degrees of where it points now, no more than fifty metres back along the way. If it took as much then, it
    /// is the view and nothing is said. If it took less, the message says so; if there was no such view in the time kept, that
    /// it may be the view.
    ///
    /// The first and the last part of the frame hold the time the card stands idle, waiting for the drawing thread. They count
    /// only when the drawing thread's wait for the card went up with them, which is the card at work. A slower drawing thread
    /// is said as that, by its own times.
    /// </summary>
    internal sealed class FrameWatch
    {
        internal const double RecentMs = 1000, BaseMs = 25000, LeastMs = 10000, StaysMs = 2000, QuietMs = 120000;
        internal const double Times = 1.8, More = 2.0, LowTimes = 1.4, LowMore = 1.0;
        internal const double SameView = 12.0, SamePlace = 50.0, BeforeMs = 2000, ViewQuietMs = 10000;
        private const int Few = 10;

        // The parts of the frame, then the drawing thread's own work (it can be what is slow, and the card then only waits for it).
        private static readonly int Parts = FrameLedger.Names.Length;
        private readonly Series[] _series = new Series[FrameLedger.Names.Length + 1];
        private readonly Series _whole = new Series(), _waits = new Series();

        /// <summary>How often a part was up and nothing was said, because the same view had cost as much before.</summary>
        internal int ByView;
        private readonly List<double> _sort = new List<double>(8192);
        private readonly double[] _sum = new double[FrameLedger.Names.Length];
        private long _open = -1;
        private double _checked;

        // Where the camera looked and how far it had gone, for the last half minute and more.
        private struct Look { public double At, X, Y, Z, Gone, Rain; }
        private readonly Look[] _looks = new Look[8192];
        private long _lookCount;
        private double _speed, _gone, _rain = double.NaN, _lookAt = double.NaN;

        private sealed class Series
        {
            private readonly double[] _at = new double[8192];
            private readonly float[] _ms = new float[8192];
            private long _count;
            public double Since = double.NaN, QuietUntil = double.MinValue;

            public void Add(double at, double ms)
            {
                int n = (int)(_count++ % _at.Length);
                _at[n] = at;
                _ms[n] = (float)ms;
            }

            // The first moment of all: how long this has been watched.
            public double First = double.NaN;

            // The times between two moments, smallest first.
            public void Between(double from, double to, List<double> into)
            {
                into.Clear();
                long least = Math.Max(0, _count - _at.Length);
                for (long n = _count - 1; n >= least; n--)
                {
                    int at = (int)(n % _at.Length);
                    if (_at[at] <= from) break;
                    if (_at[at] <= to) into.Add(_ms[at]);
                }
                into.Sort();
            }
        }

        internal sealed class Slower
        {
            public string Part;
            public double Was, Is, FrameWas, FrameIs, Turned = double.NaN, Moved, Rain = double.NaN;
            // The last time the view pointed where it points now, before this began: how long ago (s), how far back along the way (m), and what the part took then. Not a number: never, in the time kept.
            public double SeenAgo = double.NaN, SeenMoved, SeenWas;
            public bool Thread;
            public readonly List<string> Also = new List<string>();

            public string Says()
            {
                string text = "Watch: " + Part + " got slower, " + N(Was) + " to " + N(Is) + " ms a frame";
                if (FrameWas > 0.0 && FrameIs > 0.0) text += " (whole frame " + N(FrameWas) + " to " + N(FrameIs) + ")";
                if (Also.Count > 0) text += ". Slower too: " + string.Join(", ", Also);
                text += ". ";
                if (Thread) text += "The card only waits for it meanwhile, which reads as a longer setup or end of the frame on the card. ";
                if (double.IsNaN(Turned)) return text + "The view is not known.";
                bool still = Turned < 2.0 && Moved < 1.0;
                string rain = Math.Abs(Rain) > 0.05 ? ", the rain went " + (Rain > 0.0 ? "up" : "down") : "";
                text += still ? "The view did not change" : "The view turned " + Turned.ToString("0", CultureInfo.InvariantCulture)
                    + " degrees and moved " + Moved.ToString("0", CultureInfo.InvariantCulture) + " m";
                if (still) return text + rain + ".";
                if (double.IsNaN(SeenAgo)) return text + ", to a view it has not had lately, which may be why" + rain + ".";
                return text + rain + ". It last pointed this way " + SeenAgo.ToString("0", CultureInfo.InvariantCulture) + " s and " + SeenMoved.ToString("0", CultureInfo.InvariantCulture)
                    + " m ago, and the part took " + N(SeenWas) + " ms then, so the turn is not why.";
            }

            private static string N(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
        }

        internal FrameWatch()
        {
            for (int n = 0; n < _series.Length; n++)
                _series[n] = new Series();
        }

        private static string Name(int part) => part < Parts ? FrameLedger.Names[part] : "the drawing thread's own work";

        internal void Take(long id, double at, string kind, string name, double a, double b, double c)
        {
            switch (kind)
            {
                case "stage":
                case "window":
                {
                    int part = FrameLedger.Part(kind, name);
                    if (part < 0 || !(a >= 0.0)) return;
                    if (id != _open)
                    {
                        Close(at);
                        _open = id;
                    }
                    _sum[part] += a;
                    break;
                }
                case "limits":
                    Add(_series[Parts], at, a);
                    if (b + c >= 0.0)
                    {
                        if (double.IsNaN(_waits.First)) _waits.First = at;
                        _waits.Add(at, b + c);
                    }
                    break;
                case "frame": Add(_whole, at, a); break;
                case "view": _speed = c; break;
                case "weather": _rain = c; break;
                case "direction":
                    if (_lookAt < at && _speed > 0.0) _gone += _speed * Math.Min(at - _lookAt, 1000.0) / 1000.0;
                    _lookAt = at;
                    _looks[_lookCount++ % _looks.Length] = new Look { At = at, X = a, Y = b, Z = c, Gone = _gone, Rain = _rain };
                    break;
            }
        }

        private static void Add(Series series, double at, double ms)
        {
            if (!(ms > 0.0)) return;
            if (double.IsNaN(series.First)) series.First = at;
            series.Add(at, ms);
        }

        // The card's answers for one frame are all in: those for the next have begun.
        private void Close(double at)
        {
            for (int part = 0; part < _sum.Length; part++)
            {
                if (_open >= 0) Add(_series[part], at, _sum[part]);
                _sum[part] = 0.0;
            }
        }

        private static double Middle(List<double> sorted)
        {
            int half = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[half] : (sorted[half - 1] + sorted[half]) / 2.0;
        }

        // The middle time before and now, and whether the rule holds. False: not enough is known.
        private bool Compare(Series series, double now, out double was, out double recent, out bool up)
        {
            was = recent = 0.0;
            up = false;
            series.Between(now - RecentMs, now, _sort);
            if (_sort.Count < Few) return false;
            recent = Middle(_sort);
            double low = _sort[_sort.Count / 10];
            series.Between(now - RecentMs - BaseMs, now - RecentMs, _sort);
            if (_sort.Count < Few || !(now - RecentMs - series.First >= LeastMs)) return false;
            was = Middle(_sort);
            double lowWas = _sort[_sort.Count / 10];
            up = recent > was * Times && recent > was + More && low > lowWas * LowTimes && low > lowWas + LowMore;
            return true;
        }

        /// <summary>Looks at every part, five times a second at most. What it found, or null.</summary>
        internal Slower Check(double now)
        {
            if (now - _checked < 195.0) return null;
            _checked = now;
            Slower found = null;
            double most = 0.0, since = now;
            int which = -1;
            for (int part = 0; part < _series.Length; part++)
            {
                Series series = _series[part];
                if (!Compare(series, now, out double was, out double recent, out bool up) || !up)
                {
                    series.Since = double.NaN;
                    continue;
                }
                // Setup and the end of the frame hold the card's idle time. Longer, they are the card at work only if the drawing thread waited that much longer for it.
                if ((part == 0 || part == Parts - 1) && !(Compare(_waits, now, out double waited, out double waits, out _) && waits - waited >= 0.5 * (recent - was)))
                {
                    series.Since = double.NaN;
                    continue;
                }
                if (double.IsNaN(series.Since)) series.Since = now;
                if (now < series.QuietUntil || now - series.Since < StaysMs || recent - was <= most) continue;
                most = recent - was;
                which = part;
                since = series.Since;
                found = new Slower { Part = Name(part), Was = was, Is = recent };
            }

            if (found == null) return null;
            Turn(found, since - 4.0 * RecentMs);        // (from some three seconds before it began)
            if (!(found.Turned < 2.0 && found.Moved < 1.0) && Seen(found, _series[which], since)
                && !(found.Is > found.SeenWas * Times && found.Is > found.SeenWas + More))
            {
                // The same view cost as much before: it is the view. Nothing is said of the part, and another that is up gets its turn at the next look.
                _series[which].QuietUntil = now + ViewQuietMs;
                ByView++;
                return null;
            }
            found.Thread = which == Parts;
            // Whatever else is up by now is said with it, and not again by itself.
            for (int part = 0; part < _series.Length; part++)
            {
                Series series = _series[part];
                if (double.IsNaN(series.Since) || now < series.QuietUntil) continue;
                series.QuietUntil = now + QuietMs;
                if (part != which && Compare(series, now, out double was, out double recent, out _))
                    found.Also.Add(Name(part) + " " + was.ToString("0.0", CultureInfo.InvariantCulture) + " to " + recent.ToString("0.0", CultureInfo.InvariantCulture));
            }

            Compare(_whole, now, out found.FrameWas, out found.FrameIs, out _);
            return found;
        }

        /// <summary>
        /// For the checks, and for a flight that is on the disc already: the rule run over a recording as if it were being made, looking five times
        /// a second of the recording's own time. What it would have said, each with the moment it would have said it (ms into the recording).
        /// </summary>
        internal static List<KeyValuePair<double, Slower>> FromFile(string path)
        {
            var rule = new FrameWatch();
            var said = new List<KeyValuePair<double, Slower>>();
            FileByView = 0;
            double looked = 0.0;
            bool head = true;
            foreach (string line in System.IO.File.ReadLines(path))
            {
                if (head) { head = false; continue; }
                string[] at = line.Split('\t');
                if (at.Length != 11 || at[3] == "start" || at[3] == "watch" || at[3] == "end") continue;
                if (!double.TryParse(at[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double elapsed) || !long.TryParse(at[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) continue;
                for (; looked + 200.0 <= elapsed; looked += 200.0)
                {
                    Slower found = rule.Check(looked + 200.0);
                    if (found != null) said.Add(new KeyValuePair<double, Slower>(looked + 200.0, found));
                }
                rule.Take(id, elapsed, at[3], at[4], Value(at[5]), Value(at[6]), Value(at[7]));
            }
            FileByView = rule.ByView;
            return said;
        }

        /// <summary>How often the last FromFile held its tongue because the same view had cost as much before.</summary>
        internal static int FileByView;

        private static double Value(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : double.NaN;

        // What the part took the last time the view pointed where it points now from about here, before it got slower. False: it has not, in the time kept.
        private bool Seen(Slower found, Series series, double since)
        {
            if (_lookCount == 0) return false;
            Look now = _looks[(_lookCount - 1) % _looks.Length];
            double near = Math.Cos(SameView * Math.PI / 180.0);
            for (long n = _lookCount - 1; n >= Math.Max(0, _lookCount - _looks.Length); n--)
            {
                Look then = _looks[n % _looks.Length];
                if (now.Gone - then.Gone > SamePlace) break;
                if (then.At > since - BeforeMs || then.X * now.X + then.Y * now.Y + then.Z * now.Z < near) continue;
                series.Between(then.At - RecentMs / 2.0, then.At + RecentMs / 2.0, _sort);
                if (_sort.Count < Few) continue;        // (the card had not answered for those frames, or they are forgotten)
                found.SeenAgo = (now.At - then.At) / 1000.0;
                found.SeenMoved = now.Gone - then.Gone;
                found.SeenWas = Middle(_sort);
                return true;
            }
            return false;
        }

        // How the view and the rain have changed since shortly before.
        private void Turn(Slower found, double before)
        {
            if (_lookCount == 0) return;
            Look now = _looks[(_lookCount - 1) % _looks.Length], then = now;
            double most = 0.0;
            for (long n = _lookCount - 1; n >= Math.Max(0, _lookCount - _looks.Length); n--)
            {
                then = _looks[n % _looks.Length];
                double cos = then.X * now.X + then.Y * now.Y + then.Z * now.Z;
                most = Math.Max(most, Math.Acos(Math.Max(-1.0, Math.Min(1.0, cos))) * 180.0 / Math.PI);
                if (then.At < before) break;
            }
            found.Turned = most;
            found.Moved = now.Gone - then.Gone;
            found.Rain = now.Rain - then.Rain;
        }
    }
}
