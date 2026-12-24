using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using SharpDX.XAudio2;
using SharpDX.XAudio2.Fx;
using VRageMath;

namespace WeatherSurfaces
{
    // Offline check of the rain sound's direction (RainSides.cs): tools\rain-sides-check.ps1 runs it. The gusts, the rain at a
    // place and the arrow are the plugin's own; the walk, the weather (a made-up rain deck) and the wind are made up here.
    internal static class RainSidesCheck
    {
        private static readonly CultureInfo C = CultureInfo.InvariantCulture;
        private static StringBuilder _said;

        private static void Say(string text) => _said.Append(text).Append('\n');
        private static void Judge(bool good, string what) => Say((good ? "  Passed " : "  FAULT ") + what);
        private static string N(double v, string f) => v.ToString(f, C);

        // The owner's own figures of 22 December, for a walk like theirs.
        private const float OwnerLocal = 1.5967f, OwnerGusts = 1.5559f, OwnerSheets = 0.2995f, OwnerThick = 1.0392f, OwnerRain = 0.3222f;

        private struct Beat
        {
            public float Time, Head, RainRight, RainLeft, Leans, Right, Behind, Shift, Tone, Level, Turn;
        }

        private static Vector3 _up, _north, _east;
        private static Vector3D _ground;
        private static double _clock;
        private static float _swell;
        private static long _ticks;      // the player's own time, as Stopwatch has it

        private static void Weather(int scene, float wind)
        {
            FallsCheck.Scene(scene, FallsCheck.Middle, CellRule.StockDepth);
            WeatherState.Up = _up = FallsCheck.Middle;
            _east = Conditions.East(_up);
            _north = Vector3.Normalize(Vector3.Cross(_up, _east));
            _clock = Sky.TestSceneClock;
            Conditions.HoldClock(_clock, 1.0);
            using (ConditionsView view = Conditions.Take())
                CloudCells.Step(view, _up, 500f, 3200f, 5, true);
            _ground = (Vector3D)_up * (Planets.Now.LowGround + 2.0);
            _swell = wind;
            Sky.PretendNewHere(new Sky.HereNew { Rising = 0.3f, GroundRain = 0.4f, Outflow = 0f });
            Gusts.Update(_east * wind, _ground);
        }

        private static void Pass(float dt, float speed = 1f)
        {
            _ticks += (long)(dt * System.Diagnostics.Stopwatch.Frequency);
            _clock += dt * speed;
            Conditions.HoldClock(_clock, 1.0);
            Gusts.Update(_east * _swell, _ground);
        }

        private static float Rain(Vector3D place) => Sky.RainAt(place, out float rate) ? rate : 0f;

        // The same rain with no gusts in it.
        private static float Even(Vector3D place)
        {
            float strength = Gusts.Strength;
            Gusts.Strength = 0f;
            float rate = Rain(place);
            Gusts.Strength = strength;
            return rate;
        }

        // What the ear has to go by: the rain as it is drawn, asked at 336 places from under one's feet out to 60 m, each counting by its ground and by how far off it is
        // from an ear 1.7 m up. `whole` is the arrow towards the heavier rain, as RainSides.Lean has it. In it are the gusts' sheets and pockets, and the rain's own cores and
        // gaps (Sky.NewRains), which know nothing of the gusts; `sheets` is the arrow of the gusts' part alone: what is drawn at each place against the same rain with no gusts.
        // How much of it falls to the right and to the left; false where much of it is at its limit, or none.
        private const float Ear = 1.7f;
        private static bool Drawn(Vector3D head, Vector3 right, out Vector3 sheets, out Vector3 whole, out float onRight, out float onLeft)
        {
            sheets = whole = Vector3.Zero;
            float all = 0f, times = 0f, most = 0f, halves = 0f;
            onRight = onLeft = 0f;
            for (float far = 0.8f; far < 60f; far *= 1.36f)
            for (int i = 0; i < 24; i++)
            {
                Vector3 way = _east * (float)Math.Cos((i + 0.25) * Math.PI / 12) + _north * (float)Math.Sin((i + 0.25) * Math.PI / 12);
                float counts = far * far / (far * far + Ear * Ear), rain = Rain(head + (Vector3D)(way * far)), side = Vector3.Dot(way, right);
                float gust = counts * rain / Math.Max(Even(head + (Vector3D)(way * far)), 0.01f);
                all += counts * rain;
                whole += way * (counts * rain);
                times += gust;
                sheets += way * gust;
                if (rain > 0.99f)
                    most += 1f;
                halves += counts * Math.Abs(side) * 0.5f;
                if (side > 0f)
                    onRight += counts * rain * side;
                else
                    onLeft -= counts * rain * side;
            }
            onRight /= halves;
            onLeft /= halves;
            if (all < 0.01f)
                return false;
            whole *= 2f / all;
            sheets *= 2f / times;
            return most < 10f;
        }

