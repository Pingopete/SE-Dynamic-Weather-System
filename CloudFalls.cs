using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What falls out of the new clouds over a place: one rule for the three kinds of rain. The shaders have the same (Rains in
    /// CloudSky.hlsl, with what the maps hold of it: PSFloor and PSDomes in CloudMaps.hlsl), and the two must be kept alike.
    ///
    /// Steady rain and drizzle come out of cloud and never out of open sky: the conditions say how hard they are in the country
    /// round about, the cells whether there is cloud over this very place. A shower comes out of one strong cell and stands under
    /// it. A shower is the hardest of the three and has the largest drops; drizzle has the finest.
    ///
    /// Nothing here remembers anything: any thread may ask, for any place.
    /// </summary>
    internal static class CloudFalls
    {
        // How soft the edge of the steady rain under the edge of its cloud is, metres where the weather is 5,700 m deep. (Not more than the maps know of outside a cloud: MarginOf in CloudShape.hlsl.)
        private const float Soft = 150f;

        // The hardest steady rain against the hardest shower. (The model gives off a good third as much water under steady rain as under a shower. Half is kept here: rain by the
        // hour out of a front is the rain most often stood in, and it has to look like more than a drizzle.)
        public const float SteadyMost = 0.6f;

        /// <summary>What the cells over a place come to, added up one after another (Add).</summary>
        internal struct Sum
        {
            public Vector3 Wind;            // to be filled in before: the wind that carries the cells there, m/s
            public float Swells, Weight;    // the even sheet's swells
            public float Foot;              // how far inside the foot of the nearest cloud the place is, metres; less than nothing: so far outside
            public float Shower;            // 0 to 1
            public float Outflow;           // 0 to 1: the rim of a storm's cold air is going over
            public Vector3 OutflowWay;      // which way it blows
            public float Heap;              // 0 to 1: how far the place is under a tall cell: what hides the sun over somebody standing there
        }

        public static Sum None => new Sum { Foot = -1e6f };

        private static float Sat(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        /// <summary>
        /// One cell's part in what there is over a place. `steady`: whether it matters that there is cloud right over it, for any rain to come out of. `least`: no lump on a cell narrower than this is
        /// drawn, metres (CloudInterval.Join): those low on its sides are cloud over the place too. `domes`: room to work in, CellRule.DomesMost of them.
        /// </summary>
        public static void Add(CellRule rule, ref Cell one, Vector3 way, bool steady, float least, Dome[] domes, ref Sum sum)
        {
            float off = (one.Way - way).Length() * rule.Radius;
            if (one.Kind > 0)
            {
                float wide = 1.25f * rule.Spacing[one.Kind], part = 1f - off * off / (wide * wide);
                if (part > 0f)
                {
                    part *= part;
                    sum.Swells += part * one.Even;
                    sum.Weight += part;
                }

                if (one.Radius > 1f)
                    sum.Heap = Math.Max(sum.Heap, Sat(1.5f - off / one.Radius) * Sat(one.Height / (0.25f * rule.Depth)));
            }

            if (one.Kind == 2 && one.Pool > 0.01f && one.PoolRadius > 1f)
            {
                float rim = off / one.PoolRadius, blows = one.Pool * CellRule.Ease(0.5f, 1f, rim) * (1f - CellRule.Ease(1.05f, 1.35f, rim));
                if (blows > sum.Outflow)
                {
                    // (The storm goes with the wind and takes its cold air along. In front of it the two add up, and the edge comes over with a blow; behind it they are against each other and little is
                    // felt of the edge that goes by there: once the rain has passed the air is cold and still.)
                    Vector3 outward = Vector3.Normalize(way - one.Way + new Vector3(1e-6f, 0f, 0f));
                    float wind = sum.Wind.Length(), behind = wind > 0.01f ? 0.5f - 0.5f * Vector3.Dot(outward, sum.Wind) / wind : 0f;
                    blows *= 1f - 0.85f * Sat(wind / 3f) * behind;
                    if (blows > sum.Outflow)
                    {
                        sum.Outflow = blows;
                        sum.OutflowWay = outward;
                    }
                }
            }

            // (The highest part of a cell that leans stands well to one side of its foot. What the maps hold is all of it; whoever asks takes only as much as has cloud right over it: Under.)
            float soft = Soft * rule.Depth / CellRule.StockDepth, wide1 = Math.Max(one.Radius, one.Spread), foot = -1e6f;
            // Rains and NewRains sharpen even weak showers above 0.002.
            bool rains = one.Rain > 0.002f && off < 1.5f * one.Radius + one.Lean.Length() * one.Height, covers = steady && sum.Foot < 0.4f * soft && off < 1.3f * wide1 + soft;
            if (!rains && !covers)
                return;
            int made = rule.Domes(ref one, 0f, 1e9f, domes);
            for (int n = 0; n < made; n++)
            {
                ref Dome dome = ref domes[n];
                if (dome.Radius <= 0f)
                    continue;
                Vector3 from = (way - dome.At) * rule.Radius;
                // (InsideAt in CloudMaps.hlsl at the height of the base: a column is tucked in a little at its foot.)
                if (covers)
                    foot = Math.Max(foot, 0.83666f * dome.Radius - from.Length());
                if (rains && dome.Rain > 0f)
                    sum.Shower = Math.Max(sum.Shower, dome.Rain * Sat(1f + Inside(ref dome, from) / ShowerRim(dome.Radius, rule.Depth)));
            }

            if (!covers)
                return;
            // (The lumps stand out by a quarter of the cell's width at the most, and there are hundreds of them: they are only worked out where they can decide it.)
            if (foot < 0.4f * soft && foot > -0.25f * wide1 - soft && least < 0.5f * wide1)
            {
                made = rule.Domes(ref one, 0f, least, domes);
                for (int n = 0; n < made; n++)
                {
                    ref Dome ball = ref domes[n];
                    if (ball.Ball < 0.5f || ball.Radius <= 0f)
                        continue;
                    // Outside a ball PSDomes doubles the distance. Beyond the soft
                    // edge even a ball directly overhead contributes nothing.
                    float centre = ball.Height - ball.Radius;
                    if (Math.Abs(centre) >= ball.Radius + 0.3f * soft)
                        continue;
                    // VSDomes carries the whole ball along with its centre.
                    Vector3 moved = Vector3.Normalize(ball.At + ball.Leans * (centre / rule.Radius));
                    float inside = ball.Radius - (float)Math.Sqrt(((way - moved) * rule.Radius).LengthSquared() + centre * centre);
                    foot = Math.Max(foot, inside < 0f ? 2f * inside : inside);
                }
            }

            sum.Foot = Math.Max(sum.Foot, foot);
        }

        /// <summary>Over how many metres a shower goes from all of it to none at its side, out from the column it falls from (PSDomes in CloudMaps.hlsl has the same): a quarter of the column's
        /// width, and not more than 60 m where the weather is 5,700 m deep, so that the track it leaves on the ground has a sharp edge.</summary>
        public static float ShowerRim(float radius, float depth) => Math.Min(0.25f * radius, 60f * depth / CellRule.StockDepth) + 1f;

        // How far inside a column a place is at the height where it is furthest inside, metres (less than nothing: outside at any height): the greatest of what InsideAt in CloudMaps.hlsl gives up the column.
        private static float Inside(ref Dome dome, Vector3 off)
        {
            float off2 = off.LengthSquared(), offLean = Vector3.Dot(off, dome.Leans), lean2 = dome.Leans.LengthSquared(), radius = dome.Radius, height = Math.Max(dome.Height, 1f), best = -1e6f;
            float far = (float)Math.Sqrt(off2) - (float)Math.Sqrt(lean2) * height;
            if (far > 1.5f * radius + 1f)
                return best;
            float round = Math.Max(Math.Min(height, radius), 1f), foot = Math.Min(0.4f * height, 0.9f * radius);
            const int heights = 14;
            for (int n = 0; n <= heights; n++)
            {
                float z = height * n / heights, up = z / height, below = 1f - Sat(z / foot);
                float d = (float)Math.Sqrt(Math.Max(off2 - 2f * z * offLean + z * z * lean2, 0f));
                float wide = radius * (float)Math.Sqrt(1f - 0.3f * below * below) * (1f - 0.3f * up * up) * (1f + dome.Waist * (float)Math.Sin(6.2831853f * z / (1.9f * radius) + dome.Turn) * Sat(z / (0.6f * radius)));
                float dn = d / wide, zc = Math.Max(z - (height - round), 0f) / round;
                float k0 = (float)Math.Sqrt(dn * dn + zc * zc) + 1e-5f, k1 = (float)Math.Sqrt(dn * dn / (wide * wide) + zc * zc / (round * round)) + 1e-7f;
                best = Math.Max(best, k0 * (1f - k0) / k1);
            }

            return best;
        }

        /// <summary>
        /// How much of the rain there is to come down there is at a place, 0 under open sky to 1 under cloud, with a soft edge. `foot`: see Sum. `closing`: how far one even sheet closes there what
        /// the cells leave open (Closing). `fill`: how thick the cloud is laid there that is too small or too far off to be known cell by cell (it hides 1 - exp(-fill) of the sky: PSFloor).
        /// </summary>
        public static float Under(float foot, float closing, float fill, float depth)
        {
            float over = Math.Max(Sat(0.6f + foot * CellRule.StockDepth / (Soft * depth)), Sat(2.5f * closing));
            return fill > 0f ? 1f - (1f - over) * (float)Math.Exp(-fill) : over;
        }

        /// <summary>How far the even sheet closes the sky, 0 to 1: where low cloud fills nearly all of it, and round the swells, out where the sheet is thick and in where it is thin (PSFloor has the same).</summary>
        public static float Closing(float low, float swell) => CellRule.Ease(0.93f, 0.995f, low + 0.035f * swell * Sat(8f * (1f - low)));

        /// <summary>The same for a piece of country many clouds wide: the share of it that has cloud over it. (Measured over the cells where the model has steady rain. It is a little over what is asked for where the sky is half full, and a little under it toward a full one, where lanes are left open.)</summary>
        public static float UnderAll(float low)
        {
            low = Sat(low);
            return Math.Max(low * (1.35f - 0.4f * low), CellRule.Ease(0.93f, 0.995f, low));
        }

        /// <summary>
        /// What part of what comes out of the cloud already falls at a place up in it: all of it at the base, nothing at the top of the sheet, as it forms all the way down. Mountains stand in the cloud, and
        /// have their rain or snow there. (RainSetsOut in CloudRain.hlsl has the same, and the height of the sheet from PSFloor.) `over`: how far over the base the place is, metres; `swell`: CloudHere.Swell.
        /// </summary>
        public static float Ramp(ref Condition air, float swell, float depth, float over)
        {
            if (over <= 0f)
                return 1f;
            float sheet = CellRule.SheetTop(ref air, depth), closing = Closing(air.Low, swell);
            float rise = swell * Math.Min(0.16f * sheet, 260f * depth / CellRule.StockDepth) * (1f - 0.4f * air.Layered);
            return Sat(1f - over / Math.Max(0.12f * depth, sheet * (0.55f + 0.45f * closing) + 1.2f * rise));
        }

        /// <summary>The three kinds as one: how hard it rains, 0 to 1, before cores, gusts and drying up.</summary>
        public static float Rate(float steady, float shower, float drizzle) => Math.Max(Math.Max(steady, shower), 0.2f * drizzle);

        /// <summary>How large the drops are against the owner's setting, by which kind of rain brings how much of the water: drizzle fine, steady rain middling, a shower's large, the larger the harder it comes down. 1 where nothing falls.</summary>
        public static float Drops(float steady, float shower, float drizzle)
        {
            float fine = 0.2f * drizzle, all = steady + shower + fine;
            return all < 1e-3f ? 1f : (0.85f * steady + (0.95f + 0.3f * shower) * shower + 0.45f * fine) / all;
        }
    }
}
