using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using VRageMath;
using VRageRender.Messages;

namespace WeatherSurfaces
{
    /// <summary>
    /// No air, no weather, tried outside the game (tools\planet-check.ps1).
    ///
    /// A table of made-up places: on a planet like the game's, on moons without air near it, touching it and far from it, on a
    /// planet with little air, on planets whose definitions leave things out, and in open space. For each, whether there is to be
    /// weather, whose cloud is to be seen, and which body without air the camera is at. The answers come from the very rule the
    /// game runs (Planets.Decide). Then every part of the plugin that lets something fall, land, lie, blow, flash or sound where
    /// the camera is, is asked what it makes of the place.
    ///
    /// They are asked at the worst: the hardest storm there is, set by hand; the game's air pressure full, as if it were the
    /// planet's ground; and the weather model with rain, snow and a gale for the place. Where there is to be no weather each of
    /// them has to come to nothing at all. Where there is to be some, none of them may: a part that had gone dead would
    /// otherwise pass.
    ///
    /// And the one figure for how much air a planet has (PlanetFacts.AirAmount): what it comes to for the game's planets and the
    /// Workshop's, and that the new weather takes it up, makes less cloud of less air, and does not lose its dust by it.
    ///
    /// It sets what it needs of the plugin's state and does not put it back: it is for a process that does nothing else.
    /// Nothing here runs in the game.
    /// </summary>
    internal static class NoAirCheck
    {
        private static CultureInfo Plain => CultureInfo.InvariantCulture;
        private static List<string> _said;

        private static void Judge(bool good, string line) { _said.Add((good ? "  ok     " : "  FAULT  ") + line); }

        private static string N(double value, string form = "0.###") { return value.ToString(form, Plain); }

        // ---- the bodies ------------------------------------------------------------------------------------------------

        // A planet as the game makes one from a definition: how large it is on the average, its lowest and highest ground as
        // shares of that, and how far up the air goes as a multiple of the highest (LimitAltitude).
        private static PlanetFacts Made(string name, float radius, float hillMin, float hillMax, float limit, float density, float gravity, string level, Vector3D centre)
        {
            PlanetFacts facts = Planets.MadeUpFacts(radius, 0f, gravity, density);
            facts.Key = name.GetHashCode();
            facts.Name = name;
            facts.Kind = name;
            facts.Level = level;
            facts.Centre = centre;
            facts.HillMin = hillMin;
            facts.HillMax = hillMax;
            facts.MinRadius = radius * (1f + hillMin);
            facts.MaxRadius = radius * (1f + hillMax);
            facts.Span = facts.MaxRadius - facts.MinRadius;
            facts.GravityEnds = facts.MaxRadius * (float)Math.Pow(Math.Max(gravity, 0.05f) / 0.05f, 1.0 / 7.0);
            facts.AirLimit = limit * hillMax * radius;
            Planets.AirMadeWhole(facts, new List<string>());
            return facts;
        }

        // The game's Earth-like planet at 60 km: ground from 59.4 to 67.2 km, air to 14.4 km up.
        private static PlanetFacts Stock(Vector3D centre = default(Vector3D)) { return Made("planet", 60000f, -0.01f, 0.12f, 2f, 1f, 1f, "Cozy", centre); }

        // A body whose definition says that it has no atmosphere. (The rest of an atmosphere stands in the definition all the same, as it does in the game.)
        private static PlanetFacts Airless(string name, float radius, float hillMin, float hillMax, float gravity, Vector3D centre)
        {
            PlanetFacts body = Made(name, radius, hillMin, hillMax, 2f, 1f, gravity, "Freeze", centre);
            body.HasAir = false;
            body.AirLimit = 2f * hillMax * radius;
            body.SurfaceDensity = 1f;
            Planets.AirMadeWhole(body, new List<string>());
            return body;
        }

        // The game's Moon: 9.5 km, hills from 285 m under its average to 285 m over it, a quarter of a g, no atmosphere.
        private static PlanetFacts Moon(double far, float gravity = 0.25f) { return Airless("moon", 9500f, -0.03f, 0.03f, gravity, new Vector3D(far, 0.0, 0.0)); }

        // The game's Triton: 40 km with mountains of 8 km, and air that ends at 0.47 of the height of those, 3.8 km up.
        private static PlanetFacts Triton() { return Made("triton", 40126.5f, -0.05f, 0.2f, 0.47f, 1f, 1f, "ExtremeFreeze", Vector3D.Zero); }

        // The game's Europa: 9.5 km, a quarter of a g, and it has air of its own, to 1.1 km up (its definition gives neither the density nor the height; the game's own stand-ins are 1 and 2).
        private static PlanetFacts Europa(Vector3D centre) { return Made("europa", 9500f, -0.03f, 0.06f, 2f, 1f, 0.25f, "Freeze", centre); }

