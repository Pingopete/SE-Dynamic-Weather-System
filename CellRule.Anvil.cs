using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>A storm's anvil at one moment, as CloudInterval hangs it in the high sheet's map.</summary>
    internal struct AnvilShape
    {
        public Vector3 Way;         // the middle of its top: a direction from the planet's middle
        public Vector3 Along;       // the way the wind up there draws it out, one long
        public float Amount;        // 0 to 1: how much of it there is
        public float Top;           // metres over the low ground
        public float Radius;        // metres
        public float Core;          // half the width of the tower that still stands under it, metres (0: none is left)
        public float Stretch;       // so many times as long down the wind as across
        public float Old;           // 0 to 1: how far it has gone thin and ragged
    }

    /// <summary>
    /// The anvils. A storm's tower spreads out against the top of the weather once it gets near it, and what has spread is
    /// ice that stays where it is when the tower under it rains itself out and falls together: so an anvil goes by the
    /// greatest height its tower gets to in its life, not by the height of the moment, and it outlives the tower. It grows
    /// wider and thinner, the wind up there takes it away, it turns ragged and is gone in the first half of the patch's
    /// next round.
    /// </summary>
    internal sealed partial class CellRule
    {
        // How long an anvil outlives its tower, a share of the life.
        private const float AnvilOutlives = 0.5f;

        // How old an anvil is as soon as no tower feeds it any more.
        private const float Unfed = 0.85f;

        // A large cell's own anvil, and the one that the patch's last cell left. Both come of one rule, from a cell's draw and the air where it is now, so that where one round passes into the next
        // the anvil the old tower had and the one it leaves are the same to the last bit; and nothing has to be kept or saved. (The last round's cell is worked out again from its draw, as it would
        // stand had it gone on: where it began in its patch, and the wind carrying it on from there.)
        private void Anvils(CellField air, CellSet set, ref Cell cell, int[] near)
        {
            double period = cell.Ends - cell.Born;
            cell.OwnAnvil = Anvil(air, set, cell.Way, cell.Draw, period, cell.Age, cell.Radius, near);
            cell.Anvil = cell.OwnAnvil.Amount;
            cell.LeftAnvil = default(AnvilShape);
            if (cell.Age >= AnvilOutlives)
                return;
            uint key = Mix(Mix(_seed + (uint)cell.Kind * 0x9E3779B9u) ^ (uint)cell.Patch), before = Mix(key ^ (uint)(cell.Round - 1) * 0x85EBCA6Bu);
            float age = cell.Age + 1f;
            Vector3 way = PlaceOf(air, cell.Kind, Lattice(cell.Patch, _patches[cell.Kind]), before, period, age);
            cell.LeftAnvil = Anvil(air, set, way, before, period, age, 0f, near);
        }

        // The anvil of a large cell of a draw at an age (over 1: its tower is gone), whose tower stands at `way` or would stand there had it gone on. `tower`: half the width of what stands of the tower now, metres.
        // (How strong the cell is and how much of its patch it fills follow Shape, less what its neighbours do to it: a large cell's neighbours change only how near the rim of its own ground it is,
        // and that hardly matters to one in the middle of its ground, as large cells are.)
        private AnvilShape Anvil(CellField air, CellSet set, Vector3 way, uint draw, double period, float age, float tower, int[] near)
        {
            if (!New)
                return AnvilBefore(air, set, way, draw, period, age, tower, near);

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
            // (And only a tower that has gone through its lid has one: that is what brings it up against the top. Where the lid itself stood just under the top, as over high ground in the north and south, every
            // plain heap that stopped at its lid had an anvil: three of four belonged to no storm. The towers of the warm lands, with far more room over them, stopped at six tenths of it and had none.)
            float amount = Sky.Less(8) ? 0f : Capped(reached, own, lid, room) * Ease(0.25f, 0.5f, age) * (1f - Ease(1f, 1f + AnvilOutlives, age)) * Ease(0.002f, 0.02f, low);
            float there = 1f - Ease(0.6f, 1f, (way - set.Foot).Length() * Radius / Math.Max(set.Reach[2], 1f));
            // (Where it is and how large are worked out also before there is any of it, so that the interval it comes in knows where it begins: CloudInterval.Hang.)
            if (there <= 0f)
                return anvil;

            // It leans by the shear over how fast its tower rose (Shape), and as the tower falls together the wind up there takes it away: the shear over the wind lower down that the tower's foot goes with.
            // (Little by little, from the time its tower begins to sink to a little after its end: begun all at once, the turn in its path was cut short by the straight lines of the intervals, a jump of 175 m.)
            Vector3 shear = Conditions.Along(way, at.ShearE, at.ShearN);
            Vector3 lean = CloudLean(shear, strength, own / Depth);
            float blows = lean.Length();
            anvil.Way = Vector3.Normalize(way + lean * (reached / Radius) + shear * (float)(Drifted(age) * Math.Min(period, _rides[2]) / Radius));
            anvil.Along = blows > 1e-4f ? lean / blows : Conditions.East(way);
            anvil.Amount = amount;
            anvil.Top = at.Base + reached;
            // (From a little over the tower's own width to nearly twice that as long as the tower stands, and a little wider yet after. At four times, and as long again down the wind, one hid a third of the way round to the horizon;
            // at nearly three times one was a sixth of the planet's radius wide, and by itself looked like a whole weather system from orbit.)
            anvil.Radius = Math.Min(Wide(own), widest) * swollen * (float)Math.Sqrt(keep) * (AirRules.AnvilBegins + AirRules.AnvilSpreads * (Sat((age - 0.35f) / 0.65f) + 0.6f * Sat((age - 1f) / AnvilOutlives))) * there;
            anvil.Core = tower;
            anvil.Stretch = 1f + AirRules.AnvilStretch * Math.Min(blows, 0.25f);
            // (Once the tower lets go of it nothing feeds it: it thins to a veil in fibres, also before the tower's time is out (DrawAnvil). As solid as before it hung over the last of the tower like a cloud of another kind.)
            anvil.Old = Math.Max(Ease(0.62f, 1f + AnvilOutlives, age), Unfed * Ease(0.86f, 1f, age));
            return anvil;
        }

        // How much of an anvil a tower makes that gets to `own` of itself and has got to `reached` of that: it has to go through its lid and come near the top of the weather.
        private float Capped(float reached, float own, float lid, float room) => Ease(AirRules.AnvilFrom, AirRules.AnvilFrom + 0.15f, reached / Math.Max(room, 1f)) * Sat((own - 1.15f * lid) / (0.2f * Depth));

        // Apply only to the drawing copy, after StormGrowth. The ice continues
        // to track the maximum rise and shear independently of the live column.
        internal AnvilShape DrawAnvil(ref Cell cell)
        {
            if (!New)
                return DrawAnvilBefore(ref cell);

            AnvilShape cap = cell.OwnAnvil;
            float radius = Math.Min(cell.Radius, cap.Core), old = cap.Old;
            cap.Core = 0f;
            cap.Old = Math.Max(old, Unfed);     // (as long as nothing is found to feed it)
            if (radius < 9f || cap.Radius <= 0f || cell.Height <= 0f)
                return cap;

            Piece main = MainColumn(ref cell, cell.Height, Unit(cell.Draw, 19u) * 6.283f);
            // Centre thickness of the sheet alone in PSAnvils. Follow the lean
            // to that underside, stopping at the present crown as it subsides.
            float sheet = Depth * (0.025f + 0.13f * (1f - 0.6f * old));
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
            contact *= 1f - Ease(0.88f, 0.97f, cell.Age);
            cap.Old = Math.Max(old, Unfed * (1f - contact));
            cap.Way = Vector3.Normalize(Vector3.Lerp(cap.Way, crown, contact));
            cap.Core = main.Wide * (radius / cell.Radius) * contact;
            return cap;
        }

        /// <summary>How deep the drawing hangs an anvil under its own top at a place so far from its middle, metres: the same sum as PSAnvils in CloudMaps.hlsl.</summary>
        internal float AnvilDeep(ref AnvilShape cap, Vector3 off)
        {
            float along = Vector3.Dot(off, cap.Along), far = off.Length(), across = (float)Math.Sqrt(Math.Max(far * far - along * along, 0f)), core = Math.Max(cap.Core, 1f), wide = Math.Max(cap.Radius, 1f);
            float down = Sat(along / (wide * cap.Stretch)), x = along / (along > 0f ? cap.Stretch : 0.7f), y = across / (1f + 0.5f * down), in1 = Sat(1f - (float)Math.Sqrt(x * x + y * y) / wide);
            float flare = Sat(1f - far / (2.4f * core));
            return Depth * (0.025f + (1f - 0.6f * cap.Old) * (0.055f * Ease(0f, 0.4f, in1) + 0.075f * in1 * in1 * in1)) + Math.Min(0.2f * Depth, core) * Sat(5.35f * cap.Core / wide) * (1f - Ease(0.3f, 0.8f, cap.Old)) * flare * flare;
        }

        // How far the wind up there has taken an anvil from over its tower's foot, in lives at the shear's speed: it takes it at nothing until 0.85 of the life, for until then it hangs on its tower, at the whole of the shear from 1.2, and between those at a speed that rises smoothly (the integral of Ease).
        private static float Drifted(float age)
        {
            const float from = 0.85f, to = 1.2f;
            float t = Sat((age - from) / (to - from));
            return (to - from) * (t * t * t - 0.5f * t * t * t * t) + Math.Max(age - to, 0f);
        }
    }
}
