using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using VRageMath;

namespace WeatherSurfaces
{
    // tools\falls-check.ps1 -Parts shown: what every reader of the weather gets at a fixed spot, frame by frame, against what is true. The frames, the model's steps and the game's updates are made up, the
    // code that carries the numbers is the plugin's own. Not here: what UpdateFromGame does with the game's camera, which cannot be had outside it; the turns it takes are gone through in the same way.
    internal static partial class FallsCheck
    {
        private sealed class Reader
        {
            public string Name;
            public Func<double, bool, float> True;      // by the player's seconds; after the jump or before it
            public Func<float> Shown;
            public bool Steps;                          // told ten times a second; or else read at the frame's moment
            public float Was, Most, Range, Off, Low, High;
            public bool Rushes;                         // nothing more is asked of it than to lie between the truest extremes
            public double Late, Rate;
        }

        // The showers as the card gets them, from one interval of the cells to the next: the rain of the domes at the end of the one is what the next begins with.
        private static void RainGoesOn()
        {
            const float half = 3200f;
            double from = 0.0, to = 0.0, step = 0.0, was = 0.0;
            int rains = 0;
            // (All the rain of the domes' feet, by their area, at a moment of the list's own time.)
            double Rain(CloudInterval of, double since)
            {
                double sum = 0.0;
                rains = 0;
                for (int n = 0; n < of.DomeCount; n++)
                {
                    Dome one = of.Domes[n];
                    if (one.Ball > 0.5f || one.Rain <= 0f && one.Reach <= 0f)
                        continue;
                    double wide = Math.Max(one.Radius + one.RadiusGrows * since, 0.0);
                    sum += MathHelper.Clamp((float)(one.Rain + one.Reach * since), 0f, 1f) * wide * wide;
                    was += MathHelper.Clamp(one.Rain, 0f, 1f) * wide * wide;
                    rains++;
                }
                return sum;
            }

            Scene(10, Middle, CellRule.StockDepth);
            double clock = Sky.TestSceneClock, most = 0.0, old = 0.0;
            for (int n = 0; n < 6; n++)
            {
                Conditions.HoldClock(clock, 10.0);
                using (ConditionsView view = Conditions.Take())
                {
                    CloudInterval now = CloudCells.Step(view, Middle, 0f, half, 5, true);
                    from = Rain(now, 0.0);
                    if (n > 0)
                    {
                        most = Math.Max(most, Math.Abs(from - to) / Math.Max(from, 1.0));
                        old = Math.Max(old, Math.Abs(from - step) / Math.Max(from, 1.0));
                    }
                    was = 0.0;
                    to = Rain(now, now.To - now.From);
                    step = was;
                    clock = now.To;
                }
            }
            Judge(rains > 0 && most < 0.002 && most < 0.5 * old, "six intervals of the cells at time speed 10, " + rains + " domes with rain: where one ends and the next begins the rain of them all differs by " + (100.0 * most).ToString("0.000") + " % (" + (100.0 * old).ToString("0.000") + " % as it was)");
            Conditions.Clear();
        }

        private static void TheShown()
        {
            RainGoesOn();
            foreach (bool without in new[] { true, false })
            {
                Say(without ? "As it was read before (the newest answer, at the moment of asking):" : "As it is shown:");
                int bad = 0;
                foreach (string frames in new[] { "60", "77", "120", "11 and 30 ms" })
                    foreach (double speed in new[] { 1.0, 10.0, 2000.0 })
                        bad += Watched(frames, speed, without) ? 0 : 1;
                if (without)
                    Judge(bad == 12, "(and the bounds tell the two apart: every one of the old ways breaks one)");
            }

            AsShown.Forget();
            WeatherState.ForgetTold();
            Sky.PretendNewHere(null);
            Conditions.Clear();
        }

        // The numbers of the made-up weather: a wind that turns and freshens, the ground's more to the left of it.
        private static Vector4 WindOfStep(double clock)
        {
            double n = clock / 120.0, turn = 0.9 * Math.Sin(0.55 * n) + 0.12 * n, fast = 9.0 + 3.0 * Math.Sin(0.8 * n);
            return new Vector4((float)(fast * Math.Cos(turn)), (float)(fast * Math.Sin(turn)), (float)(0.5 * fast * Math.Cos(turn + 0.35)), (float)(0.5 * fast * Math.Sin(turn + 0.35)));
        }

