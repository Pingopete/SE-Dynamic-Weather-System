using System;
using VRageMath;
using VRageRender.Messages;

namespace WeatherSurfaces
{
    /// <summary>
    /// What a planet's author wrote of its sky (the AtmosphereSettings of its definition, as the game's planet holds them)
    /// and what that comes to in the game's own sky shader. Made once and never changed after, so it can be read on any
    /// thread. It stands in the planet's record: Planets.Now.Sky.Air.
    ///
    /// The numbers do not mean what their names suggest. The two scattering numbers DIVIDE: the shader's air scatters a fixed
    /// Earth-like amount divided by the author's number. So a HIGH number in one colour makes that colour vanish from the
    /// sky and a LOW one makes it appear: the alien planet is green because its middle number is 18 and not 84. And the
    /// heights are not metres, but shares of a planet that the shader always takes to be 6,360 km in radius.
    /// (docs-research/refactor/facts-planet-air.md says where each was read, and what every planet's come to.)
    /// </summary>
    internal sealed class PlanetAir
    {
        // ---- as the author wrote it, with what was left out filled in as the game's renderer does it, and nothing wild let through ----

        /// <summary>How LITTLE the clean air scatters, colour by colour (RayleighScattering).</summary>
        public readonly Vector3 Clean;

        /// <summary>How LITTLE the haze scatters and stops, colour by colour (MieColorScattering, or MieScattering for all three).</summary>
        public readonly Vector3 Haze;

        /// <summary>The colour the game gives the world's sun in this planet's air (SunColor, as light). It is no part of the game's sky.</summary>
        public readonly Vector3 SunColour;

        /// <summary>The height over which the clean air thins, with the camera near the planet and far from it, and where the one becomes the other (RayleighHeight, RayleighHeightSpace, RayleighTransitionModifier).</summary>
        public readonly float HeightNear, HeightFar, Transition;

        /// <summary>The height over which the haze thins (MieHeight), and how tightly it sends light on forwards (MieG: at 0.9998 nothing but a disc of glare about the sun, at 0.65 a glow over half the sky).</summary>
        public readonly float HazeHeight, HazeForward;

        /// <summary>How bright the finished sky is (Intensity; the Earth-like planet has 6).</summary>
        public readonly float Intensity;

        /// <summary>Where the air is thickest and where it ends, as multiples of the planet's radius and of the shell's (SeaLevelModifier, AtmosphereTopModifier), and the shell of air's radius as a multiple of the planet's.</summary>
        public readonly float SeaLevel, Top, Shell;

        // ---- what it comes to, for someone standing at the planet's average radius ----

        /// <summary>How much the clean air overhead takes out of each colour of light coming straight down, and how much the haze does (the light left is exp of minus it: 0.22 takes a fifth).</summary>
        public readonly Vector3 CleanUp, HazeUp;

        /// <summary>The same two as the game's shader adds them up, in four long steps. It makes more of air that thins quickly than there is, and this is what the game's sky is seen by.</summary>
        public readonly Vector3 CleanSeen, HazeSeen;

        /// <summary>The height over which the clean air thins to about a third, as a share of the planet's radius: for someone on the ground, and for someone two and a half radii from the middle.</summary>
        public readonly float Tall, TallFar;

        // ---- the same in a few plain figures, for whatever else would go by the planet's sky ----

        /// <summary>How much clean air there is overhead, against the stock Earth-like planet (1): the alien planet 1.55, Mars 0.91, Europa 0.03, Titan 0.02, Triton 0.0004. (The air density the game has for breathing and flying tells none of the thin ones apart: their definitions leave it at that of the Earth-like planet.)</summary>
        public float Thickness => (float)(Grey(CleanUp) / Grey(Stock.CleanUp));

        /// <summary>The colour of its sky by day, as light, the brightest of the three 1 (the stock Earth-like planet's is 0.11, 0.31, 1).</summary>
        public Vector3 SkyColour => CleanUp / Math.Max(Math.Max(CleanUp.X, CleanUp.Y), Math.Max(CleanUp.Z, 1e-30f));

