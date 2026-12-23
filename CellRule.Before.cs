using System;
using VRageMath;

namespace WeatherSurfaces
{
    // The cells of the weather from before the new one ("New weather (trial)" off), word for word as they were: how a cell stands, how it leans, and its anvil. It goes when the old weather goes.
    internal sealed partial class CellRule
    {
        // How high the even sheet stood over the base where the sky is full: the lid's height, or the layered deck's where that is what there is.
        private static float SheetTopBefore(ref Condition at, float depth)
        {
            float lid = Math.Max(at.Lid - at.Base, 0.02f * depth) * 0.86f;
            return Mixed(lid, Math.Max(lid, at.Deck * 0.88f), at.Layered);
        }

        private void ShapeBefore(CellField air, CellSet set, ref Cell cell, bool isLarge, Vector3 foot, int[] near)
        {
            int kind = cell.Kind;
            air.At(cell.Way, out Condition at, out _, out _);
            float lid = Math.Max(at.Lid - at.Base, 0.02f * Depth), room = Math.Max(at.Top - at.Base, lid);
            float rising = Math.Max(at.Rising, Still), low = Sat(at.Low);
            cell.Base = at.Base;
            cell.Freeze = at.Freeze;
            if (low <= 0.002f)
                return;

            Neighbours(set, cell.Way, isLarge, near, out float rim, out float held, out float lifted);
            cell.Rim = rim;
            float closed = Sat(-at.Open), open = Sat(at.Open), rows = Sat(at.Rows), apart = Spacing[2];

            // How much ground the cells have to cover here. Where they keep to rims or to rows there is less room for them, and they stand closer in it.
            float share = Mixed(1f, 0.7f, open) * Mixed(1f, 0.5f, rows);
            float wanted = -(float)Math.Log(1f - Math.Min(low / share, 0.985f)), natural = Natural(ref at, lid, room, out float naturalMedium);

            // First more of the patches have a cell (active), then the cells get wider (swollen), then they run together (filled).
            // (Heaps stand in groups with clear ground between, the largest in the middle and small ones round about, and not one beside the other at even distances: so how much of its ground a patch is asked to fill, how strong its cell is,
            // and which of them have one first, go partly by a number that it shares with its neighbours. Over the whole sky it comes to what it was; and the fuller the sky the less there is of it.)
            float shared = isLarge ? 0f : Shared(ref cell), grouped = 0.95f * (1f - Ease(0.45f, 0.9f, low)) * (1f - rows);
            float asked = wanted / Math.Max(natural, 0.01f), filled = Ease(1.35f, 2.6f, (float)Math.Sqrt(Math.Max(asked / Math.Max(1f - (float)Math.Exp(-1.6f * asked), 0.05f), 1f)));
            // (Heaps that only stand close to each other in a group stay heaps: into one sheet they run where the whole sky is as full.)
            asked *= isLarge ? 1f : (float)Math.Exp(grouped * shared - 0.2f * grouped * grouped);
            float active = 1f - (float)Math.Exp(-1.6f * asked), wider = (float)Math.Sqrt(Math.Max(asked / Math.Max(active, 0.05f), 1f)), swollen = Math.Min(wider, 1.35f), closing = Ease(0.93f, 0.995f, low);
            filled *= 1f - rows * (1f - closing);       // (rows stay rows: they close only where the whole sky does)
            cell.Filled = filled;

            float rank = Unit(cell.Draw, 5u), keep = Ease(rank - 0.12f, rank + 0.12f, active * 1.24f - 0.12f);
            keep *= 1f - open * Ease(0.13f * apart, 0.27f * apart, rim);
            if (rows > 0.01f)
                keep *= Mixed(1f, Ease(0.3f, 0.7f, Row(cell.Way, near)), rows);
            if (!isLarge)
                keep *= 1f - 0.8f * held;
            keep = Sat(keep);

            float strength = rising * Middling[kind] * (float)Math.Exp(Uneven[kind] * (isLarge ? Bell(cell.Draw, 6u) : 0.5f * shared + 0.87f * Bell(cell.Draw, 6u))) * (1f + 0.5f * lifted);
            strength *= Mixed(0.5f, 1f, keep);
            cell.Strength = strength * Ends(cell.Age);
            // (No cell gets much higher than its patch lets it be wide: a narrow stream of rising air is mixed away into the air round it before it gets far.)
            float widest = 0.45f * Spacing[kind], height = Held(Climb(strength, lid, room, at.Unstable), Tallest[kind] * widest);
            float radius = Math.Min(Wide(height), widest) * swollen, spread = radius;
            float own = height;         // (how high its own air gets it, before a sheet it stands in raises it)
            if (isLarge)
            {
                // The cold air that comes down with a storm's rain and runs out over the ground all round it: it begins a little before the rain is at its hardest, spreads for as long as the storm
                // lasts, and goes where the storm goes. So a place in the storm's way has the gust first, then the rain, then still cold air. (It used to be laid where the patch's last storm had
                // stood, kilometres behind it in any wind, and met the next one's rain by chance.)
                cell.Pool = Ease(0.35f, 0.6f, own / Depth) * Ease(0.32f, 0.45f, cell.Age) * (1f - Ease(0.93f, 1f, cell.Age)) * keep;
                cell.PoolRadius = (0.25f + 0.45f * (float)Math.Sqrt(Sat((cell.Age - 0.32f) / 0.6f))) * apart;
            }

            // A sheet. The medium cells carry it: each has a flat body that spreads until it runs together with its neighbours', as high as the lid (or as the deck of layered cloud, where that is what there is). The cells themselves stand out of it only as its lumps and swells, no higher over it than they are wide.
            float even = Unit(cell.Draw, 7u), firm = filled * (1f - 0.75f * Sat(at.Unstable * Math.Max(rising - 0.6f, 0f)));
            float body = filled * SheetTopBefore(ref at, Depth);
            height = Math.Max(height, body + filled * Math.Min(0.14f * body, 0.7f * radius) * (0.2f + 1.2f * even) * (1f - 0.75f * at.Layered));
            body *= 0.88f + 0.24f * even;
            if (kind == 0)
                radius = Math.Max(radius, closed * filled * Spacing[0]);
            if (kind == 1)
            {
                float rest = (asked / Math.Max(active, 0.05f) - swollen * swollen) * natural / Math.Max(naturalMedium, 0.005f) + swollen * swollen;
                spread = Math.Max(Math.Min(radius / swollen * (float)Math.Sqrt(Math.Max(rest, 1f)), 1.45f * Spacing[1]), filled * Spacing[1] * 1.4f * Sat(wanted / 3.4f));
            }

            // Where the sky is quite full there are no bodies: one even sheet closes it, with the cells as its swells (PSFloor), and only what stands well out of it is drawn.
            spread *= 1f - closing;

            // Closed cells: none reaches over the rim of the large patch it stands in, which leaves a clear line along it.
            if (closed > 0.01f)
            {
                float most = Math.Max(rim + apart * Mixed(-0.05f, 0.1f, Sat((low - 0.6f) / 0.4f)) + (1f - closed) * (1f - closed) * 2f * apart, 0f);
                radius = Math.Min(radius, most);
                spread = Math.Min(spread, most);
            }

            float grows = Mixed(GrowsTo(cell.Age), (float)Math.Sqrt(Ends(cell.Age)), filled), widens = Mixed(WidensTo(cell.Age), Ends(cell.Age), filled);
            float there = 1f - Ease(0.6f, 1f, (cell.Way - foot).Length() * Radius / set.Reach[kind]);
            cell.Height = height * grows * Mixed(0.4f, 1f, keep);
            cell.Body = body * grows;
            float shown = widens * (float)Math.Sqrt(keep) * there;
            // (What would not show over the sheet is left out.)
            cell.Radius = radius * shown * Mixed(1f, Ease(Mixed(0.02f, 0.2f, closing), Mixed(0.06f, 0.45f, closing), (height - body) / Math.Max(body, 1f)), filled * filled);
            cell.Spread = spread * shown;
            cell.Even = (2f * even - 1f) * Ends(cell.Age);
            cell.Vigour = Sat(strength * 0.5f * (1f - Ease(0.55f, 0.9f, cell.Age))) * (1f - 0.7f * firm);
            cell.Ragged = Sat(Ease(0.6f, 0.95f, cell.Age) * (1f - filled) + 0.3f * at.Dry * (1f - filled));
            // A shower and its lightning go by how high the cell's own air has climbed by now, and not by the height that a deck gives whatever stands in it: what falls out of a deck is
            // its steady rain, and it has no lightning. Lightning wants more: ice high up in it, so a top well over the freezing level; a real climb through the lid; and cloud warm enough low down
            // for drops to form and be carried up into the frost, so none out of cloud that is frozen from its base. (It went by the height over freezing alone: grey rain flashed more
            // than summer storms did, and cold low sheets four times as often as the tropics.) And air that goes on rising of itself once it is through the lid: the one heap in a thousand
            // that is thrown through it on a fair day, where the air above is as good as settled, has none.
            float up = own * grows * Mixed(0.4f, 1f, keep);
            float rainsFrom = RainsFrom(at.Dry);
            cell.Rain = Ease(rainsFrom, rainsFrom + RainsOver, up / Depth) * Ease(0.3f, 0.42f, cell.Age) * (1f - Ease(0.8f, 0.97f, cell.Age)) * Sat(cell.Radius / (0.1f * Depth));
            cell.Charge = Sat((at.Base + up - Math.Max(at.Base, at.Freeze)) / (0.35f * Depth) - 0.2f) * Sat((up - 1.1f * lid) / (0.25f * Depth)) * Sat(1f + (at.Freeze - at.Base) / (0.3f * Depth)) * GoesOn(at.Unstable);
            cell.Charge *= cell.Charge;
            // (A large cell's anvil, and the one its patch's last cell left, go by the greatest height the tower gets to in its life: CellRule.Anvil.cs, after this.)
            cell.Lean = CloudLeanBefore(Conditions.Along(cell.Way, at.ShearE, at.ShearN), strength, own / Depth);
            cell.Rain = Math.Min(cell.Rain * Rains, 1f);
        }

