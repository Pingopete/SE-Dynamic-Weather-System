using System;
using System.Threading;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>A strong cell, for lightning and thunder: where it is, and how much lightning it makes.</summary>
    internal struct Storm
    {
        public Vector3 Way;             // out from the planet's middle
        public Vector3 Moves;           // m/s, in the world
        public float Charge;            // 0 to 1
        public float Base, Height, Radius;      // metres: the cloud base over the low ground, how high it stands over that, how wide it is from its middle
        public Vector3 Lean;            // metres sideways for each metre up
    }

    /// <summary>What the cells give at a place, for whatever on the processor goes by the weather there.</summary>
    internal struct CloudHere
    {
        public Condition Air;           // the conditions at the place
        public float Shower, Steady, Drizzle;   // how hard each of the three kinds of rain comes out of the cloud over the place, 0 to 1 (before cores, gusts and drying up)
        public float Under;             // 0 to 1: how much cloud there is over the place for rain to come out of (worked out only where there is any to give)
        public float Swell;             // -1 to 1: how much thicker or thinner than elsewhere the even sheet is
        public float Outflow;           // 0 to 1: the edge of a storm's cold air is going over
        public Vector3 OutflowWay;      // which way it blows
        public float Cover;             // 0 to 1: how much of the sky over somebody standing there is low cloud

        public float Rain => CloudFalls.Rate(Steady, Shower, Drizzle);

        /// <summary>How large the drops of it are, against the owner's setting.</summary>
        public float Drops => CloudFalls.Drops(Steady, Shower, Drizzle);
    }

    /// <summary>
    /// Asks the cells that are drawn (CloudCells.Now) how hard it rains out of the cloud over a place, where the storms are and
    /// where their cold air blows. The rain is by the same rule as the shaders' (CloudFalls.cs; Rains in CloudSky.hlsl, what the
    /// maps hold of it in CloudMaps.hlsl): rain, its sound, what it leaves on the ground, lightning and the picture all come from
    /// the same cells.
    ///
    /// Any thread. Where a place is further off than the drawn cells reach, its showers come from the map of the whole planet's
    /// (CloudShowers), and how much cloud there is over it from the conditions.
    /// </summary>
    internal static class CloudAsk
    {
        [ThreadStatic] private static int[] _near;
        [ThreadStatic] private static Dome[] _domes;

        private static float Sat(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        /// <summary>False: there is no weather to ask.</summary>
        public static bool Over(Vector3 way, out CloudHere here)
        {
            using (ConditionsView view = Conditions.Take())
            {
                if (!view.Weather)
                {
                    here = new CloudHere();
                    return false;
                }

                CloudInterval now = CloudCells.Now;
                if (now == null)
                    return Over(view, null, way, true, out here);
                lock (now.Gate)
                    return Over(view, now, way, true, out here);
            }
        }

        // Reuse the air sample that selected the precipitation's origin. Both
        // directions see one generation, with condition lookups outside the gate.
        internal static void CameraPair(ConditionsView view, Vector3 way, Condition air, Vector3 from,
            out CloudHere over, out CloudHere source)
        {
            bool same = way.X == from.X && way.Y == from.Y && way.Z == from.Z;
            over = new CloudHere { Air = air };
            source = new CloudHere { Air = same ? air : view.At(from) };
            long waiting = 0, sampling = 0;
            bool trace = PerfTrace.On;
            for (;;)
            {
                CloudInterval now = CloudCells.Now;
                bool held = false;
                try
                {
                    long start = trace ? Perf.Now() : 0;
                    if (now != null)
                    {
                        Monitor.Enter(now.Gate, ref held);
                        if (trace) waiting += Perf.Now() - start;
                        // The worker recycles old intervals. Never read one it just replaced.
                        if (now != CloudCells.Now) continue;
                    }
                    if (trace) start = Perf.Now();
                    CloudShowers.Map showers = CloudShowers.Now;
                    Fill(view, showers, now, way, true, ref over);
                    if (same) source = over;
                    else Fill(view, showers, now, from, true, ref source);
                    if (trace) sampling = Perf.Now() - start;
                    break;
                }
                finally
                {
                    if (held) Monitor.Exit(now.Gate);
                }
            }
            if (trace)
            {
                PerfTrace.Put("cpu", "weather: cloud pair gate wait", PerfTrace.Ms(waiting));
                PerfTrace.Put("cpu", "weather: cloud pair sampling", PerfTrace.Ms(sampling));
            }
        }

        /// <summary>
        /// The same for many places at once: they are all of one moment, and the cells are held only once for all of them. `lumps`: whether the edge of the cloud is told to the metre, with the lumps that
        /// are drawn on its sides near by: for what lies on the ground it need not be, and that is many times as quick.
        /// </summary>
        public static bool Over(Vector3[] ways, CloudHere[] into, int count, bool lumps = true)
        {
            using (ConditionsView view = Conditions.Take())
            {
                CloudInterval now = CloudCells.Now;
                if (now == null || !view.Weather)
                {
                    for (int n = 0; n < count; n++)
                        if (view.Weather)
                            Over(view, null, ways[n], lumps, out into[n]);
                        else
                            into[n] = new CloudHere();
                    return view.Weather;
                }

                lock (now.Gate)
                    for (int n = 0; n < count; n++)
                        Over(view, now, ways[n], lumps, out into[n]);
                return true;
            }
        }

        // The ground pass already holds its weather and shower map. Give game-thread readers a chance
        // between small groups of cells, while the worker reads the next group's conditions.
        internal static void OverGround(ConditionsView view, CloudShowers.Map showers, Vector3[] ways, CloudHere[] into, int count)
        {
            const int group = 8;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                CloudInterval now = CloudCells.Now;
                if (now == null)
                    break;
                long number = Volatile.Read(ref now.Number);
                int first = 0;
                while (first < count)
                {
                    int end = Math.Min(first + group, count);
                    for (int n = first; n < end; n++)
                        into[n] = new CloudHere { Air = view.At(ways[n]) };

                    // The three intervals are reused. Check both identity and generation under the gate
                    // before reading any cells. A change discards the entire partial row.
                    if (CloudCells.Now != now)
                        break;  // Don't queue behind a worker already rebuilding this interval.
                    lock (now.Gate)
                    {
                        if (CloudCells.Now != now || Volatile.Read(ref now.Number) != number || now.Rule?.Radius != view.LowGround)
                            break;
                        for (int n = first; n < end; n++)
                            Fill(view, showers, now, ways[n], false, ref into[n]);
                    }

                    first = end;
                }

                if (first == count)
                    return;
            }

            // No cells, or a second change during the same row. Use the planet's map for all of it.
            for (int n = 0; n < count; n++)
            {
                into[n] = new CloudHere { Air = view.At(ways[n]) };
                Fill(view, showers, null, ways[n], false, ref into[n]);
            }
        }

        private static bool Over(ConditionsView view, CloudInterval now, Vector3 way, bool lumps, out CloudHere here)
        {
            here = new CloudHere { Air = view.At(way) };
            return Fill(view, CloudShowers.Now, now, way, lumps, ref here);
        }

        // The caller holds the interval's gate and supplies a fresh result with Air filled in.
        private static bool Fill(ConditionsView view, CloudShowers.Map showers, CloudInterval now, Vector3 way, bool lumps, ref CloudHere here)
        {
            CellRule rule = now?.Rule;
            if (now != null && (now.Foot == Vector3.Zero || rule == null))
                now = null;
            float air = Math.Max(here.Air.Steady, here.Air.Drizzle), off = 0f, beyond = 1f, fill = 0f;
            // (Where the sheet is closed whatever its swells do, nobody needs to look for the cells' own cloud.)
            bool steady = air > 0.002f, closed = CloudFalls.Closing(here.Air.Low, -1f) >= 0.4f;
            CloudFalls.Sum sum = CloudFalls.None;
            sum.Wind = Conditions.Along(way, here.Air.WindE, here.Air.WindN);
            if (now != null)
            {
                // (From six tenths of their reach on the cells get narrower, to nothing at its end: CellRule.Shape. What they no longer tell there comes from what is known of the whole planet.)
                off = (now.Foot - way).Length() * rule.Radius;
                beyond = CellRule.Ease(0.6f, 1f, off / Math.Max(Math.Min(now.A.Reach[1], now.A.Reach[2]), 1f));
                if (beyond < 1f)
                    Cells(now, view.Clock, way, steady && !closed, lumps, ref sum);
                if (!steady && sum.Shower > 0.002f)
                {
                    // (A shower: now it matters as well how much cloud there is right over the place, the small ones counted.)
                    steady = true;
                    if (!closed)
                    {
                        sum = CloudFalls.None;
                        sum.Wind = Conditions.Along(way, here.Air.WindE, here.Air.WindN);
                        Cells(now, view.Clock, way, true, lumps, ref sum);
                    }
                }

                if (steady)
                    fill = Left(off, now.A.Reach[0]) * Even(rule, ref here.Air, 0) + Left(off, now.A.Reach[1]) * Even(rule, ref here.Air, 1);
            }

            here.Cover = Math.Max(Sat(here.Air.Low), sum.Heap);
            if (beyond > 0f && showers != null && showers.SamePlace(view))
                here.Shower = beyond * CloudShowers.On(showers, way);
            here.Outflow = sum.Outflow;
            here.OutflowWay = sum.OutflowWay;
            here.Swell = sum.Swells / Math.Max(sum.Weight, 0.35f);
            if (!steady)
                return true;
            here.Under = now == null ? CloudFalls.UnderAll(here.Air.Low) : CloudFalls.Under(sum.Foot, CloudFalls.Closing(here.Air.Low, here.Swell), fill, rule.Depth);
            // (None of the three out of open sky. A tower that leans rains out of its base, and not out of what hangs over beside it. What the planet's map gives is that already.)
            here.Shower = Math.Max(here.Shower, sum.Shower * here.Under);
            // (As the maps have them: PSFloor.)
            here.Steady = CloudFalls.SteadyMost * here.Under * here.Air.Steady * Sat(1f + 0.9f * here.Swell);
            here.Drizzle = here.Under * here.Air.Drizzle * Sat(1f + 0.5f * here.Swell);
            return true;
        }

        // What part of the small (or the medium) cloud is laid out as an even share where the cells of that size end: PSFloor has the same.
        private static float Left(float off, float reach)
        {
            float drawn = 1f - CellRule.Ease(0.6f, 1f, off / Math.Max(reach, 1f));
            return 1f - drawn * drawn;
        }

        private static float Even(CellRule rule, ref Condition air, int kind)
        {
            rule.Even(ref air, kind, out float thick, out _);
            return thick;
        }

        private static void Cells(CloudInterval now, double clock, Vector3 way, bool steady, bool lumps, ref CloudFalls.Sum sum)
        {
            CellRule rule = now.Rule;
            int[] near = _near ?? (_near = new int[512]);
            Dome[] domes = _domes ?? (_domes = new Dome[CellRule.DomesMost]);
            // (The small ones never rain; there is only cloud of theirs for steady rain to come out of.)
            for (int kind = 2; kind >= (steady ? 0 : 1); kind--)
            {
                // Includes the far end of a patch that changed lifetime.
                int got = now.A.Of(kind).Near(way, near), count = Math.Min(now.A.Count[kind], now.B.Count[kind]);
                for (int i = 0; i < got; i++)
                {
                    if (near[i] >= count || Array.IndexOf(near, near[i], 0, i) >= 0)
                        continue;       // (a place can be in two boxes' list at once)
                    Cell one = now.At(kind, near[i], clock);
                    // (The width under which no lump of a cell is drawn, from where the picture is taken: CloudInterval.Join.)
                    float least = lumps ? 2.4f * 0.0018f * (float)Math.Sqrt((one.Way - now.Foot).LengthSquared() * rule.Radius * rule.Radius + now.Above * now.Above) : 1e9f;
                    CloudFalls.Add(rule, ref one, way, steady, least, domes, ref sum);
                }
            }
        }

        /// <summary>The storms within so many metres of a place, the strongest first. Gives how many. `rate`: how fast the weather's clock is running: so many seconds of it to one of the player's, 0 while it stands still.</summary>
        public static int Storms(Vector3 way, float within, Storm[] into, out double rate)
        {
            CloudInterval now = CloudCells.Now;
            double clock;
            using (ConditionsView view = Conditions.Take())
            {
                clock = view.Clock;
                rate = view.Rate;
                if (now == null || !view.Weather)
                    return 0;
            }

            int found = 0;
            lock (now.Gate)
            {
                CellRule rule = now.Rule;
                for (int kind = 2; kind >= 1 && rule != null; kind--)
                {
                    int count = Math.Min(now.A.Count[kind], now.B.Count[kind]);
                    for (int n = 0; n < count; n++)
                    {
                        if (Math.Max(now.A.Cells[kind][n].Charge, now.B.Cells[kind][n].Charge) < 0.03f)
                            continue;
                        Cell one = now.At(kind, n, clock);
                        if (one.Charge < 0.03f || (one.Way - way).Length() * rule.Radius > within)
                            continue;
                        var storm = new Storm
                        {
                            Way = one.Way, Charge = one.Charge, Base = one.Base, Height = one.Height, Radius = one.Radius, Lean = one.Lean,
                            Moves = now.A.Cells[kind][n].Round == now.B.Cells[kind][n].Round ? (now.B.Cells[kind][n].Way - now.A.Cells[kind][n].Way) * (rule.Radius / (float)Math.Max(now.To - now.From, 1e-3)) : one.Drift * rule.Radius,
                        };
                        // (With no room left the weakest makes way for it, or it is passed over. What was in the caller's array before is never looked at: it used to be taken for a storm of now.)
                        bool full = found == into.Length;
                        if (full && into[found - 1].Charge >= storm.Charge)
                            continue;
                        int at = full ? found - 1 : found++;
                        while (at > 0 && into[at - 1].Charge < storm.Charge)
                        {
                            into[at] = into[at - 1];
                            at--;
                        }

                        into[at] = storm;
                    }
                }
            }

            return found;
        }

        public static int Storms(Vector3 way, float within, Storm[] into) => Storms(way, within, into, out _);

        /// <summary>Whether the cells round a place are known one by one: it lies well within what is drawn. (Further off there is only how many of them there are: CellOdds, CloudShowers.)</summary>
        public static bool Knows(Vector3 way)
        {
            CloudInterval now = CloudCells.Now;
            if (now == null)
                return false;
            lock (now.Gate)
                return now.Rule != null && now.Foot != Vector3.Zero && (now.Foot - way).Length() * now.Rule.Radius < 0.5f * Math.Min(now.A.Reach[1], now.A.Reach[2]);
        }

        [ThreadStatic] private static Storm[] _heard;

        /// <summary>How often the storms within so many metres of a place flash, times a minute, at a setting of 1 and a time speed of 1. Only where the cells are known (Knows).</summary>
        public static float Flashes(Vector3 way, float within)
        {
            Storm[] heard = _heard ?? (_heard = new Storm[64]);
            float sum = 0f;
            for (int n = Storms(way, within, heard) - 1; n >= 0; n--)
                sum += heard[n].Charge;
            return sum * KindLimit.FullStorm;
        }
    }
}
