namespace WeatherSurfaces
{
    /// <summary>
    /// The PERFORMANCE page's own rows: what each is called, its steps, and whether its control is there yet. Step 0 of
    /// every row is the picture and the cost of 22 December 2026, and the built-in value; each step after it gives up
    /// more. The settings table (SettingsTable.cs), the menu (WsMenu.cs) and `/ws perf levels` all go by this list.
    ///
    /// Whoever builds a control works in his own block here and in no other: he reads At or Value where the work is done,
    /// sets On to true, and makes the names, the values, the hint, the Quality line and the Card line say what he built.
    /// docs-research/refactor/perf-page/CONTRACT.md has the rest. How the list is used is in PerfPage.Use.cs.
    /// </summary>
    internal static partial class PerfPage
    {
        // How many steps "Quality against speed" has, from full quality to the fastest. Each row's Quality line has one entry
        // for each of them, the row's own step there: it begins with 0, never goes back, and ends with the row's last step.
        //
        // The lines as they stand, 22 December 2026, by what was measured outside the game (3840 x 2160; what each row saves there is in PERFORMANCE.md): the least visible first.
        //   high     what could not be told from full quality side by side: the updates of bounce light and the rain in the air every 2nd frame.
        //   good     what is only seen on the move, if at all: the first step of wetness, air, sky light and far cloud.
        //   medium   the same further down, and the first coarser picture: soft light for a quarter of the pixels.
        //   low      every row at its last step but the two whose loss shows in a still picture as well.
        //   fastest  those two: only two grids with light of their own, and the small steps at the rims of cloud.
        private static readonly string[] LevelNames = { "full", "high", "good", "medium", "low", "fastest" };

        private const string Often = "Refreshed less often", Fewer = "Worked out for fewer pixels", Reach = "Reach and detail";

        // ======== SKY ======== (Sky.cs, CloudDraw*.cs, CloudMaps.cs, DustAir.cs and their shaders)

        // ---- rain in the air: far rain, dust and drifting snow. Value: each place of its small picture is worked out every so many frames, a share of them in every frame (CloudDrawNear.cs, RainShare).
        internal static readonly Control Rain = new Control("perfRain", nameof(WeatherState.PerfRain), () => WeatherState.PerfRain, v => WeatherState.PerfRain = v)
        {
            On = true,
            Section = Often,
            Label = "Rain in the air",
            Names = new[] { "every frame", "every 2nd", "every 3rd", "every 4th" },
            Values = new[] { 1f, 2f, 3f, 4f },
            Hint = "How often far rain, snow curtains and dust in the air are worked out. Each frame does a share of the picture, and the rest moves on with the camera and the wind. A flash shows at once. Lost at the left: a touch of grain in rain, and rain just uncovered is coarser for a moment.",
            Quality = new[] { 0, 1, 1, 2, 3, 3 },
            Card = FrameTest.OurSky,
            NearFarOnly = true,
        };

        // ---- air and haze: the air grid. Value: worked out over so many frames, a share of it in each (Sky.cs, AirWork).
        internal static readonly Control Air = new Control("perfAir", nameof(WeatherState.PerfAir), () => WeatherState.PerfAir, v => WeatherState.PerfAir = v)
        {
            On = true,
            Section = Often,
            Label = "Air and haze",
            Names = new[] { "every frame", "every 2nd", "every 3rd", "every 4th" },
            Values = new[] { 1f, 2f, 3f, 4f },
            Hint = "Over how many frames haze and light shafts are worked out. The last ones are seen from where the camera is now, and a sudden turn or a flash is worked out at once. Lost at the left: shafts beside moving ships come up to a tenth of a second late. Takes 180 MB of the card's memory.",
            Quality = new[] { 0, 0, 1, 2, 3, 3 },
            Card = FrameTest.OurSky,
        };

        // ---- the sky's light for the world. Value: how many times as long between two as at full, one frame in four (Sky.cs, SkyLightDue). (Cloud shadow on the ground is not in it: it is
        // laid on the game's own picture of the sunlight, which is new in every frame; what could be kept of it is worth under a tenth of a millisecond.)
        internal static readonly Control SkyLight = new Control("perfSkyLight", nameof(WeatherState.PerfSkyLight), () => WeatherState.PerfSkyLight, v => WeatherState.PerfSkyLight = v)
        {
            On = true,
            Section = Often,
            Label = "Sky light updates",
            Names = new[] { "full rate", "half rate", "a quarter", "an eighth" },
            Values = new[] { 1f, 2f, 4f, 8f },
            Hint = "How often the light that the whole sky gives the world is worked out: from about 15 times a second down to twice. A flash, a sunset or a jump is followed at once. Lost at the left: the light follows drifting cloud in small steps.",
            Quality = new[] { 0, 0, 1, 2, 3, 3 },
            Card = FrameTest.OurSky,
        };