        // The same body with the sky its author gave it, as far as that says how much clean air is in it: how little of each colour the air scatters, the height
        // it thins over as seen from near and from far off, where the one goes over into the other, and where it is thickest and where it ends. (0: the author left it out.)
        private static PlanetFacts Under(PlanetFacts facts, float red, float green, float blue, float near, float far, float goesOver, float thickest, float ends)
        {
            facts.Air = new PlanetAir(new MyAtmosphereSettings
            {
                RayleighScattering = new Vector3(red, green, blue), MieScattering = 50f, MieColorScattering = new Vector3(44f, 62f, 150f), RayleighHeight = near, RayleighHeightSpace = far,
                RayleighTransitionModifier = goesOver, MieHeight = 200f, MieG = 0.999832332f, Intensity = 6f, FogIntensity = 1f, SeaLevelModifier = thickest, AtmosphereTopModifier = ends, Scale = 1f,
            }, 1.75f);
            return facts;
        }

        private static PlanetFacts Without(PlanetFacts facts, float limit, float density)
        {
            facts.AirLimit = limit;
            facts.SurfaceDensity = density;
            Planets.AirMadeWhole(facts, new List<string>());
            return facts;
        }

        // ---- the places ------------------------------------------------------------------------------------------------

        private sealed class Place
        {
            public string Name;
            public List<PlanetFacts> Bodies;
            public Vector3D Camera;
            public bool Weather;
            public string Cloud = "", At = "";      // whose cloud is seen, and the body without air the camera is at ("": none)
            public bool InSky;                      // that body stands in the planet's own cloud or haze: none of it is drawn
            public bool GoesOn;                     // what was held at the place before is still held
            public double Later;                    // and so many seconds have gone by since
            public string Says = "No air here, so no weather";
        }

