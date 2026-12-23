using System.Threading;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// Where the finished picture that wet floors mirror was seen from (Sky.cs copies it at the end of a frame's drawing; the game's lighting looks up in it on the next one or two:
    /// SurfaceSky.hlsli, WS_ShownAt). The head goes on turning between the two, so the picture has to be asked by the camera it was drawn by, not by the camera of the frame that
    /// asks. The copy and its camera are set down together, and so belong together however old the copy is.
    /// </summary>
    internal static class Mirror
    {
        private sealed class Camera
        {
            public Vector4 X, Y, W;
        }

        private struct Constants
        {
            public Vector4 X, Y, W, Small;
        }

        private static Camera _from;
        private static Buffer _constants;
        private static Device _device;

        /// <summary>For the check: asked as it was before, by the camera of the frame that asks.</summary>
        internal static bool TestAsBefore;

        /// <summary>The picture has just been copied: this is the camera it was drawn by.</summary>
        internal static void Took(in Matrix view, in Matrix projection)
        {
            // (Directions only, for which the camera's place counts for nothing: all of it is as if far off.)
            Matrix all = view * projection;
            Volatile.Write(ref _from, new Camera
            {
                X = new Vector4(all.M11, all.M21, all.M31, 1f),
                Y = new Vector4(all.M12, all.M22, all.M32, 0f),
                W = new Vector4(all.M14, all.M24, all.M34, projection.M22),
            });
        }

        /// <summary>Before the game's lighting, on whatever thread it is set down. `shown`: the picture; `high`: how many pixels it has from top to bottom.</summary>
        internal static void Bind(Device device, DeviceContext context, ShaderResourceView shown, int high = 0)
        {
            high = high > 0 ? high : Sky.ShownTall;
            bool small = RingMirror.Bind(context.PixelShader, shown, high, out Vector4 layout);
            Camera from = Volatile.Read(ref _from);
            context.PixelShader.SetConstantBuffer(ShaderOverride.ShownFromSlot, null);
            if (from == null || device == null)
                return;
            if (_constants == null || !ReferenceEquals(_device, device))
            {
                _constants?.Dispose();
                _device = device;
                _constants = GpuMemory.Made(new Buffer(device, new BufferDescription(64, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "Mirror.constants");
            }

            var data = new Constants { X = from.X, Y = from.Y, W = from.W };
            data.X.W = TestAsBefore ? 0f : 1f;
            data.Y.W = Ripples.Broken;
            data.W.W = high > 0 && from.W.W > 0f ? 2f / (from.W.W * high) : 0f;
            data.Small = new Vector4(small ? -layout.X : layout.X, layout.Y, layout.Z, layout.W);
            context.UpdateSubresource(ref data, _constants);
            context.PixelShader.SetConstantBuffer(ShaderOverride.ShownFromSlot, _constants);
        }

        internal static void Release()
        {
            _constants?.Dispose();
            _constants = null;
            _device = null;
            Volatile.Write(ref _from, null);
        }
    }
}