        private static Vector3 CloudLeanBefore(Vector3 shear, float strength, float climb)
        {
            Vector3 lean = shear * (0.35f / (12f * (float)Math.Sqrt(Math.Max(strength, 0.4f))));
            float limit = Mixed(0.38f, 0.68f, Ease(0.08f, 0.75f, climb));
            float start = 0.6f * limit;
            float slope2 = lean.LengthSquared();
            if (slope2 <= start * start) return lean;

            float slope = (float)Math.Sqrt(slope2);
            float excess = slope - start;
            float tilted = start + excess * (limit - start) / (excess + limit - start);
            return lean * (tilted / slope);
        }

        private AnvilShape AnvilBefore(CellField air, CellSet set, Vector3 way, uint draw, double period, float age, float tower, int[] near)
        {
            var anvil = default(AnvilShape);
            air.At(way, out Condition at, out _, out _);
            float lid = Math.Max(at.Lid - at.Base, 0.02f * Depth), room = Math.Max(at.Top - at.Base, lid);
            float rising = Math.Max(at.Rising, Still), low = Sat(at.Low), open = Sat(at.Open), rows = Sat(at.Rows);
            float share = Mixed(1f, 0.7f, open) * Mixed(1f, 0.5f, rows);
            float wanted = -(float)Math.Log(1f - Math.Min(low / share, 0.985f)), natural = Natural(ref at, lid, room, out _);
            float asked = wanted / Math.Max(natural, 0.01f), active = 1f - (float)Math.Exp(-1.6f * asked);
            float wider = (float)Math.Sqrt(Math.Max(asked / Math.Max(active, 0.05f), 1f)), swollen = Math.Min(wider, 1.35f);
            float filled = Ease(1.35f, 2.6f, wider) * (1f - rows * (1f - Ease(0.93f, 0.995f, low)));
            float rank = Unit(draw, 5u), keep = Ease(rank - 0.12f, rank + 0.12f, active * 1.24f - 0.12f) * (1f - open);
            if (rows > 0.01f)
                keep *= Mixed(1f, Ease(0.3f, 0.7f, Row(way, near)), rows);
            keep = Sat(keep);

            float strength = rising * Middling[2] * (float)Math.Exp(Uneven[2] * Bell(draw, 6u)) * Mixed(0.5f, 1f, keep);
            float widest = 0.45f * Spacing[2], own = Held(Climb(strength, lid, room, at.Unstable), Tallest[2] * widest);
            // The greatest height it has got to by this age: it climbs until nearly half its life, then stands, then falls together; what it got to stays.
            float reached = own * Mixed(0.4f, 1f, keep) * Mixed(Ease(-0.05f, 0.42f, age), (float)Math.Sqrt(Ease(0f, 0.14f, age)), filled);
            // (It comes as the tower nears the top of the weather, and spreads out over some minutes: by its height alone it came in two and a half.)
            float amount = Ease(0.75f, 0.9f, reached / Math.Max(room, 1f)) * Ease(0.25f, 0.5f, age) * (1f - Ease(1f, 1f + AnvilOutlives, age)) * Ease(0.002f, 0.02f, low);
            float there = 1f - Ease(0.6f, 1f, (way - set.Foot).Length() * Radius / Math.Max(set.Reach[2], 1f));
            // (Where it is and how large are worked out also before there is any of it, so that the interval it comes in knows where it begins: CloudInterval.Hang.)
            if (there <= 0f)
                return anvil;

            // It leans by the shear over how fast its tower rose (Shape), and as the tower falls together the wind up there takes it away: the shear over the wind lower down that the tower's foot goes with.
            // (Little by little, from three quarters of the tower's life to a little after its end: begun all at once, the turn in its path was cut short by the straight lines of the intervals, a jump of 175 m.)
            Vector3 shear = Conditions.Along(way, at.ShearE, at.ShearN);
            Vector3 lean = CloudLeanBefore(shear, strength, own / Depth);
            float blows = lean.Length();
            anvil.Way = Vector3.Normalize(way + lean * (reached / Radius) + shear * (float)(DriftedBefore(age) * period / Radius));
            anvil.Along = blows > 1e-4f ? lean / blows : Conditions.East(way);
            anvil.Amount = amount;
            anvil.Top = at.Base + reached;
            // (From a little over the tower's own width to four times that as long as the tower stands, and wider yet after.)
            anvil.Radius = Math.Min(Wide(own), widest) * swollen * (float)Math.Sqrt(keep) * (1.5f + 2.5f * Sat((age - 0.35f) / 0.65f) + 1.5f * Sat((age - 1f) / AnvilOutlives)) * there;
            anvil.Core = tower;
            anvil.Stretch = 1f + 12f * Math.Min(blows, 0.25f);
            anvil.Old = Ease(0.62f, 1f + AnvilOutlives, age);
            return anvil;
        }

