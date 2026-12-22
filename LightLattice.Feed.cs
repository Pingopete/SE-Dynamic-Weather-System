using System;
using System.Diagnostics;
using System.Threading;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    // The light from all round, by lattices (LightLattice.cs): what it is told in the game, once a frame, and how it is switched on and off and stops.
    internal static partial class LightLattice
    {
        /// <summary>Whether anybody is to find out what the lattices need: the blocks as light sees them (RainStops), the rock and the trees (LightLand).</summary>
        public static bool Wanted => WeatherState.Lattice && !Faults.Lattice.Stopped;

        private static readonly FallShadow.State Asked2 = new FallShadow.State();
        private static Told _told;
        private static long _frameAt;
        /// <summary>How far the sun's beam under cloud goes by paper 7's rule this frame (Sky.cs, PSShade): "How flat overcast light is", while this light is shown; else 0.</summary>
        internal static float Flat;
        private static float _in;           // how far the new light has come in, 0 to 1: over a second, so that the switch does not snap

        /// <summary>Once a frame, before anything is drawn. Drawing thread. An error in it stops it alone, and the light from all round is then as it was before.</summary>
        public static void OnFrame(Vector3D camera)
        {
            // The frame test (FrameTest.cs): the light as it stands is read on, and nothing more of it is worked out.
            if (FrameTest.Skips(FrameTest.LatticeRun) && _handed && WeatherState.Lattice)
            {
                FallShadow.Keep(FallShadow.Straight);
                return;
            }

            Flat = 0f;
            if (!WeatherState.Lattice)
            {
                if (_device != null)
                    Release();
                _in = 0f;
                Status = "Light by lattices: off.";
                return;
            }

            if (Faults.Holds(Faults.Lattice))
            {
                Hold();
                return;
            }

            try
            {
                Faults.Trip(Faults.Lattice);
                Device device = ShelterFeed.CurrentDevice();
                if (device == null)
                    return;
                long started = Perf.Now(), now = Stopwatch.GetTimestamp();
                float seconds = _frameAt == 0 ? 1f / 60f : MathHelper.Clamp((float)((now - _frameAt) / (double)Stopwatch.Frequency), 0f, 0.1f);
                _frameAt = now;

                // (What RainStops and RainTops find out is kept up for as long as somebody says so.)
                FallShadow.Keep(FallShadow.Straight);
                bool bare = Planets.Now.Bare != null, space = !bare && Planets.Now.Ground == null;
                ShaderResourceView sky = bare ? null : Sky.SkySeen;
                if (sky == null && !bare || space)
                {
                    // (No sky of ours to go by, or far out: the light from all round is the old one, or the game's.)
                    Hold();
                    _in = 0f;
                    Status = space ? "Light by lattices: none out here; the game's own light is used." : "Light by lattices: waiting for the sky. (It needs \"Our own air\", and \"Sky light on the world\" above nought.)";
                    return;
                }

                Told told = _told ?? (_told = new Told());
                told.Count = 0;
                told.Blocks = null;
                Asked2.Clear();
                Asked2.Camera = Asked2.CameraThen = camera;
                if (!Faults.RainStops.Stopped)
                    RainStops.Hand(Asked2);
                told.Camera = camera;
                told.CameraThen = Asked2.CameraThen;
                if (Asked2.Blocks?.Light != null)
                {
                    told.Blocks = Asked2.Blocks;
                    told.Count = Asked2.Count;
                    Array.Copy(Asked2.Grids, told.Grids, told.Count);
                }

                told.Land = LightLand.Hand(camera);
                _in = Math.Min(_in + seconds, 1f);
                Skies(told, camera, sky, bare);
                told.Seconds = seconds;
                told.Amount = _in * _in * (3f - 2f * _in);
                // (The sun's beam under cloud goes by paper 7's rule only while this light is shown: the rest of the cloud's light is in the sky's light here, and
                // without it a closed deck would leave the land near black. Faded in with it.)
                Flat = told.Amount * MathHelper.Clamp(WeatherState.OvercastFlat, 0f, 1f);
                float work = MathHelper.Clamp(WeatherState.LatticeWork, 0.1f, 4f);
                told.Budget = (int)(14336f * work);
                // (Of the card's time, for what can wait: two and a half milliseconds a frame at the owner's 1.69. What cannot wait has all of Budget.)
                told.WaitMs = 1.5f * work;
                CloudMaps.Load next = CloudMaps.TakeLoad();
                told.CloudWork = bare ? CloudMaps.Load.Normal : next;
                Run(device, told);
                if (ShelterFeed.MenuOpen() || now - _saidAt > 10 * Stopwatch.Frequency)
                {
                    _saidAt = now;
                    Status = Say();
                }

                Perf.Took("draw: light by lattices, told to the graphics card", started, 2.0);
            }
            catch (Exception ex)
            {
                Flat = 0f;
                string then = Faults.Stop(Faults.Lattice, ex);
                try { Release(); } catch { }
                _in = 0f;
                Status = "Light by lattices: " + Faults.Says(Faults.Lattice);
                Plugin.Log("Light by lattices stopped: the light from all round is as it was before it. " + then + " " + ex);
            }
        }

        private static long _saidAt;

        // The light of the moment: the sun by the camera, the sky, and whatever else stands in it.
        private static void Skies(Told told, Vector3D camera, ShaderResourceView sky, bool bare)
        {
            PlanetFrame frame = Planets.Now;
            Vector3 up = WeatherState.Up, sun = frame.Sun;
            PlanetFacts body = frame.Bare ?? frame.Ground ?? frame.Sky;
            told.Sky = sky;
            told.Shade = bare ? null : Sky.ShadeSeen;
            told.Bare = bare;
            told.Sun = sun;
            told.Up = up;
            told.Horizon = 0f;
            if (body != null)
            {
                // How far under the level the horizon lies, from as high as the camera is over the body's middle ground.
                double r = Math.Max((camera - body.Centre).Length(), 1.0), low = Math.Min(body.Radius, r);
                told.Horizon = -(float)Math.Sqrt(Math.Max(1.0 - low / r * (low / r), 0.0));
            }

            // (As the lighting has the sun: its colour by the air it has come through. Past the edge of night there is none; a body without air says so by itself.)
            Vector3 gives = WeatherState.SunGives;
            if (!bare && WeatherState.TintGameSun)
                gives *= Sky.SunTint;
            float above = MathHelper.Clamp((Vector3.Dot(up, sun) - told.Horizon + 0.005f) / 0.01f, 0f, 1f);
            told.Beam = gives * ((float)Math.PI * above * Math.Max(WeatherState.SunOnWorld, 0f));
            told.ShadeDepth = MathHelper.Clamp(WeatherState.SkyShade, 0f, 1f);
            told.Ground = LightLand.Gives();
            told.Floor = WeatherState.LatticeFloor * Math.Max(WeatherState.SunGives.X, Math.Max(WeatherState.SunGives.Y, WeatherState.SunGives.Z));
            told.Strength = WeatherState.LatticeStrength;
            told.Bounce = Resolved.Now.BounceLight;
            told.BounceColour = Resolved.Now.BounceColour;
            // (What the two sliders of the mirrors came to when they were multiplied by "Sky light on the world" as it is built in.)
            told.MirrorWater = WeatherState.SkyMirror * 0.0198f;
            told.MirrorDull = WeatherState.SkyMirrorDull * 0.0198f;
            LightDiscs.Fill(told, camera, bare);
        }
    }
}