        private static List<Place> Places()
        {
            var places = new List<Place>();
            PlanetFacts planet = Stock();
            var alone = new List<PlanetFacts> { planet };
            Action<string, List<PlanetFacts>, Vector3D, bool, string, string> add = (name, bodies, camera, weather, cloud, at) =>
                places.Add(new Place { Name = name, Bodies = bodies, Camera = camera, Weather = weather, Cloud = cloud, At = at });

            add("the stock planet, on its ground", alone, new Vector3D(0.0, 60002.0, 0.0), true, "planet", "");
            add("the stock planet, in its deepest pit", alone, new Vector3D(0.0, 59402.0, 0.0), true, "planet", "");
            add("the stock planet, on its highest summit", alone, new Vector3D(0.0, 67202.0, 0.0), true, "planet", "");
            add("14 km over it, in the last of its air", alone, new Vector3D(0.0, 74000.0, 0.0), true, "planet", "");
            add("15 km over it, out of its air", alone, new Vector3D(0.0, 75000.0, 0.0), false, "planet", "");
            add("100 km over it", alone, new Vector3D(0.0, 160000.0, 0.0), false, "planet", "");

            // Its moon. (In the game's own worlds the middle of it is 178 km from the middle of the planet. At 80 km its nearest
            // ground is in the air the game gives the planet, and at 75 under the planet's highest mountains: nobody's world has
            // such a one, but the rule has to hold there as well.)
            foreach (double km in new[] { 75.0, 80.0, 90.0, 120.0, 178.263, 200.0, 300.0, 400.0, 420.0, 500.0 })
            {
                double far = km * 1000.0;
                PlanetFacts moon = Moon(far);
                var both = new List<PlanetFacts> { planet, moon };
                foreach (var one in new[]
                {
                    Tuple.Create("the side towards the planet", new Vector3D(far - 9502.0, 0.0, 0.0)),
                    Tuple.Create("the far side", new Vector3D(far + 9502.0, 0.0, 0.0)),
                    Tuple.Create("the summit nearest the planet", new Vector3D(far - 9787.0, 0.0, 0.0)),
                    Tuple.Create("the deepest pit", new Vector3D(far, 0.0, -9217.0)),
                    Tuple.Create("3 km over its far side", new Vector3D(far + 12500.0, 0.0, 0.0)),
                })
                {
                    bool seen = one.Item2.Length() < Planets.HoldRadii * planet.MaxRadius;
                    add("its airless moon at " + N(km, "0") + " km, " + one.Item1, both, one.Item2, false, seen ? "planet" : "", "moon");
                    places[places.Count - 1].InSky = km < 85.0;
                }

                if (km <= 90.0)
                    add("the planet's ground straight under that moon", both, new Vector3D(60002.0, 0.0, 0.0), true, "planet", "");
            }

            // Where the pull of the planet, or of the moon, would give another answer than the definitions do.
            PlanetFacts heavy = Moon(120000.0, 1f);
            add("an airless moon that pulls as hard as the planet", new List<PlanetFacts> { planet, heavy }, new Vector3D(110498.0, 0.0, 0.0), false, "planet", "moon");
            PlanetFacts twin = Airless("twin", 60000f, -0.01f, 0.12f, 1f, new Vector3D(160000.0, 0.0, 0.0));
            var twins = new List<PlanetFacts> { planet, twin };
            add("an airless planet as large as the stock one, close beside it", twins, new Vector3D(99998.0, 0.0, 0.0), false, "planet", "twin");
            add("the stock planet, on the side towards that one", twins, new Vector3D(60002.0, 0.0, 0.0), true, "planet", "");
            add("an airless planet with nothing near it", new List<PlanetFacts> { Airless("bare", 60000f, -0.01f, 0.12f, 0.74f, Vector3D.Zero) }, new Vector3D(0.0, 60002.0, 0.0), false, "", "bare");

            // A moon that has air of its own has weather of its own: the game's Europa, 163 km from the middle of its Mars.
            PlanetFacts europa = Europa(new Vector3D(162857.0, 0.0, 0.0));
            var ofMars = new List<PlanetFacts> { Made("mars", 60000f, -0.01f, 0.12f, 2f, 1f, 0.9f, "Freeze", Vector3D.Zero), europa };
            add("the game's Europa, which has air of its own", ofMars, new Vector3D(162857.0 - 9502.0, 0.0, 0.0), true, "europa", "");
            add("2 km over Europa, out of its air", ofMars, new Vector3D(162857.0 - 11500.0, 0.0, 0.0), false, "europa", "");
            add("the ground of Mars, on the side towards it", ofMars, new Vector3D(60002.0, 0.0, 0.0), true, "mars", "");

            // Little air: the game's Triton.
            var cold = new List<PlanetFacts> { Triton() };
            add("Triton, on its ground", cold, new Vector3D(0.0, 40128.5, 0.0), true, "triton", "");
            add("Triton, 3 km up", cold, new Vector3D(0.0, 43126.5, 0.0), true, "triton", "");
            add("Triton, on a mountain that stands out of its air", cold, new Vector3D(0.0, 45000.0, 0.0), false, "triton", "");

            // Definitions with fields left out, or that say one thing and give another.
            add("a planet that does not say how far up its air goes", new List<PlanetFacts> { Without(Stock(), 0f, 1f) }, new Vector3D(0.0, 60002.0, 0.0), true, "planet", "");
            add("a planet whose air ends at no number", new List<PlanetFacts> { Without(Stock(), float.NaN, 1f) }, new Vector3D(0.0, 60002.0, 0.0), true, "planet", "");
            add("a planet said to have air, of density 0", new List<PlanetFacts> { Without(Stock(), 14400f, 0f) }, new Vector3D(0.0, 60002.0, 0.0), false, "", "planet");
            add("a planet said to have air, its density no number", new List<PlanetFacts> { Without(Stock(), 14400f, float.NaN) }, new Vector3D(0.0, 60002.0, 0.0), false, "", "planet");

            // Open space.
            add("deep space, the planet and its moon far behind", new List<PlanetFacts> { planet, Moon(178263.0) }, new Vector3D(0.0, 5e6, 0.0), false, "", "");
            add("a world with no planets", new List<PlanetFacts>(), new Vector3D(1.0, 2.0, 3.0), false, "", "");

            // From one planet with air to another: no weather until the weather is the new planet's, which takes two seconds.
            PlanetFacts other = Made("other", 30000f, -0.01f, 0.12f, 2f, 1f, 1f, "Cozy", new Vector3D(150000.0, 0.0, 0.0));
            var two = new List<PlanetFacts> { planet, other };
            add("two planets with air: on the first", two, new Vector3D(0.0, 60002.0, 0.0), true, "planet", "");
            places.Add(new Place { Name = "then at once on the second", Bodies = two, Camera = new Vector3D(119998.0, 0.0, 0.0), Cloud = "planet", GoesOn = true, Later = 0.1, Says = "No weather here: the weather is still that of" });
            places.Add(new Place { Name = "and three seconds later", Bodies = two, Camera = new Vector3D(119998.0, 0.0, 0.0), Weather = true, Cloud = "other", GoesOn = true, Later = 3.0 });

            // And on to a moon and off it again, a step at a time, so that what was held a moment before is in it too.
            PlanetFacts near = Moon(90000.0);
            var pair = new List<PlanetFacts> { planet, near };
            add("a flight: on the planet", pair, new Vector3D(60002.0, 0.0, 0.0), true, "planet", "");
            places.Add(new Place { Name = "landed on its moon at 90 km", Bodies = pair, Camera = new Vector3D(80498.0, 0.0, 0.0), Cloud = "planet", At = "moon", GoesOn = true, Later = 1.0 });
            places.Add(new Place { Name = "and down on the planet again", Bodies = pair, Camera = new Vector3D(60002.0, 0.0, 0.0), Weather = true, Cloud = "planet", GoesOn = true, Later = 1.0 });
            return places;
        }

        // ---- what each part makes of a place ---------------------------------------------------------------------------

        private sealed class Asked
        {
            public string What;
            public float Got;
        }

