using System;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using SharpDX.Direct3D;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Offline only. tools/falls-check.ps1 -Parts pacing,rims
    internal static unsafe partial class Sky
    {
        internal static string CheckRims(Vector3 foot, bool resize = false)
        {
            using (var device = new Device(Sky.TestHardware > 0.5f ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            using (var round = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Wrap, TextureAddressMode.Clamp))
            using (var exact = Sampler(device, Filter.MinMagMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp))
            using (var tile = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Wrap, TextureAddressMode.Wrap))
            using (var smooth = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp))
                try
                {
                    var samplers = new[] { round, exact, tile, smooth };
                    return resize ? CloudMaps.CheckResize(device, device.ImmediateContext, foot, samplers) : CloudMaps.CheckRims(device, device.ImmediateContext, foot, samplers);
                }
                finally
                {
                    CloudMaps.Release();
                    ConditionsCard.Release();
                    CloudCells.Clear();
                }
        }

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
            var depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            using var noDepth = new DepthStencilState(device, depth);
            // One frame, the clock at `time`. Says which squares were shown anew in it, a bit each.
            uint Frame(float offset, double time, bool all)
            {
                Conditions.HoldClock(clock + time, 1.0);
                Set(context, noDepth, samplers);
                var was = new double[Levels];
                for (int k = 0; k < Levels; k++) was[k] = Squares[k].Drawn;
                Vector3 camera = Vector3.Normalize(foot + east * (offset / low));
                if (!Run(device, context, camera, low + 100, null, 1f, 0.02f, Sky.PuffBlock(), all))
                    throw new Exception("Maps not ready");
                Send(device, context);
                uint shown = 0u;
                for (int k = 0; k < Levels; k++)
                    if (Squares[k].Drawn != was[k]) shown |= 1u << k;
                return shown;
            }

            const double step = 0.03;
            double time = 0.5;
            Frame(0, time, true);
            int domes = _shown.DomeCount, frames = 0, looked = 0;
            float dearest = 0f;
            uint done = 0u;
            byte[] first = ReadSquare(device, 0), whole = first;
            // On until every square has been drawn again in pieces. What is shown of the innermost does not change while the next is being drawn; and what is shown then is to the bit what one drawing of the
            // whole square gives for the same place and moment.
            while (done != 31u)
            {
                if (++frames > 600) throw new Exception("After 600 frames only the squares " + done + " were drawn again");
                uint shown = Frame(0.05f * frames, time += step, false);
                dearest = Math.Max(dearest, _spent);
                if (_work.Busy && _work.Level == 0 && _work.At > 0 && looked < 2)
                {
                    looked++;
                    CompareFine(whole, ReadSquare(device, 0), "a half-drawn square was shown");
                }

                for (int k = 0; k < Levels; k++)
                {
                    if ((shown >> k & 1u) == 0u) continue;
                    if (k == 0) whole = ReadSquare(device, 0);
                    if ((done >> k & 1u) != 0u || k == 1 || k == 3) { done |= 1u << k; continue; }
                    done |= 1u << k;
                    byte[] pieces = ReadSquare(device, k);
                    Again(device, context, noDepth, samplers, k);
                    CompareFine(pieces, ReadSquare(device, k), "square " + k + " in pieces is not what it is in one");
                }
            }

            if (looked == 0) throw new Exception("No half-drawn square was met");
            if (Array.FindIndex(whole, whole.Length * 14 / 15, x => x != 0) < 0) throw new Exception("Empty metadata after a drawing in pieces");
            if (System.Linq.Enumerable.SequenceEqual(first, whole)) throw new Exception("Inconclusive: test scene did not change");
            if (dearest > MapWork.Late) throw new Exception("A frame was given " + dearest + " ms");
            // The camera goes a kilometre in one frame: the square that is being drawn is finished, and the innermost is round the camera again soon. It goes two hundred: all at once.
            while (!_work.Busy) Frame(30, time += step, false);
            int level = _work.Level, until = 0;
            Vector3 there = Vector3.Normalize(foot + east * (1000f / low));
            while ((Squares[0].Middle - there).Length() * low > 0.04f * _half)
                if (Frame(1000, time += step, false) == 31u || ++until > 40) throw new Exception("A kilometre on, the innermost square has not come after " + until + " frames");
            // (In the middle of a square, and all of them out of the clouds that are there, not out of those of the place it left.)
            for (int n = 0; !(_work.Busy && _work.At > 0); n++)
                if (n > 60) throw new Exception("No half-drawn square to jump away from");
                else Frame(1000, time += step, false);
            int halfDrawn = _work.Level;
            if (Frame(200000, time += step, false) != 31u || _work.Busy) throw new Exception("A jump out of the squares did not draw them all at once");
            float wrong = (_shown.Of.Foot - Vector3.Normalize(foot + east * (200000 / low))).Length() * low;
            if (wrong > 1000f || Array.Exists(Shown, x => x.Of != _shown.Number)) throw new Exception("After a jump with square " + halfDrawn + " half drawn the squares are drawn from clouds " + wrong + " m away");
            // The clock goes back, and on by hours: all at once.
            for (int n = 0; n < 31; n++) Frame(200000, time += step, false);
            if (Frame(200000, time -= 5000, false) != 31u) throw new Exception("The clock going back did not draw them all at once");
            // The clock stands: each is drawn once more for the moment it stands at, and no more.
            for (int n = 0; n < 31; n++) Frame(200000, time += step, false);
            for (int n = 0; n < 60; n++) Frame(200000, time, false);
            for (int n = 0; n < 20; n++)
            {
                if (Frame(200000, time, false) != 0u || _spent != 0f) throw new Exception("Domes drawn with the clock standing");
            }

            return "  ok     debug, first fallback, 300-frame release, " + domes + " domes; all five squares drawn again in pieces within " + frames + " frames of 30 ms, no frame with more than " +
                dearest.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " ms of domes by the plan, " + whole.Length + " bytes equal to a whole drawing (squares 0, 2 and 4), nothing half drawn shown; a kilometre on the innermost has come after " +
                until + " frames (square " + level + " was being drawn); far jumps of place (square " + halfDrawn + " half drawn) and clock draw all at once, from the clouds that belong there; nothing drawn with the clock standing";
        }

        private static void Set(DeviceContext context, DepthStencilState noDepth, SamplerState[] samplers)
        {
            context.OutputMerger.SetDepthStencilState(noDepth);
            context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            for (int i = 0; i < samplers.Length; ++i)
                context.PixelShader.SetSampler(i, samplers[i]);
        }

        private static void Send(Device device, DeviceContext context)
        {
            if (context.TypeInfo == DeviceContextType.Deferred)
                using (var commands = context.FinishCommandList(false))
                    device.ImmediateContext.ExecuteCommandList(commands, true);
        }

        // (Checks.) A square's domes in one go into its own layers, with what it was last drawn with; `near`: another narrow rim (more than any edge: the wide one alone, as it was before 23 December 2026).
        private static void Again(Device device, DeviceContext context, DepthStencilState noDepth, SamplerState[] samplers, int level, float near = -1f)
        {
            Set(context, noDepth, samplers);
            using (ConditionsView view = Conditions.Take())
            {
                Job job = Shown[level];
                if (near >= 0f) job.Near = near;
                Square was = Squares[level];
                Squares[level] = job.At;
                PutNest(context, view, Big, job.At.Drawn, job.At.Drawn, job.Fade, job.Outward);
                BindMapInputs(context, null);
                DrawWhole(context, view, level, job, _slices, SliceFirst(level), 1f, 0.02f);
                Squares[level] = was;
            }

            Send(device, context);
        }

        // Offline only (tools\falls-check.ps1 -Parts resize). Over a small planet, climbing until the squares have changed their size twice: each time the innermost of the new size is drawn a frame ahead while the
        // old ones go on being shown, and then all five are there at once, that one as it would be drawn whole.
        internal static string CheckResize(Device device, DeviceContext context, Vector3 foot, SamplerState[] samplers)
        {
            Release();
            float low = Planets.Now.LowGround;
            var depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            using var noDepth = new DepthStencilState(device, depth);
            double clock = Sky.TestSceneClock + 0.5;
            float high = 1000f;
            int changes = 0, ahead = 0, frames = 0;
            bool Frame(bool all)
            {
                Conditions.HoldClock(clock += 0.0125, 1.0);
                Set(context, noDepth, samplers);
                bool good = Run(device, context, foot, low + high, null, 1f, 0.02f, Sky.PuffBlock(), all);
                Send(device, context);
                return good;
            }

            Frame(true);
            while (changes < 2)
            {
                if (++frames > 600) throw new Exception("After 600 frames the squares have changed their size " + changes + " times (half of the innermost " + _half + " m)");
                float was = _half;
                bool staged = _resizeHalf > 0f;
                double drawn = Squares[0].Drawn;
                high += 0.02f * _half;
                Frame(false);
                if (_resizeHalf > 0f && (_half != was || Squares[0].Drawn != drawn)) throw new Exception("The square drawn ahead is shown before the others of its size");
                if (_half == was) continue;
                changes++;
                ahead += staged ? 1 : 0;
                for (int k = 0; k < Levels; k++)
                    if (DomesDrawn[k].Half != _half || !Squares[k].Good) throw new Exception("Square " + k + " is still of the old size");
                byte[] shown = ReadSquare(device, 0);
                Again(device, context, noDepth, samplers, 0);
                CompareFine(shown, ReadSquare(device, 0), "the innermost square of the new size is not what it is in one");
            }

            if (ahead == 0) throw new Exception("None was drawn ahead");
            return "  ok     over a planet of " + Big.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " times the usual depth of weather: " + changes + " changes of size in " + frames + " frames, " + ahead +
                " with the innermost drawn a frame ahead, all five shown at once, the innermost to the bit as in one drawing";
        }

        // Offline only (tools\falls-check.ps1 -Parts rims). The squares with their wide rim out of the coarse drawing against the same drawn whole with it, spot by spot, with the settings given.
        internal static string CheckRims(Device device, DeviceContext context, Vector3 foot, SamplerState[] samplers)
        {
            Release();
            float low = Planets.Now.LowGround;
            var depth = DepthStencilStateDescription.Default();
            depth.IsDepthEnabled = false;
            depth.DepthWriteMask = DepthWriteMask.Zero;
            using var noDepth = new DepthStencilState(device, depth);
            Conditions.HoldClock(Sky.TestSceneClock + 0.5, 1.0);
            Set(context, noDepth, samplers);
            if (!Run(device, context, foot, low + 100, null, 1f, 0.02f, Sky.PuffBlock(), true))
                throw new Exception("Maps not ready");
            Send(device, context);
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            var lines = new System.Collections.Generic.List<string>();
            for (int level = 0; level < Levels; level++)
            {
                float wide = WideRim(level, _outward), narrow = NearRim(level, _outward, _near, Big);
                if (narrow >= wide)
                {
                    lines.Add("  ok     square " + level + ": one rim of " + wide.ToString("0", ci) + " m does for all (edges up to " + _outward.ToString("0", ci) + " m)");
                    continue;
                }

                byte[] now = ReadSquare(device, level);
                Again(device, context, noDepth, samplers, level, _outward);
                byte[] was = ReadSquare(device, level);
                int each = was.Length / SliceCount(level);
                // Within the narrow rim, outside it as far as the maps know of the cloud, and the layer with what the cloud is like there.
                long inner = 0, unlike = 0, reached = 0, outer = 0, coming = 0;
                double worst = 0, sum = 0, most = 0, closer = 0;
                for (int i = 0; i < was.Length - each; i += 2)
                {
                    float a = HalfToFloat((ushort)(was[i] | was[i + 1] << 8)), b = HalfToFloat((ushort)(now[i] | now[i + 1] << 8));
                    float d = Math.Abs(a - b);
                    if (a > -narrow)
                    {
                        inner++;
                        if (d > 0) { unlike++; worst = Math.Max(worst, d); if (a > -_near) reached++; }
                    }
                    else if (a > -0.95f * wide)
                    {
                        outer++;
                        sum += d;
                        most = Math.Max(most, d);
                        closer = Math.Max(closer, a - b);
                        if (d > 0.25f * -a) coming++;
                    }
                }

                var says = new double[4];
                var many = new long[4];
                for (int i = was.Length - each, n = 0; i < was.Length; i += 2, n = (n + 1) & 3)
                {
                    double a = HalfToFloat((ushort)(was[i] | was[i + 1] << 8)), b = HalfToFloat((ushort)(now[i] | now[i + 1] << 8)), d = Math.Abs(a - b);
                    says[n] += d;
                    if (d > (n == 0 ? 0.05 * _slabDepth(low) : 0.05)) many[n]++;
                }

                double spots = each / 8.0;
                bool good = unlike <= 1e-3 * inner && reached <= 1e-5 * inner && sum / Math.Max(outer, 1) < 0.02 * wide;
                lines.Add((good ? "  ok     " : "  FAULT  ") + string.Format(ci, "square {0}, rims of {1:0} and {2:0} m: of {3} numbers within the narrow rim {4} differ (most {5:0.0} m), {11} where an edge of a heap or tower can come ({12:0} m); of {6} further out the mean difference is {7:0.00} m, the most {8:0} m, {9:0} m where the cloud is nearer than it says, {10:0.000} % over a quarter of the distance",
                    level, narrow, wide, inner, unlike, worst, outer, sum / Math.Max(outer, 1), most, closer, 100.0 * coming / Math.Max(outer, 1), reached, _near));
                lines.Add(string.Format(ci, "         what the cloud is like there, mean difference and share of spots with a clear one: top {0:0.0} m {1:0.00} %, vigour {2:0.0000} {3:0.00} %, decay {4:0.0000} {5:0.00} %, rain {6:0.0000} {7:0.00} %",
                    says[0] / spots, 100 * many[0] / spots, says[1] / spots, 100 * many[1] / spots, says[2] / spots, 100 * many[2] / spots, says[3] / spots, 100 * many[3] / spots));
            }

            return string.Join("\n", lines);
        }

        private static float _slabDepth(float low) => CellRule.StockDepth * Big;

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

        private static byte[] ReadSquare(Device device, int level)
        {
            DeviceContext c = device.ImmediateContext;
            int layers = SliceCount(level), first = SliceFirst(level);
            var desc = _slices._texture.Description;
            desc.ArraySize = layers;
            desc.Usage = ResourceUsage.Staging;
            desc.BindFlags = BindFlags.None;
            desc.CpuAccessFlags = CpuAccessFlags.Read;
            const int stride = Texels * 8;
            var bytes = new byte[layers * Texels * stride];
            using (var staging = new Texture2D(device, desc))
            {
                for (int i = 0; i < layers; i++)
                    c.CopySubresourceRegion(_slices._texture, first + i, null, staging, i);
                for (int i = 0; i < layers; i++)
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
