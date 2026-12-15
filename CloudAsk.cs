using System;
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
    }

    /// <summary>What the cells give at a place, for whatever on the processor goes by the weather there.</summary>
    internal struct CloudHere
    {
        public Condition Air;           // the conditions at the place
        public float Shower, Steady, Drizzle;   // how hard each of the three kinds of rain comes out of the cloud over the place, 0 to 1 (before cores, gusts and drying up)
        public float Swell;             // -1 to 1: how much thicker or thinner than elsewhere the even sheet is
        public float Outflow;           // 0 to 1: the edge of a storm's cold air is going over
        public Vector3 OutflowWay;      // which way it blows

        public float Rain => Math.Max(Math.Max(Steady, Shower), 0.2f * Drizzle);
    }

    /// <summary>
    /// Asks the cells that are drawn (CloudCells.Now) how hard it rains out of the cloud over a place, where the storms are and
    /// where their cold air blows. The rain is by the same rule as the shaders' (Rains in CloudSky.hlsl, what the maps hold of it
    /// in CloudMaps.hlsl): rain, its sound, what it leaves on the ground, lightning and the picture all come from the same cells.
    ///
    /// Any thread. A place further off than the cells reach has the steady rain and the drizzle of its conditions, and no showers.
    /// </summary>
    internal static class CloudAsk
    {
        [ThreadStatic] private static int[] _near;
        [ThreadStatic] private static Dome[] _domes;

        private static float Sat(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        /// <summary>False: there is no weather to ask.</summary>
        public static bool Over(Vector3 way, out CloudHere here)
        {
            here = new CloudHere();
            double clock;
            using (ConditionsView view = Conditions.Take())
            {
                if (!view.Weather)
                    return false;
                clock = view.Clock;
                here.Air = view.At(way);
            }

            CloudInterval now = CloudCells.Now;
            if (now != null)
                lock (now.Gate)
                    Cells(now, clock, way, ref here);

            // (As the maps have them: PSFloor.)
            here.Steady = here.Air.Steady * Sat(1f + 0.9f * here.Swell);
            here.Drizzle = here.Air.Drizzle * Sat(1f + 0.5f * here.Swell);
            return true;
        }

        private static void Cells(CloudInterval now, double clock, Vector3 way, ref CloudHere here)
        {
            CellRule rule = now.Rule;
            if (rule == null || now.Foot == Vector3.Zero)
                return;
            int[] near = _near ?? (_near = new int[512]);
            Dome[] domes = _domes ?? (_domes = new Dome[CellRule.DomesMost]);
            float sum = 0f, weight = 0f;
            for (int kind = 1; kind < 3; kind++)
            {
                // (By where the cells were as the interval began: they have not gone a box's width since.)
                int got = (kind == 2 ? now.A.Large : now.A.Medium).Near(way, near), count = Math.Min(now.A.Count[kind], now.B.Count[kind]);
                float wide = 1.25f * rule.Spacing[kind];
                for (int i = 0; i < got; i++)
                {
                    if (near[i] >= count || Array.IndexOf(near, near[i], 0, i) >= 0)
                        continue;       // (a place can be in two boxes' list at once)
                    Cell one = now.At(kind, near[i], clock);
                    float off = (one.Way - way).Length() * rule.Radius, part = 1f - off * off / (wide * wide);
                    if (part > 0f)
                    {
                        part *= part;
                        sum += part * one.Even;
                        weight += part;
                    }

                    if (kind == 2 && one.Pool > 0.01f && one.PoolRadius > 1f)
                    {
                        float rim = off / one.PoolRadius, blows = one.Pool * CellRule.Ease(0.5f, 1f, rim) * (1f - CellRule.Ease(1.05f, 1.35f, rim));
                        if (blows > here.Outflow)
                        {
                            here.Outflow = blows;
                            here.OutflowWay = Vector3.Normalize(way - one.Way + new Vector3(1e-6f, 0f, 0f));
                        }
                    }

                    if (one.Rain < 0.01f || off > 1.4f * one.Radius)
                        continue;
                    int made = rule.Domes(ref one, 0f, 1e9f, domes);
                    for (int n = 0; n < made; n++)
                        if (domes[n].Radius > 0f && domes[n].Rain > 0f)
                        {
                            // (PSDomes: as far outside a column as a quarter of it there is still rain, less and less.)
                            float inside = domes[n].Radius - (domes[n].At - way).Length() * rule.Radius;
                            here.Shower = Math.Max(here.Shower, one.Rain * Sat(1f + inside / (0.25f * domes[n].Radius + 1f)));
                        }
                }
            }

            here.Swell = sum / Math.Max(weight, 0.35f);
        }

        /// <summary>The storms within so many metres of a place, the strongest first. Gives how many.</summary>
        public static int Storms(Vector3 way, float within, Storm[] into)
        {
            CloudInterval now = CloudCells.Now;
            if (now == null)
                return 0;
            double clock;
            using (ConditionsView view = Conditions.Take())
                clock = view.Clock;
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
                            Way = one.Way, Charge = one.Charge, Base = one.Base, Height = one.Height, Radius = one.Radius,
                            Moves = now.A.Cells[kind][n].Round == now.B.Cells[kind][n].Round ? (now.B.Cells[kind][n].Way - now.A.Cells[kind][n].Way) * (rule.Radius / (float)Math.Max(now.To - now.From, 1e-3)) : Vector3.Zero,
                        };
                        int at = found < into.Length ? found++ : into.Length - 1;
                        if (at == into.Length - 1 && found == into.Length && into[at].Charge > storm.Charge)
                            continue;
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
    }
}
