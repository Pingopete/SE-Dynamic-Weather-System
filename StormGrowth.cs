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
                // (It falls in by 19 m/s of height and 9 of width at the most, and swells by 27 and 12, which is as fast as the strongest towers get on; faster only where it would not be gone in time. Held to 19 and 9 on its way
                // up as well, the storms of a quick front came too late for a fifth of their rain.)
                bool keeps = AirRules.CellsKeep > 0f;
                float grows = keeps ? 0.7f : 1f, goes = keeps ? 0.5f : 1f, last = keeps ? Math.Min(seconds / (float)Math.Max(cell.Ends - next.Clock + seconds, 1e-3), 1f) : 0f;
                cell.Height = Approach(old.Height, cell.Height, cell.Height > old.Height ? grows * height : Math.Max(goes * height, last * (old.Height - cell.Height)));
                cell.Radius = Approach(old.Radius, cell.Radius, cell.Radius > old.Radius ? grows * width : Math.Max(goes * width, last * (old.Radius - cell.Radius)));
                cell.Spread = Approach(old.Spread, cell.Spread, cell.Spread > old.Spread ? grows * width : Math.Max(goes * width, last * (old.Spread - cell.Spread)));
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
                int p = From(from, many, cells[n].Patch);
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
                    // (A storm is brought back the faster the farther it is off, since its cold air and its wet ground lie where the rule has it. The smaller clouds leave nothing behind them, and never need to go back faster than twice CellsHome.)
                    float faster = kind == Large ? gap / 500f : Math.Min(gap / 900f, AirRules.CellsHome);
                    cells[n].Way = Travel(was, cells[n].Way, (AirRules.CellsHome + faster) * seconds / rule.Radius);
                }
            });
        }

        // How fast a small and a medium cloud may change at the most: seconds in which one could come up from nothing to the greatest there is, or go (Seconds, at the stock depth), and never under an eighth of its own life. That
        // is faster than one that lives its ordinary life gets on, some 5 m/s wider and 8 to 13 higher, so that only what the air does to it is held back. (At 180 and 300, and a fifth, there was a tenth less of them.)
        private static readonly float[] Seconds = { 120f, 200f };

        /// <summary>
        /// The same for the small and the medium clouds, which are looked at from much nearer: what the air asks of one may turn within a step (a storm beside it takes its air away, the sheet it stood in goes), but what stands in the
        /// sky comes and goes no faster than air rises. All of its shape goes the same part of the way at once, so that none is left tall and thin; and it is where the rule has it when its time is up.
        /// (Without this one medium cloud in a hundred grew or shrank by 20 to 30 m/s, and the worst by 150.)
        /// </summary>
        public static void Keeps(CellRule rule, CellSet next, CloudInterval previous, CellSet start, int kind)
        {
            if (previous == null && start == null || AirRules.CellsKeep <= 0f) return;
            bool first = start == null;
            CellSet source = first ? previous.A : start;
            float seconds = (float)Math.Max(0.0, next.Clock - (first ? previous.To : start.Clock)), most = Seconds[kind] * (float)Math.Sqrt(rule.Depth / CellRule.StockDepth) * AirRules.CellsKeep;
            float wide = 0.6f * rule.Spacing[kind], tall = CellRule.Tallest[kind] * 0.45f * rule.Spacing[kind], sheet = 1.45f * rule.Spacing[kind];
            Cell[] cells = next.Cells[kind], from = source.Cells[kind];
            int count = next.Count[kind], many = first ? Math.Min(source.Count[kind], previous.B.Count[kind]) : source.Count[kind], parts = CellRule.Threads;
            Parallel.For(0, parts, part =>
            {
                int n = (int)((long)count * part / parts), end = (int)((long)count * (part + 1) / parts);
                if (n >= end) return;
                for (int p = From(from, many, cells[n].Patch); n < end; n++)
                {
                    while (p < many && from[p].Patch < cells[n].Patch) p++;
                    if (p == many) return;
                    ref Cell cell = ref cells[n];
                    if (from[p].Patch != cell.Patch || (first ? previous.B.Cells[kind][p].Round : from[p].Round) != cell.Round || first && from[p].Round != cell.Round) continue;
                    if (cell.Radius <= 0f && cell.Spread <= 0f && from[p].Radius <= 0f && from[p].Spread <= 0f && !first) continue;
                    Cell old = first ? previous.At(kind, p, Math.Min(next.Clock, previous.To)) : from[p];
                    if (first && (source.Foot != next.Foot || source.Reach[kind] != next.Reach[kind]))
                    {
                        // (How it fades at the end of the reach is the viewer's, and no change of the cloud.)
                        float was = Visibility(old.Way, source, rule.Radius, kind), now = Visibility(old.Way, next, rule.Radius, kind);
                        if (was < 0.01f || now < 0.01f) continue;
                        old.Radius *= now / was;
                        old.Spread *= now / was;
                    }

                    float change = seconds / Math.Min(most, 0.125f * (float)(cell.Ends - cell.Born));
                    float asks = Math.Max(Math.Max(Math.Abs(cell.Radius - old.Radius) / wide, Math.Abs(cell.Height - old.Height) / tall), Math.Max(Math.Abs(cell.Spread - old.Spread) / sheet, Math.Abs(cell.Body - old.Body) / tall));
                    asks = Math.Max(Math.Max(asks, Math.Abs(cell.Filled - old.Filled)), (cell.Lean - old.Lean).Length());
                    // (Its rain and its lightning go at their own pace, and are not held back with a cloud that has a long way to go.)
                    cell.Rain = Approach(old.Rain, cell.Rain, 2f * change);
                    cell.Charge = Approach(old.Charge, cell.Charge, 2f * change);
                    if (asks <= change) continue;
                    float part1 = Math.Min(Math.Max(change / asks, seconds / (float)Math.Max(cell.Ends - next.Clock + seconds, 1e-3)), 1f);
                    cell.Radius = old.Radius + (cell.Radius - old.Radius) * part1;
                    cell.Height = old.Height + (cell.Height - old.Height) * part1;
                    cell.Spread = old.Spread + (cell.Spread - old.Spread) * part1;
                    cell.Body = old.Body + (cell.Body - old.Body) * part1;
                    cell.Filled = old.Filled + (cell.Filled - old.Filled) * part1;
                    cell.Even = old.Even + (cell.Even - old.Even) * part1;
                    cell.Vigour = old.Vigour + (cell.Vigour - old.Vigour) * part1;
                    cell.Ragged = old.Ragged + (cell.Ragged - old.Ragged) * part1;
                    cell.Lean = old.Lean + (cell.Lean - old.Lean) * part1;
                }
            });
        }

        // Where in cells that stand in the order of their patches the first is that is not before this patch.
        private static int From(Cell[] cells, int count, int patch)
        {
            int at = 0;
            while (at < count) { int mid = (at + count) >> 1; if (cells[mid].Patch < patch) at = mid + 1; else count = mid; }
            return at;
        }

        private static float Visibility(Vector3 way, CellSet set, float radius, int kind = Large)
            => 1f - CellRule.Ease(0.6f, 1f, (way - set.Foot).Length() * radius / Math.Max(set.Reach[kind], 1f));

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
