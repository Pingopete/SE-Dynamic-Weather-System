using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;

namespace WeatherSurfaces
{
    // The four rows of the PERFORMANCE page about rain drops on glass together (DropSim.Size.cs): overlay-check.ps1 -Only drop-rows, with -Hardware on the card. (And the sizes of drops by set, with sizes in WS_DROP_ROWS.) The environment variable WS_DROP_ROWS
    // names some of the sheets alone (near, far, half, sets, fade, thin, numbers, moves, cost).
    // Panes in the open, 1, 3, 6 and 12 m off, all seen in one picture, and a long wall of windows that is looked along; every step from the same rain, a pixel for a pixel beside one another. In numbers: how much
    // of each set's glass is under water and how strongly it bends the view against full size, how much the picture changes from one frame to the next, and what each step takes of the card and the processor.
    internal static unsafe partial class OverlayCheck
    {
        private const string DropRows = "drop-rows";
        private static readonly float[] RowFar = { 0.846f, 5.73f, 10.15f, 2.55f };        // across the picture from the left: 1, 6, 12 and 3 m from the eye to the middle of each, straight ahead it is less
        private static readonly int[] RowShown = { 0, 3, 1, 2 };
        private static readonly string[] RowNames = { "1 m", "3 m", "6 m", "12 m" };
        private static readonly Vector3 RowEye = new Vector3(-15f, 5.5f, 4f);     // (the rain comes from this side)

        private sealed class Mix
        {
            public string Name;
            public int Maps, Far, Sets, Fade;
            public bool NearOnly;
            public float Finer, Near = 1f, Middle = 1f, Outer = 1f, Blend = 0.6f;      // (the sizes of drops by set, on the SURFACE page)
        }

        private static void SetRows(Mix mix)
        {
            WeatherState.PerfDropMaps = mix.Maps;
            WeatherState.PerfDropFar = mix.Far;
            WeatherState.PerfDropSets = mix.Sets;
            WeatherState.PerfDropFade = mix.Fade;
            WeatherState.RainDropNear = mix.Near;
            WeatherState.RainDropMiddle = mix.Middle;
            WeatherState.RainDropFar = mix.Outer;
            WeatherState.RainDropBlend = mix.Blend;
            DropSim.TestNearOnly = mix.NearOnly;
            DropSim.TestFiner = mix.Finer;
        }

