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
    /// What each look is made of is Built, and is not for the owner. He has sliders for each look (Set), each a multiple of what is
    /// built in: so a change to Built is seen by everybody, whatever is in their settings file. And he chooses each noise's type (Kinds).
    ///
    /// A body look has two levels of noise on its edges, the large one and the fine one on it, and may have a noise of its own on its underside; a high look has one noise.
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
        public const int Looks = 7, Numbers = 12;
        public static readonly string[] Names = { "Stratus (grey sheet)", "Cumulus (small puffy)", "Cumulonimbus (storm tower)", "Cirrus (high ice)", "Dissolving cloud", "Cumulonimbus top", "Anvil" };
        public static readonly string[] Colours = { "yellow", "green", "red", "light blue", "violet", "orange", "pink" };
        public static readonly string[] Keys = { "Sheet", "Heap", "Tower", "Ice", "Scrap", "Crown", "Anvil" };

        // size (metres to a block of noise: its lumps are a fifth of that), strength, reach (in lumps), 0 (its kind: BuiltKinds); the same for the second;
        // metres from nothing to solid; m/s the noise goes up; what the look has of its own (the sheet: how much of its swells its underside has; scraps: so many times as wide as high); how thick (1: light loses a fortieth in a metre, a cloud that can be seen into; heaped cloud is thicker, and has a hard face)
        public static readonly float[][] Built =
        {
            new[] { 1300f, 2.0f, 0.5f, 0f, 420f, 1.8f, 0.4f, 0f, 40f, 0f, 1f, 1f },
            new[] { 1200f, 1.5f, 0.6f, 0f, 340f, 1.8f, 1.0f, 0f, 8f, 1.5f, 1f, 2.5f },
            new[] { 1900f, 1.5f, 0.6f, 0f, 420f, 1.8f, 1.0f, 0f, 8f, 4f, 1f, 2.5f },
            new[] { 2400f, 1.2f, 0.7f, 0f, 600f, 1.0f, 0.6f, 0f, 220f, 0f, 4f, 0.35f },
            new[] { 760f, 1.5f, 0.68f, 0f, 235f, 1.1f, 0.48f, 0f, 95f, -0.25f, 1.15f, 0.38f },
        };

        // An underside with a noise of its own: size, strength and reach, as above.
        private static readonly float[][] BuiltUnder =
        {
            new[] { 900f, 1.6f, 0.4f }, new[] { 420f, 1.4f, 0.5f }, new[] { 900f, 1.5f, 0.5f }, null, new[] { 500f, 1.1f, 0.4f },
        };

        // ---- the types of noise. The shader knows them by these numbers (EdgeBite in CloudShape.hlsl).

        private const int Streaks = 3;
        public static readonly string[] Types = { "Billows", "Lobes", "Smooth swells", "Streaks", "Ridges", "Pits", "Lobes with billows" };
        public static readonly string[] UnderTypes = { "Same as edge", "Billows", "Lobes", "Smooth swells", "Streaks", "Ridges", "Pits", "Lobes with billows" };

        /// <summary>Which of a look's noises a type is for.</summary>
        public const int Edge = 0, Fine = 1, Under = 2, Noises = 3;
        private static readonly string[] KindKeys = { "Type", "FineType", "UnderType" };
        private static readonly string[] KindLabels = { "Edge noise", "Fine noise", "Underside noise" };

        // The types as built: of the edge, of the fine noise on it, and of the underside (0: it moves with the edges; else a type and 1).
        private static readonly int[][] BuiltKinds =
        {
            new[] { 2, 2, 0 }, new[] { 1, 0, 0 }, new[] { 1, 0, 0 }, new[] { Streaks, 0, 0 }, new[] { 2, 2, 0 }, new[] { 2, 2, 0 }, new[] { Streaks, 0, 0 },
        };

        /// <summary>The types the owner has chosen, for each look: Edge, Fine, Under.</summary>
        public static readonly int[][] Kinds = Copy(BuiltKinds);

        public static bool High(int look) => look == Cirrus || look == Anvil;
        // (The crown's underside is the tower.)
        public static bool HasNoise(int look, int noise) => noise == Edge || !High(look) && (noise == Fine || look != Crown);
        public static string KindKey(int noise) => KindKeys[noise];
        public static string KindLabel(int noise) => KindLabels[noise];
        public static string[] TypesOf(int noise) => noise == Under ? UnderTypes : Types;
        public static int BuiltKind(int look, int noise) => BuiltKinds[look][noise];

        // ---- the owner's sliders: each multiplies what is built in. 1 is as built, 0 none of it.

        /// <summary>
        /// The places in Set. Own: how strong the underside's noise is (with "Same as edge": how much of the edges' swells it has), and for the high looks how long their streaks are.
        /// FineBite has no slider: how hard the fine noise bites, 1 but for settings from before 23 December 2026. There one Strength set it for both noises, and the fine one's reach was a slider apart (FromBefore). SetFine and FineAsBuilt bring it back to 1.
        /// </summary>
        public const int Strength = 0, Size = 1, Soft = 2, Own = 3, FineStrength = 4, FineSize = 5, UnderSize = 6, FineBite = 7, Sliders = 8;
        private static readonly string[] SetKeys = { "Strength", "Size", "Soft", "Under", "FineStrength", "FineSize", "UnderSize", "FineBite" };
        private static readonly string[] SetLabels = { "Edge strength (x)", "Edge size (x)", "Softness (x)", "Underside strength (x)", "Fine strength (x)", "Fine size (x)", "Underside size (x)", null };
        public static readonly float[] Least = { 0f, 0.2f, 0f, 0f, 0f, 0.2f, 0.2f, 0f }, Most = { 3f, 4f, 4f, 3f, 3f, 4f, 4f, 1f };

        public static bool Has(int look, int n) => n <= Soft || (n == Own ? look != Crown : !High(look) && (n != UnderSize || look != Crown));
        public static string SetKey(int look, int n) => n == Own && High(look) ? "Long" : SetKeys[n];
        public static string Label(int look, int n) => n == Own && High(look) ? "Streak length (x)" : SetLabels[n];
        /// <summary>The most a settings file may hold. (The fine noise of older settings was two sliders multiplied.)</summary>
        public static float FileMost(int n) => n == FineStrength ? 9f : Most[n];

        /// <summary>Which colour is which look's in the view that shows them (TintOf in CloudShape.hlsl), for the menu.</summary>
        public static string InColours()
        {
            var said = new List<string>();
            foreach (int k in MenuOrder)
                said.Add(Colours[k] + " " + Names[k].Split('(')[0].Trim().ToLowerInvariant());
            return string.Join(", ", said);
        }

        /// <summary>What the owner has set, for each look. (The settings table reads and writes these: wxEdge...)</summary>
        public static readonly float[][] Set = { Ones(), Ones(), Ones(), Ones(), Ones(), Ones(), Ones() };

        /// <summary>
        /// Settings from before the fine noise had sliders of its own: Strength and Size moved both noises, and `small` was how far the fine one reached.
        /// Read so that the shaders are given the same numbers as before.
        /// </summary>
        public static void FromBefore(int look, float small)
        {
            float[] set = Set[look];
            set[FineSize] = set[Size];
            set[FineStrength] = set[Strength] > 0f ? Math.Max(set[Strength], 1f) * small : 0f;
            set[FineBite] = set[Strength] > 0f ? Math.Min(set[Strength], 1f) : 1f;
        }

        /// <summary>The menu's slider for the fine noise. One that was at nothing begins as built: how hard it bit in older settings is over with it (and no picture changes by that, for there was none of it).</summary>
        public static void SetFine(int look, float strength)
        {
            float[] set = Set[look];
            if (set[FineStrength] <= 0f)
                set[FineBite] = 1f;
            set[FineStrength] = strength;
        }

        /// <summary>A right click on that slider: the fine noise as strong as built, and biting as hard.</summary>
        public static void FineAsBuilt(int look) => Set[look][FineStrength] = Set[look][FineBite] = 1f;

        /// <summary>What a file from before the types says nothing of is as it was then: the types as built, and the underside as the edges make it.</summary>
        public static void Unsaid(int look, Func<string, bool> said)
        {
            for (int n = 0; n < Noises; n++)
                if (!said(KindKey(n)))
                    Kinds[look][n] = BuiltKinds[look][n];
            foreach (int n in new[] { Own, UnderSize })
                if (Has(look, n) && !(n == Own && (look == 0 || High(look))) && !said(SetKey(look, n)))      // (the grey sheet's underside and the length of streaks had their sliders before: a file that leaves them out leaves them alone)
                    Set[look][n] = 1f;
        }

        /// <summary>How wide the shapes of a look's noise are with its size at 1, on the game's own planets, metres. (A lump is a fifth of a block.)</summary>
        public static float Wide(int look, int noise)
        {
            int k = look == Crown ? 3 : look;
            return High(look) ? 480f : noise == Under ? 0.2f * BuiltUnder[k][0] : 0.2f * Built[k][noise == Edge ? 0 : 4];
        }

        // How much of a noise's look there is at all, 0 to 1: bare cloud is harder and thicker.
        private static float Body(float[] set) => Math.Max(Math.Min(set[Strength], 1f), Math.Min(set[FineBite], 4f * set[FineStrength]));

        /// <summary>The numbers in use: what is built in with what is set worked into it. Put sees to that, each time.</summary>
        public static readonly float[][] Now = Copy(Built);

        /// <summary>Whether the cloud has any edges to work out at all. With every strength at 0 it has none, and is drawn as with the switch off.</summary>
        public static bool On
        {
            get
            {
                float most = 0f;
                for (int k = 0; k < Looks; k++)
                    most = Math.Max(most, High(k) ? Set[k][Strength] : Math.Max(Body(Set[k]), HasNoise(k, Under) && Kinds[k][Under] > 0 ? Set[k][Own] : 0f));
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
            // (How far the fine noise reached: it has a strength of its own now, and an old file's is worked into that. Settings.ApplyLines.)
            for (int k = 0; k < Looks; k++)
                if (HadSmall(k))
                    names.Add(SmallKey(k));
            return names.ToArray();
        }

        /// <summary>The slider an older settings file has for how far a look's fine noise reached, and which looks had it.</summary>
        private static string SmallKey(int look) => "wxEdge" + Keys[look] + "Small";
        private static bool HadSmall(int look) => look != 0 && !High(look);
        /// <summary>Whose slider of that kind a name is, -1 for any other name.</summary>
        public static int SmallOf(string key)
        {
            if (key.StartsWith("wxEdge", StringComparison.Ordinal) && key.EndsWith("Small", StringComparison.Ordinal))
                for (int k = 0; k < Looks; k++)
                    if (HadSmall(k) && key == SmallKey(k))
                        return k;
            return -1;
        }

        private static float[] Ones()
        {
            var ones = new float[Sliders];
            for (int n = 0; n < Sliders; n++)
                ones[n] = 1f;
            return ones;
        }

        private static readonly float[] Unset = Ones();

        private static T[][] Copy<T>(T[][] of)
        {
            var copy = new T[of.Length][];
            for (int n = 0; n < of.Length; n++)
                copy[n] = (T[])of[n].Clone();
            return copy;
        }

        // The mean of each kind of noise, over its whole block: an edge moves the surface by as much as the noise is off this, so that edges neither add cloud nor take any away.
        private static readonly float[] Mean = { 0.375f, 0.384f, 0.512f, 0.413f, 0.431f, 0.625f, 0.38f };

        private static float MeanOf(float kind) => Mean[MathHelper.Clamp((int)(kind + 0.5f), 0, Mean.Length - 1)];

        private static float Outward(Vector4 edge)
        {
            return Math.Min(MeanOf(edge.W) * edge.Y, 1f) * edge.Z * 0.2f * edge.X;
        }

        private static float Inward(Vector4 edge)
        {
            return Math.Min((1f - MeanOf(edge.W)) * edge.Y, 1f) * edge.Z * 0.2f * edge.X;
        }

        private static void Work(bool on)
        {
            for (int k = 0; k < BodyLooks; k++)
            {
                // (Without edges the numbers are the built-in ones, whatever the sliders say: all strengths at zero should give the same picture as the switch being off.)
                float[] built = Built[k], set = on ? Set[BodyLook(k)] : Unset, now = Now[k];
                int[] kinds = (on ? Kinds : BuiltKinds)[BodyLook(k)];
                // (Up to 1 the strength is how hard the noise bites, and past that how far it goes: past 1 a bite cannot get harder, only flat-topped.)
                float bites = Math.Min(set[Strength], 1f), goes = Math.Max(set[Strength], 1f), fine = 1f;
                now[0] = built[0] * set[Size];
                now[1] = built[1] * bites;
                // Keep the erosion of a dying cell shallow even with very wide noise.
                if (k == 4)
                {
                    goes /= Math.Max(1f, set[Size]);
                    fine /= Math.Max(1f, set[FineSize]);
                }
                now[2] = built[2] * goes;
                now[3] = kinds[Edge];
                // (The fine noise's strength is how far it goes, from nothing up.)
                now[4] = built[4] * set[FineSize];
                now[5] = built[5] * set[FineBite];
                now[6] = built[6] * fine * set[FineStrength];
                now[7] = kinds[Fine];
                now[8] = built[8] * set[Soft];
                now[9] = built[9];
                now[10] = k == 0 ? (kinds[Under] > 0 ? 0f : built[10] * set[Own]) : built[10];
                // (A look that is turned down to nothing is bare cloud, and as thick as that.)
                now[11] = 1f - (1f - built[11]) * Body(set);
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

        /// <summary>Whether a high look is drawn from another noise than its own: then the maps need the sky's block of noise as well.</summary>
        internal static bool HighPuff => On && (Kinds[Cirrus][Edge] != Streaks || Kinds[Anvil][Edge] != Streaks);

        internal static void PutHigh(Vector4[] into, int at, float big)
        {
            bool on = On;
            float[] veil = on ? Set[Cirrus] : Unset, head = on ? Set[Anvil] : Unset;
            float root = (float)Math.Sqrt(big);
            into[at] = Fibre(veil, big, root);
            into[at + 1] = Fibre(head, big, root);
            into[at + 2] = new Vector4(veil[2], head[2], 220f * root * veil[2], 220f * root * head[2]);
        }

        /// <summary>
        /// What the shaders want of the undersides, from `at` on (PutBounded has to come first): for each body look the noise of its own, size 0 for none; how much more than a quarter of the edges' movement the undersides
        /// of heap, tower, crown and dying cloud take; and how far down an underside can hang, with the types of the two high looks.
        /// </summary>
        internal static void PutUnder(Vector4[] into, int at)
        {
            Array.Copy(Unders, 0, into, at, BodyLooks);
            into[at + BodyLooks] = _share;
            into[at + BodyLooks + 1] = new Vector4(On ? Hangs : 0f, On ? Kinds[Cirrus][Edge] : Streaks, On ? Kinds[Anvil][Edge] : Streaks, 0f);
        }

        internal const int UnderNumbers = BodyLooks + 2;

        private static readonly Vector4[] Unders = new Vector4[BodyLooks];
        private static readonly float[] Reaches = new float[BodyLooks];     // how far the edges of each look can stand out, metres
        private static Vector4 _share;

        /// <summary>How far an underside can hang down from the bare one at the most, metres. (PutBounded works it out.)</summary>
        internal static float Hangs { get; private set; }

        // The undersides as they are set; gives `most`, made as large as their own noise needs, and `stands` with it for the looks that stand by themselves.
        private static float WorkUnders(bool on, float big, float root, float sheet, float most, ref float stands)
        {
            _share = Vector4.Zero;
            float hangs = 0f, needs = most;
            for (int k = 0; k < BodyLooks; k++)
            {
                Unders[k] = Vector4.Zero;
                int look = BodyLook(k);
                if (!on || !HasNoise(look, Under))
                    continue;
                float[] set = Set[look], built = BuiltUnder[k];
                int kind = Kinds[look][Under];
                float extra = -0.25f;
                if (kind == 0)
                {
                    // Its share of what the edges do. (The sheet's goes with its own numbers: Work.)
                    extra = 0.25f * set[Own] - 0.25f;
                    if (k != 0 && set[Own] > 1f)
                        hangs = Math.Max(hangs, Math.Min(0.25f * set[Own], 1f) * Reaches[k]);
                }
                else if (set[Own] > 0f)
                {
                    var own = new Vector4(built[0] * set[UnderSize] * root, built[1] * Math.Min(set[Own], 1f), built[2] * Math.Max(set[Own], 1f), kind - 1);
                    // (No further down than the slab that the light is worked out in has room for: CloudMaps.Slab.)
                    float down = Outward(own), room = 290f * big;
                    if (down > room)
                    {
                        own.Z *= room / down;
                        down = room;
                    }
                    float up = Inward(own);
                    if (k == 0)
                    {
                        down = Math.Min(down, SheetReach(big, sheet));
                        up = Math.Min(up, SheetReach(big, sheet));
                    }
                    hangs = Math.Max(hangs, k == 4 ? 0.12f * down : down);
                    needs = Math.Max(needs, Math.Max(up, down));
                    if (k > 0)
                        stands = Math.Max(stands, Math.Max(up, down));
                    Unders[k] = own;
                }
                // (And with that at 0 none at all: a level underside.)

                if (k == 1) _share.X = extra;
                else if (k == 2) _share.Y = extra;
                else if (k == 4) _share.W = extra;
            }

            Hangs = Math.Max(0.25f * needs, hangs);
            return needs;
        }

        // CloudShape clamps what a sheet's noise does to 0.30 of its thickness. PSFloor adds <= 1.2 * 0.16 * swell,
        // with swell <= 1.5 even extrapolated to 1.25 intervals.
        // Round 0.30 * 1.288 up, allowing for half-float maps.
        private static float SheetReach(float big, float sheet)
        {
            return big < 0.5f && sheet > 0f ? 16f * (float)Math.Ceiling((0.40f * sheet + 8f) / 16f) : float.MaxValue;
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
                into[at + 2 * BodyLooks + k] = new Vector4(bare * (float)Math.Pow(soft / bare, on ? Body(Set[BodyLook(k)]) : 1f), v[9], v[10], v[11]);
                // (Ice is bitten inside its own sheet and never stands out of it; what is torn off a dying cloud stands out no further than the heads of the others, or everything would have to be looked for that far off.
                // 1.34: from near there is a third size, of the second one's making: CloudAt.)
                Reaches[k] = 0f;
                if (k < 3)
                {
                    float reach = Outward(into[at + k]) + 1.34f * Outward(into[at + BodyLooks + k]);
                    if (k == 0)
                        reach = Math.Min(reach, SheetReach(big, sheet));
                    most = Math.Max(most, reach);
                    Reaches[k] = reach;
                    if (k > 0)
                        stands = Math.Max(stands, reach);
                }
            }

            most = WorkUnders(on, big, root, sheet, most, ref stands);
            Stands = stands;
            return most;
        }
    }
}
