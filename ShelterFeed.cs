using System;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// Render-thread side of the extra shader inputs: one constant buffer (tuning values, the
    /// ground's build-up, and the table of tracked objects) and one 3D texture (every sealed-room
    /// map, side by side).
    ///
    /// Both are plain Direct3D objects owned by the plugin. They sit in slots the game never
    /// uses, so the game's own render-state tracking is not disturbed, and they are bound at the
    /// start of each geometry pass by two small postfix patches. If any of this fails the
    /// shader reads zeros and falls back to the simple directional look.
    /// </summary>
    internal static unsafe class ShelterFeed
    {
        /// <summary>Pixel-shader constant buffer slot. The game uses 0 to 7. Must match Overlay.hlsli.</summary>
        public const int ConstantSlot = 12;

        /// <summary>Pixel-shader texture slot. The game uses up to 29. Must match Overlay.hlsli.</summary>
        public const int TextureSlot = 40;

        // Layout, in float4s (must match cbuffer WS_Extra in Overlay.hlsli):
        //   0      tune    x scatter, y probe distance (cells), z entry count, w 1 = this buffer is fed
        //   1      misc    x debug view, y sealed-room test on, z terrain on, w deepest build-up anywhere
        //   2..4   ground frame rows (world direction -> ground frame: east, up, north)
        //   5, 6   ground build-up: +X +Y +Z / -X -Y -Z
        //   7..54  8 entries of 6: three position rows, box (xyz size, w atlas offset or -1), build-up + / -
        //   55     planet the camera is on: xyz centre relative to the camera, w how far its terrain reaches (0 = none)
        //   56     flow for anything standing still: wind + fall, world axes, m/s
        //   57..64 the same for each entry, less the entry's own velocity
        // New fields are added at the END, so a shader built for an older layout still reads what it expects
        // during the moments after a hot reload when it is still the one in use.
        private const int HeaderVectors = 7;
        private const int EntryVectors = 6;
        private const int TailVectors = 1 + 1 + Scene.MaxEntries;
        private const int FlowIndex = PlanetIndex + 4;
        private const int PlanetIndex = (HeaderVectors + Scene.MaxEntries * EntryVectors) * 4;
        private const int FloatCount = (HeaderVectors + Scene.MaxEntries * EntryVectors + TailVectors) * 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct Constants
        {
            public fixed float Data[FloatCount];
        }

        public static bool Ready { get; private set; }

        private static readonly Scene.Frame Frame = new Scene.Frame();

        private static Func<Device> _device;
        private static Func<object, DeviceContext> _contextFromPass;
        private static Func<object, DeviceContext> _contextFromRc;

        private static Buffer _constants;
        private static Texture3D _texture;
        private static ShaderResourceView _view;
        private static int _textureVersion = -1;
        private static Vector3I _textureSize;
        private static bool _stopped;
        private static int _errors;

        public static bool Apply(Harmony harmony)
        {
            try
            {
                Type render = AccessTools.TypeByName("VRageRender.MyRender11");
                Type pass = AccessTools.TypeByName("VRageRender.MyRenderingPass");
                Type stage2Pass = AccessTools.TypeByName("VRage.Render11.GeometryStage2.RenderPass.MyGBufferRenderPass");
                Type context = AccessTools.TypeByName("VRage.Render11.RenderContext.MyRenderContext");

                PropertyInfo deviceInstance = render == null ? null : AccessTools.Property(render, "DeviceInstance");
                PropertyInfo passRc = pass == null ? null : AccessTools.Property(pass, "RC");
                PropertyInfo deviceContext = context == null ? null : AccessTools.Property(context, "DeviceContext");
                MethodInfo begin = pass == null ? null : AccessTools.Method(pass, "Begin");
                MethodInfo beginDraw = stage2Pass == null ? null : AccessTools.Method(stage2Pass, "BeginDraw");

                if (deviceInstance == null || passRc == null || deviceContext == null || begin == null || beginDraw == null)
                {
                    Plugin.Log("Render pass hooks not found; build-up records and sealed rooms will not reach the shaders.");
                    return false;
                }

                _device = Expression.Lambda<Func<Device>>(
                    Expression.Convert(Expression.Property(null, deviceInstance), typeof(Device))).Compile();

                ParameterExpression arg = Expression.Parameter(typeof(object), "o");
                _contextFromRc = Expression.Lambda<Func<object, DeviceContext>>(
                    Expression.Convert(Expression.Property(Expression.Convert(arg, context), deviceContext), typeof(DeviceContext)), arg).Compile();
                _contextFromPass = Expression.Lambda<Func<object, DeviceContext>>(
                    Expression.Convert(Expression.Property(Expression.Property(Expression.Convert(arg, pass), passRc), deviceContext), typeof(DeviceContext)), arg).Compile();

                // Old pipeline (terrain, characters, some blocks): every geometry pass starts in MyRenderingPass.Begin.
                harmony.Patch(begin, postfix: new HarmonyMethod(typeof(ShelterFeed), nameof(PassBeginPostfix)));
                // New pipeline: the G-buffer pass sets up its context in BeginDraw.
                harmony.Patch(beginDraw, postfix: new HarmonyMethod(typeof(ShelterFeed), nameof(Stage2BeginPostfix)));

                // New pipeline, transparent pass: where glass panes are drawn.
                Type transparentPass = AccessTools.TypeByName("VRage.Render11.GeometryStage2.RenderPass.MyTransparentRenderPass");
                MethodInfo transparentBegin = transparentPass == null ? null : AccessTools.Method(transparentPass, "BeginDraw");
                if (transparentBegin != null)
                    harmony.Patch(transparentBegin, postfix: new HarmonyMethod(typeof(ShelterFeed), nameof(Stage2BeginPostfix)));
                else
                    Plugin.Log("Transparent pass hook not found; glass panes will not collect.");

                _stopped = false;
                Ready = true;
                Plugin.Log("Render pass hooks installed (constants b" + ConstantSlot + ", sealed-room maps t" + TextureSlot + ").");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log("Render pass hooks failed: " + ex);
                Ready = false;
                return false;
            }
        }

        /// <summary>Render thread, once per frame, before any geometry pass is recorded.</summary>
        public static void OnFrame(Vector3D camera)
        {
            if (!Ready || _stopped)
                return;

            try
            {
                Device device = _device();
                if (device == null)
                    return;

                if (_constants == null)
                {
                    _constants = new Buffer(device, new BufferDescription(
                        sizeof(Constants), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
                }

                Scene.CopyFrame(Frame);

                Scene.Atlas atlas = Frame.Atlas;
                if (atlas == null)
                {
                    if (_view != null)
                        ReleaseTexture();
                }
                else if (atlas.Version != _textureVersion)
                {
                    Upload(device, atlas);
                }

                Constants data = default;
                Fill(data.Data, Frame, camera, _view != null);
                device.ImmediateContext.UpdateSubresource(ref data, _constants);
            }
            catch (Exception ex)
            {
                LogError("frame update", ex);
            }
        }

        /// <summary>Writes the constant buffer contents. Separate and free of Direct3D so it can be checked without the game.</summary>
        internal static void Fill(float* f, Scene.Frame frame, Vector3D camera, bool mapsBound)
        {
            for (int i = 0; i < FloatCount; i++)
                f[i] = 0f;

            f[0] = WeatherState.Scatter;
            f[1] = WeatherState.Probe;
            f[2] = frame.Count;
            f[3] = 1f;

            f[4] = WeatherState.DebugView ? 1f : 0f;
            f[5] = WeatherState.ShelterEnabled ? 1f : 0f;
            f[6] = WeatherState.TerrainEnabled ? 1f : 0f;
            f[7] = frame.MaxDepth;

            Put(f + 8, frame.GroundRow0, 0f);
            Put(f + 12, frame.GroundRow1, 0f);
            Put(f + 16, frame.GroundRow2, 0f);
            Put(f + 20, new Vector3(frame.GPX, frame.GPY, frame.GPZ), 0f);
            Put(f + 24, new Vector3(frame.GNX, frame.GNY, frame.GNZ), 0f);
            Put(f + PlanetIndex, (Vector3)(frame.PlanetCentre - camera), frame.PlanetRadius);
            Put(f + FlowIndex, frame.GroundFlow, 0f);
            for (int i = 0; i < frame.Count; i++)
                Put(f + FlowIndex + 4 + i * 4, frame.Entries[i].Flow, 0f);

            for (int i = 0; i < frame.Count; i++)
            {
                ref Scene.Entry entry = ref frame.Entries[i];
                float* e = f + (HeaderVectors + i * EntryVectors) * 4;

                ShelterMath.BuildRows(ref entry.WorldInv, camera, entry.Scale, entry.Offset, out Vector4 r0, out Vector4 r1, out Vector4 r2);
                Put(e, r0);
                Put(e + 4, r1);
                Put(e + 8, r2);
                // Negative values are markers (no map, or a character's entry) and pass through untouched.
                Put(e + 12, entry.Size, entry.AtlasX < 0f || mapsBound ? entry.AtlasX : -1f);
                Put(e + 16, new Vector3(entry.PX, entry.PY, entry.PZ), 0f);
                Put(e + 20, new Vector3(entry.NX, entry.NY, entry.NZ), 0f);
            }
        }

        private static void Put(float* target, Vector3 xyz, float w)
        {
            target[0] = xyz.X;
            target[1] = xyz.Y;
            target[2] = xyz.Z;
            target[3] = w;
        }

        private static void Put(float* target, Vector4 value)
        {
            target[0] = value.X;
            target[1] = value.Y;
            target[2] = value.Z;
            target[3] = value.W;
        }

        private static void ReleaseTexture()
        {
            ShaderResourceView oldView = _view;
            Texture3D oldTexture = _texture;
            _view = null;
            _texture = null;
            _textureVersion = -1;
            oldView?.Dispose();
            oldTexture?.Dispose();
        }

        private static void Upload(Device device, Scene.Atlas atlas)
        {
            // Same size as last time (the usual case while a room is filling or clearing): overwrite in place.
            if (_texture != null && _view != null && _textureSize.X == atlas.X && _textureSize.Y == atlas.Y && _textureSize.Z == atlas.Z)
            {
                fixed (byte* pointer = atlas.Data)
                    device.ImmediateContext.UpdateSubresource(new SharpDX.DataBox((IntPtr)pointer, atlas.X, atlas.X * atlas.Y), _texture, 0);

                _textureVersion = atlas.Version;
                return;
            }

            ReleaseTexture();

            var description = new Texture3DDescription
            {
                Width = atlas.X,
                Height = atlas.Y,
                Depth = atlas.Z,
                MipLevels = 1,
                Format = Format.R8_UNorm,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
                CpuAccessFlags = CpuAccessFlags.None,
                OptionFlags = ResourceOptionFlags.None,
            };

            fixed (byte* pointer = atlas.Data)
            {
                var box = new SharpDX.DataBox((IntPtr)pointer, atlas.X, atlas.X * atlas.Y);
                _texture = new Texture3D(device, description, new[] { box });
            }

            _view = new ShaderResourceView(device, _texture);
            _textureVersion = atlas.Version;
            _textureSize = new Vector3I(atlas.X, atlas.Y, atlas.Z);
            Diag.Mark("render: sealed-room texture created, " + atlas.X + "x" + atlas.Y + "x" + atlas.Z);
        }

        private static void PassBeginPostfix(object __instance)
        {
            if (_stopped || _constants == null)
                return;

            try
            {
                Bind(_contextFromPass(__instance));
            }
            catch (Exception ex)
            {
                LogError("pass bind", ex);
            }
        }

        private static void Stage2BeginPostfix(object RC)
        {
            if (_stopped || _constants == null)
                return;

            try
            {
                Bind(_contextFromRc(RC));
            }
            catch (Exception ex)
            {
                LogError("G-buffer bind", ex);
            }
        }

        private static void Bind(DeviceContext context)
        {
            if (context == null)
                return;

            Buffer constants = _constants;
            if (constants == null)
                return;

            context.PixelShader.SetConstantBuffer(ConstantSlot, constants);
            context.PixelShader.SetShaderResource(TextureSlot, _view);
        }

        /// <summary>Call after the patches are removed.</summary>
        public static void Dispose()
        {
            _stopped = true;
            Ready = false;

            ShaderResourceView view = _view;
            Texture3D texture = _texture;
            Buffer constants = _constants;
            _view = null;
            _texture = null;
            _constants = null;
            _textureVersion = -1;

            // Direct3D keeps its own reference to anything still bound, so letting go here is safe.
            try { view?.Dispose(); } catch { }
            try { texture?.Dispose(); } catch { }
            try { constants?.Dispose(); } catch { }
        }

        private static void LogError(string where, Exception ex)
        {
            // These run every frame on render threads: say it a few times, then go quiet and stop.
            int count = System.Threading.Interlocked.Increment(ref _errors);
            if (count <= 3)
                Plugin.Log("Shader feed error in " + where + ": " + ex);
            if (count == 3)
            {
                _stopped = true;
                Plugin.Log("Shader feed stopped after repeated errors.");
            }
        }
    }
}