        // One walk, sixty updates a second. turn(t): the way the walker looks, in degrees from north (across the wind, which comes from the west, their left).
        private static List<Beat> Walk(float seconds, float setting, float pace, Func<float, float> turn, float speed = 1f, bool drawn = false)
        {
            WeatherState.RainSoundDirection = setting;
            RainSides.Stop();
            var beats = new List<Beat>();
            const float dt = 1f / 60f;
            Vector3D head = _ground;
            float level = 0f, mix = 0f, rate = 0f;
            for (int n = 0; n * dt < seconds; n++)
            {
                Pass(dt, speed);
                float facing = turn(n * dt) * (float)Math.PI / 180f;
                Vector3 forward = _north * (float)Math.Cos(facing) + _east * (float)Math.Sin(facing);
                Vector3 right = _east * (float)Math.Cos(facing) - _north * (float)Math.Sin(facing);
                head += (Vector3D)(_north * pace * dt);
                if (n % 5 == 0)
                {
                    rate = Rain(head);
                    RainSides.Measure(_ticks, head, rate > 0.0001f);
                }
                RainSides.Step(dt, right, forward);
                LocalWeatherSound.RainMix(ref level, ref mix, rate, 1f, 1, dt, out float local, out _);
                var beat = new Beat
                {
                    Time = n * dt, Head = rate, Right = RainSides.Right, Behind = RainSides.Behind, Level = local, Turn = turn(n * dt),
                    Shift = RainSides.Shift(1f, local * SoundGuard.LocalLevel), Tone = RainSides.Tone
                };
                if (drawn && n % 5 == 0)
                {
                    Drawn(head, right, out Vector3 leans, out _, out beat.RainRight, out beat.RainLeft);
                    beat.Leans = Vector3.Dot(leans, right);
                }
                else if (drawn)
                {
                    beat.RainRight = beats[n - 1].RainRight;
                    beat.RainLeft = beats[n - 1].RainLeft;
                    beat.Leans = beats[n - 1].Leans;
                }
                beats.Add(beat);
            }
            return beats;
        }

        private static double Decibels(double power) => 10.0 * Math.Log10(power);
        private static double Between(float shift) => Decibels((1.0 + shift) / (1.0 - shift));

        public static string Run(string folder, bool engine)
        {
            _said = new StringBuilder();
            try
            {
                Directory.CreateDirectory(folder);
                WeatherState.LocalRainVolume = OwnerLocal;
                WeatherState.Gustiness = OwnerGusts;
                WeatherState.PrecipRipple = OwnerSheets;
                WeatherState.PrecipDensity = OwnerThick;
                Weather(8, 8f);
                Say("Weather: " + ConditionScenes.Names[8] + ", wind 8 m/s from the west, rain here " + N(Rain(_ground), "0.00") + ", gusts " + N(Gusts.Strength, "0.00") + ".");
                Nothing();
                WeatherState.SmallGusts = 0f;
                Weather(8, 8f);
                Meets("without the smallest gusts");
                WeatherState.SmallGusts = 1f;
                Weather(8, 8f);
                Meets("with them");
                Passing();
                Weather(8, 8f);
                Turning();
                Loud();
                Inside();
                HowMuch();
                Cost();
                Listen(folder);
                if (engine)
                    Engine();
                else
                    Say("The sound engine: not asked (-Engine).");
            }
            catch (Exception ex)
            {
                Say("  FAULT " + ex);
            }
            finally
            {
                Conditions.Clear();
            }
            return _said.ToString();
        }

        private static void Nothing()
        {
            Say("Nothing where there is nothing:");
            bool Still(Func<Beat, bool> odd) => !Walk(20f, WeatherState.RainSoundDirection, 1.4f, t => t * 9f).Exists(b => odd(b));
            bool Moved(Beat b) => b.Shift != 0f || b.Tone != 1f;
            WeatherState.RainSoundDirection = 0f;
            Judge(Still(Moved), "setting 0: both sides at exactly 1, no treble taken");
            WeatherState.RainSoundDirection = float.NaN;
            Judge(Still(Moved), "a setting that is not a number (a spoilt settings file): the same");
            WeatherState.RainSoundDirection = 1f;
            WeatherState.Gustiness = 0f;
            Judge(Still(Moved), "gusts at 0: the same");
            WeatherState.Gustiness = OwnerGusts;
            WeatherState.PrecipRipple = 0f;
            Resolved.Fresh();
            Judge(Still(Moved), "rain gust sheets at 0: the same");
            WeatherState.PrecipRipple = OwnerSheets;
            Resolved.Fresh();
            RainSides.Measure(_ticks, _ground, false);
            RainSides.Step(1f / 60f, _east, _north);
            Judge(RainSides.Shift(1f, 0.3f) == 0f, "no rain at the head: the same");
            Judge(!Walk(20f, 1f, 120f, t => 0f).Exists(b => b.Time > 5f && Math.Abs(b.Shift) > 0.01f), "in flight at 120 m/s: nothing leans");
            Judge(!Walk(20f, 1f, 1.4f, t => 0f, 60f).Exists(b => b.Time > 5f && Math.Abs(b.Shift) > 0.01f), "with the weather's time at 60 times: nothing leans");
            Judge(Walk(20f, 1f, 1.4f, t => t * 9f).Exists(Moved), "and with all of them there it does move");
        }

