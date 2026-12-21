using System;
using System.Collections.Generic;
using System.Linq;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    // The check of how the light from all round shares out a frame (tools\light-check.ps1 -What pace; LightLattice.Pace.cs): work that could wait keeps to its share of the
    // card's time, whatever a point costs and however late the card says so; with no clock it is one count of points, the same every frame; and what cannot wait has the whole
    // count of points as before.
    internal static partial class LightCheck
    {
        private static void Paced(Device device)
        {
            void Must(bool good, string what)
            {
                _say((good ? "   ok     " : "   WRONG  ") + what);
                _failed |= !good;
            }

            // ---- 1. the sums alone: made-up lattices whose points cost 1, 3 and 15 parts, answers that come late, are missing, are noisy ------------------------------
            _say("== the share of work that can wait, by made-up answers of the card (2.5 ms a frame wanted; a point costs 0.1, 0.3 and 1.5 ms a thousand in three lattices, 0.2 thought at first)");
            const float wanted = 2.5f;
            const int least = 758, most = 24259;
            float[] truth = { 1.0e-4f, 3.0e-4f, 1.5e-3f };
            foreach (int late in new[] { 3, 6, 12 })
            {
                var cost = new float[3];
                var heard = new float[6];
                var due = new List<(int At, float Ms, int Count, float[] Points, int[] Who)>();
                var dice = new Random(5 + late);
                var took = new List<double>();
                var given = new List<int>();
                // Five stretches of 150 frames: the first lattice alone, the second, the third, the first and third together (4,000 points of the first are there to
                // ask each frame, the third has the rest), and the first again.
                for (int frame = 0; frame < 750; frame++)
                {
                    for (int n = 0; n < due.Count; n++)
                    {
                        if (due[n].At > frame)
                            continue;
                        var costs = new float[due[n].Count];
                        var heards = new float[due[n].Count * 2];
                        for (int k = 0; k < costs.Length; k++)
                        {
                            costs[k] = LightLattice.Pace.Of(cost[due[n].Who[k]], 0f, true);
                            heards[2 * k] = heard[2 * due[n].Who[k]];
                            heards[2 * k + 1] = heard[2 * due[n].Who[k] + 1];
                        }

                        LightLattice.Pace.Learn(due[n].Ms, due[n].Count, due[n].Points, costs, heards);
                        for (int k = 0; k < costs.Length; k++)
                        {
                            cost[due[n].Who[k]] = costs[k];
                            heard[2 * due[n].Who[k]] = heards[2 * k];
                            heard[2 * due[n].Who[k] + 1] = heards[2 * k + 1];
                        }

                        due.RemoveAt(n--);
                    }

                    int stretch = frame / 150;
                    int[] who = stretch == 3 ? new[] { 0, 2 } : new[] { stretch == 4 ? 0 : stretch };
                    var points = new float[who.Length];
                    float ms = wanted;
                    int floor = least, left = most;
                    double real = 0.0;
                    for (int k = 0; k < who.Length; k++)
                    {
                        float thought = LightLattice.Pace.Of(cost[who[k]], 0f, true);
                        int count = LightLattice.Pace.Points(Math.Max(ms, 0f), thought, Math.Max(floor, 0), left);
                        if (stretch == 3 && k == 0)
                            count = Math.Min(count, 4000);
                        points[k] = count;
                        ms -= count * thought;
                        floor -= count;
                        left -= count;
                        real += count * (double)truth[who[k]];
                    }

                    took.Add(real);
                    given.Add((int)points.Sum());
                    // (One answer in four never comes; the others are a sixth out either way, and every 37th is of a frame the card was kept waiting in.)
                    if (dice.Next(4) != 0)
                        due.Add((frame + late, (float)(real * (0.85 + 0.3 * dice.NextDouble()) * (frame % 37 == 36 ? 6.0 : 1.0)), who.Length, points, who));
                }

                string said = "";
                bool steady = true;
                for (int stretch = 0; stretch < 5; stretch++)
                {
                    // (Settled: from 40 frames after the lattice has changed. The first lattice the second time is known from the first frame.)
                    List<double> part = took.Skip(stretch * 150 + (stretch == 4 ? 0 : 40)).Take(stretch == 4 ? 150 : 110).ToList();
                    int within = 0;
                    while (within < 150 && Math.Abs(took[stretch * 150 + within] / wanted - 1.0) > 0.3)
                        within++;
                    steady &= part.Min() >= 0.7 * wanted && part.Max() <= 1.3 * wanted;
                    said += "; " + F(part.Min()) + " to " + F(part.Max()) + " ms (near after " + within + " frames)";
                }

                Must(steady, "answers " + late + " frames late: the card's time on it once settled, for each of the five stretches" + said.Substring(1) + "; the most in any frame " + F(took.Max()) + " ms");
            }

            {
                // (No answers at all: the stock cost, and so one count, whichever lattice it is.)
                int count = LightLattice.Pace.Points(wanted, LightLattice.Pace.Of(0f, 0f, false), least, most);
                int cheap = LightLattice.Pace.Points(wanted, LightLattice.Pace.Of(5e-5f, 0f, false), least, most), dear = LightLattice.Pace.Points(wanted, LightLattice.Pace.Of(1.5e-3f, 0f, true), least, most);
                Must(count == 12500 && cheap == count && dear == 1666 && LightLattice.Pace.Points(wanted, LightLattice.Pace.Of(0f, 0f, true), least, most) == 6250 && LightLattice.Pace.Points(wanted, 0.01f, least, most) == least && LightLattice.Pace.Points(wanted, 1e-9f, least, most) == most,
                    "with no answers " + count + " points a frame whatever was learnt before (" + cheap + " for a lattice once found cheap); half as many of a lattice not yet heard of; never under " + least + " or over " + most);
            }

            // ---- 2. the lattices themselves, the processor standing in for the card (some ten times as slow a point as the owner's card: the stock cost is far out) -----
            Build();
            Light(0);
            SendSky(device);
            // (Until the share of time is tried the card's clock is not asked: nothing is known of what a point costs when it is.)
            LightLattice.Release();
            LightLattice.Timers = false;
            _ground = null;
            Vector3D camera = Base.At(48, 10, 90);
            Settle(device, camera);
            LightLattice.Told told = Tell(camera);
            var still = new List<double>();
            for (int n = 0; n < 12; n++)
                still.Add(Timed(device, 1, () => LightLattice.Run(device, told), null));
            double idle = still.OrderBy(v => v).ElementAt(6);

            // (The sun goes round a little: every point is to ask once more, which can wait.)
            double round = 200.0;
            LightLattice.Told Turned(float waitMs)
            {
                round += 1.5;
                double high = 50.0 * Math.PI / 180.0;
                Sun = new Vector3((float)(Math.Cos(high) * Math.Sin(round * Math.PI / 180.0)), (float)Math.Sin(high), (float)(Math.Cos(high) * -Math.Cos(round * Math.PI / 180.0)));
                LightLattice.Told now = Tell(camera);
                now.WaitMs = waitMs;
                return now;
            }

            told = Turned(0f);
            var full = new List<double>();
            for (int n = 0; n < 9; n++)
                full.Add(Timed(device, 1, () => LightLattice.Run(device, told), null) - idle);
            double whole = full.OrderBy(v => v).ElementAt(4);
            Settle(device, camera);
            _say("== the lattices, the processor standing in for the card: a frame with nothing to ask " + F(idle) + " ms; " + told.Budget + " points of work that can wait, all at once as before, " + F(whole) + " ms more");

            // A quarter of that time is wanted for it. (WS_LIGHT_UNPACED: no share of time, which is how it was before: all the points every frame.)
            bool unpaced = Environment.GetEnvironmentVariable("WS_LIGHT_UNPACED") == "1";
            float share = (float)(whole / 4.0);
            LightLattice.Timers = true;
            told = Turned(unpaced ? 0f : share);
            var took2 = new List<double>();
            var waited = new List<int>();
            bool only = true;
            for (int n = 0; n < 900; n++)
            {
                took2.Add(Timed(device, 1, () => LightLattice.Run(device, told), null) - idle);
                waited.Add(LightLattice.LastWaited);
                only &= unpaced || LightLattice.LastSpent == LightLattice.LastWaited;
                if (Each != null)
                    _say("      " + n + ": " + LightLattice.LastWaited + " points, " + F(took2[n]) + " ms; the last answer " + F(LightLattice.LastAnswer));
                if (LightLattice.Waiting == 0)
                    break;
            }

            // (The first twenty frames are its learning: the stock cost is a tenth of what a point costs here, and each lattice is learnt for itself. The last frame
            // is what was left. The times are the processor's, with whatever else it is doing: the middle frame is held to the share, nine in ten are only said.)
            List<double> after = took2.Skip(20).Take(Math.Max(took2.Count - 21, 1)).OrderBy(v => v).ToList();
            double middle = after[after.Count / 2], most9 = after[after.Count * 9 / 10];
            Must(took2.Count > 40 && middle >= 0.5 * share && middle <= 1.5 * share && most9 <= 2.5 * share && only,
                "work that can wait with " + F(share) + " ms a frame wanted for it: " + took2.Count + " frames; after the first twenty the middle frame took " + F(middle) + " ms, nine in ten no more than " + F(most9)
                + ", the longest " + F(after[after.Count - 1]) + "; the first twenty " + string.Join(" ", took2.Take(20).Select(v => F(v, "0"))) + "; points a frame then " + waited.Skip(20).Take(Math.Max(waited.Count - 21, 1)).Min() + " to "
                + waited.Skip(20).Take(Math.Max(waited.Count - 21, 1)).Max());

            // With no clock: a fixed count of points, the same every frame.
            LightLattice.Release();
            LightLattice.Timers = false;
            Settle(device, camera);
            told = Turned(1f);
            waited.Clear();
            for (int n = 0; n < 900; n++)
            {
                LightLattice.Run(device, told);
                device.ImmediateContext.Flush();
                waited.Add(LightLattice.LastWaited);
                if (LightLattice.Waiting == 0)
                    break;
            }

            LightLattice.Timers = true;
            List<int> all = waited.Take(Math.Max(waited.Count - 1, 1)).ToList();
            Must(all.Count > 30 && all.Min() >= 5000 && all.Max() <= 5200, "without the card's clock, 1 ms wanted: " + all.Min() + " to " + all.Max() + " points a frame over " + waited.Count + " frames (5,000 by the stock cost; a lot ends on a whole 64)");

            // What cannot wait: from nothing known until every lattice is ready, the whole count of points every frame, with a share of time for the rest or without.
            int Begins(float waitMs, out int least2)
            {
                LightLattice.Release();
                LightLattice.Told now = Tell(camera);
                now.WaitMs = waitMs;
                int frames = 0;
                least2 = int.MaxValue;
                for (; frames < 2000; frames++)
                {
                    LightLattice.Run(device, now);
                    device.ImmediateContext.Flush();
                    if (frames > 0 && LightLattice.Unbegun().Length == 0)
                        break;
                    least2 = Math.Min(least2, LightLattice.LastSpent);
                }

                return frames;
            }

            int without = Begins(0f, out int _), with = Begins(share, out int fewest);
            Must(with <= without + 1 && fewest >= told.Budget * 9 / 10, "from nothing known to every lattice ready: " + with + " frames with " + F(share) + " ms for what can wait, " + without + " with no such share; the fewest points in one of those frames " + fewest + " of " + told.Budget);
            LightLattice.Release();
            Light(0);
        }
    }
}
