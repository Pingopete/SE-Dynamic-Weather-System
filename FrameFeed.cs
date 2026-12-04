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
        private static int _skyDiffuse = -1, _skySpecular = -1;   // the game's own two settings for the light of the sky, dimmed under thick cloud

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
                    int light = Offset(frame, "EnvironmentLight", out Type lightType);
                    _skyDiffuse = light + Offset(lightType, "AmbientDiffuseFactor", out _);
                    _skySpecular = light + Offset(lightType, "AmbientSpecularFactor", out _);
                }
                catch (Exception ex)
                {
                    _skyDiffuse = _skySpecular = -1;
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

            // The build-up records, tuning values and sealed-room maps go through their own buffer.
            ShelterFeed.OnFrame(camera);

            // What follows is all the shader needs besides that buffer (material, up, camera
            // offset), plus an amount and wind direction it only uses if the buffer is not
            // reaching it.
            float amount = Scene.FallbackAmount;
            Vector3 up = WeatherState.Up;
            Vector3 wind = WeatherState.WindSpeedNow > 0.5f ? WeatherState.WindDirection : Vector3.Zero;

            fixed (T* pointer = &data)
            {
                byte* b = (byte*)pointer;

                float dim = WeatherState.AmbientDim;
                if (_skyDiffuse >= 0 && _skySpecular + 4 <= _size && dim < 0.999f && dim > 0.05f)
                {
                    *(float*)(b + _skyDiffuse) *= dim;
                    *(float*)(b + _skySpecular) *= dim;
                }

                *(float*)(b + _fogPad) = amount;
                *(float*)(b + _postRes0) = WeatherState.Type;

                *(float*)(b + _envPad0) = up.X;
                *(float*)(b + _envPad1) = up.Y;
                *(float*)(b + _foliagePad) = up.Z;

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
