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
            using (var device = new Device(DriverType.Warp, DeviceCreationFlags.None))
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
            Frame(6, 0, 0.5, true);
            int domes = _shown.DomeCount;
            byte[] previous = ReadFine(device);
            Frame(7, 1, 0.512, false);
            if (!_pending) throw new Exception("No first half at " + domes + " domes, rate " + DrawnRate);
            CompareFine(previous, ReadFine(device), "incomplete map exposed");
            Frame(0, 2, 0.524, false);
            if (PublishedPairs != pairs + 1 || _pending || Squares[0].Drawn != clock + 0.512)
                throw new Exception("Moving pair failed to publish");
            byte[] split = ReadFine(device);
            // Rebuild from the same source, at the prepared square's own time.
            Frame(0, 1, 0.512, true);
            CompareFine(split, ReadFine(device), "full draw differs");
            if (Array.FindIndex(split, split.Length * 14 / 15, x => x != 0) < 0)
                throw new Exception("Empty metadata after deferred split");
            context = device.ImmediateContext;
            Frame(0, 1, 0.512, true);
            CompareFine(split, ReadFine(device), "immediate draw differs");
            context = recording;
            if (System.Linq.Enumerable.SequenceEqual(previous, split))
                throw new Exception("Inconclusive: test scene did not change");
            // A change of snapped center can occur even within a short step.
            using (ConditionsView view = Conditions.Take())
                if (SameGrid(_prepared, Vector3.Normalize(foot + east * (_half / (30f * low))), _half, view))
                    throw new Exception("Grid snap accepted");
            Frame(7, 2, 0.524, false);
            if (!_pending) throw new Exception("No first half before jump");
            Frame(0, 1000, 0.536, false);
            if (PublishedPairs != pairs + 1 || _pending || Squares[0].Drawn != clock + 0.536)
                throw new Exception("Jump failed to replace the partial map");
            Frame(6, 1000, 0.550, true);
            Frame(7, 1000, 0.564, false);
            if (_pending) throw new Exception("Speculation during cooldown");
            return "  ok     debug, first fallback, 300-frame release, " + domes + " domes, " +
                split.Length + " bytes equal, no partial publication, moving pair and jump";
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