        private static void Meets(string gusts)
        {
            Say("Agrees with the rain that is drawn (Sky.RainAt at 336 places within 60 m, by how near each is), " + gusts + ":");
            var random = new Random(5);
            int asked = 0, same = 0, seen = 0, least = 0, leastSame = 0, clear = 0, clearSame = 0;
            double both = 0, own = 0, theirs = 0;
            for (int n = 0; n < 1500; n++)
            {
                if (n % 15 == 0)
                    Pass(7f);
                Vector3D head = _ground + (Vector3D)(_east * (float)(random.NextDouble() - 0.5) * 3000f + _north * (float)(random.NextDouble() - 0.5) * 3000f + _up * (float)random.NextDouble() * 40f);
                float angle = (float)(random.NextDouble() * Math.PI * 2);
                Vector3 right = _east * (float)Math.Cos(angle) + _north * (float)Math.Sin(angle);
                if (Rain(head) < 0.05f || !Drawn(head, right, out Vector3 sheets, out Vector3 whole, out _, out _) || !Sky.SheetsAt(head, out float ripples, out Vector3 landing, out Vector3 up))
                    continue;
                seen++;
                Vector3 arrow = RainSides.Lean(head + (Vector3D)landing, up, ripples);
                both += Vector3.Dot(arrow, sheets);
                own += arrow.LengthSquared();
                theirs += sheets.LengthSquared();
                float found = Vector3.Dot(arrow, right), leans = Vector3.Dot(sheets, right), all = Vector3.Dot(whole, right);
                if (Math.Abs(leans) >= Least)
                {
                    asked++;
                    if (leans * found > 0f)
                        same++;
                }
                if (Math.Abs(all) >= Least)
                {
                    least++;
                    if (all * found > 0f)
                        leastSame++;
                }
                if (Math.Abs(all) >= Clearly)
                {
                    clear++;
                    if (all * found > 0f)
                        clearSame++;
                }
            }
            double alike = both / Math.Sqrt(own * theirs);
            Judge(asked > 300 && same > asked * 0.95 && alike > 0.9, "the gusts' sheets and pockets in it: the side with more is the side found at " + same + " of " + asked + " places where they differ enough to hear (" + N(100.0 * same / asked, "0.0") + " %; " + seen + " places seen); likeness " + N(alike, "0.00"));
            Judge(clear > 100 && clearSame > clear * 0.92, "all of it, with the rain's own cores and gaps, which the sound does not ask for: found at " + clearSame + " of " + clear + " places where the sides differ by 2 dB or more (" + N(100.0 * clearSame / clear, "0.0") + " %)");
            Say("  (and at " + leastSame + " of " + least + ", " + N(100.0 * leastSame / least, "0.0") + " %, where they differ just enough to hear)");
        }

        // A lean of 0.03 comes to three quarters of a dB between the two sides, about the least an ear notices.
        private const float Least = 0.03f, Clearly = 0.08f;

        // In time: is a pocket heard from its side while it is there, and does the sound move as the pockets do, with no steps and no flutter?
        private static void Passing()
        {
            Say("The gusts' sheets and pockets as they pass, two minutes at a time, standing or walking across the wind; setting 1:");
            Say("  wind m/s  own m/s   right side   behind the rain by   from side to side, a minute (the rain itself)   quickest in 0.1 s   a corner, dB");
            foreach (var (wind, pace) in new[] { (3f, 0f), (3f, 1.4f), (8f, 1.4f), (16f, 1.4f), (25f, 1.4f), (8f, 20f), (8f, 60f) })
            {
                Weather(8, wind);
                List<Beat> walk = Walk(120f, 1f, pace, t => 0f, 1f, true);
                double[] leans = walk.ConvertAll(b => (double)b.Leans).ToArray(), heard = walk.ConvertAll(b => Between(b.Shift)).ToArray();
                // How far behind: the shift in time at which the two are most alike. The side is judged there.
                int late = 0;
                double most = double.MinValue;
                for (int shift = 0; shift <= 90; shift += 3)
                {
                    double sum = 0;
                    for (int n = 120; n < heard.Length; n++)
                        sum += heard[n] * leans[n - shift];
                    if (sum > most)
                    {
                        most = sum;
                        late = shift;
                    }
                }
                int asked = 0, right = 0;
                double quickest = 0, corner = 0;
                for (int n = 120; n < heard.Length; n++)
                {
                    quickest = Math.Max(quickest, Math.Abs(heard[n] - heard[n - 6]));
                    corner = Math.Max(corner, Math.Abs(heard[n] - 2 * heard[n - 1] + heard[n - 2]));
                    if (Math.Abs(leans[n - late]) < Least)
                        continue;
                    asked++;
                    if (leans[n - late] * heard[n] > 0)
                        right++;
                }
                // From half a dB on one side to half a dB on the other: that is a lean of 0.019 as RainSides finds it, and 0.0155 as the rain has it (three rings find it a quarter too large, by `Meets`).
                double Swings(double[] of, double by)
                {
                    int side = 0, swings = 0;
                    for (int n = 120; n < of.Length; n++)
                    {
                        int now = of[n] > by ? 1 : of[n] < -by ? -1 : side;
                        if (side != 0 && now != side)
                            swings++;
                        side = now;
                    }
                    return swings / 2.0;
                }
                double sound = Swings(heard, 0.5), rain = Swings(leans, 0.0155);
                Say("  " + N(wind, "0").PadLeft(4) + N(pace, "0.0").PadLeft(11) + "      " + N(100.0 * right / Math.Max(asked, 1), "0.0").PadLeft(5) + " %      " + N(late / 60.0, "0.00") + " s               " + N(sound, "0.0").PadLeft(4) + " (" + N(rain, "0.0") + ")                                     " + N(quickest, "0.00") + " dB            " + N(corner, "0.0000"));
                if (pace > 20f)
                    continue;
                Judge(asked > 600 && right > asked * 0.95, "heard from the side it is on");
                Judge(sound <= rain * 1.2 + 1.0 && quickest < 0.9 && corner < 0.02, "moves no oftener from side to side than the rain does, and without a jump");
            }
        }

