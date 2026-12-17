using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// One of the things the weather brings: rain, snow or dust. Everything that is different from one of them to
    /// the next is written here, once, and the rest of the plugin asks this what the material in use does. Nothing
    /// outside this file compares the weather's type with a number.
    ///
    /// Nothing in here is worked out afresh: each figure and each yes or no is what the code that used to test the
    /// type did for that material, or what the shader had written into it. What water does to a surface (darkens it,
    /// makes it shine, runs on it) is not here: that is the shader's own business (WS_Apply and WS_ApplyGlass in
    /// Overlay.hlsli), since no other material does any of it.
    /// </summary>
    internal sealed class Material
    {
        // ---- what it is called ---------------------------------------------------------------------------------

        /// <summary>The number the settings, the hot reload and the shaders know it by (ws_type in the overlay). Never changed: old files hold it.</summary>
        public int Number;

        /// <summary>Its name in the settings file, in the chat commands and in the menu's sentences.</summary>
        public string Key;

        /// <summary>The caption of its tab in the menu.</summary>
        public string Tab;

        /// <summary>Which of the menu's three tabs is its own, counted from the left. The tabs stand in this order whatever the numbers are.</summary>
        public int Page;

        /// <summary>The heading over its build-up settings on its SURFACE page.</summary>
        public string BuildUpHeading;

        // ---- how it falls --------------------------------------------------------------------------------------

        /// <summary>How fast it falls on Earth once it has stopped speeding up, m/s. (Snow's is a setting, so this is asked each time.)</summary>
        public Func<float> FallOnEarth;

        /// <summary>Whether it is seen falling round the camera, as drops or flakes. Dust is not, yet.</summary>
        public bool SeenFalling;

        /// <summary>How much of what is seen falling round the camera is flakes while this is the material: 1 for snow, 0 for rain.</summary>
        public float Flakes;

        // The settings that feed what is seen falling round the camera, each read from the settings as used. Rain's and
        // snow's are different settings; for the few seconds one turns to the other, what is drawn is between the two
        // (Materials.Seen). Dust has none, being not yet drawn falling.
        public Func<Resolved, float> Many, Size, Shown, Pace, LampLit, Grows, Far, Close, Crowd;

        // The settings that feed the curtains falling from the cloud: how sharp their edges are, their cores and gaps,
        // the gusts' sheets in them, and the fall speed their trail is drawn by. The cloud's map says how much of a
        // curtain is snow, place by place, and what is drawn is between rain's and snow's by that.
        public Func<Resolved, float> CurtainSharp, CurtainDetail, CurtainRipple, CurtainFall;

        // How many times its own thickness is added to the curtain just past where the falling ones seen one by one end, where they leave a gap (Filled in Sky.cs; 0: nothing is added).
        public Func<Resolved, float> Fills;

        // ---- which of them the cold makes ----------------------------------------------------------------------

        /// <summary>Whether the temperature of the ground may turn this into another material. Dust is a thing of its own and stays as picked.</summary>
        public bool ByTemperature;

        /// <summary>The ground's warmth, in degrees from freezing, at which it turns; whether it turns when warmer than that or colder; and the number of what it turns into.</summary>
        public float TurnsAt;
        public bool TurnsWarmer;
        public int TurnsInto;

        /// <summary>
        /// What is falling when the ground is this warm and this was falling before. Changed over a little either side
        /// of freezing, not at one figure, so it does not flick back and forth on a slope right at the line.
        /// </summary>
        public Material At(float warmth)
        {
            if (!ByTemperature)
                return this;
            return (TurnsWarmer ? warmth > TurnsAt : warmth < TurnsAt) ? Materials.Of(TurnsInto) : this;
        }

        // ---- what it leaves on surfaces ------------------------------------------------------------------------

        /// <summary>
        /// Whether it is water: drops and runs on surfaces and glass, water on the visor, glints of lamps in the drops,
        /// the detailed map of surfaces the drops run over, and the water a windscreen gathers flying through cloud.
        /// </summary>
        public bool Water;

        /// <summary>Whether what has built up goes by melting, as slowly as the ground's warmth says, where rain dries.</summary>
        public bool Melts;

        /// <summary>
        /// Left to the weather, the seconds (the player's own) for a surface facing straight into a full-strength fall of it
        /// to become fully covered. How hard it is falling already counts in what arrives, so one figure does.
        /// </summary>
        public float BuildSeconds;

        /// <summary>How fast rain takes it off a surface it lands on, against how fast the same rain wets that surface: 2 is gone in half the time. (The setting RainWashes is a scale on this.)</summary>
        public float WashedBy;

        /// <summary>How wet a full cover of it leaves the surface under it as it melts, 1 being soaked through: far more than 1, since ten centimetres of fresh snow are ten millimetres of water and a surface holds about one.</summary>
        public float LeavesWet;

        // How it looks lying on a surface, for what lies on one and hides it (snow and dust). The shader is given these
        // (ws_look in Overlay.hlsli, which holds the same figures for the one case where the plugin's numbers do not reach it).
        public Vector3 Colour;
        public float Gloss;             // how glossy its face is
        public float Opacity;           // how much of what is under it a full cover hides
        public float Crevice;           // how much sooner creases and recesses fill than open faces
        public float WetDarkens;        // how much darker it is when the surface under it is soaked: mud is darker than dust

        // How steep ground can be that it lies on, as the cosine of the slope: from level to SlopeFull it lies as it falls, on steeper ground there is
        // less and less of it, and on anything steeper than SlopeNone none. Each material has an angle that it slides at.
        public float SlopeFull, SlopeNone;

        /// <summary>The colour it sends light on in, hanging in the air: how much of each colour of what it stops it gives out again (dust in a storm; DustAir).</summary>
        public Vector3 AirColour;

        /// <summary>The rows of its tabs in the menu that are laid out from the table (MaterialRows), in order. Null: its tabs are written out by hand.</summary>
        public MaterialRow[] Rows;

        /// <summary>Whether snow lying on the ground is blown about by the wind while this is the material. Not in dust, which has its own storms to come.</summary>
        public bool SnowBlows;

        /// <summary>How much of the snow blowing past at ground level counts as this material falling on you: it lands as falling snow does. 0 is none.</summary>
        public float BlownLands;

        // ---- the visor -----------------------------------------------------------------------------------------

        /// <summary>Whether its flakes land on the visor and melt there.</summary>
        public bool FlakesOnVisor;

        /// <summary>Whether its falling adds to the frost that grows on a cold visor.</summary>
        public bool FrostsVisor;

        // ---- sound ---------------------------------------------------------------------------------------------

        /// <summary>Whether the loops of falling rain play while it is coming down (RainSound). The others are silent.</summary>
        public bool RainLoops;
    }

    /// <summary>The table: one entry for each material, and the ways to ask for one.</summary>
    internal static class Materials
    {
        public static readonly Material Rain = new Material
        {
            Number = WeatherState.TypeRain,
            Key = "rain",
            Tab = "RAIN",
            Page = 0,
            BuildUpHeading = "Rain: wetting",

            FallOnEarth = () => 7f,
            SeenFalling = true,
            Flakes = 0f,
            Many = use => use.RainStreaks,
            Size = use => use.RainStreakWidth,
            Shown = use => use.RainStreakShow,
            Pace = use => use.RainStreakSpeed,
            LampLit = use => use.RainStreakLamp,
            Grows = use => use.RainStreakGrow,
            Far = use => use.RainStreakFar,
            Close = use => use.RainStreakClose,
            Crowd = use => use.RainStreakCrowd,
            CurtainSharp = use => use.PrecipSharp,
            CurtainDetail = use => use.PrecipDetail,
            CurtainRipple = use => use.PrecipRipple,
            // (Not the 7 above: the curtains have always been drawn by 8, and the two are kept apart so neither look changes.)
            CurtainFall = use => 8f,
            Fills = use => use.RainFill,

            // To snow under half a degree of frost.
            ByTemperature = true,
            TurnsAt = -0.5f,
            TurnsWarmer = false,
            TurnsInto = WeatherState.TypeSnow,

            Water = true,
            Melts = false,
            BuildSeconds = 20f,         // (a downpour soaks a bare surface in about that)
            SnowBlows = true,
            BlownLands = 0f,

            FlakesOnVisor = false,
            FrostsVisor = false,

            RainLoops = true,
        };

        public static readonly Material Snow = new Material
        {
            Number = WeatherState.TypeSnow,
            Key = "snow",
            Tab = "SNOW",
            Page = 1,
            BuildUpHeading = "Snow: build-up",

            // (As set for it on the Precipitation page, which is also what the curtains of snow falling from the cloud go by.)
            FallOnEarth = () => MathHelper.Clamp(WeatherState.SnowFallSpeed, 0.3f, 8f),
            SeenFalling = true,
            Flakes = 1f,
            Many = use => use.SnowFlakes,
            Size = use => use.SnowFlakeSize,
            Shown = use => use.SnowFlakeShow,
            Pace = use => use.SnowFlakeSpeed,
            LampLit = use => use.SnowFlakeLamp,
            Grows = use => use.SnowFlakeGrow,
            Far = use => use.SnowFlakeFar,
            Close = use => 5f,
            Crowd = use => 1f,
            CurtainSharp = use => use.SnowSharp,
            CurtainDetail = use => use.SnowDetail,
            CurtainRipple = use => use.SnowRipple,
            CurtainFall = use => use.SnowFallSpeed,
            Fills = use => 0f,          // (the curtain of snow is several times as thick as rain's and leaves no gap)

            // Back to rain over a degree and a half above freezing.
            ByTemperature = true,
            TurnsAt = 1.5f,
            TurnsWarmer = true,
            TurnsInto = WeatherState.TypeRain,

            Water = false,
            Melts = true,
            BuildSeconds = 20f,
            WashedBy = 2f,
            LeavesWet = 10f,
            Colour = new Vector3(0.80f, 0.84f, 0.90f),
            Gloss = 0.35f,
            Opacity = 1f,
            Crevice = 0.3f,
            WetDarkens = 0f,
            SlopeFull = 0.75f,          // (41 degrees, about where fresh snow begins to slide)
            SlopeNone = 0.30f,          // (and 73: a little clings to all but a sheer face)
            SnowBlows = true,
            BlownLands = 0.6f,

            FlakesOnVisor = true,
            FrostsVisor = true,

            RainLoops = false,
        };

        public static readonly Material Dust = new Material
        {
            Number = WeatherState.TypeDust,
            Key = "dust",
            Tab = "DUST",
            Page = 2,
            BuildUpHeading = "Dust: build-up",

            FallOnEarth = () => 0.5f,
            SeenFalling = false,
            Flakes = 0f,

            ByTemperature = false,

            Water = false,
            Melts = false,
            BuildSeconds = 60f,         // (there is far less in the air of a dust storm than falls in a snowstorm)
            WashedBy = 1f,
            LeavesWet = 0f,
            Colour = new Vector3(0.42f, 0.30f, 0.19f),
            Gloss = 0.08f,
            Opacity = 0.85f,
            Crevice = 0.3f,
            WetDarkens = 0.4f,
            SlopeFull = 0.82f,          // (35 degrees, the slope that a heap of dry sand comes to)
            SlopeNone = 0.57f,          // (and 55: what is fine enough to cling)
            // (Fine mineral dust sends on nine tenths of the red light it stops and takes more of the blue: a storm is tan by day, and
            // goes orange and red where the sun comes through much of it. The lying cover's Colour is darker: that is lit from one side only.)
            AirColour = new Vector3(0.92f, 0.72f, 0.48f),
            Rows = MaterialRows.Dust(),
            SnowBlows = false,
            BlownLands = 0f,

            FlakesOnVisor = false,
            FrostsVisor = false,

            RainLoops = false,
        };

        /// <summary>All of them, in the order of the menu's tabs.</summary>
        public static readonly Material[] All = { Rain, Snow, Dust };

        /// <summary>The material in use: what is falling and building up on surfaces just now.</summary>
        public static Material Now => Of(WeatherState.Type);

        /// <summary>What the weather goes back to when a material the temperature does not choose between is switched off by hand.</summary>
        public static Material Usual => Rain;

        /// <summary>The material with this number. (Any number that is none of them is snow, as a name that is none of them is.)</summary>
        public static Material Of(int number)
        {
            return number == Dust.Number ? Dust : number == Rain.Number ? Rain : Snow;
        }

        /// <summary>The material with this name in the settings file or in a chat command. Anything else is snow, which is what an unknown name has always been read as.</summary>
        public static Material Named(string key)
        {
            return key == Dust.Key ? Dust : key == Rain.Key ? Rain : Snow;
        }

        /// <summary>Whether this is the name of one of them, said exactly.</summary>
        public static bool Known(string key)
        {
            foreach (Material one in All)
                if (one.Key == key)
                    return true;
            return false;
        }

        /// <summary>The material whose tab this is in the menu, counted from the left.</summary>
        public static Material OnPage(int page)
        {
            return page == Snow.Page ? Snow : page == Dust.Page ? Dust : Rain;
        }

        /// <summary>
        /// One of the figures for what is seen falling round the camera, or for a curtain: rain's, snow's, or between
        /// the two by how much of it is snow (0 to 1). Dust is not part of it: it does not come down from the cloud.
        /// </summary>
        public static float Seen(Resolved use, float snow, Func<Material, Func<Resolved, float>> which)
        {
            return MathHelper.Lerp(which(Rain)(use), which(Snow)(use), snow);
        }
    }
}
