using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The film on the helmet visor: the mist that rain leaves on it between the drops, and the grain that comes as the mist
    /// thickens. (The menu calls the two together the visor's frost. Ice on it is another thing: Visor.GrowIce.)
    ///
    /// It is the visor's own, and goes by what reaches the visor. It used to be read from the sums kept for windows
    /// (ShelterFeed), which stand out in the weather all the time: those fill while it rains, wherever the player is, so
    /// the first step out of a door showed all of the film at once.
    ///
    /// What is kept is how much has landed, as a dose, and what a place on the visor shows of it is 1 - exp(-dose x share),
    /// its share being more where the rain strikes and in patches (Visor's shader). So it starts faint and in patches, runs
    /// together, and comes to a full even film. Rain adds to it by how hard it falls on the visor; drying takes from it, the
    /// more the less it is being rained on. In a doorway the two come to a level between. Damp air and the wearer's breath
    /// by themselves keep up a small part of it. Kept once a frame whether or not the visor is in view: nothing here is ever
    /// set to a new value at once, except on a bare visor.
    /// </summary>
    internal static class VisorFilm
    {
        /// <summary>A full film at a strength of 1: how misted and how grainy it is.</summary>
        internal const float FullMist = 0.8596f, FullGrain = 0.2387f;

        /// <summary>As much as can lie on it: at this dose the thinnest places are nearly full as well.</summary>
        internal const float Most = 6f;

        /// <summary>What the film goes by, for one frame.</summary>
        internal struct Air
        {
            public float Rain;      // how hard it rains on the visor, 0 to 1: nothing under a roof or with the helmet open
            public float Keeps;     // the dose that damp air and breath keep up by themselves
            public float Dries;     // how quickly it goes, against the usual: more in warm or fast air
            public float Past;      // the air going past, m/s, as it tears at the grain
        }

        internal struct State
        {
            public float Dose;      // what lies on it
            public float Wets;      // how fast rain is adding to it, 0 to 1, eased
            public float Thick;     // light rain leaves a thinner mist than heavy rain: what is on it now was left by rain this hard
            public float Holds;     // how much of the grain the wind lets stand, eased
        }

        internal static State Now = Bare;

        internal static State Bare => new State { Thick = 0.6f, Holds = 1f };

        /// <summary>How far mist and grain have gathered where a place gets a share of 1, 0 to 1: what the shader shares out over the visor.</summary>
        internal static float Mist => Part(Now.Dose);
        internal static float Grain => Part(GrainDose(Now));

        internal static float Part(float dose) => 1f - (float)Math.Exp(-dose);

        // The grain is the mist's droplets run together into larger ones: none until there is some mist, and then all of it.
        internal static float GrainDose(in State film)
        {
            float t = MathHelper.Clamp((film.Dose - 0.3f) / 2.7f, 0f, 1f);
            return film.Dose * t * t * (3f - 2f * t);
        }

        // How much of what could be is being added by rain this hard: all of it from two fifths of the hardest rain on, as on windows.
        internal static float Wetting(float rain)
        {
            float t = MathHelper.Clamp(rain * 2.5f, 0f, 1f);
            return t * (float)Math.Sqrt(t);
        }

        private static float Toward(float seconds, float takes) => 1f - (float)Math.Exp(-seconds / Math.Max(takes, 0.01f));

        /// <summary>One frame. `build`: seconds from bare to 95 parts in a hundred in heavy rain. `fade`: seconds from full to nothing out of it.</summary>
        internal static void Step(ref State film, float seconds, in Air air, float build, float fade)
        {
            if (!(seconds > 0f))
                return;

            build = MathHelper.Clamp(build, 5f, 300f);
            fade = MathHelper.Clamp(fade, 5f, 300f);

            // It sets in slowly, over a sixth of the time, and with it the whole of it has an easy start and no jerk at a doorway.
            float wets = Wetting(air.Rain);
            film.Wets += (wets - film.Wets) * Toward(seconds, wets > film.Wets ? Math.Min(build / 6f, 12f) : Math.Min(fade / 8f, build / 2f));
            float gathers = film.Wets * 3.6f / build;
            if (wets > 0f)
                film.Thick += (0.6f + 0.4f * MathHelper.Clamp(air.Rain, 0f, 1f) - film.Thick) * Math.Min(1f, seconds * gathers / Math.Max(film.Dose, 0.2f));

            float dose = film.Dose + seconds * gathers;
            float keeps = Math.Max(air.Keeps, 0f);
            if (dose > keeps)
            {
                // Quickest while there is most, and a little at the least, so that it comes to an end: from the most there can be to nothing in the time set.
                float share = 4f / (fade * 7f / 8f);
                float off = (1f - film.Wets) * Math.Max(air.Dries, 0f) * share * (dose - keeps + 0.0187f * Most);
                dose = Math.Max(keeps, dose - seconds * off);
            }
            else
                dose += (keeps - dose) * Toward(seconds, build * 0.8f);

            film.Dose = MathHelper.Clamp(dose, 0f, Most);

            // Fast air takes the grain off, rain or no rain (half of it at 55 m/s), and it comes back as it came.
            float tears = air.Past / 55f;
            tears *= tears;
            float holds = 1f / (1f + tears * tears);
            film.Holds += (holds - film.Holds) * Toward(seconds, holds < film.Holds ? 1.5f : build / 4f);
        }
    }
}