        // ---- cloud refresh: the far map's photographs, which are most of what the cloud costs while anything moves. Value: how many times as long each is kept (CloudDrawMapPlan.cs, Longer; CloudDraw.Govern).
        // (The near rays are not in it: they keep nothing of the picture from one frame to the next, which is what ended the smears, and are the smaller part.)
        internal static readonly Control CloudRefresh = new Control("perfCloudRefresh", nameof(WeatherState.PerfCloudRefresh), () => WeatherState.PerfCloudRefresh, v => WeatherState.PerfCloudRefresh = v)
        {
            On = true,
            Section = Often,
            Label = "Far cloud refresh",
            Names = new[] { "full rate", "half rate", "a quarter" },
            Values = new[] { 1f, 2f, 4f },
            Hint = "How often each piece of far cloud is drawn again. Meanwhile it moves with the camera and the wind. Saves most in flight and while the weather's clock runs. Lost at the left: far cloud grows and changes in slightly larger steps.",
            Quality = new[] { 0, 0, 1, 1, 2, 2 },
            Card = FrameTest.OurSky,
            CatchUpMs = FrameTest.CatchUp,
            NearFarOnly = true,
        };

        // ---- cloud coarseness: the near rays' finest spacing, how far each is walked, and their tolerance. Value: how many times the difference that is let pass before a square of rays is cut finer. The lower step also leaves
        // out the finest spacing, 2 pixels, which is what most of the saving comes from, and gives each ray fewer looks (CloudDrawNear.cs, LooksAt). A step without the 4 pixels as well was tried and saved no more: stepped, flickering rims
        // for nothing.
        internal static readonly Control CloudCoarse = new Control("perfCloudCoarse", nameof(WeatherState.PerfCloudCoarse), () => WeatherState.PerfCloudCoarse, v => WeatherState.PerfCloudCoarse = v)
        {
            On = true,
            Section = Reach,
            Label = "Cloud coarseness",
            Names = new[] { "fine", "coarse" },
            Values = new[] { 1f, 1.2f },
            Hint = "How coarsely the nearer cloud may be drawn. Lost at the left: the rims of cloud show small steps, most against a bright sky, and the smallest folds and wisps soften.",
            Quality = new[] { 0, 0, 0, 0, 0, 1 },
            Card = FrameTest.OurSky,
            CatchUpMs = FrameTest.CatchUp,
            NearFarOnly = true,
        };

        // ======== LIGHT ======== (LightLattice*.cs, LightRead, SurfaceSky, SurfaceSun, the lighting patches of ShaderOverride.cs)

        // ---- bounce light updates. Value: brought up to date every so many frames.
        internal static readonly Control Bounce = new Control("perfBounce", nameof(WeatherState.PerfBounce), () => WeatherState.PerfBounce, v => WeatherState.PerfBounce = v)
        {
            On = true,
            Section = Often,
            Label = "Bounce light updates",
            Names = new[] { "every frame", "every 2nd", "every 4th", "every 8th" },
            Values = new[] { 1f, 2f, 4f, 8f },
            Hint = "How often the soft light in rooms and shade follows the sky and sun. Lost at the left: it follows a changing sky up to eight frames late. Lightning, moving ships and new blocks do not wait.",
            Quality = new[] { 0, 1, 2, 3, 3, 3 },
            Card = FrameTest.Setup | FrameTest.End,
            CatchUpMs = FrameTest.CatchUp,
        };

        // ---- lighting: the bounce light read and our sky light on every lit pixel. Value: worked out for one pixel in so many.
        internal static readonly Control LightPixels = new Control("perfLightPixels", nameof(WeatherState.PerfLightPixels), () => WeatherState.PerfLightPixels, v => WeatherState.PerfLightPixels = v)
        {
            On = true,
            Section = Fewer,
            Label = "Bounce and sky light",
            Names = new[] { "all pixels", "a quarter" },       // (half saved 0.01 to 0.3 ms since all pixels ask by the quicker way, LightLean.hlsli: no step worth having. LightFew.cs can still do it.)
            Values = new[] { 1f, 4f },
            Hint = "How many pixels work out the soft light on surfaces for themselves. The others take it from the pixels beside them. Edges, railings and grooves always work it out. Lost at the left: soft light is a trace smoother on fine bumps.",
            Quality = new[] { 0, 0, 0, 1, 1, 1 },
            Card = FrameTest.Lighting,
        };

        // ======== WET ======== (Overlay.hlsli, FallLeft, RainDirections, ShelterFeed.cs, Scene.cs)