        // Everything at its worst, whatever the place.
        private static void Worst()
        {
            WeatherState.IntensityAuto = false;
            WeatherState.Intensity = 1f;
            WeatherState.AirPressure = WeatherState.AirDensity = 1f;
            WeatherState.Gravity = 1f;
            WeatherState.IndoorsHere = false;
            WeatherState.SkyModel = WeatherState.SkyDrive = WeatherState.OwnAir = true;
            WeatherState.RainDropAmountAuto = true;
            WeatherState.RainVolume = WeatherState.WindVolume = WeatherState.ThunderVolume = WeatherState.Lightning = 1f;
            WeatherState.Gustiness = WeatherState.VisorShake = WeatherState.VisorSnow = WeatherState.VisorIce = 1f;
            WeatherMap.HereValid = true;
            WeatherMap.HereRain = WeatherMap.HereCloud = WeatherMap.HereDamp = WeatherMap.HereRising = GroundRecord.HereSnow = GroundRecord.HereWet = 1f;
            WeatherMap.HereDrawn = 10f;
            WeatherMap.HereWind = new Vector3(0f, 0f, 25f);
            WeatherState.WindDirection = Vector3.Backward;
            WeatherState.Up = Vector3.Up;
            // (And the new weather's, as it would be in the middle of a storm: left over from the planet the camera has just come from.)
            Sky.PretendNewHere(NewWeather.Wanted ? new Sky.HereNew { Rising = 1f, Cover = 1f, Steady = 1f, Shower = 1f, Drizzle = 1f, Drops = 1f, Outflow = 1f, OutflowWay = Vector3.Backward } : null);
        }

        private static List<Asked> Ask(Vector3D camera)
        {
            var asked = new List<Asked>();
            Action<string, float> ask = (what, got) => asked.Add(new Asked { What = what, Got = got });

            // (Each material has a turn at being what falls, in the cold or the warm that suits it.)
            foreach (Material falling in new[] { Materials.Rain, Materials.Snow, Materials.Dust })
            {
                WeatherState.Type = falling.Number;
                WeatherMap.HereWarmth = falling == Materials.Rain ? 10f : -6f;
                Resolved.Fresh();
                WeatherState.WindSpeedSteady = WeatherState.WindSpeedNow = WeatherState.Blows(25f);
                WeatherState.GroundFlow = WeatherState.FlowOf(falling);
                string of = " (" + falling.Key + ")";

                ask("loose on every surface" + of, ShelterFeed.LooseNow(falling));
                Weathering weather = Scene.WeatherHere();
                ask("coming down on things" + of, (falling == Materials.Rain ? weather.Rain : falling == Materials.Snow ? weather.Snow : weather.Dust).Strength);
                var record = new DepositRecord();
                Weathering meets = Scene.Meets(weather, Vector3.Zero, MatrixD.Identity, false);
                for (int n = 0; n < 6000; n++)
                    record.Step(meets, 0.1f);
                ask("built up on a ship after ten minutes" + of, record.Max);
                GroundRecord.ByHand hand = GroundRecord.HandNow(Planets.Now);
                ask("laid on the ground round the camera" + of, hand.On ? hand.Strength : 0f);

                if (falling == Materials.Rain)
                {
                    ask("drops on glass, how many", WeatherState.DropAmountWanted);
                    ask("drops on glass, how hard", ShelterFeed.DropsWanted);
                    ask("rain heard", RainSound.Heard);
                }

                if (falling == Materials.Snow)
                {
                    Visor.Tried(5f, out float snow, out float shaken);
                    ask("snow on the visor", snow);
                    ask("the visor shaken by the wind", shaken);
                }

                if (falling != Materials.Dust)
                {
                    float[] sky = Sky.Tried();
                    ask("falling round the camera" + of, sky[0]);
                    ask("falling within reach" + of, sky[1]);
                    ask("cloud round the camera", sky[2]);
                    ask("snow blown about the camera", sky[3]);
                }
            }

            ask("the storm's strength", WeatherState.StrengthHere);
            ask("the storm as it acts", WeatherState.StormHere);
            ask("air for weather", WeatherState.WeatherAir);
            ask("air that pushes", WeatherState.WeatherDensity);
            ask("mist and frost on glass", ShelterFeed.AirHaze);
            ask("how overcast it is", WeatherState.OverheadHere);
            ask("wind near the ground", WeatherState.Blows(25f));
            WeatherState.RainHere = 1f;
            Gusts.Update(new Vector3(0f, 0f, 25f), camera);
            ask("gusts", Gusts.Strength);
            ask("wind heard", WindSound.Heard(WeatherState.Blows(25f)));
            ask("thunder heard", Lightning.Heard(2000.0));
            return asked;
        }

