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
            public float Time, Head, RainRight, RainLeft, Right, Behind, Shift, Tone, Level, Turn;
        }

        internal static Vector3 _up, _north, _east;
        internal static Vector3D _ground;
        private static double _clock;
        internal static float _swell;
        private static long _ticks;      // the player's own time, as Stopwatch has it

        internal static void Weather(int scene, float wind)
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

        internal static void Pass(float dt, float speed = 1f)
        {
            _ticks += (long)(dt * System.Diagnostics.Stopwatch.Frequency);
            _clock += dt * speed;
            Conditions.HoldClock(_clock, 1.0);
            Gusts.Update(_east * _swell, _ground);
        }

        private static float Rain(Vector3D place) => Sky.RainAt(place, out float rate) ? rate : 0f;

        // One walk, sixty updates a second. turn(t): the way the walker looks, in degrees from north (across the wind, which comes from the west, their left).
        private static List<Beat> Walk(float seconds, float setting, float pace, Func<float, float> turn, float speed = 1f)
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
                if (n % 5 == 0)
                {
                    beat.RainRight = Rain(head + (Vector3D)(right * RainSides.Reach));
                    beat.RainLeft = Rain(head - (Vector3D)(right * RainSides.Reach));
                }
                else
                {
                    beat.RainRight = beats[n - 1].RainRight;
                    beat.RainLeft = beats[n - 1].RainLeft;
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
                Meets();
                Turning();
                Loud();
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

        private static void Meets()
        {
            Say("Agrees with the rain that is drawn (Sky.RainAt, 20 m to either side):");
            var random = new Random(5);
            int asked = 0, same = 0;
            double both = 0, own = 0, theirs = 0;
            for (int n = 0; n < 4000; n++)
            {
                if (n % 40 == 0)
                    Pass(7f);
                Vector3D head = _ground + (Vector3D)(_east * (float)(random.NextDouble() - 0.5) * 3000f + _north * (float)(random.NextDouble() - 0.5) * 3000f + _up * (float)random.NextDouble() * 40f);
                float angle = (float)(random.NextDouble() * Math.PI * 2);
                Vector3 right = _east * (float)Math.Cos(angle) + _north * (float)Math.Sin(angle);
                float a = Rain(head + (Vector3D)(right * RainSides.Reach)), b = Rain(head - (Vector3D)(right * RainSides.Reach));
                if (a + b < 0.05f || a > 0.99f || b > 0.99f || !Sky.SheetsAt(head, out float ripples, out Vector3 landing, out Vector3 up))
                    continue;
                float leans = (a - b) / (a + b), found = Vector3.Dot(RainSides.Lean(head + (Vector3D)landing, up, ripples), right);
                both += leans * found;
                own += found * found;
                theirs += leans * leans;
                if (Math.Abs(leans) < 0.1f)
                    continue;
                asked++;
                if (leans * found > 0f)
                    same++;
            }
            double alike = both / Math.Sqrt(own * theirs);
            Judge(asked > 300 && same > asked * 0.95 && alike > 0.8, "the side with more rain is the side found at " + same + " of " + asked + " places where they differ by a tenth or more; likeness " + N(alike, "0.00"));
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
            List<Beat> walk = Walk(80f, 1f, 1.4f, Turn);
            var text = new StringBuilder("time s,rain at the head,rain 20 m to the right,rain 20 m to the left,left dB,right dB,low-pass Hz,looks towards degrees\r\n");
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
                g.DrawString("Made-up rain, wind 8 m/s from the walker's left. At 40 s the walker turns round: the wind then comes from the right.", small, soft, 20, 42);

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

                Panel(105, 210, "How hard it rains, 0 to 1", 0f, 1f, 0.25f, "0.00", ("20 m left", Blue, b => b.RainLeft), ("20 m right", Orange, b => b.RainRight), ("at the head", Aqua, b => b.Head));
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
