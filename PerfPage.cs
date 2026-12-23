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

        // ---- air and haze: the air grid. Value: worked out one frame in so many, all of it, and read from its own camera in between (SkyAir.cs, AirWork).
        internal static readonly Control Air = new Control("perfAir", nameof(WeatherState.PerfAir), () => WeatherState.PerfAir, v => WeatherState.PerfAir = v)
        {
            On = true,
            Section = Often,
            Label = "Air and haze",
            Names = new[] { "every frame", "every 2nd", "every 3rd", "every 4th" },
            Values = new[] { 1f, 2f, 3f, 4f },
            Hint = "How often haze and light shafts are worked out. In between, the last ones are seen from where the camera is now, and a sudden turn or a flash is worked out at once. Lost at the left: shafts beside moving ships come up to a twentieth of a second late.",
            Quality = new[] { 0, 1, 1, 2, 3, 3 },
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

        // ---- the air grid's places across the picture, and its sheets one behind the other. Value: that many (SkyAir.cs, AirRun). The memory it takes goes with the two of them: 70 MB at the top of both, 28 more with a thunderstorm near.
        // (What is let go of stays with the card's driver for a while, for the next picture of its kind: so in play a step down frees nothing at once.) The time is that of one line of sight, so it goes
        // with the sheets (0.41 ms, 0.31, 0.21, 0.16) and hardly with the places across (0.41, 0.35, 0.32, 0.31).
        internal static readonly Control AirAcross = new Control("perfAirAcross", nameof(WeatherState.PerfAirAcross), () => WeatherState.PerfAirAcross, v => WeatherState.PerfAirAcross = v)
        {
            On = true,
            Section = Reach,
            Label = "Haze detail",
            Names = new[] { "320 across", "240 across", "160 across", "120 across" },
            Values = new[] { 320f, 240f, 160f, 120f },
            Hint = "At how many places across the picture haze and light shafts are worked out. For the card's memory: 70 MB down to 10, for certain from the next start of the game. It saves little time. Lost at the left: narrow shafts get a little softer.",
            Quality = new[] { 0, 0, 1, 1, 2, 3 },
            Card = FrameTest.OurSky,
        };

        internal static readonly Control AirDeep = new Control("perfAirDeep", nameof(WeatherState.PerfAirDeep), () => WeatherState.PerfAirDeep, v => WeatherState.PerfAirDeep = v)
        {
            On = true,
            Section = Reach,
            Label = "Haze depth",
            Names = new[] { "128 sheets", "96 sheets", "64 sheets", "48 sheets" },
            Values = new[] { 128f, 96f, 64f, 48f },
            Hint = "In how many sheets, one behind the other, haze and light shafts are worked out. Saves time, and the card's memory from the next start of the game: 70 MB down to 26. Lost at the left: haze gets a trace brighter, and shafts near the camera a little softer.",
            Quality = new[] { 0, 1, 2, 2, 3, 3 },
            Card = FrameTest.OurSky,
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
            Names = new[] { "all pixels", "a quarter" },       // (half saved 0.01 to 0.3 ms since all pixels ask by the quicker way, LightLean.hlsli: no step worth having.)
            Values = new[] { 1f, 4f },
            Hint = "How many pixels work out the soft light on surfaces for themselves. The others take it from the pixels beside them. Edges, railings and grooves always work it out. Lost at the left: soft light is a trace smoother on fine bumps and among blades of grass.",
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

        // ======== the list ======== (in the order the page has them, each section's rows together)
        internal static readonly Control[] All = { Rain, Air, SkyLight, Bounce, WetPixels, CloudRefresh, LightPixels, CloudCoarse, AirAcross, AirDeep, WetFar, Grids };
    }
}
