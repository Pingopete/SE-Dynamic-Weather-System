using System;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class SnowBed
    {
        /// <summary>
        /// Lone cells put right, after each drawing into a square (PSMend in Snow3dGround.hlsl): between two of the game's triangles there is now and then a crack one cell falls into, and it would be a pinhole in
        /// the snow and a fault in all that asks for the ground round about. What was drawn is copied, looked at, and only the lone cells are written over.
        /// </summary>
        internal sealed class Mender : IDisposable
        {
            private Texture2D _high, _mark;
            private ShaderResourceView _highFrom, _markFrom;
            private VertexShader _all;
            private PixelShader _mend;
            private DepthStencilState _any;

            internal Mender(Device device, byte[] vsAll, byte[] psMend)
            {
                Texture2D Picture(Format format, string name) => GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = Side, Height = Side, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                }), name);
                _high = Picture(Format.R32_Float, "SnowBed.heights as drawn");
                _mark = Picture(Format.R8G8_UNorm, "SnowBed.marks as drawn");
                _highFrom = new ShaderResourceView(device, _high);
                _markFrom = new ShaderResourceView(device, _mark);
                _all = new VertexShader(device, vsAll);
                _mend = new PixelShader(device, psMend);
                _any = new DepthStencilState(device, new DepthStencilStateDescription { IsDepthEnabled = false, DepthComparison = Comparison.Always });
            }

            /// <summary>Into the targets that are set (square `level` of both papers), as far as the scissors let it; `numbers` as for the pieces.</summary>
            internal void Run(DeviceContext c, Texture2D highs, Texture2D marks, int level, SharpDX.Direct3D11.Buffer numbers)
            {
                c.CopySubresourceRegion(highs, level, null, _high, 0);
                c.CopySubresourceRegion(marks, level, null, _mark, 0);
                c.InputAssembler.InputLayout = null;
                c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                c.OutputMerger.SetDepthStencilState(_any);
                c.VertexShader.Set(_all);
                c.PixelShader.SetConstantBuffer(1, numbers);
                c.PixelShader.SetShaderResource(9, _highFrom);
                c.PixelShader.SetShaderResource(10, _markFrom);
                c.PixelShader.Set(_mend);
                c.Draw(3, 0);
                c.PixelShader.SetShaderResource(9, null);
                c.PixelShader.SetShaderResource(10, null);
            }

            public void Dispose()
            {
                foreach (IDisposable one in new IDisposable[] { _highFrom, _markFrom, _high, _mark, _all, _mend, _any })
                    one?.Dispose();
            }
        }

        private static Mender _mender;
    }
}
