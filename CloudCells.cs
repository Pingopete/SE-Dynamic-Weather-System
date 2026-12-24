using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Keeps the cells of rising air near the camera worked out: which cloud there is from now to a little later
    /// (CloudInterval), made on a worker some way ahead of when it is needed. The picture takes its domes from it
    /// (CloudMaps.cs), and rain, lightning, gusts and the ground ask it (CloudAsk.cs): one set of cells for all.
    ///
    /// Cell identities come from the seed and clock. Overlapping intervals carry the last visible storm shapes
    /// forward. A new planet or a time jump starts directly at the model's current conditions.
    ///
    /// Step is for the render thread, once a frame. Everything else may be asked from any thread.
    /// </summary>
    internal static class CloudCells
    {
        /// <summary>How far the cells reach, as a number of patches of each size (as many as this in all, or as many as there are nearer than once and a half the planet's radius).</summary>
        private const float PatchesMost = 10000f;

        private static CloudInterval _now;                  // what is drawn and asked
        private static readonly CloudInterval[] Three = { new CloudInterval(), new CloudInterval(), new CloudInterval() };
        private static CloudInterval _making;
        private static Task<bool> _work;                    // (false: there was no weather to make cells from)
        private static CellRule _rule;
        private static Asked _asked;
        private static CellField _from, _to;        // the conditions at both ends of what is being made: fifteen megabytes each
        private static double _took = 0.04;                 // how long the last one took, seconds
        private static long _numbers;
        internal static long Building => _making?.Number ?? 0;
        private static bool _changingWorld;
        private static long _turned;                        // the last time the weather was brought round to a moved control that is in what was made (WeatherTurned)

        // The share of the sky that the cells fill where they are too small or too far off to be drawn one by one (CellRule.Even), and the highest cloud base there is, for the whole planet: worked out with the cells, once for each step of the weather.
        private static Vector4[] _even, _evenSpare, _evenMaking;
        private static long _evenOf = -1, _evenMakingOf;
        private static float _baseHigh, _baseHighMaking;

        /// <summary>For each cell of the conditions' map: how thick and how high the small cells are as an even share (x, y), and the medium ones (z, w). Null while there is none. `EvenOf`: the step of the weather that it is of.</summary>
        public static Vector4[] Even => _even;
        public static long EvenOf => _evenOf;

        /// <summary>The highest cloud base over any place that has low cloud, metres over the low ground.</summary>
        public static float BaseHigh => _baseHigh;

        /// <summary>For the menu and the checks.</summary>
        public static double TookMs => _took * 1000.0;
        public static int Made;

        /// <summary>What there is now, or null. Use ReadCurrent when another thread can recycle it.</summary>
        public static CloudInterval Now => Volatile.Read(ref _now);

        internal static CloudInterval.Access ReadCurrent(out CloudInterval cells)
        {
            while ((cells = Now) != null)
            {
                var read = cells.Read();
                if (cells == Now) return read;
                read.Dispose();
            }
            return default;
        }

        // What the rule of the cells was made for.
        private struct Asked : IEquatable<Asked>
        {
            public long Key;
            public ulong Seed;
            public float Low, Depth, Size, Life;

            public bool Equals(Asked o) => Key == o.Key && Seed == o.Seed && Low == o.Low && Depth == o.Depth && Size == o.Size && Life == o.Life;
        }

        /// <summary>
        /// Once a frame: sees to it that there is an interval for this moment and place, and gives it (null: none yet). `foot`: the
        /// way from the planet's middle to the camera; `above`: how high the camera is over the lowest cloud base, metres; `half`,
        /// `levels`: the maps' squares. `wait`: for the checks: never go on without what is wanted now.
        /// </summary>
        public static CloudInterval Step(ConditionsView view, Vector3 foot, float above, float half, int levels, bool wait)
        {
            Resolved use = Resolved.Now;
            var asked = new Asked { Key = view.Key, Seed = view.Seed, Low = view.LowGround, Depth = view.Depth, Size = use.WxCellSize, Life = use.WxCellLife };
            if (_rule == null || !asked.Equals(_asked))
            {
                // Another planet, another depth, or a setting moved: other cells altogether. (On the same planet what there is stays in the sky until they are
                // worked out, so that a slider being moved, or the new model taking over, does not hold the picture up.)
                if (_rule == null || asked.Key != _asked.Key || asked.Low != _asked.Low || asked.Seed != _asked.Seed)
                {
                    // The outgoing worker owns the scratch fields until it exits.
                    // Retire its results immediately and drain it without a render-thread wait.
                    _changingWorld |= _rule != null;
                    Volatile.Write(ref _now, null);
                    _rule = null;
                    _evenSpare = _evenSpare ?? _even;
                    _even = null;
                    _baseHigh = 0f;
                    Finish(wait, false);
                    if (_work != null) return null;
                }

                _rule = new CellRule(asked.Low, asked.Depth, (uint)(asked.Seed ^ (asked.Seed >> 32)), MathHelper.Clamp(asked.Size, 0.25f, 4f), MathHelper.Clamp(asked.Life, 0.1f, 10f));
                _asked = asked;
                _evenOf = -1;       // (it goes by the size of the cells too)
            }

            // (Other rain is the same cells raining otherwise: the next interval has it, and the sky stays.)
            if (_rule.Rains != use.ModelRain || _rule.Breaks != use.ModelBreaks)
                _rule = _rule.Raining(use.ModelRain, use.ModelBreaks);

            Finish(false, true);
            CloudInterval now = _now;
            if (now == null && _changingWorld && !wait)
            {
                if (_work == null) Begin(view, foot, above, half, false);
                return null;
            }
            _changingWorld = false;
            double clock = view.Clock, length = now == null ? 0.0 : now.To - now.From;
            float moved = now == null ? float.MaxValue : (now.Foot - foot).Length() * _rule.Radius, reach = Reach(0);
            bool lost = now == null || moved > 0.25f * reach;
            bool due = lost || now.Rule != _rule || _turned != WeatherTurned.Number || clock < now.From - 1.0 || clock > now.From + 0.6 * length || moved > 0.02f * reach || now.Above > 2f * above + 500f || above > 2f * now.Above + 500f;
            if (lost || wait && due)
            {
                // First seen, or jumped to: a few hundredths of a second, once, rather than old cloud or none. (Whatever was being made was for somewhere else.)
                Finish(true, false);
                Begin(view, foot, above, half, true);
                Finish(true, true);
            }
            else if (due && _work == null)
                Begin(view, foot, above, half, false);

            now = _now;
            if (now != null && (now.Half != half || now.Levels != levels))
                now.Reaches(now.Rule, half, levels);
            return now;
        }

        private static float Reach(int kind)
        {
            return (float)Math.Min(Math.Sqrt(PatchesMost / Math.PI) * _rule.Spacing[kind], 1.5 * _rule.Radius);
        }

        // (From high up more of the small ones are in view, and they are still a few points of the screen wide: up to three times as many of them. In steps, so that the reach does not move all the time.)
        private static float SmallReach(float above)
        {
            float more = above > 3f * _rule.Depth ? 3f : above > 1.5f * _rule.Depth ? 2f : 1f;
            return (float)Math.Min(Math.Sqrt(more) * Reach(0), 1.5 * _rule.Radius);
        }

        // `here`: worked out on this thread, which has nothing to draw before it is there.
        private static void Begin(ConditionsView view, Vector3 foot, float above, float half, bool here)
        {
            CloudInterval into = null;
            foreach (CloudInterval one in Three)
                if (one != _now && (into == null || one.Number < into.Number))
                    into = one;
            CellRule rule = _rule;
            // The published interval is never reused while this worker is running.
            CloudInterval previous = _now;
            float[] reach = { SmallReach(above), Reach(1), Reach(2) };
            double rate = view.Rate, clock = view.Clock;
            long planet = view.Key;
            ulong seed = view.Seed;
            // How long it is good for: half a second of the player's time, and never under ten seconds of the weather's (over a longer one the straight lines that join its
            // two ends show), nor so short that the next is not ready in time.
            // The interval can represent a death and the next birth, never a
            // whole third lifetime. This matters at high rates and short lives.
            double length = Math.Min(0.75 * rule.Life[0], Math.Max(10.0, Math.Min(Math.Max(0.5, 5.0 * _took) * rate, 400.0)));
            // (Where the weather has just been brought round to a moved control and what is shown glides over to it, no longer than to the end of the glide, which is no straight line.)
            long turned = WeatherTurned.Number;
            bool loose = _turned != turned || WeatherTurned.Glides(clock, rate);
            _turned = turned;
            length = WeatherTurned.Within(clock, length);
            into.Number = ++_numbers;
            _making = into;
            Vector4[] even = null;
            if (view.New.Number != _evenOf)
            {
                even = _evenSpare ?? new Vector4[Conditions.Count];
                _evenSpare = null;
            }

            _evenMaking = even;
            _work = new Task<bool>(() =>
            {
                long began = Stopwatch.GetTimestamp();
                using (into.Write())
                {
                    // The conditions at both ends. (The shown clock runs a step behind the model, so what the later end has is known already. Where the weather stands still
                    // both ends have the same conditions, and the cells go on living by the clock given here, should it start again.)
                    long start = Stopwatch.GetTimestamp();
                    using (ConditionsView first = Conditions.Take(start))
                    {
                        // (Between the look that began this and now the planet may have been left or another reached: then there is no weather yet, or another's, which these cells
                        // are not for. Nothing is made, and it is asked again at the next frame. It stopped the cloud with an error in the game on 16 December, on the way to Pertam.)
                        if (!first.Weather || first.Key != planet || first.Seed != seed || first.LowGround != rule.Radius)
                            return false;
                        // Anchor both reads before building either field. Otherwise
                        // the CPU time spent building the first advances the second
                        // by that duration multiplied by the simulation speed.
                        long ahead = (long)(length / Math.Max(first.Rate, 1e-3) * Stopwatch.Frequency);
                        using (ConditionsView last = first.Rate > 1e-3 ? Conditions.Take(start + ahead) : null)
                        {
                            bool valid = last != null && last.Weather && last.Key == first.Key && last.Seed == first.Seed;
                            (_from ?? (_from = new CellField())).Make(first, first.Clock);
                            if (even != null)
                                MakeEven(rule, first.New, even);
                            (_to ?? (_to = new CellField())).Make(valid ? last : first, first.Clock + length);
                        }
                    }

                    into.MakeFollowing(rule, _from, _to, foot, reach, above, previous, loose);
                    into.Weigh(rule, half);
                }

                _took = 0.7 * _took + 0.3 * (Stopwatch.GetTimestamp() - began) / Stopwatch.Frequency;
                return true;
            });
            // (Off to the side on one of the threads that are there already: to make a new one held the drawing thread up, until that ran, for up to a tenth of a second.)
            if (here)
                _work.RunSynchronously(TaskScheduler.Default);
            else
                _work.Start(TaskScheduler.Default);
        }

        private static void MakeEven(CellRule rule, Conditions step, Vector4[] into)
        {
            Condition[] cells = step.Cells;
            var most = new float[Conditions.Tall];
            Parallel.For(0, Conditions.Tall, new ParallelOptions { MaxDegreeOfParallelism = CellRule.Threads }, y =>
            {
                float high = 0f;
                for (int n = y * Conditions.Wide; n < (y + 1) * Conditions.Wide; n++)
                {
                    rule.Even(ref cells[n], 0, out into[n].X, out into[n].Y);
                    rule.Even(ref cells[n], 1, out into[n].Z, out into[n].W);
                    if (cells[n].Low > 0.002f)
                        high = Math.Max(high, cells[n].Base);
                }

                most[y] = high;
            });
            _evenMakingOf = step.Number;
            float top = 0f;
            foreach (float one in most)
                top = Math.Max(top, one);
            _baseHighMaking = top;
        }

        // Takes up what the worker has made, if it is done (or waits for it). An error in it comes out here, on the render thread, where the part that draws cloud is stopped by it (Faults).
        private static void Finish(bool wait, bool take)
        {
            Task<bool> work = _work;
            if (work == null || !wait && !work.IsCompleted)
                return;
            _work = null;
            CloudInterval made = _making;
            Vector4[] even = _evenMaking;
            _making = null;
            _evenMaking = null;
            bool any = work.GetAwaiter().GetResult();
            if (!take || !any)
            {
                _evenSpare = _evenSpare ?? even;
                return;
            }

            if (even != null && made.Rule != _rule)
                _evenSpare = _evenSpare ?? even;        // (of cells of another size, begun before the setting was moved)
            else if (even != null)
            {
                _evenSpare = _even;
                _even = even;
                _evenOf = _evenMakingOf;
                _baseHigh = _baseHighMaking;
            }

            Volatile.Write(ref _now, made);
            Made++;
        }

        /// <summary>Lets go of everything: the new weather has been turned off, or the planet has none.</summary>
        public static void Clear()
        {
            try
            {
                Finish(true, false);
            }
            catch
            {
            }

            Volatile.Write(ref _now, null);
            _rule = null;
            _changingWorld = false;
            _even = _evenSpare = null;
            _from = _to = null;
            _evenOf = -1;
            _baseHigh = 0f;
            foreach (CloudInterval one in Three)
                using (one.Write())
                    one.Empty();
        }
    }
}
