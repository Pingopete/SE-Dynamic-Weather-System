using System;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    // A storm can remain alive for hours while a change in its air takes the
    // calculated radius through zero in seconds. Limit the geometry after the
    // activation thresholds. Keep the weather clock, wind and cell seeds intact.
    internal static class StormGrowth
    {
        private const int Large = 2;

        // Both sets are ordered by patch. The worker reads only the immutable
        // endpoints of the published interval. No history grows with flight time.
        public static void Continue(CellRule rule, CellSet next, CloudInterval previous, CellSet start)
        {
            if (previous == null && start == null) return;
            bool first = start == null;
            CellSet source = first ? previous.A : start;
            float seconds = (float)Math.Max(0.0, next.Clock - (first ? previous.To : start.Clock));
            float share = first ? MathHelper.Clamp((float)((next.Clock - previous.From) / (previous.To - previous.From)), 0f, 1f) : 0f;
            int p = 0;
            bool moved = false;
            for (int i = 0; i < next.Count[Large]; i++)
            {
                ref Cell cell = ref next.Cells[Large][i];
                while (p < source.Count[Large] && source.Cells[Large][p].Patch < cell.Patch) p++;
                if (p == source.Count[Large]) break;
                Cell old = source.Cells[Large][p];
                if (cell.Patch != old.Patch) continue;
                if (first)
                {
                    Cell end = previous.B.Cells[Large][p];
                    if (old.Round != end.Round)
                    {
                        // The successor inherits only the former tower's anvil.
                        AnvilShape left = Between(old.OwnAnvil, end.LeftAnvil, share);
                        if (cell.Round == end.Round) cell.LeftAnvil = left;
                        else if (cell.Round == old.Round) cell.OwnAnvil = left;
                        cell.Anvil = cell.OwnAnvil.Amount;
                        continue;
                    }
                    old = previous.At(Large, p, Math.Min(next.Clock, previous.To));
                    old.OwnAnvil = Between(old.OwnAnvil, end.OwnAnvil, share);
                    old.LeftAnvil = Between(old.LeftAnvil, end.LeftAnvil, share);
                    // The range fade belongs to the viewer. Do not accumulate the
                    // faded radius when travelling with a paused weather clock.
                    if (source.Foot != next.Foot)
                    {
                        float was = Visibility(old.Way, source, rule.Radius);
                        float now = Visibility(old.Way, next, rule.Radius);
                        if (was < 0.01f || now < 0.01f) continue;
                        float ratio = now / was;
                        old.Radius *= ratio;
                        old.Spread *= ratio;
                        old.OwnAnvil.Radius *= ratio;
                        old.OwnAnvil.Core *= ratio;
                    }
                }

                // A new cell at the same location has its own lifetime and draw.
                float life = (float)(cell.Ends - cell.Born);
                float change = seconds / Math.Min(150f, 0.07f * life);
                if (old.Round != cell.Round)
                {
                    if (old.Round + 1 == cell.Round)
                        LimitCap(ref cell.LeftAnvil, old.OwnAnvil, rule, change, seconds);
                    continue;
                }

                float height = rule.Depth * change;
                float width = rule.Spacing[Large] * 0.42f * change;
                // A mature storm losing its supporting air should erode even
                // when it is well short of the end of its nominal lifetime.
                if (old.Radius > 0.1f * rule.Spacing[Large] && cell.Radius < old.Radius)
                    cell.Ragged = Math.Max(cell.Ragged, 1f - cell.Radius / old.Radius);
                cell.Height = Approach(old.Height, cell.Height, height);
                cell.Radius = Approach(old.Radius, cell.Radius, width);
                cell.Spread = Approach(old.Spread, cell.Spread, width);
                cell.Body = Approach(old.Body, cell.Body, height);
                cell.Filled = Approach(old.Filled, cell.Filled, change);
                cell.Vigour = Approach(old.Vigour, cell.Vigour, change);
                cell.Ragged = Approach(old.Ragged, cell.Ragged, change);
                cell.Lean = Approach(old.Lean, cell.Lean, change);
                // Reconstructing the whole track in today's wind can otherwise
                // transport a tower several kilometres in a single update.
                Vector3 way = Travel(old.Way, cell.Way, 100f * seconds / rule.Radius);
                moved |= cell.Way != way;
                cell.Way = way;

                LimitCap(ref cell.OwnAnvil, old.OwnAnvil, rule, change, seconds);
                LimitCap(ref cell.LeftAnvil, old.LeftAnvil, rule, change, seconds);
                cell.Anvil = cell.OwnAnvil.Amount;
            }
            if (moved)
                next.Large.Fill(next.Cells[Large], next.Count[Large], rule.Radius, 1.25f * rule.Spacing[Large]);
        }

        /// <summary>
        /// A cloud that is there already rides on from where it was, on the wind it stands in now. Where the rule has it by the wind of this moment (CellRule.PlaceOf reckons its whole way anew each time) it is brought to little by
        /// little: a wind that turns bends its way from here on, and does not swing the way it has come. (Swung so, one large cloud in twenty went 5 m/s and one in a hundred 9 m/s off its own wind for no cause that could be seen.)
        /// Done before the cells are shaped, so that each has the air of the place it stands in.
        /// </summary>
        public static void Rides(CellRule rule, CellField air, CellSet next, CloudInterval previous, CellSet start, int kind)
        {
            if (previous == null && start == null || AirRules.CellsHome <= 0f) return;
            bool first = start == null;
            CellSet source = first ? previous.A : start;
            float seconds = (float)Math.Max(0.0, next.Clock - (first ? previous.To : start.Clock));
            if (first) seconds = 0f;
            float share = first ? MathHelper.Clamp((float)((next.Clock - previous.From) / Math.Max(previous.To - previous.From, 1e-3)), 0f, 1.25f) : 0f;
            Cell[] cells = next.Cells[kind], from = source.Cells[kind], to = first ? previous.B.Cells[kind] : null;
            int count = next.Count[kind], many = first ? Math.Min(source.Count[kind], previous.B.Count[kind]) : source.Count[kind], parts = CellRule.Threads;
            Parallel.For(0, parts, part =>
            {
                int n = (int)((long)count * part / parts), end = (int)((long)count * (part + 1) / parts);
                if (n >= end) return;
                // (Both are in the order of their patches.)
                int p = 0, last = many;
                while (p < last) { int mid = (p + last) >> 1; if (from[mid].Patch < cells[n].Patch) p = mid + 1; else last = mid; }
                for (; n < end; n++)
                {
                    while (p < many && from[p].Patch < cells[n].Patch) p++;
                    if (p == many) return;
                    if (from[p].Patch != cells[n].Patch) continue;
                    Vector3 was;
                    if (first)
                    {
                        if (to[p].Round != cells[n].Round) continue;
                        was = from[p].Round == to[p].Round ? Vector3.Normalize(from[p].Way + (to[p].Way - from[p].Way) * share) : to[p].Way;
                    }
                    else
                    {
                        if (from[p].Round != cells[n].Round) continue;
                        was = Vector3.Normalize(from[p].Way + air.Transport(from[p].Way, kind) * (seconds / rule.Radius));
                    }

                    float gap = (cells[n].Way - was).Length() * rule.Radius;
                    cells[n].Way = Travel(was, cells[n].Way, (AirRules.CellsHome + gap / 900f) * seconds / rule.Radius);
                }
            });
        }

        private static float Visibility(Vector3 way, CellSet set, float radius)
            => 1f - CellRule.Ease(0.6f, 1f, (way - set.Foot).Length() * radius / Math.Max(set.Reach[Large], 1f));

        private static float Approach(float from, float to, float limit) => MathHelper.Clamp(to, from - limit, from + limit);

        private static Vector3 Approach(Vector3 from, Vector3 to, float limit)
        {
            Vector3 by = to - from;
            return by.LengthSquared() <= limit * limit ? to : from + by * (limit / by.Length());
        }

        private static Vector3 Travel(Vector3 from, Vector3 to, float limit)
        {
            if ((to - from).LengthSquared() <= limit * limit) return to;
            if (limit <= 0f) return from;
            // Follow the tangent even for opposing directions. A normalised
            // linear blend could stall or flip when the two cancel out.
            Vector3 tangent = to - from * Vector3.Dot(from, to);
            if (tangent.LengthSquared() < 1e-10f) tangent = Conditions.East(from);
            return Vector3.Normalize(from + Vector3.Normalize(tangent) * Math.Min(limit, 1f));
        }

        private static void LimitCap(ref AnvilShape cap, AnvilShape old, CellRule rule, float change, float seconds)
        {
            // Invisible endpoints have no reliable orientation or altitude.
            if (old.Amount <= 0f || old.Radius <= 0f)
            {
                cap.Amount = Math.Min(cap.Amount, change);
                return;
            }
            if (cap.Radius <= 0f || cap.Amount <= 0f)
            {
                cap = old;
                cap.Amount = Math.Max(0f, old.Amount - change);
                cap.Core = Math.Max(0f, old.Core - change * 0.42f * rule.Spacing[Large]);
                return;
            }
            cap.Amount = Approach(old.Amount, cap.Amount, change);
            cap.Radius = Approach(old.Radius, cap.Radius, change * 0.85f * rule.Spacing[Large]);
            cap.Core = Approach(old.Core, cap.Core, change * 0.42f * rule.Spacing[Large]);
            cap.Top = Approach(old.Top, cap.Top, change * 0.4f * rule.Depth);
            cap.Stretch = Approach(old.Stretch, cap.Stretch, change * 1.5f);
            cap.Way = Travel(old.Way, cap.Way, 125f * seconds / rule.Radius);
            cap.Along = Travel(old.Along, cap.Along, change);
        }

        // Sample the same endpoint interpolation as VSSwells.
        private static AnvilShape Between(AnvilShape a, AnvilShape b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            if (a.Radius <= 0f) { b.Amount *= t; return b; }
            if (b.Radius <= 0f) { a.Amount *= 1f - t; return a; }
            a.Way = Vector3.Normalize(Vector3.Lerp(a.Way, b.Way, t));
            Vector3 along = Vector3.Lerp(a.Along, b.Along, t);
            if (along.LengthSquared() > 1e-6f) a.Along = Vector3.Normalize(along);
            a.Amount += (b.Amount - a.Amount) * t;
            a.Top += (b.Top - a.Top) * t;
            a.Radius += (b.Radius - a.Radius) * t;
            a.Core += (b.Core - a.Core) * t;
            a.Old += (b.Old - a.Old) * t;
            a.Stretch += (b.Stretch - a.Stretch) * t;
            return a;
        }
    }
}
