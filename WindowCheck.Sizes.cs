using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using VRageMath;

namespace WeatherSurfaces
{
    // The size of drops by set (SURFACE, Near, Middle and Far drop size; DropSim.PlanOf): what every place of the sliders comes to in sums, and how many drops there are and how long a step of them takes at the ends.
    internal static partial class WindowCheck
    {
        private static void Sizes()
        {
            Say("The size of drops by set:");
            int maps = PerfPage.DropMaps.Last, fades = PerfPage.DropFade.Last;
            var wrong = new List<string>();
            int plans = 0;
            float[] places = { 0.3f, 0.5f, 0.7f, 0.9f, 1f, 1.3f, 2f, 3f, 5f };
            for (int map = 0; map <= maps; map++)
                for (int far = 0; far <= PerfPage.DropFar.Last; far++)
                    for (int sets = 0; sets < 3; sets++)
                        for (int fade = 0; fade <= fades; fade++)
                        {
                            DropSim.Plan own = DropSim.PlanOf(map, far, sets, fade);
                            for (int row = 0; row < 3; row++)
                            {
                                int level = own.LevelOf(row);
                                if (level < 0) continue;
                                float before = 0f;
                                foreach (float by in places)
                                {
                                    DropSim.Plan plan = DropSim.PlanOf(map, far, sets, fade, row == 0 ? by : 1f, row == 1 ? by : 1f, row == 2 ? by : 1f);
                                    plans++;
                                    string name = map + " " + far + " " + sets + " " + fade + ", row " + row + " at " + N(by);
                                    // Never smaller for a slider further up, nor on the wrong side of 1; the other sets as they were; no more glass, in the drops' lengths, than the outer of two sets has had; and that no wider than the drops need.
                                    if (plan.Times[level] < before || (plan.Times[level] - 1f) * (by - 1f) < 0f || by == 1f && !plan.Like(own)) wrong.Add(name + ": " + N(plan.Times[level]));
                                    if (Math.Abs(plan.Times[level] - by) > Math.Abs(by - 1f) + 1e-4f) wrong.Add(name + ": past what is set");
                                    for (int other = 0; other < 3; other++)
                                        if (other != level && plan.Coarser[other] != own.Coarser[other]) wrong.Add(name + ": moves set " + other);
                                    float glass = plan.Square[level] / plan.Coarser[level];
                                    if (glass > 1f / 0.6f + 0.001f || glass < 0.199f) wrong.Add(name + ": a square of " + N(glass));
                                    if (plan.Square[level] > 1f || plan.HalfSide(plan.Last) < plan.Ends - 0.001f) wrong.Add(name + ": the square ends before the drops");
                                    before = plan.Times[level];
                                }
                            }
                        }

            Judge(wrong.Count == 0, plans + " places of the sliders, each with every step of the other rows" + (wrong.Count == 0 ? "" : ": " + wrong.Count + " wrong, " + string.Join("; ", wrong.Take(6))));

            // What the overlay shows of the sets at every distance, by its own sums: nowhere an edge, nowhere dry.
            float blend = WeatherState.RainDropBlend;
            var edges = new List<string>();
            int looked = 0;
            foreach (float one in new[] { 0.1f, 0.35f, 0.6f, 0.95f })
            {
                WeatherState.RainDropBlend = one;
                looked += OverlayCheck.EverySetting(what => edges.Add("blend " + N(one) + ", " + what));
            }

            WeatherState.RainDropBlend = blend;
            Judge(edges.Count == 0, looked + " settings of the rows and the blend: no edge and no dry ring" + (edges.Count == 0 ? "" : ": " + edges.Count + " wrong, " + string.Join("; ", edges.Take(6))));
            Widens();

            // One wall in the heaviest rain, its set worked out in squares of these lengths. (`glass`: how many times as wide, in its drops' lengths, as a set by itself.)
            Say("  one map in the heaviest rain, half a minute after it began, on one thread (sitting, running, a step in ms; for a set stepped every other frame half of that a frame):");
            foreach (int level in new[] { 0, 2 })
            {
                DropSim.Inputs input = Owner(1f, Onto(8f));
                input.Soaked = 2000f;
                input.Wanted = new bool[9];
                input.Wanted[level * 3] = true;
                foreach (float glass in new[] { 1f / 0.6f, 1f, 0.5f, 0.2f })
                {
                    DropSim.Sheet sheet = DropSim.Main.Sheets[level];
                    sheet.Lay(DropSim.Resolution, 1f / glass, 1f);
                    DropSim.Main.Clear();
                    Rain(ref input, 30f);
                    var takes = new List<double>();
                    for (int n = 0; n < 120; n++)
                    {
                        long began = Stopwatch.GetTimestamp();
                        DropSim.Move(DropSim.Main, ref input);
                        double took = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
                        if (level == 0 || DropSim.Main.Stepped[level * 3]) takes.Add(took);
                    }

                    takes.Sort();
                    double usual = takes[takes.Count / 2];
                    DropSim.Plane plane = DropSim.Main.Planes[level * 3];
                    Say("    set " + (level + 1) + ", glass " + N(glass) + ", drops " + N(1f / glass) + " times as large: " + plane.Count + ", " + plane.MovingCount + ", " + N(usual, "0.000"));
                    Judge(plane.Count > 100 && plane.Count <= 120000, "there are drops, and no more than there is room for");
                }

                DropSim.Main.Sheets[level].Lay(DropSim.Resolution, 1f, 1f);
            }

            DropSim.Main.Clear();
        }

