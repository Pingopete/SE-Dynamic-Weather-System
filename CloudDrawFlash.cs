using System;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        // Lightning on the cloud of the new drawing (Shaders/CloudDrawFlash.hlsl says how and why). Only frames with a flash in them have any of it: they are laid over the world by a shader of their own,
        // PSDraw with what stands between #ifdef NEAR_STRUCK and #endif. All other shaders get the text without a letter of that, so they, and every frame without a flash, are what they were.

        private static string _struckText, _flashText, _flashShapeText;
        private static string WithoutStruck(string text)
        {
            string left = WithoutNear(text, "NEAR_STRUCK");
            return left.Substring(0, left.Length - 1);      // (WithoutNear puts an end of line behind the last line too: without it the text is to the letter what it was before there was any of this)
        }

        private static string StruckText => _struckText ?? (_struckText = "#define NEAR_RAYS 1\n#define NEAR_STRUCK 1\n" + WholeText);
        private static string FlashText => _flashText ?? (_flashText = NewText + "\n" + ShaderText.Get("CloudDrawFlashFill.hlsl"));

        private static string FlashShapeText => _flashShapeText ?? (_flashShapeText = ShaderText.Get("CloudDrawFlashShape.hlsl"));

        // How much cloud lies between a flash and the places round it: 48 x 48 x 32 places for each of the two flashes (FlashBoxMany, CloudDrawFlashBox.hlsl), 0.3 MB, filled anew in each frame with a flash.
        // And the cloud's own light, evenly over a part of the picture: 32 x 18 x 16 places (FlashMeanMany, CloudDrawFlashMean.hlsl), 0.04 MB.
        private sealed class FlashBox : IDisposable
        {
            public const int Slot = 106;
            private const int Wide = 48, Tall = 32, Across = 32, Down = 18, Deep = 16;
            private readonly ComputeShader _fill, _shape;
            private readonly Texture3D _places, _mean;
            private readonly UnorderedAccessView _to, _meanTo;
            private readonly ShaderResourceView _see, _meanSee;

            public FlashBox(Device device)
            {
                using (ShaderBin.Built built = ShaderBin.Compile(FlashText, "CSFlash", "cs_5_0"))
                    _fill = new ComputeShader(device, built.Bytecode);
                _places = GpuMemory.Made(new Texture3D(device, new Texture3DDescription { Width = Wide, Height = Wide, Depth = 2 * Tall, MipLevels = 1, Format = Format.R16_Float, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess }), "CloudDrawFlash.places");
                _to = new UnorderedAccessView(device, _places);
                _see = new ShaderResourceView(device, _places);
                using (ShaderBin.Built built = ShaderBin.Compile(FlashShapeText, "CSFlashShape", "cs_5_0"))
                    _shape = new ComputeShader(device, built.Bytecode);
                _mean = GpuMemory.Made(new Texture3D(device, new Texture3DDescription { Width = Across, Height = Down, Depth = Deep, MipLevels = 1, Format = Format.R16G16_Float, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess }), "CloudDrawFlash.mean");
                _meanTo = new UnorderedAccessView(device, _mean);
                _meanSee = new ShaderResourceView(device, _mean);
            }

            /// <summary>Worked out for the flashes in the sky's constants. What the walk of the cloud reads must be lent to the compute stage already.</summary>
            public void Fill(DeviceContext c)
            {
                c.ComputeShader.SetUnorderedAccessView(0, _to);
                c.ComputeShader.Set(_fill);
                c.Dispatch(Wide / 4, Wide / 4, 2 * Tall / 4);
                c.ComputeShader.SetUnorderedAccessView(0, null);
            }

            /// <summary>The cloud's own light round about, from the finished pictures: the near rays' two, and the map's two (null: there is no map).</summary>
            public void Shape(DeviceContext c, Buffer near, Buffer draw, ShaderResourceView a, ShaderResourceView b, ShaderResourceView farLight, ShaderResourceView farDistance)
            {
                c.ComputeShader.SetConstantBuffer(7, near);
                c.ComputeShader.SetConstantBuffer(DrawContract.ConstantsSlot, draw);
                c.ComputeShader.SetShaderResources(DrawContract.SlotFarLight, farLight, farDistance, a, b);
                c.ComputeShader.SetUnorderedAccessView(0, _meanTo);
                c.ComputeShader.Set(_shape);
                c.Dispatch(Across / 8, Down / 6, 1);
                c.ComputeShader.Set(null);
                c.ComputeShader.SetUnorderedAccessView(0, null);
                c.ComputeShader.SetShaderResources(DrawContract.SlotFarLight, null, null, null, null);
                c.ComputeShader.SetConstantBuffer(DrawContract.ConstantsSlot, null);
                c.ComputeShader.SetConstantBuffer(7, null);
            }

            public void Show(DeviceContext c, bool on)
            {
                c.PixelShader.SetShaderResource(Slot, on ? _see : null);
                c.PixelShader.SetShaderResource(Slot + 1, on ? _meanSee : null);
            }

            public void Dispose()
            {
                _meanSee?.Dispose();
                _meanTo?.Dispose();
                _mean?.Dispose();
                _shape?.Dispose();
                _see?.Dispose();
                _to?.Dispose();
                _places?.Dispose();
                _fill?.Dispose();
            }
        }
    }
}
