using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Planets seen from far off, tried outside the game (tools\planet-check.ps1). The game's own drawing of air and cloud
    /// cannot be had here, so it is tried by number, with stand-ins for the game's lists of atmospheres and cloud layers
    /// that have the same members by the same names and kinds (VRageRender.MyAtmosphere.WorldMatrix; MyCloudLayer.Settings,
    /// with Color and AtmosphereID), and with the very rule the game runs for which planet's sky is drawn (Planets.Decide,
    /// through Planets.Pretend):
    ///
    /// - how much of the planet's sky is ours at 4, 5, 5.5, 6, 8 and 20 of its radii;
    /// - a flight out from the ground to 20 radii and back, and one from one planet to another and back, sixty frames a
    ///   second: in every frame, for each planet, what we draw and what the game draws add up to the whole, and neither
    ///   moves by more than a frame's worth of two seconds (no jump in brightness, also where the sky changes planet);
    /// - with two planets in view, which atmosphere is the sky planet's, and that only its air and cloud give way to ours;
    /// - that the game's cloud layers are thinned for one call and put back exactly;
    /// - a fault in the part: as it was before (ours in full, the game's left out), and back on Retry.
    ///
    /// It sets what it needs of the plugin's state and puts the planet record back as a fresh one. Nothing here runs in the game.
    /// </summary>
    internal static class FarPlanetsCheck
    {
        // Stand-ins for the game's own records, with its members' names and kinds.
        private struct Atmosphere
        {
            public MatrixD WorldMatrix;
        }

        private struct LayerSettings
        {
            public Vector4 Color;
            public uint AtmosphereID;
        }

        private struct Layer
        {
            public LayerSettings Settings;
        }

        private static readonly CultureInfo Plain = CultureInfo.InvariantCulture;
        private static List<string> _said;

        private static void Judge(bool good, string line) { _said.Add((good ? "  ok     " : "  FAULT  ") + line); }

        private static string N(double value, string form = "0.000") { return value.ToString(form, Plain); }

        public static string Run()
        {
            _said = new List<string>();
            float keptTest = FarPlanets.TestOurs, keptRadii = FarPlanets.TestRadii;
            FarPlanets.TestOurs = -1f;
            FarPlanets.TestRadii = 0f;
            try
            {
                Distances();
                FlightOut();
                FlightBetween();
                TwoInView();
                Layers();
                Fault();
            }
            catch (Exception ex)
            {
                Judge(false, "the check itself stopped: " + ex);
            }
            finally
            {
                FarPlanets.TestOurs = keptTest;
                FarPlanets.TestRadii = keptRadii;
                FarPlanets.Forget();
                Planets.Pretend(new List<PlanetFacts>(), Vector3D.Zero, 0.0, false);
            }

            return string.Join("\n", _said);
        }

        private static PlanetFacts Planet(string name, long key, float radius, float span, Vector3D centre)
        {
            PlanetFacts planet = Planets.MadeUpFacts(radius, span);
            planet.Name = name;
            planet.Key = key;
            planet.Centre = centre;
            return planet;
        }

        // Ours by distance alone, and what a camera resting there for a while gets.
        private static void Distances()
        {
            _said.Add("How much of the planet's sky is ours, by distance (in its greatest radii), and the game's by the rest:");
            PlanetFacts planet = Planet("planet", 1, 60000f, 7000f, Vector3D.Zero);
            var want = new[] { 1.0, 1.0, 0.5, 0.0, 0.0, 0.0 };
            var at = new[] { 4.0, 5.0, 5.5, 6.0, 8.0, 20.0 };
            for (int n = 0; n < at.Length; n++)
            {
                var camera = new Vector3D(0.0, at[n] * planet.MaxRadius, 0.0);
                Planets.Pretend(new List<PlanetFacts> { planet }, camera, 0.0, false);
                PlanetFrame frame = Planets.Pretend(new List<PlanetFacts> { planet }, camera, 10.0, true);
                float ours = frame.Sky == planet ? frame.Presence : 0f;
                float game = frame.Sky == planet ? FarPlanets.GameShare(true, true, ours) : 1f;
                double wide = 2.0 * Math.Asin(planet.MaxRadius / camera.Length()) * 180.0 / Math.PI;
                Judge(Math.Abs(ours - want[n]) < 1e-4 && Math.Abs(ours + game - 1f) < 1e-6,
                    N(at[n], "0.0") + " radii (the planet " + N(wide, "0.0") + " degrees wide): ours " + N(ours) + ", the game's " + N(game) + (frame.Sky == null ? " (the planet is given up)" : "") + "; wanted ours " + N(want[n]));
            }
        }

        // One planet's two shares in one frame: what we draw of it and what the game draws.
        private static void Shares(PlanetFrame frame, PlanetFacts planet, out float ours, out float game)
        {
            bool sky = ReferenceEquals(frame.Sky, planet);
            ours = sky ? frame.Presence : 0f;
            game = FarPlanets.GameShare(sky, true, sky ? frame.Presence : 1f);
        }

        // A flight along a line, sixty frames a second, at so many metres a second; for each planet the largest change of a
        // share from one frame to the next, and whether the two ever failed to add up to the whole.
        private static void Fly(List<PlanetFacts> planets, Vector3D from, Vector3D to, double speed, string what)
        {
            const double Step = 1.0 / 60.0;
            double length = Vector3D.Distance(from, to), time = 1000.0;
            int frames = (int)Math.Ceiling(length / speed / Step) + 600;     // (and ten seconds resting at the end)
            var lastOurs = new float[planets.Count];
            var most = new float[planets.Count];
            var worstAt = new double[planets.Count];
            bool whole = true, first = true;
            int changes = 0;
            PlanetFacts lastSky = null;
            for (int f = 0; f <= frames; f++, time += Step)
            {
                double along = Math.Min(f * Step * speed, length);
                Vector3D camera = from + (to - from) * (along / length);
                PlanetFrame frame = Planets.Pretend(planets, camera, time, !first);
                if (!first && !ReferenceEquals(frame.Sky, lastSky))
                    changes++;
                lastSky = frame.Sky;
                for (int p = 0; p < planets.Count; p++)
                {
                    Shares(frame, planets[p], out float ours, out float game);
                    whole &= Math.Abs(ours + game - 1f) < 1e-5f && ours >= 0f && ours <= 1f;
                    if (!first && Math.Abs(ours - lastOurs[p]) > most[p])
                    {
                        most[p] = Math.Abs(ours - lastOurs[p]);
                        worstAt[p] = along;
                    }

                    lastOurs[p] = ours;
                }

                first = false;
            }

            float allowed = (float)(Step / 2.0) + 1e-4f;
            Judge(whole, what + ": in every frame ours and the game's add up to the whole for every planet (" + (frames + 1) + " frames, the sky's planet changed " + changes + " times)");
            for (int p = 0; p < planets.Count; p++)
                Judge(most[p] <= allowed, what + ": the most " + planets[p].Name + "'s share moved from one frame to the next is " + N(most[p], "0.0000") + " (" + N(worstAt[p] / 1000.0, "0.0") + " km along); a frame's worth of two seconds is " + N(allowed, "0.0000"));
        }

        private static void FlightOut()
        {
            _said.Add("Flying straight out from the ground to 20 radii and back, and teleported out:");
            PlanetFacts planet = Planet("planet", 1, 60000f, 7000f, Vector3D.Zero);
            var list = new List<PlanetFacts> { planet };
            var ground = new Vector3D(0.0, 60100.0, 0.0);
            var far = new Vector3D(0.0, 20.0 * planet.MaxRadius, 0.0);
            Fly(list, ground, far, 1000.0, "out at 1 km/s");
            Fly(list, far, ground, 1000.0, "in at 1 km/s");
            Fly(list, ground, far, 30000.0, "out at 30 km/s");
        }

        private static void FlightBetween()
        {
            _said.Add("Flying from one planet to another with air and back (60 km, and 30 km whose middle is 500 km off):");
            PlanetFacts a = Planet("planet", 1, 60000f, 7000f, Vector3D.Zero), b = Planet("other", 2, 30000f, 3000f, new Vector3D(500000.0, 0.0, 0.0));
            var list = new List<PlanetFacts> { a, b };
            Fly(list, new Vector3D(60100.0, 0.0, 0.0), new Vector3D(500000.0 - 30100.0, 0.0, 0.0), 1000.0, "there at 1 km/s");
            Fly(list, new Vector3D(500000.0 - 30100.0, 0.0, 0.0), new Vector3D(60100.0, 0.0, 0.0), 1000.0, "back at 1 km/s");
            Fly(list, new Vector3D(60100.0, 0.0, 0.0), new Vector3D(500000.0 - 30100.0, 0.0, 0.0), 10000.0, "there at 10 km/s");
        }

        // Two planets with air in view from the ground of one: the game's list of atmospheres has both (and a third far off).
        private static void TwoInView()
        {
            _said.Add("Two planets in view: which of the game's atmospheres is the sky planet's, and whose air and cloud give way:");
            PlanetFacts a = Planet("planet", 1, 60000f, 7000f, new Vector3D(1000000.0, 0.0, 0.0)), b = Planet("other", 2, 30000f, 3000f, new Vector3D(1500000.0, 0.0, 0.0));
            var list = new List<PlanetFacts> { a, b };
            var atmospheres = new Dictionary<uint, Atmosphere>
            {
                { 7u, new Atmosphere { WorldMatrix = MatrixD.CreateScale(39000.0) * MatrixD.CreateTranslation(b.Centre) } },
                { 9u, new Atmosphere { WorldMatrix = MatrixD.CreateScale(78000.0) * MatrixD.CreateTranslation(a.Centre) } },
                { 12u, new Atmosphere { WorldMatrix = MatrixD.CreateTranslation(new Vector3D(-4e6, 0.0, 0.0)) } },
            };
            FieldInfo place = typeof(Atmosphere).GetField("WorldMatrix");

            bool hide = WeatherState.HideStock;
            WeatherState.HideStock = true;
            try
            {
                foreach (KeyValuePair<string, Vector3D> where in new[]
                {
                    new KeyValuePair<string, Vector3D>("on the planet's ground", a.Centre + new Vector3D(0.0, 60100.0, 0.0)),
                    new KeyValuePair<string, Vector3D>("5.5 radii out from it, away from the other", a.Centre + new Vector3D(-5.5 * a.MaxRadius, 0.0, 0.0)),
                    new KeyValuePair<string, Vector3D>("on the other's ground", b.Centre + new Vector3D(0.0, 30100.0, 0.0)),
                    new KeyValuePair<string, Vector3D>("in deep space", new Vector3D(-9e6, 0.0, 0.0)),
                })
                {
                    Planets.Pretend(list, where.Value, 0.0, false);
                    PlanetFrame frame = Planets.Pretend(list, where.Value, 10.0, true);
                    FarPlanets.Forget();
                    FarPlanets.Look(atmospheres, place);
                    long found = FarPlanets.SkyAtmosphere;
                    long wanted = frame.Sky == a ? 9 : frame.Sky == b ? 7 : -1;
                    float ours = FarPlanets.Ours;
                    string shares = "";
                    bool right = found == wanted;
                    foreach (uint id in new[] { 9u, 7u, 12u, uint.MaxValue })
                    {
                        float cloud = FarPlanets.CloudShare(id), air = FarPlanets.GameShare(id == found, true, ours);
                        float expected = id == found ? 1f - ours : 1f;
                        right &= Math.Abs(cloud - expected) < 1e-6f && Math.Abs(air - expected) < 1e-6f;
                        shares += " " + (id == uint.MaxValue ? "none" : id.ToString(Plain)) + ": " + N(air, "0.00") + "/" + N(cloud, "0.00");
                    }

                    Judge(right, where.Key + ": the sky planet " + (frame.Sky?.Name ?? "none") + ", its atmosphere " + found + ", ours " + N(ours, "0.00")
                        + "; the game's air/cloud by atmosphere:" + shares);
                }
            }
            finally
            {
                WeatherState.HideStock = hide;
            }

            // What it costs the drawing thread in a frame with three planets in the game's lists: the look (as it is most frames,
            // nothing changed), and each planet's air and cloud asked for once. (From six radii out this is all of it: nothing
            // of our own sky is drawn there.)
            Planets.Pretend(list, a.Centre + new Vector3D(0.0, 60100.0, 0.0), 0.0, false);
            FarPlanets.Forget();
            const int Frames = 200000;
            float sum = 0f;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int f = 0; f < Frames; f++)
            {
                FarPlanets.Look(atmospheres, place);
                foreach (uint id in new[] { 9u, 7u, 12u })
                    sum += FarPlanets.AirShare(id) + FarPlanets.CloudShare(id);
                sum += FarPlanets.CloudShare(uint.MaxValue);
            }

            double each = clock.Elapsed.TotalMilliseconds * 1000.0 / Frames;
            Judge(each < 5.0 && sum > 0f, "its cost on the drawing thread: " + N(each, "0.00") + " microseconds a frame with three planets, standing on one (on this processor, the checks running beside it)");

            // (Without our cloud hiding the game's: all of the game's cloud everywhere, the sky planet's too.)
            Judge(FarPlanets.GameShare(true, false, 1f) == 1f, "with the game's own weather not hidden, the sky planet's own cloud layers are drawn in full by the game as well");
        }

        // The game's cloud layers of one atmosphere thinned for a call and put back.
        private static void Layers()
        {
            _said.Add("The game's cloud layers of one planet, thinned for one call and put back:");
            var layers = new Dictionary<uint, Layer>
            {
                { 3u, new Layer { Settings = new LayerSettings { Color = new Vector4(0.9f, 0.8f, 0.7f, 1f), AtmosphereID = 9u } } },
                { 4u, new Layer { Settings = new LayerSettings { Color = new Vector4(0.5f, 0.5f, 0.5f, 0.6f), AtmosphereID = 9u } } },
                { 5u, new Layer { Settings = new LayerSettings { Color = new Vector4(1f, 1f, 1f, 1f), AtmosphereID = 7u } } },
            };
            var before = new Dictionary<uint, Layer>(layers);
            FieldInfo settings = typeof(Layer).GetField("Settings"), colour = typeof(LayerSettings).GetField("Color"), of = typeof(LayerSettings).GetField("AtmosphereID");
            bool drawn = FarPlanets.Thin(layers, settings, colour, of, 9u, 0.25f);
            bool thinned = drawn && layers[3u].Settings.Color.W == 0.25f && layers[4u].Settings.Color.W == 0.15f && layers[5u].Settings.Color.W == 1f
                && layers[3u].Settings.Color.X == 0.9f && layers[4u].Settings.Color.Z == 0.5f;
            Judge(thinned, "a quarter: the two layers of atmosphere 9 cover " + N(layers[3u].Settings.Color.W, "0.00") + " and " + N(layers[4u].Settings.Color.W, "0.00") + " (were 1 and 0.6), their colour as it was; the layer of 7 untouched (" + N(layers[5u].Settings.Color.W, "0.00") + ")");
            FarPlanets.PutBack(layers, settings, colour);
            bool back = true;
            foreach (KeyValuePair<uint, Layer> one in before)
                back &= layers[one.Key].Settings.Color == one.Value.Settings.Color && layers[one.Key].Settings.AtmosphereID == one.Value.Settings.AtmosphereID;
            Judge(back && layers.Count == 3, "put back: every layer exactly as it was");
        }

        // A fault in the part: everything as it was before it (ours in full, the game's sky planet and all else left out while
        // ours is drawn), and back when it is told to try again.
        private static void Fault()
        {
            _said.Add("A fault in the part:");
            PlanetFacts a = Planet("planet", 1, 60000f, 7000f, Vector3D.Zero);
            var list = new List<PlanetFacts> { a };
            var camera = new Vector3D(0.0, 5.5 * a.MaxRadius, 0.0);
            Planets.Pretend(list, camera, 0.0, false);
            Planets.Pretend(list, camera, 10.0, true);
            var atmospheres = new Dictionary<uint, Atmosphere> { { 9u, new Atmosphere { WorldMatrix = MatrixD.Identity } } };
            FieldInfo place = typeof(Atmosphere).GetField("WorldMatrix");
            bool hide = WeatherState.HideStock;
            float keptFault = Sky.TestFault, keptTimes = Sky.TestFaultTimes;
            WeatherState.HideStock = true;
            try
            {
                FarPlanets.Forget();
                Sky.TestFault = Faults.FarPlanets.Number;
                Sky.TestFaultTimes = 1f;
                FarPlanets.Look(atmospheres, place);
                bool stopped = Faults.FarPlanets.Stopped;
                Judge(stopped && FarPlanets.Ours == 1f && FarPlanets.CloudShare(9u) == 0f && FarPlanets.CloudShare(uint.MaxValue) == 0f,
                    "stopped by a fault made for the test: ours " + N(FarPlanets.Ours, "0.00") + " (as it was), the game's cloud " + N(FarPlanets.CloudShare(9u), "0.00") + " on every planet, as it was");
                Faults.RetryAll();
                FarPlanets.Look(atmospheres, place);
                Judge(!Faults.FarPlanets.Stopped && FarPlanets.SkyAtmosphere == 9 && Math.Abs(FarPlanets.Ours - 0.5f) < 1e-4f && Math.Abs(FarPlanets.CloudShare(9u) - 0.5f) < 1e-4f,
                    "after Retry: going again, atmosphere " + FarPlanets.SkyAtmosphere + " found, ours " + N(FarPlanets.Ours, "0.00") + ", the game's cloud of it " + N(FarPlanets.CloudShare(9u), "0.00"));
            }
            finally
            {
                Sky.TestFault = keptFault;
                Sky.TestFaultTimes = keptTimes;
                WeatherState.HideStock = hide;
                Faults.Retry(Faults.FarPlanets);
            }
        }
    }
}