        private static string LookAtDropRows(string stub, string settings, Overlay overlay, Overlay was_, List<IDisposable> held, string folder, bool hardware)
        {
            var said = new StringBuilder();
            Settings.Restore(settings);
            var was = new Mix { Maps = WeatherState.PerfDropMaps, Far = WeatherState.PerfDropFar, Sets = WeatherState.PerfDropSets, Fade = WeatherState.PerfDropFade, Near = WeatherState.RainDropNear, Middle = WeatherState.RainDropMiddle, Outer = WeatherState.RainDropFar, Blend = WeatherState.RainDropBlend };
            PixelShader usual = _psPane;
            string wanted = Environment.GetEnvironmentVariable("WS_DROP_ROWS") ?? "";
            Func<string, bool> asked = name => wanted == "" || wanted.Split(',').Contains(name);
            try
            {
                var panes = new List<Built>();
                for (int n = 1; n <= 2; n++)
                    panes.Add(new Built { Name = "row " + n, Entry = "PSPane", Profile = "ps_5_0", Macros = new[] { new SharpDX.Direct3D.ShaderMacro("STUB_ROW", n.ToString()) } });
                Compile(stub, panes);
                var views = new View[2];
                for (int n = 0; n < 2; n++)
                {
                    if (panes[n].Error != null) throw new InvalidOperationException(panes[n].Error);
                    _psPane = Keep(held, new PixelShader(_device, panes[n].Code));
                    View view = views[n] = new View { Surfaces = new Target[6], Lens = MathHelper.ToDegrees(2f * (float)Math.Atan(Math.Tan(MathHelper.ToRadians(n == 0 ? 80f : 90f) * 0.5) * Wide / 3840)) };
                    for (int k = 0; k < 6; k++)
                        view.Surfaces[k] = Keep(held, new Target(_device, Format.R32G32B32A32_Float));
                    // (On the processor the picture is the middle quarter of the one on the card: a pixel is as wide in the view as at 3840 x 2160.)
                    view.Depth = Keep(held, new Target(_device, Format.R32_Float));
                    Look(view, RowEye, RowEye + (n == 0 ? new Vector3(10f, 0f, 0f) : new Vector3(3f, 0f, -10f)));
                    DrawScene(view);
                }

                _rainEye = RowEye;
                Func<PerfPage.Control, int, string> name = (row, step) => row.Names[step];
                if (asked("numbers"))
                    Sheet(said, overlay, null, null, "numbers", 1f, new[] { 0, 3, 4, 5, 6 }.Select(s => new Mix { Name = name(PerfPage.DropMaps, s), Maps = s }).ToList());
                if (asked("near"))
                    Sheet(said, overlay, views, folder, "1 rain drop map size", 1f, Enumerable.Range(0, PerfPage.DropMaps.Last + 1).Select(s => new Mix { Name = name(PerfPage.DropMaps, s), Maps = s }).ToList());
                if (asked("far"))
                    Sheet(said, overlay, views, folder, "2 distant drop map size, near ones full", 1f, Enumerable.Range(0, PerfPage.DropFar.Last + 1).Select(s => new Mix { Name = name(PerfPage.DropFar, s), Far = s }).ToList());
                if (asked("half"))
                    Sheet(said, overlay, views, folder, "3 near ones at half, distant ones lower", 1f, new[] { 0, 4, 5, 6, 7 }.Select(s => new Mix { Name = "near half, distant " + name(PerfPage.DropFar, s), Maps = 3, Far = s }).ToList());
                if (asked("sets"))
                    Sheet(said, overlay, views, folder, "4 sets of drop maps", 1f, new List<Mix>
                    {
                        new Mix { Name = "3 sets" }, new Mix { Name = "2 sets, wider apart", Sets = 1 }, new Mix { Name = "2 sets, reaching less far", Sets = 1, NearOnly = true },
                        new Mix { Name = "1 set, wider", Sets = 2 }, new Mix { Name = "1 set, reaching less far", Sets = 2, NearOnly = true },
                    });
                if (asked("fade"))
                    Sheet(said, overlay, views, folder, "5 drops fade from", 1f, new[] { 0, 3, 5, 7, 8, 9 }.Select(s => new Mix { Name = "from " + name(PerfPage.DropFade, s), Fade = s }).ToList());
                if (asked("thin"))
                    Sheet(said, overlay, views, folder, "6 light rain", 0.3f, new List<Mix>
                    {
                        new Mix { Name = "full" }, new Mix { Name = "half", Maps = 3 }, new Mix { Name = "a third", Maps = 4 }, new Mix { Name = "a quarter", Maps = 5 }, new Mix { Name = "a sixth", Maps = 6 }, new Mix { Name = "half, distant an eighth", Maps = 3, Far = 7 },
                    });
                if (wanted.Contains("sizes"))
                {
                    // (As the owner plays: two sets, maps at two thirds. The first is as it was before there were these sliders, but that drops shrink over the last fifth of the near set in place of fading.)
                    Sheet(said, overlay, views, folder, "7 drop sizes, two sets", 1f, new List<Mix>
                    {
                        new Mix { Name = "as it was", Maps = 2, Sets = 1, Blend = 0.1f }, new Mix { Name = "blend 0.6", Maps = 2, Sets = 1 }, new Mix { Name = "near 2.5", Maps = 2, Sets = 1, Near = 2.5f }, new Mix { Name = "near 5", Maps = 2, Sets = 1, Near = 5f },
                        new Mix { Name = "near least", Maps = 2, Sets = 1, Near = 0.5f }, new Mix { Name = "far 2", Maps = 2, Sets = 1, Outer = 2f }, new Mix { Name = "from 5 m", Maps = 2, Sets = 1, Fade = 5 }, new Mix { Name = "from 5 m, far least", Maps = 2, Sets = 1, Fade = 5, Outer = 0.3f },
                    });
                    Sheet(said, overlay, views, folder, "8 drop sizes, three sets", 1f, new List<Mix>
                    {
                        new Mix { Name = "as it was", Blend = 0.1f }, new Mix { Name = "blend 0.6" }, new Mix { Name = "near 3", Near = 3f }, new Mix { Name = "middle least", Middle = 0.5f }, new Mix { Name = "middle 2", Middle = 2f }, new Mix { Name = "far least", Outer = 0.3f },
                    });
                }

                bool ok = !asked("moves") || Moves(said);
                if (asked("cost") && hardware)
                    Costs(said);
                if (asked("starts") && hardware)
                    Starts(said);
                if (asked("break"))
                    ok &= Breaks(said);
                if (wanted.Contains("film") && folder != null)
                    Film(said, overlay, views[1], folder);
                if (wanted.Contains("walk") && folder != null)
                    Walk(said, overlay, was_, views[0], folder);
                if (wanted.Contains("odd") && folder != null)
                {
                    _psPane = usual;
                    var own = new View { Surfaces = new Target[6], Lens = views[0].Lens, Depth = Keep(held, new Target(_device, Format.R32_Float)) };
                    for (int k = 0; k < 6; k++)
                        own.Surfaces[k] = Keep(held, new Target(_device, Format.R32G32B32A32_Float));
                    Look(own, new Vector3(-9.6f, 1.6f, 3.9f), new Vector3(-7.5f, 0f, 3.75f));
                    DrawScene(own);
                    Odd(said, overlay, views, own, folder);
                }
                if (asked("glass") && hardware)
                    GlassTimes(said, overlay, was_, views);
                said.AppendLine(ok ? "DROP ROWS PASSED" : "DROP ROWS FAILED");
                return said.ToString();
            }
            finally
            {
                _psPane = usual;
                SetRows(was);
                _rainEye = null;
            }
        }

