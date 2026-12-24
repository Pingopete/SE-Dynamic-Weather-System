using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using HarmonyLib;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Feeds the overlay's inputs to the shaders once per frame.
    ///
    /// The game rebuilds its per-frame constant block from scratch every frame in
    /// MyCommon.UpdateFrameConstants and uploads it straight away. That block has padding
    /// fields the game never sets. A transpiler adds one call just before the upload, and that
    /// call writes our values into the padding. Because the block is zeroed first, anything we
    /// do not write reads as zero in the shader, which the overlay treats as "off".
    /// </summary>
    internal static unsafe class FrameFeed
    {
        /// <summary>The camera offset sent to the shader is wrapped to this many metres. Must match the overlay's noise periods.</summary>
        private const double WrapMetres = 256.0;

        public static bool Ready { get; private set; }

        private static int _size;
        private static int _envPad0, _envPad1, _foliagePad;       // up vector
        private static int _screenPad0;                           // wrapped camera position (3 floats)
        private static int _voxelPad;                             // wind direction (3 floats)
        private static int _fogPad;                               // amount
        private static int _postRes0;                             // layer type
        private static int _skyDiffuse = -1, _skySpecular = -1;
        private static int _windVec = -1, _gustDrift = -1, _gustStrength = -1, _gustSmall = -1;     // the game's own wind for grass and trees; and, in two places the game's shaders leave unused, how far the gusty air has gone and how gusty it is
        private static int _sunColour = -1, _sunFactor = -1;      // the game's sun: its colour times its strength, and how much of it lights a matt surface
        private static bool _sunTold;   // the game's own two settings for the light of the sky, dimmed under thick cloud

        private static FieldInfo _dataField;
        private static MethodInfo _hook;
        private static Func<Vector3D> _cameraPosition;
        private static bool _transpiled;

        public static bool Apply(Harmony harmony)
        {
            try
            {
                Type common = AccessTools.TypeByName("VRageRender.MyCommon");
                Type frame = common?.GetNestedType("MyFrameConstantsLayout", AccessTools.all);
                _dataField = common == null ? null : AccessTools.Field(common, "FrameConstantsData");
                MethodInfo update = common == null ? null : AccessTools.Method(common, "UpdateFrameConstants");
                if (frame == null || _dataField == null || update == null)
                {
                    Plugin.Log("Frame constants not found; the overlay will stay off.");
                    return false;
                }

                _size = Marshal.SizeOf(frame);
                int environment = Offset(frame, "Environment", out Type environmentType);
                int screen = Offset(frame, "Screen", out Type screenType);
                int foliage = Offset(frame, "Foliage", out Type foliageType);
                int fog = Offset(frame, "Fog", out Type fogType);
                int voxel = Offset(frame, "Voxel", out Type voxelType);
                int post = Offset(frame, "Postprocess", out Type postType);

                _envPad0 = environment + Offset(environmentType, "__pad0", out _);
                _envPad1 = environment + Offset(environmentType, "__pad1", out _);
                _screenPad0 = screen + Offset(screenType, "__pad0", out _);
                _foliagePad = foliage + Offset(foliageType, "__pad", out _);
                _fogPad = fog + Offset(fogType, "__pad0", out _);
                _voxelPad = voxel + Offset(voxelType, "__pad", out _);
                _postRes0 = post + Offset(postType, "Res0", out _);

                // The shader reads these by name, so the layout must be the one it was written for.
                if (Offset(screenType, "__pad2", out _) - Offset(screenType, "__pad0", out _) != 8 || _voxelPad + 12 > _size)
                {
                    Plugin.Log("Frame constants layout is not as expected; the overlay will stay off.");
                    return false;
                }

                try
                {
                    // Grass and trees. (The last three numbers of the light settings and the last of the
                    // post-process settings are padding in the game's shaders: Frame.hlsli, Light.__pad0 and Post.Res1.)
                    int lightAt = Offset(frame, "EnvironmentLight", out Type lightKind);
                    int drift = lightAt + Offset(lightKind, "PointShadowResolutionPadding", out _);
                    int strength = post + Offset(postType, "Res1", out _);
                    int vec = foliage + Offset(foliageType, "WindVector", out _);
                    // (The smallest gusts have the second sun disc's colour and the padding after it, SunDiscColor2 and _pad1: the game fills them, and none of its shaders reads them.)
                    int small = lightAt + Offset(lightKind, "SunDiscColor2", out _);
                    if (small + 12 == lightAt + Offset(lightKind, "AmbientLightsGatherRadius", out _) && drift + 12 == lightAt + Marshal.SizeOf(lightKind) && strength + 4 <= _size && vec + 12 <= _size)
                    {
                        _gustDrift = drift;
                        _gustStrength = strength;
                        _gustSmall = small;
                        _windVec = vec;
                    }
                    else
                    {
                        Plugin.Log("The frame constants are not laid out as expected for the wind; grass keeps the game's own wind.");
                    }
                }
                catch (Exception ex)
                {
                    _windVec = _gustDrift = _gustStrength = _gustSmall = -1;
                    Plugin.Log("The game's wind settings were not found (" + ex.Message + "); grass keeps the game's own wind.");
                }

                try
                {
                    int light = Offset(frame, "EnvironmentLight", out Type lightType);
                    _skyDiffuse = light + Offset(lightType, "AmbientDiffuseFactor", out _);
                    _skySpecular = light + Offset(lightType, "AmbientSpecularFactor", out _);
                    _sunColour = light + Offset(lightType, "SunColorRaw", out _);
                    _sunFactor = light + Offset(lightType, "SunDiffuseFactor", out _);
                }
                catch (Exception ex)
                {
                    _skyDiffuse = _skySpecular = _sunColour = _sunFactor = -1;
                    Plugin.Log("The game's sky light settings were not found (" + ex.Message + "); thick cloud will not dim the light near you.");
                }

                _cameraPosition = BuildCameraAccessor();
                _hook = typeof(FrameFeed).GetMethod(nameof(Hook), BindingFlags.Public | BindingFlags.Static).MakeGenericMethod(frame);

                harmony.Patch(update, transpiler: new HarmonyMethod(typeof(FrameFeed), nameof(Transpiler)));

                Ready = _transpiled;
                Plugin.Log(Ready
                    ? "Frame feed installed (" + _size + " byte frame constants)."
                    : "Frame feed could not be inserted; the overlay will stay off.");
                return Ready;
            }
            catch (Exception ex)
            {
                Plugin.Log("Frame feed failed: " + ex);
                Ready = false;
                return false;
            }
        }

        private static int Offset(Type type, string field, out Type fieldType)
        {
            FieldInfo info = type.GetField(field, AccessTools.all);
            if (info == null)
                throw new MissingFieldException(type.FullName, field);

            fieldType = info.FieldType;
            return (int)Marshal.OffsetOf(type, field);
        }

        // MyRender11.Environment.Matrices.CameraPosition: the exact double-precision camera
        // position this frame is rendered from. The game-thread camera is a frame out of step,
        // which would make the pattern wobble while moving.
        private static Func<Vector3D> BuildCameraAccessor()
        {
            Type render = AccessTools.TypeByName("VRageRender.MyRender11");
            FieldInfo environment = AccessTools.Field(render, "Environment");
            FieldInfo matrices = AccessTools.Field(environment.FieldType, "Matrices");
            FieldInfo position = AccessTools.Field(matrices.FieldType, "CameraPosition");

            Expression body = Expression.Field(Expression.Field(Expression.Field(null, environment), matrices), position);
            return Expression.Lambda<Func<Vector3D>>(body).Compile();
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);

            // First upload: "MyMapping.MapDiscard(FrameConstants)". Our call goes in front of the
            // instruction that loads the buffer, i.e. after every field has been filled in.
            int map = list.FindIndex(i => (i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt) && i.operand is MethodInfo m && m.Name == "MapDiscard");
            if (map < 1 || !(list[map - 1].operand is MethodInfo getter) || getter.Name != "get_FrameConstants")
            {
                Plugin.Log("UpdateFrameConstants does not look as expected; leaving it unpatched.");
                return list;
            }

            CodeInstruction bufferLoad = list[map - 1];
            var loadData = new CodeInstruction(OpCodes.Ldsflda, _dataField);
            loadData.labels.AddRange(bufferLoad.labels);
            bufferLoad.labels.Clear();

            list.Insert(map - 1, loadData);
            list.Insert(map, new CodeInstruction(OpCodes.Call, _hook));

            _transpiled = true;
            return list;
        }

        /// <summary>Called on the render thread with the frame constants about to be uploaded.</summary>
        public static void Hook<T>(ref T data) where T : unmanaged
        {
            if (!Ready || sizeof(T) != _size)
                return;

            Vector3D camera;
            try
            {
                camera = _cameraPosition();
            }
            catch
            {
                // Never let a problem here take the render thread down; the overlay just stays off.
                Ready = false;
                return;
            }

            // Which moment of the weather this frame shows. Everything after this reads that one.
            AsShown.Frame();

            // The build-up records, tuning values and sealed-room maps go through their own buffer.
            ShelterFeed.OnFrame(camera);

            // What follows is all the shader needs besides that buffer (material, up, camera
            // offset), plus an amount and wind direction it only uses if the buffer is not
            // reaching it.
            // (While a ground fault view is on, the amount carries which one in its place, as a number below nothing. These
            // constants reach a shader even when the plugin's own buffer does not, and that is one of the faults the view is
            // there to show. A shader built before the view takes a number below nothing as no amount. See WS_GroundView
            // in Overlay.hlsli.)
            float amount = WeatherState.GroundView > 0 ? -WeatherState.GroundView : Scene.FallbackAmount;
            Vector3 up = WeatherState.Up;
            Vector3 wind = WeatherState.WindSpeedNow > 0.5f ? WeatherState.WindDirection : Vector3.Zero;

            fixed (T* pointer = &data)
            {
                byte* b = (byte*)pointer;

                // The game's sun, as its own lighting uses it: a matt white surface square on to it
                // reads colour times factor over pi (Lighting/LightingModel.hlsli). Cloud and air take their light from the same number.
                if (_sunColour >= 0 && _sunFactor >= 0 && _sunColour + 12 <= _size && _sunFactor + 4 <= _size)
                {
                    float* s = (float*)(b + _sunColour);
                    float factor = *(float*)(b + _sunFactor) / (float)Math.PI;
                    var gives = new Vector3(s[0] * factor, s[1] * factor, s[2] * factor);
                    if (gives.X >= 0f && gives.Y >= 0f && gives.Z >= 0f && gives.X < 1e4f && gives.Y < 1e4f && gives.Z < 1e4f)
                    {
                        WeatherState.SunGives = gives;

                        // Keep the camera tint for glass and the other forward passes. Opaque
                        // surfaces use the original directional RGB and their own local air.
                        Sky.NoteWorldSun(new Vector3(s[0], s[1], s[2]));
                        if (WeatherState.TintGameSun && WeatherState.OwnAir && WeatherState.SkyModel
                            && System.Diagnostics.Stopwatch.GetTimestamp() - Sky.SunTintTicks < System.Diagnostics.Stopwatch.Frequency / 2)
                        {
                            Vector3 tint = Sky.SunTint;
                            s[0] *= tint.X;
                            s[1] *= tint.Y;
                            s[2] *= tint.Z;
                        }
                        // (Words for the status page: put together only while the menu is open, and the once it goes in the
                        // log. They were put together every frame: three numbers turned to text and seven strings joined.)
                        if (!_sunTold || ShelterFeed.MenuOpen())
                            WeatherState.SunStatus = "white in full sun reads " + gives.X.ToString("0.0") + ", " + gives.Y.ToString("0.0") + ", " + gives.Z.ToString("0.0") + " in the game's picture (from the game's own sun).";
                        if (!_sunTold)
                        {
                            _sunTold = true;
                            Plugin.Log("Cloud and air brightness: taken from the game's sun, " + WeatherState.SunStatus);
                        }
                    }
                }
                else if (!_sunTold)
                {
                    _sunTold = true;
                    WeatherState.SunStatus = "the game's sun could not be read; 16 is assumed for white in full sun.";
                    Plugin.Log("Cloud and air brightness: " + WeatherState.SunStatus);
                }

                float dim = WeatherState.AmbientDim;
                if (_skyDiffuse >= 0 && _skySpecular + 4 <= _size && dim < 0.999f && dim > 0.05f)
                {
                    *(float*)(b + _skyDiffuse) *= dim;
                    *(float*)(b + _skySpecular) *= dim;
                }

                *(float*)(b + _fogPad) = amount;
                *(float*)(b + _postRes0) = Materials.Now.Number;

                *(float*)(b + _envPad0) = up.X;
                *(float*)(b + _envPad1) = up.Y;
                *(float*)(b + _foliagePad) = up.Z;

                // The wind for the game's grass and trees is ours: which way, and how far it lays the
                // grass over (a quarter turn would be 1; a gale lays it most of the way). With it go
                // how far the gusty air has been carried and how gusty it is, for the grass shader
                // to work the gusts out blade by blade.
                Gusts.Update(WeatherState.WindDirection * WeatherState.WindSpeedSteady, camera);
                if (PerfTrace.On)
                    PerfTrace.Put("weather_shown", "behind_ms,wind_ms,wind_way_deg,gust_strength,cold_air,rain_here", AsShown.BehindMs, WeatherState.WindSpeedSteady,
                        Math.Atan2(Vector3.Dot(WeatherState.WindDirection, WeatherState.East), Vector3.Dot(WeatherState.WindDirection, WeatherState.North)) * 180.0 / Math.PI, Gusts.Strength, Sky.NewHere?.Outflow ?? 0f, WeatherState.RainHere);
                if (_windVec >= 0)
                {
                    float lean = MathHelper.Clamp(WeatherState.WindSpeedLocal / 25f, 0f, 1f) * 0.9f * MathHelper.Clamp(WeatherState.GrassBend, 0f, 3f);
                    float* v = (float*)(b + _windVec);
                    v[0] = WeatherState.WindDirection.X * lean;
                    v[1] = WeatherState.WindDirection.Y * lean;
                    v[2] = WeatherState.WindDirection.Z * lean;

                    Vector3 gone = Gusts.DriftFor(camera, WrapMetres);
                    float* g = (float*)(b + _gustDrift);
                    g[0] = gone.X;
                    g[1] = gone.Y;
                    g[2] = gone.Z;
                    *(float*)(b + _gustStrength) = Gusts.Strength;
                    Vector4 pocket = Gusts.SmallHere;
                    float* s = (float*)(b + _gustSmall);
                    s[0] = pocket.X;
                    s[1] = pocket.Y;
                    s[2] = pocket.Z;
                    s[3] = pocket.W * Gusts.Bends(WeatherState.WindSpeedSteady);
                }

                float* w = (float*)(b + _voxelPad);
                w[0] = wind.X;
                w[1] = wind.Y;
                w[2] = wind.Z;

                float* c = (float*)(b + _screenPad0);
                c[0] = Wrap(camera.X);
                c[1] = Wrap(camera.Y);
                c[2] = Wrap(camera.Z);
            }
        }

        private static float Wrap(double value)
        {
            return (float)(value - Math.Floor(value / WrapMetres) * WrapMetres);
        }
    }
}
