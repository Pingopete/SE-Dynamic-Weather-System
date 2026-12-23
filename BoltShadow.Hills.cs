using System;
using System.Collections.Generic;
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
            public bool Rough;                          // the first quick one: an eighth of the questions
            public Vector4[] High;                      // the slope of the skyline as seen from four heights on it, the lowest first
        }

        private static Skyline _sky;
        // (What they are written into, used again: with the owner's lightning several bolts begin each second, and a hundred kilobytes thrown away for each would have the memory swept in play.)
        private static readonly Stack<Vector4[]> Spare = new Stack<Vector4[]>();
        private const double SlowRough = 8.0;           // milliseconds: if the rough one took that long the planet answers slowly, and it has to do
        private static Texture2D _skyPicture;
        private static ShaderResourceView _skyView;

        /// <summary>For the check: the ground under a place, in the planet's stead.</summary>
        internal static Func<Vector3D, Vector3D> TestGround;
        internal static bool TestSkyReady => _sky != null && _sky.Seed == _bolt.Seed;
        internal static bool TestSkyWhole => TestSkyReady && !_sky.Rough;
        internal static double TestSkyTook;

        // Has it worked out for a bolt as soon as that begins, the one that throws no shadow as well: it may have it the next instant.
        private static void Hills(Chosen bolt, Vector3D camera)
        {
            // (Not for one that is too far off to throw a shadow.)
            if (!bolt.Asked && (bolt.Light - camera).LengthSquared() < 9000.0 * 9000.0)
                Begin(bolt, camera);
        }

        private static void Begin(Chosen bolt, Vector3D camera)
        {
            Func<Vector3D, Vector3D> ground = TestGround;
            Sandbox.Game.Entities.MyPlanet planet = Planets.Now?.Sky?.Planet;
            Vector3D centre = Planets.Now?.Sky?.Centre ?? Vector3D.Zero;
            if (ground == null && planet != null)
                ground = at => planet.GetClosestSurfacePointGlobal(ref at);
            if (ground == null)
                return;
            bolt.Asked = true;
            Vector4[] high = Spare.Count > 0 ? Spare.Pop() : new Vector4[SkyWays * SkyRings];
            bolt.High = high;
            // (A thread of its own: with the pool's all busy the bolt could blaze before the hills were there, and shine through them. And a rough one first, for the same reason.)
            Task.Factory.StartNew(() =>
            {
                try
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    bolt.Sky = Work(bolt, high, centre, camera, ground, 4, 2);
                    if (watch.Elapsed.TotalMilliseconds < SlowRough || TestGround != null)
                        bolt.Sky = Work(bolt, high, centre, camera, ground, 1, 1);
                }
                catch (Exception ex)
                {
                    Plugin.Log("Shadows of lightning: the hills round a bolt could not be found out, it shines without them. " + ex.Message);
                }

                bolt.Done = true;
            }, TaskCreationOptions.LongRunning);
        }

        // True: that of the bolt that throws the shadow is in the texture.
        private static bool SkylineReady(Device device)
        {
            Skyline its = _bolt.Sky;
            if (its == null)
                return false;
            if (its == _sky)
                return true;
            if (_skyPicture == null)
            {
                _skyPicture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = SkyRings, Height = SkyWays, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                }), "BoltShadow.skyline");
                _skyView = new ShaderResourceView(device, _skyPicture);
            }

            _context.UpdateSubresource(its.High, _skyPicture, 0, SkyRings * sizeof(Vector4));
            _sky = its;
            return true;
        }

        private static Skyline Work(Chosen bolt, Vector4[] into, Vector3D centre, Vector3D camera, Func<Vector3D, Vector3D> ground, int ways, int rings)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Vector3D up = Vector3D.Normalize(bolt.Light - centre), to = camera - bolt.Light;
            to -= up * Vector3D.Dot(to, up);
            if (to.LengthSquared() < 1.0)
                to = Vector3D.CalculatePerpendicularVector(up);
            to.Normalize();
            Vector3D aside = Vector3D.Cross(up, to), foot = ground(bolt.Light);
            double tall = Math.Max(Vector3D.Dot((Vector3D)bolt.Tall, up), 1.0);
            var line = new Skyline { Seed = bolt.Seed, Rough = ways > 1, Light = bolt.Light, Up = (Vector3)up, Toward = (Vector3)to, Aside = (Vector3)aside, Tall = (float)tall, High = into };
            for (int w = 0; w < SkyWays; w += ways)
            {
                // (By the middle of each place of the texture, so that it is read right between two.)
                double turn = Math.PI * Math.Sinh(SkyBend * (2.0 * (w + 0.5 * ways) / SkyWays - 1.0)) / Math.Sinh(SkyBend);
                Vector3D way = to * Math.Cos(turn) + aside * Math.Sin(turn);
                var high = new Vector4(-1e4f);
                for (int r = 0; r < SkyRings; r += rings)
                {
                    Vector3D q = ground(foot + way * (SkyFrom * Math.Pow(SkyTo / SkyFrom, (r + 0.5 * rings) / SkyRings))) - bolt.Light;
                    double over = Vector3D.Dot(q, up), off = Math.Max((q - up * over).Length(), 1.0);
                    double one = 1.0 / off, third = tall / 3.0;
                    high = Vector4.Max(high, new Vector4((float)((over + tall) * one), (float)((over + third) * one), (float)((over - third) * one), (float)((over - tall) * one)));
                    for (int a = w; a < w + ways; a++)
                        for (int b = r; b < r + rings; b++)
                            line.High[b + SkyRings * a] = high;
                }
            }

            TestSkyTook = watch.Elapsed.TotalMilliseconds;
            return line;
        }

        private static void LetSkyline()
        {
            SharpDX.Utilities.Dispose(ref _skyView);
            SharpDX.Utilities.Dispose(ref _skyPicture);
            _sky = null;
        }

        // The bolt is over: what its skyline was written into is free for the next, if nobody writes there any more. (Under the gate, as everything that reads it.)
        private static void Over(Chosen bolt)
        {
            if (bolt.Done && bolt.High != null && Spare.Count < 6)
                Spare.Push(bolt.High);
            bolt.High = null;
        }
    }
}