        // ---- wetness and rain shelter on blocks (WetKept.cs). Value: worked out anew every so many frames, square by square in turn; in between taken over from where the same place was in the last picture.
        internal static readonly Control WetPixels = new Control("perfWetPixels", nameof(WeatherState.PerfWetPixels), () => WeatherState.PerfWetPixels, v => WeatherState.PerfWetPixels = v)
        {
            On = true,
            Section = Often,
            Label = "Wetness and rain shelter",
            Names = new[] { "every frame", "every 2nd", "every 4th" },
            Values = new[] { 1f, 2f, 4f },
            Hint = "How often it is worked out where rain lands on blocks and where their puddles are. In between, each spot keeps what it had. Lost at the left: the edges of wet and dry patches are a little less exact as you move, and a roof that comes or goes shows a moment later.",
            Quality = new[] { 0, 0, 1, 2, 2, 2 },
            Card = FrameTest.Older | FrameTest.Newer,
        };

        // ---- detailed wetness distance. Value: how far from the camera, metres (0: no limit). Left out: tried on 22 December 2026, 50 m saved 0.04 ms of 1.25 (tools\wet-check.ps1), as nearly all that is wet in view is nearer.
        internal static readonly Control WetFar = new Control("perfWetFar", nameof(WeatherState.PerfWetFar), () => WeatherState.PerfWetFar, v => WeatherState.PerfWetFar = v)
        {
            On = false,
            Section = Reach,
            Label = "Detailed wetness distance",
            Names = new[] { "no limit", "200 m", "100 m", "50 m" },
            Values = new[] { 0f, 200f, 100f, 50f },
            Hint = "How far off wet blocks still have puddles, ripples and fine edges. Further away they only get darker and glossier.",
            Quality = new[] { 0, 0, 1, 1, 2, 3 },
            Card = FrameTest.Older | FrameTest.Newer,
        };

        // ---- how many grids have light of their own (RainStops.Rank, LightLattice.Shown.cs). Value: that many. Rain shelter stays with all six.
        internal static readonly Control Grids = new Control("perfGrids", nameof(WeatherState.PerfGrids), () => WeatherState.PerfGrids, v => WeatherState.PerfGrids = v)
        {
            On = true,
            Section = Reach,
            Label = "Grids with own light",
            Names = new[] { "6 grids", "4 grids", "3 grids", "2 grids" },       // (5 saved 0.10 ms: no step worth having)
            Values = new[] { 6f, 4f, 3f, 2f },
            Hint = "How many ships and bases have soft light of their own: the one you are in first, then the nearest and largest. Lost at the left: the others are lit as if they stood in the open, so their rooms and undersides are too bright. Rain shelter stays with all of them.",
            Quality = new[] { 0, 0, 0, 0, 0, 3 },      // (with soft light worked out for a quarter of the pixels it saves about a third of what it does alone, and it shows: so it comes last)
            Card = FrameTest.Setup | FrameTest.Lighting,
            CatchUpMs = FrameTest.CatchUp,
        };

        // ======== MEMORY ======== (no part of the slider: see Apart)

        // ---- rain drop maps: the pictures that the drops on windows and on the visor are drawn into (DropSim.Size.cs, all four rows). Windows have three sets of three maps, one set within the other; the visor has one map.
        // Value: how many pixels across the windows' are; the visor's go down by the same share, to a quarter.
        internal static readonly Control DropMaps = new Control("perfDropMaps", nameof(WeatherState.PerfDropMaps), () => WeatherState.PerfDropMaps, v => WeatherState.PerfDropMaps = v)
        {
            On = true,
            Section = Drops,
            Label = "Rain drop map size",
            Names = new[] { "full", "five sixths", "two thirds", "half", "a third", "a quarter", "a sixth" },
            Values = new[] { 3072f, 2560f, 2048f, 1536f, 1024f, 768f, 512f },
            Says = step => Against(step, step == 0, DropSim.BytesAt(0, FarAt, SetsAt, FadeAt), DropSim.BytesAt(step, FarAt, SetsAt, FadeAt)),
            Hint = "How finely the drops on windows and visor are kept. Smaller saves the card's memory and a little of its time. Down to half the drops stay as many and as large; they are softer close by and trails break into beads. "
                + "From a third down the smallest are too small for the maps: windows show fewer and larger, softer drops, with about as much water. The visor stops at a quarter. A move shows at once, trails in four seconds.",
        };