        /// <summary>The whole table, a line for each place and one for each thing said of them all; a line that is not as it should be begins with FAULT.</summary>
        public static string Run()
        {
            _said = new List<string>();
            float test = Sky.TestNew;
            try
            {
                double time = 1000.0;
                foreach (bool fresh in new[] { false, true })
                {
                    Sky.TestNew = fresh ? 1f : -1f;
                    _said.Add(fresh ? "  Under the new weather:" : "  Under the old weather:");
                    Table(ref time);
                }

                Sky.TestNew = test;
                Sky.PretendNewHere(null);
                Amounts();
                Thinner();
            }
            catch (Exception ex)
            {
                Judge(false, "the check itself stopped: " + ex);
            }
            finally
            {
                Sky.TestNew = test;
                Sky.PretendNewHere(null);
            }

            return string.Join("\n", _said);
        }

        private static void Table(ref double time)
        {
            int asked = 0, without = 0, with = 0;
            string words = "";
            foreach (Place place in Places())
            {
                time += place.GoesOn ? place.Later : 100.0;
                // (Unless it says otherwise the rule is begun afresh, as on loading a world with the player standing there: the first answer has to be right.)
                PlanetFrame frame = Planets.Pretend(place.Bodies, place.Camera, time, place.GoesOn);
                Worst();
                var wrong = new List<string>();
                if (Planets.AirHere != place.Weather)
                    wrong.Add("weather is " + (Planets.AirHere ? "let in" : "kept out"));
                if ((frame.Sky?.Name ?? "") != place.Cloud)
                    wrong.Add("the cloud seen is " + (frame.Sky != null ? "that of " + frame.Sky.Name : "nobody's"));
                if ((frame.Bare?.Name ?? "") != place.At)
                    wrong.Add("the body without air the camera is at is " + (frame.Bare != null ? frame.Bare.Name : "none"));
                // (What the model has for the planet's ground straight below is this place's weather, but not where the camera is at another body. The planet's own ground keeps it all the same.)
                if (WeatherMap.HereValid != (frame.Bare == null))
                    wrong.Add("what the model has for the planet's ground is " + (WeatherMap.HereValid ? "taken" : "not taken") + " for this place");
                if (!WeatherMap.UnderKnown)
                    wrong.Add("the planet's own ground has lost what the model has for it");

                List<Asked> answers = Ask(place.Camera);
                foreach (Asked one in answers)
                {
                    if (place.Weather ? !(one.Got > 0f) : one.Got != 0f)
                        wrong.Add(one.What + " is " + N(one.Got, "0.#####"));
                }

                asked = answers.Count;
                if (place.Weather)
                    with++;
                else
                    without++;

                // The words: nothing at all where there is weather, and where there is none, that and why.
                string says = Planets.NoAirSays();
                if (place.Weather ? says.Length > 0 : !says.StartsWith(place.Says, StringComparison.Ordinal) || frame.Bare != null && says.IndexOf("\"" + frame.Bare.Name + "\" has no atmosphere", StringComparison.Ordinal) < 0)
                    wrong.Add("it says: " + (says.Length > 0 ? says : "nothing"));
                if (place.At.Length > 0 && place.Cloud.Length > 0 && place.InSky == says.Contains("is still seen from here"))
                    wrong.Add("it says of the planet's cloud: " + says);
                // (And the weather in words, in the menu and under /ws weather: that and nothing else at a body without air and in open space. On a planet, and from over one, it tells the weather.)
                string none = WeatherWords.WhyNone(frame);
                if (place.At.Length > 0 || place.Cloud.Length == 0 ? none != says : none != null)
                    wrong.Add("the weather in words would say: " + (none ?? "what the weather is"));

                if (frame.Bare != null)
                    Neighbour(place, frame, wrong);
                bool flashes = Lightning.Tried(place.Camera);
                if (flashes != (frame.Bare == null))
                    wrong.Add(flashes ? "lightning goes on" : "lightning is let go");

                Judge(wrong.Count == 0, place.Name + ": " + (place.Weather ? "weather" : "no weather") + (place.Cloud.Length > 0 ? ", the cloud of " + place.Cloud + " is drawn" : ", no cloud to draw")
                    + (place.InSky ? ", but not from here: this is in it" : "") + (frame.Bare != null && frame.Ground != null && !ReferenceEquals(frame.Ground, frame.Bare) ? " (" + frame.Ground.Name + " pulls harder here)" : "")
                    + (wrong.Count == 0 ? "" : " -- BUT " + string.Join("; ", wrong)));
                // (The words themselves, once for each kind of place, to be read.)
                if (says.Length > 0 && Kind(says) != words)
                {
                    words = Kind(says);
                    _said.Add("           it says: " + says);
                }
            }

            Judge(asked >= 30 && with >= 15 && without >= 50, asked + " things that fall, land, lie, blow, flash or sound were asked for at each, at their worst: at the " + without + " places without weather every one came to nothing at all, at the " + with + " with it none did");
        }

        // The words without the names and figures in them.
        private static string Kind(string says)
        {
            var plain = new StringBuilder();
            bool name = false;
            foreach (char one in says)
            {
                if (one == '"')
                    name = !name;
                else if (!name && !char.IsDigit(one) && one != '.')
                    plain.Append(one);
            }

            return plain.ToString();
        }

