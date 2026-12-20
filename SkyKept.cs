using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The classic walk, rain and outline passes use 112 bytes per reduced-resolution pixel.
    // PSKeep uses another 112 bytes per full-resolution pixel for its two sets of history.
    // The near and far renderer supplies its own inputs to PSDraw. Keep both classic sets
    // together so it can fall back on the same frame without allocating them at startup.
    internal static unsafe partial class Sky
    {
        // Consecutive frames without a classic walk before the kept pictures are let go. A sporadic fallback
        // should not have them made and freed each time.
        private const int KeptIdleMost = 300;
        private static int _keptIdle;
        private static bool NeedsHistory(bool cloud, bool drawnNew) => cloud && !drawnNew;

        /// <summary>Drawing thread, once a frame, after the new drawing has drawn or not: `wanted` when the old drawing is to draw this frame.</summary>
        private static void KeptPictures(Device device, bool wanted)
        {
            if (wanted)
            {
                _keptIdle = 0;
                // (Made new, they hold nothing yet: the frame before was the new drawing's, or there was none, and either way
                // _keptGood is already false, so the keeping begins again from nothing, as after a change of screen size.)
                if (Kept[0] == null && _wide > 0 && _tall > 0)
                    MakeKept(device, _wide, _tall, _smallWide, _smallTall);
                return;
            }

            if (Kept[0] != null && ++_keptIdle >= KeptIdleMost)
            {
                ReleaseKept();
                _keptIdle = 0;
            }
        }

        private static void MakeKept(Device device, int wide, int tall, int smallWide, int smallTall)
        {
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _now, out _nowTarget, out _nowView);
            Target(device, smallWide, smallTall, Format.R32G32B32A32_Float, out _far, out _farTarget, out _farView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _air, out _airTarget, out _airView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _behind, out _behindTarget, out _behindView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _upTo, out _upToTarget, out _upToView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _flash, out _flashTarget, out _flashView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _rainNow, out _rainNowTarget, out _rainNowView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _rainFar, out _rainFarTarget, out _rainFarView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _rainSoft, out _rainSoftTarget, out _rainSoftView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _blockCloud, out _blockCloudTarget, out _blockCloudView);
            Target(device, smallWide, smallTall, Format.R16G16B16A16_Float, out _blockUp, out _blockUpTarget, out _blockUpView);
            Target(device, smallWide, smallTall, Format.R32G32B32A32_Float, out _blockFar, out _blockFarTarget, out _blockFarView);

            for (int n = 0; n < 2; n++)
            {
                Target(device, wide, tall, Format.R16G16B16A16_Float, out Kept[n], out KeptTarget[n], out KeptView[n]);
                Target(device, wide, tall, Format.R32G32B32A32_Float, out KeptFar[n], out KeptFarTarget[n], out KeptFarView[n]);
                Target(device, wide, tall, Format.R16G16B16A16_Float, out KeptUp[n], out KeptUpTarget[n], out KeptUpView[n]);
                Target(device, wide, tall, Format.R16G16B16A16_Float, out KeptAir[n], out KeptAirTarget[n], out KeptAirView[n]);
                Target(device, wide, tall, Format.R16G16B16A16_Float, out KeptBehind[n], out KeptBehindTarget[n], out KeptBehindView[n]);
                Target(device, wide, tall, Format.R16G16B16A16_Float, out KeptRain[n], out KeptRainTarget[n], out KeptRainView[n]);
            }

            _keptGood = false;
        }

        private static void ReleaseKept()
        {
            Dispose(ref _blockCloudView); Dispose(ref _blockCloudTarget); Dispose(ref _blockCloud);
            Dispose(ref _blockUpView); Dispose(ref _blockUpTarget); Dispose(ref _blockUp);
            Dispose(ref _blockFarView); Dispose(ref _blockFarTarget); Dispose(ref _blockFar);
            Dispose(ref _nowView);
            Dispose(ref _nowTarget);
            Dispose(ref _now);
            Dispose(ref _farView);
            Dispose(ref _farTarget);
            Dispose(ref _far);
            Dispose(ref _behindView);
            Dispose(ref _behindTarget);
            Dispose(ref _behind);
            Dispose(ref _airView);
            Dispose(ref _airTarget);
            Dispose(ref _air);
            Dispose(ref _upToView);
            Dispose(ref _upToTarget);
            Dispose(ref _upTo);
            Dispose(ref _flashView);
            Dispose(ref _flashTarget);
            Dispose(ref _flash);
            Dispose(ref _rainNowView);
            Dispose(ref _rainNowTarget);
            Dispose(ref _rainNow);
            Dispose(ref _rainFarView);
            Dispose(ref _rainFarTarget);
            Dispose(ref _rainFar);
            Dispose(ref _rainSoftView);
            Dispose(ref _rainSoftTarget);
            Dispose(ref _rainSoft);

            for (int n = 0; n < 2; n++)
            {
                Dispose(ref KeptView[n]);
                Dispose(ref KeptTarget[n]);
                Dispose(ref Kept[n]);
                Dispose(ref KeptFarView[n]);
                Dispose(ref KeptFarTarget[n]);
                Dispose(ref KeptFar[n]);
                Dispose(ref KeptUpView[n]);
                Dispose(ref KeptUpTarget[n]);
                Dispose(ref KeptUp[n]);
                Dispose(ref KeptAirView[n]);
                Dispose(ref KeptAirTarget[n]);
                Dispose(ref KeptAir[n]);
                Dispose(ref KeptBehindView[n]);
                Dispose(ref KeptBehindTarget[n]);
                Dispose(ref KeptBehind[n]);
                Dispose(ref KeptRainView[n]);
                Dispose(ref KeptRainTarget[n]);
                Dispose(ref KeptRain[n]);
            }
        }
    }
}
