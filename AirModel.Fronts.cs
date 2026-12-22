using System;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    // Trials for the lows and their fronts (globe\causes\LOWS.md): each off at 0, and then the model is the joint design to the bit.
    internal static partial class AirRules
    {
        public static float TryGlide = 0f;                          // broad lift where the wind brings warmer air on: it slides up over the colder
        public static float TryGlideSinks = 0f;                     // and sinking where it brings colder: the same law with its sign turned
        public static float TryGlideBy = 20f, TryGlideWide = 0.5f;  // K a crossing that a place is warmed by the wind for half of it; over how many depths that is evened out
        public static float TryGlideAhead = 0f;                     // depths: how far over the cold side of the line the layer it lifts (or lets down) lies. The cold air is a wedge, and what slides up it is the farther ahead the higher it is
        public static float TryAloft = 0f;                          // share of the lows' own wind that the air higher up has too, and is carried round by
        public static float TryHeld = 0f, TryHeldUp = 600f;         // s, at the stock depth: how long air that has been lifted as a whole layer stays up, and its cloud with it, after the lift has let go (sinking air takes it down sooner); it goes along with the wind that carries the clouds. And how long it takes to get up there
        public static float TryFine = 0f;                           // fine rain out of such a sheet where it is lifted too little for steady rain
        public static float TryFills = 0f;                          // how much fuller air gets by being lifted as a whole layer: it cools as it goes up, so by a share of what it holds (dry air stays dry)
        public static float TryFillsFrom = 0.12f;                   // (from so much lift on: what is lifted less than that is mixed with the drier air round it as fast as it cools)
        public static float TryGlideDries = 0f;                     // the same rising and sinking for the air higher up: it gets colder where warm air slides up under it, and warmer and drier where the wind brings colder air
        public static float TryHeldSinks = 6f;                      // how much sooner sinking air takes a lifted layer down
        // (Found by the challenge of the above, globe\causes\LOWS-CHALLENGE.md. Each at 0 leaves it as it was.)
        public static float TryLayerCalm = 0f;                      // how strongly air that would go on rising by itself refuses to rise as a layer: what lifts it there goes into heaps and towers with sinking air between them. Without it the standing lift of the belt at the equator lay there as a grey sheet
        public static float TryHeldFronts = 0f;                     // share of the lift of air that merely runs together (without a slope of warmth to slide up on) that is not held as a raised layer
        public static float TryFillsArid = 0.7f;                    // how much less lifted air fills over a desert than its own dryness makes it: a part of the old mask of the deserts, 0 for none
        public static float TrySteerRound = 0f;                     // share of the wind higher up that a low goes by which is taken from the country round it and not from its middle, where the warm and the cold air it has itself wound up make a wind of their own to the pole
        public static float TryAloftWarm = 0f;                      // 1: the lows' wind aloft carries the warmth up there too
        public static float TryLineCools = 0f;                      // K that the air over a cold front's line is colder for being thrown up with the rest: whole layers go up there, and what goes up cools faster than the air round it does with height. (The coarse map of the air higher up, 3 km a cell, can not see so narrow a thing.)
        public static float TryStalls = 0f;                         // how much of its way a low loses once the warm and the cold air that it lives between are wound up in it: the wind aloft it goes by is made by just that difference
    }

    internal sealed unsafe partial class AirModel
    {
        /// <summary>How much the air is lifted (over 0, to 1) or sinks because of the warmth the wind carries: see GlideUp.</summary>
        public readonly float[] Glides = new float[N];
        /// <summary>How far the air has been lifted as a layer and is still up (0 to 1): what a front has lifted is carried on, and wound up, by the wind of the low.</summary>
        public readonly float[] Raised = new float[N];
        private readonly float[] _glideC = new float[CN], _glideA = new float[CN], _lowE = new float[CN], _lowN = new float[CN];

        /// <summary>
        /// Warm air that comes on does not push the cold away: it slides up over it, slowly and over a wide country, and the farther ahead the higher. That is the grey shield ahead of a low, and
        /// its steady rain. Air that is replaced by colder sinks as widely. What counts is how fast the wind makes a place warmer over and above what the ground there takes away again (air that streams for
        /// ever over ground that cools it as fast as it brings warmth does not have to rise): so this follows the weather, and not the map of the ground.
        /// </summary>
        private void GlideUp()
        {
            if (AirRules.TryGlide <= 0f && AirRules.TryGlideSinks <= 0f) { return; }
            float to = Crossing / R;
            Bands(cy =>
            {
                for (int cx = 0; cx < CW; cx++) _glideC[cx + cy * CW] = 0f;
                for (int y = cy * 4; y < cy * 4 + 4; y++)
                {
                    int up = y > 0 ? y - 1 : 0, down = y < H - 1 ? y + 1 : H - 1, tu = y > 0 ? 0 : W / 2, td = y < H - 1 ? 0 : W / 2, row = y * W;
                    float pe = to / (2f * Step * Math.Max(Cos[y], 0.05f)), pn = to / (2f * Step), per = 0.0625f / AirRules.AirTakes;
                    fixed (float* warm = Warm, carryE = CarryE, carryN = CarryN, mass = Mass, heats = AirHeats, outC = _glideC)
                        for (int x = 0; x < W; x++)
                        {
                            int i = x + row;
                            float tx = (warm[((x + 1) & (W - 1)) + row] - warm[((x - 1) & (W - 1)) + row]) * pe, ty = (warm[((x + tu) & (W - 1)) + up * W] - warm[((x + td) & (W - 1)) + down * W]) * pn;
                            outC[cy * CW + (x >> 2)] += -(carryE[i] * tx + carryN[i] * ty) * 0.0625f + (mass[i] - warm[i]) * (0.6f + 0.6f * heats[i]) * per;
                        }
                }
            });
            Smooth(_glideC, CW, CH, CCos, AirRules.TryGlideWide * Depth / R, 2);
            for (int i = 0; i < CN; i++) { float g = _glideC[i] / AirRules.TryGlideBy; _glideC[i] = g * Math.Abs(g) / (1f + g * g); }
            if (AirRules.TryGlideAhead > 0f)
            {
                float per = Depth / R / (2f * MathHelper.TwoPi / CW), way = AirRules.TryGlideAhead * Depth / R;       // K a depth, for the difference between the cells on both sides
                for (int y = 0; y < CH; y++)
                    for (int x = 0; x < CW; x++)
                    {
                        float ge = (Cell(CSmooth, CW, CH, x + 1, y) - Cell(CSmooth, CW, CH, x - 1, y)) * per / Math.Max(CCos[y], 0.1f), gn = (Cell(CSmooth, CW, CH, x, y - 1) - Cell(CSmooth, CW, CH, x, y + 1)) * per;
                        float back = way / (float)Math.Sqrt(ge * ge + gn * gn + 1f);        // (where it is as warm all round there is no wedge)
                        Place(Vector3.Normalize(CWay(x, y) + (new Vector3(-CSinLon[x], 0f, CCosLon[x]) * ge + new Vector3(-CSin[y] * CCosLon[x], CCos[y], -CSin[y] * CSinLon[x]) * gn) * back), CW, CH, out float px, out float py);
                        _glideA[x + y * CW] = At(_glideC, CW, CH, px, py);
                    }
                Array.Copy(_glideA, _glideC, CN);
            }
            Spread(_glideC, Glides);
        }

        // The wind of the lows by themselves, along the lines of pressure, on the coarse map: a grown low turns all the way up, and takes the air up there round with it. (The planet's own wind up there is told by the warmth: Pressure.)
        private void LowsAloft()
        {
            Array.Clear(_lowE, 0, CN); Array.Clear(_lowN, 0, CN);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = x + y * W; float fe = ForceE[i], fn = ForceN[i], f2 = fe * fe + fn * fn; if (f2 < 1e-12f) continue;
                    float f = Turn[i], r = AirRules.RubCloud * (AirRules.Rub + AirRules.RubMore * 8f), den = 0.0625f * By.Wind / (r * r + f * f + 1e-9f); int ci = (y >> 2) * CW + (x >> 2);
                    _lowE[ci] -= f * fn * den; _lowN[ci] += f * fe * den;
                }
            for (int i = 0; i < CN; i++) { float cap = 1f / (float)Math.Sqrt(1f + (_lowE[i] * _lowE[i] + _lowN[i] * _lowN[i]) * (1f / 3600f)); _lowE[i] *= cap; _lowN[i] *= cap; }
        }
    }
}
