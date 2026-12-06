using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Game.Entity;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// Rain on the helmet visor, in first person.
    ///
    /// The game draws no visor in first person: it switches the helmet's glass and the head off
    /// (the character definition's MaterialsDisabledIn1st), so there is nothing to put water on.
    /// This supplies one: a dome around the eye, every direction of view passing through one spot
    /// on it. It has its own small body of simulated water (DropSim.Visor), worked by the same
    /// rules as the water on windows, with gravity and the air past the player turned into the
    /// view's own frame, so drops run down the visor whichever way the player looks and are
    /// blown across it when they move.
    ///
    /// It is drawn over the finished picture of the world, before the game works out exposure and
    /// bloom, as one pass over the whole view: where there is water, the world is shown through
    /// it bent, as through a lens; where there is mist or frost, blurred or broken up.
    ///
    /// Nothing of the game's is changed: no model, no material, no texture.
    /// </summary>
    internal static unsafe class Visor
    {
        /// <summary>The dome's radius, in the simulation's metres. Sets how large drops are seen and how many are in view: at 0.3 a 3 mm drop is a little over half a degree across.</summary>
        public static float Radius => 0.3f / MathHelper.Clamp(WeatherState.RainVisorScale, 0.55f, 3f);

        /// <summary>Every shader this draws with: its text, its name in the text, and what kind it is.</summary>
        internal static void Shaders(System.Collections.Generic.List<string[]> into)
        {
            foreach (string one in new[] { "VS:vs_5_0", "PS:ps_5_0", "PSGlass:ps_5_0", "PSBlur:ps_5_0", "PSDiff:ps_5_0", "PSFinal:ps_5_0" })
                into.Add(new[] { ShaderSource, one.Split(':')[0], one.Split(':')[1] });
            into.Add(new[] { BakeSource, "PSBake", "ps_5_0" });
        }

        private static float _buffet;

        /// <summary>
        /// The helmet shaken by the air going past it: a very small, quick trembling of the whole
        /// visor against the eye (everything on it together: drops, grime, scratches, frame), in
        /// metres, to add to where the head is in the helmet. It goes by how fast the air is
        /// moving past the wearer: the wind, with its gusts, less the wearer's own speed, so a
        /// strong gust sets it going and so does flying fast through still air; and by how much
        /// air there is. Nothing in a light wind, or with no air.
        /// </summary>
        private static Vector3 Buffet()
        {
            float setting = MathHelper.Clamp(WeatherState.VisorShake, 0f, 4f);
            if (setting <= 0.001f)
                return Vector3.Zero;

            Vector3 past = WeatherState.WindDirection * WeatherState.WindSpeedNow - _velocity;
            float air = MathHelper.Clamp(WeatherState.AirPressure, 0f, 1f);
            float force = MathHelper.Clamp((past.Length() * (float)Math.Sqrt(air) - 9f) / 55f, 0f, 1f);
            force = force * (float)Math.Sqrt(force);
            _buffet += (force - _buffet) * 0.15f;      // comes on and dies away over a few frames, not in a step
            if (_buffet < 0.002f)
                return Vector3.Zero;

            // A few quick shakings of different speeds added up, which never fall into step: across, up and down, and a little in and out.
            double t = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency % 1000.0;
            float swell = 0.65f + 0.35f * (float)Math.Sin(t * 6.2832 * 1.3 + Math.Sin(t * 6.2832 * 0.37) * 2.0);
            float x = (float)(Math.Sin(t * 6.2832 * 17.3) + 0.6 * Math.Sin(t * 6.2832 * 27.1 + 1.3) + 0.4 * Math.Sin(t * 6.2832 * 9.7 + 0.4));
            float y = (float)(Math.Sin(t * 6.2832 * 19.9 + 2.1) + 0.6 * Math.Sin(t * 6.2832 * 23.3 + 0.2) + 0.4 * Math.Sin(t * 6.2832 * 11.9 + 1.9));
            float z = (float)(Math.Sin(t * 6.2832 * 13.7 + 0.9) + 0.5 * Math.Sin(t * 6.2832 * 21.7 + 2.6));
            return new Vector3(x, y, z * 0.4f) * (Radius * 0.004f * setting * _buffet * swell);
        }

        /// <summary>A visor is small and curved and sheds much of what hits it: this share of the rain rate lands on it.</summary>
        private const float RateShare = 0.35f;

        // ---- game thread: is there a visor, is it in the rain, how is the player moving -------------------------------

        private static volatile bool _wanted;       // there is a character out in rain: keep the visor's water going
        private static volatile bool _shown;        // and the visor is down in first person: draw it
        private static volatile float _open = 1f;       // 1 = rain can reach the visor, 0 = something is in its way
        private static Vector3 _velocity;

        /// <summary>How fast whatever carries the camera (the character, or the ship it is seated in) is moving, m/s.</summary>
        public static Vector3 CarrierVelocity => _velocity;
        private static int _tick;
        private static readonly List<MyPhysics.HitInfo> Hits = new List<MyPhysics.HitInfo>();

        /// <summary>For the menu.</summary>
        public static string Status = "Visor: off.";

        // ---- game thread: the head moving inside the helmet -----------------------------------------------------------
        //
        // The helmet rides on the suit and the head rides inside it. When the body is jolted the
        // head lags: land hard and it dips, so the visor seems to rise; pull away and it is left
        // behind a moment. That is one sprung weight here, free to move all three ways, driven by
        //   - every change in the player's velocity (or that of the ship they are seated in), turned
        //     into the view's own frame: the head is pushed the opposite way, as by g-force;
        //   - a knock at each footfall, down and a little forward, with a sway to alternate sides,
        //     at the pace of the gait, no two alike in strength or timing.
        // Where the head is against the helmet is where the eye is inside the visor's dome, so
        // moving forward brings the water nearer (larger), and up, down and sideways shift it.

        private static volatile float _headX, _headY, _headZ;   // the eye's place in the dome, in the view's frame, as a share of its radius
        private static Vector3 _headAt, _headSpeed, _bobVelocity;
        private static float _stride, _strideLength = 1f;
        private static int _gaitRaw = -1;
        private static float _gaitRate, _gaitKick;
        private static bool _leftFoot;
        private static readonly Random BobRandom = new Random(7);

        private static void UpdateBob(MyCharacter character, Vector3 velocity, MatrixD view)
        {
            float strength = MathHelper.Clamp(WeatherState.RainVisorBob, 0f, 2f);
            if (strength <= 0f)
            {
                _headAt = _headSpeed = Vector3.Zero;
                _headX = _headY = _headZ = 0f;
                _bobVelocity = velocity;
                return;
            }

            const float dt = 1f / 60f;
            const float swing = 2f * 3.14159f * 4.5f;   // about four and a half swings a second

            // G-force: the change in velocity this update, in the view's frame. The head is thrown
            // the other way. (A teleport or a respawn is not a jolt.)
            Vector3 change = velocity - _bobVelocity;
            _bobVelocity = velocity;
            float jolt = change.Length();
            if (jolt > 0.02f && jolt < 60f)
            {
                if (jolt > 8f)
                    change *= 8f / jolt;
                _headSpeed -= Vector3.TransformNormal(change, (Matrix)view) * 12f;
            }

            // The gait, looked up afresh only when it changes.
            int raw = (int)character.GetCurrentMovementState();
            if (raw != _gaitRaw)
            {
                _gaitRaw = raw;
                string name = character.GetCurrentMovementState().ToString();
                bool onFoot = name.IndexOf("Fly", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("Fall", StringComparison.OrdinalIgnoreCase) < 0
                    && name.IndexOf("Jump", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("Sit", StringComparison.OrdinalIgnoreCase) < 0
                    && name.IndexOf("Ladder", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("Died", StringComparison.OrdinalIgnoreCase) < 0;
                bool moving = name.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Run", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("Sprint", StringComparison.OrdinalIgnoreCase) >= 0;
                bool sprint = name.IndexOf("Sprint", StringComparison.OrdinalIgnoreCase) >= 0;
                bool run = name.IndexOf("Run", StringComparison.OrdinalIgnoreCase) >= 0;

                // Footfalls a second, and how hard each lands.
                _gaitRate = onFoot && moving ? (sprint ? 3.3f : run ? 2.7f : 1.8f) : 0f;
                _gaitKick = sprint ? 1.0f : run ? 0.75f : 0.45f;
            }

            if (_gaitRate > 0f)
            {
                _stride += _gaitRate * dt / _strideLength;
                if (_stride >= 1f)
                {
                    _stride -= 1f;
                    _strideLength = 0.85f + 0.3f * (float)BobRandom.NextDouble();      // the next comes a little early or late
                    float kick = _gaitKick * (0.6f + 0.8f * (float)BobRandom.NextDouble()) * swing;
                    _leftFoot = !_leftFoot;

                    // Down, a little forward (forward is -z in the view's frame), and towards the foot that landed.
                    _headSpeed += new Vector3((_leftFoot ? -0.3f : 0.3f) * kick, -kick, -0.45f * kick);
                }
            }

            // The sprung weight, dying away within a few swings.
            _headSpeed += (-swing * swing * _headAt - 2f * 0.28f * swing * _headSpeed) * dt;
            _headAt += _headSpeed * dt;
            _headAt = Vector3.Clamp(_headAt, new Vector3(-1.6f), new Vector3(1.6f));

            float reach = 0.05f * strength;
            _headX = _headAt.X * reach;
            _headY = _headAt.Y * reach;
            _headZ = _headAt.Z * reach;
        }

        // Breath on the inside of the visor. Each breath out fogs a patch low on the glass, which
        // clears again in a couple of seconds; working hard (running, sprinting) makes the breaths
        // quicker and heavier, and it takes a while to get one's breath back.
        private static volatile float _fog;
        private static float _exertion, _breath, _fogNow;

        private static void UpdateBreath()
        {
            const float dt = 1f / 60f;
            float working = _gaitRate > 0f ? _gaitKick : 0.05f;
            _exertion += (working - _exertion) * dt / (working > _exertion ? 4f : 12f);

            _breath += (0.24f + 0.5f * _exertion) * dt;
            _breath -= (float)Math.Floor(_breath);
            float out1 = Math.Max(0f, (float)Math.Sin(_breath * 6.2832f));
            _fogNow += out1 * (0.3f + 0.9f * _exertion) * dt * 1.3f - _fogNow * dt / 2.2f;
            _fogNow = MathHelper.Clamp(_fogNow, 0f, 1f);
            // How heavily breath mists the visor. Set by hand, or left to the air: breath
            // condenses on the visor the more readily the damper the air is, so it is slight in
            // dry air, heavy in air near its fill, and heavier again while it rains.
            float strength = MathHelper.Clamp(WeatherState.VisorBreath, 0f, 6f);
            if (WeatherState.VisorBreathAuto)
            {
                bool known = WeatherState.SkyModel && WeatherMap.HereValid;
                float damp = known ? MathHelper.Clamp((WeatherMap.HereDamp - 0.5f) / 0.45f, 0f, 1f) : 0.3f;
                strength = 0.4f + 2.6f * damp * damp + 1.2f * MathHelper.Clamp(WeatherState.StormHere * 3f, 0f, 1f);
            }

            WeatherState.VisorBreathNow = strength;
            _fog = _fogNow * strength;
        }

        public static void UpdateGame()
        {
            try
            {
                MySession session = MySession.Static;
                var camera = MySector.MainCamera;
                MyCharacter character = session?.LocalCharacter;
                if (!WeatherState.RainVisor || camera == null || character == null)
                {
                    _wanted = false;
                    _shown = false;
                    Status = WeatherState.RainVisor ? "Visor: no character." : "Visor: off.";
                    return;
                }

                bool helmet = character.OxygenComponent != null && character.OxygenComponent.HelmetEnabled;
                var controller = session.CameraController;
                bool firstPerson = controller is MyEntity && controller.IsInFirstPersonView;
                // The water is kept going whether or not the visor is in view, so lowering it (or coming
                // back from third person) shows it as wet as it would be, not starting dry.
                // The visor itself (its frame, grime, glare, breath) shows whenever it is down, rain or not.
                _wanted = WeatherState.Type == WeatherState.TypeRain;
                _shown = helmet && firstPerson;

                MyEntity carried = (session.ControlledEntity?.Entity as MyEntity)?.GetTopMostParent() ?? character;
                _velocity = carried.Physics != null ? carried.Physics.LinearVelocity : Vector3.Zero;
                UpdateBob(character, _velocity, camera.ViewMatrix);
                UpdateBreath();

                // Can the rain reach the visor? Look back along the way the rain is coming, a few times
                // a second. Anything solid within 40 m (a roof, the canopy of the cockpit the player is
                // seated in, a cave) keeps it off.
                if (++_tick % 12 == 0)
                {
                    Vector3 fall = WeatherState.Air - WeatherState.Up * Math.Max(WeatherState.FallSpeedNow, 0.5f);
                    Vector3D from = camera.Position + (Vector3D)WeatherState.Up * 0.2;
                    Vector3D to = from - Vector3D.Normalize((Vector3D)fall) * 40.0;
                    Hits.Clear();
                    MyPhysics.CastRay(from, to, Hits, 0);
                    bool blocked = false;
                    foreach (MyPhysics.HitInfo hit in Hits)
                    {
                        if (!(hit.HkHitInfo.GetHitEntity() is MyCharacter))
                        {
                            blocked = true;
                            break;
                        }
                    }

                    _open = blocked ? 0f : 1f;
                }

Status = !helmet ? "Visor: helmet is open; " + DropSim.Visor.DropCount + " drops kept." : !firstPerson ? "Visor: not in first person; " + DropSim.Visor.DropCount + " drops kept." : _open < 0.5f ? "Visor: down, under cover; " + DropSim.Visor.DropCount + " drops."
                    : "Visor: down, in the rain; " + DropSim.Visor.DropCount + " drops, " + DropSim.Visor.MovingCount + " moving.";
            }
            catch (Exception ex)
            {
                _wanted = false;
                Status = "Visor: stopped (" + ex.Message + ").";
            }
        }

        // ---- render thread: the water ---------------------------------------------------------------------------------

        private static Func<Matrix> _view, _projection;
        private static Scene.SurfaceMap[] _dome;
        private static float _domeRadius;
        private static long _generation = 1000;
        private static bool _running, _draw;
        private static float _exposure, _mist, _frost;
        private static Vector3 _easedAir, _easedFall;
        private static bool _failed;

        /// <summary>Once a frame, before anything is drawn. `level` is how hard it is raining (eased), `frost` how much frost has built up.</summary>
        public static void Step(Device device, float seconds, float level, float frost)
        {
            _draw = false;
            if (_failed || device == null || _view == null)
                return;

            try
            {
                if (!_wanted)
                {
                    // No rain any more: next time it starts dry. The visor itself is still drawn.
                    if (_running)
                    {
                        _running = false;
                        _generation++;
                        _exposure = 0f;
                    }

                    _mist = _frost = 0f;
                    UpdateGrime(seconds, 0f, false);
                    _draw = _shown;
                    return;
                }

                _running = true;
                _exposure += MathHelper.Clamp(_open - _exposure, -seconds / 0.4f, seconds / 0.4f);

                Matrix view = _view();
                Vector3 up = Vector3.TransformNormal(WeatherState.Up, view);
                Vector3 air = Vector3.TransformNormal((WeatherState.Air - _velocity) * WeatherState.AirScale, view);
                _easedAir += (air - _easedAir) * Math.Min(1f, seconds / 0.25f);

                // Which way the rain is travelling past the visor: the wind and the fall together,
                // less the player's own movement. Rain lands on each part of the dome by its angle
                // to this, exactly as on a window: facing into it gets all of it, turned away
                // gets only the fine spray.
                Vector3 fall = Vector3.TransformNormal(WeatherState.Air - WeatherState.Up * Math.Max(WeatherState.FallSpeedNow, 0.5f) - _velocity, view);
                _easedFall += (fall - _easedFall) * Math.Min(1f, seconds / 0.25f);

                if (_dome == null || _domeRadius != Radius)
                    _dome = new[] { BuildDome() };
                _dome[0].Grid = _generation;

                float strength = MathHelper.Clamp(WeatherState.RainVisorAmount, 0f, 5f);
                float rain = level * _exposure * Math.Min(strength, 1f);
                var input = new DropSim.Inputs
                {
                    Grid = _generation,
                    Camera = Vector3.Zero,
                    Up = up,
                    Air = _easedAir,
                    Seconds = seconds,
                    Level = rain,
                    Amount = WeatherState.RainDropAmountNow * RateShare * strength,
                    Size = WeatherState.RainDropSize,
                    Wander = WeatherState.RainWander,
                    Vary = WeatherState.RainVary,
                    Spread = WeatherState.RainSpread,
                    SmallGrip = WeatherState.RainSmallGrip,
                    Jag = WeatherState.RainJag,
                    Surfaces = _dome,
                    WipeSeconds = WeatherState.RainFrostSeconds,
                    Fall = _easedFall,
                    Lee = WeatherState.RainLee,
                    Slip = 1f / Math.Max(WeatherState.RainFriction, 0.1f),
                };

                _mist = MathHelper.Clamp(WeatherState.RainMist, 0f, 1f) * ShelterFeed.MistBuilt * MathHelper.Clamp(rain * 3f, 0f, 1f) * (0.6f + 0.4f * MathHelper.Clamp(rain, 0f, 1f));
                _frost = MathHelper.Clamp(WeatherState.RainFrost * frost, 0f, 1f) * _exposure * Math.Min(strength, 1f);
                bool water = DropSim.Step(DropSim.Visor, device, ref input);
                UpdateGrime(seconds, rain, water);
                _draw = _shown;
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Visor rain stopped: " + ex);
            }
        }

        // ---- render thread: grime ----------------------------------------------------------------------------------------
        //
        // Dust and smears on the outside of the visor. How much there is at each spot is kept in a
        // small grid over the dome: it settles slowly all the time, a running drop takes it off
        // where it passes, and steady rain washes it down to a thin film. The fine look of it (the
        // specks and smears) is drawn by the shader; this is only how much is left where.

        /// <summary>The grime grid covers this many metres of the dome's map each way. Must match the shader.</summary>
        private const float GrimeSpan = 1.2f;
        private const int GrimeSide = 256;
        private static readonly float[] GrimeAt = NewGrime();
        private static readonly byte[] GrimeBytes = new byte[GrimeSide * GrimeSide];

        private static float[] NewGrime()
        {
            var grid = new float[GrimeSide * GrimeSide];
            for (int i = 0; i < grid.Length; i++)
                grid[i] = 0.6f;
            return grid;
        }

        private static void UpdateGrime(float seconds, float rain, bool water)
        {
            if (seconds <= 0f)
                return;

            // Settles in about three minutes; rain washes it, down to a third, in under a minute.
            float settle = seconds / 180f;
            float wash = seconds * MathHelper.Clamp(rain, 0f, 1f) / 45f;
            float[] grid = GrimeAt;
            for (int i = 0; i < grid.Length; i++)
            {
                float g = grid[i] + settle;
                if (g > 0.33f)
                    g = Math.Max(0.33f, g - wash);
                grid[i] = g > 1f ? 1f : g;
            }

            if (!water)
                return;

            // A running drop takes the grime off where it passes.
            DropSim.Plane plane = DropSim.Visor.Planes[2];
            if (plane == null)
                return;

            float toCell = GrimeSide / GrimeSpan;
            for (int n = 0; n < plane.MovingCount; n++)
            {
                float x = plane.Moving[n].X, y = plane.Moving[n].Y, r = plane.Moving[n].R * 1.6f;
                int x0 = (int)Math.Floor((x - r) * toCell + GrimeSide * 0.5f), x1 = (int)Math.Floor((x + r) * toCell + GrimeSide * 0.5f);
                int y0 = (int)Math.Floor((y - r) * toCell + GrimeSide * 0.5f), y1 = (int)Math.Floor((y + r) * toCell + GrimeSide * 0.5f);
                for (int cy = Math.Max(y0, 0); cy <= y1 && cy < GrimeSide; cy++)
                for (int cx = Math.Max(x0, 0); cx <= x1 && cx < GrimeSide; cx++)
                {
                    int at = cx + cy * GrimeSide;
                    if (grid[at] > 0.04f)
                        grid[at] = 0.04f;
                }
            }
        }

        // Which way the dome faces at each spot of its map. The map is the dome seen straight on
        // (x to the right, y up, the eye at the middle); the dome curves away from the eye towards
        // its rim. The simulation runs each drop along the part of gravity and of the wind that
        // lies in the surface there, so drops run down around the curve.
        private static Scene.SurfaceMap BuildDome()
        {
            const int n = 128;
            float radius = Radius;
            _domeRadius = radius;
            float period = DropSim.Visor.Period;
            float cell = period / n;
            var normals = new Vector3[n * n];
            for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                float x = (i + 0.5f) * cell, y = (j + 0.5f) * cell;
                if (x > period * 0.5f) x -= period;
                if (y > period * 0.5f) y -= period;
                float rr = x * x + y * y;
                float limit = radius * radius * 0.92f;
                if (rr > limit)
                {
                    float shrink = (float)Math.Sqrt(limit / rr);
                    x *= shrink;
                    y *= shrink;
                    rr = limit;
                }

                normals[i + j * n] = Vector3.Normalize(new Vector3(x, y, -(float)Math.Sqrt(radius * radius - rr)));
            }

            return new Scene.SurfaceMap { Grid = 0, N = n, Cell = cell, Normals = new[] { null, null, normals } };
        }

        // ---- render thread: the picture -------------------------------------------------------------------------------

        private const string ShaderSource = @"
cbuffer Visor : register(b0)
{
    float4 lens;    // xy = tangent of half the field of view across and up, z = dome radius, w = metres the map repeats over
    float4 look;    // x = one map pixel in map coordinates, y = metres per map pixel, z = how far water bends the view, w = mist
    float4 more;    // x = frost, y = which slice of the maps, z = 1 when the picture of the world has coarser copies to read, w = 1 when a picture of lens dirt is in use
    float4 head;    // xyz = where the eye is inside the dome, in the view's frame, metres (the head shifting in the helmet)
    float4 dirt;    // x = grime, y = scratches, z = breath fog now, w = how strongly the visor's own frame and tint show
    float4 focus;   // x = how far out of focus the visor is (0 = sharp); y, z = how far frost and mist have built up in full rain w = how much of the visor breath mists: 0 only in front of the mouth, 1 all of it
    float4 misc;    // x = seconds, for slow drift; y = which coarser copy of the wear suits this screen; z = metres one copy of the wear covers; w = colour fringing
    float4 fall;    // xyz = which way the rain is travelling past the visor, in the view's frame (zero: evenly), w = the share that gets round as spray
};

Texture2D<float4> Scene : register(t0);
Texture2DArray<float4> Water : register(t1);
Texture2D<float> Grime : register(t2);
Texture2D<float4> Dirt : register(t4);     // a picture of lens dirt chosen in the menu, if any (more.w)
SamplerState Mirrored : register(s2);
Texture2D<float4> Light : register(t5);    // the world, lightly blurred
Texture2D<float4> Wide : register(t6);     // the world, heavily blurred
Texture2D<float4> Diff : register(t7);     // what the water added to the picture, blurred (when out of focus)
Texture2D<float4> World : register(t8);    // the world as it was before the visor

cbuffer Blur : register(b1)
{
    float4 blurStep;    // xy = from one look to the next, z = which coarser copy to read
};

// A Gaussian, nine looks along one direction. Done across and then down, it is a true blur.
static const float GAUSS[5] = { 0.2270270, 0.1945946, 0.1216216, 0.0540541, 0.0162162 };
Texture2D<float4> Worn : register(t3);     // the visor's wear, made once (BakeSource): r = grime, g = scratch, ba = which way a scratch throws light
SamplerState Clamped : register(s0);
SamplerState Wrapped : register(s1);

struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

VOut VS(uint id : SV_VertexID)
{
    VOut o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

float Noise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
}

// The visor bends the whole view a little towards its edge.
float2 Bent(float2 uv)
{
    float2 fromMiddle = (uv - 0.5) * 2.0;
    return uv - fromMiddle * (0.012 * saturate(dirt.w) * dot(fromMiddle, fromMiddle));
}

// Colour fringing: the visor bends red, green and blue by slightly different amounts, more towards
// its edge, so edges of things split into colours there. How far red and blue are moved apart.
float2 Fringe(float2 uv)
{
    float2 fromMiddle = (uv - 0.5) * 2.0;
    return fromMiddle * (0.004 * misc.w * (0.25 + dot(fromMiddle, fromMiddle)));
}

// The visor itself: a faint cool tint, and its frame dark around the edge of the view. The frame
// is on the helmet, so it shifts against the eye as the head moves.
float3 Framed(float3 color, float2 fromMiddle)
{
    float2 inFrame = fromMiddle - head.xy / max(lens.z, 1e-3) * 0.6;
    float rim = pow(pow(abs(inFrame.x), 4.0) + pow(abs(inFrame.y) * 1.04, 4.0), 0.25);
    float shade = smoothstep(0.72, 1.02, rim);
    float shows = saturate(dirt.w);
    color *= lerp(float3(1, 1, 1), float3(0.90, 0.93, 0.97), shows);
    return color * (1.0 - shows * (0.55 * shade * shade + 0.45 * smoothstep(0.97, 1.08, rim)));
}

// What the visor took away at a spot, held to a limit. Where a drop sits over a lamp it shows
// something else there, so the difference is the whole brightness of the lamp, taken away; and a
// lamp is many times brighter than anything else in view. Blurred, that spread a dark patch round
// every bright light. A blurred drop cannot hide a lamp, so no more is taken away than about the
// brightness of the view at large.
float3 Added(float2 uv)
{
    float3 added = Scene.SampleLevel(Clamped, uv, blurStep.z).rgb - World.SampleLevel(Clamped, uv, blurStep.z).rgb;
    float3 limit = World.SampleLevel(Clamped, uv, 8.5).rgb * 1.2 + 0.002;
    return max(added, -limit);
}

float4 PSBlur(VOut i) : SV_Target
{
    float3 sum = Scene.SampleLevel(Clamped, i.uv, blurStep.z).rgb * GAUSS[0];
    for (int k = 1; k < 5; k++)
        sum += (Scene.SampleLevel(Clamped, i.uv + blurStep.xy * k, blurStep.z).rgb + Scene.SampleLevel(Clamped, i.uv - blurStep.xy * k, blurStep.z).rgb) * GAUSS[k];
    return float4(sum, 1.0);
}

// The same, of the difference between two pictures: what the water added to the world.
float4 PSDiff(VOut i) : SV_Target
{
    float3 sum = Added(i.uv) * GAUSS[0];
    for (int k = 1; k < 5; k++)
        sum += (Added(i.uv + blurStep.xy * k) + Added(i.uv - blurStep.xy * k)) * GAUSS[k];

    return float4(sum, 1.0);
}

float4 PS(VOut i) : SV_Target
{
    // Where this pixel's line of sight passes through the dome, on the dome's map.
    float3 dir = normalize(float3((i.uv.x * 2.0 - 1.0) * lens.x, (1.0 - i.uv.y * 2.0) * lens.y, -1.0));
    // The eye is not always at the dome's middle: follow the line of sight from where it is to the dome.
    float along = dot(head.xyz, dir);
    float3 onDome = head.xyz + dir * (-along + sqrt(max(along * along - dot(head.xyz, head.xyz) + lens.z * lens.z, 0.0)));
    float2 p = onDome.xy;
    float2 uv = p / lens.w;

    float4 here = Water.SampleLevel(Wrapped, float3(uv, more.y), 0);
    float4 alongU = Water.SampleLevel(Wrapped, float3(uv + float2(look.x, 0), more.y), 0);
    float4 alongV = Water.SampleLevel(Wrapped, float3(uv + float2(0, look.x), more.y), 0);

    // Red is the moving drops, alpha the sitting ones, blue the trails, green where a drop has lately wiped.
    float grip = lerp(0.03, 0.14, Noise(p * 450.0));
    float fromDrops = smoothstep(0.02, 0.07, max(here.r, here.a));
    float fromTrail = smoothstep(grip, grip + 0.05, here.b);
    float water = max(fromDrops, fromTrail);

    float height = max(max(here.r, here.b), here.a);
    float2 rise = float2(max(max(alongU.r, alongU.b), alongU.a) - height, max(max(alongV.r, alongV.b), alongV.a) - height) / look.y;

    // Mist and frost gather with the water that reaches each part of the visor: most where the
    // rain falls square on it, a share where only spray gets round (the same sum as DropSim.Exposure;
    // the dome faces outwards along the line of sight).
    //
    // They gather at the rate the rain reaches each part: a part that takes a share of the rain is
    // where a part in full rain would be after the same share of the time (see WS_Rain in the
    // overlay shader, which does the same for windows). A wiped path fills in again at that rate too.
    float hazeMist = 1.0, hazeFrost = 1.0, share = 1.0;
    if (dot(fall.xyz, fall.xyz) > 1e-4)
    {
        float facing = -dot(dir, fall.xyz);
        float fallsOn = max(facing, 0.0);
        share = max(saturate(fallsOn + fall.w * (0.35 + 0.325 * (facing + 1.0)) * (1.0 - fallsOn)), 0.02);
        hazeFrost = saturate((1.0 - pow(1.0 - saturate(focus.y), share)) / max(focus.y, 1e-3));
        hazeMist = saturate((1.0 - pow(1.0 - saturate(focus.z), share)) / max(focus.z, 1e-3));
    }

    // Breath fogs a patch low on the visor at each breath out. It is part of the same mist as the
    // rain's (strictly it is on the inside and the rain's on the outside, but as one layer the
    // drops cut clear paths through it, which is the look wanted).
    //
    // How much of the visor it reaches is set (focus.w): at nothing, only that patch in front of
    // the mouth; higher, the patch spreads up and out from there; at 1, the whole visor.
    float2 low = (p - float2(0.0, -0.62 * lens.z)) / (lens.z * float2(0.78, 0.52) * (1.0 + 4.0 * focus.w));
    float patch = saturate(1.0 - dot(low, low));
    float reaches = lerp(patch * patch, 1.0, smoothstep(0.55, 1.0, focus.w));
    float breath = dirt.z * reaches * (0.7 + 0.6 * Noise(p * 30.0 + misc.x * 0.2));

    float clear = 1.0 - max(pow(saturate(here.g), share), water);
    float mist = saturate(look.w * hazeMist + breath) * clear;
    float frost = more.x * clear * hazeFrost;
    float cover = saturate(max(water, max(mist, frost * 0.7)));

    // (The slight bending of the whole view towards the visor's edge, and the colour fringing, are
    // not done here. They move the whole picture, so as part of what the visor added they put a
    // blurred light or dark edge round everything near the rim of the view. They go on last.)
    float2 at = i.uv;

    // A drop is a small lens: the world is seen through it from a little to one side, further the
    // steeper its surface. Frost breaks the view up finely.
    float2 bend = float2(rise.x * lens.y / lens.x, -rise.y) * (0.00006 * look.z * water);
    bend += (float2(Noise(p * 2600.0), Noise(p * 2600.0 + 37.0)) - 0.5) * (0.006 * frost * look.z);
    float size = length(bend);
    bend *= min(1.0, 0.45 / max(size, 1e-5));

    // The further a drop reaches for its view, the more of the world is squeezed into it, so it is
    // read from a coarser copy of the picture: otherwise a thin bright thing (a welder's flame, a
    // lamp) falls between the pixels read and never shows.
    float reach = length(bend);
    // Colour fringing: the visor bends red, green and blue by slightly different amounts, more
    // towards its edge, so edges of things split into colours there.
    float soften = min(reach * 60.0, 3.0);
    float3 color = Scene.SampleLevel(Clamped, at + bend, soften).rgb;
    color *= lerp(1.0, 0.82, saturate(length(rise) * 0.0012) * water);

    // Glints. A real drop holds a tiny picture of everything in front of it, and a bright light in
    // that picture is a spark far brighter than the drop. So: how much brighter is the world
    // around the spot this drop looks at than the world at large there? That much is added.
    //
    // The more a drop bends the view, the more of the world it squeezes into itself: at a bend of
    // `look.z` roughly (1 + 2 * look.z) times as much each way. A lamp or a flame in that picture
    // is then that much smaller, and read from a copy coarse enough not to miss it, it is that
    // much fainter, where in a real drop it stays as bright and only shrinks. So the excess is
    // read at the matching coarseness and given back the brightness the squeezing took. (Without
    // this, a thin flame faded out of the drops as the bend was turned up.)
    [branch]
    if (water > 0.01 && reach > 0.002)
    {
        float squeeze = 1.0 + 2.0 * look.z;
        float coarse = clamp(log2(squeeze) + 0.5, 1.5, 6.0);
        float3 lit = Scene.SampleLevel(Clamped, at + bend, coarse).rgb;
        float3 wide = Scene.SampleLevel(Clamped, at + bend, 8.0).rgb;
        float3 spark = max(lit - wide * 1.5, 0.0);
        color += spark * (0.8 * squeeze * more.z * water * saturate(reach * 80.0));
    }

    // Mist (and breath): the world seen blurred, lightly through thin mist and heavily through
    // thick, a little dimmer and a little milky. The blurred copies are true Gaussian blurs made
    // once a frame, so this is smooth however thick it gets.
    [branch]
    if (mist > 0.01)
    {
        float3 light = Light.SampleLevel(Clamped, at + bend, 0).rgb;
        float3 heavy = Wide.SampleLevel(Clamped, at + bend, 0).rgb;
        float3 soft = lerp(light, heavy, saturate(mist * 1.6 - 0.3));
        soft = soft * 0.93 + dot(heavy, float3(0.3, 0.5, 0.2)) * 0.07 * saturate(mist);
        color = lerp(color, soft, saturate(mist * 1.25 * (1.0 - water)));
    }

    // Everything here is the water on the visor; where there is none, the world as it is. The
    // visor's own glass (grime, scratches, frame) is drawn over this afterwards, in PSGlass, from a
    // fresh copy of the picture that has this water in it: so a drop holding a bright light is
    // itself a bright thing for the grime and the scratches around it to catch.
    float3 world = Scene.SampleLevel(Clamped, at, 0).rgb;
    color = lerp(world, color, cover);
    return float4(color, 1.0);
}

// The second pass: the visor's own glass. `Scene` here is the picture with the water already on it.
float4 PSGlass(VOut i) : SV_Target
{
    float3 dir = normalize(float3((i.uv.x * 2.0 - 1.0) * lens.x, (1.0 - i.uv.y * 2.0) * lens.y, -1.0));
    float along = dot(head.xyz, dir);
    float3 onDome = head.xyz + dir * (-along + sqrt(max(along * along - dot(head.xyz, head.xyz) + lens.z * lens.z, 0.0)));
    float2 p = onDome.xy;
    float2 fromMiddle = (i.uv - 0.5) * 2.0;

    // In focus, this is the last pass, so the bending of the view towards the edge and the colour
    // fringing are done here; out of focus they are done in PSFinal.
    bool last = focus.x <= 0.001;
    float2 at = last ? Bent(i.uv) : i.uv;
    float2 fringe = last ? Fringe(i.uv) : float2(0, 0);

    float coarse = more.z;
    float3 color = float3(Scene.SampleLevel(Clamped, at + fringe, 0).r, Scene.SampleLevel(Clamped, at, 0).g, Scene.SampleLevel(Clamped, at - fringe, 0).b);

    float3 whole = Scene.SampleLevel(Clamped, at, 8.5).rgb;     // how bright the view is at large
    float2 round = float2(lens.y / lens.x, 1.0);                // a circle in the picture's coordinates

    // ---- grime: dust on the outside. How much is left at this spot comes from the plugin
    // (settling, washed by rain, wiped by running drops). What it looks like comes from a picture
    // of lens dirt chosen in the menu, laid over the dome (half a metre of it wide, mirrored beyond
    // that), its brightness taken as how thick the dirt is and its colour kept; or, with none
    // chosen, from the built-in pattern.
    float kept = Grime.SampleLevel(Clamped, p / 1.2 + 0.5, 0);
    float2 wearAt = p / misc.z;
    float4 worn = Worn.SampleLevel(Wrapped, wearAt, misc.y);
    float thick = worn.r * 1.6;
    float3 tint = float3(1, 1, 1);
    if (more.w > 0.5)
    {
        float3 picture = Dirt.SampleLevel(Mirrored, p / float2(0.50, 0.28125) + 0.5, misc.y).rgb;
        float bright = dot(picture, float3(0.3, 0.5, 0.2));
        thick = saturate((bright - 0.05) * 2.6);
        tint = clamp(picture / max(bright, 0.04), 0.5, 1.9);
    }

    float grime = saturate(dirt.x * kept * thick);

    // Grime does not blur the view. It catches light: a bright point right here or close by (a
    // drop with a lamp in it, a lamp itself) blooms on the dust around it, in the dust's own shape
    // and colour. Gathered at three widths from rings of looks, so it is round and soft, and it
    // reaches only a little way: it is a bloom round each bright point, not a flare across the view.
    [branch]
    if (grime > 0.01 && coarse > 0.5)
    {
        float3 bloom = float3(0, 0, 0);
        for (int g = 0; g < 6; g++)
        {
            float a = g * 1.0472 + 0.3;
            float2 way = float2(cos(a), sin(a)) * round;
            bloom += max(Scene.SampleLevel(Clamped, at + way * 0.0035, 1.5).rgb - whole * 1.6, 0.0) * 0.45
                   + max(Scene.SampleLevel(Clamped, at + way * 0.0090, 2.5).rgb - whole * 1.6, 0.0) * 0.33
                   + max(Scene.SampleLevel(Clamped, at + way * 0.0200, 3.5).rgb - whole * 1.6, 0.0) * 0.22;
        }

        color = color * (1.0 - 0.08 * grime) + (bloom * (0.37 * grime) + whole * (0.03 * grime)) * tint;
    }

    // ---- scratches: fine lines in the visor, running every way. A scratch throws light sideways,
    // across itself, so each is lit by whatever bright lies across it: around a lamp, or a drop
    // with a lamp in it, the scratches that run round it light up, as arcs.
    [branch]
    if (dirt.y > 0.001 && coarse > 0.5)
    {
        // The scratches are read at their finest: a coarser copy would average their directions away.
        float4 fine = Worn.SampleLevel(Wrapped, wearAt, min(misc.y, 1.0));
        float mark = fine.g;
        float3 caught = float3(0, 0, 0);

        [branch]
        if (mark > 0.02)
        {
            float2 across = normalize(fine.ba * 2.0 - 1.0 + 1e-4);
            float2 sideways = float2(across.x * round.x, -across.y);
            for (int n = 1; n <= 3; n++)
            {
                float far = 0.015 * n * n;
                caught += (max(Scene.SampleLevel(Clamped, at + sideways * far, 2.5).rgb - whole * 1.6, 0.0)
                         + max(Scene.SampleLevel(Clamped, at - sideways * far, 2.5).rgb - whole * 1.6, 0.0)) / n;
            }

            caught *= mark;
        }

        color += caught * (0.5 * dirt.y);
    }

    // The frame goes on last of all: here when the visor is in focus, in PSFinal when it is not.
    if (focus.x <= 0.001)
        color = Framed(color, fromMiddle);

    return float4(color, 1.0);
}

// The last pass, when the visor is out of focus. The eye is set on the world, far off, so
// everything on the visor (water, grime, scratches) is blurred and the world is not: this is the
// world as it was, plus what the visor added to it, blurred. Then the frame.
float4 PSFinal(VOut i) : SV_Target
{
    float2 at = Bent(i.uv);
    float2 fringe = Fringe(i.uv);
    float3 color = max(float3(
        World.SampleLevel(Clamped, at + fringe, 0).r + Diff.SampleLevel(Clamped, at + fringe, 0).r,
        World.SampleLevel(Clamped, at, 0).g + Diff.SampleLevel(Clamped, at, 0).g,
        World.SampleLevel(Clamped, at - fringe, 0).b + Diff.SampleLevel(Clamped, at - fringe, 0).b), 0.0);
    return float4(Framed(color, (i.uv - 0.5) * 2.0), 1.0);
}";

        /// <summary>One copy of the visor's wear covers this many metres of the dome's map, then repeats.</summary>
        private const float WearSpan = 0.4f;
        private const int WearSide = 2048;

        // The visor's wear, drawn once into a picture when the visor is first shown and read from
        // there every frame after: far too much to work out per pixel per frame, and this way it
        // can be dense and fine at no running cost.
        //   red    grime: soft translucent discs in many sizes, from wide faint ones to pin-point
        //          specks (old dried drops and dust, out of focus this close to the eye), and smudged
        //          patches with a fine ridged grain, like the print of a glove
        //   green  micro-scratches: fine lines in twenty directions, most faint, a few deep and long,
        //          together a near-continuous film
        //   blue, alpha   which way the scratch at this spot throws light (across itself)
        private const string BakeSource = @"
struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

// The picture repeats, so everything in the grime is made to repeat with it: `n` cells across.
float HashW(float2 c, float n) { return Hash(c - n * floor(c / n)); }

float NoiseP(float2 t, float n)
{
    float2 g = t * n;
    float2 i = floor(g), f = frac(g);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(HashW(i, n), HashW(i + float2(1, 0), n), f.x), lerp(HashW(i + float2(0, 1), n), HashW(i + float2(1, 1), n), f.x), f.y);
}

float Noise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
}

// Soft discs: `n` cells across the picture, a disc in `chance` of them, each placed, sized and
// weighted at random; `rim` is how much of a disc is its edge and not its fill.
float Discs(float2 t, float n, float chance, float small, float large, float rim, float seed)
{
    float2 g = t * n;
    float2 cell = floor(g);
    float sum = 0.0;
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
    {
        float2 c = cell + float2(x, y);
        float2 w = c - n * floor(c / n) + seed;
        if (Hash(w + 9.7) < chance)
        {
            float2 middle = c + 0.5 + (float2(Hash(w), Hash(w + 17.3)) - 0.5) * 0.9;
            float d = length(g - middle) / lerp(small, large, Hash(w + 5.1));
            float weight = 0.35 + 0.65 * Hash(w + 3.3);
            sum += weight * ((1.0 - rim) * smoothstep(1.0, 0.72, d) + rim * smoothstep(0.2, 0.0, abs(d - 0.9)));
        }
    }

    return sum;
}

// Straight scratches all running one way. `a` is the place across them and `along` the place
// along. There are `perUnit` lanes across the picture; a lane is cut into lengths, `lengths` of
// them along it, and a scratch lies in `chance` of those, `width` of a lane wide, tapering at its
// ends, of a depth of its own (most of them shallow).
float Lines(float a, float along, float perUnit, float lengths, float width, float chance, float seed)
{
    float u = a * perUnit;
    float lane = floor(u);
    float v = along * lengths + Hash(float2(lane, seed)) * 7.0;
    float piece = floor(v);
    float2 id = float2(lane + seed, piece);
    float there = step(Hash(id + 3.1), chance);
    float depth = Hash(id + 8.4);
    float ends = smoothstep(0.0, 0.12, frac(v)) * smoothstep(1.0, 0.88, frac(v));
    float stroke = smoothstep(width * 0.5, width * 0.15, abs(frac(u) - 0.5));
    return there * stroke * ends * (0.12 + 0.88 * depth * depth);
}

// Where the swirls are in the picture, and how far each reaches.
static const float3 SWIRLS[10] =
{
    float3(0.18, 0.22, 0.10), float3(0.62, 0.15, 0.14), float3(0.85, 0.48, 0.09), float3(0.40, 0.55, 0.16), float3(0.12, 0.74, 0.12),
    float3(0.70, 0.80, 0.11), float3(0.50, 0.92, 0.08), float3(0.93, 0.88, 0.10), float3(0.30, 0.36, 0.07), float3(0.77, 0.33, 0.07)
};

// The grooves: the middle of each one's circle (often outside the picture, so the curve is gentle),
// the circle's radius, and whereabouts round it the groove lies.
static const float4 GROOVES[10] =
{
    float4(-0.35, 0.30, 0.80, 0.10), float4(0.50, 1.60, 1.05, -1.50), float4(1.45, 0.70, 0.95, 3.00), float4(0.30, -0.55, 0.90, 1.45), float4(0.60, 0.45, 0.30, 2.20),
    float4(0.25, 0.70, 0.22, -0.60), float4(1.20, -0.30, 1.10, 2.40), float4(-0.60, 0.90, 1.00, -0.35), float4(0.75, 0.20, 0.18, 0.90), float4(0.45, 0.50, 0.42, -2.40)
};

static const float2 RUNS[20] =
{
    float2(7, 2), float2(5, 1), float2(3, 1), float2(2, 1), float2(3, 2), float2(1, 1), float2(2, 3), float2(1, 2), float2(1, 3), float2(1, 5),
    float2(-2, 7), float2(-1, 5), float2(-1, 3), float2(-1, 2), float2(-2, 3), float2(-1, 1), float2(-3, 2), float2(-2, 1), float2(-3, 1), float2(-5, 1)
};

float4 PSBake(VOut i) : SV_Target
{
    float2 t = i.uv;

    // Grime, from wide and faint to pin-point.
    float grime = 0.28 * Discs(t, 10.0, 0.55, 0.25, 0.50, 0.25, 0.0)
                + 0.28 * Discs(t, 22.0, 0.50, 0.20, 0.48, 0.30, 31.0)
                + 0.30 * Discs(t, 48.0, 0.45, 0.18, 0.45, 0.30, 57.0)
                + 0.38 * Discs(t, 110.0, 0.40, 0.15, 0.40, 0.20, 83.0)
                + 0.85 * Discs(t, 330.0, 0.30, 0.10, 0.28, 0.0, 101.0)
                + 1.00 * Discs(t, 700.0, 0.12, 0.12, 0.30, 0.0, 131.0);

    // Smudged patches with a fine ridged grain, and a thin uneven film over everything.
    float patches = smoothstep(0.5, 0.8, NoiseP(t, 3.0) * 0.6 + NoiseP(t, 7.0) * 0.5);
    float turn = NoiseP(t, 2.0) * 6.2832;
    float ridge = 0.5 + 0.5 * sin(dot(t, float2(cos(turn), sin(turn))) * 6.2832 * 170.0 + NoiseP(t, 9.0) * 9.0);
    grime += patches * (0.16 + 0.30 * ridge * NoiseP(t, 90.0));
    grime += 0.10 * NoiseP(t, 5.0) * NoiseP(t, 13.0);

    // Scratches. At each spot the strongest of all of these is kept, with which way it throws light.
    float best = 0.0;
    float2 throwsTo = float2(1, 0);

    // A faint base of fine straight ones, in twenty directions; each direction thick in some
    // places and absent in others, so the film is uneven. A few deep, long ones among them.
    for (int k = 0; k < 20; k++)
    {
        float2 run = normalize(RUNS[k]);
        float2 across = float2(-run.y, run.x);
        float a = dot(t, across), along = dot(t, run);

        float patchy = smoothstep(0.30, 0.75, NoiseP(t + k * 0.37, 4.0));
        float strength = 0.55 * patchy * Lines(a, along, 700.0, 5.0 + (k % 4) * 2.0, 0.34, 0.30, k * 13.7);
        strength = max(strength, 1.6 * Lines(a, along, 70.0, 1.5 + (k % 3) * 0.5, 0.035, 0.07, k * 7.1 + 400.0));
        strength = saturate(strength);

        if (strength > best)
        {
            best = strength;
            throwsTo = across;
        }
    }

    // Swirls: patches of fine scratches running round a middle, as a cloth wiped in circles leaves.
    for (int s = 0; s < 10; s++)
    {
        float2 from = t - SWIRLS[s].xy;
        float out1 = length(from);
        float within = smoothstep(SWIRLS[s].z, SWIRLS[s].z * 0.55, out1) * smoothstep(0.004, 0.012, out1);
        if (within > 0.0)
        {
            float round = atan2(from.y, from.x) / 6.2832;
            float strength = within * 0.8 * Lines(out1, round, 620.0, 4.0 + (s % 3), 0.36, 0.5, s * 21.3 + 900.0);
            if (strength > best)
            {
                best = strength;
                throwsTo = from / max(out1, 1e-4);
            }
        }
    }

    // Grooves: a few long, deep, gently curved ones, each a length of a wide circle.
    for (int g = 0; g < 10; g++)
    {
        float2 from = t - GROOVES[g].xy;
        float out1 = length(from);
        float turned = atan2(from.y, from.x) - GROOVES[g].w;
        turned -= 6.2832 * floor(turned / 6.2832 + 0.5);
        float span = 0.25 + 0.5 * Hash(float2(g, 3.3));
        float deep = 0.6 + 0.4 * Hash(float2(g, 7.7));
        float strength = deep * smoothstep(span, span * 0.6, abs(turned)) * smoothstep(0.0011, 0.0003, abs(out1 - GROOVES[g].z));
        if (strength > best)
        {
            best = strength;
            throwsTo = from / max(out1, 1e-4);
        }
    }

    return float4(saturate(grime), best, throwsTo * 0.5 + 0.5);
}";

        [StructLayout(LayoutKind.Sequential)]
        private struct Constants
        {
            public Vector4 Lens, Look, More, Head, Dirt, Focus, Misc, Fall;
        }

        private static Device _device;
        private static DeviceContext _context;
        private static VertexShader _vs;
        private static PixelShader _ps, _psGlass, _psBake, _psBlur, _psDiff, _psFinal;
        private static Buffer _blurConstants;
        private static Texture2D _wet;
        private static ShaderResourceView _wetView;

        // A picture to draw into and read back: the blurred copies.
        private sealed class Pane
        {
            public Texture2D Texture;
            public RenderTargetView Target;
            public ShaderResourceView View;
            public int Width, Height;

            public Pane(Device device, int width, int height, Format format)
            {
                Width = Math.Max(width, 1);
                Height = Math.Max(height, 1);
                Texture = new Texture2D(device, new Texture2DDescription
                {
                    Width = Width, Height = Height, ArraySize = 1, MipLevels = 1, Format = format,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                });
                Target = new RenderTargetView(device, Texture);
                View = new ShaderResourceView(device, Texture);
            }

            public void Release()
            {
                try { View?.Dispose(); } catch { }
                try { Target?.Dispose(); } catch { }
                try { Texture?.Dispose(); } catch { }
            }
        }

        private static Pane[] _light, _far, _diff;

        // One pass of a blur: `source` (and `less`, for a difference) into `into`, stepping by `step` between looks.
        private static void Blur(PixelShader shader, ShaderResourceView source, ShaderResourceView less, Pane into, Vector2 step, float coarser)
        {
            var data = new Vector4(step.X, step.Y, coarser, 0f);
            _context.UpdateSubresource(ref data, _blurConstants);
            _context.OutputMerger.SetRenderTargets(into.Target);
            _context.Rasterizer.SetViewport(0, 0, into.Width, into.Height);
            _context.PixelShader.Set(shader);
            _context.PixelShader.SetShaderResource(0, source);
            if (less != null)
                _context.PixelShader.SetShaderResource(8, less);
            _context.Draw(3, 0);
            _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            _context.PixelShader.SetShaderResource(0, null);
        }

        private static void CopyScene(Texture2D into, ShaderResourceView view)
        {
            if (_coarse)
            {
                _context.CopySubresourceRegion(_scene, 0, null, into, 0);
                _context.GenerateMips(view);
            }
            else
            {
                _context.CopyResource(_scene, into);
            }
        }

        private static void ReleasePanes()
        {
            foreach (Pane[] set in new[] { _light, _far, _diff })
            {
                if (set == null)
                    continue;
                foreach (Pane pane in set)
                    pane?.Release();
            }

            _light = _far = _diff = null;
            Dispose(ref _wetView);
            Dispose(ref _wet);
        }
        private static Texture2D _wearTexture;
        private static ShaderResourceView _wearView;
        private static RenderTargetView _wearTarget;
        private static bool _wearMade;
        private static Buffer _constants;
        private static BlendState _blend;
        private static RasterizerState _raster;
        private static DepthStencilState _noDepth;
        private static SamplerState _clamped, _wrapped, _mirrored;
        private static Texture2D _dirtTexture;
        private static ShaderResourceView _dirtView;
        private static string _dirtLoaded;      // the file the picture came from; "" for none; null before the first look
        private static bool _dirtFresh;

        /// <summary>Where pictures of lens dirt are looked for. Any .png, .jpg or .bmp put here shows in the menu.</summary>
        public static string DirtFolder => System.IO.Path.Combine(ShaderInstaller.DataDir, "LensDirt");

        /// <summary>The pictures of lens dirt there are, by file name, in order.</summary>
        public static string[] DirtNames()
        {
            try
            {
                if (!System.IO.Directory.Exists(DirtFolder))
                    return new string[0];

                var names = new List<string>();
                foreach (string path in System.IO.Directory.GetFiles(DirtFolder))
                {
                    string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                    if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp")
                        names.Add(System.IO.Path.GetFileName(path));
                }

                names.Sort(StringComparer.OrdinalIgnoreCase);
                return names.ToArray();
            }
            catch
            {
                return new string[0];
            }
        }

        // Loads the picture chosen in the menu when the choice changes. Render thread; a one-off
        // pause of a few hundredths of a second when it does.
        private static void EnsureDirt(Device device)
        {
            string wanted = WeatherState.VisorDirt ?? "";
            if (wanted == _dirtLoaded)
                return;

            _dirtLoaded = wanted;
            Dispose(ref _dirtView);
            Dispose(ref _dirtTexture);
            if (wanted.Length == 0)
                return;

            try
            {
                string path = System.IO.Path.Combine(DirtFolder, System.IO.Path.GetFileName(wanted));
                using (var picture = new System.Drawing.Bitmap(path))
                {
                    var whole = new System.Drawing.Rectangle(0, 0, picture.Width, picture.Height);
                    System.Drawing.Imaging.BitmapData bits = picture.LockBits(whole, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        _dirtTexture = new Texture2D(device, new Texture2DDescription
                        {
                            Width = picture.Width,
                            Height = picture.Height,
                            ArraySize = 1,
                            MipLevels = 0,
                            Format = Format.B8G8R8A8_UNorm,
                            SampleDescription = new SampleDescription(1, 0),
                            Usage = ResourceUsage.Default,
                            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                            OptionFlags = ResourceOptionFlags.GenerateMipMaps,
                        });
                        device.ImmediateContext.UpdateSubresource(new SharpDX.DataBox(bits.Scan0, bits.Stride, 0), _dirtTexture, 0);
                        _dirtView = new ShaderResourceView(device, _dirtTexture);
                        _dirtFresh = true;
                    }
                    finally
                    {
                        picture.UnlockBits(bits);
                    }
                }

                Plugin.Log("Visor: lens dirt picture \"" + wanted + "\" loaded.");
            }
            catch (Exception ex)
            {
                Dispose(ref _dirtView);
                Dispose(ref _dirtTexture);
                Plugin.Log("Visor: lens dirt picture \"" + wanted + "\" could not be loaded (" + ex.Message + "); using the built-in pattern.");
            }
        }
        private static Texture2D _grimeTexture;
        private static ShaderResourceView _grimeView;
        private static Texture2D _scene, _copy;
        private static ShaderResourceView _copyView;
        private static RenderTargetView _target;
        private static IntPtr _sceneKey;
        private static int _width, _height;
        private static bool _coarse;

        /// <summary>Finds the camera in the renderer and hooks the moment the picture of the world is finished.</summary>
        public static bool Apply(Harmony harmony)
        {
            try
            {
                Type render = AccessTools.TypeByName("VRageRender.MyRender11");
                Type exposure = AccessTools.TypeByName("VRageRender.MyEyeAdaptation");
                FieldInfo environment = render != null ? AccessTools.Field(render, "Environment") : null;
                FieldInfo matrices = environment != null ? AccessTools.Field(environment.FieldType, "Matrices") : null;
                FieldInfo view = matrices != null ? AccessTools.Field(matrices.FieldType, "ViewAt0") : null;
                FieldInfo projection = matrices != null ? AccessTools.Field(matrices.FieldType, "Projection") : null;
                MethodInfo adapt = exposure != null ? AccessTools.Method(exposure, "Run") : null;
                MethodInfo constant = exposure != null ? AccessTools.Method(exposure, "ConstantExposure") : null;
                if (view == null || projection == null || adapt == null || constant == null)
                {
                    Plugin.Log("Visor rain: the renderer's camera or exposure step was not found; no rain on the visor.");
                    return false;
                }

                Expression held = Expression.Field(Expression.Field(null, environment), matrices);
                _view = Expression.Lambda<Func<Matrix>>(Expression.Field(held, view)).Compile();
                _projection = Expression.Lambda<Func<Matrix>>(Expression.Field(held, projection)).Compile();

                // The game does one or the other each frame, straight after the world is finished.
                harmony.Patch(adapt, prefix: new HarmonyMethod(typeof(Visor), nameof(WorldFinished)));
                harmony.Patch(constant, prefix: new HarmonyMethod(typeof(Visor), nameof(WorldFinished)));
                return true;
            }
            catch (Exception ex)
            {
                _view = null;
                Plugin.Log("Visor rain: could not hook the renderer: " + ex.Message);
                return false;
            }
        }

        /// <summary>The camera of the frame being drawn, as the game's renderer has it. False if it is not to be had.</summary>
        internal static bool Camera(out Matrix view, out Matrix projection)
        {
            view = Matrix.Identity;
            projection = Matrix.Identity;
            if (_view == null || _projection == null)
                return false;
            view = _view();
            projection = _projection();
            return true;
        }

        // ---- the sky, before the game's see-through things -------------------------------------------------------
        //
        // The game draws a frame in this order: everything solid, lit; its air; its clouds; then what is see-through, over
        // that: flames, smoke, and glass, which bends the picture as it stands at that moment. The sky used to be drawn at the
        // very end, over all of it. So a drop on a window could only ever show the world without cloud, rain or lightning,
        // and then had the cloud laid over it as if it were part of the far view: against a cloudy sky the drops were all but
        // wiped out. Now the sky is drawn where the game's own clouds would be (they are hidden, see StockWeather), so
        // glass, drops, flames and smoke all go over it as they should, and a drop shows the lit cloud behind it.
        //
        // The game records its see-through pass on another thread while it does other things, and plays the record back
        // later; the sky cannot be drawn into the middle of a record from here (it reads results back from the card, which
        // only the drawing thread may). So that one pass is told to draw directly on the drawing thread instead, which the
        // game has a switch for. The switch is thrown at the end of a frame, when the pass is neither recording nor playing.
        private static bool _skyEarly, _serialTried;
        private static FieldInfo _parallel;
        private static PropertyInfo _mainContext;
        private static int _earlyFaults;

        /// <summary>For the status page.</summary>
        public static string SkyOrder = "at the end of the frame";

        private static void MakeSerial()
        {
            if (_serialTried)
                return;
            _serialTried = true;
            try
            {
                Type pass = AccessTools.TypeByName("VRageRender.MyTransparentRendering");
                Type render = AccessTools.TypeByName("VRageRender.MyRender11");
                _parallel = pass != null ? AccessTools.Field(pass, "PARALLEL_RENDERING") : null;
                _mainContext = render != null ? AccessTools.Property(render, "RC") : null;
                if (_parallel == null || _mainContext == null || _parallel.FieldType != typeof(bool))
                {
                    Plugin.Log("Sky: the game's switch for drawing its see-through pass directly was not found; the sky stays at the end of the frame.");
                    _parallel = null;
                    return;
                }

                _parallel.SetValue(null, false);
                Plugin.Log("Sky: the game's see-through pass is drawn directly from now on, so the sky can go in before it.");
            }
            catch (Exception ex)
            {
                _parallel = null;
                Plugin.Log("Sky: could not have the see-through pass drawn directly (" + ex.Message + "); the sky stays at the end of the frame.");
            }
        }

        /// <summary>Where the game would draw its own clouds. `rc`: what it is drawing with.</summary>
        internal static void BeforeSeeThrough(object rc)
        {
            if (_failed || _parallel == null || !WeatherState.SkyBeforeGlass || _earlyFaults > 3 || !(_draw || WeatherState.SkyModel))
            {
                SkyOrder = "at the end of the frame";
                return;
            }

            try
            {
                // (Only if this really is the drawing thread's own: for a frame after the switch is thrown it may not be.)
                if (rc == null || !ReferenceEquals(rc, _mainContext.GetValue(null, null)))
                    return;

                Device device = ShelterFeed.CurrentDevice();
                ShaderResourceView world = ShelterFeed.SceneColor();
                if (device == null || world == null)
                    return;

                if (!ReferenceEquals(device, _device))
                {
                    Release();
                    Create(device);
                }

                if (world.NativePointer != _sceneKey && !Adopt(device, world))
                    return;

                Sky.Draw(device, _target, _width, _height, _view(), _projection());
                _skyEarly = true;
                SkyOrder = "before the game's glass, flames and smoke";
            }
            catch (Exception ex)
            {
                if (++_earlyFaults <= 3)
                    Plugin.Log("Sky: drawing before the see-through pass failed (" + ex.Message + ").");
            }
        }

        // Render thread. The finished picture of the world is in the game's main colour buffer.
        private static void WorldFinished()
        {
            if (_failed)
                return;

            // The weather map is drawn from here too, whether or not there is a visor to draw.
            bool visor = _draw;
            _draw = false;
            if (!visor && !WeatherState.SkyModel)
                return;

            long started = Perf.Now();
            try
            {
                Device device = ShelterFeed.CurrentDevice();
                ShaderResourceView world = ShelterFeed.SceneColor();
                ShaderResourceView water = DropSim.Visor.View;    // null until it first rains: the shader then reads no water
                if (device == null || world == null)
                    return;

                if (!ReferenceEquals(device, _device))
                {
                    Release();
                    Create(device);
                }

                if (world.NativePointer != _sceneKey && !Adopt(device, world))
                    return;

                Matrix projection = _projection();
                if (!_skyEarly)
                    Sky.Draw(device, _target, _width, _height, _view(), projection);
                _skyEarly = false;
                MakeSerial();
                if (!visor)
                    return;

                EnsureDirt(device);

                if (Math.Abs(projection.M11) < 1e-4f || Math.Abs(projection.M22) < 1e-4f)
                    return;

                DropSim.Set set = DropSim.Visor;
                float focus = _coarse ? MathHelper.Clamp(WeatherState.VisorFocus, 0f, 5f) : 0f;
                var data = new Constants
                {
                    Lens = new Vector4(1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22), Radius, set.Period),
                    Head = new Vector4(new Vector3(_headX, _headY, _headZ) * Radius + Buffet(), 0f),
                    Dirt = new Vector4(MathHelper.Clamp(WeatherState.VisorGrime, 0f, 2f), MathHelper.Clamp(WeatherState.VisorGlare, 0f, 3f), _fog, MathHelper.Clamp(WeatherState.VisorFrame, 0f, 1.5f)),
                    Focus = new Vector4(focus, ShelterFeed.FrostBuiltRaw, ShelterFeed.MistBuiltRaw, MathHelper.Clamp(WeatherState.VisorBreathSpread, 0f, 1f)),
                    Misc = new Vector4((float)((System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency) % 4096.0),
                        // Which coarser copy of the wear matches one screen pixel: metres of dome a pixel covers, against metres a texel covers.
                        (float)Math.Max(0.0, Math.Log(Math.Max(2.0 / Math.Abs(projection.M22) * Radius / Math.Max(_height, 1) / (WearSpan / WearSide), 1.0), 2.0)),
                        WearSpan, MathHelper.Clamp(WeatherState.VisorFringe, 0f, 3f)),
                    Fall = new Vector4(_easedFall.LengthSquared() > 1e-6f ? Vector3.Normalize(_easedFall) : Vector3.Zero, MathHelper.Clamp(WeatherState.RainLee, 0f, 1f)),
                    Look = new Vector4(1f / set.Resolution, set.Period / set.Resolution, WeatherState.RainVisorBend, _mist),
                    More = new Vector4(_frost, set.OnlyAxis, _coarse ? 1f : 0f, _dirtView != null ? 1f : 0f),
                };

                // On a context of the plugin's own, played back with "restore state afterwards", so
                // nothing the game has set up is disturbed (the same way the water maps are drawn).
                _context.UpdateSubresource(ref data, _constants);
                for (int g = 0; g < GrimeBytes.Length; g++)
                    GrimeBytes[g] = (byte)(GrimeAt[g] * 255f);
                _context.UpdateSubresource(GrimeBytes, _grimeTexture, 0, GrimeSide);
                CopyScene(_copy, _copyView);

                GpuTime.Open(_context);
                _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                _context.InputAssembler.InputLayout = null;
                _context.VertexShader.Set(_vs);
                _context.Rasterizer.State = _raster;
                _context.OutputMerger.SetDepthStencilState(_noDepth);
                _context.OutputMerger.SetBlendState(null);
                _context.PixelShader.SetConstantBuffer(0, _constants);
                _context.PixelShader.SetConstantBuffer(1, _blurConstants);
                _context.PixelShader.SetSampler(0, _clamped);
                _context.PixelShader.SetSampler(1, _wrapped);
                _context.PixelShader.SetSampler(2, _mirrored);

                // The first time: draw the visor's wear into its picture, and its coarser copies.
                if (!_wearMade)
                {
                    _context.PixelShader.Set(_psBake);
                    _context.Rasterizer.SetViewport(0, 0, WearSide, WearSide);
                    _context.OutputMerger.SetRenderTargets(_wearTarget);
                    _context.Draw(3, 0);
                    _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    _context.GenerateMips(_wearView);
                    _wearMade = true;
                }

                if (_dirtFresh && _dirtView != null)
                {
                    _context.GenerateMips(_dirtView);
                    _dirtFresh = false;
                }

                // The world, blurred: a true Gaussian (across, then down), once lightly at half size
                // and once heavily at quarter size. Mist and breath on the visor are the world seen
                // through one or the other, by how thick they are.
                Blur(_psBlur, _copyView, null, _light[0], new Vector2(1f / _light[0].Width, 0f), 1f);
                Blur(_psBlur, _light[0].View, null, _light[1], new Vector2(0f, 1f / _light[1].Height), 0f);
                Blur(_psBlur, _copyView, null, _far[0], new Vector2(2f / _far[0].Width, 0f), 2f);
                Blur(_psBlur, _far[0].View, null, _far[1], new Vector2(0f, 2f / _far[1].Height), 0f);

                // The water on the visor, over the world.
                _context.PixelShader.Set(_ps);
                _context.PixelShader.SetShaderResource(0, _copyView);
                _context.PixelShader.SetShaderResource(1, water);
                _context.PixelShader.SetShaderResource(5, _light[1].View);
                _context.PixelShader.SetShaderResource(6, _far[1].View);
                _context.Rasterizer.SetViewport(0, 0, _width, _height);
                _context.OutputMerger.SetBlendState(_blend);
                _context.OutputMerger.SetRenderTargets(_target);
                _context.Draw(3, 0);
                _context.OutputMerger.SetRenderTargets((RenderTargetView)null);

                // A second copy of the picture, with the water in it now.
                CopyScene(_wet, _wetView);

                // Then the visor's own glass over that.
                _context.PixelShader.Set(_psGlass);
                _context.PixelShader.SetShaderResource(0, _wetView);
                _context.PixelShader.SetShaderResource(2, _grimeView);
                _context.PixelShader.SetShaderResource(3, _wearView);
                _context.PixelShader.SetShaderResource(4, _dirtView);
                _context.PixelShader.SetShaderResource(7, null);
                _context.PixelShader.SetShaderResource(8, _copyView);
                _context.Rasterizer.SetViewport(0, 0, _width, _height);
                _context.OutputMerger.SetBlendState(_blend);
                _context.OutputMerger.SetRenderTargets(_target);
                _context.Draw(3, 0);
                _context.OutputMerger.SetRenderTargets((RenderTargetView)null);

                // Out of focus: the eye is set on the world, far off, and the visor is a hand's width
                // away. Everything the visor has added to the picture (a third copy, less the world)
                // is blurred, and the last pass shows the world plus that. The world is not touched.
                if (focus > 0.001f)
                {
                    float spread = 0.9f * focus;
                    CopyScene(_wet, _wetView);
                    _context.OutputMerger.SetBlendState(null);
                    Blur(_psDiff, _wetView, _copyView, _diff[0], new Vector2(spread / _diff[0].Width, 0f), 2f);
                    Blur(_psBlur, _diff[0].View, null, _diff[1], new Vector2(0f, spread / _diff[1].Height), 0f);

                    _context.PixelShader.Set(_psFinal);
                    _context.PixelShader.SetShaderResource(7, _diff[1].View);
                    _context.PixelShader.SetShaderResource(8, _copyView);
                    _context.Rasterizer.SetViewport(0, 0, _width, _height);
                    _context.OutputMerger.SetBlendState(_blend);
                    _context.OutputMerger.SetRenderTargets(_target);
                    _context.Draw(3, 0);
                }

                GpuTime.Close(_context, "the visor: its glass, drops, mist and wear");
                using (CommandList commands = _context.FinishCommandList(false))
                    device.ImmediateContext.ExecuteCommandList(commands, true);
                Perf.Took("draw: visor picture (handing it over)", started, 3.0);
                Perf.RenderSpent(started);
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log("Visor rain stopped while drawing: " + ex);
                Release();
            }
        }

        // The game's colour buffer has changed (first use, or a new resolution): take a view to draw
        // into it and make a copy of the same size to read the world from.
        private static bool Adopt(Device device, ShaderResourceView world)
        {
            Dispose(ref _target);
            Dispose(ref _copyView);
            Dispose(ref _copy);
            Dispose(ref _scene);
            ReleasePanes();
            _sceneKey = IntPtr.Zero;

            Texture2D scene = world.ResourceAs<Texture2D>();
            Texture2DDescription description = scene.Description;
            if (description.SampleDescription.Count != 1 || (description.BindFlags & BindFlags.RenderTarget) == 0)
            {
                scene.Dispose();
                _failed = true;
                Plugin.Log("Visor rain: the game's colour buffer cannot be drawn into here (" + description.SampleDescription.Count + " samples, " + description.BindFlags + "); no rain on the visor.");
                return false;
            }

            Format format = world.Description.Format;
            _scene = scene;
            _width = description.Width;
            _height = description.Height;
            _target = new RenderTargetView(device, scene, new RenderTargetViewDescription
            {
                Format = format,
                Dimension = RenderTargetViewDimension.Texture2D,
            });

            description.Usage = ResourceUsage.Default;
            description.CpuAccessFlags = CpuAccessFlags.None;
            var readDescription = new ShaderResourceViewDescription { Format = format, Dimension = ShaderResourceViewDimension.Texture2D };
            readDescription.Texture2D.MostDetailedMip = 0;

            // The copy carries coarser versions of itself (each half the size of the last), remade
            // every frame, for drops that take in a wide piece of the world. If this card cannot
            // make them for this format, do without: drops then show no glints.
            try
            {
                Texture2DDescription coarse = description;
                coarse.Format = format;
                coarse.MipLevels = 0;
                coarse.BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget;
                coarse.OptionFlags = ResourceOptionFlags.GenerateMipMaps;
                _copy = new Texture2D(device, coarse);
                readDescription.Texture2D.MipLevels = -1;
                _copyView = new ShaderResourceView(device, _copy, readDescription);
                _coarse = true;
            }
            catch (Exception ex)
            {
                Dispose(ref _copyView);
                Dispose(ref _copy);
                _coarse = false;
                Plugin.Log("Visor rain: no coarser copies of the picture (" + ex.Message + "); drops will not glint.");
                description.BindFlags = BindFlags.ShaderResource;
                description.OptionFlags = ResourceOptionFlags.None;
                _copy = new Texture2D(device, description);
                readDescription.Texture2D.MipLevels = 1;
                _copyView = new ShaderResourceView(device, _copy, readDescription);
            }
            // A second copy, for the picture with the water in it, and the blurred ones.
            Texture2DDescription like = _copy.Description;
            _wet = new Texture2D(device, like);
            var wetRead = new ShaderResourceViewDescription { Format = format, Dimension = ShaderResourceViewDimension.Texture2D };
            wetRead.Texture2D.MostDetailedMip = 0;
            wetRead.Texture2D.MipLevels = _coarse ? -1 : 1;
            _wetView = new ShaderResourceView(device, _wet, wetRead);
            _light = new[] { new Pane(device, _width / 2, _height / 2, format), new Pane(device, _width / 2, _height / 2, format) };
            _far = new[] { new Pane(device, _width / 4, _height / 4, format), new Pane(device, _width / 4, _height / 4, format) };
            _diff = new[] { new Pane(device, _width / 4, _height / 4, Format.R16G16B16A16_Float), new Pane(device, _width / 4, _height / 4, Format.R16G16B16A16_Float) };

            _sceneKey = world.NativePointer;
            return true;
        }

        private static void Create(Device device)
        {
            _device = device;
            _context = new DeviceContext(device);

            using (ShaderBin.Built vs = ShaderBin.Compile(ShaderSource, "VS", "vs_5_0"))
            using (ShaderBin.Built bake = ShaderBin.Compile(BakeSource, "PSBake", "ps_5_0"))
            using (ShaderBin.Built ps = ShaderBin.Compile(ShaderSource, "PS", "ps_5_0"))
            {
                _vs = new VertexShader(device, vs.Bytecode);
                _ps = new PixelShader(device, ps.Bytecode);
                using (ShaderBin.Built glass = ShaderBin.Compile(ShaderSource, "PSGlass", "ps_5_0"))
                    _psGlass = new PixelShader(device, glass.Bytecode);
                using (ShaderBin.Built blur = ShaderBin.Compile(ShaderSource, "PSBlur", "ps_5_0"))
                    _psBlur = new PixelShader(device, blur.Bytecode);
                using (ShaderBin.Built diff = ShaderBin.Compile(ShaderSource, "PSDiff", "ps_5_0"))
                    _psDiff = new PixelShader(device, diff.Bytecode);
                using (ShaderBin.Built final = ShaderBin.Compile(ShaderSource, "PSFinal", "ps_5_0"))
                    _psFinal = new PixelShader(device, final.Bytecode);
                _psBake = new PixelShader(device, bake.Bytecode);
            }

            _blurConstants = new Buffer(device, new BufferDescription(16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            _constants = new Buffer(device, new BufferDescription(sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));

            // Laid over the world by how much of the pixel the water takes; the buffer's own alpha is left alone.
            BlendStateDescription blend = BlendStateDescription.Default();
            blend.RenderTarget[0] = new RenderTargetBlendDescription
            {
                IsBlendEnabled = true,
                SourceBlend = BlendOption.SourceAlpha,
                DestinationBlend = BlendOption.InverseSourceAlpha,
                BlendOperation = BlendOperation.Add,
                SourceAlphaBlend = BlendOption.Zero,
                DestinationAlphaBlend = BlendOption.One,
                AlphaBlendOperation = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue,
            };
            _blend = new BlendState(device, blend);

            RasterizerStateDescription raster = RasterizerStateDescription.Default();
            raster.CullMode = CullMode.None;
            raster.IsDepthClipEnabled = false;
            _raster = new RasterizerState(device, raster);

            DepthStencilStateDescription depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            _noDepth = new DepthStencilState(device, depth);

            _grimeTexture = new Texture2D(device, new Texture2DDescription
            {
                Width = GrimeSide,
                Height = GrimeSide,
                ArraySize = 1,
                MipLevels = 1,
                Format = Format.R8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            });
            _grimeView = new ShaderResourceView(device, _grimeTexture);

            _wearTexture = new Texture2D(device, new Texture2DDescription
            {
                Width = WearSide,
                Height = WearSide,
                ArraySize = 1,
                MipLevels = 0,
                Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                OptionFlags = ResourceOptionFlags.GenerateMipMaps,
            });
            _wearView = new ShaderResourceView(device, _wearTexture);
            var wearTop = new RenderTargetViewDescription { Format = Format.R8G8B8A8_UNorm, Dimension = RenderTargetViewDimension.Texture2D };
            wearTop.Texture2D.MipSlice = 0;
            _wearTarget = new RenderTargetView(device, _wearTexture, wearTop);
            _wearMade = false;

            _wrapped = new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Wrap,
                AddressV = TextureAddressMode.Wrap,
                AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never,
                MaximumLod = float.MaxValue,
            });

            _mirrored = new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Mirror,
                AddressV = TextureAddressMode.Mirror,
                AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never,
                MaximumLod = float.MaxValue,
            });

            _clamped = new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Clamp,
                AddressV = TextureAddressMode.Clamp,
                AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never,
                MaximumLod = float.MaxValue,
            });
        }

        private static void Release()
        {
            Dispose(ref _target);
            Dispose(ref _copyView);
            Dispose(ref _copy);
            Dispose(ref _scene);
            _sceneKey = IntPtr.Zero;
            Dispose(ref _vs);
            Dispose(ref _ps);
            Dispose(ref _psBake);
            Dispose(ref _psGlass);
            Dispose(ref _psBlur);
            Dispose(ref _psDiff);
            Dispose(ref _psFinal);
            Dispose(ref _blurConstants);
            ReleasePanes();
            Dispose(ref _wearTarget);
            Dispose(ref _wearView);
            Dispose(ref _wearTexture);
            _wearMade = false;
            Dispose(ref _constants);
            Dispose(ref _blend);
            Dispose(ref _raster);
            Dispose(ref _noDepth);
            Dispose(ref _clamped);
            Dispose(ref _wrapped);
            Dispose(ref _mirrored);
            Dispose(ref _dirtView);
            Dispose(ref _dirtTexture);
            _dirtLoaded = null;
            Dispose(ref _grimeView);
            Dispose(ref _grimeTexture);
            Dispose(ref _context);
            _device = null;
        }

        /// <summary>
        /// For running outside the game (tools\sim-check.ps1): builds the drawing shaders and runs the
        /// visor's water for five seconds, looking level in heavy rain. Says what happened.
        /// </summary>
        public static string SelfCheck(Device device)
        {
            try
            {
                using (ShaderBytecode.Compile(ShaderSource, "VS", "vs_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PS", "ps_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSGlass", "ps_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSBlur", "ps_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSDiff", "ps_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSFinal", "ps_5_0"))
                using (ShaderBytecode.Compile(BakeSource, "PSBake", "ps_5_0"))
                {
                }

                var dome = new[] { BuildDome() };
                dome[0].Grid = 7;
                for (int frame = 0; frame < 300; frame++)
                {
                    var input = new DropSim.Inputs
                    {
                        Grid = 7, Camera = Vector3.Zero, Up = Vector3.Up, Air = Vector3.Zero, Seconds = 1f / 60f, Level = 1f, Amount = 15f * RateShare,
                        Size = 1f, Slip = 1f, Wander = 1f, Vary = 1f, Spread = 0.6f, SmallGrip = 1f, Jag = 1f, Surfaces = dome,
                    };
                    if (!DropSim.Step(DropSim.Visor, device, ref input))
                        return "FAILED: the visor's water did not step";
                }

                return "ok: shaders build; after 5 s of the heaviest rain, " + DropSim.Visor.DropCount + " drops on the visor, " + DropSim.Visor.MovingCount + " moving";
            }
            catch (Exception ex)
            {
                return "FAILED: " + ex.Message;
            }
        }

        /// <summary>
        /// For looking at outside the game (tools\sim-check.ps1 -Wear): draws the visor's wear and
        /// hands back its picture, four bytes a pixel (grime, scratch, and the scratch's direction).
        /// </summary>
        public static byte[] WearPicture(Device device, out int side)
        {
            side = WearSide;
            var description = new Texture2DDescription
            {
                Width = WearSide, Height = WearSide, ArraySize = 1, MipLevels = 1, Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget,
            };

            using (ShaderBin.Built vsCode = ShaderBin.Compile(ShaderSource, "VS", "vs_5_0"))
            using (ShaderBin.Built psCode = ShaderBin.Compile(BakeSource, "PSBake", "ps_5_0"))
            using (var vs = new VertexShader(device, vsCode.Bytecode))
            using (var ps = new PixelShader(device, psCode.Bytecode))
            using (var texture = new Texture2D(device, description))
            using (var target = new RenderTargetView(device, texture))
            {
                DeviceContext context = device.ImmediateContext;
                context.ClearState();
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.VertexShader.Set(vs);
                context.PixelShader.Set(ps);
                context.Rasterizer.SetViewport(0, 0, WearSide, WearSide);
                context.OutputMerger.SetRenderTargets(target);
                context.Draw(3, 0);
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);

                description.Usage = ResourceUsage.Staging;
                description.BindFlags = BindFlags.None;
                description.CpuAccessFlags = CpuAccessFlags.Read;
                using (var copy = new Texture2D(device, description))
                {
                    context.CopyResource(texture, copy);
                    SharpDX.DataBox box = context.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    var result = new byte[WearSide * WearSide * 4];
                    for (int y = 0; y < WearSide; y++)
                        Marshal.Copy(box.DataPointer + y * box.RowPitch, result, y * WearSide * 4, WearSide * 4);
                    context.UnmapSubresource(copy, 0);
                    return result;
                }
            }
        }

        /// <summary>For a hot reload: let go of everything and allow a fresh start.</summary>
        public static void Reset()
        {
            _draw = false;
            Release();
            Sky.Reset();
            _failed = false;
        }

        private static void Dispose<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }
}
