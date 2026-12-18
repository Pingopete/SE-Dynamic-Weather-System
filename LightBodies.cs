using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Sandbox.Definitions;
using SharpDX.Direct3D11;
using VRage.Game;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>What colour a planet is from far off.</summary>
    internal static class PlanetColour
    {
        /// <summary>
        /// The ground of a planet as it is seen from space: how much of red, green and blue it throws back, the mean over its ground. The game's definition says
        /// which material lies where (by the map, by height and by how far from the equator), and each material has the colour it is drawn in from afar (Far3Color).
        /// Four of the game's own have none written; theirs are measured from their pictures. Null if nothing can be told.
        /// </summary>
        public static Vector3 Of(MyPlanetGeneratorDefinition made)
        {
            var sum = Vector3.Zero;
            float all = 0f;
            void Add(string name, float share)
            {
                if (string.IsNullOrEmpty(name) || !(share > 0f) || !Material(name, out Vector3 colour))
                    return;
                sum += colour * share;
                all += share;
            }

            foreach (MyPlanetMaterialDefinition one in made.SurfaceMaterialTable ?? new MyPlanetMaterialDefinition[0])
                Add(Top(one), 1f);
            foreach (MyPlanetMaterialGroup group in made.MaterialGroups ?? new MyPlanetMaterialGroup[0])
            {
                // (Of the rules of a group the first that fits is taken by the game, so what is left for the later ones is less and less. The ground's height is taken to
                // be spread evenly over the lower two thirds of what it can be, and most of it to be no steeper than twenty degrees.)
                float left = 1f;
                foreach (MyPlanetMaterialPlacementRule rule in group.MaterialRules ?? new MyPlanetMaterialPlacementRule[0])
                {
                    double tall = Math.Max(Math.Min(rule.Height.Max, 0.66f) - Math.Max(rule.Height.Min, 0f), 0f) / 0.66, from = Math.Min(Math.Abs(Degrees(rule.Latitude.Min)), 90.0), to = Math.Min(Math.Abs(Degrees(rule.Latitude.Max)), 90.0);
                    double wide = from > to || rule.Latitude.Min * rule.Latitude.Max < 0f ? 1.0 : Math.Sin(to * Math.PI / 180.0) - Math.Sin(from * Math.PI / 180.0);
                    double steep = MathHelper.Clamp((Math.Min(Degrees(rule.Slope.Max), 20.0) - Degrees(rule.Slope.Min)) / 20.0, 0.0, 1.0);
                    float share = left * (float)MathHelper.Clamp(tall * wide * steep, 0.0, 1.0);
                    Add(Top(rule), share);
                    left -= share;
                }

                Add(Top(made.DefaultSurfaceMaterial), left);
            }

            if (all <= 0f)
                Add(Top(made.DefaultSurfaceMaterial), 1f);
            return all > 0f ? sum / all : new Vector3(0.2f);
        }

        // (The game turns the angles of a rule into sines and cosines as it loads; what is no larger than one is taken to be that.)
        private static double Degrees(float angle) => Math.Abs(angle) > 1.001f ? angle : Math.Asin(MathHelper.Clamp(angle, -1f, 1f)) * 180.0 / Math.PI;

        private static string Top(MyPlanetMaterialDefinition one) => one == null ? null : one.Layers != null && one.Layers.Length > 0 ? one.Layers[0].Material : one.Material;

        private static bool Material(string name, out Vector3 colour)
        {
            switch (name)
            {
                case "MarsRocks": colour = new Vector3(0.45f, 0.15f, 0.042f); return true;
                case "MarsSoil": colour = new Vector3(0.45f, 0.15f, 0.045f); return true;
                case "MoonRocks": colour = new Vector3(0.40f, 0.39f, 0.37f); return true;
                case "MoonSoil": colour = new Vector3(0.32f, 0.30f, 0.29f); return true;
                case "Grass_02": colour = new Vector3(0.033f, 0.054f, 0.011f); return true;
                case "Sand_02": colour = new Vector3(0.49f, 0.30f, 0.13f); return true;
            }

            colour = Vector3.Zero;
            MyVoxelMaterialDefinition found = MyDefinitionManager.Static.GetVoxelMaterialDefinition(name);
            if (found == null)
                return false;
            Vector4 far = found.RenderParams.Far3Color;
            colour = new Vector3(far.X, far.Y, far.Z);
            // (Black is what stands there when its author wrote nothing.)
            if (colour.LengthSquared() < 1e-6f)
                colour = new Vector3(0.2f);
            return true;
        }

        /// <summary>The whole of it, ground, cloud and air, as it throws the sun's light back into space.</summary>
        public static Vector3 FromSpace(PlanetFacts planet)
        {
            Vector3 ground = planet.GroundColour;
            if (!planet.HasAir)
                return ground;
            float cloudy = 0.4f * Math.Min(planet.AirAmount, 1f);
            ground = ground * (1f - cloudy) + new Vector3(0.6f * cloudy);
            // (Air throws back half of what it stops, and what it stops on the way in and on the way out is lost to the ground.)
            Vector3 stops = planet.Air.CleanUp;
            Func<float, float, float> one = (g, t) => g * (float)Math.Exp(-1.5 * t) + 0.5f * (1f - (float)Math.Exp(-1.5 * t));
            return new Vector3(one(ground.X, stops.X), one(ground.Y, stops.Y), one(ground.Z, stops.Z));
        }
    }

    /// <summary>
    /// Planets and moons in the sky as lights of their own (Shaders\LightBodies.hlsl). Four at most, those that send the most light here; the planet whose air the
    /// camera is in is not one of them (its sky is drawn as a sky), nor the body that is stood on. Put into the small picture of the sky that the plugin hands the
    /// game to light things with (PSProbe, PSGather), so they are worked out again as often as that is, one frame in four, and cost nothing worth measuring.
    ///
    /// At a moon or planet without air that picture used not to be made. It is now, with these in it and no sky, and the game's own light from all round stays
    /// as it is, but for the shell of air of the nearest planet, which the game has in it: that is left out there (FarPlanets.OneAir), or it would count twice.
    /// </summary>
    internal static unsafe partial class Sky
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BodiesNow { public Vector4 At0, At1, At2, At3, Hue0, Hue1, Hue2, Hue3, Ground, More; }

        private static Buffer _bodiesNow;
        private static int _bodiesIn;
        private static volatile bool _bodiesOwn;
        private static readonly List<KeyValuePair<double, PlanetFacts>> BodiesFound = new List<KeyValuePair<double, PlanetFacts>>();

        /// <summary>The camera is at a body without air and the light of the planets in its sky is the plugin's: the game is to leave the air of the nearest out of its own.</summary>
        internal static bool BodiesOwn => _bodiesOwn;

        /// <summary>For the menu and the checks.</summary>
        public static string BodiesStatus = "off";

        private static bool BodiesWanted => WeatherState.PlanetShine > 0.001f && WeatherState.OwnAir && Planets.Now.Bodies != null && Planets.Now.Bodies.Length > 1 && !Faults.Holds(Faults.LightBodies);

        /// <summary>The planets and moons that stand in the sky of `origin`, with how far each is: four at most, those that are widest there, the widest first.</summary>
        private static List<KeyValuePair<double, PlanetFacts>> BodiesHere(Vector3D origin)
        {
            PlanetFrame frame = Planets.Now;
            BodiesFound.Clear();
            foreach (PlanetFacts body in frame.Bodies ?? new PlanetFacts[0])
            {
                if (ReferenceEquals(body, frame.Ground) || ReferenceEquals(body, frame.Bare) || ReferenceEquals(body, frame.Sky) && frame.Bare == null)
                    continue;
                double far = Vector3D.Distance(body.Centre, origin);
                if (far > body.Radius * 1.0001)
                    BodiesFound.Add(new KeyValuePair<double, PlanetFacts>(far, body));
            }

            if (TestBall > 0f && frame.Sky != null)
            {
                PlanetFacts ball = Planets.MadeUpMoon(origin + (Vector3D)new Vector3(_testBall.X, _testBall.Y, _testBall.Z) * 200000.0, (float)(200000.0 * Math.Sin(TestBall * Math.PI / 180.0)));
                ball.GroundColour = TestBallOrange > 0.5f ? new Vector3(0.45f, 0.15f, 0.045f) : new Vector3(0.36f, 0.35f, 0.33f);
                BodiesFound.Add(new KeyValuePair<double, PlanetFacts>(200000.0, ball));
            }

            BodiesFound.Sort((a, b) => (b.Value.Radius / b.Key).CompareTo(a.Value.Radius / a.Key));
            if (BodiesFound.Count > 4)
                BodiesFound.RemoveRange(4, BodiesFound.Count - 4);
            return BodiesFound;
        }

        /// <summary>
        /// Before the picture of the sky is drawn: which bodies there are and where, seen from `origin`. `sky`: how much of the planet's own sky there is here.
        /// Always called, and nothing in it where there are none: the shader reads it whatever happens.
        /// </summary>
        private static void BodiesSet(Device device, DeviceContext context, Vector3D origin, float sky)
        {
            var now = new BodiesNow { More = new Vector4(0f, sky, 0f, 0f) };
            _bodiesIn = 0;
            if (BodiesWanted || TestBall > 0f)
            {
                try
                {
                    Faults.Trip(Faults.LightBodies);
                    PlanetFrame frame = Planets.Now;
                    BodiesHere(origin);
                    BodiesFound.Sort((a, b) => a.Key.CompareTo(b.Key));
                    for (int n = 0; n < BodiesFound.Count; n++)
                    {
                        PlanetFacts body = BodiesFound[n].Value;
                        (&now.At0)[n] = new Vector4((Vector3)(body.Centre - origin), body.Radius);
                        (&now.Hue0)[n] = new Vector4(PlanetColour.FromSpace(body), 0f);
                    }

                    if (frame.Bare != null)
                        now.Ground = new Vector4((Vector3)(frame.Bare.Centre - origin), Math.Min(frame.Bare.Radius, (float)Vector3D.Distance(frame.Bare.Centre, origin) - 1f));
                    _bodiesIn = BodiesFound.Count;
                    now.More = new Vector4(_bodiesIn > 0 ? WeatherState.PlanetShine : 0f, sky, _bodiesIn > 0 ? 1f : 0f, 0f);
                    BodiesStatus = _bodiesIn == 0 ? "none in the sky" : "lit by " + string.Join(", ", BodiesFound.ConvertAll(b => b.Value.Name));
                }
                catch (Exception ex)
                {
                    string then = Faults.Stop(Faults.LightBodies, ex);
                    Plugin.Log("The light of planets and moons in the sky stopped. " + then + " " + ex);
                    now = new BodiesNow { More = new Vector4(0f, sky, 0f, 0f) };
                    _bodiesIn = 0;
                }
            }
            else
                BodiesStatus = "off";

            if (_bodiesNow == null)
                _bodiesNow = GpuMemory.Made(new Buffer(device, Marshal.SizeOf(typeof(BodiesNow)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "LightBodies.bodiesNow");
            context.UpdateSubresource(ref now, _bodiesNow);
            context.PixelShader.SetConstantBuffer(13, _bodiesNow);
        }

        private static void BodiesRelease()
        {
            _bodiesOwn = false;
            _bodiesIn = 0;
            Dispose(ref _bodiesNow);
        }
    }
}