        private static void Sheet(StringBuilder said, Overlay overlay, View[] views, string folder, string title, float falls, List<Mix> mixes)
        {
            var test = new Case { Falls = falls, Wet = falls, LandWet = 0.5f };
            SetWeather(test);
            MakeRecord(test);
            said.AppendLine().AppendLine(title + ":  (by set: pixels, times as large, its glass under water and the sum of its slopes against the first line's, % [sitting drops, running ones, trails]; then at 1, 3, 6, 12 m the spread of the picture's brightness, and what of that changes in a frame)");
            var rows = new List<byte[]>();
            var walls = new List<byte[]>();
            var first = new double[DropSim.Levels][];
            foreach (Mix mix in mixes)
            {
                DropSim.Reset();
                SetRows(mix);
                if (!Rain(falls, 14f)) throw new InvalidOperationException("The drop simulation failed.");
                said.Append("  " + mix.Name.PadRight(30) + DropSim.DropCount.ToString().PadLeft(7) + " drops  ");
                for (int level = 0; level < DropSim.Levels; level++)
                {
                    if (!DropSim.Here(level))
                    {
                        said.Append("        -          ");
                        continue;
                    }

                    double[] water = Water(level * 3);
                    if (first[level] == null) first[level] = water;
                    DropSim.Sheet sheet = DropSim.Main.Sheets[level];
                    said.Append((sheet.Resolution + " x" + N(sheet.Coarser, "0.00")).PadRight(12) + N(water[0] / first[level][0] * 100, "0") + " " + N(water[1] / first[level][1] * 100, "0") + " [" + N(water[2] / first[level][2] * 100, "0") + " " + N(water[4] / first[level][4] * 100, "0") + " " + N(water[6] / first[level][6] * 100, "0") + "]   ");
                }

                if (views == null)
                {
                    said.AppendLine();
                    continue;
                }

                byte[] shown = DrawOnly(overlay, test, views[0]), last = shown;
                rows.Add(shown);
                walls.Add(DrawOnly(overlay, test, views[1]));
                var moves = new double[4];
                const int Frames = 6;
                for (int n = 0; n < Frames; n++)
                {
                    Rain(falls, 1.01f / 60f);
                    byte[] next = DrawOnly(overlay, test, views[0]);
                    for (int k = 0; k < 4; k++)
                        moves[k] += Differs(last, next, k) / Frames;
                    last = next;
                }

                for (int k = 0; k < 4; k++)
                    said.Append(" " + N(Differs(shown, null, k), "0.0") + "/" + N(moves[k], "0.00"));
                said.AppendLine();
            }

            if (folder == null) return;
            int cutWide = Math.Min(900, Wide / 4 - 8), cutTall = 520;
            const int left = 190, head = 60;
            string safe = Path.Combine(folder, title.Replace(",", "").Replace(' ', '-'));
            using (var font = new Font("Segoe UI", 24f, FontStyle.Bold))
            {
                using (var sheet = new Bitmap(left + 4 * (cutWide + 8), head + rows.Count * (cutTall + 8), System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                using (Graphics graphics = Graphics.FromImage(sheet))
                {
                    graphics.Clear(System.Drawing.Color.FromArgb(24, 24, 24));
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    for (int k = 0; k < 4; k++)
                        graphics.DrawString("glass " + RowNames[k] + " away", font, Brushes.White, left + k * (cutWide + 8) + 10, 6);
                    for (int n = 0; n < rows.Count; n++)
                    {
                        int y = head + n * (cutTall + 8);
                        graphics.DrawString(mixes[n].Name, font, Brushes.White, new System.Drawing.RectangleF(4, y + 20, left - 8, cutTall));
                        using (Bitmap picture = PictureOf(rows[n]))
                            for (int k = 0; k < 4; k++)
                                graphics.DrawImage(picture, new System.Drawing.Rectangle(left + k * (cutWide + 8), y, cutWide, cutTall), CutOf(k, cutWide, cutTall), GraphicsUnit.Pixel);
                    }

                    sheet.Save(safe + "-close.png", System.Drawing.Imaging.ImageFormat.Png);
                }

                int wide = 1920, tall = 1080;
                using (var sheet = new Bitmap(wide * 2 + 8, (tall + 50) * ((walls.Count + 1) / 2), System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                using (Graphics graphics = Graphics.FromImage(sheet))
                {
                    graphics.Clear(System.Drawing.Color.FromArgb(24, 24, 24));
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    for (int n = 0; n < walls.Count; n++)
                    {
                        int x = n % 2 * (wide + 8), y = n / 2 * (tall + 50);
                        graphics.DrawString(title.Substring(2) + ": " + mixes[n].Name, font, Brushes.White, x + 8, y + 4);
                        using (Bitmap picture = PictureOf(walls[n]))
                            graphics.DrawImage(picture, new System.Drawing.Rectangle(x, y + 50, wide, tall), new System.Drawing.Rectangle(0, 0, Wide, Tall), GraphicsUnit.Pixel);
                    }

                    sheet.Save(safe + "-row-of-windows.png", System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }

        private static System.Drawing.Rectangle CutOf(int k, int wide, int tall)
        {
            return new System.Drawing.Rectangle((int)((RowShown[k] + 0.5f) * Wide / 4) - wide / 2, Tall / 2 - tall / 2, wide, Math.Min(tall, Tall / 2));
        }

        private static Bitmap PictureOf(byte[] shown)
        {
            var picture = new Bitmap(Wide, Tall, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            System.Drawing.Imaging.BitmapData into = picture.LockBits(new System.Drawing.Rectangle(0, 0, Wide, Tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, picture.PixelFormat);
            System.Runtime.InteropServices.Marshal.Copy(shown, 0, into.Scan0, shown.Length);
            picture.UnlockBits(into);
            return picture;
        }

        // How far a pane's picture is from another one, or (none given) how far each of its pixels is from those about it: green, of 255, the middle square.
        private static double Differs(byte[] one, byte[] other, int k)
        {
            System.Drawing.Rectangle cut = CutOf(k, Math.Min(900, Wide / 4 - 8), 520);
            double sum = 0;
            for (int y = cut.Y; y < cut.Bottom; y++)
                for (int x = cut.X; x < cut.Right; x++)
                {
                    int at = (y * Wide + x) * 4 + 1;
                    sum += other != null ? Math.Abs(one[at] - other[at]) : Math.Abs(one[at] - one[at + 24]);
                }

            return sum / cut.Width / cut.Height;
        }

        // ---- moved while it rains --------------------------------------------------------------------------------------------------

        // Every row moved in play, one after another and several at once, both ways: at every frame there has to be water on all glass up to where the drops end, each set begun before it is shown; no
        // set may keep maps or drops when it is done with; where the drops end may not jump; and back at the defaults the glass has to be as wet as before.
        private static bool Moves(StringBuilder said)
        {
            SetWeather(new Case { Falls = 1f });
            DropSim.Reset();
            SetRows(new Mix());
            Rain(1f, 10f);
            var before = new[] { Water(0), Water(3), Water(6) };
            var course = new[]
            {
                new Mix { Name = "defaults" }, new Mix { Name = "a third", Maps = 4 }, new Mix { Name = "a sixth", Maps = 6 }, new Mix { Name = "half, distant an eighth", Maps = 3, Far = 7 }, new Mix { Name = "2 sets", Sets = 1 },
                new Mix { Name = "1 set", Sets = 2 }, new Mix { Name = "defaults" }, new Mix { Name = "1 set, a sixth", Sets = 2, Maps = 6 }, new Mix { Name = "3 sets, from 3 m", Fade = 7 }, new Mix { Name = "2 sets, from 5 m", Sets = 1, Fade = 5 },
                new Mix { Name = "1 set, from 1 m", Sets = 2, Fade = 9 }, new Mix { Name = "2 sets, a quarter", Sets = 1, Maps = 5 }, new Mix { Name = "defaults" },
            };
            var numbers = new float[16];
            bool ok = true;
            said.AppendLine().AppendLine("the rows moved while it rains (sets at the end; the longest it took; the largest step of where drops end in a frame, m; most drops, and least and most of what the first set there is had under water at the frames after, %):");
            float ended = 15f;
            for (int n = 0; n < course.Length; n++)
            {
                SetRows(course[n]);
                DropSim.Plan plan = DropSim.PlanOf(course[n].Maps, course[n].Far, course[n].Sets, course[n].Fade);
                int settled = -1;
                float jump = 0f;
                string wrong = null;
                for (int frame = 0; frame < 260; frame++)
                {
                    Rain(1f, 1.01f / 60f);
                    DropSim.Fit(_device);
                    System.Threading.Thread.Sleep(8);
                    fixed (float* f = numbers) DropSim.Fill(f, f + 12);
                    if (frame > 0 || n > 0) jump = Math.Max(jump, Math.Abs(numbers[3] - ended));
                    ended = numbers[3];
                    float outermost = Math.Max(numbers[0], Math.Max(numbers[1], numbers[2]));
                    if (ended > outermost + 0.01f && ended > 15f + 0.01f || ended > outermost * 1.001f + 0.01f) wrong = wrong ?? "drops end at " + N(ended, "0.00") + " m, the sets at " + N(outermost, "0.00");
                    for (int level = 0; level < 3; level++)
                    {
                        DropSim.Sheet sheet = DropSim.Main.Sheets[level];
                        if (numbers[level] > 0f && (sheet.Maps == null || !DropSim.Here(level) || sheet.Steps < 6)) wrong = wrong ?? "set " + (level + 1) + " is shown and not ready";
                        if (DropSim.Here(level) != (sheet.Maps != null)) wrong = wrong ?? "set " + (level + 1) + " has drops and no maps, or maps and no drops";
                    }

                    bool there = Math.Abs(ended - plan.Ends) < 0.001f;
                    for (int level = 0; level < 3; level++)
                    {
                        DropSim.Sheet sheet = DropSim.Main.Sheets[level];
                        there &= plan.Use[level] ? sheet.Maps != null && sheet.Resolution == plan.Size[level] && sheet.Coarser == plan.Coarser[level] && sheet.Shown >= 1f : sheet.Maps == null;
                    }

                    if (there && settled < 0) settled = frame;
                }

                if (settled < 0) wrong = wrong ?? "not where it was set to after 260 frames";
                if (jump > 0.65f) wrong = wrong ?? "where the drops end jumped";
                ok &= wrong == null;
                var sets = new StringBuilder();
                for (int level = 0; level < 3; level++)
                    sets.Append(DropSim.Here(level) ? DropSim.Main.Sheets[level].Resolution + " x" + N(DropSim.Main.Sheets[level].Coarser, "0.00") + "  " : "-  ");
                said.AppendLine("  " + course[n].Name.PadRight(26) + sets.ToString().PadRight(42) + settled + " frames   " + N(jump, "0.00") + " m   " + DropSim.DropCount + " drops, end at " + N(ended, "0.0") + " m" + (wrong != null ? "   WRONG: " + wrong : ""));
            }

            Rain(1f, 14f);
            for (int level = 0; level < 3; level++)
            {
                double[] after = Water(level * 3);
                double wet = after[0] / before[level][0], steep = after[1] / before[level][1];
                bool right = wet > 0.85 && wet < 1.15 && steep > 0.8 && steep < 1.2;
                ok &= right;
                said.AppendLine("  back at the defaults, set " + (level + 1) + ": under water " + N(wet * 100, "0") + "%, its slopes " + N(steep * 100, "0") + "% of what they were" + (right ? "" : "   WRONG"));
            }

            return ok;
        }

        // ---- what each step takes ------------------------------------------------------------------------------------------------

        private static void Costs(StringBuilder said)
        {
            SetWeather(new Case { Falls = 1f });
            var mixes = new List<Mix>();
            for (int s = 0; s <= PerfPage.DropMaps.Last; s++) mixes.Add(new Mix { Name = "size " + PerfPage.DropMaps.Names[s], Maps = s });
            for (int s = 1; s <= PerfPage.DropFar.Last; s++) mixes.Add(new Mix { Name = "distant " + PerfPage.DropFar.Names[s], Far = s });
            foreach (int s in new[] { 0, 4, 5, 6, 7 }) mixes.Add(new Mix { Name = "near half, distant " + PerfPage.DropFar.Names[s], Maps = 3, Far = s });
            for (int s = 1; s <= PerfPage.DropSets.Last; s++) mixes.Add(new Mix { Name = PerfPage.DropSets.Names[s], Sets = s });
            for (int s = 1; s <= PerfPage.DropFade.Last; s++) mixes.Add(new Mix { Name = "fade from " + PerfPage.DropFade.Names[s], Fade = s });
            mixes.Add(new Mix { Name = "half, eighth, 2 sets, 5 m", Maps = 3, Far = 7, Sets = 1, Fade = 5 });

            // In play: from the defaults to each and back, a frame at a time, as the game does it.
            DropSim.Reset();
            SetRows(new Mix());
            Frames(60);
            using (var device = _device.QueryInterface<SharpDX.DXGI.Device3>()) device.Trim();
            long full = OnTheCard();
            said.AppendLine().AppendLine("the card's memory by Windows' own count for this process, windows' maps alone, MB less than at the defaults, after a move in play (as counted from their sizes); then heavy rain, a step of 1/60 s: the card, the whole of the processor's work (all threads) and how long the frame waits for it, ms:");
            foreach (Mix mix in mixes)
            {
                SetRows(mix);
                Frames(130);
                long real = full - OnTheCard();
                long meant = DropSim.PlanOf(0, 0, 0, 0).Bytes(3) - DropSim.PlanOf(mix.Maps, mix.Far, mix.Sets, mix.Fade).Bytes(3);
                Frames(120);
                var card = new List<double>();
                var waits = new List<double>();
                TimeSpan busy = Process.GetCurrentProcess().TotalProcessorTime;
                const int Goes = 150;
                for (int n = 0; n < Goes; n++)
                {
                    var watch = Stopwatch.StartNew();
                    Rain(1f, 2.001f / 60f);
                    waits.Add(watch.Elapsed.TotalMilliseconds / 2);
                }

                double work = (Process.GetCurrentProcess().TotalProcessorTime - busy).TotalMilliseconds / Goes / 2;
                for (int n = 0; n < 101; n++)
                    card.Add(Clock(1, () => Rain(1f, 2.001f / 60f)) / 2);
                card.Sort();
                waits.Sort();
                SetRows(new Mix());
                Frames(130);
                long back = full - OnTheCard();
                said.AppendLine("  " + mix.Name.PadRight(32) + N(real / 1048576.0, "0").PadLeft(4) + " (" + N(meant / 1048576.0, "0") + ")   back at the defaults " + N(back / 1048576.0, "0").PadLeft(3) + "    " + N(card[50], "0.000") + "   " + N(work, "0.00") + "   " + N(waits[Goes / 2], "0.00"));
            }
        }

        // The same for a start: nothing there, then the maps made at the setting straight away.
        private static void Starts(StringBuilder said)
        {
            SetWeather(new Case { Falls = 1f });
            said.AppendLine().AppendLine("what the windows' maps take of the card's memory by Windows' own count when the plugin starts at the setting, MB (as counted from their sizes):");
            foreach (Mix mix in new[] { new Mix { Name = "defaults" }, new Mix { Name = "half", Maps = 3 }, new Mix { Name = "a third", Maps = 4 }, new Mix { Name = "a sixth", Maps = 6 }, new Mix { Name = "distant an eighth", Far = 7 },
                new Mix { Name = "near half, distant a quarter", Maps = 3, Far = 5 }, new Mix { Name = "2 sets", Sets = 1 }, new Mix { Name = "1 set", Sets = 2 }, new Mix { Name = "fade from 4 m", Fade = 6 }, new Mix { Name = "defaults again" } })
            {
                // (Once through, so that all else it makes for itself is there before the count, and let go of again.)
                SetRows(mix);
                Frames(20);
                DropSim.Release();
                _device.ImmediateContext.ClearState();
                _device.ImmediateContext.Flush();
                using (var device = _device.QueryInterface<SharpDX.DXGI.Device3>()) device.Trim();
                System.Threading.Thread.Sleep(100);
                long none = OnTheCard();
                Frames(20);
                said.AppendLine("  " + mix.Name.PadRight(32) + N((OnTheCard() - none) / 1048576.0, "0").PadLeft(4) + " (" + N(DropSim.PlanOf(mix.Maps, mix.Far, mix.Sets, mix.Fade).Bytes(3) / 1048576.0, "0") + ")");
            }
        }

        private static void Frames(int count)
        {
            for (int n = 0; n < count; n++)
            {
                Rain(1f, 1.01f / 60f);
                DropSim.Fit(_device);
                System.Threading.Thread.Sleep(count > 100 ? 8 : 0);      // (what grows and shrinks goes by the clock)
            }
        }
    }
}