        // A square that is made wider, and drops that are made larger and smaller again, as DropSim.Resize and Regrow go about it: soon after, there is as much on the glass everywhere as there was before.
        private static void Widens()
        {
            const int map = 6;
            DropSim.Inputs input = Owner(0.4f, Onto(8f));
            input.Soaked = 2000f;
            input.Wanted = new bool[9];
            input.Wanted[map] = true;
            DropSim.Sheet sheet = DropSim.Main.Sheets[map / 3];
            DropSim.Plane plane = DropSim.Main.Planes[map];
            sheet.Lay(DropSim.Resolution, 1f, 0.55f);
            DropSim.Main.Clear();
            Rain(ref input, 40f);
            foreach (Vector2 to in new[] { new Vector2(1f, 1f), new Vector2(2f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0.55f) })     // drops so large, the square so wide
            {
                float half = sheet.HalfSide, scale = sheet.Scale;
                sheet.Lay(DropSim.Resolution, to.X, to.Y);
                DropSim.Main.Jobs[map].Recut(plane, sheet, scale / sheet.Scale);
                if (sheet.HalfSide > half) plane.Filled = half / sheet.Scale;
                DropSim.Main.Anew[map] = true;
                Rain(ref input, 0.2f);
                Vector2 middle = new Vector2(input.Camera.Y, input.Camera.Z);
                int near = 0, far = 0;
                for (int i = 0; i < plane.Used; i++)
                {
                    if (plane.Sitting[i].R <= 0f) continue;
                    float away = Math.Max(Math.Abs(plane.Sitting[i].X * sheet.Scale - middle.X), Math.Abs(plane.Sitting[i].Y * sheet.Scale - middle.Y));
                    if (away < 5f) near++;
                    else if (away < sheet.HalfSide) far++;
                }

                double ring = 4.0 * (sheet.HalfSide * sheet.HalfSide - 25.0), each = 100.0, bare = far / ring / (near / each);
                Judge(plane.Filled <= 0f && near > 50 && bare > 0.7 && bare < 1.4, "drops " + N(sheet.Coarser) + " times as large, square " + N(sheet.Square) + ": " + N(near / each, "0.0") + " to a square metre within 5 m, " + N(far / ring, "0.0") + " further out");
            }

            sheet.Lay(DropSim.Resolution, 1f, 1f);
            DropSim.Main.Clear();
        }
    }
}