        /// <summary>How bright its sky is by day in the game's own drawing, against the stock Earth-like planet's (1): Mars 3.4, Pertam 38, Europa 0.05.</summary>
        public float SkyBright => (float)(Grey(CleanSeen) / Grey(Stock.CleanSeen) * Intensity / Stock.Intensity);

        /// <summary>How far the colour of its sky is that of dust in the air and not of the air itself: 0 for blue, grey and green skies, 1 for Mars and Titan, whose skies have far more red in them than blue, and between for what lies between.</summary>
        public float Dusty
        {
            get
            {
                float warm = (float)MathHelper.Clamp(Math.Log(CleanBase.X / Clean.X * Clean.Z / CleanBase.Z) / Math.Log(5.0), 0.0, 1.0);
                return warm * warm * (3f - 2f * warm);
            }
        }

        /// <summary>Metres over which its air thins to about a third at the ground, as the author meant it, on a planet of this average radius.</summary>
        public float AirHeight(float radius) { return Tall * radius; }

        // ---- the game's own numbers ----

        // What the shader divides by the author's numbers: clean air and haze, per metre at their thickest. (5.8, 13.5 and
        // 33.1 millionths is the Earth's own air; our air is made of the same.)
        private static readonly Vector3 CleanBase = new Vector3(5.8e-6f, 1.35e-5f, 3.31e-5f);
        private const double HazeBase = 2e-5, ShaderRadius = 6360000.0;

        /// <summary>
        /// The stock Earth-like planet's sky, which all of ours was set by eye on. It is kept here and not read from the
        /// game: what ours is measured against must not move if a mod, or a later version of the game, changes that planet.
        /// </summary>
        public static readonly PlanetAir Stock = new PlanetAir(new MyAtmosphereSettings
        {
            RayleighScattering = new Vector3(100f, 84f, 63f), MieScattering = 50f, MieColorScattering = new Vector3(44f, 62f, 150f), RayleighHeight = 36f, RayleighHeightSpace = 15f,
            RayleighTransitionModifier = 0.4f, MieHeight = 200f, MieG = 0.999832332f, Intensity = 6f, FogIntensity = 1f, SeaLevelModifier = 1f, AtmosphereTopModifier = 1.1f, Scale = 1f,
        }, 1.75f);

        // (The settings as they were read, to tell whether a mod has changed them since.)
        private readonly MyAtmosphereSettings _read;
        private readonly float _readShell;

        /// <summary>From a planet's settings, and the radius of its shell of air as a multiple of its average radius.</summary>
        public PlanetAir(MyAtmosphereSettings s, float shell)
        {
            _read = s;
            _readShell = shell;

            // (A number that is nothing, below nothing or no number at all is taken for the stock planet's, unless the game
            // itself reads nothing as something else; one that is past all sense is brought back to the edge of it. On the
            // game's planets and the Workshop's that were looked at, the scattering goes from 1 to 500, the height of the
            // clean air from 1.5 to 36, the haze's from 12 to 300 and the intensity from 1 to 200.)
            Clean = new Vector3(Good(s.RayleighScattering.X, 100f, 0.1f, 1e6f), Good(s.RayleighScattering.Y, 84f, 0.1f, 1e6f), Good(s.RayleighScattering.Z, 63f, 0.1f, 1e6f));
            Vector3 haze = s.MieColorScattering.X == 0f ? new Vector3(s.MieScattering) : s.MieColorScattering;
            Haze = new Vector3(Good(haze.X, 44f, 0.1f, 1e6f), Good(haze.Y, 62f, 0.1f, 1e6f), Good(haze.Z, 150f, 0.1f, 1e6f));
            HeightNear = Good(s.RayleighHeight, 36f, 0.1f, 1e4f);
            HeightFar = Good(s.RayleighHeightSpace, HeightNear, 0.1f, 1e4f);
            Transition = Good(s.RayleighTransitionModifier, 1f, 0.01f, 100f);
            HazeHeight = Good(s.MieHeight, 200f, 0.1f, 1e4f);
            HazeForward = s.MieG >= 0f && s.MieG < 1f ? s.MieG : 0.9998f;
            Intensity = Good(s.Intensity, 1f, 0.001f, 1e4f);
            SeaLevel = Good(s.SeaLevelModifier, 1f, 0.5f, 2f);
            Top = Good(s.AtmosphereTopModifier, 1f, 0.1f, 10f);
            // (Worked out from the planet in the world, so it is a hair off the round figure it was made with.)
            Shell = shell > 1.01f && shell < 1000f ? (float)Math.Round(shell, 3) : 1.75f;
            Vector3 sun = s.SunColorLinear.HasValue ? s.SunColorLinear.Value : Vector3.One;
            SunColour = new Vector3(sun.X == 0f ? 0f : Good(sun.X, 1f, 0f, 20f), sun.Y == 0f ? 0f : Good(sun.Y, 1f, 0f, 20f), sun.Z == 0f ? 0f : Good(sun.Z, 1f, 0f, 20f));

            CleanUp = Up(1.0, false, out HazeUp, out Tall);
            CleanSeen = Up(1.0, true, out HazeSeen, out _);
            Up(2.5, true, out _, out TallFar);
        }

