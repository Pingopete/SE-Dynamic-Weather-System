using System;
using System.Collections.Generic;
using System.IO;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // For trying shaders away from the plugin: everything the lighting shader has bound at this moment, written to a folder (light-check -What few with WS_LIGHT_DUMP).
    internal static partial class LightCheck
    {
        private static void Dump(Device device, string folder)
        {
            Directory.CreateDirectory(folder);
            DeviceContext c = device.ImmediateContext;
            var said = new List<string>();
            void Rows(SharpDX.DataBox box, int row, int rows, int slices, Stream to)
            {
                var line = new byte[row];
                for (int z = 0; z < slices; z++)
                    for (int y = 0; y < rows; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + z * box.SlicePitch + y * box.RowPitch, line, 0, row);
                        to.Write(line, 0, row);
                    }
            }

            ShaderResourceView[] views = c.PixelShader.GetShaderResources(0, 128);
            for (int slot = 0; slot < views.Length; slot++)
            {
                ShaderResourceView view = views[slot];
                if (view == null)
                    continue;
                using (view)
                using (SharpDX.Direct3D11.Resource of = view.Resource)
                using (FileStream to = File.Create(Path.Combine(folder, "t" + slot)))
                {
                    if (of.Dimension == ResourceDimension.Texture2D)
                        using (var t = of.QueryInterface<Texture2D>())
                        {
                            Texture2DDescription d = t.Description;
                            int each = (int)(FormatHelper.SizeOfInBytes(d.Format));
                            said.Add("2d " + slot + " " + (int)view.Description.Format + " " + d.Width + " " + d.Height + " 1 " + each);
                            Texture2DDescription s = d;
                            s.MipLevels = 1;
                            s.ArraySize = 1;
                            s.BindFlags = BindFlags.None;
                            s.Usage = ResourceUsage.Staging;
                            s.CpuAccessFlags = CpuAccessFlags.Read;
                            s.OptionFlags = ResourceOptionFlags.None;
                            using (var back = new Texture2D(device, s))
                            {
                                c.CopySubresourceRegion(t, 0, null, back, 0);
                                Rows(c.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None), d.Width * each, d.Height, 1, to);
                                c.UnmapSubresource(back, 0);
                            }
                        }
                    else if (of.Dimension == ResourceDimension.Texture3D)
                        using (var t = of.QueryInterface<Texture3D>())
                        {
                            Texture3DDescription d = t.Description;
                            int each = (int)(FormatHelper.SizeOfInBytes(d.Format));
                            said.Add("3d " + slot + " " + (int)view.Description.Format + " " + d.Width + " " + d.Height + " " + d.Depth + " " + each);
                            Texture3DDescription s = d;
                            s.MipLevels = 1;
                            s.BindFlags = BindFlags.None;
                            s.Usage = ResourceUsage.Staging;
                            s.CpuAccessFlags = CpuAccessFlags.Read;
                            s.OptionFlags = ResourceOptionFlags.None;
                            using (var back = new Texture3D(device, s))
                            {
                                c.CopySubresourceRegion(t, 0, null, back, 0);
                                Rows(c.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None), d.Width * each, d.Height, d.Depth, to);
                                c.UnmapSubresource(back, 0);
                            }
                        }
                    else
                        using (var t = of.QueryInterface<Buffer>())
                        {
                            said.Add("sb " + slot + " 0 " + t.Description.SizeInBytes + " 1 1 " + t.Description.StructureByteStride);
                            Whole(device, t, to);
                        }
                }
            }

            Buffer[] numbers = c.PixelShader.GetConstantBuffers(0, 14);
            for (int slot = 0; slot < numbers.Length; slot++)
            {
                if (numbers[slot] == null)
                    continue;
                using (numbers[slot])
                using (FileStream to = File.Create(Path.Combine(folder, "b" + slot)))
                {
                    said.Add("cb " + slot + " 0 " + numbers[slot].Description.SizeInBytes + " 1 1 0");
                    Whole(device, numbers[slot], to);
                }
            }

            File.WriteAllLines(Path.Combine(folder, "list.txt"), said);
        }

        private static void Whole(Device device, Buffer of, Stream to)
        {
            using (var back = new Buffer(device, new BufferDescription(of.Description.SizeInBytes, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            {
                device.ImmediateContext.CopyResource(of, back);
                var bytes = new byte[of.Description.SizeInBytes];
                SharpDX.DataBox box = device.ImmediateContext.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                System.Runtime.InteropServices.Marshal.Copy(box.DataPointer, bytes, 0, bytes.Length);
                device.ImmediateContext.UnmapSubresource(back, 0);
                to.Write(bytes, 0, bytes.Length);
            }
        }
    }
}
