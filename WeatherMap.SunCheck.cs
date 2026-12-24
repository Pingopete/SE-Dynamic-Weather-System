using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // The check of the weather's sun at a fast clock (WeatherMap.Beside), run outside the game (tools\sun-check.ps1). The weather and its model are the real ones; the clocks are made up (WeatherMap.PaceCheck.cs).
    internal sealed partial class WeatherMap
    {
        /// <summary>
        /// So many days of weather at a fast clock, and how much the maps of cloud, high cloud and rain change from day to day. `asked`: held (1: the weather's sun is the world's, as it was up to
        /// 23 December 2026), days, first (days before those, not counted), speed, threads, into (a folder for the maps of each day: 512 by 256 numbers each, low cloud, high cloud, rain).
        /// </summary>
        public static string SunDays(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            var said = new StringBuilder();
            WeatherMap was = _now;
            float speed = WeatherState.SkySpeed;
            try
            {
                TestWorldsSun = plan.Number("held", 0f) > 0f;
                WeatherState.SkySpeed = plan.Number("speed", 2000f);
                Resolved.Fresh();
                Conditions.Clear();
                var time = new MadeUpTime();
                WeatherMap map = Unbegun(time);
                _now = map;
                map.Prepared(_generation);
                AirModel air = map._air;
                map.Paced(Speed);
                int threads = (int)plan.Number("threads", 2f), days = (int)plan.Number("days", 10f), perDay = (int)Math.Round(86400.0 / air.Dt), every = Math.Max((int)Math.Round(2400.0 / air.Dt), 1);
                string into = plan.Word("into");

                void Go()
                {
                    map.Paced(Speed);
                    map._air.Threads = threads;
                    time.World += air.Dt / Speed;
                    map.Told(map._clock, 0);
                    map.Step();
                }

                for (int n = (int)Math.Round(plan.Number("first", 2f) * perDay); n > 0; n--)
                    Go();

                var watch = Stopwatch.StartNew();
                string[] names = { "low cloud", "high cloud", "rain" };
                var maps = new float[3][][];
                var seen = new List<float[][]>();       // (every 40 minutes, by a quarter as many numbers a side)
                for (int k = 0; k < 3; k++)
                    maps[k] = new float[days][];
                Vector3 sunFirst = map._sky.At(map._clock);
                double turned = map._sky.WorldAt(map._clock);
                for (int d = 0; d < days; d++)
                {
                    for (int k = 0; k < 3; k++)
                        maps[k][d] = new float[FN];
                    int looks = perDay / every;
                    for (int n = 1; n <= perDay; n++)
                    {
                        Go();
                        if (n % every != 0)
                            continue;
                        var look = new float[3][];
                        for (int k = 0; k < 3; k++)
                            look[k] = new float[FN / 16];
                        for (int at = 0; at < FN; at++)
                        {
                            int part = at / FineW / 4 * (FineW / 4) + at % FineW / 4;
                            look[0][part] += air.Cover[at] / 16f;
                            look[1][part] += air.HighCover[at] / 16f;
                            look[2][part] += map.Falls(at) / 16f;
                            maps[0][d][at] += air.Cover[at] / looks;
                            maps[1][d][at] += air.HighCover[at] / looks;
                            maps[2][d][at] += map.Falls(at) / looks;
                        }

                        seen.Add(look);
                    }

                    if (into.Length > 0)
                        File.AppendAllText(Path.Combine(into, "going.txt"), "day " + (d + 1) + " of " + days + " after " + watch.Elapsed.TotalSeconds.ToString("0", c) + " s\r\n");
                }

                turned = (map._sky.WorldAt(map._clock) - turned) / map._sky.Day;
                said.Append("  " + days + " days at time speed " + Speed.ToString("0", c) + ", steps of " + air.Dt.ToString("0", c) + " s, " + (watch.Elapsed.TotalMilliseconds / (days * perDay)).ToString("0", c) + " ms each on " + threads + " threads; the weather's sun went round "
                    + turned.ToString("0.00", c) + " times\n");

                // What a day's map has beside the mean of its row: that is the pattern that is seen to stay or to go. (Weighed by area. `most`: only so near the equator, by the sine.)
                double Alike(float[] a, float[] b, float most, out double spread)
                {
                    double ab = 0.0, aa = 0.0, bb = 0.0, area = 0.0;
                    for (int y = 0; y < FineH; y++)
                    {
                        if (Math.Abs(Globe.Sin[y]) > most)
                            continue;
                        double ma = 0.0, mb = 0.0;
                        for (int x = 0; x < FineW; x++)
                        {
                            ma += a[x + y * FineW] / FineW;
                            mb += b[x + y * FineW] / FineW;
                        }

                        for (int x = 0; x < FineW; x++)
                        {
                            double da = a[x + y * FineW] - ma, db = b[x + y * FineW] - mb;
                            ab += da * db * FineCos[y];
                            aa += da * da * FineCos[y];
                            bb += db * db * FineCos[y];
                        }

                        area += FineCos[y] * FineW;
                    }

                    spread = Math.Sqrt(aa / Math.Max(area, 1e-9));
                    return ab / Math.Sqrt(Math.Max(aa * bb, 1e-30));
                }

                // What is seen: how much of the pattern of one moment is still there so much later, and by how much the sky over a place has changed.
                foreach (float most in new[] { 1f, 0.342f })
                    for (int k = 0; k < 3; k++)
                    {
                        said.Append("  " + (names[k] + (most < 1f ? ", 20 degrees round the equator" : ", all of the planet")).PadRight(44) + "one moment like another, later by");
                        foreach (int later in new[] { 1, 3, 6, 12, 24, 36 })
                        {
                            double ab = 0.0, aa = 0.0, bb = 0.0, moved = 0.0, area = 0.0;
                            int wide = FineW / 4, tall = FineH / 4;
                            for (int n = later; n < seen.Count; n += 3)
                                for (int y = 0; y < tall; y++)
                                {
                                    if (Math.Abs(Globe.Sin[y * 4 + 2]) > most)
                                        continue;
                                    float[] a = seen[n - later][k], b = seen[n][k];
                                    double ma = 0.0, mb = 0.0, by = FineCos[y * 4 + 2];
                                    for (int x = y * wide; x < (y + 1) * wide; x++)
                                    {
                                        ma += a[x] / wide;
                                        mb += b[x] / wide;
                                    }

                                    for (int x = y * wide; x < (y + 1) * wide; x++)
                                    {
                                        ab += by * (a[x] - ma) * (b[x] - mb);
                                        aa += by * (a[x] - ma) * (a[x] - ma);
                                        bb += by * (b[x] - mb) * (b[x] - mb);
                                        moved += by * Math.Abs(a[x] - b[x]);
                                        area += by;
                                    }
                                }

                            said.Append((later * every * air.Dt / 3600.0).ToString("0.0", c).PadLeft(6) + " h: " + (ab / Math.Sqrt(Math.Max(aa * bb, 1e-30))).ToString("0.00", c) + " (" + (100.0 * moved / Math.Max(area, 1e-9)).ToString("0", c) + "%)");
                        }

                        said.Append('\n');
                    }

                foreach (float most in new[] { 1f, 0.342f })
                    for (int k = 0; k < 3; k++)
                    {
                        double next = 0.0, far = 0.0, spreads = 0.0;
                        var mean = new float[FN];
                        for (int d = 0; d < days; d++)
                        {
                            next += d > 0 ? Alike(maps[k][d - 1], maps[k][d], most, out _) / (days - 1) : 0.0;
                            Alike(maps[k][d], maps[k][d], most, out double one);
                            spreads += one * one / days;
                            for (int at = 0; at < FN; at++)
                                mean[at] += maps[k][d][at] / days;
                        }

                        far = Alike(maps[k][0], maps[k][days - 1], most, out _);
                        Alike(mean, mean, most, out double stays);
                        said.Append("  " + (names[k] + (most < 1f ? ", 20 degrees round the equator" : ", all of the planet")).PadRight(44) + "a day is like the next by " + next.ToString("0.00", c) + ", the first like the last by " + far.ToString("0.00", c)
                            + "; " + (100.0 * stays * stays / Math.Max(spreads, 1e-12)).ToString("0", c) + "% of the pattern stands still (" + (100.0 / days).ToString("0", c) + "% if every day were another)\n");
                    }

                foreach (int k in new[] { 0, 1, 2 })
                {
                    said.Append("  " + (names[k] + " by latitude, south to north").PadRight(44));
                    for (int b = 0; b < 12; b++)
                    {
                        double sum = 0.0;
                        int count = 0;
                        for (int y = 0; y < FineH; y++)
                            if ((int)(12 * (FineH - 1 - y) / FineH) == b)
                                for (int d = 0; d < days; d++)
                                    for (int x = 0; x < FineW; x++, count++)
                                        sum += maps[k][d][x + y * FineW];
                        said.Append((100.0 * sum / Math.Max(count, 1)).ToString("0.0", c).PadLeft(6));
                    }

                    said.Append(" %\n");
                }

                if (into.Length > 0)
                    using (var to = new BinaryWriter(File.Create(Path.Combine(into, TestWorldsSun ? "held.f32" : "own.f32"))))
                        for (int d = 0; d < days; d++)
                            for (int k = 0; k < 3; k++)
                                foreach (float v in maps[k][d])
                                    to.Write(v);
            }
            finally
            {
                TestWorldsSun = false;
                WeatherState.SkySpeed = speed;
                _generation++;
                _now = was;
                Conditions.Clear();
            }

            return said.ToString();
        }

        // Every bit of what the model goes by, its sun with it.
        private string Bits()
        {
            var state = new AirState();
            state.Take(_air);
            using (var bytes = new MemoryStream())
            using (var to = new BinaryWriter(bytes))
            {
                state.Write(to);
                _sky.Write(to);
                to.Flush();
                return _clock.ToString("0", CultureInfo.InvariantCulture) + " " + Mark(bytes.ToArray());
            }
        }

        /// <summary>The clocks: at time speed 1 and under it all is as it was to the last bit; how the weather's sun goes over it, and back to the world's; a weather saved on that way; and whether 2,000 is reached.</summary>
        public static string SunClocks(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            var said = new StringBuilder();
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');
            WeatherMap was = _now;
            float speed = WeatherState.SkySpeed;
            string only = plan.Word("only");
            bool Wants(string one) => only.Length == 0 || only.Split('+').Contains(one);

            WeatherMap Begun(MadeUpTime time)
            {
                Resolved.Fresh();
                Conditions.Clear();
                WeatherMap map = Unbegun(time);
                _now = map;
                map.Prepared(_generation);
                return map;
            }

            try
            {
                if (Wants("same"))
                    foreach (float at in new[] { 1f, 0.5f })
                    {
                        var ends = new List<string>();
                        foreach (bool before in new[] { true, false })
                        {
                            TestWorldsSun = before;
                            WeatherState.SkySpeed = at;
                            var time = new MadeUpTime { World = 100.0 };
                            WeatherMap map = Begun(time);
                            map.Passes(400.0);
                            time.World += 900.0;        // (somebody sets the world's clock on)
                            map.Passes(400.0);
                            WeatherState.SkySpeed = 0f;
                            map.Passes(5.0);
                            time.World += 300.0;
                            WeatherState.SkySpeed = at;
                            map.Passes(400.0);
                            ends.Add(map.Bits());
                        }

                        TestWorldsSun = false;
                        Line(ends[0] == ends[1], "20 minutes at time speed " + at.ToString("0.#", c) + ", with the world's clock set on and a pause between, end in the same state as before, to the last bit (" + ends[1] + (ends[0] == ends[1] ? ")" : ", and before " + ends[0] + ")"));
                    }

                if (Wants("back"))
                    foreach (double turn in new[] { 0.45, 0.97 })
                    {
                        // Two minutes at 2,000, as the owner has it, or so much more that the world's sun is that part of a turn ahead then.
                        WeatherState.SkySpeed = 1f;
                        var time = new MadeUpTime();
                        WeatherMap map = Begun(time);
                        map.Passes(70.0);
                        WeatherState.SkySpeed = 2000f;
                        map.Passes(20.0);
                        double day = map._sky.Day, lead = 0.0;
                        for (int n = 0; n < 4000; n++)
                        {
                            lead = time.Skies[time.Skies.Count - 1].Lead / day;
                            if (Math.Abs(lead - Math.Floor(lead) - turn) < 0.02)
                                break;
                            map.Passes(0.1);
                        }

                        double fast = time.Seconds;
                        MadeUpTime.Skied[] own = time.Skies.Where(one => one.At > 72.0).ToArray();
                        double[] paces = own.Skip(1).Zip(own, (b, a) => (b.Sun - a.Sun) / (b.Clock - a.Clock)).ToArray();
                        Line(own.All(one => one.Own) && paces.All(p => Math.Abs(p - 1.0) < 1e-3), "at time speed 2,000 the weather's sun goes on from where it stood, " + paces.Min().ToString("0.000", c) + " to " + paces.Max().ToString("0.000", c) + " s of a day in a second of the weather's; "
                            + ((own[own.Length - 1].Clock - own[0].Clock) / day).ToString("0.0", c) + " turns");

                        // Back to 1. (And in the midst of its way back the weather is saved, and taken up again.)
                        WeatherState.SkySpeed = 1f;
                        double from = map._clock;
                        float[] cover = null;
                        double most = 0.0, usual = 0.0;
                        int steps = 0, after = 0;
                        string saved = null, kept = null;
                        bool there = false, landed = false;
                        double sunOff = 0.0, cloudOff = 0.0;
                        var moves = new List<string>();
                        while (time.Seconds < fast + 0.15 * day && after < 12)
                        {
                            double clock = map._clock;
                            map.Passes(1.0);
                            if (map._clock == clock)
                                continue;
                            steps++;
                            there = !map._sky.Own;
                            if (there)
                                after++;
                            var now = (float[])map._air.Cover.Clone();
                            if (cover != null)
                            {
                                double moved = 0.0;
                                for (int at = 0; at < FN; at++)
                                    moved += Math.Abs(now[at] - cover[at]) * FineCos[at / FineW] / (FN * 0.6366);
                                moves.Add(moved.ToString("0.0000", c) + (there ? "" : "*"));
                                if (there && after > 1)
                                    usual = Math.Max(usual, moved);
                                else
                                    most = Math.Max(most, moved);
                            }

                            cover = now;
                            if (steps == 3 && saved == null)
                            {
                                SeenWeather seen;
                                using (var file = new MemoryStream())
                                using (var to = new BinaryWriter(file))
                                {
                                    map.AsSeen().Write(to);
                                    to.Flush();
                                    file.Position = 0;
                                    seen = SeenWeather.Read(new BinaryReader(file));
                                }

                                var second = new MadeUpTime { World = time.World };
                                map.Passes(3.2 * map._air.Dt);
                                saved = map.Bits();
                                WeatherMap again = Unbegun(second);
                                again._seen = seen;
                                _now = again;
                                Conditions.Clear();
                                again.GoThrough(_generation);
                                again.Prepared(_generation);
                                while (again._clock < map._clock - 0.5 && second.Seconds < 5.0 * map._air.Dt)
                                    again.Passes(0.5);
                                kept = again.Bits();
                                // (Once it has come up to the world's sun it is laid beside the world's clock, which goes on for the moments that the weather is being taken up in. So it can be those moments off then, and no more.)
                                sunOff = Math.Abs(Math.IEEERemainder(again._sky.WorldAt(again._clock) - map._sky.WorldAt(map._clock), day));
                                landed = !again._sky.Own && !map._sky.Own;
                                for (int at = 0; at < FN; at++)
                                    cloudOff += Math.Abs(again._air.Cover[at] - map._air.Cover[at]) * FineCos[at / FineW] / (FN * 0.6366);
                                cover = null;
                                _now = map;
                                Conditions.Clear();
                                map._toldClock = double.NaN;
                                map.Shows(_generation);
                            }
                        }

                        MadeUpTime.Skied[] back = time.Skies.Where(one => one.At > fast + 3.0).ToArray();
                        double[] goes = back.Skip(1).Zip(back, (b, a) => (b.Sun - a.Sun) / (b.Clock - a.Clock)).ToArray();
                        int last = Array.FindIndex(back, one => !one.Own);
                        // (The last bit of the way, where it is laid beside the world's again, may be half a degree more, and whole days are left off there.)
                        double[] way = last > 1 ? goes.Take(last - 1).ToArray() : goes;
                        Line(there && way.Length > 0 && way.Min() > 0.05 && way.Max() < 12.05, "back at 1, with the world's sun " + turn.ToString("0.00", c) + " of a turn ahead: the weather's is with it again after " + (last < 0 ? "?" : ((back[last].Clock - from) / 60.0).ToString("0", c)) + " min of the weather's time (a day has "
                            + (day / 60.0).ToString("0", c) + "), at " + way.DefaultIfEmpty(0.0).Min().ToString("0.00", c) + " to " + way.DefaultIfEmpty(0.0).Max().ToString("0.00", c) + " of its own pace");
                        Line(most < 2.5 * usual + 0.002, "the cloud moves by " + most.ToString("0.0000", c) + " of the planet's sky in a step at the most on the way, and by " + usual.ToString("0.0000", c) + " in a step after it. Step by step (* on the way):" + string.Concat(moves.Select(one => " " + one)));
                        Line(saved == kept || landed && sunOff < 1.0 && cloudOff < 1e-4, "saved on that way and taken up again, it goes on to the same state " + (saved == kept ? "to the last bit" : "but for " + sunOff.ToString("0.000", c) + " s of its sun and " + cloudOff.ToString("0.000000", c) + " of its cloud, since it has come up to the world's sun in the meantime"));
                    }

                if (Wants("clock"))
                    foreach (string took in plan.Word("takes", "20/15,60/100,120/250").Split(','))
                    {
                        double[] each = took.Split('/').Select(one => double.Parse(one, c) / 1000.0).ToArray();
                        WeatherState.SkySpeed = 1f;
                        var time = new MadeUpTime { StepTakes = each[0], HandTakes = each[1] };
                        WeatherMap map = Begun(time);
                        map.Passes(5.0);
                        WeatherState.SkySpeed = 2000f;
                        double began = time.Seconds;
                        map.Passes(30.0);
                        MadeUpTime.Seen[] seen = time.All.Where(one => one.At >= began).ToArray();
                        double went = (seen[seen.Length - 1].Clock - seen[0].Clock) / (seen[seen.Length - 1].At - seen[0].At);
                        Line(true, "at time speed 2,000, with " + (1000.0 * each[0]).ToString("0", c) + " ms a step of " + map._air.Dt.ToString("0", c) + " s and " + (1000.0 * each[1]).ToString("0", c) + " ms a hand-over, the clock that is shown goes at " + went.ToString("0", c) + " over half a minute");
                    }

                if (Wants("real"))
                {
                    // What a step and a hand-over take on this PC, just now.
                    WeatherState.SkySpeed = 2000f;
                    var time = new MadeUpTime();
                    WeatherMap map = Begun(time);
                    var watch = Stopwatch.StartNew();
                    for (int n = 0; n < 20; n++)
                    {
                        map.Paced(Speed);
                        map.Told(map._clock, 0);
                        map.Step();
                    }

                    double step = watch.Elapsed.TotalMilliseconds / 20.0;
                    watch.Restart();
                    for (int n = 0; n < 5; n++)
                    {
                        map._toldClock = double.NaN;
                        map.HandOver();
                    }

                    Line(true, "on this PC, as busy as it is: a step on " + map._air.Threads + " threads " + step.ToString("0", c) + " ms, a hand-over " + (watch.Elapsed.TotalMilliseconds / 5.0).ToString("0", c) + " ms");
                }
            }
            finally
            {
                TestWorldsSun = false;
                WeatherState.SkySpeed = speed;
                _generation++;
                _now = was;
                Conditions.Clear();
            }

            return said.ToString();
        }
    }
}