        // What of the planet's sky reaches the body without air the camera is at.
        private static void Neighbour(Place place, PlanetFrame frame, List<string> wrong)
        {
            if (Sky.InPlanetsSky(frame) != place.InSky)
                wrong.Add(place.InSky ? "the planet's cloud and haze are drawn round it" : "the planet's cloud is not drawn");

            // (Nothing lying on its ground: what is painted is whatever is within a distance of the planet's middle.)
            Planets.Terrain(frame, out Vector3D centre, out float painted);
            if (painted > 0f && Vector3D.Distance(frame.Bare.Centre, centre) - frame.Bare.MaxRadius < painted)
                wrong.Add("the ground there is painted as the planet's");
            if (frame.Sky != null && !place.InSky && painted <= 0f)
                wrong.Add("the planet's own ground is not painted, seen from there");

            float light = Sky.LightAfter(3f);
            if (light != 0f)
                wrong.Add("the light of the planet's sky is still there, " + N(light));
            if (frame.Sky == null || place.InSky)
                return;

            // Sunlight on it, through half a turn of the sun (the other half is the same): as it is where the planet does not
            // stand in front of it, less what it loses on its way through the planet's air, which is added up here along the
            // line itself; and none from behind the planet.
            Vector3D from = place.Camera - frame.Sky.Centre, over = Vector3D.Normalize(from), aside = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(from));
            double hides = 180.0 - Math.Asin(Math.Min(frame.LowGround / from.Length(), 1.0)) * 180.0 / Math.PI;
            for (double turn = 0.0; turn <= 180.0; turn += 1.0)
            {
                if (Math.Abs(turn - hides) < 1.0)
                    continue;
                double along = Math.Cos(turn * Math.PI / 180.0);
                float got = Sky.SunTintAt(from, frame.LowGround, (Vector3)(over * along + aside * Math.Sin(turn * Math.PI / 180.0))).Z;
                double wanted = turn > hides ? 0.0 : BlueLeft(from.Length(), along, frame.LowGround);
                if (Math.Abs(got - wanted) < 0.02)
                    continue;

                wrong.Add("with the sun " + N(turn) + " degrees from overhead " + N(100.0 * got, "0") + "% of its blue is left, and it should be " + N(100.0 * wanted, "0") + "% (the planet hides it from " + N(hides, "0") + ")");
                return;
            }
        }

        // How much of the blue of sunlight is left after the planet's air, at a place so far from the planet's middle with the
        // sun so far from overhead (the cosine of it): the air along the line to the sun, a short piece at a time.
        private static double BlueLeft(double far, double along, double lowGround)
        {
            Resolved use = Resolved.Now;
            const double piece = 200.0;
            double air = 0.0;
            for (double gone = 0.5 * piece; gone < 2.0 * (far + lowGround); gone += piece)
                air += Math.Exp(-(Math.Sqrt(far * far + gone * gone + 2.0 * far * gone * along) - lowGround) / use.AirDepth);
            double more = Math.Max(air * piece / use.AirDepth - Math.Exp(-(far - lowGround) / use.AirDepth), 0.0);
            return Math.Exp(-0.26 * use.Air.Takes.Z * use.CloudSunset * more);
        }

        // ---- how much air ----------------------------------------------------------------------------------------------

