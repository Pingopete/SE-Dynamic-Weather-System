using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The old drawing's kept pictures at full size: the cloud, where it is, what is in front of what is solid, the air before and
    // beyond it and the rain, two of each, built up over frames by PSKeep. Only the old drawing (the walk and the keeping) draws
    // into them or reads them; with the new drawing on (cloudDrawNew) they are bound for its pass over the world but its PSDraw
    // (NEAR_RAYS) reads none of them. At 3840 x 2160 they are 112 bytes a pixel, 930 MB of video memory that nothing used, on a
    // card that was full in the game. So in the game they are made when the old drawing is about to draw, and let go once the
    // new one has drawn for a while (outside the game, Picture makes them with the rest, as before).
    internal static unsafe partial class Sky
    {
        // Frames the new drawing must have drawn in a row before the kept pictures are let go: a frame where it fails now and then
        // (the old drawing stands in for it) should not have them made and freed each time.
        private const int KeptIdleMost = 300;
        private static int _keptIdle;

        /// <summary>Drawing thread, once a frame, after the new drawing has drawn or not: `wanted` when the old drawing is to draw this frame.</summary>
        private static void KeptPictures(Device device, bool wanted)
        {
            if (wanted)
            {
                _keptIdle = 0;
                // (Made new, they hold nothing yet: the frame before was the new drawing's, or there was none, and either way
                // _keptGood is already false, so the keeping begins again from nothing, as after a change of screen size.)
                if (Kept[0] == null && _wide > 0 && _tall > 0)
                    MakeKept(device, _wide, _tall);
                return;
            }

            if (Kept[0] != null && ++_keptIdle >= KeptIdleMost)
            {
                ReleaseKept();
                _keptIdle = 0;
            }
        }

        private static void MakeKept(Device device, int wide, int tall)
        {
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
