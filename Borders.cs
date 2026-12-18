using System;
using System.Collections.Generic;
using SharpDX;
using SharpDX.Direct3D11;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        /// <summary>For the checks: the view of where one way of drawing ends and the next begins (Borders.cs), as the setting showBorders: 1 all, 2 to 7 one kind each.</summary>
        public static float TestBorders = 0f;

        /// <summary>What the menu's row Show where things end can be set to.</summary>
        internal static string[] BorderNames => Borders.Names;

        // Lays the view over the picture, if it is asked for. The sky's shaders, constants and samplers are set on `context` already, and `target` is what has just been drawn into.
        private static void BordersOver(Device device, DeviceContext context, RenderTargetView target, ShaderResourceView depth, Vector4 light)
        {
            int what = Math.Max(WeatherState.ShowBorders, (int)TestBorders);
            if (what <= 0)
            {
                Borders.Release();
                return;
            }

            if (Faults.Holds(Faults.Borders))
                return;
            try
            {
                Faults.Trip(Faults.Borders);
                Borders.Draw(device, context, target, depth, what, light);
            }
            catch (Exception ex)
            {
                string then = Faults.Stop(Faults.Borders, ex);
                Plugin.Log("The view of where things end stopped. " + then + " " + ex);
                Borders.Release();
            }
        }
    }

    /// <summary>
    /// A view for finding faults: the borders between the ways that cloud, its light, its shadow, rain and what lies on the ground are
    /// drawn near by and far off, each in its own colour over the finished picture (Shaders\Borders.hlsl). Most of what this plugin
    /// draws is worked out finely round the camera and more coarsely further out, so whatever is wrong in a square or a ring round the
    /// player is likely to lie along one of these lines. Costs nothing while it is off: nothing of it is held then.
    ///
    /// Render thread only. An error is the caller's to catch; Release lets go of everything.
    /// </summary>
    internal static unsafe class Borders
    {
        /// <summary>The choices, in the order of the numbers the shader goes by.</summary>
        public static readonly string[] Names = { "Off", "All of them", "Cloud maps: yellow", "Cells one by one: green", "Light volume: red", "Cloud shadow: blue", "Rain round you: violet", "Ground record: orange" };

        private static PixelShader _ps;
        private static Buffer _data;
        private static BlendState _over;
        private static Device _device;

        private static string Text => Sky.NewText + "\n" + ShaderText.Get("Borders.hlsl");

        /// <summary>The shader this draws with, for building ahead of time (Sky.Shaders).</summary>
        internal static void Shaders(List<string[]> into)
        {
            into.Add(new[] { Text, "PSBorders", "ps_5_0" });
        }

        /// <summary>`light`: what a white thing in the sun reads in the picture (the sky's SunGives), for the lines to be seen beside it.</summary>
        public static void Draw(Device device, DeviceContext context, RenderTargetView target, ShaderResourceView depth, int what, Vector4 light)
        {
            if (!CloudMaps.Ready)
                return;
            if (!ReferenceEquals(device, _device) || _ps == null)
                Make(device);

            // Where the camera is in the ground record's own cells, and how many finer squares it has round it.
            var near = new Vector4(0f, 0f, RainTops.Side * 0.5f, 0f);
            GroundRecord.Picture lies = GroundRecord.Take();
            if (lies != null)
            {
                near.X = (float)lies.CameraU;
                near.Y = (float)lies.CameraV;
                near.W = lies.Near;
                GroundRecord.Give(lies);
            }

            CloudMaps.CellsReach(out float small, out float medium);
            float radius;
            using (ConditionsView view = Conditions.Take())
                radius = view.LowGround;
            var data = stackalloc Vector4[3];
            data[0] = new Vector4(what, radius + CloudMaps.BaseHere, small, medium);
            data[1] = near;
            data[2] = new Vector4(Math.Max(0.9f * Math.Max(light.X, Math.Max(light.Y, light.Z)), 0.02f), 0f, 0f, 0f);
            context.UpdateSubresource(new DataBox((IntPtr)data), _data);

            CloudMaps.Bind(context.PixelShader);
            CloudShade.Bind(context.PixelShader);
            BlendState was = context.OutputMerger.BlendState;
            context.OutputMerger.SetRenderTargets(target);
            context.OutputMerger.SetBlendState(_over);
            context.PixelShader.Set(_ps);
            context.PixelShader.SetConstantBuffer(9, _data);
            context.PixelShader.SetShaderResource(1, depth);
            context.Draw(3, 0);
            context.PixelShader.SetConstantBuffer(9, null);
            context.OutputMerger.SetBlendState(was);
            was?.Dispose();
            CloudShade.Unbind(context.PixelShader);
        }

        private static void Make(Device device)
        {
            Release();
            _device = device;
            try
            {
                var wanted = new List<string[]>();
                Shaders(wanted);
                string failed = ShaderBin.CompileEach(wanted);
                if (failed != null)
                    throw new InvalidOperationException("the view of where things end: " + failed);
                using (ShaderBin.Built built = ShaderBin.Compile(Text, "PSBorders", "ps_5_0"))
                    _ps = new PixelShader(device, built.Bytecode);
                _data = GpuMemory.Made(new Buffer(device, 16 * 3, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "Borders.data");
                var blend = new BlendStateDescription();
                blend.RenderTarget[0] = new RenderTargetBlendDescription(true, BlendOption.One, BlendOption.InverseSourceAlpha, BlendOperation.Add, BlendOption.Zero, BlendOption.One, BlendOperation.Add, ColorWriteMaskFlags.All);
                _over = new BlendState(device, blend);
            }
            catch
            {
                Release();
                throw;
            }
        }

        public static void Release()
        {
            _ps?.Dispose();
            _data?.Dispose();
            _over?.Dispose();
            _ps = null;
            _data = null;
            _over = null;
            _device = null;
        }
    }
}