        private static void Turning()
        {
            Say("Turning round:");
            Walk(30f, 1f, 0f, t => 0f);
            float worst = 0f, most = 0f;
            for (int n = 0; n < 200; n++)
            {
                RainSides.Measure(_ticks, _ground, true);
                for (int k = 0; k < 60; k++)
                {
                    Pass(1f / 60f);
                    RainSides.Step(1f / 60f, _east, _north);
                }
                float right = RainSides.Right, behind = RainSides.Behind;
                RainSides.Step(1e-7f, -_east, -_north);
                worst = Math.Max(worst, Math.Max(Math.Abs(right + RainSides.Right), Math.Abs(behind + RainSides.Behind)));
                most = Math.Max(most, Math.Abs(right));
            }
            Judge(worst < 0.001f && most > 0.1f, "facing the other way at once has right and left, before and behind change places (largest miss " + N(worst, "0.0000") + ")");
        }

        private static void Loud()
        {
            Say("As loud as before:");
            float worst = 0f;
            for (int n = -90; n <= 90; n++)
            {
                RainSides.Gains(n / 100f, out float left, out float right);
                worst = Math.Max(worst, Math.Abs(left * left + right * right - 2f));
            }
            Judge(worst < 1e-5f, "what one side gains in power the other loses, at every shift");
            bool under = true;
            WeatherState.RainSoundDirection = 2f;
            RainSides.Measure(_ticks, _ground, true);
            for (int n = 0; n < 60; n++)
                RainSides.Step(0.1f, _east, _north);
            for (int n = 1; n <= 90; n++)
            {
                RainSides.Gains(RainSides.Shift(1f, n / 100f), out float left, out float right);
                under &= Math.Max(left, right) * n / 100f <= SoundGuard.Ceiling + 1e-4f;
            }
            Judge(under, "the louder side stays under the sound guard's ceiling however loud the rain is");
        }

        // Under cover the gusts' side and the opening's (RainNear) are one figure.
        private static void Inside()
        {
            Say("With the indoor rain by distance:");
            WeatherState.RainSoundDirection = 1f;
            (float worst, float least, float most, float swing) Under(Vector3 towards, float dial)
            {
                RainNear.Stop();
                RainSides.Stop();
                float off = 0f, least = 1f, most = -1f, before = 0f, quick = 0f;
                for (int n = 0; n < 180 * 60; n++)
                {
                    Pass(1f / 60f);
                    if (n % 5 == 0)
                    {
                        RainSides.Measure(_ticks, _ground, true);
                        if (dial > 0f)
                            RainNear.Take(new RainNear.Place { Open = 1f, Clear = 1f, Towards = towards }, dial);
                    }
                    RainNear.Step(1f / 60f, _east, _north, 1f);
                    RainSides.Step(1f / 60f, _east, _north);
                    float sheets = RainSides.Shift(RainSides.Under, 0.3f), side = RainNear.Sides(sheets, 0.3f);
                    if (n < 300)
                        continue;
                    off = Math.Max(off, Math.Abs(side - sheets));
                    least = Math.Min(least, side);
                    most = Math.Max(most, side);
                    if (n > 300)
                        quick = Math.Max(quick, Math.Abs((float)(Between(side) - Between(before))));
                    before = side;
                }
                RainNear.Stop();
                return (off, least, most, quick);
            }
            var none = Under(Vector3.Zero, 0f);
            Judge(none.worst == 0f && none.most > 0.05f && none.least < -0.05f, "the slider at 0: the sheets' side alone, bit for bit (" + N(Between(none.least), "+0.0;-0.0") + " to " + N(Between(none.most), "+0.0;-0.0") + " dB)");
            var round = Under(Vector3.Zero, 1f);
            Judge(round.worst == 0f, "open on every side alike: the same");
            var ahead = Under(_north * 0.8f, 1f);
            Judge(ahead.worst > 0.01f && ahead.most < none.most * 0.5f && ahead.least > none.least * 0.5f, "one opening straight ahead: the sheets draw the rain aside by less (" + N(Between(ahead.least), "+0.0;-0.0") + " to " + N(Between(ahead.most), "+0.0;-0.0") + " dB)");
            foreach (float sure in new[] { 0.3f, 0.6f, 1f })
            {
                var right = Under(_east * sure, 1f);
                Judge(right.least > 0f && right.swing < 0.05f, "an opening to the right, " + N(sure, "0.0") + " of all that is heard: always from the right, whatever passes on the left (" + N(Between(right.least), "+0.0;-0.0") + " to " + N(Between(right.most), "+0.0;-0.0") + " dB, at most " + N(right.swing, "0.000") + " dB from one update to the next)");
            }

            // Out of a hangar whose opening is on the right, into the open: how quickly the side goes from the one to the other is RainNear's own easing. The sheets that pass meanwhile may add next to nothing to that.
            float Quickest(float setting)
            {
                RainNear.Stop();
                RainSides.Stop();
                WeatherState.RainSoundDirection = setting;
                float last = 0f, quick = 0f;
                for (int n = 0; n < 60 * 60; n++)
                {
                    Pass(1f / 60f);
                    bool open = n / 60 % 10 >= 5;
                    if (n % 5 == 0)
                    {
                        RainSides.Measure(_ticks, _ground, true);
                        RainNear.Take(open ? RainNear.Place.Outside : new RainNear.Place { Open = 0.5f, Clear = 0.8f, Towards = _east * 0.9f }, 1f);
                    }
                    RainNear.Step(1f / 60f, _east, _north, 1f);
                    RainSides.Step(1f / 60f, _east, _north);
                    float side = (float)Between(RainNear.Sides(RainSides.Shift(1f, 0.3f), 0.3f));
                    if (n > 60)
                        quick = Math.Max(quick, Math.Abs(side - last));
                    last = side;
                }
                RainNear.Stop();
                WeatherState.RainSoundDirection = 1f;
                return quick;
            }
            float alone = Quickest(0f), together = Quickest(1f);
            Judge(together < alone + 0.05f && together < 0.3f, "in and out of a hangar every five seconds: at most " + N(together, "0.000") + " dB from one update to the next, " + N(alone, "0.000") + " of it with no sheets at all");
        }

