using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using SharpDX.Direct3D11;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // For the checks alone (Sky.TestHash): are the pictures of two builds the same to the last bit, and if not, which of the textures they are made from is the first to differ?
    internal static unsafe partial class Sky
    {
        //   TestHash      1: a line for every measured picture with a number made of every bit of its light, as it is before it is brought down to 255 steps (with TestGain or TestScreen: as four floats a
        //                 pixel). Two builds that say the same numbers have drawn the same pictures to the last bit. 2: and the same for every texture the sky keeps, by name.
        public static float TestHash = 0f;

        private static ulong Hashed(byte* from, long pitch, int bytes, int rows)
        {
            ulong sum = 14695981039346656037UL;
            for (int y = 0; y < rows; y++)
            {
                byte* row = from + y * pitch;
                int whole = bytes / 8;
                for (int n = 0; n < whole; n++)
                {
                    sum = (sum ^ ((ulong*)row)[n]) * 1099511628211UL;
                    sum ^= sum >> 29;
                }

                for (int n = whole * 8; n < bytes; n++)
                    sum = (sum ^ row[n]) * 1099511628211UL;
            }

            return sum;
        }

        // Every texture that hangs on the sky's classes, by the way to it.
        private static void HashAll(Device device, int shot, StringBuilder into)
        {
            var found = new SortedDictionary<string, Texture2D>(StringComparer.Ordinal);
            var solid = new SortedDictionary<string, Texture3D>(StringComparer.Ordinal);
            var seen = new HashSet<object>();
            foreach (Type type in new[] { typeof(Sky), typeof(CloudDraw), typeof(CloudMaps), typeof(ConditionsCard) })
                foreach (FieldInfo field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    HashFind(type.Name + "." + field.Name, field.GetValue(null), found, solid, seen, 0);
            // (And the lists of the clouds, as the processor made them.)
            object sent = typeof(CloudMaps).GetField("_shown", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
            if (sent?.GetType().GetField("Of")?.GetValue(sent) is CloudInterval clouds)
            {
                fixed (Dome* p = clouds.Domes) HashList(into, shot, "Domes", (byte*)p, clouds.DomeCount, sizeof(Dome));
                fixed (Swell* p = clouds.Swells) HashList(into, shot, "Swells", (byte*)p, clouds.SwellCount, sizeof(Swell));
                fixed (Swell* p = clouds.Anvils) HashList(into, shot, "Anvils", (byte*)p, clouds.AnvilCount, sizeof(Swell));
            }

            foreach (var one in found)
            {
                Texture2DDescription d = one.Value.Description;
                int mips = d.MipLevels;
                d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read; d.OptionFlags = ResourceOptionFlags.None;
                using (var copy = new Texture2D(device, d))
                {
                    device.ImmediateContext.CopyResource(one.Value, copy);
                    ulong sum = 0;
                    for (int part = 0; part < d.ArraySize * mips; part++)
                    {
                        int mip = part % mips, wide = Math.Max(d.Width >> mip, 1), tall = Math.Max(d.Height >> mip, 1);
                        SharpDX.DataBox box = device.ImmediateContext.MapSubresource(copy, part, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        sum = sum * 31UL + Hashed((byte*)box.DataPointer, box.RowPitch, wide * SharpDX.DXGI.FormatHelper.SizeOfInBits(d.Format) / 8, tall);
                        device.ImmediateContext.UnmapSubresource(copy, part);
                    }

                    into.AppendFormat(CultureInfo.InvariantCulture, "\n  texture {0} {1} {2:x16}", shot, one.Key, sum);
                }
            }

            foreach (var one in solid)
            {
                Texture3DDescription d = one.Value.Description;
                d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read; d.OptionFlags = ResourceOptionFlags.None;
                if (d.MipLevels != 1)
                    continue;
                using (var copy = new Texture3D(device, d))
                {
                    device.ImmediateContext.CopyResource(one.Value, copy);
                    SharpDX.DataBox box = device.ImmediateContext.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    ulong sum = 0;
                    for (int z = 0; z < d.Depth; z++)
                        sum = sum * 31UL + Hashed((byte*)box.DataPointer + (long)z * box.SlicePitch, box.RowPitch, d.Width * SharpDX.DXGI.FormatHelper.SizeOfInBits(d.Format) / 8, d.Height);
                    device.ImmediateContext.UnmapSubresource(copy, 0);
                    into.AppendFormat(CultureInfo.InvariantCulture, "\n  texture {0} {1} {2:x16}", shot, one.Key, sum);
                }
            }
        }

        private static void HashList(StringBuilder into, int shot, string name, byte* from, int count, int size)
        {
            into.AppendFormat(CultureInfo.InvariantCulture, "\n  texture {0} list.{1}({2}) {3:x16}", shot, name, count, count > 0 ? Hashed(from, 0, count * size, 1) : 0UL);
        }

        private static void HashFind(string name, object at, IDictionary<string, Texture2D> found, IDictionary<string, Texture3D> solid, HashSet<object> seen, int deep)
        {
            if (at == null || deep > 5 || at is string || at.GetType().IsPrimitive || at is Delegate)
                return;
            if (at is Texture2D flat) { if (!flat.IsDisposed && seen.Add(at) && flat.Description.Usage == ResourceUsage.Default) found[name] = flat; return; }
            if (at is Texture3D block) { if (!block.IsDisposed && seen.Add(at) && block.Description.Usage == ResourceUsage.Default) solid[name] = block; return; }
            if (at is SharpDX.CppObject)
                return;
            if (at is Array many)
            {
                if (!many.GetType().GetElementType().IsPrimitive && many.Rank == 1 && many.Length <= 64)
                    for (int n = 0; n < many.Length; n++)
                        HashFind(name + "[" + n + "]", many.GetValue(n), found, solid, seen, deep + 1);
                return;
            }

            Type type = at.GetType();
            if (!type.IsClass || type.Namespace != typeof(Sky).Namespace || !seen.Add(at))
                return;
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                HashFind(name + "." + field.Name, field.GetValue(at), found, solid, seen, deep + 1);
        }
    }
}
