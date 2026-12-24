using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// How a setting's value on the stock planet becomes its value on the planet the sky is of. A setting keeps, in
    /// the file and in WeatherState, the value it has on the stock planet (60 km, the game's own Earth-like); the
    /// value used is that times a factor worked out from the planet, and every factor is exactly 1 on the stock
    /// planet. Each setting that is a size or a rate of the weather names its rule in the settings table
    /// (SettingsTable.cs, ByPlanet); the rest have none and are used as they are.
    /// </summary>
    internal enum PlanetRule
    {
        None,               // not a thing that depends on the planet: used as it is
        Same,               // a size or a rate of the weather that is the same on every planet by decision: a real-world size, a real-world rate, or the player's own seconds
        AirDepth,           // goes with how deep the weather is: its heights and depths, and the sizes of the cloud that stands in it
        AirDepthLess,       // goes with it where the weather is shallower than on the stock planet, and as it is set where it is deeper: the cloud's finest bumps, which have to stay fine for an eye close to them, and the walk's step by the camera
        PerMetre,           // goes the other way, one over the depth: how thick a thing is to look through for each metre of it, so that the whole depth of it hides as much on every planet
        Horizon,            // goes with how far off the horizon is: the square root of the radius
        Relief,             // goes with how high the planet's mountains stand over its low ground
        Fall                // goes with how fast things fall through the air at the surface: gravity over the air's density
    }

    /// <summary>The factors of one planet, one for each rule, and the scales of the lengths that are not settings. All are exactly 1 on the stock planet.</summary>
    internal struct PlanetFactors
    {
        /// <summary>
        /// The settings' factors, one for each rule (Of). AirDepth is the one that matters: how many times as deep the
        /// weather is as on the stock planet, which is the planet's own part (Own) times the owner's Weather depth. The
        /// next two are made from it, for the settings that do not go with it one for one (see PlanetRule).
        ///
        /// So the cloud of a planet is the stock planet's made smaller or larger, and lit the same; only its finest bumps are
        /// never made larger, or cloud close to the camera would be smooth. (It was tried with the size of the bumps on its
        /// edges, and of the rises of its tops, going by the square root: on a 10 km planet they were then twice as wide as
        /// the fair-weather layer is thick, and the cloud came out grey; on a 1,000 km one it came out flat and white.)
        ///
        /// The last three are 1 on every planet, so their settings are used as they are set. Horizon: no setting goes by it
        /// any more (how far out snow on the ground was drawn did, until it was kept and drawn the whole planet over).
        /// Relief: by it the wind of high country would begin 500 m up on a 10 km planet and 50 km up on a
        /// 1,000 km one, and neither is right. Fall: how fast things fall is for the materials to say (Materials.cs).
        /// </summary>
        public float AirDepth, AirDepthLess, PerMetre, Horizon, Relief, Fall;

        /// <summary>The planet's own part of AirDepth: what it is with the owner's Weather depth at 1.</summary>
        public float Own;

        /// <summary>
        /// The two scales of the lengths that are not settings: the distances the drawing had fixed in metres, each
        /// tuned on the stock planet. Size is the planet's radius over the stock planet's 60 km (the game's average
        /// radius, which is exactly 60 km there). Sight is its square root: how far off the horizon is goes with that.
        /// Every such length is today's figure times one of the two, by the rule given with it below, and nowhere else.
        /// (They are kept apart from Horizon and Relief above, which are for settings and are still 1 everywhere.)
        /// </summary>
        public float Size, Sight;

        /// <summary>How much longer a step through falling rain gets for each metre further off (see For).</summary>
        public float RainGrows;

        /// <summary>The radius of the stock planet, metres: the planet every fixed length was tuned on.</summary>
        public const double StockRadius = 60000.0;

        /// <summary>The factors of the stock planet: nothing changed.</summary>
        public static readonly PlanetFactors One = new PlanetFactors
        {
            AirDepth = 1f, AirDepthLess = 1f, PerMetre = 1f, Horizon = 1f, Relief = 1f, Fall = 1f, Own = 1f, Size = 1f, Sight = 1f, RainGrows = RainGrowsStock
        };

        /// <summary>
        /// The factors of the planet the sky is of, with the owner's Weather depth (`wished`: how many times what suits
        /// the planet). With no planet they are the stock planet's, times that.
        /// </summary>
        public static PlanetFactors For(PlanetFrame frame, float wished)
        {
            PlanetFactors factors = One;
            PlanetFacts sky = frame?.Sky;
            if (sky != null && sky.Radius > 0f)
            {
                double size = sky.Radius / StockRadius;
                factors.Size = (float)size;
                factors.Sight = (float)Math.Sqrt(size);
                factors.RainGrows = RainGrowsFor(factors.Sight);
                factors.Own = (float)OwnDepth(sky, out _, out _);
            }

            // (On the stock planet with the owner's at 1 this is 1 times 1, and all three are exactly 1: not a bit of any
            // setting is changed. A wish that is not a number counts as 1.)
            double depth = Math.Max(Math.Min(Wanted(factors.Own, wished), Deepest(frame, factors.Own)), DepthLeast);
            factors.AirDepth = (float)depth;
            factors.AirDepthLess = Math.Min(factors.AirDepth, 1f);
            factors.PerMetre = (float)(1.0 / depth);
            return factors;
        }

        // ---- how deep a planet's weather is ----------------------------------------------------------------------------
        //
        // The game says how far up a planet's air goes (PlanetFacts.AirLimit). On a planet made as the stock one is, that
        // is 0.24 of its radius: 2.4 km on a 10 km planet, 14.4 km on the stock planet, 240 km on a 1,000 km one. Cloud
        // has to stay inside it, and on a small planet that is what decides; but followed alone it gives a large planet
        // weather a hundred kilometres deep. What holds it there is physics: the height over which air thins away goes by
        // how warm it is and how hard it is pulled, and not by the size of the planet at all. The two are joined as
        // G P / (G + P), which is close to the lesser of them where they are far apart and has no corner where they cross.
        //
        // Over the stock planet's that makes 0.21 at 10 km, 0.57 at 30, 1 at 60, 1.6 at 120, 2.4 at 250, 3.6 at 1,000 and
        // 4.2 at the size of the Earth, where with the owner's settings the tallest storms stand 24 km high.

        private const double UsualAir = 0.24;       // how far up the air usually goes, as a share of the radius: hills to 0.12 of it, and air to twice their height
        private const double Believed = 2.0;        // the game's figure is believed up to this many times the usual one, and down to one over this many times it
        private const double ThinsAway = 48000.0, StockWarmth = 288.0;      // the height from physics, metres, for air as warm as the stock planet's and pulled as hard (fitted, so that a planet the size of the Earth has storms of the height the owner asked for)
        private const double StockDepth = 14400.0 * ThinsAway / (14400.0 + ThinsAway);      // what the two come to on the stock planet: 11,077 m
        private const double AsStock = 0.03;        // a planet that comes out this close to the stock planet counts as it (the game's Mars and Alien: the same size, pulled a little less and a little more)
        private const double OwnMost = 6.0, DepthLeast = 0.05, DepthMost = 12.0;        // the most a planet's own depth can be, and the least and the most with the owner's Weather depth in it
        private const double TopsUnder = 0.95;      // how much of the way up to where the game's air ends the tallest storms may reach (see Deepest)

        /// <summary>
        /// How many times as deep as the stock planet's a planet's own weather is. `usual`: how far up the air of a planet
        /// of this size usually goes, metres; `taken`: how far up this one's is taken to go.
        ///
        /// That is the game's figure, but not whatever it says. The game makes it of the height of the planet's hills and a
        /// number in the planet's definition, and from one planet to the next that number runs from a half to twenty, where
        /// two is usual, and the hills from next to nothing to an eighth of the radius. One planet of 30 km has its air end
        /// 200 m up. So a figure over twice what is usual for the size, or under half of it, is held there; and where the
        /// game gives none the usual one is taken (Planets.Read has put it in). Line says when either was done.
        /// </summary>
        private static double OwnDepth(PlanetFacts sky, out double usual, out double taken)
        {
            usual = UsualAir * sky.Radius;
            double given = sky.AirLimit;
            taken = given > 0.0 ? Math.Min(Math.Max(given, usual / Believed), usual * Believed) : usual;
            double pull = sky.SurfaceGravity > 0f ? Math.Min(Math.Max(sky.SurfaceGravity, 0.25), 4.0) : 1.0;
            double thins = ThinsAway * Warmth(sky.Level) / StockWarmth / pull;
            double depth = taken * thins / (taken + thins) / StockDepth;
            return Math.Abs(depth - 1.0) < AsStock ? 1.0 : Math.Min(Math.Max(depth, DepthLeast), OwnMost);
        }

        // The depth a planet's weather would have by what suits the planet and the owner's Weather depth, whatever there is room for.
        private static double Wanted(float own, float wished)
        {
            return Math.Min(Math.Max(own * (wished >= 0f ? wished : 1.0), DepthLeast), DepthMost);
        }

        /// <summary>
        /// The deepest a planet's weather may be, so that no cloud stands above where the game's air ends: over that there is
        /// nothing in the game for an atmospheric thruster or a parachute to work on, and our own rain and thunder are silent.
        /// What has to fit is the tallest storm the settings allow, from the planet's low ground up through the lowest cloud
        /// base and the whole depth of cloud; it is made to stand a little under the end (TopsUnder).
        ///
        /// On most planets this never acts: the tops stand less than half of the way up. It acts where the owner's Weather
        /// depth is turned well up on a small planet, and on planets whose hills are low for their size, for the game makes the
        /// height of the air out of the height of the hills. On the game's Pertam, and on most of the downloaded planets looked
        /// at, the air ends at a fifth or so of what is usual for the size, and OwnDepth does not believe that little: so their
        /// weather is deeper than that suggests, as far as this lets it.
        ///
        /// On a planet that counts as the stock one it is never less than 1: there, with the Weather depth at 1, every setting
        /// is used as it is set, also a cloud base put higher than the air goes.
        /// </summary>
        private static double Deepest(PlanetFrame frame, float own)
        {
            PlanetFacts sky = frame?.Sky;
            if (sky == null || !(sky.Radius > 0f))
                return DepthMost;

            // (The game counts from the average radius, and the weather stands on the low ground.)
            double ends = sky.AirLimit > 0f ? sky.AirLimit : UsualAir * sky.Radius;
            double room = ends - (frame.GroundKnown ? (double)frame.LowGround - sky.Radius : 0.0);
            double most = TopsUnder * room / Resolved.TallestAsSet();
            return own == 1f ? Math.Max(most, 1.0) : most;
        }

        // How warm a planet's air is, in kelvin, for each of the game's words for it. (The game has only the words: the
        // figures are chosen. The stock planet is Cozy, and a word that is not known counts as that.)
        private static double Warmth(string level)
        {
            switch (level)
            {
                case "ExtremeFreeze": return 210.0;
                case "Freeze": return 250.0;
                case "Hot": return 320.0;
                case "ExtremeHot": return 360.0;
                default: return StockWarmth;
            }
        }

        // ---- how much air a planet has ---------------------------------------------------------------------------------

        private const double AirLeast = 0.01, AirMost = 4.0;        // the least and the most that a planet with air can have: no definition written so far comes near either
        private const double UsualLimit = 2.0;      // how many times the height of its highest hills a planet's air usually goes up: LimitAltitude on the stock planet, and what the game takes where a definition leaves it out
        private const double SkyTells = 0.2;        // a sky with less clean air in it than this share of the stock planet's says that there is little air (of those looked at, the game's three cold moons have 0.0004 to 0.12 and every other planet 0.25 and over)
        private const double DustMost = 0.25;       // less air than this makes dust fly no more readily

        /// <summary>
        /// How much air stands over a planet's ground against the stock planet, for the weather to go by: the density the game
        /// gives its air at the ground, times how far up that air goes. 1 on the stock planet, 0 where there is no air, and
        /// otherwise from AirLeast to AirMost. (Asked through PlanetFacts.AirAmount.)
        ///
        /// How far up is the figure that the depth of the weather is made from (`taken`, in OwnDepth), with all that is said
        /// there of how far the game is to be believed: held to between half and twice what is usual for the size, and the usual
        /// one where the game gives none. It is set against what is usual for the planet's size, and not against the stock
        /// planet's 14.4 km: how deep the weather of a small planet is has its size in it already (Own), and with the size
        /// counted here as well, a 10 km planet made exactly as the stock one would have a fifth of its air, and no cloud.
        ///
        /// But low hills are not little air. The game makes the height of the air out of the height of the highest hill, times a
        /// number in the definition, and nearly every planet that players make has lower hills than the stock one. By that
        /// height alone nearly all of those installed here had about half the stock planet's air, and the new weather gives a
        /// planet with half the air next to no cloud: Komorebi was clear for nine tenths of the time, Miasma, a swamp, for two
        /// thirds. So air that ends low counts as little air only as far as the author's own number says so too: the usual is 2,
        /// and Triton has 0.47.
        ///
        /// And the sky has its say. The definitions of the game's Europa and Titan give no density and no height, and the game
        /// takes the stock planet's for both. But their skies are black by day, with a thirtieth of the stock planet's air in
        /// them. A sky of less than a fifth says that there is little air, and is believed as far as the height is, down to a
        /// half. Of the two the one that says least is taken, not both: both together would leave Triton no weather at all.
        ///
        /// So the game's Triton, Europa and Titan have 0.5, its Alien 1.2, and its Mars and Pertam 1, for in the game's numbers
        /// their air is the stock planet's: what makes their weather dry is their ground. (tools\planet-check.ps1 lists them.)
        /// </summary>
        public static float AirAmount(PlanetFacts facts) { return AirAmount(facts, out _, out _); }

        private static float AirAmount(PlanetFacts facts, out double height, out double sky)
        {
            height = sky = 1.0;
            if (facts == null || !facts.HasAir || !(facts.SurfaceDensity > 0f))
                return 0f;

            OwnDepth(facts, out double usual, out double taken);
            height = usual > 0.0 ? taken / usual : 1.0;
            double hills = (double)facts.MaxRadius - facts.Radius;
            if (height < 1.0 && hills > 0.0)
                height = Math.Max(height, Math.Min(facts.AirLimit / (UsualLimit * hills), 1.0));
            sky = Math.Min(Math.Max(facts.Air.Thickness / SkyTells, 1.0 / Believed), 1.0);
            double amount = facts.SurfaceDensity * Math.Min(height, sky) * Math.Max(height, 1.0);      // (the sky's share is never over 1: the last of these is for air that goes further up than is usual)
            return Math.Abs(amount - 1.0) < AsStock ? 1f : (float)Math.Min(Math.Max(amount, AirLeast), AirMost);
        }

        /// <summary>
        /// How dense a planet's air counts as for the lifting of dust, against the stock planet's: as dense as it is where it is
        /// denser, and otherwise the more the less air there is, up to twice. (Asked through PlanetFacts.DustAir.)
        ///
        /// Thin air has less to push with, and by that alone a planet with three tenths of the air had a sixth of the dust. But
        /// where there is little air nothing wets what lies loose, nothing washes it down again, and it has long been ground as
        /// fine as flour: Mars is the dustiest world there is. And it is the owner's wish that thin air goes with little cloud
        /// and much dust. So the less air there is, the less wind it takes: at half the air five sixths of what it takes on the
        /// stock planet, and at a quarter and under, seven tenths.
        /// </summary>
        public static float DustAir(PlanetFacts facts)
        {
            double amount = AirAmount(facts);
            return amount > 0.0 ? (float)(Math.Max(facts.SurfaceDensity, 1f) / Math.Sqrt(Math.Min(Math.Max(amount, DustMost), 1.0))) : 1f;
        }

        /// <summary>
        /// For the menu's status text, /ws planet and the report of a picture: what the planet makes of the settings. One
        /// line, and another for each thing that is not as it usually is: the owner's Weather depth moved off 1, the
        /// game's figure for the planet's air missing, or held.
        /// </summary>
        public static string Line()
        {
            Resolved used = Resolved.Now;
            PlanetFactors now = used.Planet;
            PlanetFacts sky = Planets.Now.Sky;
            var sb = new StringBuilder("Planet factors: ");
            if (now.AirDepth == 1f && now.Own == 1f)
                sb.Append(sky == null ? "none, there is no planet with air here; settings are used as they are set." : "all x1, as on the stock 60 km planet: settings are used as they are set.");
            else
                sb.Append("weather depth and cloud sizes x").Append(Times(now.AirDepth)).Append(", finest sizes and near step x").Append(Times(now.AirDepthLess))
                    .Append(", cloud and haze for each metre x").Append(Times(now.PerMetre)).Append('.');

            if (used.WeatherDepth != 1f)
                sb.Append("\nThe depth is the planet's own, x").Append(Times(now.Own)).Append(", times what your Weather depth comes to, ").Append(Times(used.WeatherDepth)).Append('.');
            float air = AirAmount(sky, out double height, out double seen);
            if (sky != null && air != 1f)
                sb.Append("\nThe weather goes by x").Append(Times(air)).Append(" of the stock planet's air: its density is ").Append(Times(sky.SurfaceDensity))
                    .Append(seen < height ? ", and there is hardly any air in its sky." : height < 1.0 ? ", and it does not go as far up as is usual." : height > 1.0 ? ", and it goes further up than is usual." : ".");
            if (sky != null && sky.Radius > 0f)
            {
                OwnDepth(sky, out double usual, out double taken);
                if (!(sky.AirLimit > 0f) || sky.Defaulted.IndexOf("air limit", StringComparison.Ordinal) >= 0)
                    sb.Append("\nThe game does not say how far up this planet's air goes: the usual for its size was taken, ").Append(Kilometres(usual)).Append('.');
                else if (Math.Abs(taken - sky.AirLimit) > 1.0)
                    sb.Append("\nThe game ends this planet's air ").Append(Kilometres(sky.AirLimit)).Append(" up, out of line for its size (").Append(Kilometres(usual))
                        .Append(" is usual): it was held to ").Append(Kilometres(taken)).Append('.');
                double wanted = Wanted(now.Own, used.WeatherDepth);
                if (wanted - now.AirDepth > 0.0005)
                    sb.Append("\nThe depth is x").Append(Times(now.AirDepth)).Append(" and not x").Append(Times((float)wanted)).Append(now.AirDepth > (float)DepthLeast
                        ? ": any deeper, and the tallest storms would stand above where the game's air ends."
                        : ", the least there is: the game's air ends so low that the tallest storms stand above it all the same.");
            }

            return sb.ToString();
        }

        private static string Times(float factor)
        {
            return factor.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string Kilometres(double metres)
        {
            return (metres / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " km";
        }

        // ---- the lengths that were fixed in metres, each by one rule -------------------------------------------------
        //
        // In brackets: what each comes to on planets of 10, 60, 250 and 1,000 km. The 60 km figure is the one the code
        // had as a literal, and is given back exactly.

        /// <summary>
        /// How far off the weather is in sight, against the stock planet. Cloud is seen over the edge of the ground as far as its
        /// height lets it, which goes as the square root of the radius times that height. On a planet smaller than the stock
        /// one the two shrink together, and the weather goes out of sight at 5 km on a 10 km planet, not at 11 as Sight alone
        /// has it; on a larger one it is Sight. It goes by the planet's own depth of weather and not by the owner's
        /// Weather depth, so that nothing laid out by it slides about while that slider is moved. (0.19, 1, 2.04 and 4.08.)
        /// </summary>
        public float WeatherSight => Size < 1f ? (float)Math.Sqrt(Size * Math.Min(Own, 1f)) : Sight;

        /// <summary>
        /// How many times further the caps on distance reach: the longest stretch of cloud walked on a line (150 km),
        /// the furthest rain is looked for (150 km), the furthest cloud and air are taken to be where the pictures are
        /// put together (400 km), and the furthest anything solid is (1,000 km). Rule: times Size, never under 1. A line
        /// can lie in the cloud layer of a larger planet for longer in that proportion at the most, and from orbit
        /// everything is further off in that proportion; a small planet needs no shorter caps, which never act there.
        /// (The walk's cap: 150, 150, 625 and 2,500 km.)
        /// </summary>
        public float CapsReach => Math.Max(Size, 1f);

        /// <summary>
        /// How many metres one unit of the rain's kept distance stands for. The distance is kept in half-size numbers,
        /// which end at 65,504, and rain is looked for out to 53.5 km times Sight on a planet larger than the stock one
        /// (RainGrows). Rule: Sight, never under 1. (1, 1, 2.04 and 4.08 m: kept out to 60, 60, 122 and 245 km.)
        /// </summary>
        public float RainUnit => Math.Max(Sight, 1f);

        /// <summary>
        /// How many times further the looks for a mountain's shadow go (the first at 200 m and the last at 40 km on the
        /// stock planet). Rule: times Size. The map's cells are a share of the planet and so are the mountains of a
        /// planet made from the same definition, so the looks fall on the same cells of the map on any planet.
        /// (Reach 6.7, 40, 167 and 667 km; first look 33, 200, 833 and 3,333 m.)
        /// </summary>
        public float RidgeReach => Size;

        /// <summary>
        /// How many times greater the two allowances in height are that a mountain's shadow is given for the map's
        /// coarseness (120 m added to the ground, and an edge 300 m soft, on the stock planet). Rule: times Sight.
        /// They must stay a small share of the cloud's depth, which does not grow as fast as the planet: at Size they
        /// were 2 km and 5 km on a 1,000 km planet and shaded all the low cloud over flat ground.
        /// (49, 120, 245 and 490 m; 122, 300, 612 and 1,225 m.)
        /// </summary>
        public float RidgeAllowance => Sight;

        /// <summary>
        /// How many blocks of the haze banks' noise there are to a metre of ground: one block to 60 km on the stock
        /// planet. Rule: the block's width times WeatherSight, as the distance seen is. (11, 60, 122 and 245 km. On a
        /// 10 km planet the whole world had a third of one block.)
        /// </summary>
        public float HazeBlocks => (float)(1.0 / (StockRadius * WeatherSight));

        /// <summary>
        /// The radius the light on the ground under a cloud is read at, as a multiple of the cloud base's: 1.0002 on
        /// the stock planet, which stands for 12 m over the base. Rule: 12 m, times AirDepthLess. (2.5, 12, 12 and 12 m.)
        /// </summary>
        public float GroundLightAt => (float)(1.0 + 0.0002 / Size * AirDepthLess);

        /// <summary>
        /// How many times further the air under the cloud base is walked for shafts of light when the air is the game's
        /// own (60 km on the stock planet). Rule: times Sight, never under 1. (60, 60, 122 and 245 km.)
        /// </summary>
        public float ShaftReach => Math.Max(Sight, 1f);

        /// <summary>
        /// How far from the camera lightning is looked for, metres: 30 km on the stock planet. Rule: times WeatherSight, as
        /// far as a storm's top is in sight. (5.6, 30, 61 and 122 km. Thunder is sound and is heard to 30 km on every planet.)
        /// The places are laid out on the flat plane the camera stands on, and not round the ball. That is right as long as the
        /// reach is the same share of the radius, a half, which by this rule it is on a small planet too: with the reach at
        /// 12 km on a 10 km planet, most of the places asked after were out of sight behind it.
        /// </summary>
        public double LightningReach => 30000.0 * WeatherSight;

        /// <summary>
        /// How many copies finer the weather's maps are read where the drawing means "over a few kilometres" (the third
        /// copy down on the stock planet, 2.9 km to a cell) or "over some tens of kilometres" (the fifth, 11.8 km). A
        /// cell of the map is a share of the planet, so the same copy is 16.7 times wider on a 1,000 km planet: the
        /// cloud base would ignore every mountain range. Rule: one copy finer for each doubling of Size over how much
        /// deeper the planet's own weather is (Own), to the nearest whole copy, from none to two. (0, 0, 1 and 2: the
        /// narrower read is 0.5, 2.9, 6.1 and 12.3 km to a cell. The owner's Weather depth is left out of it: the lie of
        /// the cloud would jump from one copy to the next while its slider was moved.)
        /// </summary>
        public int MapFiner => (int)MathHelper.Clamp(Math.Round(Math.Log(Size / Math.Max(Own, 0.01f), 2.0)), 0.0, 2.0);

        /// <summary>
        /// How many times as long the lengths are that light in the cloud is looked for over: the first look from a place
        /// in the cloud towards the sun (100 m on the stock planet), how far apart the looks are that the light volume is
        /// filled by (250 m), and the least depth in which a tower's edge goes from nothing to solid (20 m). Rule: times
        /// AirDepth. The cloud is that many times thinner for each metre (PerMetre), so a look goes through as much cloud,
        /// by what it hides, on every planet, and the light falls into a cloud the same share of the way.
        /// (The first look: 21, 100, 241 and 361 m.)
        /// </summary>
        public float LightLooks => AirDepth;

        /// <summary>
        /// The same for the heights by the cloud base that rain goes by: the least depth of cloud that counts as raining
        /// inside (200 m on the stock planet), how far rain falls in the driest air before it has dried up to a third
        /// (400 m), and how far over a place the cloud is asked whether it is there to rain (60 and 250 m). Rule: times
        /// AirDepthLess: less where the weather is shallower, so that rain can still be told to come from its cloud and to
        /// dry up on the way down, and never more, for a drop dries up in the same fall wherever it is.
        /// (0.21, 1, 1 and 1 times.)
        /// </summary>
        public float RainHeights => AirDepthLess;

        /// <summary>Whether which sizes of noise the cloud's walk can find goes by the steps it really takes, and not by the steps as they are set (see Found in the shader): on every planet but the stock one, where what is drawn is kept as it was.</summary>
        public bool StepAsTaken => Own != 1f || Size != 1f;

        /// <summary>
        /// Whether the planet is large: over 100 km from the middle to the average radius. Two things are done another way there.
        /// Where a line of sight meets the cloud base, and how high a place is, are worked out from the camera's own height and
        /// not from how far both are from the planet's middle, which the numbers of a shader are too short for (MeetsBy in the
        /// shader). And the cells of the light volume are laid out to reach as far as such a planet is seen (Sky.VolumeRun).
        /// The stock planet, and all up to this size, keep both as they were. It goes by the planet alone and by no setting.
        /// </summary>
        public bool Large => Size > 5f / 3f;

        // The rain's walk is 96 steps, each 12 m and RainGrows longer for each metre it begins from the camera. At six
        // hundredths that reaches 53.5 km, which is what the stock planet has always had.
        private const float RainGrowsStock = 0.06f;
        private const int RainSteps = 96;

        private static double RainReach(double grows)
        {
            return 12.0 * (Math.Pow(1.0 + grows, RainSteps) - 1.0) / grows;
        }

        // Rule: on a planet larger than the stock one the same 96 steps reach Sight times as far, by growing a little
        // faster; on the stock planet and smaller ones they are left as they are. (0.06, 0.06, 0.0695 and 0.0786: reaching
        // 53.5, 53.5, 109 and 218 km. The price on a large planet is that the steps get longer sooner: a sheet of rain
        // 30 m through is stepped through properly out to 300 m on the stock planet and 229 m on a 1,000 km one.)
        private static float RainGrowsFor(float sight)
        {
            if (!(sight > 1f))
                return RainGrowsStock;

            double wanted = RainReach(RainGrowsStock) * sight, slow = RainGrowsStock, fast = 1.0;
            for (int n = 0; n < 48; n++)
            {
                double tried = 0.5 * (slow + fast);
                if (RainReach(tried) < wanted)
                    slow = tried;
                else
                    fast = tried;
            }

            return (float)fast;
        }

        public float Of(PlanetRule rule)
        {
            switch (rule)
            {
                case PlanetRule.AirDepth: return AirDepth;
                case PlanetRule.AirDepthLess: return AirDepthLess;
                case PlanetRule.PerMetre: return PerMetre;
                case PlanetRule.Horizon: return Horizon;
                case PlanetRule.Relief: return Relief;
                case PlanetRule.Fall: return Fall;
                default: return 1f;
            }
        }

        /// <summary>Whether a rule changes its setting on some planet. The menu writes what such a setting comes to beside its slider.</summary>
        public static bool Scales(PlanetRule rule)
        {
            return rule == PlanetRule.AirDepth || rule == PlanetRule.AirDepthLess || rule == PlanetRule.PerMetre;
        }

        // (The factors made from AirDepth, and the rain's from Sight, are the same if those are.)
        public bool SameAs(PlanetFactors other)
        {
            return AirDepth.Equals(other.AirDepth) && Own.Equals(other.Own) && Horizon.Equals(other.Horizon) && Relief.Equals(other.Relief) && Fall.Equals(other.Fall)
                && Size.Equals(other.Size) && Sight.Equals(other.Sight);
        }
    }

    /// <summary>
    /// The value actually used for every setting, worked out in one place: the setting as it stands in WeatherState,
    /// held to the range the settings table gives it, and for a size or rate of the weather multiplied by the
    /// planet's factor. Code that used to hold a setting to its range wherever it read it reads it from here.
    ///
    /// A record is never changed once it has been handed out. Fresh works the values out again and hands out a new
    /// record only if one of them has changed, so whoever holds a record has one set of values that belong together
    /// for as long as it keeps hold of it. The game's update asks for a fresh one each time, and so does each thread
    /// at the start of a piece of work (a frame's drawing, a step of the weather model, a picture drawn outside the
    /// game); what is called from there reads Now, or is handed the record.
    ///
    /// The fields have the names of the WeatherState fields they are worked out from, and are filled by name from
    /// the settings table: a setting added to the table needs its field added here (the table's own check says so if
    /// it is forgotten). The strength of the weather is left out: it is not a setting while the model drives it.
    /// </summary>
    internal sealed class Resolved
    {
        /// <summary>The planet's factors these values were worked out with.</summary>
        public PlanetFactors Planet;

        /// <summary>The planet's own sky against the stock planet's, as much of it as is asked for (PlanetAir.cs): what the drawing of our air is handed. AirDepth below already has its share in it.</summary>
        public AirTint Air;

        // (The fields below are set by name through small compiled functions (Bind), which the compiler cannot see: it would
        // warn of every one that it is never given a value.)
#pragma warning disable 0649
        // The numbers.
        public float WindAngle, WindSpeed, FallSpeed, BuildSeconds, FadeSeconds, Scatter, Probe, RainDropSize, RainDropNear, RainDropMiddle, RainDropFar, RainDropBlend, RainDropAmount, RainBend, RainWindPush, RainPeakWind,
            RainFriction, RainWander, RainVary, RainSpread, RainSmallGrip, RainJag, RainMist, RainFilm, RainFrost, RainFrostSeconds, RainFrostHold, VisorFocus,
            VisorShake, VisorFringe, VisorGrime, VisorGlare, VisorBreathSpread, VisorFrost, VisorFrostGrain, VisorFrostBuild, VisorFrostFade, WetShineFar, PuddleSize, PuddleCover, WetSheen, SkyMirrorDull, Puddles, PuddleEdge, PuddleMargin, WindRipples, PuddleRipples, WetKeeps, EdgeDrips, Splashes, SplashSize, SplashBright, SplashOpacity, SplashFacing, SplashHaze, SplashHazeHeight, SplashHazeBright, SplashHazeRain, SplashHazeGusts, SplashOpacityVary, SplashSizeVary, SplashGusts, SkyLight,
            SkyMirror, SkyMirrorSharp, SkyLightIndoors, SkyLightKeeps, LatticeStrength, LatticeFloor, LatticeWork, LatticeLand, OvercastFlat, SunOnWorld, SkyShade, RainStreakGrow, RainStreakFar, RainStreakClose, RainStreakCrowd, RainStreakSlide, VisorBreath, VisorFrame, RainVisorBob, RainVisorScale,
            RainVisorBend, RainVisorAmount, RainGlint, RainLee, Lightning, LightningColour, LightningGround, LightningReach, LightningLength, LightningAcross,
            LightningBolts, LightningLight, LightningFar, WindHighGround, ThunderCrack, ThunderPeals, ThunderWidth, ThunderVolume, AirStepsFar, RainVolume, LocalRainVolume, InteriorRainVolume, InteriorRainGusts, IndoorRainNear, RainSoundDirection, WindVolume, SnowVolume, SnowSparkle, SunGlare,
            SunBrightness, SunSpread, SunRays, SilverLining, SilverSpread, SnowDriftFlakes, SnowDriftFall, SnowDriftLife, SnowDriftGrowth, SnowDriftFollow, SnowFlakeBright, HorizonPlumeKm, PlumeSize, PlumeTail, PlumeHeightOffset, LocalShadowRange, CloudInterior,
            Gustiness, SmallGusts, GrassBend, SkySpeed, WeatherDepth, WxCellSize, WxCellLife, WxCloudSolid, WxHighSolid, WxCloudBright, WxUnderlight, SkySteps, CloudGroundShadow, MoonShadowStrength, MoonShadowSharpness, LightningShadows, CloudRays,
            AirBright, AirMist, AirDepth, AirHorizon, AirMistHeight, AirMistSharp, AirMistContrast, AirMistPatchy, OutlineSoftness, OutlineSharpness,
            PixelShare, AirGridWide, AirGridSheets, LightVolSide, LightVolLevels, LightVolFrames, CloudOvercast, CloudHaze, CloudSunset,
            SunsetWorld, CloudScale, CloudFrames, CloudAmbientColour, DuskLength, DuskBright, DuskColour, DuskPurple, CloudSkyLight, CloudSkyColour, CloudGroundLight, GreyUnderCloud, BrightUnderCloud, PlanetShine, StarBright, StarBlue, MoonBright,
            StepNear, StepFar, StepFarAt, PrecipDensity, PrecipSharp, PrecipRipple, RainStreakBend, RainStreakLength,
            RainStreakSpeed, RainStreakWidth, RainStreakShow, RainStreaks, RainStreakLamp, RainStreakLight, SnowFlakes, SnowDrift, SnowDriftHeight,
            Snow3DDepth, Snow3DOwn, Snow3DPrints, Snow3DDrifts, Snow3DRelief, Snow3DLight, Snow3DFar,
            SnowBright, SnowLightOurs, SnowLightPlanet, SnowLightSparkle, SnowDriftBright, SnowDriftWhite, SnowDriftLikely, SnowDriftFar, SnowDriftWind, FarRedden, SnowFlakeSize, SnowFlakeGrow,
            SnowFlakeFar, PlanetSky, SnowFlakeSpeed, SnowFlakeShow, SnowFlakeLamp, SnowSharp, SnowDetail, SnowRipple, SnowFallSpeed, SnowDensity, IceOpacity, IceDistortion,
            IceCrystal, IcePatches, VisorSnow, VisorSnowDeep, VisorSnowSize, VisorSnowSharp, VisorSnowMelt, VisorIce, VisorIceSeconds, RainSoften, PrecipDetail,
            PrecipSlant;

        // The controls of the new weather (WeatherState.Model.cs).
        public float ModelMoisture, ModelRising, ModelLid, ModelInstability, ModelWind, ModelSpin, ModelLowsLikely, ModelLowsSize, ModelLowsStrength, ModelHigh, ModelRain, ModelHeat,
            ModelDust, ModelArms, ModelBreaks;

        // What lies on surfaces and on the ground.
        public float RainWashes, GroundDust;

        // The new drawing of the cloud (CloudDraw.cs).
        public float DrawDetail, DrawSlide, DrawFixed;

        // The sky's fill on cloud (CloudSkyFill.hlsl).
        public float SkyFillCloud;

        // Light in cloud, off ground and walls, in the shade and in haze (the LIGHTING page's finer rows; each 1 as built in).
        public float CloudScatter, CloudScatterDepth, CloudGlow, CloudNight, BounceLight, BounceColour, ShadeColour, CornerShade, HazeGlow;
        public float FlatFarCloud;
        public int InteriorRainSound;
        public bool SkyFillLooks;
        public bool CloudDrawNew;
        public int DrawShow, ShowBorders;

        // Dust in the air (WeatherState.Dust.cs).
        public float DustInAir, DustHazeHigh, DustSheets, DustSheetDeep, DustSheetFar, DustBright;

        // The test controls and amounts of what falls and lands near the camera (WeatherState.Falls.cs).
        public float RainFill, DropsFarLong, DripsInGusts, DropsHand, DropsAmount, FlakesHand, FlakesAmount, GlassHand, GlassAmount, GlassBursts, VisorHand;
        public bool DropsAuto, FlakesAuto, GlassAuto, VisorAuto, ShelterView, GlassShadow;

        // The switches.
        public bool FallSpeedAuto, WindDirectionAuto, WindSpeedAuto, RainDropAmountAuto, RainDetailedSurfaces, RainVisor, VisorBreathAuto, RoofShelter, SkyModel, KeepWithWorld, LightRecord, CloudLetsDown,
            HideStock, TypeAuto, IntensityAuto, BuildAuto, FadeAuto, SkyBeforeGlass, RunWhilePaused, ThunderMade, ThunderHeadphones, SkyDrive, OwnAir,
            Snow3D, TintGameSun, CloudSunShadow, MoonShadows, WxEdges, WxShowLooks, LightVolume, GroundShadowFromVolume, TrustKeptStill, SteadyJoin, SmoothThinOutlines, SmoothOutlines,
            AirGrid, PrecipSlantAuto, StarFade, RainGlassOnly, VanillaIndoors, ShelterEnabled, TerrainEnabled, DebugView, Lattice;

        // The rows of the PERFORMANCE page, as set. (What draws reads them through PerfPage.At, which also knows which controls are there and which one a test holds down.)
        public int PerfRain, PerfRainFine, PerfRainDeep, PerfAir, PerfAirAcross, PerfAirDeep, PerfSkyLight, PerfCloudRefresh, PerfCloudCoarse, PerfBounce, PerfLightPixels, PerfWetPixels, PerfWetFar, PerfGrids, PerfDropMaps, PerfDropFar, PerfDropSets, PerfDropFade, PerfQuality, GameTextureMemory;

        // The choices: which of a list, counted from 0. (Type is what is falling: WeatherState.TypeSnow and the rest.)
        public int SkyShow, IceKind, Type;
#pragma warning restore 0649

        // Every value above again as a number, in the table's order: for telling whether anything has changed.
        private float[] _values;

        private static readonly object Gate = new object();
        private static volatile Resolved _now;
        private static Resolved _spare;             // worked out into, and kept for the next time if nothing had changed
        private static SettingDef[] _bound;         // the settings that have a field here
        private static SettingDef _wished;          // the one of them the planet's factors are worked out with: the owner's Weather depth
        private static List<string> _unbound;       // and what could not be matched, for the table's check

        /// <summary>The values as last worked out. (Worked out on the spot if they never have been.)</summary>
        public static Resolved Now => _now ?? Fresh();

        /// <summary>Works the values out again from the settings as they stand, and gives the record that holds them: the one already handed out, if nothing has changed.</summary>
        public static Resolved Fresh()
        {
            lock (Gate)
            {
                if (_bound == null)
                    Bind();

                Resolved now = _now, into = _spare ?? (_spare = new Resolved { _values = new float[_bound.Length] });
                PlanetFactors factors = PlanetFactors.For(Planets.Now, _wished == null ? 1f : Works(_wished, MathHelper.Clamp(_wished.GetNumber(), _wished.Min, _wished.Max)));
                PlanetAir air = Planets.Now.Sky?.Air ?? PlanetAir.Stock;
                bool changed = now == null || !now.Planet.SameAs(factors) || !ReferenceEquals(now.Air.Of, air);
                into.Planet = factors;
                for (int n = 0; n < _bound.Length; n++)
                {
                    SettingDef def = _bound[n];
                    float value;
                    if (def.Kind == SettingKind.Number)
                    {
                        value = Works(def, MathHelper.Clamp(def.GetNumber(), def.Min, def.Max));
                        // The one place a setting is multiplied by its planet's factor. (The range is the stock planet's, and
                        // is multiplied with the value: so on the stock planet exactly today's values can be reached, and on
                        // another planet the range moves with the factor.)
                        if (def.Rule != PlanetRule.None)
                            value *= factors.Of(def.Rule);
                        def.ResolveNumber(into, value);
                    }
                    else if (def.Kind == SettingKind.Switch)
                    {
                        bool on = def.GetSwitch();
                        value = on ? 1f : 0f;
                        def.ResolveSwitch(into, on);
                    }
                    else
                    {
                        int which = MathHelper.Clamp(def.GetWhole(), (int)def.Min, (int)def.Max);
                        value = which;
                        def.ResolveWhole(into, which);
                    }

                    into._values[n] = value;
                    changed |= now == null || !now._values[n].Equals(value);
                }

                if (!changed)
                    return now;

                into.Air = AirTint.For(air, into.PlanetSky);
                into.AirDepth *= into.Air.Depth;
                into.PrecipDensity = Rains(into.PrecipDensity);
                _spare = null;
                _now = into;
                return into;
            }
        }

        // (The sliders of the weather as a whole come to less at their ends than they say: SettingCurve.)
        private static float Works(SettingDef def, float value) => def.Curve == null ? value : def.Curve.Used(value);

        /// <summary>
        /// How far the driest air raises the base of a cloud here, metres. (The weather model gives how dry the air is as a
        /// share; WeatherMap.DryLift is what the whole of it comes to on the stock planet. Left at that, on a 10 km planet
        /// dry air would lift the base clean out through the top of the weather.)
        /// </summary>
        public float DryLift => WeatherMap.DryLift * Planet.AirDepth;

        /// <summary>How high over the planet's low ground the tallest storm there can be stands, by the settings as they are set: metres on the stock planet. (For the planet's factors, which are worked out before any setting is multiplied by them.)</summary>
        internal static double TallestAsSet()
        {
            lock (Gate)
            {
                if (_bound == null)
                    Bind();
                return WeatherDepthAsSet;
            }
        }

        /// <summary>
        /// How deep the weather is on the stock planet, metres from its low ground to the tallest storm's top: the weather model's
        /// own depth (WeatherMap.NewDepth). On any planet it is this times Planet.AirDepth (WeatherDepthHere). It used to be worked
        /// out from the old weather's two sliders, the lowest cloud base and the depth of cloud (the owner had 50 and 5,698 m).
        /// </summary>
        internal const float WeatherDepthAsSet = WeatherMap.NewDepth;

        /// <summary>How deep the weather is on this planet, metres from the low ground to the tallest storm's top.</summary>
        public float WeatherDepthHere => WeatherDepthAsSet * Planet.AirDepth;

        /// <summary>
        /// The height the wind on the ground is reckoned against, metres (Sky.SurfaceShare): the share of the cloud's wind that blows
        /// at ten metres is (10 / this) to a small power. It was the old slider Lowest cloud base, as set; the owner's file has 50,
        /// so the wind he feels, and that dries and blows what lies on the ground, is what it was.
        /// </summary>
        internal const float WindFoot = 50f;

        /// <summary>
        /// What the owner's Amount of rain (PrecipDensity) counts for: up to 1 itself, past 1 its 0.4th power, so 10 is 2.5. The old weather's
        /// rain was faint in the air, and the slider goes to 10 for that. In this weather it rains as hard as the kind of rain it is, and ten
        /// times that made a cloudburst out of every drizzle, on the visor and on the ground, and under a steady rain nothing could be seen a
        /// hundred metres off. So one sees some four kilometres through steady rain and one through the middle of a thunderstorm's, and
        /// from outside both are as solid as they were.
        /// </summary>
        public static float Rains(float amount) => amount > 1f ? (float)Math.Pow(amount, 0.4) : amount;

        /// <summary>What the menu writes beside the slider of a setting that follows the planet: the factor, and the value used here in the units the row shows.</summary>
        public string Here(SettingDef def)
        {
            if (def.Place < 0 || def.Place >= _values.Length)
                return string.Empty;

            // (The depth of the air has the planet's own sky in it as well: see Fresh.)
            float own = def.Field == nameof(WeatherState.AirDepth) ? Air.Depth : 1f, value = _values[def.Place] * own * def.ShownTimes;
            return "x" + (Planet.Of(def.Rule) * own).ToString("0.##", CultureInfo.InvariantCulture) + " = " + value.ToString(value < 10f ? "0.##" : value < 100f ? "0.#" : "#,0", CultureInfo.InvariantCulture)
                + (def.Unit == null ? string.Empty : " " + def.Unit);
        }

        /// <summary>
        /// On unload: nothing is kept. (The next copy of the plugin builds its own; this one's records are let go of. What the
        /// settings were matched to, _bound and _wished, is part of this copy's table and stays with it: a thread that is
        /// still drawing would otherwise be given values worked out without the owner's Weather depth.)
        /// </summary>
        public static void Reset()
        {
            lock (Gate)
            {
                _now = null;
                _spare = null;
            }
        }

        /// <summary>For the table's check (Settings.TableFaults): settings that should have a field here and have none, or one of the wrong kind.</summary>
        internal static List<string> Unbound()
        {
            lock (Gate)
            {
                if (_bound == null)
                    Bind();
                return new List<string>(_unbound);
            }
        }

        // Matches each setting of the table to the field here that has the name of its WeatherState field, once, and
        // builds for each a small compiled function that sets that field. (Set through reflection instead, every value
        // would be boxed each time: a few hundred small objects an update.)
        private static void Bind()
        {
            var bound = new List<SettingDef>();
            var unbound = new List<string>();
            foreach (SettingDef def in Settings.Defs)
            {
                // (Not what the menu keeps for itself, nor an old name that sets other settings; not text; and not the strength of
                // the weather, which the model changes all the time and is read from WeatherState by whoever wants it.)
                if (def.Field == null || def.Kind == SettingKind.Words || def.WriteNumber != null)
                    continue;

                FieldInfo field = typeof(Resolved).GetField(def.Field, BindingFlags.Public | BindingFlags.Instance);
                Type wanted = def.Kind == SettingKind.Number ? typeof(float) : def.Kind == SettingKind.Switch ? typeof(bool) : typeof(int);
                if (field == null || field.FieldType != wanted)
                {
                    unbound.Add(def.Key + ": Resolved has no " + wanted.Name + " field named " + def.Field);
                    continue;
                }

                try
                {
                    ParameterExpression record = Expression.Parameter(typeof(Resolved), "record"), value = Expression.Parameter(wanted, "value");
                    BinaryExpression assign = Expression.Assign(Expression.Field(record, field), value);
                    if (def.Kind == SettingKind.Number)
                        def.ResolveNumber = Expression.Lambda<Action<Resolved, float>>(assign, record, value).Compile();
                    else if (def.Kind == SettingKind.Switch)
                        def.ResolveSwitch = Expression.Lambda<Action<Resolved, bool>>(assign, record, value).Compile();
                    else
                        def.ResolveWhole = Expression.Lambda<Action<Resolved, int>>(assign, record, value).Compile();
                    def.Place = bound.Count;
                    if (def.Field == nameof(WeatherState.WeatherDepth))
                        _wished = def;
                    bound.Add(def);
                }
                catch (Exception ex)
                {
                    unbound.Add(def.Key + ": " + ex.Message);
                }
            }

            _unbound = unbound;
            _bound = bound.ToArray();
        }
    }
}