        private static void Amounts()
        {
            _said.Add("How much air stands over a planet's ground against the stock planet (PlanetFacts.AirAmount, what the weather is to go by):");
            Vector3D here = Vector3D.Zero;
            Action<string, PlanetFacts, double> amount = (name, facts, wanted) =>
            {
                float got = facts.AirAmount;
                // (Exactly 1 and exactly 0 where that is the answer: the stock planet is not to be changed by a hair, and no air is none.)
                bool right = wanted == 1.0 || wanted == 0.0 ? got == (float)wanted : Math.Abs(got - wanted) < 0.001;
                Judge(right, name + ": " + N(got) + (right ? "" : ", and it should be " + N(wanted)));
            };

            amount("the stock planet", Stock(), 1.0);
            amount("one made the same, of 10 km", Made("small", 10000f, -0.01f, 0.12f, 2f, 1f, 1f, "Cozy", here), 1.0);
            amount("one made the same, of 250 km", Made("large", 250000f, -0.01f, 0.12f, 2f, 1f, 1f, "Cozy", here), 1.0);
            amount("its moon without air", Moon(178263.0), 0.0);
            amount("a planet said to have air, of density 0", Without(Stock(), 14400f, 0f), 0.0);
            amount("a planet that does not say how far up its air goes", Without(Stock(), 0f, 1f), 1.0);
            amount("a planet whose air ends at no number", Without(Stock(), float.NaN, 1f), 1.0);

            // The game's own planets, by its files. (Where a definition leaves the density and the height out the game takes 1 and 2.)
            amount("the game's Mars (in its numbers its air is the Earth-like planet's)", Made("mars", 60000f, -0.01f, 0.12f, 2f, 1f, 0.9f, "Cozy", here), 1.0);
            amount("the game's Alien planet (density 1.2)", Made("alien", 60000f, -0.01f, 0.12f, 2f, 1.2f, 1.1f, "Cozy", here), 1.2);
            amount("the game's Pertam (its air ends 1.5 km up, where 7.2 is usual, but only because its hills are low)", Under(Made("pertam", 30000f, -0.025f, 0.025f, 2f, 1f, 1.2f, "Hot", here), 11.7f, 17.7f, 23.65f, 15f, 8f, 0.45f, 1f, 1.1f), 1.0);
            amount("the game's Triton (its air ends 3.8 km up, where 9.6 is usual, and its author meant it: held to half)", Triton(), 0.5);
            amount("the same with its own black sky (both say it, and it counts once)", Under(Triton(), 1f, 1f, 1f, 1.5f, 10.75f, 0.3f, 0.8f, 1.03f), 0.5);
            amount("the game's Europa (no more is said of its air than that there is some; its sky is black)", Under(Europa(here), 17.1f, 24.3f, 47f, 10f, 0f, 1f, 0.933f, 0.9f), 0.5);
            amount("the game's Titan (the same)", Under(Made("titan", 9500f, -0.03f, 0.03f, 2f, 1f, 0.25f, "Cozy", here), 2.51488018f, 19.4201069f, 100f, 9.386989f, 0f, 1f, 0.912886143f, 0.9042163f), 0.5);

            // The Workshop's that are installed here, by theirs. Nearly all have low hills, and air that ends low by the game's reckoning.
            amount("Komorebi (density 1.12)", Under(Made("komorebi", 250000f, -0.008f, 0.032f, 2.4f, 1.12f, 1.14f, "Hot", here), 38f, 49f, 120f, 13f, 8f, 0.5f, 0.992f, 0f), 1.12);
            amount("Miasma (density 1.1, its air said to end a tenth lower than is usual)", Under(Made("miasma", 120000f, -0.01f, 0.02f, 1.8f, 1.1f, 1.2f, "Cozy", here), 13.392f, 15.714f, 40.596f, 5.75f, 3.45f, 1.5f, 0.994f, 0.939f), 1.0);
            amount("Tellus", Under(Made("tellus", 60000f, 0f, 0.06f, 2.7f, 1f, 1f, "Cozy", here), 45f, 55f, 90f, 14f, 6.5f, 0.5f, 1f, 0f), 1.0);
            amount("Cauldron", Under(Made("cauldron", 250000f, -0.01f, 0.01f, 3.5f, 1f, 1.58f, "ExtremeHot", here), 15f, 60f, 200f, 20f, 4.5f, 0.5f, 0.95f, 1.2f), 1.0);
            amount("Satreus (density 0.9, its air said to end a quarter lower than is usual)", Under(Made("satreus", 120000f, 0f, 0.04f, 1.5f, 0.9f, 0.95f, "Hot", here), 55f, 82f, 200f, 12f, 5f, 0.5f, 1f, 0f), 0.675);
            amount("Agni (density 0.55)", Under(Made("agni", 60000f, -0.006f, 0.022f, 2.3f, 0.55f, 1.27f, "Hot", here), 15f, 80f, 500f, 12f, 5f, 0.5f, 0.994f, 0f), 0.55);
            amount("Pertam 2.0 (hills of 200 m on 500 km, and air said to end at twenty times that)", Under(Made("pertam 2", 500000f, -0.0003f, 0.0004f, 20f, 1f, 1f, "Cozy", here), 11.7f, 17.7f, 23.65f, 15f, 12f, 0.55f, 0.99f, 1.1f), 1.0);

            // And what nobody has written yet.
            amount("one whose air is said to end at a quarter of what is usual, with the usual hills (held to half)", Made("low", 60000f, -0.01f, 0.12f, 0.5f, 1f, 1f, "Cozy", here), 0.5);
            amount("one whose air is said to end at ten times what is usual (held to twice)", Made("tall", 60000f, -0.01f, 0.12f, 20f, 1f, 1f, "Cozy", here), 2.0);
            amount("a planet with air like that of the real Mars (density 0.02)", Made("thin", 60000f, -0.01f, 0.12f, 2f, 0.02f, 0.4f, "Freeze", here), 0.02);
            amount("a planet of hardly any air (density 0.0001: held to the least there is)", Made("wisp", 60000f, -0.01f, 0.12f, 2f, 0.0001f, 1f, "Cozy", here), 0.01);
            amount("a planet of absurdly much (density 50: held to the most there is)", Made("heavy", 60000f, -0.01f, 0.12f, 2f, 50f, 1f, "Cozy", here), 4.0);
            amount("one without any hills at all (the game then ends its air on the ground, and the usual is taken)", Made("flat", 60000f, 0f, 0f, 2f, 1f, 1f, "Cozy", here), 1.0);

            // How readily dust flies in it: never less readily than on the stock planet, and more the less air there is.
            Action<string, PlanetFacts, double> dust = (name, facts, wanted) =>
            {
                float got = facts.DustAir;
                bool right = wanted == 1.0 ? got == 1f : Math.Abs(got - wanted) < 0.001;
                Judge(right, "for dust, " + name + " counts as air of density " + N(got) + (right ? "" : ", and it should be " + N(wanted)));
            };

            dust("the stock planet", Stock(), 1.0);
            dust("the Alien planet", Made("alien", 60000f, -0.01f, 0.12f, 2f, 1.2f, 1.1f, "Cozy", here), 1.2);
            dust("a planet of half the air", Made("half", 60000f, -0.01f, 0.12f, 2f, 0.5f, 1f, "Cozy", here), Math.Sqrt(2.0));
            dust("one of the real Mars's", Made("thin", 60000f, -0.01f, 0.12f, 2f, 0.02f, 0.4f, "Freeze", here), 2.0);
        }

