using System;
using System.Collections.Generic;
using System.Threading;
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
        internal static double TestSkyTook, TestSkyWaited;  // milliseconds: the last one's work, and the longest wait from the asking to the rough one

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
            long asked = System.Diagnostics.Stopwatch.GetTimestamp();
            Later(() =>
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                bolt.Sky = Work(bolt, high, centre, camera, ground, 4, 2);
                TestSkyWaited = Math.Max(TestSkyWaited, (System.Diagnostics.Stopwatch.GetTimestamp() - asked) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                if (watch.Elapsed.TotalMilliseconds < SlowRough || TestGround != null)
                    Later(() =>
                    {
                        bolt.Sky = Work(bolt, high, centre, camera, ground, 1, 1);
                        bolt.Done = true;
                    }, false);
                else
                    bolt.Done = true;
            }, true);
        }

        // One thread of its own for all of this: with the pool's all busy the bolt could blaze before the hills were there, and shine through them; and to begin a thread for each bolt cost the
        // drawing thread more than all the rest. The rough ones come first. After a while without a bolt it ends.
        private static readonly Queue<Action> Rough = new Queue<Action>(), Fine = new Queue<Action>();
        private static bool _alive, _hillsSaid;

        private static void Later(Action what, bool rough)
        {
            lock (Rough)
            {
                (rough ? Rough : Fine).Enqueue(what);
                if (_alive)
                    Monitor.Pulse(Rough);
                else
                {
                    _alive = true;
                    // (Before others: a few milliseconds of work that have to be done before the bolt strikes.)
                    new Thread(Go) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "Weather Surfaces: hills round a bolt" }.Start();
                }
            }
        }

        private static void Go()
        {
            while (true)
            {
                Action what;
                lock (Rough)
                {
                    while (Rough.Count + Fine.Count == 0)
                        if (!Monitor.Wait(Rough, 20000) && Rough.Count + Fine.Count == 0)
                        {
                            _alive = false;
                            return;
                        }

                    what = Rough.Count > 0 ? Rough.Dequeue() : Fine.Dequeue();
                    if (what == null)
                    {
                        // (EndHills. Unless somebody has asked again since.)
                        if (Rough.Count + Fine.Count > 0)
                            continue;
                        _alive = false;
                        return;
                    }
                }

                try
                {
                    what();
                }
                catch (Exception ex)
                {
                    if (!_hillsSaid)
                        Plugin.Log("Shadows of lightning: the hills round a bolt could not be found out, it shines without them. " + ex.Message);
                    _hillsSaid = true;
                }
            }
        }

        // (On unload: what waits is let go, and the thread ends.)
        private static void EndHills()
        {
            lock (Rough)
            {
                Rough.Clear();
                Fine.Clear();
                if (!_alive)
                    return;
                Rough.Enqueue(null);
                Monitor.Pulse(Rough);
            }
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
