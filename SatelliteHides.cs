using System;
using System.IO;
using SharpDX.DXGI;
using SharpDX.Direct3D11;
using SharpDX.Mathematics.Interop;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Test code: how much of the world the drawing hides, pixel by pixel, in numbers (tools\satellite.ps1 -Real ... -Hides). The game never asks for it.
    internal static unsafe partial class Sky
    {
        /// <summary>1: beside a picture goes its .hides file: whole numbers wide and tall, then for each pixel seven floats: what is left of the world's light past everything, past rain and air, past air alone; the light laid over
        /// the world by everything, by air alone; the light of the world itself; 1 where something solid stands.</summary>
        public static float TestHides = 0f;

        /// <summary>A part of the weather left out before it is drawn, for telling the parts apart: 1 the high sheet, 2 closed low cloud (over 0.9 of the sky), 4 all low cloud, 8 anvils, 16 low cloud that is not closed. Added up.</summary>
        public static float TestLess = 0f;

        internal static bool Less(int part) => ((int)TestLess & part) != 0;

        internal static void LessOf(Condition[] cells)
        {
            if (TestLess < 0.5f)
                return;
            for (int n = 0; n < cells.Length; n++)
            {
                if (Less(1)) cells[n].High = 0f;
                if (Less(4) || (cells[n].Low > 0.9f ? Less(2) : Less(16))) cells[n].Low = cells[n].Steady = cells[n].Drizzle = 0f;
            }
        }

        private static void HidesRead(Device device, DeviceContext context, string path, int wide, int tall, float[] solid, float[] world, RenderTargetView after)
        {
            Target(device, wide, tall, Format.R32G32B32A32_Float, out Texture2D texture, out RenderTargetView target, out ShaderResourceView view);
            Texture2DDescription how = texture.Description;
            how.Usage = ResourceUsage.Staging;
            how.BindFlags = BindFlags.None;
            how.CpuAccessFlags = CpuAccessFlags.Read;
            var staged = new Texture2D(device, how);
            float[] Drawn(float over)
            {
                context.OutputMerger.SetRenderTargets(target);
                context.ClearRenderTargetView(target, new RawColor4(over, over, over, 1f));
                context.Draw(3, 0);
                context.CopyResource(texture, staged);
                var light = new float[wide * tall];
                SharpDX.DataBox box = context.MapSubresource(staged, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < tall; y++)
                {
                    float* row = (float*)((byte*)box.DataPointer + y * box.RowPitch);
                    for (int x = 0; x < wide; x++)
                        light[x + y * wide] = 0.3f * row[x * 4] + 0.5f * row[x * 4 + 1] + 0.2f * row[x * 4 + 2];
                }

                context.UnmapSubresource(staged, 0);
                return light;
            }

            float[] whole = Drawn(0f), wholeOver = Drawn(1f);
            for (int n = 0; n < 5; n++) context.PixelShader.SetShaderResource(70 + n, null);
            context.PixelShader.SetShaderResource(DrawContract.SlotFarLight, null);
            context.PixelShader.SetShaderResource(DrawContract.SlotFarDistance, null);
            float[] wet = Drawn(0f), wetOver = Drawn(1f);
            for (int n = 0; n < 3; n++) context.PixelShader.SetShaderResource(80 + n, null);
            float[] air = Drawn(0f), airOver = Drawn(1f);
            context.OutputMerger.SetRenderTargets(after);
            view.Dispose();
            target.Dispose();
            texture.Dispose();
            staged.Dispose();
            using (var file = new BinaryWriter(File.Create(Path.ChangeExtension(path, ".hides"))))
            {
                file.Write(wide);
                file.Write(tall);
                for (int n = 0; n < wide * tall; n++)
                {
                    file.Write(wholeOver[n] - whole[n]);
                    file.Write(wetOver[n] - wet[n]);
                    file.Write(airOver[n] - air[n]);
                    file.Write(whole[n]);
                    file.Write(air[n]);
                    file.Write(world == null ? 0f : 0.3f * world[n * 4] + 0.5f * world[n * 4 + 1] + 0.2f * world[n * 4 + 2]);
                    file.Write(solid != null && solid[n] > 0f ? 1f : 0f);
                }
            }
        }
    }
}