        // What the new weather makes of it, all the way from the planet's record to the sky: the made-up planet with as much air as the stock one, half of that
        // and a fifth, its weather run in and looked at for a while. Less air: less cloud, less rain, and no less dust.
        private static void Thinner()
        {
            _said.Add("What the new weather makes of it, run on the made-up planet:");
            float was = Sky.TestAir;
            try
            {
                var found = new List<float[]>();
                foreach (float much in new[] { 1f, 0.5f, 0.2f })
                {
                    Sky.TestAir = much;
                    float[] got = WeatherMap.Comes(100, 40, -1f, -1f);
                    found.Add(got);
                    Judge(got[6] == much && Math.Abs(got[7] - 1.0 / Math.Sqrt(Math.Max(much, 0.25))) < 0.001, "with " + N(much) + " of the stock planet's air the model is told " + N(got[6]) + ", and " + N(got[7]) + " for dust: low cloud over "
                        + N(100.0 * got[0], "0.0") + "% of it, clear sky over " + N(100.0 * got[1], "0") + "%, rain or snow on " + N(100.0 * got[3], "0.0") + "%, dust " + N(got[5], "0.00") + " in a thousand");
                }

                Judge(found[1][0] < 0.7f * found[0][0] && found[2][0] < 0.7f * found[1][0] && found[2][0] > 0f, "the less air the less cloud, and still some in a fifth of it");
                Judge(found[1][3] < 0.7f * found[0][3] && found[2][3] < 0.7f * found[1][3], "and the less rain");
                Judge(found[2][5] > found[0][5], "and in a fifth of the air more dust than in all of it");
            }
            finally
            {
                Sky.TestAir = was;
            }
        }
    }

    // The new weather under so much air, outside the game (tools\planet-check.ps1).
    internal sealed partial class WeatherMap
    {
        /// <summary>
        /// What the new weather comes to on the made-up planet (or on a real one's ground: Sky.TestGround) under the air its record gives it, or under
        /// another if one is given (how much there is, and how dense it is at the ground; less than nothing: as the record has it). It is begun, run for
        /// `first` quick steps, and what follows is the mean over the planet and over `then` steps more: low cloud; the share of the ground with a clear sky
        /// (cover under 0.08); high cloud; the share it rains or snows on; how wet rain has left the ground; the loose dust in the wind (times a thousand).
        /// And last the two figures of the air it ran with.
        /// </summary>
        internal static float[] Comes(int first, int then, float air, float density)
        {
            WeatherMap was = _now;
            float test = Sky.TestNew;
            try
            {
                Sky.TestNew = 1f;
                Resolved.Fresh();
                WeatherMap made = MadeUpNew();
                AirModel model = made._air;
                if (air >= 0f)
                    model.Air = air;
                if (density >= 0f)
                    model.Density = density;
                if (air >= 0f || density >= 0f)
                    model.Begin(made._seed, 0.0);
                model.Pace(true, 0f);
                var cells = new Condition[FN];
                double cover = 0.0, clear = 0.0, high = 0.0, rains = 0.0, soil = 0.0, dust = 0.0, whole = 0.0;
                for (int n = 0; n < first + then; n++)
                {
                    made.Step();
                    if (n < first || (n - first) % 6 != 0)
                        continue;
                    model.Tell(cells);
                    for (int at = 0; at < FN; at++)
                    {
                        double area = FineCos[at / FineW];
                        whole += area;
                        cover += area * model.Cover[at];
                        clear += model.Cover[at] < 0.08f ? area : 0.0;
                        high += area * model.HighCover[at];
                        rains += area * (model.Steady[at] > 0.05f || model.Drizzle[at] > 0.2f ? 1.0 : model.Showers[at]);
                        soil += area * model.Soil[at];
                        dust += area * cells[at].Dust * 1000.0;
                    }
                }

                return new[] { (float)(cover / whole), (float)(clear / whole), (float)(high / whole), (float)(rains / whole), (float)(soil / whole), (float)(dust / whole), model.Air, model.Density };
            }
            finally
            {
                _checkSystems = -1;
                Sky.TestNew = test;
                _now = was;
            }
        }
    }
}
