using System;
using System.Threading.Tasks;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;
using Vector2 = VRageMath.Vector2;
using Vector3 = VRageMath.Vector3;
using Vector3D = VRageMath.Vector3D;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// The hills in the way of a bolt's light. The weather's own map of the ground has one height for some 700 m of it: a hill that hid a bolt was hardly there. So, once for each bolt that
    /// throws a shadow, the planet is asked how high its ground is at six thousand places in rings round the bolt's foot, closest together towards the camera, and from that it is noted how
    /// high the skyline stands as seen from the light, for each way and distance. A place lies in the shade of a hill if it is lower than the skyline there. That is one reading for a place, where
    /// a walk past the hills was six.
    ///
    /// Worked out on a thread of its own while the bolt is still on its way down (some milliseconds; the planet's heights keep nothing between one question and the next, so any thread may ask).
    /// For four heights on the bright channel, from its lowest part to its highest: the soft edge lies between them. (With the two ends alone it came out much too dark behind a round hill, as
    /// a higher light looks over another part of it.) (Holes dug by hand are not in these heights.)
    /// </summary>
    internal static unsafe partial class BoltShadow
    {
        // Must match BoltShadow.hlsl.
        private const int SkyWays = 96, SkyRings = 64;
        private const double SkyFrom = 15.0, SkyTo = 9000.0, SkyBend = 3.0;

        private sealed class Skyline
        {
            public float Seed;
            public Vector3D Light;
            public Vector3 Up, Toward, Aside;           // at the light: up, level towards the camera, and level across that
            public float Tall;                          // how far the bright part goes up and down from the light
            public Vector4[] High;                      // the slope of the skyline as seen from four heights on it, the lowest first
        }

        private static Task<Skyline> _skyJob;
        private static float _skyAsked, _skyFor;        // the bolt it is being worked out for, and the one whose skyline is in the texture
        private static Skyline _sky;
        private static Texture2D _skyPicture;
        private static ShaderResourceView _skyView;

        /// <summary>For the check: the ground under a place, in the planet's stead.</summary>
        internal static Func<Vector3D, Vector3D> TestGround;
        internal static bool TestSkyReady => _skyFor != 0f && _skyFor == _bolt.Seed;
        internal static double TestSkyTook;

        // Asks for it when another bolt begins, and takes it once it is there. True: that of this bolt is in the texture.
        private static bool SkylineReady(Device device, Vector3D camera)
        {
            if (_skyFor == _bolt.Seed)
                return true;
            if (_skyJob != null && _skyJob.IsCompleted)
            {
                Skyline done = _skyJob.Status == TaskStatus.RanToCompletion ? _skyJob.Result : null;
                _skyJob = null;
                if (done != null && done.Seed == _bolt.Seed)
                {
                    if (_skyPicture == null)
                    {
                        _skyPicture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                        {
                            Width = SkyRings, Height = SkyWays, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0),
                            Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                        }), "BoltShadow.skyline");
                        _skyView = new ShaderResourceView(device, _skyPicture);
                    }

                    _context.UpdateSubresource(done.High, _skyPicture, 0, SkyRings * sizeof(Vector4));
                    _sky = done;
                    _skyFor = done.Seed;
                    return true;
                }
            }

            if (_skyJob == null && _skyAsked != _bolt.Seed)
            {
                Func<Vector3D, Vector3D> ground = TestGround;
                Sandbox.Game.Entities.MyPlanet planet = Planets.Now?.Sky?.Planet;
                Vector3D centre = Planets.Now?.Sky?.Centre ?? Vector3D.Zero;
                if (ground == null && planet != null)
                    ground = at => planet.GetClosestSurfacePointGlobal(ref at);
                if (ground != null)
                {
                    Chosen bolt = _bolt;
                    _skyAsked = bolt.Seed;
                    _skyJob = Task.Run(() => Work(bolt, centre, camera, ground));
                }
            }

            return false;
        }

        private static Skyline Work(Chosen bolt, Vector3D centre, Vector3D camera, Func<Vector3D, Vector3D> ground)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Vector3D up = Vector3D.Normalize(bolt.Light - centre), to = camera - bolt.Light;
            to -= up * Vector3D.Dot(to, up);
            if (to.LengthSquared() < 1.0)
                to = Vector3D.CalculatePerpendicularVector(up);
            to.Normalize();
            Vector3D aside = Vector3D.Cross(up, to), foot = ground(bolt.Light);
            double tall = Math.Max(Vector3D.Dot((Vector3D)bolt.Tall, up), 1.0);
            var line = new Skyline { Seed = bolt.Seed, Light = bolt.Light, Up = (Vector3)up, Toward = (Vector3)to, Aside = (Vector3)aside, Tall = (float)tall, High = new Vector4[SkyWays * SkyRings] };
            for (int w = 0; w < SkyWays; w++)
            {
                // (By the middle of each place of the texture, so that it is read right between two.)
                double turn = Math.PI * Math.Sinh(SkyBend * (2.0 * (w + 0.5) / SkyWays - 1.0)) / Math.Sinh(SkyBend);
                Vector3D way = to * Math.Cos(turn) + aside * Math.Sin(turn);
                var high = new Vector4(-1e4f);
                for (int r = 0; r < SkyRings; r++)
                {
                    Vector3D q = ground(foot + way * (SkyFrom * Math.Pow(SkyTo / SkyFrom, (r + 0.5) / SkyRings))) - bolt.Light;
                    double over = Vector3D.Dot(q, up), off = Math.Max((q - up * over).Length(), 1.0);
                    double one = 1.0 / off, third = tall / 3.0;
                    high = Vector4.Max(high, new Vector4((float)((over + tall) * one), (float)((over + third) * one), (float)((over - third) * one), (float)((over - tall) * one)));
                    line.High[r + SkyRings * w] = high;
                }
            }

            TestSkyTook = watch.Elapsed.TotalMilliseconds;
            return line;
        }

        private static void LetSkyline()
        {
            SharpDX.Utilities.Dispose(ref _skyView);
            SharpDX.Utilities.Dispose(ref _skyPicture);
            _skyFor = _skyAsked = 0f;
            _sky = null;
        }
    }
}
