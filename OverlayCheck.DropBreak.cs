using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // The same four rows treated badly (overlay-check.ps1 -Only drop-rows with WS_DROP_ROWS=break, film, glass): every setting of them checked in sums; then moved at random, several at once, before the last
    // move is done with, in rain, in the wind of a flight, past the glass at up to 40 m/s, while paused, and with the plugin loaded anew in between. At no frame may there be less water at any distance than both the
    // setting come from and the one gone to have there.
    internal static unsafe partial class OverlayCheck
    {
        // How much of the drops the overlay shows so far off, by its own sums (WS_Rain), and what of that comes from each set.
        private static float Shows(float* sets, float far, float[] of)
        {
            float* wide = sets + 12;
            float scale = wide[0], reaches = sets[0], begins = 0f;
            int set = 0, next = sets[1] > 0f ? 1 : 2;
            if (far >= sets[0]) { scale = wide[1]; reaches = sets[1]; begins = sets[0]; set = 1; next = 2; }
            if (far >= Math.Max(sets[0], sets[1])) { scale = wide[2]; reaches = sets[2]; set = 2; next = 3; }
            float inside = MathHelper.Clamp((reaches - far) / (0.2f * scale), 0f, 1f), close = MathHelper.Clamp((sets[3] - far) * sets[7], 0f, 1f);
            for (int n = 0; n < 3; n++) of[n] = 0f;
            if (inside <= 0f || close <= 0f)
                return 0f;
            float share = 1f;
            if (next < 3 && sets[next] > 0f)
            {
                share = MathHelper.Clamp((reaches - far) / Math.Max(Math.Min(wide[3] * reaches, reaches - begins), 1e-3f), 0f, 1f);
                inside = share >= 1f ? inside : MathHelper.Lerp(MathHelper.Clamp((sets[next] - far) / (0.2f * wide[next]), 0f, 1f), 1f, share);
                of[next] = (1f - share) * inside * close;
            }

            of[set] = share * inside * close;
            return inside * close;
        }

        private const int Fars = 298;
        private static float FarOf(int n) => 0.05f + n * 0.05f;

        private static float[] ShownBy(DropSim.Plan plan)
        {
            var sets = new float[16];
            for (int level = 0; level < 3; level++)
            {
                sets[level] = plan.Use[level] ? plan.HalfSide(level) : 0f;
                sets[12 + level] = DropSim.Scales[level] * plan.Square[level];
            }

            sets[15] = DropSim.Blends;
            sets[3] = plan.Ends;
            sets[7] = 1f / (plan.Ends - plan.Begins);
            var of = new float[3];
            var shown = new float[Fars];
            fixed (float* f = sets)
                for (int n = 0; n < Fars; n++) shown[n] = Shows(f, FarOf(n), of);
            return shown;
        }

        private static DropSim.Inputs Weather(Vector3 eye, float seconds, float level, Vector3 blows)
        {
            MatrixD inverse = MatrixD.Invert(_base);
            return new DropSim.Inputs
            {
                Grid = 102, Camera = eye, Seconds = seconds, Level = level, Amount = WeatherState.RainDropAmountNow, Size = WeatherState.DropSizeNow,
                Up = (Vector3)Vector3D.TransformNormal((Vector3D)Up, inverse), Air = (Vector3)Vector3D.TransformNormal((Vector3D)WeatherState.Air, inverse) + blows,
                Wander = WeatherState.RainWander, Vary = WeatherState.RainVary, Spread = WeatherState.RainSpread, SmallGrip = WeatherState.RainSmallGrip, Jag = WeatherState.RainJag, WipeSeconds = WeatherState.RainFrostSeconds,
                Fall = (Vector3)Vector3D.TransformNormal((Vector3D)WeatherState.FlowOf(Materials.Rain), inverse) + blows, Lee = WeatherState.RainLee, Even = true, Soaked = 2000f, Slip = 1f / Math.Max(WeatherState.RainFriction, 0.1f),
            };
        }

        // Every setting there is, in sums: that is all it takes, so tools\window-check.ps1 has it as well. How many there were.
        internal static int EverySetting(Action<string> wrong)
        {
            int all = 0;
            for (int maps = 0; maps <= PerfPage.DropMaps.Last; maps++)
                for (int far = 0; far <= PerfPage.DropFar.Last; far++)
                    for (int sets = 0; sets <= PerfPage.DropSets.Last; sets++)
                        for (int fade = 0; fade <= PerfPage.DropFade.Last; fade++, all++)
                        {
                            DropSim.Plan plan = DropSim.PlanOf(maps, far, sets, fade);
                            string name = "setting " + maps + far + sets + fade + ": ";
                            int count = plan.Use.Count(use => use);
                            if (count < 1 || count > 3 - sets) wrong(name + count + " sets");
                            for (int level = 0; level < 3; level++)
                                if (plan.Use[level] && (plan.Size[level] > DropSim.SizeAt(DropSim.Resolution, maps) || plan.Size[level] < 384 || plan.Size[level] % 4 != 0)) wrong(name + "size " + plan.Size[level]);
                            if (plan.Ends > plan.HalfSide(plan.Last) + 0.001f || plan.Begins >= plan.Ends * 0.85f || plan.Ends - plan.Begins < 0.6f) wrong(name + "from " + plan.Begins + " to " + plan.Ends);
                            float[] shown = ShownBy(plan);
                            for (int n = 0; n < Fars; n++)
                            {
                                float close = MathHelper.Clamp((plan.Ends - FarOf(n)) / (plan.Ends - plan.Begins), 0f, 1f);
                                if (n > 0 && shown[n - 1] - shown[n] > 0.13f || n > 0 && shown[n] > shown[n - 1] + 0.001f) { wrong(name + "an edge at " + N(FarOf(n), "0.00") + " m, " + N(shown[n - 1], "0.00") + " to " + N(shown[n], "0.00")); break; }
                                if (shown[n] < close - 0.35f) { wrong(name + "dry at " + N(FarOf(n), "0.00") + " m"); break; }
                            }

                            if (DropSim.BytesAt(maps, far, sets, fade) > DropSim.BytesAt(0)) wrong(name + "takes more than the defaults");
                        }

            return all;
        }

        private static bool Breaks(StringBuilder said)
        {
            bool ok = true;
            var wrongs = new List<string>();
            Action<string> wrong = what => { ok = false; if (wrongs.Count < 40) wrongs.Add(what); };

            int all = EverySetting(wrong);

            // Moved at random.
            SetWeather(new Case { Falls = 1f });
            var numbers = new float[16];
            var of = new float[3];
            int seed = 1;
            int.TryParse(Environment.GetEnvironmentVariable("WS_SEED") ?? "1", out seed);
            var dice = new Random(seed);
            DropSim.Reset();
            var mix = new Mix();
            SetRows(mix);
            Vector3 eye = RowEye;
            var floor = new List<float[]> { ShownBy(DropSim.PlanOf(0, 0, 0, 0)) };
            var last = new float[Fars];
            var lastOf = new float[Fars * 3];
            float pop = 0f, turn = 0f, end = -1f, jump = 0f, driest = 0f;
            int goes = 140, frames = 0, paused = 0, reloads = 0, settledAll = 0, longest = 0, since = 0;
            for (int go = 0; go < goes; go++)
            {
                int kind = dice.Next(6);        // 0 to 2 standing, 3 a flight (the glass goes with the camera), 4 past the glass, 5 paused
                bool still = kind == 5;
                Vector3 pace = kind == 4 ? new Vector3((float)dice.NextDouble() - 0.5f, 0f, (float)dice.NextDouble() - 0.5f) * 57f : Vector3.Zero, blows = kind == 3 ? new Vector3(-20f - 90f * (float)dice.NextDouble(), 0f, 0f) : Vector3.Zero;
                string name = "move " + go + " (" + new[] { "standing", "standing", "standing", "flying", "passing", "paused" }[kind] + ")";
                if (dice.Next(14) == 0)
                {
                    DropSim.Reset();
                    reloads++;
                    since = 0;
                    name += ", loaded anew";
                    end = -1f;
                    floor.Clear();
                }

                for (int rows = dice.Next(3) + 1; rows > 0; rows--)
                    switch (dice.Next(6))
                    {
                        case 4: mix.Near = 0.5f + 4.5f * (float)Math.Pow(dice.NextDouble(), 2.0); break;
                        case 5: mix.Middle = 0.5f + 2.5f * (float)dice.NextDouble(); mix.Outer = 0.3f + 1.7f * (float)dice.NextDouble(); break;
                        case 0: mix.Maps = dice.Next(PerfPage.DropMaps.Last + 1); break;
                        case 1: mix.Far = dice.Next(PerfPage.DropFar.Last + 1); break;
                        case 2: mix.Sets = dice.Next(PerfPage.DropSets.Last + 1); break;
                        default: mix.Fade = dice.Next(PerfPage.DropFade.Last + 1); break;
                    }

                SetRows(mix);
                name += " to " + mix.Maps + mix.Far + mix.Sets + mix.Fade;
                DropSim.Plan plan = DropSim.PlanOf(mix.Maps, mix.Far, mix.Sets, mix.Fade, mix.Near, mix.Middle, mix.Outer);
                floor.Add(ShownBy(plan));
                bool whole = go % 4 == 3 || go == goes - 1;
                int run = whole ? 170 : 1 + dice.Next(45), settled = -1;
                if (still) paused++;
                for (int frame = 0; frame < run; frame++, frames++)
                {
                    eye += pace / 60f;
                    var input = Weather(eye, still ? 0f : 1f / 60f, 1f, blows);
                    if ((!still || DropSim.Main.Maps == null || DropSim.Sharpening) && !DropSim.Step(DropSim.Main, _device, ref input)) { wrong(name + ": the drops stopped: " + Faults.GlassDrops.Message); break; }
                    if (go % 3 == 0 && !still && !DropSim.Step(DropSim.Visor, _device, ref input)) { wrong(name + ": the visor's drops stopped: " + Faults.VisorDrops.Message); break; }
                    if (!still || DropSim.Sharpening) since++;
                    DropSim.Fit(_device);
                    System.Threading.Thread.Sleep(6);
                    fixed (float* f = numbers)
                    {
                        DropSim.Fill(f, f + 12);
                        for (int n = 0; n < Fars; n++)
                        {
                            float now = Shows(f, FarOf(n), of), least = 1f;
                            foreach (float[] one in floor) least = Math.Min(least, one[n]);
                            if (now < least - driest)
                            {
                                driest = least - now;
                                if (driest > 0.1f) wrong(name + ", frame " + frame + ": too dry at " + N(FarOf(n), "0.00") + " m: " + N(now, "0.00") + " and not " + N(least, "0.00") + " (sets to " + N(f[0], "0.00") + ", " + N(f[1], "0.00") + ", " + N(f[2], "0.00") + ", end " + N(f[3], "0.00") + ")");
                            }

                            if (end >= 0f) pop = Math.Max(pop, Math.Abs(now - last[n]));
                            last[n] = now;
                            for (int k = 0; k < 3; k++)
                            {
                                if (end >= 0f) turn = Math.Max(turn, Math.Abs(of[k] - lastOf[n * 3 + k]));
                                lastOf[n * 3 + k] = of[k];
                            }
                        }
                    }

                    if (end >= 0f) jump = Math.Max(jump, Math.Abs(numbers[3] - end));
                    end = numbers[3];
                    bool there = Math.Abs(end - plan.Ends) < 0.001f;
                    for (int level = 0; level < 3; level++)
                    {
                        DropSim.Sheet sheet = DropSim.Main.Sheets[level];
                        if (DropSim.Here(level) != (sheet.Maps != null)) wrong(name + ": set " + (level + 1) + " has drops and no maps, or maps and no drops");
                        // (After a start every map begins in its turn, one a step, as it did before there were rows; while the game is paused none does.)
                        if (numbers[level] > 0f && since >= 12)
                            for (int axis = 0; axis < 3; axis++)
                                if (DropSim.Main.Planes[level * 3 + axis]?.Placed != true) wrong(name + ", frame " + frame + ": set " + (level + 1) + " is shown and one of its maps has not begun");
                        there &= plan.Use[level] ? sheet.Maps != null && sheet.Resolution == plan.Size[level] && sheet.Coarser == plan.Coarser[level] && sheet.Square == plan.Square[level] && sheet.Shown >= 1f : sheet.Maps == null;
                    }

                    if (there && settled < 0) settled = frame;
                }

                if (settled >= 0)
                {
                    settledAll++;
                    longest = Math.Max(longest, settled);
                    floor.Clear();
                    floor.Add(ShownBy(plan));
                }
                else if (whole)
                    wrong(name + ": not where it was set to after " + run + " frames");
            }

            said.AppendLine().AppendLine("moved badly (seed " + seed + "): " + all + " settings looked at; " + goes + " moves in " + frames + " frames, " + paused + " of them paused, " + reloads + " loaded anew; at the most " + longest + " frames to get there; the driest any distance was against the settings on either side "
                + N(driest, "0.00") + ", the most that changed anywhere in a frame " + N(pop, "0.00") + " (of one set " + N(turn, "0.00") + "), the end of the drops " + N(jump, "0.00") + " m");

            // What is on the glass after all that, against the same setting from a fresh start.
            for (int go = 0; go < 6; go++)
            {
                if (go > 0) mix = new Mix { Maps = dice.Next(7), Far = dice.Next(8), Sets = dice.Next(3), Fade = dice.Next(10) };
                var wet = new double[2, 3];
                for (int fresh = 0; fresh < 2; fresh++)
                {
                    if (fresh == 1) DropSim.Reset();
                    SetRows(mix);
                    for (int n = 0; n < 130; n++)
                    {
                        Rain(1f, 1.01f / 60f);
                        DropSim.Fit(_device);
                        System.Threading.Thread.Sleep(8);
                    }

                    Rain(1f, 12f);
                    for (int level = 0; level < 3; level++)
                        wet[fresh, level] = DropSim.Here(level) ? Water(level * 3)[0] : 0;
                }

                said.Append("  setting " + mix.Maps + mix.Far + mix.Sets + mix.Fade + ", 14 s later, water against a fresh start, %:");
                for (int level = 0; level < 3; level++)
                {
                    if (wet[0, level] == 0 && wet[1, level] == 0) { said.Append("  -"); continue; }
                    double against = wet[0, level] / wet[1, level];
                    said.Append("  " + N(against * 100, "0"));
                    if (!(against > 0.7 && against < 1.4)) wrong("setting " + mix.Maps + mix.Far + mix.Sets + mix.Fade + ": set " + (level + 1) + " holds " + N(against, "0.00") + " of what a fresh start does");
                }

                said.AppendLine();
            }

            foreach (string one in wrongs) said.AppendLine("  WRONG: " + one);
            return ok;
        }

        // A move seen frame by frame down the row of windows, side by side.
        private static void Film(StringBuilder said, Overlay overlay, View view, string folder)
        {
            var test = new Case { Falls = 1f, Wet = 1f, LandWet = 0.5f };
            SetWeather(test);
            MakeRecord(test);
            foreach (var one in new[]
            {
                new { Name = "2 sets to 3", From = new Mix { Sets = 1 }, To = new Mix() }, new { Name = "3 sets to 2", From = new Mix(), To = new Mix { Sets = 1 } }, new { Name = "3 sets to 1", From = new Mix(), To = new Mix { Sets = 2 } }, new { Name = "1 set to 3", From = new Mix { Sets = 2 }, To = new Mix() },
                new { Name = "full to a sixth", From = new Mix(), To = new Mix { Maps = 6 } }, new { Name = "from 10 m to 1 m", From = new Mix(), To = new Mix { Fade = 9 } },
            })
            {
                DropSim.Reset();
                SetRows(one.From);
                Rain(1f, 8f);
                for (int n = 0; n < 20; n++) { Rain(1f, 1.01f / 60f); DropSim.Fit(_device); }
                SetRows(one.To);
                using (var sheet = new Bitmap(3 * 1240, 4 * 740, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                using (Graphics graphics = Graphics.FromImage(sheet))
                using (var font = new Font("Segoe UI", 20f))
                {
                    for (int shot = 0, frame = 0; shot < 12; shot++)
                    {
                        using (Bitmap picture = PictureOf(DrawOnly(overlay, test, view)))
                            graphics.DrawImage(picture, new System.Drawing.Rectangle(shot % 3 * 1240, shot / 3 * 740 + 36, 1236, 700), new System.Drawing.Rectangle((int)(Wide * 0.38), (int)(Tall * 0.05), (int)(Wide * 0.5), (int)(Wide * 0.5 * 700 / 1236)), GraphicsUnit.Pixel);
                        graphics.DrawString(one.Name + ", frame " + frame, font, Brushes.White, shot % 3 * 1240 + 4, shot / 3 * 740 + 1);
                        for (int n = 0; n < (shot == 0 ? 16 : 5); n++, frame++) { Rain(1f, 1.01f / 60f); DropSim.Fit(_device); System.Threading.Thread.Sleep(10); }
                    }

                    sheet.Save(Path.Combine(folder, "film-" + one.Name.Replace(' ', '-') + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            said.AppendLine().AppendLine("films drawn");
        }

        // Walking up to the row of windows, from 10 m to 1 m in nine seconds (always by the same share of what is left, so that the glass grows evenly in the picture) and a second standing there; the middle half of a
        // 3840 x 2160 picture at half its size, 60 a second, one film for each of WS_WALK: name:near:blend, "was" for the overlay compared with. Pictures at full size on the way, and in numbers how much the picture changes in
        // a frame. WS_WALK_WAY = back: away from them; in: 3 m to 0.4 m.
        private static void Walk(StringBuilder said, Overlay overlay, Overlay was, View view, string folder)
        {
            var plain = System.Globalization.CultureInfo.InvariantCulture;
            var test = new Case { Falls = 1f, Wet = 1f, LandWet = 0.5f };
            SetWeather(test);
            MakeRecord(test);
            string way = Environment.GetEnvironmentVariable("WS_WALK_WAY") ?? "";
            float from = way == "in" ? 3f : 10f, to = way == "in" ? 0.4f : 1f;
            const int Goes = 540, Frames = 600;
            Func<int, float> off = frame =>
            {
                float share = Math.Min(1f, frame / (float)Goes);
                return from * (float)Math.Pow(to / from, way == "back" ? 1f - share : share);
            };
            foreach (string one in (Environment.GetEnvironmentVariable("WS_WALK") ?? "was:1:0.1,new:1:0.6,new:2.5:0.6").Split(','))
            {
                string[] parts = one.Split(':');
                bool before = parts[0] == "was" && was != null;
                SetWeather(test);
                DropSim.Reset();
                SetRows(new Mix { Maps = 2, Sets = 1, Near = float.Parse(parts[1], plain), Blend = float.Parse(parts[2], plain) });
                Func<int, Vector3> eye = frame => new Vector3(-13.6f - off(frame), 5.5f, -5.75f);
                _rainEye = eye(0);
                if (!Rain(1f, 14f)) throw new InvalidOperationException("The drop simulation failed.");
                string name = Path.Combine(folder, "walk" + way + "-" + parts[0] + "-near" + parts[1] + "-blend" + parts[2]);
                var changes = new List<string>();
                byte[] last = null, small = new byte[960 * 1080 * 4];
                var shots = new List<float>(new[] { 10f, 7f, 5f, 4f, 3f, 2.5f, 2.2f, 2f, 1.9f, 1.8f, 1.7f, 1.6f, 1.5f, 1.4f, 1.2f, 1.01f, 0.8f, 0.6f, 0.42f });
                shots.RemoveAll(m => m > from || m < to);
                if (way == "back") shots.Reverse();
                var start = new ProcessStartInfo("ffmpeg", "-y -v error -f rawvideo -pix_fmt bgra -s 960x1080 -r 60 -i - -c:v libx264 -preset medium -crf 8 -pix_fmt yuv420p \"" + name + ".mp4\"") { UseShellExecute = false, RedirectStandardInput = true };
                using (Process film = Process.Start(start))
                {
                    for (int frame = 0; frame < Frames; frame++)
                    {
                        _rainEye = eye(frame);
                        Rain(1f, 1.01f / 60f);
                        DropSim.Fit(_device);
                        Look(view, eye(frame), eye(frame) + new Vector3(10f, 0f, 0f));
                        DrawScene(view);
                        byte[] shown = DrawOnly(before ? was : overlay, test, view);
                        System.Threading.Tasks.Parallel.For(0, 1080, y =>
                        {
                            for (int x = 0; x < 960; x++)
                                for (int c = 0; c < 4; c++)
                                {
                                    int at = (y * 2 * Wide + Wide / 4 + x * 2) * 4 + c;
                                    small[(y * 960 + x) * 4 + c] = (byte)((shown[at] + shown[at + 4] + shown[at + Wide * 4] + shown[at + Wide * 4 + 4] + 2) / 4);
                                }
                        });
                        film.StandardInput.BaseStream.Write(small, 0, small.Length);
                        if (last != null)
                        {
                            double sum = 0, light = 0;
                            for (int n = 1; n < small.Length; n += 4) { sum += Math.Abs(small[n] - last[n]); light += small[n]; }
                            changes.Add(frame + "\t" + off(frame).ToString("0.000", plain) + "\t" + (sum / (960 * 1080)).ToString("0.000", plain) + "\t" + (light / (960 * 1080)).ToString("0.00", plain));
                        }

                        last = (byte[])small.Clone();
                        if (shots.Count > 0 && (way == "back" ? off(frame) >= shots[0] - 0.001f : off(frame) <= shots[0] + 0.001f))
                        {
                            using (Bitmap picture = PictureOf(shown))
                                picture.Save(name + "-at" + shots[0].ToString("0.00", plain) + "m.png", System.Drawing.Imaging.ImageFormat.Png);
                            shots.RemoveAt(0);
                        }
                    }

                    film.StandardInput.Close();
                    film.WaitForExit();
                }

                File.WriteAllLines(name + ".tsv", changes);
                said.AppendLine("  walked: " + one);
            }

            _rainEye = RowEye;
            Look(view, RowEye, RowEye + new Vector3(10f, 0f, 0f));
            DrawScene(view);
        }

        // Three ways the glass can be other than upright in steady rain, at some of the steps: the wind of a flight, eight seconds after the rain has stopped, and the slanted pane of the cabin. And how much changes from one frame to the next.
        private static void Odd(StringBuilder said, Overlay overlay, View[] views, View own, string folder)
        {
            var mixes = new[] { new Mix { Name = "full" }, new Mix { Name = "half", Maps = 3 }, new Mix { Name = "a quarter", Maps = 5 }, new Mix { Name = "a sixth, distant an eighth", Maps = 6, Far = 7 }, new Mix { Name = "2 sets", Sets = 1 }, new Mix { Name = "1 set", Sets = 2 } };
            said.AppendLine().AppendLine("in the wind of a flight, after rain, on a slanted pane (under water and slopes against full, % by set; what changes in a frame):");
            foreach (string scene in new[] { "flying at 60 m a second", "8 seconds after the rain", "slanted pane" })
            {
                View view = scene[0] == 's' ? own : views[0];
                var test = new Case { Falls = 1f, Wet = 1f, LandWet = 0.5f };
                SetWeather(test);
                MakeRecord(test);
                Vector3 blows = scene[0] == 'f' ? new Vector3(20f, 15f, 54f) : Vector3.Zero;
                _rainEye = view.Eye;
                var first = new double[3][];
                using (var sheet = new Bitmap(2 * 1910, 3 * 1050, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                using (Graphics graphics = Graphics.FromImage(sheet))
                using (var font = new Font("Segoe UI", 22f))
                {
                    int n = 0;
                    foreach (Mix mix in mixes)
                    {
                        DropSim.Reset();
                        SetRows(mix);
                        Rain(1f, 10f);
                        for (int k = 0; k < (scene[0] == 's' ? 0 : scene[0] == 'f' ? 240 : 480); k++)
                        {
                            var input = Weather(view.Eye, 1f / 60f, scene[0] == 'f' ? 1f : 0f, blows);
                            DropSim.Step(DropSim.Main, _device, ref input);
                        }

                        byte[] shown = DrawOnly(overlay, test, view), next;
                        said.Append("  " + (scene + ", " + mix.Name).PadRight(56));
                        for (int level = 0; level < 3; level++)
                        {
                            if (!DropSim.Here(level)) { said.Append("    -      "); continue; }
                            var water = new double[2];
                            for (int axis = 0; axis < 3; axis++)
                            {
                                double[] one = Water(level * 3 + axis);
                                water[0] += one[0];
                                water[1] += one[1];
                            }

                            if (first[level] == null)
                            {
                                first[level] = water;
                                said.Append("(" + N(water[0] * 100, "0.00") + "%)");
                            }
                            said.Append((N(water[0] / first[level][0] * 100, "0") + " " + N(water[1] / first[level][1] * 100, "0")).PadLeft(8) + "   ");
                        }

                        var after = Weather(view.Eye, 1f / 60f, scene[0] == '8' ? 0f : 1f, blows);
                        DropSim.Step(DropSim.Main, _device, ref after);
                        next = DrawOnly(overlay, test, view);
                        for (int k = 0; k < 4; k++) said.Append(" " + N(Differs(shown, next, k), "0.00"));
                        said.AppendLine();
                        int x = n % 2 * 1910, y = n++ / 2 * 1050;
                        using (Bitmap picture = PictureOf(shown))
                            if (view == own)
                                graphics.DrawImage(picture, new System.Drawing.Rectangle(x, y + 44, 1904, 1000), new System.Drawing.Rectangle(Wide / 2 - 952, Tall / 2 - 500, 1904, 1000), GraphicsUnit.Pixel);
                            else
                                for (int k = 0; k < 4; k++)
                                    graphics.DrawImage(picture, new System.Drawing.Rectangle(x + k % 2 * 954, y + 44 + k / 2 * 502, 950, 498), CutOf(k, 950, 498), GraphicsUnit.Pixel);
                        graphics.DrawString(scene + ": " + mix.Name + (view == own ? "" : " (1, 3, 6, 12 m)"), font, Brushes.White, x + 4, y + 2);
                    }

                    sheet.Save(Path.Combine(folder, "odd-" + scene.Replace(' ', '-') + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            _rainEye = RowEye;
        }

        // What reading the maps takes of the card in the picture: the glass pass of a long wall of windows and of the four panes, whole pictures of them, by this overlay and the one compared with.
        private static void GlassTimes(StringBuilder said, Overlay now, Overlay was, View[] views)
        {
            var test = new Case { Falls = 1f, Wet = 1f, LandWet = 0.5f };
            SetWeather(test);
            MakeRecord(test);
            said.AppendLine().AppendLine("the glass in the picture on the card, " + Wide + " x " + Tall + ", ms (four panes; row of windows; blocks in the rain):");
            foreach (Mix mix in new[] { new Mix { Name = "defaults" }, new Mix { Name = "half", Maps = 3 }, new Mix { Name = "a third", Maps = 4 }, new Mix { Name = "a sixth", Maps = 6 }, new Mix { Name = "near full, distant an eighth", Far = 7 }, new Mix { Name = "2 sets", Sets = 1 }, new Mix { Name = "1 set", Sets = 2 }, new Mix { Name = "fade from 1 m", Fade = 9 } })
            {
                DropSim.Reset();
                SetRows(mix);
                Rain(1f, 6f);
                said.Append("  " + mix.Name.PadRight(30));
                foreach (Overlay overlay in mix.Name == "defaults" && was != null ? new[] { now, was } : new[] { now })
                {
                    foreach (var part in new[] { new { View = views[0], Kind = 3 }, new { View = views[1], Kind = 3 }, new { View = views[1], Kind = 0 } })
                    {
                        Give(_frameBuffer, MakeFrameConstants(test, part.View));
                        Give(_extraBuffer, MakeConstants(test, part.View));
                        var takes = new List<double>();
                        Pass(overlay.Parts[part.Kind], part.Kind == 3 ? _glass : _made);
                        for (int n = 0; n < 6; n++) _context.PixelShader.SetShaderResource(n, part.View.Surfaces[n].From);
                        if (part.Kind == 3)
                        {
                            _context.PixelShader.SetShaderResource(18, _lit.From);
                            _context.PixelShader.SetShaderResource(21, part.View.Depth.From);
                        }

                        Reads(overlay, test);
                        for (int go = 0; go < 15; go++)
                            takes.Add(Clock(20, () => _context.Draw(3, 0)));
                        _context.ClearState();
                        takes.Sort();
                        said.Append("  " + N(takes[2], "0.000"));
                    }

                    if (overlay == now && mix.Name == "defaults" && was != null) said.Append("   (the one compared with:");
                }

                said.AppendLine(mix.Name == "defaults" && was != null ? ")" : "");
            }
        }
    }
}
