using System;
using VRageMath;

namespace WeatherSurfaces
{
    // The test controls of what falls and lands near the camera (the owner's words of 15 December, 22:55 and 22:58): for each
    // effect an AUTO switch, on by default, that leaves it to the weather; off, a value set by hand takes the place of the
    // weather's, so that it rains round you whatever the clouds do. And an Amount (x), 1 by default, that scales how much of
    // the effect there is for the same weather. With every one of them as it comes, nothing is changed.
    internal static partial class WeatherState
    {
        // Drops in the air: by the rain where each drop is (AUTO), or this share of the heaviest rain everywhere round you.
        public static bool DropsAuto = true;
        public static float DropsHand = 1f;
        public static float DropsAmount = 1f;

        // How plainly drops further off are seen: how long they may be drawn, as a share of how far a drop going by is really seen drawn out, and how much light they carry (DropThere in RainDrops.hlsl).
        public static float DropsFarLong = 1f;

        // How many times its own thickness is added to the drawn rain just past where the drops end (Filled in Sky.cs).
        public static float RainFill = 1.3f;

        // Drops that fall from the edges of roofs and rocks (EdgeDrips.cs): how many points of an edge drip, 1: three to two metres. 0: none.
        public static float EdgeDrips = 1f;

        // How many more drops a gust shakes off wet edges, and how much less they drip after it (EdgeDrips.Gusts.cs). 0: they drip as if it blew evenly.
        public static float DripsInGusts = 1f;

        // Flakes in the air: the same for snow.
        public static bool FlakesAuto = true;
        public static float FlakesHand = 1f;
        public static float FlakesAmount = 1f;

        // Instantaneous falling snow only. Intensity can include drifting
        // powder and a long release, so use the direct measurement in Auto.
        public static float LocalSnow => WeatherAir > 0.05f && !IndoorsHere
            ? MathHelper.Clamp((_rainDriving ? RainHere : StrengthHere) * SnowShare, 0f, 1f) : 0f;

        // Instantaneous liquid precipitation. Keep the slower storm envelope
        // and its indoor attenuation for the general rain ambience.
        public static float LocalRain => IndoorsHere ? 0f : RainOutside;

        // The same with no regard to a sealed room: how hard it rains outside
        // at this place, for the sound of it heard from under cover.
        public static float RainOutside => WeatherAir > 0.05f
            ? MathHelper.Clamp((_rainDriving ? RainHere : StrengthHere) * WaterShare, 0f, 1f) : 0f;

        // Drops on glass: how hard it rains on the panes (AUTO: as hard as at the camera), and how many land for that.
        public static bool GlassAuto = true;
        public static float GlassHand = 1f;
        public static float GlassAmount = 1f;

        // Whether what stands over glass, in the way the rain really comes, keeps the drops, the mist and the frost off it (PaneShadow.cs). Off: any roof straight above does, and nothing else.
        public static bool GlassShadow = true;

        // What lands on the visor (rain, snow): AUTO as hard as it falls on you, or by hand. (How much of it lands for that is
        // Visor rain amount and Snowflake build rate.)
        public static bool VisorAuto = true;
        public static float VisorHand = 1f;

        // The coloured view of what keeps the drops off: every drop is drawn, green where it falls, red where blocks keep it off and blue where the ground does.
        public static bool ShelterView;

        // The view of where one way of drawing ends and the next begins (Borders.cs): 0 off, 1 all of them, 2 to 7 one kind each.
        public static int ShowBorders;

        /// <summary>How many drops or flakes there are to a place in the heaviest rain (Falling drops, Falling flakes), each times its own Amount: rain's, snow's, or between by `snow` (0 to 1).</summary>
        internal static float FallingMany(Resolved use, float snow)
        {
            return MathHelper.Lerp(Materials.Rain.Many(use) * DropsAmount, Materials.Snow.Many(use) * FlakesAmount, snow);
        }

        /// <summary>Whether what is seen falling is set by hand (its AUTO off): rain's switch while it is mostly rain, snow's while it is mostly snow.</summary>
        internal static bool FallingByHand(float snow) => snow < 0.5f ? !DropsAuto : !FlakesAuto;

        /// <summary>How hard it falls everywhere round the camera while it is set by hand, 0 to 1 of the heaviest.</summary>
        internal static float FallingHand(float snow) => MathHelper.Clamp(snow < 0.5f ? DropsHand : FlakesHand, 0f, 1f);
    }
}
