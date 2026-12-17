using System;
using VRageMath;

namespace WeatherSurfaces
{
    // What falls near freezing is some rain and some snow, as on the ground; and how long what lies on a thing lasts there.
    internal static partial class WeatherState
    {
        /// <summary>
        /// Whether what falls here is a mixture by the warmth: while the weather model says how warm it is here and what falls
        /// is left to the temperature (rain or snow, not dust, and not picked by hand).
        /// </summary>
        public static bool Mixes => TypeAuto && SkyModel && SkyDrive && WeatherMap.HereValid && Materials.Now.ByTemperature;

        /// <summary>
        /// How much of what is coming down here is snow, 0 to 1: by the ground's own rule (Land.Cold) while it mixes, so that
        /// near freezing some of each falls, as the ground's record has it; otherwise all of it or none, by the material in use.
        /// </summary>
        public static float SnowShare => Mixes ? Land.Cold(WeatherMap.HereWarmth) : Materials.Now == Materials.Snow ? 1f : 0f;

        /// <summary>How much of what is coming down here is of the materials that answer yes, 0 to 1 (ShareOf of each, added).</summary>
        public static float ShareWhere(Func<Material, bool> which)
        {
            float share = 0f;
            foreach (Material one in Materials.All)
                if (which(one))
                    share += ShareOf(one);
            return Math.Min(share, 1f);
        }

        private static readonly Func<Material, bool> IsWater = m => m.Water;

        /// <summary>How much of what is coming down here is water (rain), 0 to 1: what wets glass, drops on surfaces and the visor go by.</summary>
        public static float WaterShare => ShareWhere(IsWater);

        /// <summary>How much of what is seen falling round the camera is to be flakes, 0 to 1 (each material's Flakes, by its share).</summary>
        public static float FlakesWanted
        {
            get
            {
                float flakes = 0f;
                foreach (Material one in Materials.All)
                    flakes += ShareOf(one) * one.Flakes;
                return MathHelper.Clamp(flakes, 0f, 1f);
            }
        }

        // ---- what lies on things ----------------------------------------------------------------------------------------

        // How much less a full cover on a thing's side holds than a full cover of the ground: a centimetre or so on a hull or a
        // suit, where the ground's is some ten, and none of the ground's depth of cold underneath it.
        private const float ThinOnThings = 8f;

        /// <summary>Seconds (the player's own) for a full cover of snow in a sealed, heated room to melt: a few minutes. It leaves the thing wet, which dries as wet does.</summary>
        public const float IndoorsMelts = 150f;

        // The least time a full cover on a thing goes in, whatever the time speed: it shrinks as patches, it does not blink out.
        private const float ThingLeast = 60f;

        /// <summary>
        /// Seconds of the planet's own time for a full cover of snow on a thing out in the weather to go, with nothing more
        /// falling on it, as warm as it is and with so much air going past it (m/s): the ground's rule (Land.SnowLasts) for a
        /// layer some eight times thinner, which the air reaches from all round. Above freezing it melts, the faster the more
        /// wind: about four hours at two degrees in still air, two in a breeze, under an hour at ten. Under freezing it only goes
        /// off into the air, a little faster in wind: four days at freezing, ten in hard frost, so out in the cold it stays.
        /// </summary>
        public static float ThinSnowLasts(float warmth, float airPast)
        {
            float wind = MathHelper.Clamp(airPast, 0f, 30f);
            float melts = 0.4f * Math.Max(warmth, 0f) * (1f + wind / 5f);
            float goes = 0.03f * (float)Math.Exp(Math.Min(warmth, 0f) / 10f) * (1f + wind / 10f);
            return 86400f / (ThinOnThings * (melts + goes));
        }

        /// <summary>
        /// The same as FadeOf, for what lies on a thing and not on the ground: snow goes by ThinSnowLasts out in the weather, and
        /// melts within minutes in a sealed room (`sealedIn`), by how warm it is where the thing is; the rest go as FadeOf says. Set by hand (FadeAuto off), as set.
        /// </summary>
        public static float ThingFadeOf(Material material, float airPast, bool sealedIn) => ThingFadeOf(material, airPast, sealedIn, WeatherMap.HereWarmth);

        public static float ThingFadeOf(Material material, float airPast, bool sealedIn, float warmth)
        {
            if (!FadeAuto || !material.Melts)
                return FadeOf(material);
            if (sealedIn)
                return IndoorsMelts;
            if (!WeatherMap.HereValid)
                return FadeOf(material);
            return Math.Max(ThinSnowLasts(warmth, airPast) / Math.Max(SpeedNow, 1e-4f), ThingLeast);
        }
    }
}
