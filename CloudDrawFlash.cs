using System;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        // Lightning on the cloud of the new drawing (Shaders/CloudDrawFlash.hlsl says how and why). Only frames with a flash in them have any of it: they are laid over the world by a shader of their own,
        // PSDraw with what stands between #ifdef NEAR_STRUCK and #endif. All other shaders get the text without a letter of that, so they, and every frame without a flash, are what they were.

        private static string _struckText, _flashText;
        private static string WithoutStruck(string text)
        {
            string left = WithoutNear(text, "NEAR_STRUCK");
            return left.Substring(0, left.Length - 1);      // (WithoutNear puts an end of line behind the last line too: without it the text is to the letter what it was before there was any of this)
        }

        private static string StruckText => _struckText ?? (_struckText = "#define NEAR_RAYS 1\n#define NEAR_STRUCK 1\n" + WholeText);
        private static string FlashText => _flashText ?? (_flashText = NewText + "\n" + ShaderText.Get("CloudDrawFlashFill.hlsl"));

        // How much cloud lies between a flash and the places round it: 48 x 48 x 32 places for each of the two flashes (FlashBoxMany, CloudDrawFlashBox.hlsl), 0.3 MB, filled anew in each frame with a flash.
        private sealed class FlashBox : IDisposable
        {
            public const int Slot = 106;
            private const int Wide = 48, Tall = 32;
            private readonly ComputeShader _fill;
            private readonly Texture3D _places;
            private readonly UnorderedAccessView _to;
            public readonly ShaderResourceView See;

            public FlashBox(Device device)
            {
                using (ShaderBin.Built built = ShaderBin.Compile(FlashText, "CSFlash", "cs_5_0"))
                    _fill = new ComputeShader(device, built.Bytecode);
                _places = GpuMemory.Made(new Texture3D(device, new Texture3DDescription { Width = Wide, Height = Wide, Depth = 2 * Tall, MipLevels = 1, Format = Format.R16_Float, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess }), "CloudDrawFlash.places");
                _to = new UnorderedAccessView(device, _places);
                See = new ShaderResourceView(device, _places);
            }

            /// <summary>Worked out for the flashes in the sky's constants. What the walk of the cloud reads must be lent to the compute stage already.</summary>
            public void Fill(DeviceContext c)
            {
                c.ComputeShader.SetUnorderedAccessView(0, _to);
                c.ComputeShader.Set(_fill);
                c.Dispatch(Wide / 4, Wide / 4, 2 * Tall / 4);
                c.ComputeShader.SetUnorderedAccessView(0, null);
            }

            public void Dispose()
            {
                See?.Dispose();
                _to?.Dispose();
                _places?.Dispose();
                _fill?.Dispose();
            }
        }
    }
}