        private static void HowMuch()
        {
            Say("How much it moves, ten minutes on foot at 1.4 m/s, the owner's settings:");
            Say("  setting   between the sides, dB: half the time under / nine tenths under / most     quickest change, dB in a second     treble: cutoff at least");
            foreach (float setting in new[] { 1f, 2f })
            {
                List<Beat> all = Walk(600f, setting, 1.4f, t => 0f);
                var sizes = new List<double>();
                double quickest = 0, tone = 1;
                foreach (Beat b in all)
                {
                    sizes.Add(Math.Abs(Between(b.Shift)));
                    tone = Math.Min(tone, b.Tone);
                }
                for (int n = 60; n < all.Count; n++)
                    quickest = Math.Max(quickest, Math.Abs(Between(all[n].Shift) - Between(all[n - 60].Shift)));
                sizes.Sort();
                double most = sizes[sizes.Count - 1];
                Say("  " + N(setting, "0") + "         " + N(sizes[sizes.Count / 2], "0.0") + " / " + N(sizes[sizes.Count * 9 / 10], "0.0") + " / " + N(most, "0.0") + "     " + N(quickest, "0.0") + "     " + N(tone * 8000, "0") + " Hz");
                Judge(most <= (setting == 1f ? 3.3 : 7.5) && sizes[sizes.Count / 2] > 0.6 * setting, "a few dB at the most, and not nothing");
                if (setting != 1f)
                    continue;

                // The gust at the head swells the wind and the rain already. Does the shift add to it? The sum of the powers of the sides, against none.
                double add = 0;
                foreach (Beat b in all)
                {
                    RainSides.Gains(b.Shift, out float left, out float right);
                    add = Math.Max(add, Math.Abs(Decibels((left * left + right * right) / 2.0)));
                }
                Judge(add < 0.001, "the swell of the rain with the gusts, and so its beat with the wind's, is not changed by it (" + N(add, "0.0000") + " dB)");

                // What is left of it with the game's own rain loops playing, which reach both sides alike (their two channels summed on every speaker).
                foreach (float[] mix in new[] { new[] { OwnerLocal, OwnerRain }, new[] { 0.6f, 0.6368f } })
                {
                    var heard = new List<double>();
                    foreach (Beat b in all)
                    {
                        RainSound.Loudness(b.Head, 1f, out float light, out float heavy);
                        double local = Math.Pow(LocalWeatherSound.RainGain(b.Head, 1f, true) / OwnerLocal * mix[0] * SoundGuard.LocalLevel, 2);
                        double round = 2 * (Math.Pow(light * mix[1] * 0.8 * SoundGuard.LightLevel, 2) + Math.Pow(heavy * mix[1] * 0.8 * SoundGuard.HeavyLevel, 2));
                        if (local > 0)
                            heard.Add(Math.Abs(Decibels((local * (1 + b.Shift) + round) / (local * (1 - b.Shift) + round))));
                    }
                    heard.Sort();
                    Say("  of that, heard with Local rain " + N(mix[0], "0.00") + " and Rain sound " + N(mix[1], "0.00") + " (levels by the sound guard's figures, an estimate): " + N(heard[heard.Count / 2], "0.0") + " / " + N(heard[heard.Count * 9 / 10], "0.0") + " / " + N(heard[heard.Count - 1], "0.0") + " dB");
                }
            }
        }

