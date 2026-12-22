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
        private static readonly string[] LevelNames = { "full", "high", "good", "medium", "low", "fastest" };

        private const string Often = "Refreshed less often", Fewer = "Worked out for fewer pixels", Reach = "Reach and detail";

        // ======== SKY ======== (Sky.cs, CloudDraw*.cs, CloudMaps.cs, DustAir.cs and their shaders)

        // ---- rain in the air: far rain, dust and drifting snow. Value: worked out every so many frames.
        internal static readonly Control Rain = new Control("perfRain", nameof(WeatherState.PerfRain), () => WeatherState.PerfRain, v => WeatherState.PerfRain = v)
        {
            On = false,
            Section = Often,
            Label = "Rain in the air",
            Names = new[] { "every frame", "every 2nd", "every 3rd", "every 4th" },
            Values = new[] { 1f, 2f, 3f, 4f },
            Hint = "How often far rain, snow curtains and dust in the air are worked out. In between, the last picture moves with the camera and the wind. Lost at the left: rain behind something that has just moved away comes in late.",
            Quality = new[] { 0, 1, 1, 1, 2, 3 },
            Card = FrameTest.OurSky,
            NearFarOnly = true,
        };

        // ---- air and haze: the air grid. Value: worked out every so many frames.
        internal static readonly Control Air = new Control("perfAir", nameof(WeatherState.PerfAir), () => WeatherState.PerfAir, v => WeatherState.PerfAir = v)
        {
            On = false,
            Section = Often,
            Label = "Air and haze",
            Names = new[] { "every frame", "every 2nd", "every 3rd", "every 4th" },
            Values = new[] { 1f, 2f, 3f, 4f },
            Hint = "How often haze and light shafts are worked out. In between, the last ones move with the camera. Lost at the left: shafts follow moving ships and quick turns a little late.",
            Quality = new[] { 0, 1, 1, 2, 3, 3 },
            Card = FrameTest.OurSky,
        };

        // ---- cloud shadow on the world, and the sky's light for the world. Value: how many times as long between two of each as at full (the shadow then: every frame; the sky's light: one frame in four).
        internal static readonly Control CloudShadow = new Control("perfCloudShadow", nameof(WeatherState.PerfCloudShadow), () => WeatherState.PerfCloudShadow, v => WeatherState.PerfCloudShadow = v)
        {
            On = false,
            Section = Often,
            Label = "Cloud shadow, sky light",
            Names = new[] { "full rate", "half rate", "a quarter", "an eighth" },
            Values = new[] { 1f, 2f, 4f, 8f },
            Hint = "How often cloud shadow on the ground and the sky's light on the world are worked out. Lost at the left: both follow the drifting cloud in small steps. A lightning flash is always shown at once.",
            Quality = new[] { 0, 1, 2, 2, 3, 3 },
            Card = FrameTest.Shadow | FrameTest.OurSky,
        };

        // ---- cloud refresh: the near rays and the far map. Value: drawn every so many frames.
        internal static readonly Control CloudRefresh = new Control("perfCloudRefresh", nameof(WeatherState.PerfCloudRefresh), () => WeatherState.PerfCloudRefresh, v => WeatherState.PerfCloudRefresh = v)
        {
            On = false,
            Section = Often,
            Label = "Cloud refresh",
            Names = new[] { "every frame", "every 2nd" },
            Values = new[] { 1f, 2f },
            Hint = "How often the cloud is drawn. In between, the last picture of it moves with the camera. Lost at the left: cloud close by, flown past fast, is a frame behind.",
            Quality = new[] { 0, 0, 0, 1, 1, 1 },
            Card = FrameTest.OurSky,
            CatchUpMs = FrameTest.CatchUp,
            NearFarOnly = true,
        };

        // ---- cloud coarseness: the near rays' tolerance and finest spacing. Value: how many times the difference that is let pass before a square of rays is cut finer.
        internal static readonly Control CloudCoarse = new Control("perfCloudCoarse", nameof(WeatherState.PerfCloudCoarse), () => WeatherState.PerfCloudCoarse, v => WeatherState.PerfCloudCoarse = v)
        {
            On = false,
            Section = Reach,
            Label = "Cloud coarseness",
            Names = new[] { "fine", "medium", "coarse", "coarsest" },
            Values = new[] { 1f, 1.5f, 2f, 3f },
            Hint = "How coarsely the nearer cloud may be drawn. Lost at the left: small folds and wisps soften, and thin edges can look blurred.",
            Quality = new[] { 0, 0, 0, 1, 2, 3 },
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
            Quality = new[] { 0, 1, 1, 2, 3, 3 },
            Card = FrameTest.Setup | FrameTest.End,
            CatchUpMs = FrameTest.CatchUp,
        };

        // ---- lighting: the bounce light read and our sky light on every lit pixel. Value: worked out for one pixel in so many.
        internal static readonly Control LightPixels = new Control("perfLightPixels", nameof(WeatherState.PerfLightPixels), () => WeatherState.PerfLightPixels, v => WeatherState.PerfLightPixels = v)
        {
            On = true,
            Section = Fewer,
            Label = "Bounce and sky light",
            Names = new[] { "all pixels", "half", "a quarter" },
            Values = new[] { 1f, 2f, 4f },
            Hint = "How many pixels work out the soft light on surfaces for themselves. The others take it from the pixels beside them. Edges, railings and grooves always work it out. Lost at the left: soft light is a trace smoother on fine bumps.",
            Quality = new[] { 0, 0, 0, 2, 2, 2 },     // (since all pixels ask by the quicker way, LightLean.hlsli, half of them asking saves a tenth of a millisecond: not worth a coarser picture early on)
            Card = FrameTest.Lighting,
        };

        // ======== WET ======== (Overlay.hlsli, FallLeft, RainDirections, ShelterFeed.cs, Scene.cs)

        // ---- wetness and rain shelter on blocks. Value: worked out for one pixel in so many.
        internal static readonly Control WetPixels = new Control("perfWetPixels", nameof(WeatherState.PerfWetPixels), () => WeatherState.PerfWetPixels, v => WeatherState.PerfWetPixels = v)
        {
            On = false,
            Section = Fewer,
            Label = "Wetness and rain shelter",
            Names = new[] { "all pixels", "half", "a quarter" },
            Values = new[] { 1f, 2f, 4f },
            Hint = "How many pixels of blocks work out for themselves how wet they are and what keeps the rain off. Lost at the left: the edge of a dry patch blurs a little. A doubtful pixel stays dry.",
            Quality = new[] { 0, 0, 0, 1, 1, 2 },
            Card = FrameTest.Older | FrameTest.Newer,
        };

        // ---- detailed wetness distance. Value: how far from the camera, metres (0: no limit).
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

        // ---- how many grids have light and rain shelter of their own. Value: that many.
        internal static readonly Control Grids = new Control("perfGrids", nameof(WeatherState.PerfGrids), () => WeatherState.PerfGrids, v => WeatherState.PerfGrids = v)
        {
            On = false,
            Section = Reach,
            Label = "Grids with own light",
            Names = new[] { "6 grids", "5 grids", "4 grids", "3 grids", "2 grids" },
            Values = new[] { 6f, 5f, 4f, 3f, 2f },
            Hint = "How many ships and bases near you have soft light and rain shelter of their own. The nearest come first. Lost at the left: ships further off get neither.",
            Quality = new[] { 0, 0, 1, 2, 3, 4 },
            Card = FrameTest.Setup | FrameTest.Older | FrameTest.Newer | FrameTest.Lighting,
            CatchUpMs = FrameTest.CatchUp,
        };

        // ======== the list ======== (in the order the page has them, each section's rows together)
        internal static readonly Control[] All = { Rain, Air, CloudShadow, Bounce, CloudRefresh, LightPixels, WetPixels, CloudCoarse, WetFar, Grids };
    }
}