        // ---- the size of the two sets further out. Value: at most so many pixels across; never more than the row above gives.
        internal static readonly Control DropFar = new Control("perfDropFar", nameof(WeatherState.PerfDropFar), () => WeatherState.PerfDropFar, v => WeatherState.PerfDropFar = v)
        {
            On = true,
            Section = Drops,
            Label = "Distant drop map size",
            Names = new[] { "as near", "five sixths", "two thirds", "half", "a third", "a quarter", "a sixth", "an eighth" },
            Values = new[] { 3072f, 2560f, 2048f, 1536f, 1024f, 768f, 512f, 384f },
            Says = step => Against(step, step == 0, DropSim.BytesAt(MapsAt, 0, SetsAt, FadeAt), DropSim.BytesAt(MapsAt, step, SetsAt, FadeAt)),
            Hint = "The same for the windows further off alone: the outer two of the three sets of maps, from about 2 metres on. They are never finer than the row above asks; at \"as near\" they follow it. "
                + "Go lower here than there: a drop 5 metres off is hardly a pixel wide, so little is lost. From a third down, the drops further off are fewer, larger and softer.",
        };

        // ---- how many of the sets there are. Value: that many.
        internal static readonly Control DropSets = new Control("perfDropSets", nameof(WeatherState.PerfDropSets), () => WeatherState.PerfDropSets, v => WeatherState.PerfDropSets = v)
        {
            On = true,
            Section = Drops,
            Label = "Sets of drop maps",
            Names = new[] { "3 sets", "2 sets", "1 set" },
            Values = new[] { 3f, 2f, 1f },
            Says = step => Against(step, step == 0, DropSim.BytesAt(MapsAt, FarAt, 0, FadeAt), DropSim.BytesAt(MapsAt, FarAt, step, FadeAt)) + ReachSaid(step, FadeAt),
            Hint = "How many sets of maps lie round you, one about the other. With 3, one goes to 2 metres, one to 5 and one to 15, each coarser than the last. With 2 the middle one is left out and the outer one, made finer, begins at 2 metres. "
                + "With 1 there is a single one to 5 metres: drops end there, and right at a window they are too large. A set that is left out takes no memory and no work.",
        };

        // ---- from where on the drops fade out. Value: metres from the camera. (They are gone half as far again, at least a metre on.)
        internal static readonly Control DropFade = new Control("perfDropFade", nameof(WeatherState.PerfDropFade), () => WeatherState.PerfDropFade, v => WeatherState.PerfDropFade = v)
        {
            On = true,
            Section = Drops,
            Label = "Drops fade from",
            Names = new[] { "10 m", "9 m", "8 m", "7 m", "6 m", "5 m", "4 m", "3 m", "2 m", "1 m" },
            Values = new[] { 10f, 9f, 8f, 7f, 6f, 5f, 4f, 3f, 2f, 1f },
            Says = step => Gone(SetsAt, step) + (DropSim.BytesAt(MapsAt, FarAt, SetsAt, step) < DropSim.BytesAt(MapsAt, FarAt, SetsAt, 0) ? ", " + Against(step, false, DropSim.BytesAt(MapsAt, FarAt, SetsAt, 0), DropSim.BytesAt(MapsAt, FarAt, SetsAt, step)) : ""),
            Hint = "How far off the drops on windows begin to fade out. They are gone half as far again; past that is plain wet glass, with its mist and grain. "
                + "A set of maps that lies wholly beyond is let go of, with its memory and its work: the outer one from 4 metres down, the middle one as well at 1 metre.",
        };

        private const string Drops = "Rain drops on glass";
        private static int MapsAt => AsSet(DropMaps);
        private static int FarAt => AsSet(DropFar);
        private static int SetsAt => AsSet(DropSets);
        private static int FadeAt => AsSet(DropFade);

        // What stands beside a row: what it saves with the others as they are.
        private static string Against(int step, bool uses, long full, long now) => uses ? "uses " + Megabytes(now) : now >= full ? "saves nothing" : "saves " + Megabytes(full - now);

        private static string Gone(int sets, int fade) => "gone at " + DropSim.PlanOf(0, 0, sets, fade).Ends.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " m";

        // (Only where the sets end before the fade does.)
        private static string ReachSaid(int sets, int fade) => DropSim.PlanOf(0, 0, sets, fade).Ends < DropSim.PlanOf(0, 0, 0, fade).Ends - 0.01f ? ", " + Gone(sets, fade) : "";

        // ======== the list ======== (in the order the page has them, each section's rows together)
        internal static readonly Control[] All = { Rain, Air, SkyLight, Bounce, WetPixels, CloudRefresh, LightPixels, CloudCoarse, WetFar, Grids };

        // Rows that give up picture for the card's memory and hardly any time (0.1 to 0.2 ms, outside the game): the slider over the rest leaves them alone and `/ws perf levels` does not hold them, since that is too little for it to tell from noise.
        // (To put one under the slider: move it up into All and give it a Quality line and a Card line. Its figure beside it is then what the test measured, a time, in place of the megabytes.)
        internal static readonly Control[] Apart = { DropMaps, DropFar, DropSets, DropFade };
    }
}