        private static float Good(float value, float otherwise, float least, float most)
        {
            return value > 0f && !float.IsInfinity(value) ? MathHelper.Clamp(value, least, most) : otherwise;
        }

        // How much air stands over a place so many radii from the planet's middle, colour by colour. The game's shader adds
        // it up in four long steps (asSeen), which makes a good deal more of air that thins quickly than there is; the true
        // sum is the other.
        private Vector3 Up(double away, bool asSeen, out Vector3 haze, out float tall)
        {
            // (The shader takes every planet for 6,360 km in radius with a shell half as far out again, and stretches the
            // heights to the shell the planet has. Which of the two heights of the clean air holds goes by how far out the
            // camera is; on most planets it is already part of the way to the far one on the ground.)
            double deeper = (Shell - 1.0) / 0.5, near = Shell * (double)Top * Transition, far = MathHelper.Clamp((away - near) / near, 0.0, 1.0);
            double high = 8000.0 * (HeightNear * (1.0 - far) + HeightFar * far) * deeper / ShaderRadius, hazeHigh = 1200.0 * HazeHeight * deeper / ShaderRadius;
            double length = Math.Max(Shell * (double)Top - away, 0.01), low = 1.01 * SeaLevel - away;
            double clean = Through(low, high, length, asSeen) * ShaderRadius, dust = Through(low, hazeHigh, length, asSeen) * ShaderRadius * HazeBase;
            tall = (float)high;
            haze = new Vector3((float)(dust / Haze.X), (float)(dust / Haze.Y), (float)(dust / Haze.Z));
            return new Vector3((float)(clean * CleanBase.X / Clean.X), (float)(clean * CleanBase.Y / Clean.Y), (float)(clean * CleanBase.Z / Clean.Z));
        }

        // The sum of exp(-height / high) straight up for `length`, from a place `low` under the level the air is thickest at
        // (over it, if that is less than nothing; under it the air gets no thicker).
        private static double Through(double low, double high, double length, bool asSeen)
        {
            if (asSeen)
            {
                double step = length * 0.999 / 4.0, sum = 0.0;
                for (int n = 0; n <= 4; n++)
                    sum += (n == 0 || n == 4 ? 0.5 : 1.0) * step * Math.Exp(-Math.Max(step * n - low, 0.0) / high);
                return sum;
            }

            double under = MathHelper.Clamp(low, 0.0, length);
            return under + high * Math.Exp(-Math.Max(-low, 0.0) / high) * (1.0 - Math.Exp(-(length - under) / high));
        }

        /// <summary>
        /// The colour of the world's white sun in this planet's air, where the air is so dense (the game's own density
        /// there). The game's screen code lets the planet's SunColor into the sun's by just that much.
        /// </summary>
        public Vector3 SunAt(float density)
        {
            Vector3 sun = Vector3.One + (SunColour - Vector3.One) * density;
            return new Vector3(MathHelper.Clamp(sun.X, 0.05f, 20f), MathHelper.Clamp(sun.Y, 0.05f, 20f), MathHelper.Clamp(sun.Z, 0.05f, 20f));
        }

