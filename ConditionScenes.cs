using System;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Made-up weather for the pictures drawn outside the game: eighteen scenes, each laid out round a spot on the offline
    /// planet as the camera there sees it (Sky.TestScene picks one; 0 is today's model as it stands). What is drawn from the
    /// conditions is drawn from them exactly as from the model's own, so a scene shows what a part of the drawing makes of a
    /// kind of weather without waiting for the model to come up with it.
    ///
    /// The heights below are those of weather 9 km deep, which is what the pictures of a storm are drawn with, and go with
    /// the depth asked for. Distances are metres over the ground: to the right in the picture, and away from the camera,
    /// from the middle of the scene. The five views of the storm stand 9 to 13 km short of that middle and see about 12 km
    /// to either side of it.
    ///
    /// The values of each scene belong together: a layer deep enough to rain from where there is steady rain, damp air
    /// where the sky is full, ice above the height of freezing for that air. tools\conditions-check.ps1 holds them to that.
    ///
    /// (A cell of the map is 740 m wide on a planet of 60 km and 12 km on one of 1,000 km. So on a very large planet the scenes that
    /// are the same all over, 1 to 8, 10, 12, 13, 17 and 18, are as they are told here, but the front, the great storm and the mixed scene come
    /// out blurred, as a model on that map would have them.)
    /// </summary>
    internal static class ConditionScenes
    {
        public static readonly string[] Names =
        {
            "today's model", "clear", "fair heaps", "tall heaps", "overcast sheet", "closed cells", "open cells", "rows", "deep rain deck", "front with towers in it",
            "scattered thunderstorms", "one great storm", "high sheet over heaps", "fog", "mixed", "dust storm", "one rain cell in drier air",
            "heavy snowfall", "blowing snow under overcast",
        };

        private const float Told = 9000f;       // the depth of the weather the heights here are told for

        // ---- the kinds of weather the scenes are put together from ----

        // The wind and how it changes with height are told as the picture has them: to the right, and away from the camera.
        private static Condition Kind(float foot, float lid, float low, float rising, float dry, float air, float windRight, float windAway, float shearRight, float shearAway)
        {
            return new Condition
            {
                Base = foot, Lid = lid, Top = 9370f * (0.72f + 0.28f * MathHelper.Clamp((air + 10f) / 35f, 0f, 1f)),
                Low = low, Layered = 0f, Deck = 0f, Open = 0f,
                Rising = rising, Unstable = 0f, Rows = 0f, Dry = dry,
                High = 0f, HighBase = 6600f, HighDeep = 250f, Dust = 0f,
                Air = air, WindE = windRight, WindN = windAway, ShearE = shearRight, ShearN = shearAway,
            };
        }

        private static Condition Clear()
        {
            Condition c = Kind(2200f, 2300f, 0f, 0.5f, 0.85f, 21f, 3f, 1f, 4f, 0f);
            c.Press = 1f;
            return c;
        }

        private static Condition Heaps()
        {
            Condition c = Kind(1200f, 2100f, 0.3f, 1f, 0.5f, 20f, 5f, 1f, 4f, 1f);
            c.Unstable = 0.1f; c.Layered = 0.05f; c.Deck = 300f; c.Press = 0.4f;
            return c;
        }

        private static Condition TallHeaps()
        {
            Condition c = Kind(1100f, 2600f, 0.4f, 1.7f, 0.4f, 22f, 6f, 2f, 6f, 1f);
            c.Unstable = 0.5f; c.Layered = 0.05f; c.Deck = 300f; c.Press = 0.1f;
            return c;
        }

        private static Condition Sheet()
        {
            Condition c = Kind(700f, 1150f, 1f, 0.35f, 0.15f, 12f, 6f, 1f, 5f, 0f);
            c.Layered = 0.9f; c.Deck = 400f; c.Drizzle = 0.15f; c.Press = 0.2f;
            return c;
        }

        private static Condition ClosedCells()
        {
            Condition c = Kind(650f, 1350f, 0.9f, 0.8f, 0.3f, 13f, 6f, 1f, 3f, 0f);
            c.Layered = 0.15f; c.Deck = 250f; c.Open = -1f; c.Press = 0.8f;
            return c;
        }

        private static Condition OpenCells()
        {
            Condition c = Kind(900f, 2800f, 0.35f, 1.3f, 0.4f, 4f, 6f, -7f, 4f, -2f);
            c.Unstable = 0.25f; c.Open = 1f; c.Layered = 0.05f; c.Deck = 300f;
            return c;
        }

        private static Condition InRows()
        {
            // (The wind blows a little to the right and mostly away, so the rows run off into the distance and can be told from a ragged field.)
            Condition c = Kind(900f, 1700f, 0.45f, 1.1f, 0.45f, 16f, 5f, 12f, 2f, 5f);
            c.Rows = 1f; c.Layered = 0.1f; c.Deck = 300f; c.Press = 0.2f;
            return c;
        }

        private static Condition RainDeck()
        {
            Condition c = Kind(500f, 3000f, 1f, 0.6f, 0.05f, 11f, 9f, 2f, 10f, 2f);
            c.Layered = 1f; c.Deck = 5200f; c.Steady = 0.75f; c.Drizzle = 0.2f;
            c.High = 0.6f; c.HighBase = 6800f; c.HighDeep = 900f; c.Press = -0.9f;
            return c;
        }

        private static Condition FrontLine()
        {
            Condition c = Kind(700f, 2600f, 1f, 2.4f, 0.12f, 15f, 8f, 1f, 12f, 1f);
            c.Unstable = 1.25f; c.Layered = 0.65f; c.Deck = 3800f; c.Steady = 0.35f;
            c.High = 0.8f; c.HighBase = 6300f; c.HighDeep = 900f; c.Press = -0.8f;
            return c;
        }

        private static Condition Thunder()
        {
            Condition c = Kind(1100f, 2800f, 0.35f, 1.6f, 0.35f, 26f, 5f, 2f, 12f, 3f);
            c.Unstable = 1.5f; c.Layered = 0.05f; c.Deck = 300f; c.High = 0.15f; c.HighBase = 7200f; c.HighDeep = 400f; c.Press = -0.3f;
            return c;
        }

        private static Condition Storm()
        {
            Condition c = Kind(900f, 2600f, 0.95f, 3.2f, 0.1f, 25f, 6f, 1f, 16f, 2f);
            c.Unstable = 2.2f; c.Layered = 0.25f; c.Deck = 2500f; c.High = 1f; c.HighBase = 6900f; c.HighDeep = 1400f; c.Press = -0.8f;
            return c;
        }

        private static Condition Fog()
        {
            Condition c = Kind(10f, 200f, 1f, 0.05f, 0f, 7f, 1.2f, 0.3f, 3f, 0f);
            c.Layered = 1f; c.Deck = 180f; c.Press = 0.9f;
            return c;
        }

        private static Condition WithHigh(Condition c, float high, float foot, float deep)
        {
            c.High = high;
            c.HighBase = foot;
            c.HighDeep = deep;
            return c;
        }

        // ---- the scenes ----

        // Some kinds of weather one after another, each in full at its place along a line (metres) and eased into the next.
        private struct Stretch
        {
            public float At;
            public Condition Is;
        }

        private static Stretch Here(float kilometres, Condition condition)
        {
            return new Stretch { At = kilometres * 1000f, Is = condition };
        }

        private static Condition Along(Stretch[] stretches, float at)
        {
            if (at <= stretches[0].At)
                return stretches[0].Is;
            for (int n = 1; n < stretches.Length; n++)
            {
                if (at < stretches[n].At)
                    return Eased(stretches[n - 1].Is, stretches[n].Is, (at - stretches[n - 1].At) / (stretches[n].At - stretches[n - 1].At));
            }

            return stretches[stretches.Length - 1].Is;
        }

        private static unsafe Condition Eased(Condition a, Condition b, float t)
        {
            t = MathHelper.Clamp(t, 0f, 1f);
            t = t * t * (3f - 2f * t);
            float* from = (float*)&a, to = (float*)&b;
            for (int n = 0; n < Condition.Numbers; n++)
                from[n] += (to[n] - from[n]) * t;
            return a;
        }

        // What each scene has at a place: so far to the right of its middle, and so far beyond it.
        private static Func<float, float, Condition> Scene(int scene)
        {
            switch (scene)
            {
                case 1: { Condition all = Clear(); return (x, y) => all; }
                case 2: { Condition all = Heaps(); return (x, y) => all; }
                case 3: { Condition all = TallHeaps(); return (x, y) => all; }
                case 4: { Condition all = Sheet(); return (x, y) => all; }
                case 5: { Condition all = ClosedCells(); return (x, y) => all; }
                case 6: { Condition all = OpenCells(); return (x, y) => all; }
                case 7: { Condition all = InRows(); return (x, y) => all; }
                case 8: { Condition all = RainDeck(); return (x, y) => all; }

                case 9:
                {
                    // A cold front coming towards the camera: its line passes through the middle, a little slantwise. Short of it warm
                    // air with heaps, under high cloud that thickens towards it; towers along the line; then the rain deck, thinning out;
                    // and a good way behind, open cells in the cold air.
                    Condition deck = RainDeck(), thinning = RainDeck(), warm = TallHeaps(), cold = OpenCells();
                    warm.Air = 19f;
                    warm.Low = 0.5f;
                    deck.Air = 11f;
                    thinning.Air = 8f; thinning.Deck = 1500f; thinning.Steady = 0f; thinning.Drizzle = 0f; thinning.Low = 0.85f; thinning.Layered = 0.7f; thinning.High = 0.2f; thinning.Lid = 2200f; thinning.Base = 800f; thinning.Dry = 0.2f;
                    var stretches = new[]
                    {
                        Here(-45f, WithHigh(Heaps(), 0.1f, 7000f, 250f)), Here(-18f, WithHigh(Heaps(), 0.45f, 6800f, 400f)), Here(-6f, WithHigh(warm, 0.75f, 6500f, 700f)), Here(-1f, FrontLine()), Here(2f, FrontLine()),
                        Here(8f, deck), Here(17f, thinning), Here(32f, cold),
                    };
                    return (x, y) => Along(stretches, x * 0.26f + y * 0.966f);
                }

                case 10: { Condition all = Thunder(); return (x, y) => all; }

                case 11:
                {
                    // One storm standing by itself, about 8 km across its rising air, the air round it stilled by what sinks about it, and its
                    // top spreading down the high wind, to the right.
                    Condition storm = Storm(), far = Heaps(), calm = Heaps();
                    far.Air = calm.Air = 25f;
                    far.Top = calm.Top = storm.Top;
                    far.ShearE = calm.ShearE = storm.ShearE;
                    calm.Low = 0.12f; calm.Rising = 0.6f; calm.Unstable = 0f;
                    var across = new[] { Here(0f, storm), Here(2f, storm), Here(9f, calm), Here(14f, calm), Here(28f, far) };
                    return (x, y) =>
                    {
                        Condition here = Along(across, (float)Math.Sqrt(x * x + y * y));
                        float drawn = x > 0f ? x / 2.6f : x;        // (the spread top reaches two and a half times as far down the wind as against it)
                        float top = (float)Math.Exp(-(drawn * drawn + y * y) / (9000f * 9000f));
                        here.High = top;
                        here.HighBase = 6900f;
                        here.HighDeep = 250f + 1150f * top;
                        return here;
                    };
                }

                case 12: { Condition all = WithHigh(Heaps(), 0.85f, 6600f, 700f); all.ShearE = 14f; return (x, y) => all; }
                case 13: { Condition all = Fog(); return (x, y) => all; }

                case 14:
                {
                    // From left to right across the picture: clear, fair heaps, a closed deck, a front with towers in it, and the deep rain deck.
                    Condition closed = Sheet();
                    closed.Open = -0.6f; closed.Layered = 0.6f; closed.Rising = 0.6f; closed.Drizzle = 0f; closed.Air = 16f;
                    Condition clear = Clear(), deck = RainDeck();
                    clear.Air = 19f;
                    var stretches = new[] { Here(-18f, clear), Here(-9f, Heaps()), Here(1f, WithHigh(closed, 0.3f, 6600f, 400f)), Here(9f, FrontLine()), Here(11f, FrontLine()), Here(20f, deck) };
                    return (x, y) => Along(stretches, x);
                }

                case 15:
                {
                    // A dust storm over a desert: hot, bone-dry clear air and a gale. Over the camera a thin haze of blowing dust; ahead,
                    // from a kilometre and a half to three kilometres off, the wall of the storm; to the left, a few kilometres off, the
                    // desert ends and the air is clean. (How much dust is the model's to say in the game: Condition.Dust. Told here outright.)
                    Condition desert = Clear();
                    desert.Air = 34f; desert.Dry = 1f; desert.Low = 0f; desert.Rising = 1.3f; desert.WindE = 17f; desert.WindN = 2f;
                    return (x, y) =>
                    {
                        Condition here = desert;
                        float into = MathHelper.Clamp((x + 6000f) / 6000f, 0f, 1f), wall = MathHelper.Clamp((y - 1500f) / 1500f, 0f, 1f), side = MathHelper.Clamp((x + 4000f) / 3000f, 0f, 1f);
                        here.Dust = 0.3f * into * into * (3f - 2f * into) + 0.65f * wall * wall * (3f - 2f * wall) * side * side * (3f - 2f * side);
                        return here;
                    };
                }

                case 16:
                {
                    // One rain cell under a deck, in air that is not so damp: a square of deep, damp rain deck three kilometres
                    // across, from two to five kilometres in front of where the storm views stand (TestAway, 9 km short of the
                    // middle), in a closed but drier sheet. The humidity steps from one to the other at a cell of the map, as the
                    // model's own map has it round a shower: the owner's "box" in the rain of 17 December.
                    Condition sheet = Sheet(), cell = RainDeck();
                    sheet.Dry = 0.3f; sheet.Drizzle = 0f; sheet.Base = cell.Base = 1400f; sheet.Lid = 2200f;
                    float away = -(Sky.TestAway > 0f ? Sky.TestAway : 9000f);
                    return (x, y) => Math.Abs(x) < 1500f && y > away + 2000f && y < away + 5000f ? cell : sheet;
                }

                case 17:
                {
                    Condition snow = RainDeck();
                    snow.Air = -8f;
                    return (x, y) => snow;
                }

                case 18:
                {
                    // No falling snow here. TestLying and TestBlown supply the snow and wind near the camera.
                    Condition cold = Sheet();
                    cold.Air = -8f; cold.Drizzle = 0f; cold.WindE = 18f;
                    return (x, y) => cold;
                }

                case 19:
                {
                    // (For the checks of the rain picture, not among the Names.) A shower over the camera, where the storm views stand: heavy rain for two kilometres
                    // round about, and past its edge fair heaps in clear air. So there is cloud far behind the rain, as in the owner's picture of 22 December.
                    Condition rain = RainDeck(), far = Heaps();
                    var out_ = new[] { Here(0f, rain), Here(1.8f, rain), Here(3.5f, far) };
                    float at = Sky.TestAway > 0f ? Sky.TestAway : 13000f + (Sky.TestStormWide - 5000f) * 1.7f;
                    return (x, y) => Along(out_, (float)Math.Sqrt(x * x + (y + at) * (y + at)));
                }

                default:
                    return null;
            }
        }

        /// <summary>
        /// A scene on the made-up planet, filled and not yet given out: round `middle`, with `right` the way to the right in the
        /// picture there (both directions, one long), for weather so deep (metres) over a low ground of that radius. Null if there is no such scene.
        /// </summary>
        public static Conditions Make(int scene, Vector3 middle, Vector3 right, float lowGround, float depth)
        {
            Func<float, float, Condition> told = Scene(scene), what = Sky.TestSceneOn == 0f ? told : (x, y) => told(x, y + Sky.TestSceneOn);
            if (what == null)
                return null;

            Conditions into = Conditions.Blank();
            into.Key = 0L;
            into.Seed = 0x5CE4E5UL + (ulong)scene;
            into.Clock = Sky.TestSceneClock;
            into.Radius = lowGround;
            into.LowGround = lowGround;
            into.Depth = depth;

            right = Vector3.Normalize(right - middle * Vector3.Dot(right, middle));
            Vector3 away = Vector3.Cross(middle, right);
            // (A wind that blows the same way over the whole of the scene is the planet turning under it, about an axis square to the
            // wind. So told, it is as even over the poles as anywhere: so much to the east in every cell would go round in a ring there.)
            Vector3 toRightTurn = Vector3.Cross(middle, right), toAwayTurn = Vector3.Cross(middle, away);
            float tall = depth / Told;
            Parallel.For(0, Conditions.Tall, y =>
            {
                for (int x = 0; x < Conditions.Wide; x++)
                {
                    // (How far off along the ground, and which way: so the scene goes right round the planet, and comes together on its far side.)
                    Vector3 way = Conditions.Way(x, y);
                    float toRight = Vector3.Dot(way, right), toAway = Vector3.Dot(way, away), side = (float)Math.Sqrt(toRight * toRight + toAway * toAway);
                    float off = (float)Math.Atan2(side, Vector3.Dot(way, middle)) * lowGround, share = side > 1e-9f ? off / side : 0f;
                    Condition here = what(toRight * share, toAway * share);

                    here.Base *= tall; here.Lid *= tall; here.Top *= tall; here.Deck *= tall; here.HighBase *= tall; here.HighDeep *= tall;
                    here.Freeze = Conditions.FreezeHeight(here.Air, depth);
                    here.Snow = Land.Cold(here.Air);
                    // (On the way from one kind of weather to another the rain waits until there is a deep layer for it to fall from.)
                    here.Steady *= MathHelper.Clamp((here.Deck / depth - 0.14f) / 0.12f, 0f, 1f) * MathHelper.Clamp((here.Layered - 0.5f) / 0.1f, 0f, 1f);
                    // (Told as how deep the layered part is; from here on it is how high the even sheet stands: the lid's height, or that layer's where that is what there is.)
                    float stands = 0.86f * Math.Max(here.Lid - here.Base, 0.02f * depth);
                    here.Deck = stands + (Math.Max(stands, 0.88f * here.Deck) - stands) * here.Layered;
                    Vector3 east = Conditions.East(way), north = Conditions.North(way), along = Vector3.Cross(toRightTurn, way), across = Vector3.Cross(toAwayTurn, way);
                    Vector3 wind = along * here.WindE + across * here.WindN, shear = along * here.ShearE + across * here.ShearN;
                    here.WindE = Vector3.Dot(wind, east); here.WindN = Vector3.Dot(wind, north);
                    here.ShearE = Vector3.Dot(shear, east); here.ShearN = Vector3.Dot(shear, north);
                    // (There are two places on the planet where such a wind is still, a quarter of the way round to either side: no rows there.)
                    here.Rows *= MathHelper.Clamp((wind.Length() - 4.5f) / 2.5f, 0f, 1f);
                    into.Cells[x + y * Conditions.Wide] = here;
                }
            });

            return into;
        }

        /// <summary>
        /// For a picture outside the game: gives out the scene that is asked for (Sky.TestScene), round what the picture looks at,
        /// or today's model as it stands.
        /// </summary>
        public static void ForPicture(Vector3 middle, Vector3 right, float lowGround, float depth)
        {
            Conditions.Clear();
            Conditions made = Make((int)(Sky.TestScene + 0.5f), middle, right, lowGround, depth);
            if (made != null)
                Conditions.Publish(made);
            else
                WeatherMap.ConditionsNow();
        }
    }
}
