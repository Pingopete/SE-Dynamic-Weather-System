using System;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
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
            return WithoutPart(text, "NEAR_STRUCK");
        }

        private static string WithoutPart(string text, string part)
        {
            string left = WithoutNear(text, part);
            return left.Substring(0, left.Length - 1);      // (WithoutNear puts an end of line behind the last line too: without it the text is to the letter what it was before there was any of this)
        }

        // For the shadows of a bolt (BoltShadow.cs): the box of cloud as it was filled last, and the two flashes it was filled for.
        private static ShaderResourceView _boxView;
        private static Vector3D _boxOf0, _boxOf1;

        /// <summary>The box, if it was filled for the flash that is there in the world; and which of its two halves is that one's.</summary>
        internal static ShaderResourceView FlashBoxFor(Vector3D at, out int which)
        {
            which = Vector3D.DistanceSquared(at, _boxOf0) < 25.0 ? 0 : 1;
            return Vector3D.DistanceSquared(at, which == 0 ? _boxOf0 : _boxOf1) < 25.0 ? _boxView : null;
        }

        private static string StruckText => _struckText ?? (_struckText = "#define NEAR_RAYS 1\n#define NEAR_STRUCK 1\n" + WholeText);
        private static string FlashText => _flashText ?? (_flashText = NewText + "\n" + ShaderText.Get("CloudDrawFlashFill.hlsl"));

        private static string FlashShapeText => _flashShapeText ?? (_flashShapeText = ShaderText.Get("CloudDrawFlashShape.hlsl"));

        // How much cloud lies between a flash and the places round it: 48 x 48 x 32 places for each of the two flashes (FlashBoxMany, CloudDrawFlashBox.hlsl), 0.3 MB, filled anew in each frame with a flash.
        // And the cloud's own light, evenly over a part of the picture: 32 x 18 x 16 places (FlashMeanMany, CloudDrawFlashMean.hlsl), 0.04 MB.
        // And the light of the flash on the cloud: 480 x 270 places of the picture (FlashLitMany, CloudDrawFlash.hlsl) at three distances, and the air's glow before each, and how far off the cloud is, 5.2 MB.
        private sealed class FlashBox : IDisposable
        {
            public const int Slot = 106;
            private const int Wide = 48, Tall = 32, Across = 32, Down = 18, Deep = 16, LitWide = 480, LitTall = 270;
            private readonly ComputeShader _fill, _shape, _find, _light, _alike;
            private readonly Texture2D[] _lit = new Texture2D[5];
            private readonly UnorderedAccessView[] _litTo = new UnorderedAccessView[5];
            private readonly ShaderResourceView[] _litSee = new ShaderResourceView[5];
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
                using (ShaderBin.Built built = ShaderBin.Compile(StruckText, "CSStruck", "cs_5_0"))
                    _light = new ComputeShader(device, built.Bytecode);
                using (ShaderBin.Built built = ShaderBin.Compile(StruckText, "CSStruckFind", "cs_5_0"))
                    _find = new ComputeShader(device, built.Bytecode);
                using (ShaderBin.Built built = ShaderBin.Compile(StruckText, "CSStruckAlike", "cs_5_0"))
                    _alike = new ComputeShader(device, built.Bytecode);
                for (int n = 0; n < _lit.Length; n++)
                {
                    _lit[n] = GpuMemory.Made(new Texture2D(device, new Texture2DDescription { Width = LitWide, Height = LitTall, MipLevels = 1, ArraySize = 1, Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess }), "CloudDrawFlash.lit");
                    _litTo[n] = new UnorderedAccessView(device, _lit[n]);
                    _litSee[n] = new ShaderResourceView(device, _lit[n]);
                }
            }

            /// <summary>Worked out for the flashes in the sky's constants. What the walk of the cloud reads must be lent to the compute stage already.</summary>
            public void Fill(DeviceContext c, in Constants data)
            {
                Vector3D camera = ShelterFeed.CameraNow;
                _boxOf0 = data.FlashAt0.W > 0f ? camera + new Vector3D(data.FlashAt0.X, data.FlashAt0.Y, data.FlashAt0.Z) : new Vector3D(double.MaxValue);
                _boxOf1 = data.FlashAt1.W > 0f ? camera + new Vector3D(data.FlashAt1.X, data.FlashAt1.Y, data.FlashAt1.Z) : new Vector3D(double.MaxValue);
                _boxView = _see;
                c.ComputeShader.SetUnorderedAccessView(0, _to);
                c.ComputeShader.Set(_fill);
                c.Dispatch(Wide / 4, Wide / 4, 2 * Tall / 4);
                c.ComputeShader.SetUnorderedAccessView(0, null);
            }

            /// <summary>
            /// From the finished pictures, the near rays' three and the map's two (null: there is no map): the cloud's own light round about, and the light of the flash on the cloud. What the sky's drawing
            /// always reads must be lent to the compute stage already.
            /// </summary>
            public void Light(DeviceContext c, Buffer near, Buffer draw, ShaderResourceView a, ShaderResourceView b, ShaderResourceView first, ShaderResourceView farLight, ShaderResourceView farDistance)
            {
                c.ComputeShader.SetConstantBuffer(7, near);
                c.ComputeShader.SetConstantBuffer(DrawContract.ConstantsSlot, draw);
                c.ComputeShader.SetShaderResources(DrawContract.SlotFarLight, farLight, farDistance, a, b, first);
                c.ComputeShader.SetShaderResource(Slot, _see);
                c.ComputeShader.SetUnorderedAccessView(0, _meanTo);
                c.ComputeShader.Set(_shape);
                c.Dispatch(Across / 8, Down / 6, 1);
                c.ComputeShader.SetUnorderedAccessView(0, _litTo[4]);
                c.ComputeShader.Set(_find);
                c.Dispatch((LitWide + 7) / 8, (LitTall + 7) / 8, 1);
                c.ComputeShader.SetUnorderedAccessViews(0, _litTo[0], _litTo[1], _litTo[2], _litTo[3]);
                c.ComputeShader.SetShaderResource(Slot + 6, _litSee[4]);
                c.ComputeShader.Set(_light);
                c.Dispatch((LitWide + 7) / 8, (LitTall + 7) / 8, 1);
                // (And the fifth picture, done with, tells the pixels where the places have not the same clouds.)
                c.ComputeShader.SetShaderResource(Slot + 6, null);
                c.ComputeShader.SetUnorderedAccessViews(0, _litTo[4], null, null, null);
                c.ComputeShader.SetShaderResources(Slot + 2, _litSee[0], _litSee[1], _litSee[2]);
                c.ComputeShader.Set(_alike);
                c.Dispatch((LitWide + 7) / 8, (LitTall + 7) / 8, 1);
                c.ComputeShader.SetShaderResources(Slot + 2, null, null, null);
                c.ComputeShader.Set(null);
                c.ComputeShader.SetUnorderedAccessViews(0, null, null, null, null);
                c.ComputeShader.SetShaderResource(Slot, null);
                c.ComputeShader.SetShaderResource(Slot + 6, null);
                c.ComputeShader.SetShaderResources(DrawContract.SlotFarLight, null, null, null, null, null);
                c.ComputeShader.SetConstantBuffer(DrawContract.ConstantsSlot, null);
                c.ComputeShader.SetConstantBuffer(7, null);
            }

            /// <summary>
            /// The mean light of the cloud round about alone, for a frame that has only distant flashes (CloudDrawFar.cs), lent to the pixel stage. `far`, `farDistance`: the map's two (null: there is no map).
            /// </summary>
            public void Mean(DeviceContext c, Buffer near, Buffer draw, ShaderResourceView a, ShaderResourceView b, ShaderResourceView far, ShaderResourceView farDistance)
            {
                c.ComputeShader.SetConstantBuffer(7, near);
                c.ComputeShader.SetConstantBuffer(DrawContract.ConstantsSlot, draw);
                c.ComputeShader.SetShaderResources(DrawContract.SlotFarLight, far, farDistance, a, b);
                c.ComputeShader.SetUnorderedAccessView(0, _meanTo);
                c.ComputeShader.Set(_shape);
                c.Dispatch(Across / 8, Down / 6, 1);
                c.ComputeShader.Set(null);
                c.ComputeShader.SetUnorderedAccessView(0, null);
                c.ComputeShader.SetShaderResources(DrawContract.SlotFarLight, null, null, null, null);
                c.ComputeShader.SetConstantBuffer(DrawContract.ConstantsSlot, null);
                c.ComputeShader.SetConstantBuffer(7, null);
                c.PixelShader.SetShaderResource(Slot + 1, _meanSee);
            }

            public void Show(DeviceContext c, bool on)
            {
                c.PixelShader.SetShaderResource(Slot + 1, on ? _meanSee : null);
                for (int n = 0; n < 5; n++)
                    c.PixelShader.SetShaderResource(Slot + 2 + n, on ? _litSee[n] : null);
            }

            public void Dispose()
            {
                for (int n = 0; n < _lit.Length; n++)
                {
                    _litSee[n]?.Dispose();
                    _litTo[n]?.Dispose();
                    _lit[n]?.Dispose();
                }

                _light?.Dispose();
                _find?.Dispose();
                _alike?.Dispose();
                _meanSee?.Dispose();
                _meanTo?.Dispose();
                _mean?.Dispose();
                _shape?.Dispose();
                if (ReferenceEquals(_boxView, _see))
                    _boxView = null;
                _see?.Dispose();
                _to?.Dispose();
                _places?.Dispose();
                _fill?.Dispose();
            }
        }
    }
}