        /// <summary>The same numbers as another sky in all that is drawn by them.</summary>
        public bool SameSky(PlanetAir other)
        {
            return Clean == other.Clean && Haze == other.Haze && SunColour == other.SunColour && HeightNear == other.HeightNear && HeightFar == other.HeightFar && Transition == other.Transition
                && HazeHeight == other.HazeHeight && HazeForward == other.HazeForward && Intensity == other.Intensity && SeaLevel == other.SeaLevel && Top == other.Top && Shell == other.Shell;
        }

        /// <summary>Whether this was made from these very settings (a mod may change a planet's while the game runs).</summary>
        public bool MadeFrom(MyAtmosphereSettings s, float shell)
        {
            return Same(s.RayleighScattering, _read.RayleighScattering) && Same(s.MieColorScattering, _read.MieColorScattering) && Same(s.SunColorLinear ?? Vector3.One, _read.SunColorLinear ?? Vector3.One)
                && s.MieScattering.Equals(_read.MieScattering) && s.RayleighHeight.Equals(_read.RayleighHeight) && s.RayleighHeightSpace.Equals(_read.RayleighHeightSpace)
                && s.RayleighTransitionModifier.Equals(_read.RayleighTransitionModifier) && s.MieHeight.Equals(_read.MieHeight) && s.MieG.Equals(_read.MieG) && s.Intensity.Equals(_read.Intensity)
                && s.SeaLevelModifier.Equals(_read.SeaLevelModifier) && s.AtmosphereTopModifier.Equals(_read.AtmosphereTopModifier) && shell.Equals(_readShell);
        }

        // (Equals and not ==: a number that is no number is the same as itself here, or it would count as a change for ever.)
        private static bool Same(Vector3 a, Vector3 b)
        {
            return a.X.Equals(b.X) && a.Y.Equals(b.Y) && a.Z.Equals(b.Z);
        }

        /// <summary>How bright a colour is, all in all: by the one weighing the shaders use as well.</summary>
        public static double Grey(Vector3 c)
        {
            return 0.3 * c.X + 0.5 * c.Y + 0.2 * c.Z;
        }

        /// <summary>In a few words, for the log and the menu's text.</summary>
        public string Says()
        {
            System.Globalization.CultureInfo c = System.Globalization.CultureInfo.InvariantCulture;
            Vector3 hue = SkyColour;
            return SameSky(Stock) ? "the Earth-like planet's own sky"
                : "sky red " + hue.X.ToString("0.00", c) + " green " + hue.Y.ToString("0.00", c) + " blue " + hue.Z.ToString("0.00", c) + ", " + SkyBright.ToString("0.00", c)
                    + " times the Earth-like planet's brightness and " + Thickness.ToString(Thickness < 0.01f ? "0.0000" : "0.00", c) + " times its air";
        }

        // ---- the planet made up outside the game ---------------------------------------------------------------

        /// <summary>For the checks (tools\air-check.ps1): the sky settings of the planet the pictures are of, twenty numbers in the order they are read below. Null: the stock Earth-like planet's.</summary>
        public static float[] Test;

        /// <summary>The made-up planet's sky: the stock one, or the one a check has set.</summary>
        public static PlanetAir MadeUp()
        {
            float[] t = Test;
            if (t == null || t.Length < 20)
                return Stock;

            return new PlanetAir(new MyAtmosphereSettings
            {
                RayleighScattering = new Vector3(t[0], t[1], t[2]), MieScattering = t[3], MieColorScattering = new Vector3(t[4], t[5], t[6]), RayleighHeight = t[7], RayleighHeightSpace = t[8],
                RayleighTransitionModifier = t[9], MieHeight = t[10], MieG = t[11], Intensity = t[12], FogIntensity = t[13], SeaLevelModifier = t[14], AtmosphereTopModifier = t[15], Scale = t[16],
                SunColorLinear = new Vector3(t[17], t[18], t[19]),
            }, 1.75f);
        }
    }