        private AnvilShape DrawAnvilBefore(ref Cell cell)
        {
            AnvilShape cap = cell.OwnAnvil;
            float radius = Math.Min(cell.Radius, cap.Core);
            cap.Core = 0f;
            if (radius < 9f || cap.Radius <= 0f || cell.Height <= 0f)
                return cap;

            Piece main = MainColumn(ref cell, cell.Height, Unit(cell.Draw, 19u) * 6.283f);
            // Centre thickness of the sheet alone in PSAnvils. Follow the lean
            // to that underside, stopping at the present crown as it subsides.
            float sheet = Depth * (0.025f + 0.13f * (1f - 0.6f * cap.Old));
            float join = cap.Top - cell.Base - sheet;
            float contact = 1f - Ease(-0.25f * sheet, 0.1f * sheet, join - main.High);
            if (contact <= 0f || join <= 0f)
                return cap;

            Vector3 east = Conditions.East(cell.Way), north = Vector3.Cross(east, cell.Way);
            Vector3 foot = Vector3.Normalize(cell.Way + (east * main.X + north * main.Y) / Radius);
            Vector3 crown = Vector3.Normalize(foot + cell.Lean * (Math.Min(join, main.High) / Radius));
            // Release the cap smoothly as it blows away. Never pull a distant
            // remnant back across the sky to meet a new tower.
            float offset = (crown - cap.Way).Length() * Radius;
            contact *= 1f - Ease(main.Wide, 2f * main.Wide, offset);
            contact *= 1f - Ease(0.72f, 0.88f, cell.Age);
            cap.Way = Vector3.Normalize(Vector3.Lerp(cap.Way, crown, contact));
            cap.Core = main.Wide * (radius / cell.Radius) * contact;
            return cap;
        }

        private static float DriftedBefore(float age)
        {
            const float from = 0.75f, to = 1.1f;
            float t = Sat((age - from) / (to - from));
            return (to - from) * (t * t * t - 0.5f * t * t * t * t) + Math.Max(age - to, 0f);
        }
    }
}