        private static void Cost()
        {
            Say("What it costs on the processor:");
            WeatherState.RainSoundDirection = 1f;
            for (int n = 0; n < 5000; n++)
            {
                RainSides.Measure(_ticks, _ground, true);
                RainSides.Step(1f / 60f, _east, _north);
            }
            const int times = 200000;
            double measure = double.MaxValue, step = double.MaxValue;
            long made = 0;
            for (int round = 0; round < 5; round++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (int n = 0; n < times; n++)
                    RainSides.Measure(_ticks, _ground, true);
                measure = Math.Min(measure, watch.Elapsed.TotalMilliseconds * 1000.0 / times);
                watch.Restart();
                float sum = 0f;
                for (int n = 0; n < times; n++)
                {
                    RainSides.Step(1f / 60f, _east, _north);
                    sum += RainSides.Shift(1f, 0.3f) + RainSides.Shift(0.5f, 0.3f) + RainSides.Tone;
                }
                step = Math.Min(step, watch.Elapsed.TotalMilliseconds * 1000.0 / times);
                made = GC.GetAllocatedBytesForCurrentThread() - before;
                GC.KeepAlive(sum);
            }
            double mean = step + measure * 12.0 / 60.0;
            Say("  asking the pattern " + N(measure, "0.00") + " us, twelve times a second; every update " + N(step, "0.00") + " us; in the mean " + N(mean, "0.00") + " us a frame at 60 (" + N(mean / 1000.0, "0.0000") + " ms). Setting the voices: see -Engine.");
            Judge(mean < 20.0, "under 0.02 ms in the mean");
            Judge(made < times * 30L, "nothing allocated at an update; " + N((double)made / times, "0") + " bytes each time the pattern is asked (the look at the weather that every such question takes, " + N(made * 12.0 / times, "0") + " bytes a second)");
        }

        // ---- to look at and to listen to ------------------------------------------------------------------------------------

        private static void Listen(string folder)
        {
            Say("To look at and to listen to, in " + folder + ":");
            Weather(8, 8f);
            float Turn(float t) => 180f * MathHelper.SmoothStep(0f, 1f, MathHelper.Clamp((t - 40f) / 1.5f, 0f, 1f));
            List<Beat> walk = Walk(80f, 1f, 1.4f, Turn, 1f, true);
            var text = new StringBuilder("time s,rain at the head,rain to the right,rain to the left,left dB,right dB,low-pass Hz,looks towards degrees\r\n");
            for (int n = 0; n < walk.Count; n += 6)
            {
                Beat b = walk[n];
                text.Append(N(b.Time, "0.0")).Append(',').Append(N(b.Head, "0.000")).Append(',').Append(N(b.RainRight, "0.000")).Append(',').Append(N(b.RainLeft, "0.000")).Append(',')
                    .Append(N(Decibels(1 - b.Shift), "0.00")).Append(',').Append(N(Decibels(1 + b.Shift), "0.00")).Append(',').Append(N(b.Tone * 8000, "0")).Append(',').Append(N(b.Turn, "0")).Append("\r\n");
            }
            File.WriteAllText(Path.Combine(folder, "walk.csv"), text.ToString());
            Plot(Path.Combine(folder, "walk.png"), walk);
            Say("  walk.png and walk.csv: 80 s on foot; at 40 s the walker turns round.");
            for (int n = 0; n < walk.Count; n += 240)
                Say("    " + N(walk[n].Time, "0").PadLeft(2) + " s  rain left / here / right " + N(walk[n].RainLeft, "0.00") + " / " + N(walk[n].Head, "0.00") + " / " + N(walk[n].RainRight, "0.00") + "   left " + N(Decibels(1 - walk[n].Shift), "+0.0;-0.0") + " dB, right " + N(Decibels(1 + walk[n].Shift), "+0.0;-0.0") + " dB");

            // The twenty seconds before the turn in which it goes furthest from one side to the other.
            int from = 0;
            float widest = 0f;
            for (int at = 0; at + 1200 <= 2400; at += 60)
            {
                float low = 1f, high = -1f;
                for (int n = at; n < at + 1200; n++)
                {
                    low = Math.Min(low, walk[n].Shift);
                    high = Math.Max(high, walk[n].Shift);
                }
                if (high - low > widest)
                {
                    widest = high - low;
                    from = at;
                }
            }
            List<Beat> part = walk.GetRange(from, 1200);
            double was = Wave(Path.Combine(folder, "rain-today.wav"), part, 0f), now = Wave(Path.Combine(folder, "rain-new.wav"), part, 1f), twice = Wave(Path.Combine(folder, "rain-new-at-2.wav"), part, 2f);
            Say("  rain-today.wav, rain-new.wav, rain-new-at-2.wav: the local rain alone, seconds " + N(part[0].Time, "0") + " to " + N(part[0].Time + 20, "0") + " of the walk; against today's they are " + N(now - was, "+0.00;-0.00") + " and " + N(twice - was, "+0.00;-0.00") + " dB as loud.");
            Judge(Math.Abs(now - was) < 0.25, "the loudness of the whole is today's within a quarter of a dB, treble and all");
        }