    /// <summary>
    /// What the drawing of our own air is handed of a planet's sky: each number is how many times today's, which was set by
    /// eye on the stock Earth-like planet, so on that planet every one of them is exactly 1 and the picture is what it was.
    ///
    /// How a planet's sky becomes ours:
    ///
    /// - What its clean air sends to the eye goes by what the game's own four steps make of it, so that its sky has the colour
    ///   and the brightness its author saw. What its air takes out of light goes by the true sum, clean air and haze
    ///   together, as the game's has it. Between them they give the pale horizon of a thick sky its colour: Mars's is tan and
    ///   the alien planet's stays green, because their haze swallows what their clean air does not send on.
    /// - Our Earth-like air is not the stock shader's times one number: it is paler, and its sunsets are golden where the stock
    ///   sky's stay blue. That difference belongs to that blue. Carried over to every planet as a ratio it made Europa's grey
    ///   sky greenish and Mars's sunset blood red. So it is given in full to a planet whose sky is the Earth-like planet's
    ///   blue, and less and less the further the planet's colour is from that; far from it, ours is the stock shader's own
    ///   number, made up by one factor for all three colours.
    /// - A sky brighter than the Earth-like planet's is brought part of the way back. The eye evens it out, so the sky looks no
    ///   different, but ground, ships and cloud are lit by the same sun as anywhere, and beside Pertam's sky as its author has
    ///   it (nearly forty times as bright) they would be black.
    /// </summary>
    internal struct AirTint
    {
        /// <summary>What clean air stops of the light that goes through it, what is taken out of sunlight on its way down, and how much it sends on of what it stops.</summary>
        public Vector3 Stops, Takes, Albedo;

        /// <summary>How bright the sky is made beside what its thickness makes of it.</summary>
        public float Gives;

        /// <summary>How far the sky is from the Earth-like planet's blue: 0 that very blue, 1 nothing like it. So much of the colour the air gives to what is seen through it is left out, and of the rim round the haze's glow (Evened and HazeWay in the shader).</summary>
        public float Evens;

        /// <summary>What the fine dust all through the air sends on (that brightness in it), and the mist near the ground; and how much there is of each, which is what they stop.</summary>
        public Vector3 Dust, Mist;
        public float DustStops, MistStops;

        /// <summary>The planet's own wide haze round the sun, per metre at the ground for air 8 km deep, and how tightly it is sent forward. Nothing where there is none.</summary>
        public Vector3 Glow;
        public float GlowForward;

        /// <summary>The colour far cloud fades into where our own air is off and the game's is seen.</summary>
        public Vector3 Far;

        /// <summary>How many times as deep the air is.</summary>
        public float Depth;

        /// <summary>The sky it was worked out from, and how much of it was asked for (the menu's "Planet's own sky": 1 all of it, 0 none).</summary>
        public PlanetAir Of;
        public float Amount;

        // The mapping's own figures, settled by looking at our sky beside the game's for every planet there was to look at
        // (tools\air-check.ps1 draws the pairs).
        private const double Likeness = 0.6;        // how far a colour can be from the Earth-like planet's before it stops being treated as that blue
        private const double BrightKept = 0.4;      // a sky so many times as bright as the Earth-like planet's is drawn that to this power: Pertam's forty come to four
        private const double BrightMost = 30.0;     // and never more than so many times, whatever is asked for
        private const double ByThinning = 0.5;      // how much of that is done by there being less air to look through, and not by its light being dimmer (all of it: Pertam's blue goes grey; none: Mars is blue from space)
        private const float SunsetColour = 0.65f;   // how strong the colour is that low sunlight takes on, where the sky is nothing like the Earth-like planet's
        private const float HazeColour = 0.5f;      // and that of the author's haze in our dust and mist
        private const float SkyInDust = 0.5f;       // and that of the sky in the dust
        private const float MistLess = 2f;          // the mist goes with the thickness of the air to this power: it is water, and the thin air of a frozen moon has next to none (at less, a pale dome stood about Europa's low sun)
        private const float SunTakesLeast = 0.002f; // what stands between a place and a sun that is under the horizon is the planet, and the planet is in our sum as air four thousand times as thick: with less than this night would not fall

