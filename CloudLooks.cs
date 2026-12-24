using System;
using System.Collections.Generic;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Five cloud body looks are blended by LooksAt in CloudShape.hlsl. The two high
    /// looks belong to the cirrus and storm contributions in PSVeil, even at the
    /// same height as a tower crown. They have their own noise scales.
    ///
    /// What each look is made of is Built, and is not for the owner. He has four sliders a look (Set), each a multiple of what is
    /// built in: so a change to Built is seen by everybody, whatever is in their settings file.
    ///
    /// The numbers are for the stock planet. The first edge, and how hard, go with the root of the weather's depth; the second edge with the root too, but no larger than here.
    /// </summary>
    internal static class CloudLooks
    {
        private const int BodyLooks = 5;
        // Keep the five saved slider slots in their historical order. Only the
        // shader's body slot 3 now reads the new Crown controls instead of Ice.
        internal const int Cirrus = 3, Crown = 5, Anvil = 6;
        internal static readonly int[] MenuOrder = { 0, 1, 2, Crown, 4, Cirrus, Anvil };
        private static int BodyLook(int k) => k == 3 ? Crown : k;
        public const int Looks = 7, Numbers = 12, Sliders = 4;
        public static readonly string[] Names = { "Grey sheet", "Fair-weather heap", "Tower", "Cirrus wisps", "Dying cloud", "Tower crown", "Anvil head" };
        public static readonly string[] Colours = { "yellow", "green", "red", "light blue", "violet", "orange", "pink" };
        public static readonly string[] Keys = { "Sheet", "Heap", "Tower", "Ice", "Scrap", "Crown", "Anvil" };

        // size (metres to a block of noise: its lumps are a fifth of that), strength, reach (in lumps), kind (0 rounded heads, 1 broad lobes, 2 soft swells, 3 streaks); the same for the second;
        // metres from nothing to solid; m/s the noise goes up; what the look has of its own (the sheet: how much of its swells its underside has; scraps: so many times as wide as high); how thick (1: light loses a fortieth in a metre, a cloud that can be seen into; heaped cloud is thicker, and has a hard face)
        public static readonly float[][] Built =
        {
            new[] { 1300f, 2.0f, 0.5f, 2f, 420f, 1.8f, 0.4f, 2f, 40f, 0f, 1f, 1f },
            new[] { 1200f, 1.5f, 0.6f, 1f, 340f, 1.8f, 1.0f, 0f, 8f, 1.5f, 1f, 2.5f },
            new[] { 1900f, 1.5f, 0.6f, 1f, 420f, 1.8f, 1.0f, 0f, 8f, 4f, 1f, 2.5f },
            new[] { 2400f, 1.2f, 0.7f, 3f, 600f, 1.0f, 0.6f, 3f, 220f, 0f, 4f, 0.35f },
            new[] { 760f, 1.5f, 0.68f, 2f, 235f, 1.1f, 0.48f, 2f, 95f, -0.25f, 1.15f, 0.38f },
        };

        // ---- the owner's sliders: each multiplies what is built in. 1 is as built, 0 none of it.

        private static readonly string[] SetKeys = { "Strength", "Size", "Soft" };
        private static readonly string[] OwnKeys = { "Under", "Small", "Small", "Long", "Small", "Small", "Long" };
        private static readonly string[] SetLabels = { "Strength (x)", "Size (x)", "Softness (x)" };
        private static readonly string[] OwnLabels = { "Swells underneath (x)", "Small heads (x)", "Small heads (x)", "Length along wind (x)", "Fine shreds (x)", "Fine swells (x)", "Length along wind (x)" };
        public static readonly float[] Least = { 0f, 0.2f, 0f, 0f }, Most = { 3f, 4f, 4f, 3f };

        public static string SetKey(int look, int n) => n < 3 ? SetKeys[n] : OwnKeys[look];
        public static string Label(int look, int n) => n < 3 ? SetLabels[n] : OwnLabels[look];

        /// <summary>What the owner has set, for each look: strength, size, softness, and the look's own. (The settings table reads and writes these: wxEdge...)</summary>
        public static readonly float[][] Set = { Ones(), Ones(), Ones(), Ones(), Ones(), Ones(), Ones() };

        /// <summary>The numbers in use: what is built in with what is set worked into it. Put sees to that, each time.</summary>
        public static readonly float[][] Now = Copy(Built);

        /// <summary>Whether the cloud has any edges to work out at all. With every look's strength at 0 it has none, and is drawn as with the switch off.</summary>
        public static bool On
        {
            get
            {
                float most = 0f;
                for (int k = 0; k < Looks; k++)
                    most = Math.Max(most, Set[k][0]);
                return Resolved.Now.WxEdges && most > 0f;
            }
        }

        // The numbers there were in the settings file when each of the sixty was a slider. They are passed over, so that nobody goes on seeing the edges of an old build.
        private static readonly string[] Were = { "OneSize", "OneStrength", "OneReach", "OneKind", "TwoSize", "TwoStrength", "TwoReach", "TwoKind", "Soft", "Rise", "Stretch", "Thick" };

        /// <summary>The names that are no longer used, with `more` before them (Settings.Retired).</summary>
        public static string[] Retired(params string[] more)
        {
            var names = new List<string>(more) { "wxLook" };
            foreach (string key in Keys)
                foreach (string number in Were)
                    names.Add("wxLook" + key + number);
            return names.ToArray();
        }

        private static float[] Ones() => new[] { 1f, 1f, 1f, 1f };

        private static readonly float[] Unset = Ones();

        private static float[][] Copy(float[][] of)
        {
            var copy = new float[of.Length][];
            for (int n = 0; n < of.Length; n++)
                copy[n] = (float[])of[n].Clone();
            return copy;
        }

        // The mean of each kind of noise, over its whole block: an edge moves the surface by as much as the noise is off this, so that edges neither add cloud nor take any away.
        private static readonly float[] Mean = { 0.375f, 0.384f, 0.512f, 0.413f };

        private static float Outward(Vector4 edge)
        {
            return Math.Min(Mean[MathHelper.Clamp((int)(edge.W + 0.5f), 0, 3)] * edge.Y, 1f) * edge.Z * 0.2f * edge.X;
        }

        private static void Work(bool on)
        {
            for (int k = 0; k < BodyLooks; k++)
            {
                // (Without edges the numbers are the built-in ones, whatever the sliders say: all strengths at zero should give the same picture as the switch being off.)
                float[] built = Built[k], set = on ? Set[BodyLook(k)] : Unset, now = Now[k];
                // (Up to 1 the strength is how hard the noise bites, and past that how far it goes: past 1 a bite cannot get harder, only flat-topped.)
                float bites = Math.Min(set[0], 1f), goes = Math.Max(set[0], 1f), small = k != 0 ? set[3] : 1f;
                now[0] = built[0] * set[1];
                now[1] = built[1] * bites;
                // Keep the erosion of a dying cell shallow even with very wide noise.
                if (k == 4) goes /= Math.Max(1f, set[1]);
                now[2] = built[2] * goes;
                now[3] = built[3];
                now[4] = built[4] * set[1];
                now[5] = built[5] * bites;
                now[6] = built[6] * goes * small;
                now[7] = built[7];
                now[8] = built[8] * set[2];
                now[9] = built[9];
                now[10] = k == 0 ? built[10] * set[3] : built[10];
                // (A look that is turned down to nothing is bare cloud, and as thick as that.)
                now[11] = 1f - (1f - built[11]) * bites;
            }
        }

        /// <summary>
        /// How wide one cell of the cloud's picture is at a metre's distance, metres. The noise of the edges is read as blurred as that: heads smaller than a cell
        /// came out another way with each frame's lines of sight, and at a coarse draw scale far cloud was covered in glittering grains.
        /// </summary>
        public static float Cell { get; private set; }

        /// <summary>What Cell is multiplied by: below 1 sharper and less steady, above 1 the other way.</summary>
        private static float Blur = 1f;

        // Edge filtering must follow the renderer that supplies the rays.
        // Detail 1 was calibrated at eight pixels (DrawContract.Lid). The
        // budget scales with area, so linear spacing changes by its square root.
        public static void SeenBy(float lens, int width, float detail, Vector4 shift, Vector4 real)
        {
            if (detail > 0f && width > 0)
            {
                Cell = 2f * lens * (8f / width) * Blur / (float)Math.Sqrt(detail);
                return;
            }

            // Only the classic drawing accumulates samples across frames.
            float lines = real.X > 1f && real.W > 0f ? MathHelper.Clamp(1f / real.W, 1f, real.X * real.X) : 1f;
            Cell = 2f * lens * shift.Z * Blur / (float)Math.Sqrt(lines);
        }

        // High sheets have fibres on a map, independent of the five body slots.
        private static Vector4 Fibre(float[] set, float big, float root)
        {
            return new Vector4(2400f * set[1] * root, 600f * set[1] * Math.Min(root, 1f),
                set[0], 1750f * Math.Max(4f * set[3], 0.2f) * big);
        }

        internal static void PutHigh(Vector4[] into, int at, float big)
        {
            bool on = On;
            float[] veil = on ? Set[Cirrus] : Unset, head = on ? Set[Anvil] : Unset;
            float root = (float)Math.Sqrt(big);
            into[at] = Fibre(veil, big, root);
            into[at + 1] = Fibre(head, big, root);
            into[at + 2] = new Vector4(veil[2], head[2], 220f * root * veil[2], 220f * root * head[2]);
        }

        /// <summary>The fifteen numbers the shaders want, from `at` on; gives how far an edge can stand out of the bare shape at the most, metres.</summary>
        public static float Put(Vector4[] into, int at, float depth)
        {
            return PutBounded(into, at, depth, float.MaxValue);
        }

        /// <summary>The same for the looks of what stands by itself, heaps and towers: their edges are looked for all round every dome. The even sheet's own can be set far wider, and are held to a third of its thickness (CloudAt).</summary>
        internal static float Stands { get; private set; }

        internal static float PutBounded(Vector4[] into, int at, float depth, float sheet)
        {
            bool on = On;
            Work(on);
            float big = depth / CellRule.StockDepth, root = (float)Math.Sqrt(big), fine = Math.Min(root, 1f), most = 0f, stands = 0f;
            for (int k = 0; k < BodyLooks; k++)
            {
                float[] v = Now[k];
                into[at + k] = new Vector4(v[0] * root, v[1], v[2], v[3]);
                into[at + BodyLooks + k] = new Vector4(v[4] * fine, v[5], v[6], v[7]);
                // (And as hard as bare cloud, which is 15 m from nothing to solid: CloudAt.)
                float soft = Math.Max(v[8] * root, 1f), bare = 15f * big;
                into[at + 2 * BodyLooks + k] = new Vector4(bare * (float)Math.Pow(soft / bare, Math.Min(on ? Set[BodyLook(k)][0] : 1f, 1f)), v[9], v[10], v[11]);
                // (Ice is bitten inside its own sheet and never stands out of it; what is torn off a dying cloud stands out no further than the heads of the others, or everything would have to be looked for that far off.
                // 1.34: from near there is a third size, of the second one's making: CloudAt.)
                if (k < 3)
                {
                    float reach = Outward(into[at + k]) + 1.34f * Outward(into[at + BodyLooks + k]);
                    // Sheet only. CloudShape clamps both octaves together to
                    // 0.30 of thickness. PSFloor adds <= 1.2 * 0.16 * swell,
                    // with swell <= 1.5 even extrapolated to 1.25 intervals.
                    // Round 0.30 * 1.288 up, allowing for half-float maps.
                    if (k == 0 && big < 0.5f && sheet > 0f)
                        reach = Math.Min(reach, 16f * (float)Math.Ceiling((0.40f * sheet + 8f) / 16f));
                    most = Math.Max(most, reach);
                    if (k > 0)
                        stands = Math.Max(stands, reach);
                }
            }

            Stands = stands;
            return most;
        }
    }
}
