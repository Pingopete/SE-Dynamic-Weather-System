using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>From the least to the most that would still be right.</summary>
    internal struct Wanted
    {
        public float Least, Most;

        public Wanted(float least, float most)
        {
            Least = least;
            Most = most;
        }

        public bool Holds(double value) => value >= Least - 1e-6 && value <= Most + 1e-6;
    }

    /// <summary>
    /// A kind of climate, and the mix of weather that would be right for it: what the count of the weather is held against
    /// (tools\climate-check.ps1). The figures are ranges round what is measured on the Earth in country of that kind, and
    /// docs-research\refactor\day-mix-baseline.md says where each comes from. They are there to show which rule of the model wants
    /// looking at. The rules are to be put right and never the outcome: nothing that makes weather may read this.
    ///
    /// They are shares of time, so the length of the day and the size of the planet do not come into them: that a tenth of all
    /// hours are wet means the same on every planet.
    /// </summary>
    internal sealed class ClimateKind
    {
        public readonly string Name, Where;
        public readonly char Letter;

        /// <summary>Per cent of all hours that should be of each kind of weather, in the order of WeatherKind.</summary>
        public readonly Wanted[] Hours;

        /// <summary>Per cent of all hours that should be fair (clear or scattered cloud), and that should have rain, snow or thunder.</summary>
        public readonly Wanted Fair, Falls;

        /// <summary>Per cent of the sky that cloud should hide, taken over all hours.</summary>
        public readonly Wanted Hidden;

        /// <summary>Per cent of all days that should be fair, grey but dry, wet with no thunder, with thunder, and with frequent thunder (which are among those with thunder).</summary>
        public readonly Wanted[] Days;

        private ClimateKind(string name, char letter, string where, Wanted fair, Wanted falls, Wanted hidden, Wanted[] hours, Wanted[] days)
        {
            Name = name;
            Letter = letter;
            Where = where;
            Fair = fair;
            Falls = falls;
            Hidden = hidden;
            Hours = hours;
            Days = days;
        }

        private static Wanted W(float least, float most) => new Wanted(least, most);

        public const int Temperate = 0, Equatorial = 1, Subtropical = 2, Desert = 3, Polar = 4, Mountain = 5, ThinAir = 6;

        // Where one ends and the next begins: degrees from the sun's path, height as a share of the weather depth, how much water
        // the ground gives the air (GroundSurvey.Water), and how much air there is next to the stock planet's (PlanetFacts.AirAmount).
        public const float EquatorialTo = 18f, SubtropicalTo = 30f, PolarFrom = 62f, HighFrom = 0.3f, DryUnder = 0.15f, FrozenFrom = 0.5f, ThinUnder = 0.3f;

        // (Bare rock on a steep slope gives little water because it is steep. It is no desert, and has the climate of the country it stands in.)
        public const float SteepFrom = 0.7f;

        //                                                  clear       scattered   broken      overcast    fog          drizzle        steady       showers      thunder         frequent        snow         dust
        public static readonly ClimateKind[] All =
        {
            new ClimateKind("temperate", 'T', "damp ground 30 to 62 degrees from the sun's path", W(35f, 60f), W(10f, 25f), W(40f, 65f),
                new[] {                                     W(12f, 30f), W(20f, 38f), W(12f, 25f), W(12f, 30f), W(0.5f, 5f), W(1.5f, 6f), W(3f, 10f), W(2f, 8f), W(0.2f, 2f), W(0.02f, 0.6f), W(0f, 6f), W(0f, 0.5f) },
                new[] { W(30f, 55f), W(15f, 35f), W(18f, 42f), W(1.5f, 10f), W(0.2f, 3f) }),
            new ClimateKind("equatorial", 'E', "damp ground within 18 degrees of the sun's path", W(28f, 52f), W(10f, 25f), W(48f, 72f),
                new[] {                                     W(3f, 15f), W(22f, 42f), W(20f, 38f), W(8f, 22f), W(0f, 4f), W(0f, 3f), W(2f, 7f), W(4f, 12f), W(1.5f, 6f), W(0.2f, 2f), W(0f, 0.2f), W(0f, 0.3f) },
                new[] { W(10f, 35f), W(10f, 30f), W(25f, 55f), W(12f, 40f), W(3f, 15f) }),
            new ClimateKind("subtropical", 'S', "damp ground 18 to 30 degrees from the sun's path", W(55f, 85f), W(3f, 13f), W(22f, 45f),
                new[] {                                     W(25f, 50f), W(25f, 42f), W(8f, 20f), W(4f, 14f), W(0f, 3f), W(0f, 2f), W(1f, 4f), W(1f, 6f), W(0.3f, 3f), W(0.05f, 1f), W(0f, 1f), W(0f, 2f) },
                new[] { W(55f, 82f), W(6f, 20f), W(6f, 22f), W(2f, 12f), W(0.3f, 4f) }),
            new ClimateKind("desert", 'D', "dry ground that is not just steep rock, within 62 degrees of the sun's path", W(78f, 97f), W(0.1f, 3f), W(5f, 28f),
                new[] {                                     W(50f, 85f), W(10f, 35f), W(1f, 10f), W(0f, 5f), W(0f, 1f), W(0f, 0.5f), W(0f, 1f), W(0f, 1.5f), W(0f, 1f), W(0f, 0.3f), W(0f, 0.5f), W(1f, 8f) },
                new[] { W(80f, 97f), W(1f, 12f), W(0.3f, 6f), W(0f, 4f), W(0f, 1.5f) }),
            new ClimateKind("polar or ice", 'P', "more than 62 degrees from the sun's path, or frozen ground", W(30f, 65f), W(8f, 28f), W(35f, 65f),
                new[] {                                     W(18f, 45f), W(10f, 28f), W(8f, 20f), W(12f, 35f), W(1f, 8f), W(0f, 2f), W(0f, 2f), W(0f, 1f), W(0f, 0.1f), W(0f, 0.02f), W(8f, 25f), W(0f, 1f) },
                new[] { W(20f, 50f), W(18f, 45f), W(20f, 50f), W(0f, 0.5f), W(0f, 0.1f) }),
            new ClimateKind("high mountain", 'M', "ground higher than 0.3 of the weather depth", W(25f, 60f), W(12f, 30f), W(40f, 65f),
                new[] {                                     W(12f, 35f), W(10f, 30f), W(8f, 22f), W(5f, 22f), W(6f, 35f), W(0f, 3f), W(1f, 6f), W(1f, 6f), W(0.2f, 2.5f), W(0f, 0.6f), W(3f, 20f), W(0f, 0.5f) },
                new[] { W(20f, 45f), W(15f, 40f), W(25f, 55f), W(1.5f, 12f), W(0f, 3f) }),
            new ClimateKind("thin air", 'A', "all of a planet whose air is thinner than 0.3 of the stock planet's", W(80f, 99f), W(0f, 2f), W(1f, 18f),
                new[] {                                     W(60f, 95f), W(3f, 25f), W(0f, 8f), W(0f, 5f), W(0f, 4f), W(0f, 0.2f), W(0f, 0.2f), W(0f, 0.2f), W(0f, 0.1f), W(0f, 0.05f), W(0f, 2f), W(1f, 12f) },
                new[] { W(75f, 98f), W(1f, 20f), W(0f, 5f), W(0f, 0.5f), W(0f, 0.2f) }),
        };

        public static int Of(PlanetFacts planet, SunPath sun, Vector3 way, float ground, float depth, float water, float frozen, float steep)
        {
            if (planet.AirAmount < ThinUnder)
                return ThinAir;
            if (ground >= HighFrom * depth)
                return Mountain;
            double off = sun.SunLatitude(way) * 180.0 / Math.PI;
            if (off >= PolarFrom || frozen >= FrozenFrom)
                return Polar;
            if (water < DryUnder && steep < SteepFrom)
                return Desert;
            return off < EquatorialTo ? Equatorial : off < SubtropicalTo ? Subtropical : Temperate;
        }
    }
}
