using System;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    // Which pieces of the sheet have something pressed or carved into them. Only these, and only near by, are drawn with the shader that puts each pixel on the heights themselves (PSNear in Snow3dSheet.hlsl);
    // where nobody has been the sheet costs what it did.
    internal static partial class SnowDeepDraw
    {
        private const float Beside = 0.35f;         // metres that a rim or a bank reaches beyond the bin or the tile of what made it, at the most

        private static readonly Vector4[] Plain = new Vector4[MostPatches];
        private static volatile int _near;
        private static ShaderResourceView _nearView;
        private static PixelShader _nearPixel;
        private static bool _all;

        internal static int NearCount => _near;
        internal static int TestNear;               // (outside the game: 1 = none of them, 2 = all that are near enough)

        internal static void TestBind(ComputeShaderStage stage) { Bind(stage, _drawn); stage.SetShaderResource(7, _nearView); }

        private static void Look(SnowFrame frame) => _all = TestNear == 2 || SnowDeepPrints.Elsewhere(frame) || SnowDeepCarve.Elsewhere(frame);

        private static bool Pressed(float x, float y, float size)
        {
            if (_all || TestNear == 1)
                return TestNear != 1;
            var low = new Vector2(x - Beside, y - Beside);
            Vector2 high = low + new Vector2(size + 2f * Beside);
            return SnowDeepPrints.AnyIn(low, high) || SnowDeepCarve.AnyIn(low, high);
        }
    }

    internal static partial class SnowDeepPrints
    {
        // (The bins as they went to the card: the list itself goes back to the game's thread.)
        private static readonly bool[] InBin = new bool[Bins * Bins];
        private static bool _anyInBins;

        private static void OnCard(uint[] bins)
        {
            _anyInBins = false;
            for (int n = 0; n < bins.Length; n++)
                _anyInBins |= InBin[n] = bins[n] != 0u;
        }

        /// <summary>There are prints, and it is not known here where they lie by this frame's measure.</summary>
        internal static bool Elsewhere(SnowFrame frame) => BinsView != null && (_bins == null || _anyInBins && _cardLaid != frame.Laid);

        /// <summary>Whether a print of the list on the card reaches into so much of it, metres in the frame (drawing thread).</summary>
        internal static bool AnyIn(Vector2 low, Vector2 high)
        {
            if (!_anyInBins || BinsView == null)
                return false;
            int x1 = (int)Math.Floor(high.X / Bin), y1 = (int)Math.Floor(high.Y / Bin);
            for (int y = (int)Math.Floor(low.Y / Bin); y <= y1; y++)
                for (int x = (int)Math.Floor(low.X / Bin); x <= x1; x++)
                    if (InBin[(x & (Bins - 1)) + Bins * (y & (Bins - 1))])
                        return true;
            return false;
        }
    }

    internal static partial class SnowDeepCarve
    {
        /// <summary>Something is carved, and the map lies by another measure than this frame's.</summary>
        internal static bool Elsewhere(SnowFrame frame)
        {
            if (_map == null || _by == null || _by.Laid == frame.Laid)
                return false;
            foreach (Tile[] tiles in Held)
                foreach (Tile one in tiles)
                    if (one.Has)
                        return true;
            return false;
        }

        /// <summary>Whether something is carved in so much of it, metres in the frame (drawing thread). By the finest slice that reaches so far.</summary>
        internal static bool AnyIn(Vector2 low, Vector2 high)
        {
            if (_map == null || _by == null)
                return false;
            for (int k = 0; k < Slices; k++)
            {
                float wide = Cell(k) * TileCells;
                var a = new Vector2I((int)Math.Floor(low.X / wide), (int)Math.Floor(low.Y / wide));
                var b = new Vector2I((int)Math.Floor(high.X / wide), (int)Math.Floor(high.Y / wide));
                if (k < Slices - 1 && (!InWindow(k, a) || !InWindow(k, b)))
                    continue;
                for (int y = a.Y; y <= b.Y; y++)
                    for (int x = a.X; x <= b.X; x++)
                        if (HasAt(k, new Vector2I(x, y)))
                            return true;
                return false;
            }

            return false;
        }
    }
}
