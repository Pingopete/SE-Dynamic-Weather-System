using System;
using System.Globalization;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// What can be shown on the planet in false colour in place of the cloud (GLOBAL, "Show"): seven views of today's
    /// model, under the numbers they have always had, and then every field of the conditions, grouped. The colours go from
    /// blue through green to red, and Legend says what they stand for.
    ///
    /// (The number of a view is what the settings file keeps. New ones go at the end.)
    /// </summary>
    internal static class ConditionViews
    {
        internal sealed class View
        {
            public string Name;             // as the list in the menu has it
            public string What;             // what the legend calls it
            public float From, To;          // what blue and red stand for (of a height: as shares of the weather depth)
            public bool OfDepth;
            public string Low, Middle, High;        // and in words, where there are words for them
            public string Unit = string.Empty;
            public Func<Condition, float> Read;     // (null: one of today's model's own, which WeatherMap.Fill reads)
        }

        private static View Share(string name, string what, Func<Condition, float> read, string low = "none", string middle = "half", string high = "all", float from = 0f, float to = 1f)
        {
            return new View { Name = name, What = what, Read = read, From = from, To = to, Low = low, Middle = middle, High = high };
        }

        private static View Height(string name, string what, Func<Condition, float> read, float from, float to)
        {
            return new View { Name = name, What = what, Read = read, From = from, To = to, OfDepth = true, Unit = " m over the low ground" };
        }

        private static View Depth(string name, string what, Func<Condition, float> read, float from, float to)
        {
            return new View { Name = name, What = what, Read = read, From = from, To = to, OfDepth = true, Unit = " m" };
        }

        private static View Amount(string name, string what, Func<Condition, float> read, float from, float to, string unit)
        {
            return new View { Name = name, What = what, Read = read, From = from, To = to, Unit = unit };
        }

        public static readonly View[] All =
        {
            new View { Name = "Cloud" },
            new View { Name = "Ground wetness", What = "How wet the ground is", Low = "dry", Middle = "half", High = "wet" },
            new View { Name = "Warmth", What = "How warm the ground is just now", From = -30f, To = 40f, Unit = " degrees" },
            new View { Name = "Humidity", What = "Water in the air", From = 0f, To = 1.2f },
            new View { Name = "Wind speed", What = "Wind speed", From = 0f, To = 35f, Unit = " m/s" },
            new View { Name = "Lift", What = "How the air moves", Low = "sinking", Middle = "neither", High = "rising" },
            new View { Name = "Height of the ground", What = "Height of the ground", Low = "the lowest", Middle = "half way", High = "the highest" },

            Height("Heights: cloud base", "Height of the cloud base", c => c.Base, 0f, 0.5f),
            Height("Heights: lid", "Height where ordinary rising air is stopped", c => c.Lid, 0f, 0.6f),
            Height("Heights: highest top", "The highest a storm can get", c => c.Top, 0.5f, 1.1f),
            Height("Heights: freezing level", "Height of freezing", c => c.Freeze, -0.2f, 0.5f),

            Share("Low cloud: how much", "How much of the sky low cloud fills", c => c.Low),
            Share("Low cloud: heaps or a layer", "What the low cloud is", c => c.Layered, "separate heaps", "half and half", "one even layer"),
            Depth("Low cloud: depth of its floor", "How deep the floor of a full sky is", c => c.Deck, 0f, 0.65f),
            Share("Low cloud: closed or open cells", "How the cloud is broken", c => c.Open, "closed cells", "neither", "open cells", -1f),
            Share("Low cloud: in rows", "How strongly cloud lines up along the wind", c => c.Rows, "not at all", "half", "fully"),

            Amount("Rising air: strength", "Strength of rising air (1 is an ordinary fair day)", c => c.Rising, 0f, 3f, string.Empty),
            Amount("Rising air: past the lid", "What a cell gains past the lid (0: nothing gets past)", c => c.Unstable, 0f, 2.5f, string.Empty),

            Share("High cloud: how much", "How much of the sky the high sheet fills", c => c.High),
            Height("High cloud: base", "Height of the high sheet", c => c.HighBase, 0.4f, 1f),
            Depth("High cloud: depth", "How deep the high sheet is", c => c.HighDeep, 0f, 0.15f),

            Share("Falling: steady rain", "Steady rain at the ground", c => c.Steady, "none", "half", "the heaviest"),
            Share("Falling: drizzle", "Drizzle from a low sheet", c => c.Drizzle, "none", "half", "the heaviest"),
            Share("Falling: rain or snow", "What falls, where anything does", c => c.Snow, "rain", "sleet", "snow"),

            Amount("Wind: speed at cloud height", "Wind at cloud height", c => (float)Math.Sqrt(c.WindE * c.WindE + c.WindN * c.WindN), 0f, 35f, " m/s"),
            Amount("Wind: east and west", "Wind at cloud height, east and west", c => c.WindE, -25f, 25f, " m/s (under 0 it blows westward)"),
            Amount("Wind: north and south", "Wind at cloud height, north and south", c => c.WindN, -25f, 25f, " m/s (under 0 it blows southward)"),
            Amount("Wind: change with height", "How much the wind differs at the top of the weather", c => (float)Math.Sqrt(c.ShearE * c.ShearE + c.ShearN * c.ShearN), 0f, 25f, " m/s"),

            Share("Air: dryness", "How dry the air is", c => c.Dry, "full of water", "half", "bone dry"),
            Amount("Air: temperature", "Temperature at the low ground's height", c => c.Air, -30f, 40f, " degrees"),
            Share("Air: pressure", "Pressure", c => c.Press, "low", "middling", "high", -1.5f, 1.5f),
            Share("Air: dust", "Dust the wind lifts", c => c.Dust, "none", "half", "the most"),
        };

        /// <summary>The first view that is read from the conditions: the ones before it are today's model's own.</summary>
        public const int First = 7;

        /// <summary>The names, for the list in the menu and in the settings table.</summary>
        public static readonly string[] Names = Array.ConvertAll(All, v => v.Name);

        // What a number of a view comes to from blue (0) to red (1).
        internal static float Place(View view, float value, float depth)
        {
            float scale = view.OfDepth ? depth : 1f;
            return MathHelper.Clamp((value - view.From * scale) / ((view.To - view.From) * scale), 0f, 1f);
        }

        /// <summary>
        /// The view for the whole planet, 0 to 1 a cell, as the weather is shown at this moment (so it slides from step to
        /// step as everything read from the conditions does). False if this view is not one of the conditions'.
        /// </summary>
        public static bool Look(int show, float[] into)
        {
            if (show < First || show >= All.Length)
                return false;

            View view = All[show];
            using (ConditionsView now = Conditions.Take())
            {
                if (!now.Weather)
                {
                    Array.Clear(into, 0, into.Length);
                    return true;
                }

                Condition[] old = now.Old.Cells, next = now.New.Cells;
                float share = now.Share, depth = now.Depth;
                Parallel.For(0, Conditions.Tall, y =>
                {
                    for (int at = y * Conditions.Wide, end = at + Conditions.Wide; at < end; at++)
                    {
                        float value = view.Read(old[at]);
                        if (share > 0f)
                            value += (view.Read(next[at]) - value) * share;
                        into[at] = Place(view, value, depth);
                    }
                });
            }

            return true;
        }

        /// <summary>For the pictures outside the game: the view put into the map the drawing is given, in the place of one of today's model's own (see WeatherMap.Fill). False if there is none to put in.</summary>
        public static bool Paint(int show, byte[] map)
        {
            var field = new float[Conditions.Count];
            if (!Look(show, field))
                return false;

            for (int at = 0; at < field.Length; at++)
                map[at * 4 + 2] = (byte)(field[at] * 255f + 0.5f);
            return true;
        }

        /// <summary>One line saying what the colours stand for; empty while the cloud itself is shown.</summary>
        public static string Legend(int show)
        {
            if (show <= 0 || show >= All.Length)
                return string.Empty;

            float depth = Resolved.Now.WeatherDepthHere;
            if (All[show].OfDepth)
            {
                using (ConditionsView now = Conditions.Take())
                    depth = now.Weather ? now.Depth : depth;
            }

            return Legend(All[show], depth) + ".";
        }

        internal static string Legend(View view, float depth)
        {
            if (view.Low != null)
                return view.What + ": blue " + view.Low + ", green " + view.Middle + ", red " + view.High;

            float scale = view.OfDepth ? depth : 1f, from = view.From * scale, to = view.To * scale;
            string places = to - from < 10f ? "0.0" : "#,0";
            Func<float, string> say = v => v.ToString(places, CultureInfo.InvariantCulture);
            return view.What + ": blue " + say(from) + ", green " + say((from + to) * 0.5f) + ", red " + say(to) + view.Unit;
        }
    }
}