        // Our own air over the Earth-like planet, straight up: what clean air 8 km deep takes (AirWalk in the shader), and
        // what is taken out of the sun's light (Sunlight). And the colour of far cloud's haze there (WalkTint).
        private static readonly Vector3 OurAir = new Vector3(0.0464f, 0.108f, 0.2648f), OurSunlight = new Vector3(0.045f, 0.11f, 0.26f), FarHaze = new Vector3(0.33f, 0.5f, 0.9f);

        public static AirTint For(PlanetAir air, float amount)
        {
            PlanetAir stock = PlanetAir.Stock;
            air = air ?? stock;
            if (!(amount > 0f) || air.SameSky(stock))
                return new AirTint
                {
                    Of = air, Amount = amount > 0f ? amount : 0f, Depth = 1f, DustStops = 1f, MistStops = 1f,
                    Stops = Vector3.One, Takes = Vector3.One, Albedo = Vector3.One, Gives = 1f, Dust = Vector3.One, Mist = Vector3.One, Far = FarHaze,
                };

            var tint = new AirTint { Of = air, Amount = amount };

            // How like the Earth-like planet's blue its colour is: 1 the same, 0 nothing like.
            double x = Math.Log(stock.Clean.X / air.Clean.X), y = Math.Log(stock.Clean.Y / air.Clean.Y), z = Math.Log(stock.Clean.Z / air.Clean.Z), mean = (x + y + z) / 3.0;
            double off = (x - mean) * (x - mean) + (y - mean) * (y - mean) + (z - mean) * (z - mean);
            float like = (float)Math.Exp(-off / (Likeness * Likeness));

            Vector3 all = air.CleanUp + air.HazeUp * 0.9f, stockAll = stock.CleanUp + stock.HazeUp * 0.9f;     // (nine tenths of the haze: the shader's own figure)
            Vector3 sends = Over(Ours(air.CleanSeen, stock.CleanSeen, OurAir, like), OurAir, 1e-6, 100.0, amount);
            tint.Stops = Over(Ours(all, stockAll, OurAir, like), OurAir, 1e-3, 8.0, amount);

            // How bright, and how much of it is brought back.
            float lit = Times(air.Intensity / (double)stock.Intensity, 1e-3, 1000.0, amount), thin = 1f;
            double bright = PlanetAir.Grey(sends * OurAir) / PlanetAir.Grey(OurAir) * lit;
            if (bright > 1.0)
            {
                double less = Math.Min(Math.Pow(bright, BrightKept), BrightMost) / bright;
                thin = (float)Math.Pow(less, ByThinning);
                tint.Stops *= thin;
                sends *= thin;
                lit *= (float)(less / thin);
            }

            tint.Gives = lit;
            tint.Albedo = sends / tint.Stops;
            tint.Far = FarHaze * Pale(sends, 0.5f);

            // The sun's light on its way down. Ours reddens a good deal more strongly than the stock sky's does, which makes a fine
            // golden evening of the Earth-like planet's blue and an electric blue one of Mars's red: so a colour that is not the
            // Earth-like planet's is given at part of its strength, and Mars's low sun is a pale blue, as it is in life. (The least
            // of it is the same in all colours, so a world with next to no air has no sunset glow.)
            Vector3 takes = Ours(all, stockAll, OurSunlight, like);
            takes = Pale(takes, 1f - (1f - SunsetColour) * (1f - like)) * (float)PlanetAir.Grey(takes);
            tint.Takes = Vector3.Max(Over(takes, OurSunlight, 1e-6, 8.0, amount), new Vector3(SunTakesLeast) / OurSunlight);

            // What is seen through the air, ground and far cloud, is given its colour on the Earth-like planet, where that is the
            // golden one of far things in life, and none elsewhere: Mars's air would turn its own ground blue grey.
            tint.Evens = (1f - like) * Math.Min(amount, 1f);

            // Dust and mist: as much as there is air, and no more than on the Earth-like planet, where the two were set; and no
            // more dust than the author gave his sky haze, or there is a pale dome about the sun in skies he left clear. Near the
            // sun they are what is seen, so they have the colour of the author's own haze; and the dust that of the sky as well,
            // for on a dusty planet the two are one.
            double thick = Math.Min(Math.Min(PlanetAir.Grey(all) / PlanetAir.Grey(stockAll), air.Thickness), 1.0);
            double dusty = Math.Min(PlanetAir.Grey(air.HazeUp) / PlanetAir.Grey(stock.HazeUp), thick);
            Vector3 hue = Pale(air.HazeUp, (1f - like) * HazeColour * Math.Min(amount, 1f));
            tint.DustStops = Times(dusty, 1e-6, 1.0, amount) * thin;
            tint.Dust = hue * Pale(tint.Albedo, SkyInDust) * (tint.DustStops * lit);
            tint.MistStops = Times(thick, 1e-6, 1.0, amount * MistLess);
            tint.Mist = hue * tint.MistStops;

            // How deep it is: between what it is from the ground and what it is from space, which the author may have set apart.
            tint.Depth = Times(Math.Sqrt(air.Tall / (double)stock.Tall * (air.TallFar / (double)stock.TallFar)), 0.15, 3.0, amount);

            // The author's own haze, if it is spread wide enough to be more than the glare in the sun's own disc, which is not ours to draw.
            float spread = (float)MathHelper.Clamp((0.9998 - air.HazeForward) / (0.9998 - 0.95), 0.0, 1.0);
            if (spread > 0.01f)
            {
                double ours = PlanetAir.Grey(OurAir) / PlanetAir.Grey(stock.CleanSeen) / 8000.0 * spread * Math.Min(amount, 1f) * lit * thin;
                tint.Glow = Vector3.Min(air.HazeSeen * (float)ours, new Vector3(1e-3f));
                tint.GlowForward = Math.Min(air.HazeForward, 0.9f);     // (tighter than that it is the disc again, and the air grid is too coarse to hold it)
            }

            return tint;
        }

