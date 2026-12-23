using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MathHelper = VRageMath.MathHelper;
using Matrix = VRageMath.Matrix;
using Vector3 = VRageMath.Vector3;
using Vector3D = VRageMath.Vector3D;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// The shadows thrown by the light of a planet or a moon at night (the light itself: MoonLight.cs).
    ///
    /// The game has one set of shadow maps, the sun's, and draws them all night long although the sun is under the horizon and
    /// lights nothing. So at night they are drawn towards the moon instead: then everything the game draws into them, blocks, people,
    /// trees and ground, throws a true shadow by moonlight, and it costs nothing that was not being spent already.
    ///
    /// THE SUN'S DIRECTION IS NEVER CHANGED. The game's code for the shadow maps reads it in three places (PrepareQueries and
    /// CreateGlobalMatrix of MyShadowCascades); those three reads are given another answer (Way, WayRef), and nothing else is. So the
    /// sun's light, its disc, flares, the mirror picture, grass, smoke, solar panels and the weather all go on reading the true sun,
    /// and there is nothing to put back: whenever this part stops, is switched off or is unloaded, the next frame's maps are the sun's.
    ///
    /// Whoever else reads the maps must know whose they are, though: smoke and lit billboards take "not in shadow" for "in full
    /// sunlight" without asking how bright the sun is, and would shine at night wherever the moon reaches. So the maps carry a mark
    /// (the highest bit of ValidCascades, which the game always sets and never reads), and the copy of Shadows\Csm.hlsli that the game
    /// compiles from us (ShaderOverride.PatchCsm) answers "no sun" while the mark is off. The plugin's own air does not ask them then
    /// (Sky.cs), and the game's picture of where the sun reaches is written here: the sun is down for everything near by, and shines
    /// on whatever stands so high that the planet's low ground does not hide it.
    ///
    /// When the maps may be turned (Next): only when no place near the camera, at any height that matters, can have the sun on it
    /// (Room), so the change itself is never seen; and their shadow is faded in only after every one of the maps has been drawn
    /// afresh. Until then, and wherever they cannot be had, the shadow is found by a walk along the line to the moon (blocks, hills,
    /// and what the picture shows close by); the one goes over into the other.
    ///
    /// What it costs is kept down without anything of the shadow being older than the frame (Shaders\MoonShadow.hlsl says how): one look into each square of four
    /// by four pixels, and only where neighbouring squares differ, at the edges of shadows, are pixels worked out one by one. "Moon shadow sharpness" says for how much
    /// those count (Sharpness): under 1 less and less is done for them, under 0.35 nothing.
    ///
    /// Step runs on the drawing thread, before the maps are drawn; Draw on whichever thread the game sets its lighting down on, later
    /// in the same frame.
    /// </summary>
    internal static unsafe class MoonShadow
    {
        /// <summary>Where the lighting shader finds the finished picture (1: the moon's light gets there). The plugin has 110 to 113; 114 to 118 are spoken for. Must match WS_MoonShade in ShaderOverride.</summary>
        public const int Slot = 119;

        /// <summary>The mark in ValidCascades that says the maps are the sun's. Must match ShaderOverride.PatchCsm.</summary>
        internal const uint SunsMark = 0x80000000;

        /// <summary>For the checks outside the game: a picture of the cloud's shadow in place of the sky's; and after which of the four steps to stop, for timing them (0: none).</summary>
        internal static ShaderResourceView TestCloud;
        internal static int TestStop = 0;

        /// <summary>For the checks outside the game: 1 = the game's shaders are taken to have our copy of Csm.hlsli in use.</summary>
        internal static float TestInUse = 0f;

        // ---- when the maps are the moon's ---------------------------------------------------------------------------

        /// <summary>What the decision goes by, for one frame.</summary>
        internal struct Asked
        {
            public bool On;                 // the setting, no fault, and there is a moon to throw shadows
            public bool Planet;             // the camera is at a planet or a moon (nothing else can hide the sun), and the maps can be turned at all
            public Vector3D Place;          // the camera from its middle, metres
            public double Low, High;        // the radius of its low ground, and of its highest
            public Vector3 Sun, Moon;       // the ways to them
            public float HalfWidth, Share;
            public float Seconds;           // since the last frame
        }

        internal struct State
        {
            public bool Holds;              // the maps are drawn towards the moon
            public Vector3 Way;             // the way to the moon they are drawn by
            public bool Known;              // Way says something
            public int Frames;              // how many frames have been drawn since they were turned
            public float Maps;              // how much their shadow counts, 0 to 1; the walk has the rest
            public int Going;               // the maps are the sun's again, but for so many frames yet some of them may still hold what was drawn towards the moon
            public bool Turned;             // this is the first frame of another way: the game must take it up at once for every map
            public float Shown;             // how much there is of any shadow, 0 to 1 (a new moon in place of another begins at nothing)
        }

        // Every one of the game's maps is drawn again within eight frames; two more, since what reads them may be a frame behind.
        internal const int FramesToTurn = 10;

        // Degrees of room (see Room) below which the maps go back to the sun, above which they may be turned, and at which their shadow is all there.
        internal const double GivenBack = 0.5, Taken = 1.0, Full = 3.0;

        private const float Fades = 2f;         // seconds for the one kind of shadow to go over into the other
        private static readonly float Jumped = (float)Math.Cos(1.5 * Math.PI / 180.0);

        /// <summary>
        /// How far the sun is from reaching anything near the camera, in degrees of its way round the planet; under nothing, it may be
        /// reaching something now. Near is out to two kilometres (less on a small moon), and up as far as the same or the planet's
        /// highest ground. The planet is taken to be no more than its low ground, so every hill there is makes it darker than this says.
        /// </summary>
        internal static double Room(Vector3D place, double low, double high, Vector3 sun)
        {
            double r = place.Length();
            if (r < 1.0 || low <= 0.0)
                return -180.0;
            // The shadow of the planet is a round bar, as wide as the planet, away from the sun. A place at radius `top` is in it as long as the
            // way out to it is within asin(low / top) of straight away from the sun; and a place so far from the camera is so many degrees round.
            double near = Near(low), top = Math.Max(Math.Min(high, r + near), r + 300.0);
            if (top <= low)
                return -180.0;
            double away = Math.Acos(MathHelper.Clamp(-Vector3D.Dot(place / r, (Vector3D)sun), -1.0, 1.0));
            return (Math.Asin(Math.Min(low / top, 1.0)) - away - near / r) * 180.0 / Math.PI;
        }

        internal static double Near(double low)
        {
            return Math.Min(2000.0, 0.05 * low);
        }

        /// <summary>Whether any of the moon's disc is over the horizon as seen from there.</summary>
        internal static bool Over(Vector3D place, double low, Vector3 moon, float halfWidth)
        {
            double r = place.Length();
            if (r < 1.0 || low <= 0.0)
                return true;
            double dip = r > low ? Math.Acos(low / r) : 0.0;
            return Math.Asin(MathHelper.Clamp(Vector3D.Dot(place / r, (Vector3D)moon), -1.0, 1.0)) > -dip - halfWidth;
        }

        /// <summary>One frame on: whose the maps are, and how much their shadow counts. Goes by nothing but what it is given.</summary>
        internal static State Next(State was, in Asked a)
        {
            State now = was;
            float step = MathHelper.Clamp(a.Seconds, 0f, 0.1f) / Fades;
            if (!a.On || a.Share <= 0.001f || a.Planet && !Over(a.Place, a.Low, a.Moon, a.HalfWidth))
            {
                // (Nothing to throw a shadow with: so nothing is seen of it going.)
                return new State { Going = Left(was), Turned = was.Holds };
            }

            now.Going = Left(was);
            now.Turned = false;

            // Another moon has become the main light, or the camera has been put somewhere else: it begins again.
            if (!was.Known || Vector3.Dot(was.Way, a.Moon) < Jumped)
            {
                now.Maps = now.Shown = 0f;
                now.Frames = 0;
                now.Turned = was.Holds;
            }

            now.Way = a.Moon;
            now.Known = true;
            now.Shown = Math.Min(now.Shown + step * 2f, 1f);

            double room = a.Planet ? Room(a.Place, a.Low, a.High, a.Sun) : -180.0;
            now.Holds = was.Holds ? room > GivenBack : room > Taken;
            now.Turned |= now.Holds != was.Holds;
            if (!now.Holds)
            {
                now.Maps = 0f;
                now.Frames = 0;
                return now;
            }

            now.Going = 0;
            if (!was.Holds)
                now.Frames = 0;
            now.Frames = Math.Min(now.Frames + 1, 1000);
            float most = (float)MathHelper.Clamp((room - Taken) / (Full - Taken), 0.0, 1.0);
            float goes = now.Frames > FramesToTurn ? most * most * (3f - 2f * most) : 0f;
            now.Maps = goes > now.Maps ? Math.Min(now.Maps + step, goes) : goes;
            return now;
        }

        // (A far peak can have the sun on it while the maps are given back: so they go on being told apart until the last of them is the sun's.)
        private static int Left(in State was)
        {
            return was.Holds ? FramesToTurn : Math.Max(was.Going - 1, 0);
        }

        private static readonly object Gate = new object();
        private static State _state;
        private static Asked _asked;
        private static long _steppedAt;
        private static bool _holds;                 // what Way and Marked go by, set once a frame by Step
        private static Vector3 _goes;               // the way the moon's light goes (the game keeps the sun's direction as the way its light goes)
        private static bool _blind;                 // the maps, or some of them, say nothing of the sun
        private static object _laying;              // the game's shadow maps, while they are laid out
        private static bool _afresh;                // every map is to take up the way it is drawn by in this frame
        private static Asked _ground;               // what was asked when the maps were last the moon's: the planet and the sun of it
        private static Vector3 _handed;             // what WayRef hands out a reference to
        private static Vector3 _sunGoes;            // the sun's, as the game had it when last asked
        private static bool _sunSeen;

        /// <summary>The game's shadow maps of this frame are drawn towards the moon (or some of them still are): they say nothing of the sun.</summary>
        public static bool Holds => _blind;

        internal static State Now { get { lock (Gate) return _state; } }

        // ---- the hooks ----------------------------------------------------------------------------------------------

        private static bool _turns;                 // the three reads were found and changed
        private static int _reads, _marks;
        private static Func<object, bool> _enabled;

        public static void Apply(Harmony harmony)
        {
            _turns = false;
            try
            {
                Type cascades = AccessTools.TypeByName("VRageRender.MyShadowCascades");
                MethodInfo prepare = cascades != null ? AccessTools.Method(cascades, "PrepareQueries") : null, global = cascades != null ? AccessTools.Method(cascades, "CreateGlobalMatrix") : null;
                MethodInfo enabled = cascades != null ? AccessTools.PropertyGetter(cascades, "Enabled") : null;
                if (prepare == null || global == null || enabled == null)
                {
                    Plugin.Log("Shadows by moonlight: the game's shadow maps were not found as expected; they stay the sun's, and the shadows are found by a walk.");
                    return;
                }

                _enabled = cascade => (bool)enabled.Invoke(cascade, null);
                _reads = _marks = 0;
                var turn = new HarmonyMethod(typeof(MoonShadow), nameof(Turn));
                harmony.Patch(global, transpiler: turn);
                harmony.Patch(prepare, prefix: new HarmonyMethod(typeof(MoonShadow), nameof(BeforeMaps)), transpiler: turn);
                _turns = _reads == 3 && _marks == 1;
                Plugin.Log(_turns
                    ? "Shadows by moonlight: ready (at night the game's shadow maps are drawn towards the moon; the sun's direction is not touched)."
                    : "Shadows by moonlight: the game's shadow maps do not read the sun as expected (" + _reads + " reads, " + _marks + " marks); they stay the sun's, and the shadows are found by a walk.");
            }
            catch (Exception ex)
            {
                _turns = false;
                Plugin.Log("Shadows by moonlight: could not hook the game's shadow maps, they stay the sun's: " + ex.Message);
            }
        }

        // Each read of the sun's direction goes through Way (its value) or WayRef (its address); the mark goes on what is kept in m_validCascades.
        private static IEnumerable<CodeInstruction> Turn(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo way = AccessTools.Method(typeof(MoonShadow), nameof(Way)), wayRef = AccessTools.Method(typeof(MoonShadow), nameof(WayRef)), marked = AccessTools.Method(typeof(MoonShadow), nameof(Marked));
            foreach (CodeInstruction one in instructions)
            {
                if (one.opcode == OpCodes.Stfld && one.operand is FieldInfo kept && kept.Name == "m_validCascades" && kept.FieldType == typeof(uint))
                {
                    // (Whatever jumps to the storing must come by the mark.)
                    var mark = new CodeInstruction(OpCodes.Call, marked);
                    mark.labels.AddRange(one.labels);
                    one.labels.Clear();
                    yield return mark;
                    _marks++;
                }

                yield return one;
                if (one.operand is FieldInfo field && field.Name == "SunLightDirection" && field.FieldType == typeof(Vector3))
                {
                    if (one.opcode == OpCodes.Ldfld)
                        yield return new CodeInstruction(OpCodes.Call, way);
                    else if (one.opcode == OpCodes.Ldflda)
                        yield return new CodeInstruction(OpCodes.Call, wayRef);
                    else
                        continue;
                    _reads++;
                }
            }
        }

        /// <summary>For the game's shadow maps alone: the way the light goes that they are drawn by.</summary>
        internal static Vector3 Way(Vector3 sun)
        {
            _sunGoes = sun;
            _sunSeen = true;
            return _holds ? _goes : sun;
        }

        internal static ref Vector3 WayRef(ref Vector3 sun)
        {
            // (It is asked for here only to tell whether the light has moved by much since a map last took its way up, some ten degrees; if not, the
            // map goes on by the old way for up to a second and a half. No way at all is far from every way.)
            _handed = Way(sun);
            if (_afresh)
                _handed = Vector3.Zero;
            return ref _handed;
        }

        internal static uint Marked(uint valid)
        {
            valid = RestingMaps.Marks(_laying, valid, _afresh);
            return _blind ? valid & ~SunsMark : valid | SunsMark;
        }

        // On the drawing thread, as the game is about to lay out its shadow maps for this frame.
        private static void BeforeMaps(object __instance)
        {
            _laying = __instance;
            try
            {
                Step(_enabled != null && _enabled(__instance));
            }
            catch (Exception ex)
            {
                _holds = _blind = _afresh = false;
                lock (Gate)
                    _state = default(State);
                Plugin.Log("Shadows by moonlight stopped. " + Faults.Stop(Faults.MoonShadow, ex) + " " + ex);
            }
        }

        /// <summary>For the checks: as if Step had come to this.</summary>
        internal static void TestPut(State now, Asked asked)
        {
            lock (Gate)
            {
                _state = now;
                _asked = _ground = asked;
                _holds = _blind = now.Holds;
            }
        }

        internal static void Step(bool maps)
        {
            long at = Stopwatch.GetTimestamp();
            float seconds = _steppedAt == 0 ? 0f : (float)((at - _steppedAt) / (double)Stopwatch.Frequency);
            _steppedAt = at;

            var a = new Asked { Seconds = seconds, Moon = MoonLight.Direction, HalfWidth = MoonLight.HalfWidth, Share = MoonLight.Share };
            a.On = WeatherState.MoonShadows && WeatherState.MoonShadowStrength > 0f && a.Share > 0.001f && !Faults.Holds(Faults.MoonShadow);
            if (a.On)
            {
                Faults.Trip(Faults.MoonShadow);
                float size = a.Moon.Length();
                if (!(size > 0.5f && size < 2f))
                    a.On = false;       // (not a direction, or not a number)
                else
                    a.Moon /= size;
                PlanetFrame frame = Planets.Now;
                PlanetFacts body = frame.Ground ?? frame.Sky;
                if (body != null && _sunSeen && maps && _turns && InUse())
                {
                    a.Planet = true;
                    a.Place = ShelterFeed.CameraNow - body.Centre;
                    a.Low = ReferenceEquals(body, frame.Sky) && frame.GroundKnown ? Math.Max(frame.LowGround, body.MinRadius) : body.MinRadius;
                    a.High = body.MaxRadius;
                    a.Sun = -_sunGoes;
                }
            }

            lock (Gate)
            {
                _state = Next(_state, a);
                _asked = a;
                if (_state.Holds)
                {
                    // (The game looks along the light with the world's Y for up: straight up or down that would be no picture at all.)
                    Vector3 goes = -_state.Way;
                    if (Math.Abs(goes.Y) > 0.99999f)
                        goes = Vector3.Normalize(goes + new Vector3(0.005f, 0f, 0f));
                    _goes = goes;
                }

                if (_state.Holds)
                    _ground = a;
                _holds = _state.Holds;
                _blind = _state.Holds || _state.Going > 0;
                _afresh = _state.Turned;
            }

            if (a.On)
                FallShadow.Keep(FallShadow.Straight);       // (so that the blocks of the grids near by are to hand for the walk with nothing falling)
        }

        // The game's smoke, glass and billboards must have been built from our copy of Csm.hlsli, or they would take the moon's maps for the sun's.
        private static long _askedInUse;
        private static bool _inUse;

        private static bool InUse()
        {
            if (TestInUse > 0.5f)
                return true;
            long at = Stopwatch.GetTimestamp();
            if (_askedInUse == 0 || at - _askedInUse > 2 * Stopwatch.Frequency)
            {
                _askedInUse = at;
                _inUse = ShaderInstaller.Active && !ShaderInstaller.GameIsBehind && File.Exists(Path.Combine(ShaderInstaller.LiveDir, ShaderOverride.CsmRelativePath));
            }

            return _inUse;
        }

        // ---- the picture --------------------------------------------------------------------------------------------

        private struct Constants
        {
            public Vector4 Lens, Right, Up, Back, To, Planet, Sun, How, Size, Dial;
        }

        private static string Text => ShaderText.Get("MoonShadow.hlsl");

        internal static void Shaders(List<string[]> into)
        {
            into.Add(new[] { Text, "VSMoon", "vs_5_0" });
            into.Add(new[] { Text, "PSMoonProbe", "ps_5_0" });
            into.Add(new[] { Text, "PSMoonTile", "ps_5_0" });
            into.Add(new[] { Text, "PSMoonRaw", "ps_5_0" });
            into.Add(new[] { Text, "PSMoonLay", "ps_5_0" });
            into.Add(new[] { Text, "PSMoonProbeSoft", "ps_5_0" });
            into.Add(new[] { Text, "PSMoonTileSoft", "ps_5_0" });
            into.Add(new[] { Text, "PSMoonRawSoft", "ps_5_0" });
            into.Add(new[] { Text, "PSMoonLaySoft", "ps_5_0" });
        }

        private static Device _device;
        private static DeviceContext _context;
        private static VertexShader _vs;
        private static PixelShader _probeShader, _tileShader, _rawShader, _layShader, _probeSoft, _tileSoft, _rawSoft, _laySoft;
        private static Buffer _constants;
        private static SamplerState _smooth, _exact, _nearer;
        private static RasterizerState _raster;
        private static DepthStencilState _noDepth;
        private static Texture2D _probe, _tile, _raw, _moon;
        private static RenderTargetView _probeTarget, _tileTarget, _rawTarget, _moonTarget;
        private static ShaderResourceView _probeView, _tileView, _rawView, _moonView;
        private static int _wide, _tall;
        private static System.Threading.Tasks.Task _making;
        private static string _said = "no moonlight now";

        /// <summary>
        /// On whichever thread the game is setting its lighting down on, just before it lights the world: works out where the moon's light
        /// reaches and puts the picture where the lighting shader looks for it; and, while the maps are the moon's, writes into the game's
        /// own picture of where the sun reaches (`mask`) what the maps cannot say now. On an error the slot is left empty: moonlight
        /// without shadow. Never throws.
        /// </summary>
        public static void Draw(Device device, DeviceContext game, RenderTargetView mask, Matrix view, Matrix projection)
        {
            if (game == null)
                return;
            lock (Gate)
            {
                ShaderResourceView shown = null;
                try
                {
                    if (device != null && mask != null && (_asked.On && _state.Known && _state.Shown > 0f || _blind) && !Faults.MoonShadow.Stopped)
                        shown = Worked(device, game, mask, ShelterFeed.SceneDepth(), _holds ? Sky.ShadowMaps : null, _holds ? Sky.ShadowSettings : null, view, projection);
                }
                catch (Exception ex)
                {
                    Drop();
                    string then = Faults.Stop(Faults.MoonShadow, ex);
                    Plugin.Log("Shadows by moonlight stopped: moonlight goes without shadow. " + then + " " + ex);
                }

                _shows = shown != null;
                game.PixelShader.SetShaderResource(Slot, shown);
            }
        }

        /// <summary>The picture of where the moon's light reaches, as handed over for the frame that is being set down, for lying snow's own shadow (SnowDeepDraw.cs), on the thread that called Draw. False: there is none now.</summary>
        internal static bool Shown(out RenderTargetView into, out ShaderResourceView from)
        {
            lock (Gate)
            {
                into = _moonTarget;
                from = _moonView;
                return _shows && into != null;
            }
        }

        private static bool _shows;

        // (The checks call this too, with pictures of their own.)
        internal static ShaderResourceView Worked(Device device, DeviceContext game, RenderTargetView mask, ShaderResourceView depth, ShaderResourceView maps, Buffer settings, Matrix view, Matrix projection)
        {
            State now = _state;
            bool holds = _blind;
            Asked asked = holds ? _ground : _asked;
            if (!now.Known)
                now.Way = asked.Moon;       // (nothing is shown of it: only the picture of the sun's reach is wanted)
            if (depth == null || Math.Abs(projection.M11) < 1e-4f || Math.Abs(projection.M22) < 1e-4f || !Built())
                return null;

            int wide, tall;
            using (var picture = mask.ResourceAs<Texture2D>())
            {
                wide = picture.Description.Width;
                tall = picture.Description.Height;
            }

            if (!ReferenceEquals(device, _device) || _layShader == null)
                Make(device);
            if (wide != _wide || tall != _tall)
                Pictures(device, wide, tall);

            bool mapped = now.Holds && maps != null && settings != null;
            // (With none of it to be seen, only the picture of the sun's reach is wanted.)
            float strong = now.Shown * MathHelper.Clamp(WeatherState.MoonShadowStrength, 0f, 1f);
            ShaderResourceView cloud = TestCloud != null ? TestCloud : strong > 0f ? Sky.MoonCloud(device, game, depth, now.Way, view, projection, wide, tall, !mapped || now.Maps < 1f) : null;

            Sharpness(WeatherState.MoonShadowSharpness, out float narrower, out Vector4 dial);
            bool soft = dial.W < 1f, single = dial.X > 0f;
            float moonWide = (float)Math.Tan(MathHelper.Clamp(asked.HalfWidth, 0.002f, 0.5f));
            var data = new Constants
            {
                Lens = new Vector4(1f / Math.Abs(projection.M11), 1f / Math.Abs(projection.M22), projection.M33, projection.M43),
                Right = new Vector4(view.M11, view.M21, view.M31, moonWide),
                Up = new Vector4(view.M12, view.M22, view.M32, 0f),
                Back = new Vector4(view.M13, view.M23, view.M33, 0f),
                To = new Vector4(now.Way, moonWide * narrower),
                Planet = asked.Planet ? new Vector4((Vector3)(-asked.Place), (float)asked.Low) : Vector4.Zero,
                Sun = new Vector4(asked.Planet ? asked.Sun : Vector3.Up, holds ? 1f : 0f),
                How = new Vector4(mapped ? now.Maps : 0f, strong, cloud != null ? 1f : 0f, 1f),
                Size = new Vector4(wide, tall, 1f / wide, 1f / tall),
                Dial = dial,
            };

            DeviceContext context = _context;
            context.UpdateSubresource(ref data, _constants);
            context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            context.InputAssembler.InputLayout = null;
            context.VertexShader.Set(_vs);
            context.Rasterizer.State = _raster;
            context.Rasterizer.SetViewport(0, 0, wide, tall);
            context.OutputMerger.SetDepthStencilState(_noDepth);
            context.OutputMerger.SetBlendState(null);
            PixelShaderStage stage = context.PixelShader;
            stage.SetConstantBuffer(0, _constants);
            stage.SetSampler(0, _smooth);
            stage.SetSampler(1, _exact);
            stage.SetSampler(2, _nearer);
            stage.SetShaderResource(1, depth);
            stage.SetShaderResource(2, cloud);
            if (mapped)
            {
                stage.SetConstantBuffer(4, settings);
                stage.SetShaderResource(8, maps);
            }

            FallShadow.Bind(stage);
            if (strong > 0f)
            {
                // A look into every square of four by four pixels; what each has to do; and the pixels that have to be worked out.
                context.Rasterizer.SetViewport(0, 0, (wide + 3) / 4, (tall + 3) / 4);
                context.OutputMerger.SetRenderTargets(_probeTarget);
                stage.Set(soft ? _probeSoft : _probeShader);
                context.Draw(3, 0);
                if (TestStop == 1)
                    return Handed(game);
                context.OutputMerger.SetRenderTargets(_tileTarget);
                stage.SetShaderResource(4, _probeView);
                stage.Set(soft ? _tileSoft : _tileShader);
                context.Draw(3, 0);
                if (TestStop == 2)
                    return Handed(game);
                context.OutputMerger.SetRenderTargets(_rawTarget);
                context.Rasterizer.SetViewport(0, 0, (wide + 1) / 2, tall);
                stage.SetShaderResource(5, _tileView);
                if (single)
                {
                    if (soft)
                        context.Rasterizer.SetViewport(0, 0, (wide + 3) / 4 * 2, (tall + 3) / 4 * 2);
                    stage.Set(soft ? _rawSoft : _rawShader);
                    context.Draw(3, 0);
                }

                if (TestStop == 3)
                    return Handed(game);
                context.Rasterizer.SetViewport(0, 0, wide, tall);
            }

            if (holds)
                context.OutputMerger.SetRenderTargets((DepthStencilView)null, _moonTarget, mask);
            else
                context.OutputMerger.SetRenderTargets(_moonTarget);
            stage.SetShaderResource(3, _rawView);
            stage.Set(soft ? _laySoft : _layShader);
            context.Draw(3, 0);
            _said = !now.Holds ? "by a walk to the moon (the sun still reaches things near by)" : now.Maps > 0.99f ? "from the game's own shadow maps" : "going over to the game's own shadow maps";
            return Handed(game);
        }

        /// <summary>
        /// What the setting comes to. `narrower`: what the moon's width is taken times, over 1. `dial`, for the shaders under 1: how much the pixels worked out one by one count, in how
        /// many places each asks how far off what stands in the way is, and in how many whether anything does, and the setting itself. (At 1: 1, and 1 for its x and w.)
        /// </summary>
        internal static void Sharpness(float set, out float narrower, out Vector4 dial)
        {
            float s = MathHelper.Clamp((float)Math.Round(set, 2), 0f, 2f);     // (as the slider has it: a hair under 1 is 1)
            narrower = s > 1f ? (float)Math.Pow(0.25, s - 1f) : 1f;
            float single = MathHelper.Clamp((s - 0.35f) / 0.65f, 0f, 1f);
            dial = new Vector4(single, (float)Math.Round(8f + 12f * single), (float)Math.Round(8f + 12f * single), Math.Min(s, 1f));
        }

        // What was recorded goes to the card.
        private static ShaderResourceView Handed(DeviceContext game)
        {
            _context.ClearState();
            using (CommandList commands = _context.FinishCommandList(false))
            {
                GpuTime.Open(game);
                game.ExecuteCommandList(commands, true);
                GpuTime.Close(game, "shadows by moonlight");
            }

            return _moonView;
        }

        // The first time after their text has changed the shaders are built off to the side. True once they are there.
        private static bool Built()
        {
            if (_making == null)
            {
                _making = System.Threading.Tasks.Task.Run(() =>
                {
                    var wanted = new List<string[]>();
                    Shaders(wanted);
                    string failed = ShaderBin.CompileEach(wanted);
                    if (failed != null)
                        throw new InvalidOperationException(failed);
                });
            }

            if (!_making.IsCompleted)
                return false;
            if (_making.IsFaulted)
            {
                string failed = _making.Exception?.GetBaseException().Message;
                _making = null;
                throw new InvalidOperationException("the shaders would not build: " + failed);
            }

            return true;
        }

        /// <summary>For the menu.</summary>
        internal static string Status
        {
            get
            {
                if (Faults.MoonShadow.Stopped)
                    return Faults.Brief(Faults.MoonShadow);
                if (!WeatherState.MoonShadows || WeatherState.MoonShadowStrength <= 0f)
                    return "off";
                return MoonLight.Share <= 0.001f ? "no moonlight now" : _said;
            }
        }

        private static void Make(Device device)
        {
            Let();
            _device = device;
            using (ShaderBin.Built vs = ShaderBin.Compile(Text, "VSMoon", "vs_5_0"))
            using (ShaderBin.Built probe = ShaderBin.Compile(Text, "PSMoonProbe", "ps_5_0"))
            using (ShaderBin.Built tile = ShaderBin.Compile(Text, "PSMoonTile", "ps_5_0"))
            using (ShaderBin.Built raw = ShaderBin.Compile(Text, "PSMoonRaw", "ps_5_0"))
            using (ShaderBin.Built lay = ShaderBin.Compile(Text, "PSMoonLay", "ps_5_0"))
            using (ShaderBin.Built probeSoft = ShaderBin.Compile(Text, "PSMoonProbeSoft", "ps_5_0"))
            using (ShaderBin.Built tileSoft = ShaderBin.Compile(Text, "PSMoonTileSoft", "ps_5_0"))
            using (ShaderBin.Built rawSoft = ShaderBin.Compile(Text, "PSMoonRawSoft", "ps_5_0"))
            using (ShaderBin.Built laySoft = ShaderBin.Compile(Text, "PSMoonLaySoft", "ps_5_0"))
            {
                _vs = new VertexShader(device, vs.Bytecode);
                _probeShader = new PixelShader(device, probe.Bytecode);
                _tileShader = new PixelShader(device, tile.Bytecode);
                _rawShader = new PixelShader(device, raw.Bytecode);
                _layShader = new PixelShader(device, lay.Bytecode);
                _probeSoft = new PixelShader(device, probeSoft.Bytecode);
                _tileSoft = new PixelShader(device, tileSoft.Bytecode);
                _rawSoft = new PixelShader(device, rawSoft.Bytecode);
                _laySoft = new PixelShader(device, laySoft.Bytecode);
            }

            _context = new DeviceContext(device);
            _constants = GpuMemory.Made(new Buffer(device, sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "MoonShadow.constants");
            _smooth = Sampler(device, Filter.MinMagMipLinear, Comparison.Never);
            _exact = Sampler(device, Filter.MinMagMipPoint, Comparison.Never);
            _nearer = Sampler(device, Filter.ComparisonMinMagLinearMipPoint, Comparison.LessEqual);
            var raster = RasterizerStateDescription.Default();
            raster.CullMode = CullMode.None;
            raster.IsDepthClipEnabled = false;
            _raster = new RasterizerState(device, raster);
            var depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            _noDepth = new DepthStencilState(device, depth);
        }

        private static SamplerState Sampler(Device device, Filter filter, Comparison compares)
        {
            return new SamplerState(device, new SamplerStateDescription
            {
                Filter = filter, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = compares, MaximumLod = float.MaxValue, MaximumAnisotropy = 1,
            });
        }

        private static void Pictures(Device device, int wide, int tall)
        {
            LetPictures();
            Picture(device, (wide + 3) / 4, (tall + 3) / 4, Format.R8G8B8A8_UNorm, out _probe, out _probeTarget, out _probeView);
            Picture(device, (wide + 3) / 4, (tall + 3) / 4, Format.R8G8B8A8_UNorm, out _tile, out _tileTarget, out _tileView);
            Picture(device, (wide + 3) / 4 * 2, Math.Max(tall, 2), Format.R8_UNorm, out _raw, out _rawTarget, out _rawView);
            Picture(device, wide, tall, Format.R8_UNorm, out _moon, out _moonTarget, out _moonView);
            _wide = wide;
            _tall = tall;
        }

        private static void Picture(Device device, int wide, int tall, Format format, out Texture2D picture, out RenderTargetView target, out ShaderResourceView view)
        {
            picture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            }), "MoonShadow.Picture (moon passes)");
            target = new RenderTargetView(device, picture);
            view = new ShaderResourceView(device, picture);
        }

        // Throws away whatever of a pass was already recorded.
        private static void Drop()
        {
            try
            {
                if (_context == null)
                    return;
                _context.ClearState();
                using (_context.FinishCommandList(false)) { }
            }
            catch { }
        }

        private static void LetPictures()
        {
            Utilities.Dispose(ref _probeView);
            Utilities.Dispose(ref _probeTarget);
            Utilities.Dispose(ref _probe);
            Utilities.Dispose(ref _tileView);
            Utilities.Dispose(ref _tileTarget);
            Utilities.Dispose(ref _tile);
            Utilities.Dispose(ref _rawView);
            Utilities.Dispose(ref _rawTarget);
            Utilities.Dispose(ref _raw);
            Utilities.Dispose(ref _moonView);
            Utilities.Dispose(ref _moonTarget);
            Utilities.Dispose(ref _moon);
            _wide = _tall = 0;
        }

        private static void Let()
        {
            LetPictures();
            Utilities.Dispose(ref _vs);
            Utilities.Dispose(ref _probeShader);
            Utilities.Dispose(ref _tileShader);
            Utilities.Dispose(ref _rawShader);
            Utilities.Dispose(ref _layShader);
            Utilities.Dispose(ref _probeSoft);
            Utilities.Dispose(ref _tileSoft);
            Utilities.Dispose(ref _rawSoft);
            Utilities.Dispose(ref _laySoft);
            Utilities.Dispose(ref _context);
            Utilities.Dispose(ref _constants);
            Utilities.Dispose(ref _smooth);
            Utilities.Dispose(ref _exact);
            Utilities.Dispose(ref _nearer);
            Utilities.Dispose(ref _raster);
            Utilities.Dispose(ref _noDepth);
            _device = null;
        }

        /// <summary>Lets go of everything. (On unload, after the hooks are out: the next frame's maps are the sun's whether this is called or not.)</summary>
        public static void Release()
        {
            lock (Gate)
            {
                _holds = _blind = _afresh = false;
                _state = default(State);
                _asked = default(Asked);
                _steppedAt = 0;
                Let();
            }

            Faults.Clear(Faults.MoonShadow);
        }
    }
}
