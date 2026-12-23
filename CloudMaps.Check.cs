using System;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using SharpDX.Direct3D;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Offline only. tools/falls-check.ps1 -Parts pacing
    internal static unsafe partial class Sky
    {
        internal static string CheckPacing(Vector3 foot)
        {
            using (var device = new Device(Sky.TestHardware > 0.5f ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            using (var context = new DeviceContext(device))
            using (var round = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Wrap, TextureAddressMode.Clamp))
            using (var exact = Sampler(device, Filter.MinMagMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp))
            using (var tile = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Wrap, TextureAddressMode.Wrap))
            using (var smooth = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp))
            {
                int w = _wide, h = _tall, sw = _smallWide, sh = _smallTall;
                try
                {
                    _wide = 96; _tall = 64; _smallWide = 48; _smallTall = 32;
                    KeptPictures(device, NeedsHistory(false, false));
                    KeptPictures(device, NeedsHistory(true, true));
                    if (Kept[0] != null) throw new Exception("Unneeded history");
                    KeptPictures(device, NeedsHistory(true, false));
                    if (Kept[1] == null || _rainNow == null) throw new Exception("Missing fallback");
                    for (int i = 0; i < KeptIdleMost - 1; i++) KeptPictures(device, false);
                    if (Kept[0] == null) throw new Exception("Early eviction");
                    KeptPictures(device, false);
                    if (Kept[0] != null || _rainNow != null) throw new Exception("Late eviction");
                    return CloudMaps.CheckPacing(device, context, foot, new[] { round, exact, tile, smooth });
                }
                finally
                {
                    ReleaseKept();
                    _wide = w; _tall = h; _smallWide = sw; _smallTall = sh;
                    CloudMaps.Release();
                    ConditionsCard.Release();
                    CloudCells.Clear();
                }
            }
        }
    }

    internal static unsafe partial class CloudMaps
    {
        internal static string CheckPacing(Device device, DeviceContext context, Vector3 foot, SamplerState[] samplers)
        {
            Release();
            float low = Planets.Now.LowGround;
            double clock = Sky.TestSceneClock;
            Vector3 east = Conditions.East(foot);
            int pairs = PublishedPairs;
            var depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            using var noDepth = new DepthStencilState(device, depth);
            void Frame(int turn, float offset, double time, bool all)
            {
                _turn = (turn + 7) % 8;
                Conditions.HoldClock(clock + time, 1.0);
                context.OutputMerger.SetDepthStencilState(noDepth);
                context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                for (int i = 0; i < samplers.Length; ++i)
                    context.PixelShader.SetSampler(i, samplers[i]);
                Vector3 camera = Vector3.Normalize(foot + east * (offset / low));
                if (!Run(device, context, camera, low + 100, null, 1f, 0.02f, Sky.PuffBlock(), all))
                    throw new Exception("Maps not ready");
                if (context.TypeInfo == DeviceContextType.Deferred)
                    using (var commands = context.FinishCommandList(false))
                        device.ImmediateContext.ExecuteCommandList(commands, true);
            }

            var recording = context;
            // (Steps of 0.06 s of the weather: the innermost square keeps 0.175 s on its turn (CanReuseFine), so on turn 7 it is 0.06 s old and will be 0.12 s on turn 0
            // with turn 2 two frames after: due, and its first half is drawn ahead.)
            Frame(6, 0, 0.5, true);
            int domes = _shown.DomeCount;
            byte[] previous = ReadFine(device);
            Frame(7, 1, 0.56, false);
            if (!_pending) throw new Exception("No first half at " + domes + " domes, rate " + DrawnRate);
            CompareFine(previous, ReadFine(device), "incomplete map exposed");
            Frame(0, 2, 0.62, false);
            if (PublishedPairs != pairs + 1 || _pending || Squares[0].Drawn != clock + 0.56)
                throw new Exception("Moving pair failed to publish");
            byte[] split = ReadFine(device);
            // Rebuild from the same source, at the prepared square's own time.
            Frame(0, 1, 0.56, true);
            CompareFine(split, ReadFine(device), "full draw differs");
            if (Array.FindIndex(split, split.Length * 14 / 15, x => x != 0) < 0)
                throw new Exception("Empty metadata after deferred split");
            context = device.ImmediateContext;
            Frame(0, 1, 0.56, true);
            CompareFine(split, ReadFine(device), "immediate draw differs");
            context = recording;
            if (System.Linq.Enumerable.SequenceEqual(previous, split))
                throw new Exception("Inconclusive: test scene did not change");
            // A change of snapped center can occur even within a short step.
            using (ConditionsView view = Conditions.Take())
                if (SameGrid(_prepared, Vector3.Normalize(foot + east * (_half / (30f * low))), _half, view))
                    throw new Exception("Grid snap accepted");
            Frame(7, 2, 0.62, false);
            if (!_pending) throw new Exception("No first half before jump");
            Frame(0, 1000, 0.68, false);
            if (PublishedPairs != pairs + 1 || _pending || Squares[0].Drawn != clock + 0.68)
                throw new Exception("Jump failed to replace the partial map");
            Frame(6, 1000, 0.74, true);
            Frame(7, 1000, 0.80, false);
            if (_pending) throw new Exception("Speculation during cooldown");

            // The turns as they go in play, the clock at 1x and 20 ms a frame: it keeps on turns 2, 4 and 6 and on the first turn 0 (0.16 s old, with turn 2 to come it
            // would pass 0.175 s: drawn again in two halves), and a slow frame of 60 ms between the halves does not throw the first away.
            Frame(0, 1000, 1.0, true);
            int drawnAt = -1, kept = 0;
            double time = 1.0;
            for (int turn = 1; turn <= 16 && drawnAt < 0; turn++)
            {
                time += turn == 8 ? 0.06 : 0.02;
                double was = Squares[0].Drawn;
                Frame(turn & 7, 1000, time, false);
                if (Squares[0].Drawn != was) drawnAt = turn;
                else if ((turn & 1) == 0) kept++;
            }
            if (drawnAt != 8 || kept != 3 || PublishedPairs != pairs + 2)
                throw new Exception("Turns by age: drawn at turn " + drawnAt + " after keeping " + kept + " times, pairs " + (PublishedPairs - pairs));

            // What the innermost map holds after 0.1, 0.175 and 0.24 s more of the weather, drawn whole each time (its drift with the wind included, which the reading
            // carries on every frame anyway): how many of its numbers differ by more than a metre, and by how much on the average where a spot has cloud both times.
            Frame(0, 1000, 2.0, true);
            byte[] then = ReadFine(device);
            string changes = "";
            foreach (double later in new[] { 0.1, 0.175, 0.24 })
            {
                Frame(0, 1000, 2.0 + later, true);
                byte[] after = ReadFine(device);
                long both = 0, over = 0, came = 0;
                double sum = 0;
                for (int i = 0; i < then.Length; i += 2)
                {
                    float a = HalfToFloat((ushort)(then[i] | then[i + 1] << 8)), b = HalfToFloat((ushort)(after[i] | after[i + 1] << 8));
                    bool isA = a > -3000f && a != 0f, isB = b > -3000f && b != 0f;
                    if (isA != isB) came++;
                    if (!isA || !isB) continue;
                    both++;
                    float d = Math.Abs(a - b);
                    sum += d;
                    if (d > 1f) over++;
                }
                changes += string.Format(System.Globalization.CultureInfo.InvariantCulture, "; after {0:0.###} s: {1:0.00} m on the average, {2:0.00}% of numbers over 1 m, {3:0.000}% come or gone",
                    later, both > 0 ? sum / both : 0, both > 0 ? 100.0 * over / both : 0, 100.0 * came / (then.Length / 2));
            }
            return "  ok     debug, first fallback, 300-frame release, " + domes + " domes, " +
                split.Length + " bytes equal, no partial publication, moving pair and jump, kept by age and drawn again at turn " + drawnAt + " in two halves across a slow frame" + changes;
        }

        private static float HalfToFloat(ushort h)
        {
            int e = h >> 10 & 31, m = h & 1023;
            float v = e == 0 ? m * (1f / 16777216f) : e == 31 ? float.MaxValue : (1f + m / 1024f) * (float)Math.Pow(2, e - 15);
            return (h & 0x8000) != 0 ? -v : v;
        }

        private static void CompareFine(byte[] expected, byte[] actual, string reason)
        {
            for (int i = 0; i < expected.Length; i++)
                if (expected[i] != actual[i]) throw new Exception(reason + " at byte " + i);
        }

        private static byte[] ReadFine(Device device)
        {
            DeviceContext c = device.ImmediateContext;
            var desc = _slices._texture.Description;
            desc.ArraySize = FineLayers;
            desc.Usage = ResourceUsage.Staging;
            desc.BindFlags = BindFlags.None;
            desc.CpuAccessFlags = CpuAccessFlags.Read;
            const int stride = Texels * 8;
            var bytes = new byte[FineLayers * Texels * stride];
            using (var staging = new Texture2D(device, desc))
            {
                for (int i = 0; i < FineLayers; i++)
                    c.CopySubresourceRegion(_slices._texture, i, null, staging, i);
                for (int i = 0; i < FineLayers; i++)
                {
                    var box = c.MapSubresource(staging, i, MapMode.Read, MapFlags.None);
                    try
                    {
                        for (int y = 0; y < Texels; y++)
                            Marshal.Copy(box.DataPointer + y * box.RowPitch, bytes, (i * Texels + y) * stride, stride);
                    }
                    finally { c.UnmapSubresource(staging, i); }
                }
            }
            return bytes;
        }
    }
}
