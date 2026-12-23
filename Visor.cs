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
    internal static unsafe partial class Visor
    {
        /// <summary>The dome's radius, in the simulation's metres. Sets how large drops are seen and how many are in view: at 0.3 a 3 mm drop is a little over half a degree across.</summary>
        public static float Radius => 0.3f / MathHelper.Clamp(WeatherState.RainVisorScale, 0.55f, 3f);

        /// <summary>Every shader this draws with: its text, its name in the text, and what kind it is.</summary>
        internal static void Shaders(System.Collections.Generic.List<string[]> into)
        {
            foreach (string one in new[] { "VS:vs_5_0", "PS:ps_5_0", "PSGlass:ps_5_0", "PSBlur:ps_5_0", "PSLayers:ps_5_0", "PSSoften:ps_5_0", "PSLay:ps_5_0" })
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
            float air = MathHelper.Clamp(WeatherState.WeatherAir, 0f, 1f);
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

        /// <summary>
        /// Outside the game (NoAirCheck.cs): how hard snow lands on a clean visor that is out in the open, and how hard the air
        /// shakes it, after so many seconds of the weather as it stands.
        /// </summary>
        internal static void Tried(float seconds, out float snow, out float shaken)
        {
            _open = _snowOpen = 1f;
            _snowOn = _snowOwed = _buffet = 0f;
            for (float gone = 0f; gone < seconds; gone += 1f / 60f)
            {
                GrowSnow(1f / 60f);
                Buffet();
            }

            snow = _snowOn;
            shaken = _buffet;
        }

        /// <summary>A visor is small and curved and sheds much of what hits it: this share of the rain rate lands on it.</summary>
        private const float RateShare = 0.35f;

        // ---- game thread: is there a visor, is it in the rain, how is the player moving -------------------------------

        private static volatile bool _wanted;       // there is a character out in rain: keep the visor's water going
        private static volatile bool _shown;        // and the visor is down in first person: draw it
        private static volatile float _open = 1f;       // 1 = rain can reach the visor, 0 = something is in its way
        private static volatile bool _down;         // the visor is down, whichever way the player is looked at
        private static volatile bool _another;      // another character than before, or another world: its visor is a clean one (said once: GrowFilm takes it up)
        private static long _whose;                 // which character it was, and in which world (0: none yet, as after a hot reload)
        private static int _inWorld;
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

        // Whose visor it is. A new character (after dying, say) and a world just loaded begin with a clean one; no character for a
        // moment, and the same one again, is the same visor. Kept until the drawing thread has seen it, however short it was.
        private static void NoteWearer(MySession session, MyCharacter character)
        {
            int world = session == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(session);
            long who = character?.EntityId ?? 0;
            if (world == 0 || _inWorld != 0 && world != _inWorld || who != 0 && _whose != 0 && who != _whose)
                _another = true;
            if (world != _inWorld)
                _whose = 0;
            _inWorld = world;
            if (who != 0)
                _whose = who;
        }

        public static void UpdateGame()
        {
            try
            {
                MySession session = MySession.Static;
                var camera = MySector.MainCamera;
                MyCharacter character = session?.LocalCharacter;
                NoteWearer(session, character);
                if (!WeatherState.RainVisor || camera == null || character == null)
                {
                    _wanted = false;
                    _shown = false;
                    _down = false;
                    Status = WeatherState.RainVisor ? "Visor: no character." : "Visor: off.";
                    return;
                }

                bool helmet = character.OxygenComponent != null && character.OxygenComponent.HelmetEnabled;
                var controller = session.CameraController;
                bool firstPerson = controller is MyEntity && controller.IsInFirstPersonView;
                // The water is kept going only while the visor is in view (see Step): lowering it, or coming
                // back from third person, it starts dry and wets as the rain lands on it. (It used to be
                // kept going all the time it rained, seen or not.)
                // The visor itself (its frame, grime, glare, breath) shows whenever it is down, rain or not.
                _wanted = WeatherState.FlakesAuto && WeatherState.WaterShare > 0f;
                _shown = helmet && firstPerson;
                _down = helmet;

                MyEntity carried = (session.ControlledEntity?.Entity as MyEntity)?.GetTopMostParent() ?? character;
                _velocity = carried.Physics != null ? carried.Physics.LinearVelocity : Vector3.Zero;
                UpdateBob(character, _velocity, camera.ViewMatrix);
                UpdateBreath();

                // Can the rain reach the visor? Look back along the way the rain is coming, a few times
                // a second. Anything solid within 40 m (a roof, the canopy of the cockpit the player is
                // seated in, a cave) keeps it off. (In third person from the head, wherever that is, seated or crouched: the camera
                // may stand under a roof, or out in the rain, by itself.)
                if (++_tick % 12 == 0)
                    _open = OpenAt(firstPerson ? camera.Position : character.GetHeadMatrix(true, true, false, true).Translation) ? 1f : 0f;

                // (For the menu alone: put together only while it is open, not at every update as it was. And the water
                // is no longer kept going with the visor out of view, so it no longer says how many drops are kept.)
                if (WsMenu.IsOpen)
                    Status = !helmet ? "Visor: helmet is open; its water is not kept going." : !firstPerson ? "Visor: not in first person; its water is not kept going." : _open < 0.5f ? "Visor: down, under cover; " + DropSim.Visor.DropCount + " drops."
                        : "Visor: down, in the rain; " + DropSim.Visor.DropCount + " drops, " + DropSim.Visor.MovingCount + " moving.";
                if (WsMenu.IsOpen)
                    Status += " Frost " + (int)(VisorFilm.Mist * 100f + 0.5f) + "%, grain " + (int)(VisorFilm.Grain * 100f + 0.5f) + "%.";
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
        private static float _ice;      // how far ice has grown over the visor, 0 to 1
        private static float _snowOn, _snowOpen;    // how hard snow is landing on the visor just now (0 to 1), and how open the visor is to it (0 under cover, 1 out in it)

        /// <summary>For the status text: how much snow is on the visor.</summary>
        public static float SnowOnNow => _snowOn;

        // Snow on the visor: flakes landing on it, and melting off it.
        //
        // They land while snow is falling on you, out in the open: the harder it snows and the harder it is driven by the
        // wind (or by your own speed through it), the more of them a second. What has landed melts all the time, at a
        // pace set by how warm it is where you are: the usual at freezing, a quarter of that in hard frost, several times
        // it above freezing. Never not at all: the visor is warm from inside. So in a steady fall the snow on it comes to
        // a level, flakes going and others landing; in a heavy one it gains, and the visor plasters over; when the snow
        // stops or you go indoors it clears, quickly in the warm and slowly in the cold.
        // Which materials land on the visor as flakes, and which add to the frost on a cold one (each one's entry in Materials.cs).
        private static readonly Func<Material, bool> FlakesLand = m => m.FlakesOnVisor, FrostFrom = m => m.FrostsVisor;

        // Game thread only. Both snow impacts and the hiss must respect roofs.
        internal static bool OpenAt(Vector3D position)
        {
            Vector3 fall = WeatherState.Air - WeatherState.Up * Math.Max(WeatherState.FallSpeedNow, 0.5f);
            if (fall.LengthSquared() < 1e-6f)
                fall = -WeatherState.Up;
            Vector3D from = position + (Vector3D)WeatherState.Up * 0.2;
            Vector3D to = from - Vector3D.Normalize((Vector3D)fall) * 40.0;
            Hits.Clear();
            MyPhysics.CastRay(from, to, Hits, 0);
            foreach (MyPhysics.HitInfo hit in Hits)
                if (!(hit.HkHitInfo.GetHitEntity() is MyCharacter))
                    return false;
            return true;
        }

        private static float _flakeSize;
        private static void ClearSnow()
        {
            if (_snowAny)
                Array.Clear(SnowAt, 0, SnowAt.Length);
            _snowAny = false;
            _snowOwed = _snowOn = 0f;
            // Keep _snowShown until the last texture upload clears the GPU copy.
        }

        private static float Thickness => MathHelper.Clamp(WeatherState.VisorSnowDeep, 0.3f, 3f);

        private static void GrowSnow(float seconds)
        {
            // Existing deposits have no independent flake geometry to resize.
            if (WeatherState.VisorSnow <= 0f || _flakeSize != WeatherState.VisorSnowSize)
            {
                ClearSnow();
                _flakeSize = WeatherState.VisorSnowSize;
                if (WeatherState.VisorSnow <= 0f)
                    return;
            }
            _snowOpen += MathHelper.Clamp(_open - _snowOpen, -seconds / 0.4f, seconds / 0.4f);
            bool snowing = WeatherState.WeatherAir > 0.05f && !WeatherState.IndoorsHere;
            // (By hand, for trying things out: as hard as the visor's test control says, whatever the weather. WeatherState.Falls.cs.)
            float storm = WeatherState.VisorAuto ? MathHelper.Clamp(WeatherState.StormHere, 0f, 1f) : MathHelper.Clamp(WeatherState.VisorHand, 0f, 1f);
            float requested = WeatherState.FlakesAuto ? storm * WeatherState.ShareWhere(FlakesLand)
                : WeatherState.VisorAuto ? MathHelper.Clamp(WeatherState.FlakesHand, 0f, 1f) : storm;
            float falls = snowing ? requested : 0f;

            float driven = MathHelper.Clamp(_easedAir.Length() / 10f, 0f, 1f);
            // (And the snow the wind is throwing about along the ground, when you are standing in a gust of it: with no snow
            // falling at all, a ground blizzard still plasters the side of the visor it comes at.)
            float blown = snowing && WeatherState.FlakesAuto && Materials.Now.SnowBlows ? Sky.DriftHere : 0f;
            float lands = MathHelper.Clamp((falls * (0.45f + 0.55f * driven) + blown * 0.9f) * _snowOpen, 0f, 1f) * MathHelper.Clamp(WeatherState.VisorSnow, 0f, 3f);
            _snowOn += (MathHelper.Clamp(lands, 0f, 1f) - _snowOn) * Math.Min(1f, seconds * 2f);

            // It melts, all of it a little all the time: so a thin edge goes first and a lump shrinks in from its rim, and a
            // deep clump outlasts a single flake many times over.
            float warmth = WeatherMap.HereValid ? WeatherMap.HereWarmth : -5f;
            float melts = MathHelper.Clamp(1f + 0.15f * warmth, 0.25f, 4f) / MathHelper.Clamp(WeatherState.VisorSnowMelt, 2f, 600f);
            float off = seconds * melts * 0.45f / Thickness;        // (a flake where it lies thickest is about that deep)
            // (Only if there is any on it: `_snowAny` is what the last pass found, and is set whenever flakes land. The
            // whole picture, some hundred and fifty thousand places, used to be gone through every frame, snow or none.)
            bool any = false;
            if (_snowAny)
            {
                float[] snow = SnowAt;
                for (int n = 0; n < snow.Length; n++)
                {
                    float v = snow[n];
                    if (v <= 0f)
                        continue;
                    v -= off;
                    snow[n] = v > 0f ? v : 0f;
                    any |= v > 0f;
                }
            }

            // And flakes land: so many a second, each at a place of its own.
            _snowOwed += lands * 260f * seconds;
            int tries = Math.Min((int)_snowOwed, 80);
            _snowOwed -= tries;
            if (tries > 0)
            {
                LandSnow(tries, _easedFall.LengthSquared() > 1e-6f ? Vector3.Normalize(_easedFall) : Vector3.Zero);
                any = true;
            }

            _snowAny = any;
        }

        // Snow on the visor is kept flake by flake: a picture of the visor (its whole dome, and a little over), with how
        // thick the snow lies at each place. A flake that lands adds its own lump to it, two or three blobs run together;
        // nothing moves once it has landed.
        private const int SnowSide = 384;
        private static readonly float[] SnowAt = new float[SnowSide * SnowSide];
        private static readonly byte[] SnowBytes = new byte[SnowSide * SnowSide];
        private static float _snowOwed;
        private static bool _snowAny, _snowShown;
        private static float SnowSpan => Radius * 2.3f;        // metres of the visor the picture covers

        // So many flakes come at the visor. Each is aimed at a place on it anywhere at all; whether it gets there goes by
        // which way that part of the visor faces (all of what comes square at it, little of what would have to come round
        // from behind: the same share as rain reaches it by); and whether it sticks goes by what is there already. Bare
        // glass, warm from inside, keeps under half of what hits it. Snow keeps nearly all: so where a flake has stuck
        // more stick, and the snow gathers into clumps with clear glass between them, not an even speckle.
        private static void LandSnow(int tries, Vector3 falling)
        {
            float span = SnowSpan, radius = Radius, toCell = SnowSide / span;
            float lee = MathHelper.Clamp(WeatherState.RainLee, 0f, 1f);
            float size = MathHelper.Clamp(WeatherState.VisorSnowSize, 0.3f, 4f) * radius / 0.3f;
            bool aimed = falling.LengthSquared() > 0.5f;
            Random r = IceRandom;
            for (int k = 0; k < tries; k++)
            {
                float x = ((float)r.NextDouble() - 0.5f) * span, y = ((float)r.NextDouble() - 0.5f) * span;
                float out2 = x * x + y * y;
                if (out2 >= radius * radius * 0.97f)
                    continue;

                if (aimed)
                {
                    // (The line of sight through that place: forward is -Z in the view's frame.)
                    var through = new Vector3(x, y, -(float)Math.Sqrt(radius * radius - out2)) / radius;
                    float facing = -Vector3.Dot(through, falling), square = Math.Max(facing, 0f);
                    float share = Math.Max(MathHelper.Clamp(square + lee * (0.35f + 0.325f * (facing + 1f)) * (1f - square), 0f, 1f), 0.03f);
                    if (r.NextDouble() > share)
                        continue;
                }

                int cx = (int)(x * toCell + SnowSide * 0.5f), cy = (int)(y * toCell + SnowSide * 0.5f);
                if (cx < 0 || cy < 0 || cx >= SnowSide || cy >= SnowSide)
                    continue;
                float there = SnowAt[cx + cy * SnowSide] * Thickness;
                if (r.NextDouble() > 0.42 + 0.58 * MathHelper.Clamp(there * 2.5f, 0f, 1f))
                    continue;

                float wide = (0.0026f + 0.0034f * (float)r.NextDouble()) * size;
                float deep = (0.28f + 0.32f * (float)r.NextDouble()) * (there > 0.12f ? 1.3f : 1f);
                int lumps = 1 + r.Next(3);
                for (int l = 0; l < lumps; l++)
                {
                    float lx = x + (l == 0 ? 0f : ((float)r.NextDouble() - 0.5f) * wide * 1.5f), ly = y + (l == 0 ? 0f : ((float)r.NextDouble() - 0.5f) * wide * 1.5f);
                    float lr = wide * (l == 0 ? 1f : 0.5f + 0.4f * (float)r.NextDouble());
                    int x0 = Math.Max((int)Math.Floor((lx - lr) * toCell + SnowSide * 0.5f), 0), x1 = Math.Min((int)Math.Floor((lx + lr) * toCell + SnowSide * 0.5f), SnowSide - 1);
                    int y0 = Math.Max((int)Math.Floor((ly - lr) * toCell + SnowSide * 0.5f), 0), y1 = Math.Min((int)Math.Floor((ly + lr) * toCell + SnowSide * 0.5f), SnowSide - 1);
                    for (int py = y0; py <= y1; py++)
                    {
                        for (int px = x0; px <= x1; px++)
                        {
                            float dx = (px + 0.5f - SnowSide * 0.5f) / toCell - lx, dy = (py + 0.5f - SnowSide * 0.5f) / toCell - ly;
                            float q = (dx * dx + dy * dy) / (lr * lr);
                            if (q >= 1f)
                                continue;
                            int at = px + py * SnowSide;
                            SnowAt[at] = Math.Min(SnowAt[at] + deep * (1f - q) * (1f - q), 3f / Thickness);
                        }
                    }
                }
            }
        }

        // Which way the air and what is falling are going past the visor, in the view's frame, eased. (Worked out whether
        // or not it is raining: ice and snow on the visor go by it too.)
        private static void EaseFlow(float seconds)
        {
            Matrix view = _view();
            Vector3 air = Vector3.TransformNormal((WeatherState.Air - _velocity) * WeatherState.AirScale, view);
            _easedAir += (air - _easedAir) * Math.Min(1f, seconds / 0.25f);
            Vector3 fall = Vector3.TransformNormal(WeatherState.Air - WeatherState.Up * Math.Max(WeatherState.FallSpeedNow, 0.5f) - _velocity, view);
            _easedFall += (fall - _easedFall) * Math.Min(1f, seconds / 0.25f);
        }

        private static float _iceSeed = 3.7f;                                   // which growth this is: a new one each time it starts from bare glass
        private static Vector3 _iceKinds = new Vector3(0.8f, 0.2f, 0.5f);       // how much of each kind: ferns, plates, rime
        private static readonly Random IceRandom = new Random();

        /// <summary>For the status text: how much of each kind of ice the conditions give (ferns, plates, rime).</summary>
        public static Vector3 IceKindsNow => _iceKinds;

        // Which kinds of ice, as things are. Ferns want hard frost and still, fairly dry air: time to grow, and not so much
        // water that everything is rimed over. Plates are a film of water frozen: within a few degrees of freezing. Rime is
        // damp air and wind: the damper and the windier, the more of the glass it clouds. In no air at all, a fine rime of
        // frozen breath and a few small ferns.
        private static Vector3 KindsFor(bool air, float warmth, float damp, float wind)
        {
            switch (WeatherState.IceKind)
            {
                case 1: return new Vector3(1f, 0f, 0f);
                case 2: return new Vector3(0f, 1f, 0f);
                case 3: return new Vector3(0f, 0f, 1f);
            }

            if (!air)
                return new Vector3(0.45f, 0f, 0.8f);

            float nearly = MathHelper.Clamp(1f + warmth / 4f, 0f, 1f);       // 1 at freezing, 0 from four degrees of frost
            float blowing = MathHelper.Clamp(wind / 12f, 0f, 1f);
            float ferns = (1f - 0.8f * nearly) * (1f - 0.6f * blowing) * (1f - 0.45f * damp);
            float plates = nearly * (0.5f + 0.5f * damp);
            float rime = MathHelper.Clamp(0.15f + 0.6f * damp + 0.6f * blowing, 0f, 1f);
            return new Vector3(MathHelper.Clamp(ferns * 1.3f, 0f, 1f), MathHelper.Clamp(plates, 0f, 1f), rime * MathHelper.Clamp(WeatherState.IcePatches, 0f, 2f));
        }

        /// <summary>For the status text: how far ice has grown over the visor, and what it is growing towards.</summary>
        public static float IceNow => _ice;
        public static float IceTowards;

        // Ice on the visor: how far it would grow as things are, and its growing or melting towards that.
        //
        // It takes cold and it takes water. Out in the air of a planet: none at freezing or over, more the harder the
        // frost, all it can at twelve degrees of it; and of that, a quarter in the driest air and all of it in air that is
        // holding all the water it can, with more again while snow is falling on it. In a sealed room with air in it, or a
        // closed cockpit: none, it is warm in there. And with no air at all, out in space or on an airless moon, there is
        // still the breath inside the helmet, freezing on a visor that is losing its heat to the dark: a light frost round
        // the rim, never more.
        private static void GrowIce(float seconds)
        {
            float most = MathHelper.Clamp(WeatherState.VisorIce, 0f, 2f);
            float towards = 0f;
            bool air = WeatherState.WeatherAir > 0.05f;
            if (_ice <= 0f)
                _iceSeed = (float)(IceRandom.NextDouble() * 90.0 + 1.0);       // bare glass: what grows next is a new growth, like no other

            Vector3 kinds = KindsFor(air, WeatherMap.HereValid ? WeatherMap.HereWarmth : -10f, MathHelper.Clamp(WeatherMap.HereDamp, 0f, 1f), _easedAir.Length());
            _iceKinds += (kinds - _iceKinds) * Math.Min(1f, seconds * (_ice <= 0f ? 100f : 0.25f));
            if (!air)
            {
                towards = 0.3f;
            }
            else if (!WeatherState.IndoorsHere && WeatherMap.HereValid)
            {
                float cold = MathHelper.Clamp(-WeatherMap.HereWarmth / 12f, 0f, 1f);
                float damp = MathHelper.Clamp(WeatherMap.HereDamp, 0f, 1f);
                float snowing = MathHelper.Clamp(WeatherState.StormHere, 0f, 1f) * WeatherState.ShareWhere(FrostFrom);
                // (And the wind: driven air brings more water to the glass and takes more heat from it.)
                float driven = MathHelper.Clamp(_easedAir.Length() / 12f, 0f, 1f);
                towards = cold * MathHelper.Clamp(0.2f + 0.6f * damp + 0.4f * snowing + 0.35f * driven + 0.35f * Sky.DriftHere, 0f, 1f);
            }

            towards = MathHelper.Clamp(towards * most, 0f, 1f);
            IceTowards = towards;
            float takes = MathHelper.Clamp(WeatherState.VisorIceSeconds, 2f, 600f);
            // (It melts off in under half the time it takes to grow.)
            _ice += MathHelper.Clamp(towards - _ice, -seconds / (takes * 0.4f), seconds / takes);
            _ice = MathHelper.Clamp(_ice, 0f, 1f);
        }
        // The mist and grain that rain leaves on the visor (VisorFilm.cs): one step of it, and what the picture is to be drawn with.
        private static float _mistThere, _frostThere, _hazeAir;     // how far each has gathered, for the shader to share out; and the air's thinning, eased
        private static Vector3 _struckFrom;     // which way the rain has been travelling past the visor over the last while

        private static void GrowFilm(float seconds, float level)
        {
            if (WeatherState.Held)
                seconds = 0f;       // (the game is paused, and the weather with it: this is still called, and time still goes by)
            if (_another)
            {
                _another = false;
                VisorFilm.Now = VisorFilm.Bare;
            }

            bool air = WeatherState.WeatherAir > 0.05f, inside = WeatherState.IndoorsHere, known = WeatherMap.HereValid;
            float warmth = known ? WeatherMap.HereWarmth : 10f, past = _easedAir.Length() / Math.Max(WeatherState.AirScale, 0.01f);
            var here = new VisorFilm.Air { Past = past };
            if (_down && air)
            {
                here.Rain = _wanted ? MathHelper.Clamp(level, 0f, 1f) * _open * MathHelper.Clamp(WeatherState.RainVisorAmount, 0f, 1f) : 0f;
                if (known && WeatherState.VisorAuto && WeatherState.StrengthHere * WeatherState.WaterShare <= 0f)
                    here.Rain *= MathHelper.Clamp(1f + warmth / 3f, 0f, 1f);        // (inside a cloud and no rain: in frost that goes to ice as well)

                // Air near its fill mists the visor a little without any rain, more when it is cold; in frost it goes to ice
                // instead (GrowIce). And breath, the harder and the damper: what it leaves between breaths. (Each breath's own
                // mist is another thing, drawn over this: UpdateBreath.)
                float damp = known && !inside ? MathHelper.Clamp((WeatherMap.HereDamp - 0.7f) / 0.28f, 0f, 1f) : 0f;
                here.Keeps = damp * damp * (0.06f + 0.06f * MathHelper.Clamp(1f - warmth / 20f, 0f, 1f)) * MathHelper.Clamp(1f + warmth / 3f, 0f, 1f)
                    + 0.06f * MathHelper.Clamp(_exertion, 0f, 1f) * MathHelper.Clamp(WeatherState.VisorBreathNow / 3f, 0f, 1f);
            }

            here.Dries = !air ? 3f : (inside ? 1.3f : 1f + 0.5f * MathHelper.Clamp((warmth - 18f) / 12f, 0f, 1f)) + MathHelper.Clamp((past - 10f) / 30f, 0f, 2f);
            bool bare = VisorFilm.Now.Dose <= 0f;
            VisorFilm.Step(ref VisorFilm.Now, seconds, here, WeatherState.VisorFrostBuild, WeatherState.VisorFrostFade);

            // It is on the visor and stays where it is when the head turns: so the way the rain has come at it is taken over some
            // seconds, not as it comes just now. (Shorter than 1 where it has come from all round: then it is shared out more evenly.)
            Vector3 fall = _easedFall.LengthSquared() > 1e-6f ? Vector3.Normalize(_easedFall) : Vector3.Zero;
            Vector3 struck = _struckFrom == Vector3.Zero ? fall : _struckFrom + (fall - _struckFrom) * (1f - (float)Math.Exp(-seconds / 6f));
            if (struck.LengthSquared() > 0.0025f)
                _struckFrom = struck;

            float haze = ShelterFeed.AirHaze;
            _hazeAir = bare ? haze : _hazeAir + MathHelper.Clamp(haze - _hazeAir, -seconds / 2f, seconds / 2f);
            float strength = MathHelper.Clamp(WeatherState.VisorFrost, 0f, 2f) * _hazeAir;
            _mistThere = VisorFilm.Mist;
            _frostThere = VisorFilm.Grain;
            _mist = strength * VisorFilm.FullMist * VisorFilm.Now.Thick * _mistThere;
            _frost = strength * MathHelper.Clamp(WeatherState.VisorFrostGrain, 0f, 2f) * VisorFilm.FullGrain * VisorFilm.Now.Holds * _frostThere;
        }

        /// <summary>Across a hot reload (ReloadRecord.cs) the film goes on from where it was.</summary>
        internal static void Leave()
        {
            VisorFilm.State film = VisorFilm.Now;
            ReloadRecord.Leave("visor film", new[] { film.Dose, film.Wets, film.Thick, film.Holds, _hazeAir, _struckFrom.X, _struckFrom.Y, _struckFrom.Z });
        }

        internal static void Arrive()
        {
            if (!(ReloadRecord.Take("visor film", true) is float[] left) || left.Length != 8 || !Array.TrueForAll(left, v => v >= -1.01f && v <= VisorFilm.Most))
                return;

            VisorFilm.Now = new VisorFilm.State { Dose = Math.Max(left[0], 0f), Wets = MathHelper.Clamp(left[1], 0f, 1f), Thick = MathHelper.Clamp(left[2], 0f, 1f), Holds = MathHelper.Clamp(left[3], 0f, 1f) };
            // (These two with it: without the first it would be gone and come back over two seconds, without the second lie differently for a frame.)
            _hazeAir = MathHelper.Clamp(left[4], 0f, 1f);
            _struckFrom = new Vector3(left[5], left[6], left[7]);
        }

        // A path a drop has wiped mists over again in about a fifth of the time the whole film takes.
        private static float WipeSeconds => MathHelper.Clamp(WeatherState.VisorFrostBuild, 5f, 300f) * (9.4892f / 45f);

        private static Vector3 _easedAir, _easedFall;
        private static GlassGusts.Sum _gustSum;
        private static float _idleFor;      // seconds the visor has been down in rain weather with no rain reaching it and nothing left on it
        private static bool _waterStale;    // the water's picture on the graphics card is of water since thrown away: not to be shown

        /// <summary>The frame test (FrameTest.cs), in place of Step: the water stands still, and the visor is drawn if it was.</summary>
        internal static void Rests()
        {
            _draw = _drew;
        }

        private static bool _drew;      // whether there was a visor to draw in the last frame

        /// <summary>Once a frame, before anything is drawn. `level` is how hard it is raining (eased).</summary>
        public static void Step(Device device, float seconds, float level)
        {
            _draw = false;
            RestPictures(seconds);
            try
            {
                GrowIce(Math.Min(seconds, 0.25f));
                GrowSnow(Math.Min(seconds, 0.25f));
                GrowFilm(Math.Min(seconds, 0.25f), level);
            }
            catch
            {
            }

            if (Faults.Holds(Faults.VisorDrops) || device == null || _view == null)
                return;

            try
            {
                // The water is worked only while there is someone to see it and something for it to do. Not with the visor
                // out of view (the helmet open, or third person). And not, the visor down, once the rain has stopped
                // where the player is and the last of the water, its trails and the film the rain left have been gone a quarter
                // of a minute. (It used to be worked every frame for as long as the weather was rain, visor or no visor and
                // however dry.) When it is taken up again it starts dry, as it does after the rain has stopped. The film is
                // no part of this: it is kept all the time (GrowFilm), and drawn as it is whether the water is worked or not.
                // (So the paths wiped through it have to have closed as well before the water rests, or they would close in one
                // frame. And rain that turns to snow is rain that has stopped: what water there is dries off. It used to stop dead,
                // and its last picture stayed on the visor for as long as it snowed.)
                bool raining = _wanted, shown = _shown;
                bool works = shown && (raining || _running);
                bool idle = false;
                if (works)
                {
                    bool nothing = (level <= 0f || !raining) && VisorFilm.Now.Dose < 0.2f && DropSim.Visor.DropCount == 0;
                    _idleFor = nothing ? Math.Min(_idleFor + seconds, 120f) : 0f;
                    idle = _idleFor >= Math.Max(15f, WipeSeconds);
                }

                if (!works || idle)
                {
                    // No rain any more: next time it starts dry. The visor itself is still drawn.
                    if (_running)
                    {
                        _running = false;
                        _generation++;
                        _exposure = 0f;

                        // What water there was is thrown away, and its picture on the graphics card, which nothing wipes
                        // until the water is next worked, is not shown meanwhile (see WorldFinished).
                        DropSim.Visor.Clear();
                        _waterStale = true;
                    }

                    if (_waterStale || !shown) DropSim.RestVisor(seconds);
                    EaseFlow(seconds);
                    UpdateGrime(seconds, 0f, false);
                    _draw = _shown;
                    return;
                }

                _running = true;
                _waterStale = false;        // (stepped below, under a new number: the first thing that does is wipe its picture)
                _exposure += MathHelper.Clamp((raining ? _open : 0f) - _exposure, -seconds / 0.4f, seconds / 0.4f);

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
                // (With the test control, WeatherState.VisorHand, as many drops land as rain that hard would bring, as on glass: ShelterFeed.DropAmount. They were as
                // many as the real weather gives, which under a dry sky is a sixtieth of it: with the control at 1 nothing was to be seen of it for minutes.)
                float lands = WeatherState.RainDropAmountNow;
                if (!WeatherState.VisorAuto && WeatherState.RainDropAmountAuto)
                    lands = Math.Max(lands, WeatherState.AutoDropAmount(WeatherState.VisorHand) * MathHelper.Clamp(WeatherState.WeatherAir, 0f, 1f));
                Vector3 gust = Vector3.TransformNormal(GlassGusts.Gust, view);
                var input = new DropSim.Inputs
                {
                    Grid = _generation,
                    Camera = Vector3.Zero,
                    Up = up,
                    Air = _easedAir + GlassGusts.Pushes(gust, _easedAir),
                    Seconds = seconds,
                    Level = rain,
                    Amount = lands * RateShare * strength,
                    Burst = WeatherState.VisorAuto ? GlassGusts.Lands(ref _gustSum, fall, gust, seconds, level) : 0f,
                    Size = WeatherState.DropSizeNow,
                    Wander = WeatherState.RainWander,
                    Vary = WeatherState.RainVary,
                    Spread = WeatherState.RainSpread,
                    SmallGrip = WeatherState.RainSmallGrip,
                    Jag = WeatherState.RainJag,
                    Surfaces = _dome,
                    WipeSeconds = WipeSeconds,
                    Fall = _easedFall,
                    Lee = WeatherState.RainLee,
                    Slip = 1f / Math.Max(WeatherState.RainFriction, 0.1f),
                };

                bool water = DropSim.Step(DropSim.Visor, device, ref input);
                UpdateGrime(seconds, rain, water);
                _draw = _shown;
            }
            catch (Exception ex)
            {
                Plugin.Log("Visor rain stopped: " + ex + " " + Faults.Stop(Faults.VisorDrops, ex));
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

        // Drawing thread only, like the grime itself. Whether the grime has changed since it was last sent to the graphics
        // card (true to begin with: nothing has been sent); and whether it has come to rest, so that going through it
        // again would change nothing: 0 no, 1 every place is full, 2 every place is washed down to a third (see UpdateGrime).
        // Anything that is ever made to write to GrimeAt must set the first and clear the second.
        private static bool _grimeChanged = true;
        private static int _grimeStill;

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

            // Left alone, every place ends at the same value and stays there: full, where the rain washes more slowly
            // than the grime settles (rain under a quarter strength, or none), or washed down to a third, where it
            // washes faster. Once a whole pass has changed nothing the passes stop, until a drop wipes some off below or
            // the rain crosses from one side of that quarter to the other. (All sixty-five thousand places used to be
            // gone through every frame for ever.) With a margin either side of the quarter, where settling and washing
            // are nearly matched and a pass is always made.
            bool light = rain <= 0.2f, heavy = rain >= 0.3f;
            if (!((_grimeStill == 1 && light) || (_grimeStill == 2 && heavy)))
            {
                bool changed = false;
                for (int i = 0; i < grid.Length; i++)
                {
                    float was = grid[i];
                    float g = was + settle;
                    if (g > 0.33f)
                        g = Math.Max(0.33f, g - wash);
                    if (g > 1f)
                        g = 1f;
                    if (g != was)
                    {
                        grid[i] = g;
                        changed = true;
                    }
                }

                _grimeStill = changed ? 0 : light ? 1 : heavy ? 2 : 0;
                if (changed)
                    _grimeChanged = true;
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
                    {
                        grid[at] = 0.04f;
                        _grimeStill = 0;        // (it settles again from here: the passes above are wanted once more)
                        _grimeChanged = true;
                    }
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
    float4 head;    // xyz = where the eye is inside the dome, in the view's frame, metres (the head shifting in the helmet), w = how far ice has grown over the visor (0 none, 1 nearly all of it)
    float4 dirt;    // x = grime, y = scratches, z = breath fog now, w = how strongly the visor's own frame and tint show
    float4 focus;   // x = always 0 (see PSGlass); y, z = how far frost and mist have built up in full rain w = how much of the visor breath mists: 0 only in front of the mouth, 1 all of it
    float4 misc;    // x = seconds, for slow drift; y = which coarser copy of the wear suits this screen; z = metres one copy of the wear covers; w = colour fringing
    float4 fall;    // xyz = which way the rain has lately been travelling past the visor, in the view's frame (zero: evenly), w = the share that gets round as spray
    float4 iceA;    // ice on the visor: x = which growth this is (a number it is all made from), y = metres from one crystal to the next, z = how much it clouds and whitens the view, w = how far it bends it
    float4 iceB;    // xyz = how much there is of each kind: ferns, plates, rime
    float4 iceWind; // xy = which way across the visor the air is coming from, its length how hard (0 to 1)
    float4 snowA;   // snow landed on the visor: x = 1 if there is any, z = metres of the visor that its picture covers, w = how sharp it is (0 a soft blur with no shape, 1 solid white with a thin blurred rim)
};

Texture2D<float4> Scene : register(t0);
Texture2DArray<float4> Water : register(t1);
Texture2D<float> Grime : register(t2);
Texture2D<float4> Dirt : register(t4);     // a picture of lens dirt chosen in the menu, if any (more.w)
SamplerState Mirrored : register(s2);
Texture2D<float4> Light : register(t5);    // the world, lightly blurred
Texture2D<float4> Wide : register(t6);     // the world, heavily blurred
Texture2D<float> Snowed : register(t9);    // the snow that has landed on the visor and not yet melted: how thick it lies at each place (a third of it), kept by the plugin flake by flake

// What the visor does to the view, apart from the view (PSLayers), blurred as far as the visor is out of focus.
Texture2D<float4> Bends : register(t10);
Texture2D<float2> Lets : register(t11);
Texture2D<float4> Own : register(t12);

cbuffer Blur : register(b1)
{
    float4 blurStep;    // xy = from one look to the next, z = which coarser copy to read; for PSSoften z = the blur's width in looks, w = pairs of looks; for PSLayers xy = a pixel of the picture; for PSLay z = how much of the picture is the visor out of focus (1 all of it; below that it is laid over the sharp one)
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

" + Ice.Functions + @"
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

// At 4K a texel near level 9 covers hundreds of pixels. A bad average must
// never replace a clear sightline with a tile of invalid light. Valid HDR
// values are left alone.
float3 VisorFinite(float3 value, float3 fallback)
{
    return (asuint(value) & 0x7f800000u) == 0x7f800000u ? fallback : value;
}

float4 VisorOutput(float3 value, float3 original)
{
    return float4(clamp(VisorFinite(value, VisorFinite(original, 0.0)), 0.0, 60000.0), 1.0);
}

float4 PSBlur(VOut i) : SV_Target
{
    float3 sum = Scene.SampleLevel(Clamped, i.uv, blurStep.z).rgb * GAUSS[0];
    for (int k = 1; k < 5; k++)
        sum += (Scene.SampleLevel(Clamped, i.uv + blurStep.xy * k, blurStep.z).rgb + Scene.SampleLevel(Clamped, i.uv - blurStep.xy * k, blurStep.z).rgb) * GAUSS[k];
    return float4(clamp(VisorFinite(sum, 0.0), -60000.0, 60000.0), 1.0);
}

// Where the line of sight at a place of the picture passes through the dome, on the dome's map. The eye is not always at
// the dome's middle: the line is followed from where it is.
float2 OnDome(float2 uv, out float3 dir)
{
    dir = normalize(float3((uv.x * 2.0 - 1.0) * lens.x, (1.0 - uv.y * 2.0) * lens.y, -1.0));
    float along = dot(head.xyz, dir);
    float3 onDome = head.xyz + dir * (-along + sqrt(max(along * along - dot(head.xyz, head.xyz) + lens.z * lens.z, 0.0)));
    return onDome.xy;
}

// What lies on the visor at one place of it.
struct Film
{
    float water;    // how much of it is under water
    float2 rise;    // which way the water's surface slopes there
    float mist, frost;
    float share;    // the share of the rain that reaches it
};

// What changes only slowly from place to place of it.
struct Haze
{
    float share, hazeMist, hazeFrost, breath;
    float grip;     // how thick a trail must be to be seen: the glass is not everywhere alike
};

Haze HazeAt(float3 dir, float2 p)
{
    // Mist and frost gather with the water that reaches each part of the visor: most where the
    // rain falls square on it, a share where only spray gets round (the same sum as DropSim.Exposure;
    // the dome faces outwards along the line of sight).
    //
    // They gather at the rate the rain reaches each part: a part that takes a share of the rain is
    // where a part in full rain would be after the same share of the time (see WS_Rain in the
    // overlay shader, which does the same for windows). A wiped path fills in again at that rate too.
    // They come in patches: some places take them sooner, and run together as the film fills up.
    float hazeMist = 1.0, hazeFrost = 1.0, share = 1.0;
    if (dot(fall.xyz, fall.xyz) > 1e-4)
    {
        float facing = -dot(dir, fall.xyz);
        float fallsOn = max(facing, 0.0);
        share = max(saturate(fallsOn + fall.w * (0.35 + 0.325 * (facing + 1.0)) * (1.0 - fallsOn)), 0.02);
        float takes = (0.4 + 0.84 * Noise(p * 22.0) + 0.36 * Noise(p * 70.0)) * (0.67 + 0.67 * share);
        hazeFrost = (1.0 - pow(1.0 - saturate(focus.y), takes)) / max(focus.y, 1e-3);
        hazeMist = (1.0 - pow(1.0 - saturate(focus.z), takes)) / max(focus.z, 1e-3);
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

    Haze haze;
    haze.share = share;
    haze.hazeMist = hazeMist;
    haze.hazeFrost = hazeFrost;
    haze.breath = breath;
    haze.grip = lerp(0.03, 0.14, Noise(p * 450.0));
    return haze;
}

Film FilmOf(Haze haze, float2 p)
{
    float2 uv = p / lens.w;
    float4 here = Water.SampleLevel(Wrapped, float3(uv, more.y), 0);

    // Red is the moving drops, alpha the sitting ones, blue the trails, green where a drop has lately wiped.
    float fromDrops = smoothstep(0.02, 0.07, max(here.r, here.a));
    float fromTrail = smoothstep(haze.grip, haze.grip + 0.05, here.b);
    float water = max(fromDrops, fromTrail);

    // (Most of the visor is dry, and which way the water slopes is asked only where there is some.)
    float2 rise = float2(0.0, 0.0);
    [branch]
    if (water > 0.0)
    {
        float4 alongU = Water.SampleLevel(Wrapped, float3(uv + float2(look.x, 0), more.y), 0);
        float4 alongV = Water.SampleLevel(Wrapped, float3(uv + float2(0, look.x), more.y), 0);
        float height = max(max(here.r, here.b), here.a);
        rise = float2(max(max(alongU.r, alongU.b), alongU.a) - height, max(max(alongV.r, alongV.b), alongV.a) - height) / look.y;
    }

    float clear = 1.0 - max(pow(saturate(here.g), haze.share), water);
    Film film;
    film.water = water;
    film.rise = rise;
    film.mist = saturate(look.w * haze.hazeMist + haze.breath) * clear;
    film.frost = more.x * clear * haze.hazeFrost;
    film.share = haze.share;
    return film;
}

Film FilmAt(float3 dir, float2 p)
{
    return FilmOf(HazeAt(dir, p), p);
}

// A drop is a small lens: the world is seen through it from a little to one side, further the steeper its surface.
float2 BentByWater(Film film)
{
    return float2(film.rise.x * lens.y / lens.x, -film.rise.y) * (0.00006 * look.z * film.water);
}

float2 HeldBend(float2 bend)
{
    float size = length(bend);
    return bend * min(1.0, 0.45 / max(size, 1e-5));
}

float WaterDims(Film film)
{
    return lerp(1.0, 0.82, saturate(length(film.rise) * 0.0012) * film.water);
}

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
float3 SparkIn(float2 from, float reach, float water)
{
    float squeeze = 1.0 + 2.0 * look.z;
    float coarse = clamp(log2(squeeze) + 0.5, 1.5, 6.0);
    float3 lit = Scene.SampleLevel(Clamped, from, coarse).rgb;
    float3 wide = VisorFinite(Scene.SampleLevel(Clamped, from, 8.0).rgb, lit);
    float3 spark = max(lit - wide * 1.5, 0.0);
    return spark * (0.8 * squeeze * more.z * water * saturate(reach * 80.0));
}

// Ice. In the cold, with water in the air to make it of, ice grows over the visor: from its rim, where the glass is
// coldest and the frame gives it somewhere to start, in towards the middle, the last part to go. What grows is worked
// out (Ice.cs): crystals with arms and branches, flat plates, and patches of fine rime, as a relief. The view is
// seen through that relief as it is through water on the glass: bent by its slopes, so every crystal is a small odd
// lens and its edges catch the light; and clouded where the rime lies. Water running on the visor clears it.
struct Frozen
{
    float iced;         // how much of the place is ice
    float2 turned;      // how far it bends the view
    float clouds;       // how far the view through it is clouded (rime)
    float thick, lit;   // how much of it is white, and how its relief lies to the light
    float glint, rime;
};

Frozen IceOn(float2 uv, float2 p, Film film)
{
    Frozen o = (Frozen)0;
    float icy = head.w;
    [branch]
    if (icy > 0.004)
    {
        float2 fromMiddle = (uv - 0.5) * 2.0;
        float2 inFrame = fromMiddle - head.xy / max(lens.z, 1e-3) * 0.6;
        float rim = pow(pow(abs(inFrame.x), 4.0) + pow(abs(inFrame.y) * 1.04, 4.0), 0.25);
        float inward = saturate(1.08 - rim);
        // (More on the side of the visor that the wind and what it carries come at, less on the side turned from it: by the
        // same share as rain reaches each part of the visor.)
        icy *= lerp(0.5, 1.12, saturate(film.share));
        float size = max(iceA.y, 0.005), nudge = size * 0.012;
        float3 ice = IceAt(p, icy, inward, iceWind.xy, iceB.xyz, size, iceA.x);

        [branch]
        if (ice.y > 0.003)
        {
            float2 slope = float2(IceAt(p + float2(nudge, 0.0), icy, inward, iceWind.xy, iceB.xyz, size, iceA.x).x - ice.x,
                                  IceAt(p + float2(0.0, nudge), icy, inward, iceWind.xy, iceB.xyz, size, iceA.x).x - ice.x) / 0.012;
            o.iced = ice.y * (1.0 - film.water);
            float2 turned = float2(slope.x * lens.y / lens.x, -slope.y) * (0.0045 * iceA.w * o.iced);
            o.turned = turned * min(1.0, 0.07 / max(length(turned), 1e-5));

            o.clouds = saturate(ice.z * iceA.z * 1.15);
            // Ice is white where it is thick, and a relief shows as one: each arm and face is brighter on the side turned
            // to the light and darker on the side turned from it (the light taken as coming from up and to the left, as
            // the sky mostly does), which is what lets a crystal be seen as a solid thing and not a pale mark.
            o.lit = clamp(dot(slope, float2(0.55, -0.83)) * 0.55, -0.5, 0.9);
            float thick = saturate(ice.x * 1.7) * saturate(iceA.z * 1.25);
            o.thick = thick * (1.0 - 0.5 * ice.z);
            float3 facing = normalize(float3(-slope * 0.55, 1.0));
            o.glint = pow(saturate(dot(facing, float3(-0.37, 0.52, 0.77))), 22.0) * saturate(length(slope) * 1.6);
            o.rime = ice.z;
        }
    }

    return o;
}

// Snow landed on the visor. Every flake that has hit it and stuck is there, as a lump of snow where it landed (the
// plugin keeps them: see GrowSnow), and they lie on one another: where many have landed the lumps have run together
// into a clump, thicker the more of them there are. It melts from its thin edges inwards.
//
// Seen as wet snow on glass is. Thin, at the edge of a lump, it only smears the view behind. Thicker, it is white,
// and is seen by the light that comes THROUGH it from the far side: bright against the sky, dull against dark ground
// or in shadow. Thicker still it stops that light: the heart of a clump goes grey and then dark, and a visor
// plastered with it is a visor that cannot be seen out of. (snowA.w: how much of it is the solid white. At nothing it
// is all soft blur; high, white right up to a thin rim.)
//
// x = how much it smears the view, y = how much of the place is solid snow, z = how much of the light behind comes through that.
float3 SnowOn(float2 p, float water)
{
    float2 on = p / max(snowA.z, 0.01) + 0.5;
    const float one = 1.0 / 384.0;
    float lies = Snowed.SampleLevel(Clamped, on, 0) * 3.0;
    float3 o = float3(0.0, 0.0, 0.0);
    [branch]
    if (lies > 0.004)
    {
        float2 slope = float2(Snowed.SampleLevel(Clamped, on + float2(one, 0.0), 0) - Snowed.SampleLevel(Clamped, on - float2(one, 0.0), 0),
                              Snowed.SampleLevel(Clamped, on + float2(0.0, one), 0) - Snowed.SampleLevel(Clamped, on - float2(0.0, one), 0)) * 3.0;
        // (Its own fine grain, so a lump has a crisp uneven edge and a rough face, not the smooth round of how it is kept.)
        float rough = lies * (0.8 + 0.4 * IceNoise(p * 2600.0)) + (IceNoise(p * 900.0) - 0.5) * 0.10 * saturate(lies * 5.0);
        o.x = smoothstep(0.02, 0.20, rough) * (1.0 - water);
        float edge = lerp(0.07, 0.24, saturate(snowA.w)), soften = lerp(0.30, 0.07, saturate(snowA.w));
        o.y = smoothstep(edge, edge + soften, rough) * lerp(0.6, 1.0, saturate(snowA.w)) * (1.0 - water);
        // (How much light gets through: nearly all of it through a single flake, a sixth through a deep clump: only where
        // several lie on one another does it begin to stop the light. And a little relief, from which way its face slopes.)
        float lets = 0.16 + 0.84 * exp(-1.1 * max(rough - 0.75, 0.0));
        float relief = 1.0 + clamp(dot(slope, float2(0.5, -0.8)) * 0.8, -0.18, 0.28);
        o.z = lets * relief;
    }

    return o;
}

// Ice and snow are written out here, and the bloom of the grime in PSGlass, though IceOn, SnowOn and GrimeBloom say the same
// for the visor out of focus: with these three called instead, the compiler puts the sums in another order and the last bit
// of a few pixels changes. The picture in focus is to be the one it always was, to the bit.
float4 PS(VOut i) : SV_Target
{
    // Where this pixel's line of sight passes through the dome, on the dome's map.
    float3 dir;
    float2 p = OnDome(i.uv, dir);
    Film film = FilmAt(dir, p);
    float water = film.water, mist = film.mist, frost = film.frost, share = film.share;
    float2 rise = film.rise;
    float cover = saturate(max(water, max(mist, frost * 0.7)));

    // (The slight bending of the whole view towards the visor's edge, and the colour fringing, are
    // not done here. They move the whole picture, so as part of what the visor added they put a
    // blurred light or dark edge round everything near the rim of the view. They go on last.)
    float2 at = i.uv;

    // A drop is a small lens: the world is seen through it from a little to one side, further the
    // steeper its surface. Frost breaks the view up finely.
    float2 bend = float2(rise.x * lens.y / lens.x, -rise.y) * (0.00006 * look.z * water);
    bend += (float2(Noise(p * 2600.0), Noise(p * 2600.0 + 37.0)) - 0.5) * (0.006 * frost * look.z);
    bend = HeldBend(bend);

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
        color += SparkIn(at + bend, reach, water);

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

    // Ice. In the cold, with water in the air to make it of, ice grows over the visor: from its rim, where the glass is
    // coldest and the frame gives it somewhere to start, in towards the middle, the last part to go. What grows is worked
    // out (Ice.cs): crystals with arms and branches, flat plates, and patches of fine rime, as a relief. The view is
    // seen through that relief as it is through water on the glass: bent by its slopes, so every crystal is a small odd
    // lens and its edges catch the light; and clouded where the rime lies. Water running on the visor clears it.
    float icy = head.w;
    [branch]
    if (icy > 0.004)
    {
        float2 fromMiddle = (i.uv - 0.5) * 2.0;
        float2 inFrame = fromMiddle - head.xy / max(lens.z, 1e-3) * 0.6;
        float rim = pow(pow(abs(inFrame.x), 4.0) + pow(abs(inFrame.y) * 1.04, 4.0), 0.25);
        float inward = saturate(1.08 - rim);
        // (More on the side of the visor that the wind and what it carries come at, less on the side turned from it: by the
        // same share as rain reaches each part of the visor.)
        icy *= lerp(0.5, 1.12, saturate(share));
        float size = max(iceA.y, 0.005), nudge = size * 0.012;
        float3 ice = IceAt(p, icy, inward, iceWind.xy, iceB.xyz, size, iceA.x);

        [branch]
        if (ice.y > 0.003)
        {
            float2 slope = float2(IceAt(p + float2(nudge, 0.0), icy, inward, iceWind.xy, iceB.xyz, size, iceA.x).x - ice.x,
                                  IceAt(p + float2(0.0, nudge), icy, inward, iceWind.xy, iceB.xyz, size, iceA.x).x - ice.x) / 0.012;
            float iced = ice.y * (1.0 - water);
            float2 turned = float2(slope.x * lens.y / lens.x, -slope.y) * (0.0045 * iceA.w * iced);
            turned *= min(1.0, 0.07 / max(length(turned), 1e-5));

            float3 sharp = Scene.SampleLevel(Clamped, at + turned, min(length(turned) * 40.0, 2.5)).rgb;
            float3 soft = lerp(Light.SampleLevel(Clamped, at + turned, 0).rgb, Wide.SampleLevel(Clamped, at + turned, 0).rgb, 0.65);
            float3 whole = VisorFinite(Scene.SampleLevel(Clamped, at, 8.5).rgb, soft);
            float all = dot(whole, float3(0.3, 0.5, 0.2)), near = dot(soft, float3(0.3, 0.5, 0.2));
            float3 pale = (all * 0.5 + near * 0.5) * float3(0.86, 0.93, 1.0);

            // The patches of rime: the view behind clouded, as through frosted glass.
            float3 seen = lerp(sharp, soft * 0.80 + pale * 0.20, saturate(ice.z * iceA.z * 1.15));
            // The crystals themselves: ice is white where it is thick, and a relief shows as one: each arm and face is
            // brighter on the side turned to the light and darker on the side turned from it (the light taken as coming
            // from up and to the left, as the sky mostly does), which is what lets a crystal be seen as a solid thing and
            // not a pale mark.
            float lit = clamp(dot(slope, float2(0.55, -0.83)) * 0.55, -0.5, 0.9);
            float thick = saturate(ice.x * 1.7) * saturate(iceA.z * 1.25);
            seen = lerp(seen, (soft * 0.35 + pale * 0.95 + 0.0008) * (1.0 + lit), thick * (1.0 - 0.5 * ice.z));
            // And their faces and edges catching the light.
            float3 facing = normalize(float3(-slope * 0.55, 1.0));
            float glint = pow(saturate(dot(facing, float3(-0.37, 0.52, 0.77))), 22.0) * saturate(length(slope) * 1.6);
            seen += glint * (all * 0.9 + near * 0.6 + 0.001) * float3(0.92, 0.97, 1.0) * (0.35 + 0.65 * saturate(iceA.z)) * (1.0 - 0.75 * ice.z);

            color = lerp(color, seen, iced);
            cover = max(cover, iced);
        }
    }

    // Snow landed on the visor. Every flake that has hit it and stuck is there, as a lump of snow where it landed (the
    // plugin keeps them: see GrowSnow), and they lie on one another: where many have landed the lumps have run together
    // into a clump, thicker the more of them there are. It melts from its thin edges inwards.
    //
    // Seen as wet snow on glass is. Thin, at the edge of a lump, it only smears the view behind. Thicker, it is white,
    // and is seen by the light that comes THROUGH it from the far side: bright against the sky, dull against dark ground
    // or in shadow. Thicker still it stops that light: the heart of a clump goes grey and then dark, and a visor
    // plastered with it is a visor that cannot be seen out of. (snowA.w: how much of it is the solid white. At nothing it
    // is all soft blur; high, white right up to a thin rim.)
    [branch]
    if (snowA.x > 0.5)
    {
        float2 on = p / max(snowA.z, 0.01) + 0.5;
        const float one = 1.0 / 384.0;
        float lies = Snowed.SampleLevel(Clamped, on, 0) * 3.0;
        [branch]
        if (lies > 0.004)
        {
            float2 slope = float2(Snowed.SampleLevel(Clamped, on + float2(one, 0.0), 0) - Snowed.SampleLevel(Clamped, on - float2(one, 0.0), 0),
                                  Snowed.SampleLevel(Clamped, on + float2(0.0, one), 0) - Snowed.SampleLevel(Clamped, on - float2(0.0, one), 0)) * 3.0;
            // (Its own fine grain, so a lump has a crisp uneven edge and a rough face, not the smooth round of how it is kept.)
            float rough = lies * (0.8 + 0.4 * IceNoise(p * 2600.0)) + (IceNoise(p * 900.0) - 0.5) * 0.10 * saturate(lies * 5.0);
            float smear = smoothstep(0.02, 0.20, rough) * (1.0 - water);
            float edge = lerp(0.07, 0.24, saturate(snowA.w)), soften = lerp(0.30, 0.07, saturate(snowA.w));
            float middle = smoothstep(edge, edge + soften, rough) * lerp(0.6, 1.0, saturate(snowA.w)) * (1.0 - water);

            float3 soft = lerp(Light.SampleLevel(Clamped, at, 0).rgb, Wide.SampleLevel(Clamped, at, 0).rgb, 0.7);
            float all = dot(VisorFinite(Scene.SampleLevel(Clamped, at, 8.5).rgb, soft), float3(0.3, 0.5, 0.2)), near = dot(soft, float3(0.3, 0.5, 0.2));
            color = lerp(color, soft * 0.94 + all * 0.05, smear * 0.85);
            // (How much light gets through: nearly all of it through a single flake, a sixth through a deep clump. And a
            // little relief, from which way its face slopes.)
            // (A single flake is thin: it glows with the brightest light there is behind it, white. Only where several
            // lie on one another does it begin to stop the light.)
            float lets = 0.16 + 0.84 * exp(-1.1 * max(rough - 0.75, 0.0));
            float relief = 1.0 + clamp(dot(slope, float2(0.5, -0.8)) * 0.8, -0.18, 0.28);
            float3 through = ((soft * 0.35 + max(near, all) * 0.95 * float3(0.95, 0.97, 1.0)) * 1.15 + 0.0006) * lets * relief;
            color = lerp(color, through, middle);
            cover = max(cover, max(smear * 0.85, middle));
        }
    }

    // Everything here is the water on the visor; where there is none, the world as it is. The
    // visor's own glass (grime, scratches, frame) is drawn over this afterwards, in PSGlass, from a
    // fresh copy of the picture that has this water in it: so a drop holding a bright light is
    // itself a bright thing for the grime and the scratches around it to catch.
    float3 world = Scene.SampleLevel(Clamped, at, 0).rgb;
    color = lerp(world, color, cover);
    return VisorOutput(color, world);
}

// Grime: dust on the outside. How much is left at this spot comes from the plugin
// (settling, washed by rain, wiped by running drops). What it looks like comes from a picture
// of lens dirt chosen in the menu, laid over the dome (half a metre of it wide, mirrored beyond
// that), its brightness taken as how thick the dirt is and its colour kept; or, with none
// chosen, from the built-in pattern. (`coarser`: read that many copies further down.)
float GrimeOn(float2 p, float coarser, out float3 tint)
{
    float kept = Grime.SampleLevel(Clamped, p / 1.2 + 0.5, 0);
    float4 worn = Worn.SampleLevel(Wrapped, p / misc.z, misc.y + coarser);
    float thick = worn.r * 1.6;
    tint = float3(1, 1, 1);
    if (more.w > 0.5)
    {
        float3 picture = Dirt.SampleLevel(Mirrored, p / float2(0.50, 0.28125) + 0.5, misc.y + coarser).rgb;
        float bright = dot(picture, float3(0.3, 0.5, 0.2));
        thick = saturate((bright - 0.05) * 2.6);
        tint = clamp(picture / max(bright, 0.04), 0.5, 1.9);
    }

    return saturate(dirt.x * kept * thick);
}

// Grime does not blur the view. It catches light: a bright point right here or close by (a
// drop with a lamp in it, a lamp itself) blooms on the dust around it, in the dust's own shape
// and colour. Gathered at three widths from rings of looks, so it is round and soft, and it
// reaches only a little way: it is a bloom round each bright point, not a flare across the view.
float3 GrimeBloom(float2 at, float3 whole)
{
    float2 round = float2(lens.y / lens.x, 1.0);                // a circle in the picture's coordinates
    float3 bloom = float3(0, 0, 0);
    for (int g = 0; g < 6; g++)
    {
        float a = g * 1.0472 + 0.3;
        float2 way = float2(cos(a), sin(a)) * round;
        bloom += max(Scene.SampleLevel(Clamped, at + way * 0.0035, 1.5).rgb - whole * 1.6, 0.0) * 0.45
               + max(Scene.SampleLevel(Clamped, at + way * 0.0090, 2.5).rgb - whole * 1.6, 0.0) * 0.33
               + max(Scene.SampleLevel(Clamped, at + way * 0.0200, 3.5).rgb - whole * 1.6, 0.0) * 0.22;
    }

    return bloom;
}

// Scratches: fine lines in the visor, running every way. A scratch throws light sideways,
// across itself, so each is lit by whatever bright lies across it: around a lamp, or a drop
// with a lamp in it, the scratches that run round it light up, as arcs.
float3 ScratchLight(float2 at, float2 p, float3 whole)
{
    // The scratches are read at their finest: a coarser copy would average their directions away.
    float4 fine = Worn.SampleLevel(Wrapped, p / misc.z, min(misc.y, 1.0));
    float mark = fine.g;
    float3 caught = float3(0, 0, 0);

    [branch]
    if (mark > 0.02)
    {
        float2 across = normalize(fine.ba * 2.0 - 1.0 + 1e-4);
        float2 sideways = float2(across.x * (lens.y / lens.x), -across.y);
        for (int n = 1; n <= 3; n++)
        {
            float far = 0.015 * n * n;
            caught += (max(Scene.SampleLevel(Clamped, at + sideways * far, 2.5).rgb - whole * 1.6, 0.0)
                     + max(Scene.SampleLevel(Clamped, at - sideways * far, 2.5).rgb - whole * 1.6, 0.0)) / n;
        }

        caught *= mark;
    }

    return caught * (0.5 * dirt.y);
}

// The second pass: the visor's own glass. `Scene` here is the picture with the water already on it.
float4 PSGlass(VOut i) : SV_Target
{
    float3 dir;
    float2 p = OnDome(i.uv, dir);
    float2 fromMiddle = (i.uv - 0.5) * 2.0;

    // In focus, this is the last pass, so the bending of the view towards the edge and the colour
    // fringing are done here. (focus.x is always 0 now; the choice stays, as without it the compiler rounds otherwise.)
    bool last = focus.x <= 0.001;
    float2 at = last ? Bent(i.uv) : i.uv;
    float2 fringe = last ? Fringe(i.uv) : float2(0, 0);

    float coarse = more.z;
    float3 color = float3(Scene.SampleLevel(Clamped, at + fringe, 0).r, Scene.SampleLevel(Clamped, at, 0).g, Scene.SampleLevel(Clamped, at - fringe, 0).b);

    float3 original = color;
    float3 whole = VisorFinite(Scene.SampleLevel(Clamped, at, 8.5).rgb, original);
    float2 round = float2(lens.y / lens.x, 1.0);                // a circle in the picture's coordinates

    // ---- grime: dust on the outside. How much is left at this spot comes from the plugin
    // (settling, washed by rain, wiped by running drops). What it looks like comes from a picture
    // of lens dirt chosen in the menu, laid over the dome (half a metre of it wide, mirrored beyond
    // that), its brightness taken as how thick the dirt is and its colour kept; or, with none
    // chosen, from the built-in pattern.
    float3 tint;
    float grime = GrimeOn(p, 0.0, tint);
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
        float3 caught = ScratchLight(at, p, whole);
        color += caught;
    }

    // The frame goes on last of all.
    if (focus.x <= 0.001)
        color = Framed(color, fromMiddle);

    return VisorOutput(color, original);
}

// ---- the visor out of focus ----
//
// The eye is set on the world, far off, and the visor is a hand's width away: every point of the world is seen through a
// small round piece of the visor at once. So what is blurred is the visor, never the world. What each place of the visor
// does to the view is worked out by itself, holding none of the world (PSLayers): how much of it shows straight through,
// how much is seen bent through water or ice, how far mist and grain scatter it, and the light that is the visor's own.
// Those are blurred (PSSoften), and laid once over the sharp world (PSLay). A share of the world is only ever weighed, never
// taken away and put back elsewhere, so nothing in it can get a rim, a double or a dark patch from the blur.
//
// (What used to be blurred was the picture with the visor less the world. Wherever the visor dimmed, misted or bent the
// view that held the world itself with a minus sign: a blurred world was taken off the sharp one and a second put on.)
static const float LAMP = 2.5;              // so many times the light of the view at large, and it is a lamp: seen in drops and ice as a spark of theirs, and no longer as part of the view through them
static const float SCATTER_MOST = 40.0;     // pixels: the widest that mist and grain scatter the view

struct Layers
{
    float4 bends : SV_Target0;      // seen through drops and ice: xy = from how far aside, z = the squares of how far, summed (with xy: how widely they are spread), w = how much; xyz weighed by w
    float2 lets : SV_Target1;       // seen straight through: x = how much, y = how far scattered, weighed by x
    float4 own : SV_Target2;        // the visor's own light
};

// One bad number in the world spoils every coarser copy round it. The world at a place then: the coarsest copy that is sound there.
float3 Sound(float2 at, float level, float3 value)
{
    [branch]
    if (any((asuint(value) & 0x7f800000u) == 0x7f800000u))
    {
        value = 0.0;
        [loop]
        for (float l = min(floor(level), 7.0); l >= 0.0; l -= 1.0)
        {
            float3 finer = Scene.SampleLevel(Clamped, at, l).rgb;
            if (all((asuint(finer) & 0x7f800000u) != 0x7f800000u))
            {
                value = finer;
                break;
            }
        }
    }

    return value;
}

// The light of the view at large, with the same care: where that copy is bad, the mean of sound places all round.
float3 WholeView(float2 at, float3 beside)
{
    float3 whole = Scene.SampleLevel(Clamped, at, 8.5).rgb;
    [branch]
    if (any((asuint(whole) & 0x7f800000u) == 0x7f800000u))
    {
        whole = beside;
        [loop]
        for (int n = 0; n < 8; n++)
        {
            float a = n * 0.7854 + 0.2;
            float2 there = at + float2(cos(a), sin(a)) * float2(0.08, 0.14) * (1 + (n & 1));
            whole += Sound(there, 5.0, Scene.SampleLevel(Clamped, there, 5.0).rgb);
        }

        whole /= 9.0;
    }

    return whole;
}

// A quarter of the picture's size each way, from all sixteen places in each of its pixels: with fewer, small drops come and go
// while the head moves, and some that hold a lamp are missed altogether. In eight pairs, each beside one place for the ice: those
// from blurStep.z to before blurStep.w.
Layers PSLayers(VOut i)
{
    float2 pixel = blurStep.xy;
    float3 beside = Sound(i.uv, 4.0, Scene.SampleLevel(Clamped, i.uv, 5.0).rgb);
    float3 whole = WholeView(i.uv, beside);
    const float3 GREY = float3(0.3, 0.5, 0.2);
    float all = dot(whole, GREY), near = dot(beside, GREY);

    // (What changes slowly is asked once, in the middle; the grime from a copy as coarse as these pixels.)
    float3 middle;
    float2 centre = OnDome(i.uv, middle);
    Haze haze = HazeAt(middle, centre);
    float3 tint;
    float grime = GrimeOn(centre, 2.0, tint);
    float clean = 1.0 - 0.08 * grime;

    // (The ice is outside the loop, as four of it take the compiler minutes. So while there is any, this is drawn once for
    // each of its eight places and added up: with one look a pixel its arms came out as speckles.)
    Frozen frozen = (Frozen)0;
    [branch]
    if (head.w > 0.004)
    {
        float3 dir;
        float2 uv = i.uv + (float2((int)blurStep.z & 1, (int)blurStep.z >> 1) * float2(2.0, 1.0) - float2(1.0, 1.5)) * pixel;
        float2 p = OnDome(uv, dir);
        Film film = (Film)0;
        film.share = haze.share;
        frozen = IceOn(uv, p, film);
    }

    float4 bends = 0.0;
    float2 lets = 0.0;
    float3 own = 0.0;

    // (Most of the visor is dry. Four looks, which between them touch every place of the water's map that lies in this pixel,
    // tell whether there is any water in it; where there is none, four places are enough for all else.)
    int first = (int)blurStep.z * 2, end = (int)blurStep.w * 2, each = 1;
    [branch]
    if (end - first == 16)
    {
        float most = 0.0;
        [unroll]
        for (int q = 0; q < 4; q++)
        {
            float3 somewhere;
            float4 lies = Water.SampleLevel(Wrapped, float3(OnDome(i.uv + (float2(q & 1, q >> 1) * 2.0 - 1.0) * pixel, somewhere) / lens.w, more.y), 0);
            most = max(most, max(max(lies.r, lies.b), lies.a));
        }

        [flatten]
        if (most < 0.0005)
        {
            end = 4;
            each = 4;
        }
    }

    [loop]
    for (int n = first; n < end; n++)
    {
        float2 uv = i.uv + (each > 1 ? float2(n & 1, n >> 1) * 2.0 - 1.0 : float2(n & 3, n >> 2) - 1.5) * pixel;
        float3 dir;
        float2 p = OnDome(uv, dir);
        Film film = FilmOf(haze, p);

        // Drops and runs.
        float2 bend = HeldBend(BentByWater(film));
        float reach = length(bend);
        float bent = film.water * WaterDims(film);
        float2 aside = bend;
        float spread = reach * reach;
        float3 light = 0.0;
        [branch]
        if (film.water > 0.01 && reach > 0.002)
            light = VisorFinite(SparkIn(uv + bend, reach, film.water), 0.0) * film.water;

        // Mist, breath and grain. In focus they show the view mixed from sharp, blurred and broken up by the grain, and as thick
        // as it gets on a visor in the rain nothing can be read through that. Out of focus the eye looks past it: the view is
        // softened a little, once and evenly (two blurs over one another are what gave everything a second outline), and what
        // is seen of the mist is a pale veil over it, of the light of the whole view, so that no lamp gets a halo from it.
        // (0.03: a sixth of the width of the blur and the grain in focus. 12 and 196: the squares of the widths, in pixels, of
        // the light and the heavy blur there. 0.21: how far the grain's noise strays, for a noise that runs from 0 to 1.)
        float straight = 1.0 - film.water;
        float veil = saturate(film.mist * 1.25);
        float grain = 0.21 * 0.006 * film.frost * look.z;
        float shown = saturate(max(film.mist, film.frost * 0.7));
        float scatter = 0.03 * pow(shown, 4.0) * (grain * grain * 0.5 * dot(1.0 / (pixel * pixel), 1.0)
                      + veil * lerp(12.0, 196.0, saturate(film.mist * 1.6 - 0.3)));
        float iced = frozen.iced * straight, milk = 0.18 * veil * shown * straight;
        straight -= milk;
        light += milk * whole * min(near / max(all, 1e-4), 1.1);

        // Ice.
        [branch]
        if (iced > 0.0)
        {
            float3 pale = (all * 0.5 + near * 0.5) * float3(0.86, 0.93, 1.0);
            float thin = 1.0 - frozen.thick, white = 0.35 * frozen.thick * (1.0 + frozen.lit);
            float through = iced * (thin * (1.0 - 0.2 * frozen.clouds) + white);
            float clouded = saturate((thin * 0.8 * frozen.clouds + white) / max(thin * (1.0 - 0.2 * frozen.clouds) + white, 1e-3));
            float3 shines = thin * frozen.clouds * 0.2 * pale + frozen.thick * (pale * 0.95 + 0.0008) * (1.0 + frozen.lit)
                + frozen.glint * (all * 0.9 + near * 0.6 + 0.001) * float3(0.92, 0.97, 1.0) * (0.35 + 0.65 * saturate(iceA.z)) * (1.0 - 0.75 * frozen.rime);

            // What a crystal catches of a lamp is a spark on the crystal, and stays with it. (Seen with the rest of the view
            // through the ice, spread as wide as that is, it is gone.)
            shines += max(VisorFinite(Scene.SampleLevel(Clamped, uv + frozen.turned, 3.0).rgb, 0.0) - whole * LAMP, 0.0) * (thin * (1.0 - frozen.clouds));

            float rest = 1.0 - iced;
            straight *= rest;
            light = light * rest + shines * iced;
            float before = bent * rest;
            bent = before + through;
            float mine = through / max(bent, 1e-4);
            aside = lerp(aside, frozen.turned, mine);
            // (0.36: a look at the ice stands for the places round it, whose slopes differ by most of their own size. Without
            // it a lamp behind the rim of a crystal draws a thin bright line through the soft picture.)
            float soft = pixel.x * (12.0 + 12.0 * clouded);
            spread = lerp(spread, dot(frozen.turned, frozen.turned) * 1.36 + soft * soft, mine);
        }

        // Snow.
        [branch]
        if (snowA.x > 0.5)
        {
            float3 snow = SnowOn(p, film.water);
            float smears = snow.x * 0.85, open = 1.0 - snow.y;
            scatter += smears * 150.0;
            light += smears * 0.05 * all;
            straight *= (1.0 - 0.06 * smears) * open;
            bent *= (1.0 - 0.06 * smears) * open;
            float3 through = ((beside * 0.35 + max(near, all) * 0.95 * float3(0.95, 0.97, 1.0)) * 1.15 + 0.0006) * snow.z;
            light = light * open + through * snow.y;
        }

        // Grime and scratches, over all of it.
        light *= clean;
        [branch]
        if (dirt.y > 0.001)
            light += VisorFinite(ScratchLight(uv, p, whole), 0.0);

        bent *= clean;
        straight *= clean;
        bends += float4(aside, spread, 1.0) * bent;
        lets += float2(1.0, min(sqrt(scatter) / SCATTER_MOST, 1.0)) * straight;
        own += light;
    }

    own *= each;
    [branch]
    if (grime > 0.001)
        own += (VisorFinite(GrimeBloom(i.uv, whole), 0.0) * 0.37 + whole * 0.03) * tint * (grime * 2.0 * (blurStep.w - blurStep.z));

    Layers o;
    o.bends = bends * (0.0625 * each);
    o.lets = lets * (0.0625 * each);
    o.own = float4(clamp(VisorFinite(own * 0.0625, 0.0), 0.0, 60000.0), 1.0);
    return o;
}

// One direction of a true Gaussian blur of all three, two looks at a time.
Layers PSSoften(VOut i)
{
    float4 bends = Bends.SampleLevel(Clamped, i.uv, 0);
    float2 lets = Lets.SampleLevel(Clamped, i.uv, 0);
    float3 own = Own.SampleLevel(Clamped, i.uv, 0).rgb;
    float sum = 1.0, falls = -0.5 / (blurStep.z * blurStep.z);
    [loop]
    for (int k = 0; k < (int)blurStep.w; k++)
    {
        float a = 2.0 * k + 1.0, b = a + 1.0;
        float wa = exp(a * a * falls), wb = exp(b * b * falls), w = wa + wb;
        float2 off = blurStep.xy * (a + wb / max(w, 1e-20));
        bends += (Bends.SampleLevel(Clamped, i.uv + off, 0) + Bends.SampleLevel(Clamped, i.uv - off, 0)) * w;
        lets += (Lets.SampleLevel(Clamped, i.uv + off, 0) + Lets.SampleLevel(Clamped, i.uv - off, 0)) * w;
        own += (Own.SampleLevel(Clamped, i.uv + off, 0).rgb + Own.SampleLevel(Clamped, i.uv - off, 0).rgb) * w;
        sum += 2.0 * w;
    }

    Layers o;
    o.bends = bends / sum;
    o.lets = lets / sum;
    o.own = float4(clamp(VisorFinite(own / sum, 0.0), 0.0, 60000.0), 1.0);
    return o;
}

// A coarser copy of the world read smoothly (a cubic spline, in four looks), so that its own pixels do not show.
float3 Smoothly(float2 at, float level)
{
    float wide, tall, levels;
    Scene.GetDimensions((uint)level, wide, tall, levels);
    float2 size = float2(wide, tall), place = at * size - 0.5, f = frac(place), base = place - f + 0.5;
    float2 g = 1.0 - f, w0 = g * g * g / 6.0, w3 = f * f * f / 6.0, w1 = 2.0 / 3.0 - 0.5 * f * f * (2.0 - f);
    float2 low = w0 + w1, high = 1.0 - low;
    float2 a = (base - 1.0 + w1 / low) / size, b = (base + 1.0 + w3 / high) / size;
    return (Scene.SampleLevel(Clamped, a, level).rgb * low.x + Scene.SampleLevel(Clamped, float2(b.x, a.y), level).rgb * high.x) * low.y
         + (Scene.SampleLevel(Clamped, float2(a.x, b.y), level).rgb * low.x + Scene.SampleLevel(Clamped, b, level).rgb * high.x) * high.y;
}

// The world blurred by `wide` pixels, evenly for any width from nothing up. (A copy at level n read smoothly is blurred by
// 0.645 * 2^n; between two of them, and below the first, mixed so that the width comes out right.)
float3 Scattered(float2 at, float wide, float3 sharp)
{
    float level = log2(max(wide, 0.01) / 0.645);
    float3 seen;
    [branch]
    if (level <= 0.0)
        seen = lerp(sharp, Smoothly(at, 0.0), exp2(2.0 * level));
    else
        seen = lerp(Smoothly(at, floor(level)), Smoothly(at, floor(level) + 1.0), (exp2(2.0 * frac(level)) - 1.0) / 3.0);
    return Sound(at, level, seen);
}

float3 SeenAt(float2 at, float3 sharp)
{
    float2 lets = Lets.SampleLevel(Clamped, at, 0);
    float4 bends = Bends.SampleLevel(Clamped, at, 0);
    float3 color = sharp;
    float wide = lets.y / max(lets.x, 0.004) * SCATTER_MOST;
    [branch]
    if (wide > 0.15)
        color = Scattered(at, wide, sharp);
    color *= lets.x;

    // Through the drops: from where they look on the whole, and as widely blurred as the places they look at lie apart. A
    // drop that is large against the blur stays a lens; of a thin run, whose two sides bend the view opposite ways, a soft
    // streak is left of the light all round.
    [branch]
    if (bends.w > 0.002)
    {
        float2 aside = bends.xy / bends.w;
        // (The mean of the squares less the square of the mean. The fiftieth added hides the rounding of the two.)
        float apart = sqrt(max(bends.z / bends.w - dot(aside, aside), 0.0) + 0.0004 * dot(aside, aside));
        float3 through = Scattered(at + aside, clamp(apart * 0.7 / blurStep.x, 0.5, 200.0), sharp);
        color += min(through, VisorFinite(Scene.SampleLevel(Clamped, at, 8.5).rgb * LAMP, through)) * bends.w;
    }

    return color + Own.SampleLevel(Clamped, at, 0).rgb;
}

// The visor, out of focus, over the sharp world. Then the frame.
float4 PSLay(VOut i) : SV_Target
{
    float2 at = Bent(i.uv);
    float2 fringe = Fringe(i.uv);
    float3 original = float3(Scene.SampleLevel(Clamped, at + fringe, 0).r, Scene.SampleLevel(Clamped, at, 0).g, Scene.SampleLevel(Clamped, at - fringe, 0).b);
    float3 color = float3(SeenAt(at + fringe, original).r, SeenAt(at, original).g, SeenAt(at - fringe, original).b);
    return float4(VisorOutput(Framed(color, (i.uv - 0.5) * 2.0), original).rgb, blurStep.z);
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
            public Vector4 Lens, Look, More, Head, Dirt, Focus, Misc, Fall, IceA, IceB, IceWind, SnowA;
        }

        private static Device _device;
        private static DeviceContext _context;
        private static VertexShader _vs;
        private static PixelShader _ps, _psGlass, _psBake, _psBlur, _psLayers, _psSoften, _psLay;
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
                Texture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = Width, Height = Height, ArraySize = 1, MipLevels = 1, Format = format,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                }), "Visor.Texture");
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

        // The world blurred, lightly and heavily; and what the visor does to the view, apart from the view (its own light goes
        // into the two of `_far`: the heavily blurred world is done with by then, or was never wanted).
        private static Pane[] _light, _far, _bends, _lets;

        // One pass of a blur: `source` into `into`, stepping by `step` between looks.
        private static void Blur(ShaderResourceView source, Pane into, Vector2 step, float coarser)
        {
            var data = new Vector4(step.X, step.Y, coarser, 0f);
            _context.UpdateSubresource(ref data, _blurConstants);
            _context.OutputMerger.SetRenderTargets(into.Target);
            _context.Rasterizer.SetViewport(0, 0, into.Width, into.Height);
            _context.PixelShader.Set(_psBlur);
            _context.PixelShader.SetShaderResource(0, source);
            _context.Draw(3, 0);
            _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            _context.PixelShader.SetShaderResource(0, null);
        }

        // Which of the two pictures of the visor are wanted at a setting of "Visor blur". In focus: the sharp one alone. Out of
        // focus: the soft one alone. A soft drop cannot be sharper than the small pictures it is kept in, so just above
        // nothing the soft one comes in over the sharp one.
        private const float SoftFrom = 0.2f;

        private static float SoftShare(float focus)
        {
            float x = MathHelper.Clamp(focus / SoftFrom, 0f, 1f);
            return focus <= 0.001f ? 0f : x * x * (3f - 2f * x);
        }

        // The visor in focus, over the world.
        private static void DrawSharp(ShaderResourceView water)
        {
            // The world, blurred: a true Gaussian (across, then down), once lightly at half size
            // and once heavily at quarter size. Mist and breath on the visor are the world seen
            // through one or the other, by how thick they are.
            Blur(_copyView, _light[0], new Vector2(1f / _light[0].Width, 0f), 1f);
            Blur(_light[0].View, _light[1], new Vector2(0f, 1f / _light[1].Height), 0f);
            Blur(_copyView, _far[0], new Vector2(2f / _far[0].Width, 0f), 2f);
            Blur(_far[0].View, _far[1], new Vector2(0f, 2f / _far[1].Height), 0f);

            // The water on the visor, over the world.
            _context.PixelShader.Set(_ps);
            _context.PixelShader.SetShaderResource(0, _copyView);
            _context.PixelShader.SetShaderResource(1, water);
            _context.PixelShader.SetShaderResource(5, _light[1].View);
            _context.PixelShader.SetShaderResource(6, _far[1].View);
            _context.PixelShader.SetShaderResource(9, _snowView);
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
            _context.Rasterizer.SetViewport(0, 0, _width, _height);
            _context.OutputMerger.SetBlendState(_blend);
            _context.OutputMerger.SetRenderTargets(_target);
            _context.Draw(3, 0);
            _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
        }

        // The visor out of focus, over the world as it was (see PSLayers).
        private static void DrawSoft(float focus, ShaderResourceView water)
        {
            int wide = _bends[0].Width, tall = _bends[0].Height;
            _context.OutputMerger.SetBlendState(null);
            _context.Rasterizer.SetViewport(0, 0, wide, tall);
            _context.PixelShader.SetShaderResource(0, _copyView);
            _context.PixelShader.SetShaderResource(1, water);
            _context.PixelShader.SetShaderResource(2, _grimeView);
            _context.PixelShader.SetShaderResource(3, _wearView);
            _context.PixelShader.SetShaderResource(4, _dirtView);
            _context.PixelShader.SetShaderResource(5, null);
            _context.PixelShader.SetShaderResource(6, null);
            _context.PixelShader.SetShaderResource(9, _snowView);
            if (_ice > 0.004f)
            {
                // (Ice is worked out for one place at a time: see PSLayers.)
                _context.ClearRenderTargetView(_bends[0].Target, default(SharpDX.Mathematics.Interop.RawColor4));
                _context.ClearRenderTargetView(_lets[0].Target, default(SharpDX.Mathematics.Interop.RawColor4));
                _context.ClearRenderTargetView(_far[0].Target, default(SharpDX.Mathematics.Interop.RawColor4));
                _context.OutputMerger.SetBlendState(_addUp);
                for (int n = 0; n < 8; n++)
                    Soft(_psLayers, 0, new Vector4(1f / _width, 1f / _height, n, n + 1f));
                _context.OutputMerger.SetBlendState(null);
            }
            else
            {
                Soft(_psLayers, 0, new Vector4(1f / _width, 1f / _height, 0f, 8f));
            }

            // (In pixels of the small pictures. The setting has always meant this width.)
            // The arms of the ice are finer than these pixels: with less blur than this they would crumble.
            float least = 0.05f + 0.5f * MathHelper.Clamp(_ice * 10f, 0f, 1f);
            float width = Math.Max(1.575f * focus, least), pairs = Math.Min((float)Math.Ceiling(1.5f * width), 12f);
            Soft(_psSoften, 1, new Vector4(1f / wide, 0f, width, pairs));
            Soft(_psSoften, 0, new Vector4(0f, 1f / tall, width, pairs));

            var one = new Vector4(1f / _width, 1f / _height, SoftShare(focus), 0f);
            _context.UpdateSubresource(ref one, _blurConstants);
            _context.PixelShader.Set(_psLay);
            _context.PixelShader.SetShaderResources(10, _bends[0].View, _lets[0].View, _far[0].View);
            _context.Rasterizer.SetViewport(0, 0, _width, _height);
            _context.OutputMerger.SetBlendState(_blend);
            _context.OutputMerger.SetRenderTargets(_target);
            _context.Draw(3, 0);
            _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
        }

        // One pass into the three small pictures `into`, reading the other three.
        private static void Soft(PixelShader shader, int into, Vector4 data)
        {
            _context.UpdateSubresource(ref data, _blurConstants);
            _context.PixelShader.SetShaderResources(10, null, null, null);
            _context.OutputMerger.SetRenderTargets((DepthStencilView)null, _bends[into].Target, _lets[into].Target, _far[into].Target);
            if (shader == _psSoften)
                _context.PixelShader.SetShaderResources(10, _bends[1 - into].View, _lets[1 - into].View, _far[1 - into].View);
            _context.PixelShader.Set(shader);
            _context.Draw(3, 0);
            _context.OutputMerger.SetRenderTargets((RenderTargetView)null);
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
            ReleaseSharp();
            Release(ref _far);
            Release(ref _bends);
            Release(ref _lets);
        }

        // What only the visor in focus needs.
        private static void ReleaseSharp()
        {
            Release(ref _light);
            Dispose(ref _wetView);
            Dispose(ref _wet);
        }

        private static void Release(ref Pane[] set)
        {
            if (set != null)
                foreach (Pane pane in set)
                    pane?.Release();
            set = null;
        }
        private static Texture2D _wearTexture;
        private static ShaderResourceView _wearView;
        private static RenderTargetView _wearTarget;
        private static bool _wearMade;
        private static Buffer _constants;
        private static BlendState _blend, _addUp;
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
                        _dirtTexture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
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
                        }), "Visor.dirtTexture");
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
        private static Texture2D _snowTexture;
        private static ShaderResourceView _snowView;
        private static Texture2D _scene, _copy;
        private static ShaderResourceView _copyView;
        private static RenderTargetView _target;
        private static IntPtr _sceneKey;
        private static Texture2DDescription _sceneDescription;
        private static Format _sceneFormat;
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
            if (Faults.Holds(Faults.OverPicture) || _parallel == null || !WeatherState.SkyBeforeGlass || _earlyFaults > 3 || !(_draw || WeatherState.SkyModel))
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
            Diag.Draw.At("Visor.WorldFinished");
            if (Faults.Holds(Faults.OverPicture))
                return;

            // The weather map is drawn from here too, whether or not there is a visor to draw.
            bool visor = _drew = _draw;
            _draw = false;
            if (FrameTest.Skips(FrameTest.VisorPicture))
                visor = false;
            if (!visor && !WeatherState.SkyModel)
                return;

            long started = Perf.Now();
            try
            {
                Device device = ShelterFeed.CurrentDevice();
                ShaderResourceView world = ShelterFeed.SceneColor();
                // (Null until it first rains: the shader then reads no water. And none while the water is left off with
                // its last picture still on the card: see Step.)
                ShaderResourceView water = _waterStale ? null : DropSim.Visor.View;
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

                long step = PerfTrace.On ? Perf.Now() : 0;
                EnsureDirt(device);

                if (Math.Abs(projection.M11) < 1e-4f || Math.Abs(projection.M22) < 1e-4f)
                    return;

                float focus = MathHelper.Clamp(WeatherState.VisorFocus, 0f, 5f);
                if (!MakePictures(device, SoftShare(focus) < 1f, SoftShare(focus) > 0f))
                    return;

                DropSim.Set set = DropSim.Visor;
                if (!_coarse)
                    focus = 0f;
                float soft = SoftShare(focus);
                var data = new Constants
                {
                    Lens = new Vector4(1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22), Radius, set.Period),
                    Head = new Vector4(new Vector3(_headX, _headY, _headZ) * Radius + Buffet(), _ice),
                    IceA = new Vector4(_iceSeed, 0.014f * MathHelper.Clamp(WeatherState.IceCrystal, 0.25f, 4f) * Radius / 0.3f, MathHelper.Clamp(WeatherState.IceOpacity, 0f, 1.5f), MathHelper.Clamp(WeatherState.IceDistortion, 0f, 5f)),
                    IceB = new Vector4(_iceKinds, 0f),
                    SnowA = new Vector4(_snowAny ? 1f : 0f, 0f, SnowSpan, MathHelper.Clamp(WeatherState.VisorSnowSharp, 0f, 1f)),
                    // (The air past the helmet, in the view's frame: where it comes from, across the visor. Crystals grow into it.)
                    IceWind = WeatherState.WeatherAir > 0.05f && _easedAir.LengthSquared() > 0.25f
                        ? new Vector4(-_easedAir.X, -_easedAir.Y, 0f, 0f) * (MathHelper.Clamp(_easedAir.Length() / 14f, 0f, 1f) / _easedAir.Length())
                        : Vector4.Zero,
                    Dirt = new Vector4(MathHelper.Clamp(WeatherState.VisorGrime, 0f, 2f), MathHelper.Clamp(WeatherState.VisorGlare, 0f, 3f), _fog, MathHelper.Clamp(WeatherState.VisorFrame, 0f, 1.5f)),
                    Focus = new Vector4(0f, _frostThere, _mistThere, MathHelper.Clamp(WeatherState.VisorBreathSpread, 0f, 1f)),
                    Misc = new Vector4((float)((System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency) % 4096.0),
                        // Which coarser copy of the wear matches one screen pixel: metres of dome a pixel covers, against metres a texel covers.
                        (float)Math.Max(0.0, Math.Log(Math.Max(2.0 / Math.Abs(projection.M22) * Radius / Math.Max(_height, 1) / (WearSpan / WearSide), 1.0), 2.0)),
                        WearSpan, MathHelper.Clamp(WeatherState.VisorFringe, 0f, 3f)),
                    Fall = new Vector4(_struckFrom, MathHelper.Clamp(WeatherState.RainLee, 0f, 1f)),
                    Look = new Vector4(1f / set.Resolution, set.Period / set.Resolution, WeatherState.RainVisorBend, _mist),
                    More = new Vector4(_frost, set.SliceOf(set.OnlyAxis), _coarse ? 1f : 0f, _dirtView != null ? 1f : 0f),
                };

                // On a context of the plugin's own, played back with "restore state afterwards", so
                // nothing the game has set up is disturbed (the same way the water maps are drawn).
                _context.UpdateSubresource(ref data, _constants);

                // The grime goes to the graphics card only when it has changed since it was last sent (or the picture
                // it is kept in there is a new one). It used to be turned into bytes and sent every frame, though once
                // it has settled it is the same from one hour to the next.
                if (_grimeChanged)
                {
                    for (int g = 0; g < GrimeBytes.Length; g++)
                        GrimeBytes[g] = (byte)(GrimeAt[g] * 255f);
                    _context.UpdateSubresource(GrimeBytes, _grimeTexture, 0, GrimeSide);
                    _grimeChanged = false;
                }

                // (The snow is already sent only while there is some, or some was shown last: no change needed.)
                if (_snowAny || _snowShown)
                {
                    // (Once more after the last of it has gone, so the picture on the card is clear too.)
                    float thickness = Thickness;
                    for (int g = 0; g < SnowBytes.Length; g++)
                        SnowBytes[g] = (byte)(Math.Min(SnowAt[g] * thickness, 3f) * 85f);
                    _context.UpdateSubresource(SnowBytes, _snowTexture, 0, SnowSide);
                    _snowShown = _snowAny;
                }

                PerfTrace.Leg(ref step, "visor: prepare glass and textures");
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

                // When its picture is new: draw the visor's wear into its picture, and its coarser copies.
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

                if (soft < 1f)
                {
                    // (Between the two pictures the mist and grain go out of the sharp one as the soft one comes in: a world
                    // broken up by them, seen through half of a clean one, is that double picture again.)
                    float left = (1f - soft) * (1f - soft);
                    Constants less = data;
                    less.Look.W *= left;
                    less.More.X *= left;
                    less.Dirt.Z *= left;
                    if (soft > 0f)
                        _context.UpdateSubresource(ref less, _constants);
                    DrawSharp(water);
                    if (soft > 0f)
                        _context.UpdateSubresource(ref data, _constants);
                }

                if (soft > 0f)
                    DrawSoft(focus, water);

                GpuTime.Close(_context, "the visor: its glass, drops, mist and wear");
                using (CommandList commands = _context.FinishCommandList(false))
                {
                    PerfTrace.Leg(ref step, "visor: record glass and focus");
                    device.ImmediateContext.ExecuteCommandList(commands, true);
                    PerfTrace.Leg(ref step, "visor: submit glass and focus");
                }
                Perf.Took("draw: visor picture (handing it over)", started, 3.0);
                Perf.RenderSpent(started);
            }
            catch (Exception ex)
            {
                Release();
                Plugin.Log("Drawing over the finished picture stopped: " + ex + " " + Faults.Stop(Faults.OverPicture, ex));
            }
        }

        // The game's colour buffer has changed (first use, or a new resolution): take a view to draw
        // into it. The visor's own pictures of the old size are let go of; the new ones wait for a
        // visor to be drawn (MakePictures).
        private static bool Adopt(Device device, ShaderResourceView world)
        {
            long step = PerfTrace.On ? Perf.Now() : 0;
            Texture2D scene = world.ResourceAs<Texture2D>();
            Texture2DDescription description = scene.Description;
            if (description.SampleDescription.Count != 1 || (description.BindFlags & BindFlags.RenderTarget) == 0)
            {
                scene.Dispose();
                Faults.Stop(Faults.OverPicture, "the game's colour buffer cannot be drawn into here");
                Plugin.Log("Visor rain: the game's colour buffer cannot be drawn into here (" + description.SampleDescription.Count + " samples, " + description.BindFlags + "); no rain on the visor.");
                return false;
            }

            // The game can rotate its colour targets without changing the layout.
            // Only the destination view belongs to that target. The copies and
            // blur buffers are completely overwritten before being sampled.
            Format format = world.Description.Format;
            bool reuse = _sceneKey != IntPtr.Zero && _sceneFormat == format &&
                _sceneDescription.Equals(description);
            _sceneKey = IntPtr.Zero;
            Dispose(ref _target);
            Dispose(ref _scene);
            _scene = scene;
            _width = description.Width;
            _height = description.Height;
            _target = new RenderTargetView(device, scene, new RenderTargetViewDescription
            {
                Format = format,
                Dimension = RenderTargetViewDimension.Texture2D,
            });

            if (reuse)
            {
                _sceneKey = world.NativePointer;
                PerfTrace.Leg(ref step, "visor: change target and reuse buffers");
                return true;
            }

            _sceneDescription = description;
            _sceneFormat = format;
            ReleasePictures();
            _sceneKey = world.NativePointer;
            if (!_rehearsed)
            {
                // (Once, when the game's picture is first taken up, which is where they were always made: the first visor of a session then finds the way of making them already walked. It is
                // some milliseconds of processor time the first time ever, and a tenth of one after that.)
                _rehearsed = true;
                if (!MakePictures(device, true, true))
                    Faults.Clear(Faults.VisorGlass);        // (a card with no room for them now is no fault yet: there may be no visor for hours)
                ReleasePictures();
                ReleaseWear();
            }

            PerfTrace.Leg(ref step, "visor: change target");
            return true;
        }

        // ---- the visor's own pictures: on the card only while there is a visor to draw ----
        //
        // The copies of the picture, the blurred ones and the visor's wear are 126 MB at 3840 x 2160 (77 with the visor out of focus, 135 just above in focus: SoftShare). Sky and
        // visor share the view into the game's picture (Adopt), and for that they used to be made with it, visor
        // or no visor. Now they are made in the frame that first draws a visor, all at once, so that it is whole
        // from that frame on, and are let go of when none has been drawn for a while (RestPictures).
        // (The card itself gains little: what is never drawn into takes nothing there, and what is let go of stays with the driver. GpuMemory.)
        // Nothing in them is older than the frame but the wear, and that is drawn anew.
        // A card that has no room for them costs the visor alone, and it is tried again (Faults): made in play as they are now, an
        // error in the making would otherwise put out the sky, which is drawn from the same place (WorldFinished).

        private const float PicturesKept = 120f;        // seconds without a visor, as the maps of its water (DropSim.RestMaps): the helmet opened and closed again finds them there
        private static float _unseen;
        private static bool _rehearsed;

        // `sharp`, `soft`: which of the two ways of drawing the visor are wanted (SoftShare). What the other alone needs is let go of.
        private static bool MakePictures(Device device, bool sharp, bool soft)
        {
            // (Without coarser copies of the picture there is only the sharp one.)
            if (_copy != null && !_coarse)
            {
                sharp = true;
                soft = false;
            }

            if (_copy != null && _wearTexture != null && (_wet != null) == sharp && (_bends != null) == soft)
                return true;
            if (Faults.Holds(Faults.VisorGlass))
                return false;
            long step = PerfTrace.On ? Perf.Now() : 0;
            try
            {
                if (_wearTexture == null)
                    MakeWear(device);
                Faults.Trip(Faults.VisorGlass);
                if (_copy == null)
                    MakeCopies(device);
                sharp |= !_coarse;
                soft &= _coarse;
                if (sharp && _wet == null)
                    MakeSharp(device);
                else if (!sharp)
                    ReleaseSharp();
                if (soft && _bends == null)
                {
                    _bends = Panes(device, 4, Format.R16G16B16A16_Float);
                    _lets = Panes(device, 4, Format.R8G8_UNorm);
                }
                else if (!soft)
                {
                    Release(ref _bends);
                    Release(ref _lets);
                }
            }
            catch (Exception ex)
            {
                // (All or none of them: half of them would be taken for the whole by the next frame.)
                ReleasePictures();
                ReleaseWear();
                Plugin.Log("The visor's pictures could not be made: " + ex.Message + " " + Faults.Stop(Faults.VisorGlass, ex));
                return false;
            }

            PerfTrace.Leg(ref step, "visor: allocate scene buffers");
            return true;
        }

        private static void ReleasePictures()
        {
            Dispose(ref _copyView);
            Dispose(ref _copy);
            ReleasePanes();
        }

        private static void ReleaseWear()
        {
            Dispose(ref _wearTarget);
            Dispose(ref _wearView);
            Dispose(ref _wearTexture);
            _wearMade = false;
        }

        // Once a frame, before anything is drawn. A pause does not count (`seconds` is then 0).
        private static void RestPictures(float seconds)
        {
            if (_shown || _copy == null && _wearTexture == null)
            {
                _unseen = 0f;
                return;
            }

            _unseen += Math.Max(seconds, 0f);
            if (_unseen < PicturesKept)
                return;
            _unseen = 0f;
            ReleasePictures();
            ReleaseWear();
        }

        // The visor's wear: scratches and worn specks. The frame that makes it draws it (WorldFinished).
        private static void MakeWear(Device device)
        {
            _wearTexture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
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
            }), "Visor.wearTexture");
            _wearView = new ShaderResourceView(device, _wearTexture);
            var wearTop = new RenderTargetViewDescription { Format = Format.R8G8B8A8_UNorm, Dimension = RenderTargetViewDimension.Texture2D };
            wearTop.Texture2D.MipSlice = 0;
            _wearTarget = new RenderTargetView(device, _wearTexture, wearTop);
            _wearMade = false;
        }

        // The copy of the picture to read the world from, and the others of its size.
        private static void MakeCopies(Device device)
        {
            Texture2DDescription description = _sceneDescription;
            Format format = _sceneFormat;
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
                _copy = GpuMemory.Made(new Texture2D(device, coarse), "Visor.copy");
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
                _copy = GpuMemory.Made(new Texture2D(device, description), "Visor.copy");
                readDescription.Texture2D.MipLevels = 1;
                _copyView = new ShaderResourceView(device, _copy, readDescription);
            }

            _far = Panes(device, 4, format);
        }

        // For the visor in focus: a second copy, for the picture with the water in it, and the lightly blurred one.
        private static void MakeSharp(Device device)
        {
            _wet = GpuMemory.Made(new Texture2D(device, _copy.Description), "Visor.wet");
            var read = new ShaderResourceViewDescription { Format = _sceneFormat, Dimension = ShaderResourceViewDimension.Texture2D };
            read.Texture2D.MostDetailedMip = 0;
            read.Texture2D.MipLevels = _coarse ? -1 : 1;
            _wetView = new ShaderResourceView(device, _wet, read);
            _light = Panes(device, 2, _sceneFormat);
        }

        private static Pane[] Panes(Device device, int smaller, Format format)
        {
            return new[] { new Pane(device, _width / smaller, _height / smaller, format), new Pane(device, _width / smaller, _height / smaller, format) };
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
                using (ShaderBin.Built layers = ShaderBin.Compile(ShaderSource, "PSLayers", "ps_5_0"))
                    _psLayers = new PixelShader(device, layers.Bytecode);
                using (ShaderBin.Built soften = ShaderBin.Compile(ShaderSource, "PSSoften", "ps_5_0"))
                    _psSoften = new PixelShader(device, soften.Bytecode);
                using (ShaderBin.Built lay = ShaderBin.Compile(ShaderSource, "PSLay", "ps_5_0"))
                    _psLay = new PixelShader(device, lay.Bytecode);
                _psBake = new PixelShader(device, bake.Bytecode);
            }

            _blurConstants = GpuMemory.Made(new Buffer(device, new BufferDescription(16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "Visor.blurConstants");
            _constants = GpuMemory.Made(new Buffer(device, new BufferDescription(sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "Visor.constants");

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
            blend.RenderTarget[0].SourceBlend = blend.RenderTarget[0].SourceAlphaBlend = BlendOption.One;
            blend.RenderTarget[0].DestinationBlend = blend.RenderTarget[0].DestinationAlphaBlend = BlendOption.One;
            blend.RenderTarget[0].RenderTargetWriteMask = ColorWriteMaskFlags.All;
            _addUp = new BlendState(device, blend);

            RasterizerStateDescription raster = RasterizerStateDescription.Default();
            raster.CullMode = CullMode.None;
            raster.IsDepthClipEnabled = false;
            _raster = new RasterizerState(device, raster);

            DepthStencilStateDescription depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            _noDepth = new DepthStencilState(device, depth);

            _grimeTexture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = GrimeSide,
                Height = GrimeSide,
                ArraySize = 1,
                MipLevels = 1,
                Format = Format.R8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            }), "Visor.grimeTexture");
            _grimeView = new ShaderResourceView(device, _grimeTexture);
            _grimeChanged = true;       // (a new picture, with nothing in it yet: the grime is to be sent whether or not it has changed)
            _snowTexture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = SnowSide,
                Height = SnowSide,
                ArraySize = 1,
                MipLevels = 1,
                Format = Format.R8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            }), "Visor.snowTexture");
            _snowView = new ShaderResourceView(device, _snowTexture);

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
            ReleasePictures();
            Dispose(ref _scene);
            _sceneKey = IntPtr.Zero;
            Dispose(ref _vs);
            Dispose(ref _ps);
            Dispose(ref _psBake);
            Dispose(ref _psGlass);
            Dispose(ref _psBlur);
            Dispose(ref _psLayers);
            Dispose(ref _psSoften);
            Dispose(ref _psLay);
            Dispose(ref _blurConstants);
            ReleaseWear();
            _unseen = 0f;
            Dispose(ref _constants);
            Dispose(ref _blend);
            Dispose(ref _addUp);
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
            Dispose(ref _snowView);
            Dispose(ref _snowTexture);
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
                using (ShaderBytecode.Compile(ShaderSource, "PSLayers", "ps_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSSoften", "ps_5_0"))
                using (ShaderBytecode.Compile(ShaderSource, "PSLay", "ps_5_0"))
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

        /// <summary>
        /// For looking at outside the game (tools\sim-check.ps1 -Ice): the visor's ice as the game would draw it, over a
        /// made-up view (sky, a dark ridge, one bright light), at three stages of its growth side by side. Saved as a picture.
        /// </summary>
        public static string IcePicture(Device device, string path)
        {
            const int wide = 640, tall = 360;
            var made = new byte[wide * tall * 4];
            for (int y = 0; y < tall; y++)
            {
                for (int x = 0; x < wide; x++)
                {
                    float v = y / (float)tall, u = x / (float)wide;
                    float ridge = 0.62f + 0.06f * (float)Math.Sin(u * 9.0) + 0.03f * (float)Math.Sin(u * 31.0 + 1.0);
                    Vector3 colour = v < ridge
                        ? Vector3.Lerp(new Vector3(0.20f, 0.36f, 0.62f), new Vector3(0.70f, 0.78f, 0.86f), MathHelper.Clamp(v / ridge, 0f, 1f))
                        : Vector3.Lerp(new Vector3(0.12f, 0.15f, 0.16f), new Vector3(0.24f, 0.26f, 0.22f), MathHelper.Clamp((v - ridge) / 0.38f, 0f, 1f));
                    float fromLamp = (float)Math.Sqrt((x - wide * 0.70f) * (x - wide * 0.70f) + (y - tall * 0.30f) * (y - tall * 0.30f));
                    if (fromLamp < 9f)
                        colour = new Vector3(1f, 0.97f, 0.9f);
                    int o = (x + y * wide) * 4;
                    made[o] = (byte)(colour.X * 255f); made[o + 1] = (byte)(colour.Y * 255f); made[o + 2] = (byte)(colour.Z * 255f); made[o + 3] = 255;
                }
            }

            var sceneIs = new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = 1, MipLevels = 0, Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, OptionFlags = ResourceOptionFlags.GenerateMipMaps,
            };
            var outIs = new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget,
            };
            var sampling = new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp,
                MaximumLod = float.MaxValue, MaximumAnisotropy = 1, ComparisonFunction = Comparison.Never,
            };
            // (Across the top: ferns, a third grown, two thirds, and full. Along the bottom: plates; rime; and all three in a wind from the right.)
            float[] stages = { 0.4f, 0.7f, 1f, 1f, 1f, 1f };
            Vector3[] kinds = { new Vector3(1f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(1f, 0f, 0.25f), new Vector3(0f, 1f, 0.3f), new Vector3(0f, 0f, 1f), new Vector3(0.9f, 0.35f, 0.6f) };
            Vector2[] winds = { Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero, new Vector2(0.8f, 0.2f) };

            using (ShaderBin.Built vsCode = ShaderBin.Compile(ShaderSource, "VS", "vs_5_0"))
            using (ShaderBin.Built psCode = ShaderBin.Compile(ShaderSource, "PS", "ps_5_0"))
            using (var vs = new VertexShader(device, vsCode.Bytecode))
            using (var ps = new PixelShader(device, psCode.Bytecode))
            using (var scene = new Texture2D(device, sceneIs))
            using (var sceneView = new ShaderResourceView(device, scene))
            using (var blurred = new Texture2D(device, new Texture2DDescription
            {
                Width = wide / 16, Height = tall / 16 + 1, ArraySize = 1, MipLevels = 1, Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            }))
            using (var blurredView = new ShaderResourceView(device, blurred))
            using (var snowed = new Texture2D(device, new Texture2DDescription
            {
                Width = SnowSide, Height = SnowSide, ArraySize = 1, MipLevels = 1, Format = Format.R8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            }))
            using (var snowedView = new ShaderResourceView(device, snowed))
            using (var texture = new Texture2D(device, outIs))
            using (var target = new RenderTargetView(device, texture))
            using (var clamped = new SamplerState(device, sampling))
            using (var constants = new Buffer(device, new BufferDescription(sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)))
            using (var bitmap = new System.Drawing.Bitmap(wide * 3, tall * 2, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                DeviceContext context = device.ImmediateContext;
                context.ClearState();
                context.UpdateSubresource(made, scene, 0, wide * 4);
                context.GenerateMips(sceneView);
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                context.VertexShader.Set(vs);
                context.PixelShader.Set(ps);
                context.PixelShader.SetConstantBuffer(0, constants);
                context.PixelShader.SetSampler(0, clamped);
                context.PixelShader.SetSampler(1, clamped);
                context.PixelShader.SetShaderResource(0, sceneView);
                // (The view heavily blurred, which the game makes each frame: here, sixteen pixels to one.)
                int smallWide = wide / 16, smallTall = tall / 16 + 1;
                var small = new byte[smallWide * smallTall * 4];
                for (int by = 0; by < smallTall; by++)
                {
                    for (int bx = 0; bx < smallWide; bx++)
                    {
                        int r = 0, g = 0, b = 0, count = 0;
                        for (int y = by * 16; y < Math.Min(by * 16 + 16, tall); y++)
                        {
                            for (int x = bx * 16; x < bx * 16 + 16; x++)
                            {
                                int o = (x + y * wide) * 4;
                                r += made[o]; g += made[o + 1]; b += made[o + 2]; count++;
                            }
                        }

                        int at = (bx + by * smallWide) * 4;
                        count = Math.Max(count, 1);
                        if (by * 16 >= tall)
                        {
                            System.Array.Copy(small, at - smallWide * 4, small, at, 4);
                            continue;
                        }

                        small[at] = (byte)(r / count); small[at + 1] = (byte)(g / count); small[at + 2] = (byte)(b / count); small[at + 3] = 255;
                    }
                }

                context.UpdateSubresource(small, blurred, 0, smallWide * 4);
                context.PixelShader.SetShaderResource(5, blurredView);
                context.PixelShader.SetShaderResource(6, blurredView);
                context.Rasterizer.SetViewport(0, 0, wide, tall);

                outIs.Usage = ResourceUsage.Staging;
                outIs.BindFlags = BindFlags.None;
                outIs.CpuAccessFlags = CpuAccessFlags.Read;
                using (var copy = new Texture2D(device, outIs))
                {
                    var row = new byte[wide * 4];
                    for (int n = 0; n < stages.Length; n++)
                    {
                        var data = new Constants
                        {
                            Lens = new Vector4(0.70f * wide / tall, 0.70f, Radius, 1f),
                            Look = new Vector4(1f / 512f, 1f / 512f, 1f, 0f),
                            Head = new Vector4(0f, 0f, 0f, stages[n]),
                            IceA = new Vector4(3.7f + n, 0.014f * MathHelper.Clamp(WeatherState.IceCrystal, 0.25f, 4f) * Radius / 0.3f, MathHelper.Clamp(WeatherState.IceOpacity, 0f, 1.5f), MathHelper.Clamp(WeatherState.IceDistortion, 0f, 5f)),
                            IceB = new Vector4(kinds[n], 0f),
                            IceWind = new Vector4(winds[n], 0f, 0f),
                            SnowA = new Vector4(n >= 4 ? 1f : 0f, 0f, SnowSpan, MathHelper.Clamp(WeatherState.VisorSnowSharp, 0f, 1f)),
                            Fall = n == 5 ? new Vector4(Vector3.Normalize(new Vector3(-1f, -0.15f, 0.25f)), 0.3f) : Vector4.Zero,
                        };
                        // (The last two with snow on the visor: a middling fall for a while, evenly; and a heavy one driven from the right.)
                        if (n >= 4)
                        {
                            Array.Clear(SnowAt, 0, SnowAt.Length);
                            LandSnow(n == 4 ? 9000 : 60000, n == 5 ? Vector3.Normalize(new Vector3(-1f, -0.15f, 0.25f)) : Vector3.Zero);
                            for (int g = 0; g < SnowBytes.Length; g++)
                                SnowBytes[g] = (byte)(Math.Min(SnowAt[g], 3f) * 85f);
                            context.UpdateSubresource(SnowBytes, snowed, 0, SnowSide);
                            context.PixelShader.SetShaderResource(9, snowedView);
                        }

                        context.UpdateSubresource(ref data, constants);
                        context.OutputMerger.SetRenderTargets(target);
                        context.Draw(3, 0);
                        context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                        context.CopyResource(texture, copy);
                        SharpDX.DataBox box = context.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        for (int y = 0; y < tall; y++)
                        {
                            Marshal.Copy(box.DataPointer + y * box.RowPitch, row, 0, wide * 4);
                            for (int x = 0; x < wide; x++)
                                bitmap.SetPixel((n % 3) * wide + x, (n / 3) * tall + y, System.Drawing.Color.FromArgb(255, row[x * 4], row[x * 4 + 1], row[x * 4 + 2]));
                        }

                        context.UnmapSubresource(copy, 0);
                    }
                }

                Array.Clear(SnowAt, 0, SnowAt.Length);
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                return "visor ice (top: ferns growing; bottom: plates, rime, all in a wind) written to " + path;
            }
        }

        /// <summary>For a hot reload: let go of everything and allow a fresh start.</summary>
        public static void Reset()
        {
            _draw = false;
            Release();
            Sky.Reset();
        }

        private static void Dispose<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }
}