        // Our figure for a planet from the stock shader's: by the ratio ours has to the stock one's on the Earth-like planet,
        // colour by colour for a planet like it, and by one number for all three colours for a planet that is nothing like it.
        private static Vector3 Ours(Vector3 planet, Vector3 stock, Vector3 ours, float like)
        {
            double all = Math.Pow(PlanetAir.Grey(ours) / PlanetAir.Grey(stock), 1.0 - like);
            return new Vector3((float)(planet.X * all * Math.Pow(ours.X / stock.X, like)), (float)(planet.Y * all * Math.Pow(ours.Y / stock.Y, like)), (float)(planet.Z * all * Math.Pow(ours.Z / stock.Z, like)));
        }

        // A colour at so much of its strength, with a brightness of 1.
        private static Vector3 Pale(Vector3 colour, float strength)
        {
            var c = new Vector3((float)Math.Pow(MathHelper.Clamp(colour.X, 1e-12f, 1e12f), strength), (float)Math.Pow(MathHelper.Clamp(colour.Y, 1e-12f, 1e12f), strength), (float)Math.Pow(MathHelper.Clamp(colour.Z, 1e-12f, 1e12f), strength));
            return c / (float)PlanetAir.Grey(c);
        }

        // One figure over another, colour by colour, with so much of it taken as was asked for; and never outside what can be drawn with.
        private static Vector3 Over(Vector3 a, Vector3 b, double least, double most, float amount)
        {
            return new Vector3(Times(a.X / (double)b.X, least, most, amount), Times(a.Y / (double)b.Y, least, most, amount), Times(a.Z / (double)b.Z, least, most, amount));
        }

        private static float Times(double ratio, double least, double most, float amount)
        {
            return (float)MathHelper.Clamp(Math.Pow(MathHelper.Clamp(ratio, 1e-9, 1e9), amount), least, most);
        }

        /// <summary>
        /// What brings the world's sun back to white, for a camera in air so dense. The game has by then given the sun the
        /// planet's own colour by that much (SunAt), and cloud, mist, rain and ground are lit by it so. But the stock sky is not:
        /// its shader never hears of that colour. So it is taken out of what the air sends on again.
        /// </summary>
        public Vector3 White(float density)
        {
            Vector3 sun = Of.SunAt(density);
            return new Vector3((float)Math.Pow(sun.X, -Amount), (float)Math.Pow(sun.Y, -Amount), (float)Math.Pow(sun.Z, -Amount));
        }
    }
}