        // The recording as the engine would send it out: the low-pass (its own recurrence, see SoundGuard), the level, the two sides.
        private static double Wave(string file, List<Beat> beats, float times)
        {
            const int rate = LocalWeatherSound.Rate;
            byte[] loop;
            using (var data = LocalWeatherSound.Recording())
            {
                loop = new byte[data.Length];
                data.Read(loop, 0, loop.Length);
            }
            int frames = beats.Count * rate / 60;
            var low = new float[2];
            var band = new float[2];
            double power = 0;
            using (var writer = new BinaryWriter(File.Create(file)))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + frames * 4);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)2);
                writer.Write(rate);
                writer.Write(rate * 4);
                writer.Write((short)4);
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(frames * 4);
                for (int n = 0; n < frames; n++)
                {
                    float at = n * 60f / rate;
                    Beat a = beats[(int)at], b = beats[Math.Min((int)at + 1, beats.Count - 1)];
                    float part = at - (int)at, shift = MathHelper.Lerp(a.Shift, b.Shift, part) * times, level = MathHelper.Lerp(a.Level, b.Level, part);
                    float f = SoundGuard.Frequency(8000f * (1f - (1f - a.Tone) * times), rate), q = SoundGuard.SafeOneOverQ(f, 1.4142f);
                    RainSides.Gains(shift, out float left, out float right);
                    for (int side = 0; side < 2; side++)
                    {
                        float x = BitConverter.ToInt16(loop, (n * 4 + side * 2) % loop.Length) / 32768f;
                        low[side] += f * band[side];
                        band[side] += f * (x - low[side] - q * band[side]);
                        float y = low[side] * level * (side == 0 ? left : right);
                        power += y * y;
                        writer.Write((short)MathHelper.Clamp(y * 32767f, -32767f, 32767f));
                    }
                }
            }
            return Decibels(power / frames / 2);
        }

        private static readonly System.Drawing.Color Ink = ColorTranslator.FromHtml("#191919"), Soft = ColorTranslator.FromHtml("#666666"), Grid = ColorTranslator.FromHtml("#e4e4e4");
        private static readonly System.Drawing.Color Blue = ColorTranslator.FromHtml("#257de0"), Orange = ColorTranslator.FromHtml("#f47230"), Aqua = ColorTranslator.FromHtml("#00b894");

        private static void Plot(string file, List<Beat> walk)
        {
            const int wide = 1400, tall = 900, from = 90, to = 1240;
            float last = walk[walk.Count - 1].Time;
            using (var picture = new Bitmap(wide, tall))
            using (var g = Graphics.FromImage(picture))
            using (var title = new Font("Segoe UI", 20f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var head = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var small = new Font("Segoe UI", 14f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var ink = new SolidBrush(Ink))
            using (var soft = new SolidBrush(Soft))
            using (var grid = new Pen(Grid, 1f))
            {
                g.Clear(System.Drawing.Color.White);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.DrawString("Sheets of rain passing a walker, and the balance of the rain sound (setting 1)", title, ink, 20, 14);
                g.DrawString("Made-up rain, wind 8 m/s from the walker's left. To the left and right: all the rain drawn within 60 m on that side, the nearer the more it counts. At 40 s the walker turns round: the wind then comes from the right.", small, soft, 20, 42);

                void Panel(int top, int high, string name, float least, float most, float step, string format, params (string Name, System.Drawing.Color Colour, Func<Beat, float> Value)[] lines)
                {
                    float Y(float v) => top + high * (most - v) / (most - least);
                    g.DrawString(name, head, ink, 20, top - 28);
                    for (float v = least; v <= most + 1e-4f; v += step)
                    {
                        g.DrawLine(grid, from, Y(v), to, Y(v));
                        g.DrawString(v.ToString(format, C), small, soft, 30, Y(v) - 9);
                    }
                    for (int t = 0; t <= last + 1; t += 10)
                        g.DrawString(t + " s", small, soft, from + (to - from) * t / last - 8, top + high + 4);
                    float turned = from + (to - from) * 40.75f / last;
                    using (var mark = new Pen(Soft, 1f) { DashStyle = DashStyle.Dash })
                        g.DrawLine(mark, turned, top, turned, top + high);
                    int at = 0;
                    foreach (var line in lines)
                    {
                        var points = new List<PointF>();
                        for (int n = 0; n < walk.Count; n += 5)
                            points.Add(new PointF(from + (to - from) * walk[n].Time / last, Y(line.Value(walk[n]))));
                        using (var pen = new Pen(line.Colour, 2f) { LineJoin = LineJoin.Round })
                        {
                            g.DrawLines(pen, points.ToArray());
                            g.DrawLine(pen, to + 16, top + 12 + at * 24, to + 40, top + 12 + at * 24);
                        }
                        g.DrawString(line.Name, small, ink, to + 46, top + 3 + at++ * 24);
                    }
                }

                Panel(105, 210, "How hard it rains, 0 to 1", 0f, 1f, 0.25f, "0.00", ("on the left", Blue, b => b.RainLeft), ("on the right", Orange, b => b.RainRight), ("at the head", Aqua, b => b.Head));
                Panel(385, 210, "The two sides of the local rain sound against today's, dB", -3f, 3f, 1f, "+0;-0;0", ("left side", Blue, b => (float)Decibels(1 - b.Shift)), ("right side", Orange, b => (float)Decibels(1 + b.Shift)));
                Panel(665, 180, "Low-pass on the local rain, kHz (lower: a sheet behind, less treble)", 5f, 9f, 1f, "0", ("cutoff", Blue, b => b.Tone * 8f));
                picture.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        // ---- the sound engine itself, silent -------------------------------------------------------------------------------

        // What LocalWeatherSound looks for on the game's audio.
#pragma warning disable 0414
        private sealed class Stand
        {
            public XAudio2 m_audioEngine;
            public VoiceSendDescriptor[] m_gameAudioVoiceDesc;
        }
#pragma warning restore 0414

        private static unsafe void Engine()
        {
            Say("The sound engine itself (a master at volume 0, so nothing is heard), with a bus as the game makes it:");
            foreach (int speakers in new[] { 2, 6, 8 })
            {
                using (var engine = new XAudio2(XAudio2Version.Version28))       // (the oldest that has the meter used below; the game's own takes the newest there is)
                using (var master = new MasteringVoice(engine, speakers, LocalWeatherSound.Rate))
                {
                    master.SetVolume(0f);
                    using (var bus = new SubmixVoice(engine, speakers, LocalWeatherSound.Rate))
                    using (var meter = new VolumeMeter(engine))
                    {
                        bus.SetEffectChain(new EffectDescriptor(meter, speakers));
                        var audio = new Stand { m_audioEngine = engine, m_gameAudioVoiceDesc = new[] { new VoiceSendDescriptor(bus) } };
                        var loop = new LocalWeatherSound.Loop("check", "RainLocal.wav", false);
                        long now = 0;
                        double[] Hear(float side)
                        {
                            loop.Side = side;
                            var sum = new double[speakers];
                            var levels = new float[speakers * 2];
                            var asked = new byte[20];
                            for (int n = 0; n < 120; n++)
                            {
                                loop.Update(audio, now += System.Diagnostics.Stopwatch.Frequency / 60, 1f, 1f / 60f, false, true, true);
                                System.Threading.Thread.Sleep(10);
                                if (n < 30)
                                    continue;
                                fixed (float* at = levels)
                                {
                                    // (Two addresses and a count, packed: SharpDX keeps the addresses to itself.)
                                    BitConverter.GetBytes((long)at).CopyTo(asked, 0);
                                    BitConverter.GetBytes((long)(at + speakers)).CopyTo(asked, 8);
                                    BitConverter.GetBytes(speakers).CopyTo(asked, 16);
                                    bus.GetEffectParameters(0, asked);
                                }
                                for (int s = 0; s < speakers; s++)
                                    sum[s] += levels[speakers + s] * levels[speakers + s];
                            }
                            return sum;
                        }

                        double[] plain = Hear(0f), right = Hear(0.35f), left = Hear(-0.35f), back = Hear(0f);
                        double Ratio(double[] a) => Decibels(a[1] / a[0]);
                        double all = 0, others = 0;
                        for (int s = 0; s < speakers; s++)
                        {
                            all += plain[s];
                            if (s > 1)
                                others = Math.Max(others, Math.Max(plain[s], Math.Max(left[s], right[s])));
                        }
                        Say("  " + speakers + " speakers: right against left " + N(Ratio(plain), "+0.0;-0.0") + " dB as recorded, " + N(Ratio(right), "+0.0;-0.0") + " moved right, " + N(Ratio(left), "+0.0;-0.0") + " moved left, " + N(Ratio(back), "+0.0;-0.0") + " put back; the other speakers " + (others <= all * 1e-9 ? "silent before and after" : N(Decibels(others / all), "0") + " dB"));
                        Judge(all > 0 && Math.Abs(Ratio(right) - Ratio(plain) - Between(0.35f)) < 0.8 && Math.Abs(Ratio(left) - Ratio(plain) + Between(0.35f)) < 0.8 && Math.Abs(Ratio(back) - Ratio(plain)) < 0.8,
                            "the shift comes out on front left and front right as asked");

                        if (speakers == 2)
                        {
                            const int times = 20000;
                            double Time(Func<int, float> side)
                            {
                                var watch = System.Diagnostics.Stopwatch.StartNew();
                                for (int n = 0; n < times; n++)
                                {
                                    loop.Side = side(n);
                                    loop.Update(audio, now, 1f, 1f / 60f, false, true, true);
                                }
                                return watch.Elapsed.TotalMilliseconds * 1000.0 / times;
                            }
                            Time(n => 0f);
                            double still = Time(n => 0f), moving = Time(n => (n & 1) == 0 ? 0.1f : 0.2f);
                            long before = GC.GetAllocatedBytesForCurrentThread();
                            for (int n = 0; n < times; n++)
                            {
                                loop.Side = (n & 1) == 0 ? 0.1f : 0.2f;
                                loop.Update(audio, now, 1f, 1f / 60f, false, true, true);
                            }
                            double made = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)times;
                            Say("  setting a voice: " + N(still, "0.00") + " us an update as today, " + N(moving, "0.00") + " us with its sides moved at every one; " + N(made, "0.0") + " bytes allocated.");
                        }

                        // The engine gone, the bus gone, another engine: no harm, and it starts again on what there is.
                        loop.Side = 0.3f;
                        loop.Stop();
                        loop.Update(new Stand(), now, 1f, 1f / 60f, false, true, true);
                        loop.Update(audio, now, 1f, 1f / 60f, false, true, true);       // (waits its ten seconds)
                        loop.Update(audio, now += 11 * System.Diagnostics.Stopwatch.Frequency, 1f, 1f / 60f, false, true, true);
                        Judge(LocalWeatherSound.Voices == 1, "stopped, no engine, and back again: one voice, no exception");
                        loop.Stop();
                        Judge(LocalWeatherSound.Voices == 0, "and none left behind");
                    }
                }
            }
        }
    }
}