        private static Vector4 WindAtClock(double clock)
        {
            double from = Math.Floor(clock / 120.0) * 120.0;
            return Vector4.Lerp(WindOfStep(from), WindOfStep(from + 120.0), (float)((clock - from) / 120.0));
        }

        private static Conditions MadeStep(double clock)
        {
            Conditions one = Conditions.Blank();
            one.Key = 7;
            one.Seed = 1;
            one.Clock = clock;
            one.Radius = one.LowGround = Planets.Now.LowGround;
            one.Depth = CellRule.StockDepth;
            Vector4 wind = WindOfStep(clock);
            var cell = new Condition { Base = 900f, Lid = 2500f, Top = 8000f, Freeze = 3000f, WindE = wind.X, WindN = wind.Y };
            for (int n = 0; n < Conditions.Count; n++)
            {
                one.Cells[n] = cell;
                one.GroundE[n] = wind.Z;
                one.GroundN[n] = wind.W;
            }
            one.GroundKnown = true;
            return one;
        }

        // Twenty seconds: a hitch of the game's thread, a jump of the camera at 10 s, a stall of the drawing at 15 s.
        private static bool Watched(string frames, double speed, bool without)
        {
            const double jumpAt = 10.0, stallAt = 15.0, ends = 20.0;
            Scene(10, Middle, CellRule.StockDepth);
            Conditions.Clear();
            AsShown.Forget();
            WeatherState.ForgetTold();
            Sky.PretendNewHere(null);
            float low = Planets.Now.LowGround, gustiness = WeatherState.Gustiness, small = WeatherState.SmallGusts;
            Vector3D centre = Planets.Now.Sky != null ? Planets.Now.Sky.Centre : Vector3D.Zero;
            Vector3 way = Middle, east = Conditions.East(way), north = Conditions.North(way);
            Vector3D first = centre + (Vector3D)way * (low + 2.0), second = first + (Vector3D)east * 5000.0;
            long second1 = Stopwatch.Frequency, start = 5000L * second1;
            long Ticks(double at) => start + (long)(at * second1);
            const double from = 1000.0;
            double Clock(double at) => from + at * speed;
            double Eased(double turn) => 0.5 - 0.5 * Math.Cos(turn);
            // (What is told of the place goes by the player's seconds, at any time speed: a shower's edge, a storm's cold air.)
            float Rain(double at, bool there) => (float)((there ? 0.35 : 0.1) + 0.2 * Eased(1.1 * at));
            float Cold(double at, bool there) => (float)((there ? 0.1 : 0.4) + 0.4 * Eased(0.9 * at + 1.0));
            float Rising(double at, bool there) => (float)(0.2 + 0.3 * Eased(0.7 * at + 2.0));
            float share = Sky.SurfaceShare(2f), least = Sky.SurfaceShare(0f), up = least < 0.999f ? MathHelper.Clamp((share - least) / (1f - least), 0f, 1f) : 1f, whole = 1f / Math.Max(least, 0.05f);
            Vector2 Blows(double at)
            {
                Vector4 wind = WindAtClock(Clock(at));
                return new Vector2(wind.Z * whole + (wind.X - wind.Z * whole) * up, wind.W * whole + (wind.Y - wind.W * whole) * up);
            }

            Vector3 eastThen = Conditions.East((Vector3)Vector3D.Normalize(second - centre));
            Vector3D camera = first, asked = first;
            float cloudWind = 0f;
            double shownClock = 0.0;
            var readers = new List<Reader>
            {
                new Reader { Name = "the clock", True = (at, there) => (float)(Clock(at) - from), Shown = () => (float)(shownClock - from) },
                new Reader { Name = "wind at the cloud", True = (at, there) => WindAtClock(Clock(at)).X, Shown = () => cloudWind },
                new Reader { Name = "wind here", Steps = true, True = (at, there) => Blows(at).Length() * share, Shown = () => WeatherState.WindSpeedSteady },
                new Reader { Name = "its way", Steps = true, True = (at, there) => Blows(at).X / Blows(at).Length(), Shown = () => Vector3.Dot(WeatherState.WindDirection, camera == first ? east : eastThen) },
                new Reader { Name = "rain here", Steps = true, True = Rain, Shown = () => WeatherState.RainHere },
                new Reader { Name = "rain of the cells", Steps = true, True = Rain, Shown = () => Sky.NewHere.GroundRain },
                new Reader { Name = "cold air", Steps = true, True = Cold, Shown = () => Sky.NewHere.Outflow },
                new Reader { Name = "gusts' strength", Steps = true, True = (at, there) => MathHelper.Clamp(0.1f + 0.25f * Rising(at, there) + 0.5f * MathHelper.Clamp(Rain(at, there) * 3f, 0f, 1f) + 0.6f * Cold(at, there), 0f, 1f),
                    Shown = () => Gusts.Natural },
                new Reader { Name = "light of the sky", Steps = true, True = (at, there) => 1f - 0.85f * MathHelper.Clamp(WeatherState.CloudOvercast, 0f, 1f) * Rain(at, there), Shown = () => WeatherState.AmbientDim },
            };
            foreach (Reader one in readers)
            {
                float lowest = float.MaxValue, highest = float.MinValue;
                for (double at = 0.5; at < ends; at += 0.005)
                {
                    float a = one.True(at, false), b = one.True(at + 0.005, false);
                    lowest = Math.Min(lowest, a);
                    highest = Math.Max(highest, a);
                    one.Rate = Math.Max(one.Rate, Math.Abs(b - a) / 0.005);
                }
                one.Range = highest - lowest;
                one.Low = lowest;
                one.High = highest;
                // (At the greatest time speed the steps come sixteen a second, and of those that are known only five are kept (Conditions.LineMost): some are left out, before this as now. So the winds, which go by the steps, have no truth to the moment there.)
                one.Rushes = speed > 100.0 && (one.Name == "wind at the cloud" || one.Name == "wind here" || one.Name == "its way");
                // (And half way from one wind to another that blows across it there is less wind than in either.)
                if (one.Rushes && one.Name == "wind here")
                    one.Low = 0f;
            }

            var faults = new List<string>();
            var cost = new Stopwatch();
            int drawn = 0;
            float gustWas = 0f, gustMost = 0f;
            var spot = first + (Vector3D)north * 40.0;
            try
            {
                AsShown.TestWithout = without;
                WeatherState.Gustiness = WeatherState.SmallGusts = 1f;
                double newest = from - 120.0;
                newest = Math.Floor(newest / 120.0) * 120.0;
                AsShown.TestNow = Ticks(0.0);
                var before = new List<Conditions>();
                for (; newest < from; newest += 120.0)
                    before.Add(MadeStep(newest));
                Conditions.Begin(MadeStep(newest), from, speed, Ticks(0.0), before);

                double next = 0.0, was = 0.0;
                int update = 0, tick = 0, n = 0;
                double mean = frames == "60" ? 1.0 / 60 : frames == "77" ? 1.0 / 77 : frames == "120" ? 1.0 / 120 : 0.0205;
                double lastClock = double.MinValue;
                for (double at = 0.0; at < ends;)
                {
                    // The model keeps ahead, and the game goes on, up to the moment at which the frame is begun.
                    for (; update / 60.0 <= at; update++)
                    {
                        double now = update / 60.0;
                        AsShown.TestNow = Ticks(now);
                        while (newest < Clock(now) + Math.Max(12.0, 0.5 * speed))
                            Conditions.Publish(MadeStep(newest += 120.0), Ticks(now));
                        camera = now < jumpAt ? first : second;
                        bool jumped = Sky.Jumped(asked, camera);
                        asked = camera;
                        if (without)
                            jumped = false;
                        if (now > 6.0 && now < 6.1)
                            continue;       // (the game's thread hangs)
                        if (jumped)
                            tick = 0;
                        else if (tick++ % 6 != 0)
                            continue;

                        // (The answers of the cells at the camera, which take the moment that is shown.)
                        long told = AsShown.Moment;
                        double then = (told - start) / (double)second1;
                        bool there = now >= jumpAt;
                        Sky.TellHere(new Sky.HereNew { GroundRain = Rain(then, there), Outflow = Cold(then, there), OutflowWay = east, Rising = Rising(then, there), At = camera });
                        Sky.WindOver(camera, 2f, out Vector3 wind);
                        float blows = wind.Length();
                        WeatherState.TellWind(wind / Math.Max(blows, 0.01f), blows * share, blows * least, 0f, 7f);
                        WeatherState.TellRain(Rain(then, there), Rain(then, there), Rain(then, there));
                        if (!AsShown.Runs)
                            WeatherState.ShowFrame();
                    }

                    AsShown.TestNow = Ticks(at);
                    cost.Start();
                    if (without)
                        WeatherState.ShowFrame();
                    else
                        AsShown.Frame();
                    using (ConditionsView view = Conditions.Take())
                    {
                        shownClock = view.Clock;
                        cloudWind = view.At(way).WindE;
                    }
                    Gusts.Update(WeatherState.WindDirection * WeatherState.WindSpeedSteady, camera);
                    cost.Stop();
                    drawn++;

                    bool settled = at > 0.6, justJumped = at >= jumpAt - 0.02 && at < jumpAt + 0.17, stalled = at >= stallAt && at < stallAt + 0.65;
                    if (shownClock < lastClock - 1e-6)
                        faults.Add("the clock goes back at " + N((float)at, "0.00") + " s");
                    if (shownClock > newest + 1e-6)
                        faults.Add("the clock is past the newest step at " + N((float)at, "0.00") + " s");
                    lastClock = shownClock;
                    if (settled)
                        foreach (Reader one in readers)
                        {
                            float value = one.Shown();
                            float jump = Math.Abs(value - one.Was) / (float)Math.Max(one.Rate * mean, 1e-9);
                            if (!justJumped && !stalled)
                                one.Most = Math.Max(one.Most, jump);

                            // The shortest time back at which the truth was this, or how far off it is of everything that was true lately.
                            double late = -0.045;
                            float near = float.MaxValue;
                            if (one.Rushes)
                            {
                                near = Math.Max(Math.Max(one.Low - value, value - one.High), 0f);
                                late = 0.0;
                            }
                            for (double back = -0.045; back <= 0.6 && !one.Rushes; back += 0.005)
                            {
                                float a = one.True(at - back, at >= jumpAt + 0.17), b = one.True(at - back - 0.005, at >= jumpAt + 0.17);
                                float miss = Math.Max(Math.Max(Math.Min(a, b) - value, value - Math.Max(a, b)), 0f);
                                if (miss < near - 1e-3f * one.Range)
                                {
                                    near = miss;
                                    late = back;
                                }
                            }
                            // (Where a number turns round, what is shown between two answers comes a little short of it.)
                            if (!justJumped && !stalled)
                            {
                                one.Off = Math.Max(one.Off, near / Math.Max(one.Range, 1e-6f));
                                one.Late = Math.Max(one.Late, late);
                            }
                            one.Was = value;
                        }
                    else
                        foreach (Reader one in readers)
                            one.Was = one.Shown();

                    // The pattern of the gusts itself, at a spot that stands still: haze, splashes, drops and grass all read it.
                    float gust = Gusts.Strength * Gusts.At(spot);
                    if (settled && !justJumped && !stalled)
                        gustMost = Math.Max(gustMost, Math.Abs(gust - gustWas) / (float)mean);
                    gustWas = gust;

                    was = at;
                    n++;
                    next = frames == "11 and 30 ms" ? (n % 2 == 0 ? 0.011 : 0.030) : mean;
                    at += at < stallAt && at + next >= stallAt ? 0.4 : next;
                }
            }
            finally
            {
                AsShown.TestNow = 0L;
                AsShown.TestWithout = false;
                WeatherState.Gustiness = gustiness;
                WeatherState.SmallGusts = small;
            }

            foreach (Reader one in readers)
            {
                float steps = one.Steps ? 2.2f : 1.25f;
                double late = one.Steps ? 0.3 : 0.06;
                if (one.Most > steps)
                    faults.Add(one.Name + " jumps " + N(one.Most, "0.0") + " frames' worth");
                if (one.Off > (one.Steps ? 0.03f : 0.01f))
                    faults.Add(one.Name + " is " + N(100f * one.Off, "0.0") + " % off anything true");
                if (one.Late > late)
                    faults.Add(one.Name + " is " + N((float)one.Late, "0.00") + " s late");
            }

            string line = frames + (frames.Length < 4 ? " frames a second" : " by turns") + ", time speed " + N((float)speed, "0") + ": " + (faults.Count == 0 ? "no step, nothing past the truth" : faults.Count + " faults: " + string.Join("; ", faults.Take(6)))
                + ". The largest step in a frame, of what a frame's time is worth: " + string.Join(", ", readers.Select(one => one.Name + " " + N(one.Most, "0.0"))) + "; furthest behind " + N((float)readers.Max(one => one.Late), "0.00")
                + " s; the gusts at a spot change by " + N(gustMost, "0.0") + " a second at the most; " + N((float)(cost.Elapsed.TotalMilliseconds / Math.Max(drawn, 1)), "0.000") + " ms a frame";
            if (without)
                Say("         " + line);
            else
                Judge(faults.Count == 0, line);
            return faults.Count == 0;
        }
    }
}
