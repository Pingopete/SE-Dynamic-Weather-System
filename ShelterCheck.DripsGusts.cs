using System;
using System.Collections.Generic;
using VRageMath;

namespace WeatherSurfaces
{
    // Drops that a gust shakes off wet edges (EdgeDrips.Gusts.cs): whether they come as the gust does and few come after it, whether any comes or goes on its way when the wind changes, and that all is as
    // it was with no gusts.
    internal static unsafe partial class ShelterCheck
    {
        private static void DripsInGusts(EdgeDrips.Found found, FallShadow.State state)
        {
            float had = WeatherState.DripsInGusts;
            try
            {
                WeatherState.DripsInGusts = 1f;
                foreach (float blows in new[] { 9f, 5f, 2f })
                {
                    // How many let go a second: today; and with the gusts, those shaken off and the others, where the wind has come on hard within a second and a half, where it dies down, and two to five seconds after a hard one.
                    Vector3D place = state.CameraThen + new Vector3D(-1.25, 2.0, -1.25);
                    var wind = new Vector3(blows, 0f, 0f);
                    const int frames = 36000;
                    var press = new float[frames];
                    var many = new int[frames, 3];
                    int most = 0;
                    for (int set = 0; set < 2; set++)
                    {
                        WeatherState.DripsInGusts = set;
                        EdgeDrips.Put(found, 1f, new Vector3(3f, 0f, -8f), 3000.0);
                        for (int n = 0; n < frames; n++)
                        {
                            double clock = n / 60.0;
                            float speed = blows * Math.Max(0.1f, 1f + Gusts.Signal(Gusts.Wrapped(place - (Vector3D)wind * clock, Gusts.Wrap)));
                            EdgeDrips.Weather(1f, 0f, true, new Vector3(speed, 0f, -8f), 1f / 60f);
                            EdgeDrips.Blow((Vector3D)wind * clock, wind, 1f, 1f);
                            All(state);
                            press[n] = speed * speed;
                            most = Math.Max(most, EdgeDrips.ShakenNow);
                            for (int k = 0; k < EdgeDrips.LivesNow; k++)
                                if (EdgeDrips.Lives[k].Ago >= 0f && EdgeDrips.Lives[k].Ago < 1f / 60f)
                                    many[n, (EdgeDrips.Lives[k].Own & 1) != 0 ? 2 : set]++;
                        }
                    }

                    var sums = new double[3, 3];
                    var times = new int[3];
                    double today = 0, own = 0, off = 0;
                    for (int n = 360; n < frames; n++)
                    {
                        today += many[n, 0]; own += many[n, 1]; off += many[n, 2];
                        int kind = press[n] - press[n - 90] > 40f ? 0 : press[n - 120] - press[n - 300] > 60f && press[n] < press[n - 120] ? 2 : press[n] - press[n - 90] < -5f ? 1 : -1;
                        if (kind < 0) continue;
                        times[kind]++;
                        for (int k = 0; k < 3; k++) sums[kind, k] += many[n, k];
                    }

                    double all = (frames - 360) / 60.0;
                    today /= all; own /= all; off /= all;
                    Func<int, string> told = kind => times[kind] == 0 ? "never" : N(60.0 * sums[kind, 0] / times[kind], "0") + " today, " + N(60.0 * sums[kind, 1] / times[kind], "0") + " and " + N(60.0 * sums[kind, 2] / times[kind], "0") + " shaken off (" + N(100.0 * times[kind] / (frames - 360), "0") + " % of the time)";
                    bool good = blows < 3f ? most <= 8 : own <= today && off < 0.6 * today && sums[1, 2] / Math.Max(times[1], 1) < 0.6 * off / 60.0
                        && (blows < 8f || times[0] > 0 && times[2] > 0 && (sums[0, 1] + sums[0, 2]) / times[0] > 1.35 * today / 60.0 && (sums[2, 1] + sums[2, 2]) / times[2] < today / 60.0);
                    Judge(good, "wind of " + N(blows, "0") + " m/s, drops let go in a second: as it comes on hard " + told(0) + "; some seconds after a hard gust " + told(2) + "; as it dies down else " + told(1) + "; on the mean " + N(today, "0") + " today, " + N(own, "0") + " and " + N(off, "0") + " shaken off; at most " + most + " of those at once");
                }

                // Every drop that has let go is there on every frame until it lands, and goes on from where it was, though the wind goes round and comes and goes without rule and the frames are of any length.
                int wasLate = 0, wasLost = 0;
                for (int set = 0; set < 2; set++)
                {
                WeatherState.DripsInGusts = set;
                var dice = new Random(5);
                EdgeDrips.Put(found, 1f, new Vector3(3f, 0f, -8f), 7000.0);
                var last = new Dictionary<ulong, KeyValuePair<Vector3, float>>();
                Vector3D gone = Vector3D.Zero;
                double time = 0.0, turn = 0.0, hard = 7.0;
                int lost = 0, late = 0, jumped = 0, seen = 0, shaken = 0;
                for (int n = 0; n < 12000; n++)
                {
                    float seconds = (float)(0.004 + 0.02 * dice.NextDouble() * dice.NextDouble());
                    time += seconds;
                    if (n % 400 == 0) { turn += dice.NextDouble() * 3.0 - 1.5; hard = 3.0 + 9.0 * dice.NextDouble(); }
                    var wind = new Vector3((float)(hard * Math.Cos(turn)), 0f, (float)(hard * Math.Sin(turn)));
                    gone += (Vector3D)wind * seconds;
                    EdgeDrips.Weather(1f, 0f, true, new Vector3(3f, 0f, -8f), seconds);
                    EdgeDrips.Blow(gone, wind, 1f, n / 1000 % 3 == 2 ? 0.7f : 1.2f);
                    All(state);
                    var now = new Dictionary<ulong, KeyValuePair<Vector3, float>>();
                    for (int k = 0; k < EdgeDrips.LivesNow; k++)
                    {
                        EdgeDrips.Live live = EdgeDrips.Lives[k];
                        if (live.Ago < 0f) continue;
                        now[live.Own] = new KeyValuePair<Vector3, float>(live.At, live.Left);
                        seen++;
                        shaken += (live.Own & 1) != 0 ? 1 : 0;
                        if (last.TryGetValue(live.Own, out KeyValuePair<Vector3, float> was))
                            jumped += (live.At - was.Key).Length() > 40f * seconds + 0.01f ? 1 : 0;
                        else if (live.Ago > seconds + 0.002f && n > 0)     // (on the first frame all of them are new)
                            late++;
                    }

                    foreach (KeyValuePair<ulong, KeyValuePair<Vector3, float>> one in last)
                        lost += !now.ContainsKey(one.Key) && one.Value.Value > seconds + 0.05f && one.Value.Key.Z < -0.6f ? 1 : 0;
                    last = now;
                }

                if (set == 0) { wasLate = late; wasLost = lost + jumped; continue; }
                Judge(shaken > 5000 && lost + late + jumped <= wasLate + wasLost + 5, "while the wind goes round and changes its strength every few seconds, of " + seen + " drops looked at (" + shaken + " shaken off) " + lost + " are gone before they land, " + late + " come in on their way and " + jumped + " jump (with the setting at 0, " + wasLost + " and " + wasLate + ")");
                }

                // An edge that goes along would go from box to box of the pattern with its drops on their way: there none is shaken off. And a wind that wavers about the least that shakes anything off
                // does not have all of it worked out anew each time.
                WeatherState.DripsInGusts = 1f;
                FallShadow.State goes = state.Copy();
                goes.Grids[0].Velocity = new Vector3(1f, 0f, 0f);
                EdgeDrips.Put(found, 1f, new Vector3(3f, 0f, -8f), 3000.0);
                int stands = 0, along = 0, asked = 0;
                for (int n = 0; n < 7200; n++)
                {
                    float hard = n < 3600 ? 9f : (float)Math.Sqrt(1.0 + 0.02 * (n % 7 - 3));
                    EdgeDrips.Weather(1f, 0f, true, new Vector3(3f, 0f, -8f), 1f / 60f);
                    EdgeDrips.Blow(new Vector3D(9.0 * n / 60.0, 0, 0), new Vector3(hard, 0f, 0f), 1f, 1f);
                    asked = n == 3600 ? EdgeDrips.AirAsked : asked;
                    if (n < 3600) { All(goes); along += EdgeDrips.ShakenNow; }
                    All(state);
                    stands += n < 3600 ? EdgeDrips.ShakenNow : 0;
                }

                asked = EdgeDrips.AirAsked - asked;
                Judge(stands > 5000 && along == 0 && asked < 15000, "off edges that go along at 1 m/s none is shaken off (" + along + "; off the same ones at rest " + stands + " in a minute's frames); in a wind that wavers for a minute about the least that shakes anything off the pattern is asked " + asked + " times, not all of it anew each time");

                // What it costs, the one and the other in turn, the quickest of many rounds.
                var quick = new[] { double.MaxValue, double.MaxValue };
                for (int round = 0; round < 16; round++)
                {
                    WeatherState.DripsInGusts = round & 1;
                    EdgeDrips.Put(found, 1f, new Vector3(3f, 0f, -8f), 3000.0);
                    var watch = new System.Diagnostics.Stopwatch();
                    for (int n = 0; n < 1800; n++)
                    {
                        if (n == 300) watch.Start();
                        EdgeDrips.Weather(1f, 0f, true, new Vector3(3f, 0f, -8f), 1f / 60f);
                        EdgeDrips.Blow(new Vector3D(9.0 * (n / 60.0 + 100.0), 0, 0), new Vector3(9f, 0f, 0f), 1f, 1f);
                        All(state);
                    }

                    quick[round & 1] = Math.Min(quick[round & 1], watch.Elapsed.TotalMilliseconds / 1500.0);
                }

                Say("         in a wind of 9 m/s with gusts a frame of the drips takes the processor " + N(quick[1], "0.0000") + " ms, without this " + N(quick[0], "0.0000"));

                // With no gusts, no wind, or the setting at 0: the same drops as ever.
                int other = 0;
                foreach (Vector3 way in new[] { new Vector3(0f, 1f, 9f), new Vector3(1f, 0f, 9f), new Vector3(1f, 1.2f, 0f) })
                {
                    WeatherState.DripsInGusts = way.X;
                    EdgeDrips.Put(found, 1f, new Vector3(3f, 0f, -8f), 500.0);
                    ulong sum = 0;
                    for (int go = 0; go < 2; go++)
                    {
                        EdgeDrips.Put(found, 1f, new Vector3(3f, 0f, -8f), 500.0);
                        ulong all = 17;
                        for (int n = 0; n < 300; n++)
                        {
                            EdgeDrips.Weather(1f, 0f, true, new Vector3(3f, 0f, -8f), 0.016f);
                            if (go == 1) EdgeDrips.Blow(new Vector3D(way.Z * n * 0.016, 0, 0), new Vector3(way.Z, 0f, 0f), 1f, way.Y);
                            else EdgeDrips.Blow(Vector3D.Zero, Vector3.Zero, 1f, 0f);
                            All(state);
                            for (int k = 0; k < EdgeDrips.LivesNow; k++)
                                all = all * 1099511628211UL ^ (ulong)EdgeDrips.Lives[k].At.GetHashCode() ^ (ulong)EdgeDrips.Lives[k].Size.GetHashCode() << 32;
                        }

                        if (go == 0) sum = all; else other += sum != all ? 1 : 0;
                    }
                }

                Judge(other == 0, "with the setting at 0, no gusts or no wind the drops are what they were, to the bit (" + other + " of 3 ways differ)");
            }
            finally
            {
                WeatherState.DripsInGusts = had;
            }
        }
    }
}
