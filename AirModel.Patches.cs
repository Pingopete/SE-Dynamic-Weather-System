using System;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    internal sealed unsafe partial class AirModel
    {
        /// <summary>
        /// Fuller and drier patches of the air, about -1 to 1, a tenth to a third of the planet's radius wide. The model's own weather lies between the lows as evenly as the ground does, and so it was the same at a place
        /// day after day: the same sheet with the same edges. Real air never is so even: what rose and rained yesterday, elsewhere, has left it in patches, which go with the wind and change on the way.
        ///
        /// It follows from the clock and the winds alone, so there is nothing of it to save: two sets of patches at a time, each carried by its row's own mean wind through its life and coming and going against the other.
        /// </summary>
        public readonly float[] Patch = new float[N];
        public uint PatchSeed;              // the planet's and the world's own (WeatherMap.Told): not a part of the state
        private readonly float[] _patchC = new float[CN];

        private void Patches()
        {
            double life = 2.0 * Crossing, at = Clock / life;
            Bands(cy =>
            {
                double sum = 0.0;
                for (int i = cy * 4 * W, end = i + 4 * W; i < end; i++) sum += CloudE[i];
                float turns = (float)(sum / (4 * W)) / (R * Math.Max(CCos[cy], 0.25f));        // radians of longitude a second
                float* whole = stackalloc float[CW];
                for (int x = 0; x < CW; x++) whole[x] = 0f;
                float all = 0f;
                for (int set = 0; set < 2; set++)
                {
                    double since = at + 0.5 * set, round = Math.Floor(since);
                    float age = (float)(since - round), s = (float)Math.Sin(Math.PI * age), weight = s * s, angle = -turns * (age - 0.5f) * (float)life, c = (float)Math.Cos(angle), n = (float)Math.Sin(angle);
                    uint key = Mixes(((uint)(long)round * 2u + (uint)set) ^ PatchSeed);
                    all += weight * weight;
                    for (int x = 0; x < CW; x++)
                    {
                        float a = CCosLon[x], b = CSinLon[x], px = CCos[cy] * (a * c - b * n), pz = CCos[cy] * (a * n + b * c), py = CSin[cy];
                        whole[x] += weight * (Lumps(px * AirRules.PatchFine, py * AirRules.PatchFine, pz * AirRules.PatchFine, key) + 0.5f * Lumps(px * 2.1f * AirRules.PatchFine, py * 2.1f * AirRules.PatchFine, pz * 2.1f * AirRules.PatchFine, key + 77u));
                    }
                }

                float by = 1.6f / (float)Math.Sqrt(all);
                for (int x = 0; x < CW; x++) _patchC[x + cy * CW] = Math.Max(Math.Min(whole[x] * by, 1f), -1f);
            });
            Spread(_patchC, Patch);
        }

        private static uint Mixes(uint v) { v ^= v >> 16; v *= 0x7FEB352Du; v ^= v >> 15; v *= 0x846CA68Bu; return v ^ (v >> 16); }

        // Even lumps in space, -1 to 1: a number at each corner of a lattice, eased between.
        private static float Lumps(float x, float y, float z, uint key)
        {
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y), iz = (int)Math.Floor(z);
            float fx = x - ix, fy = y - iy, fz = z - iz, sum = 0f;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy); fz = fz * fz * (3f - 2f * fz);
            for (int k = 0; k < 8; k++)
            {
                int ox = k & 1, oy = (k >> 1) & 1, oz = k >> 2;
                uint draw = Mixes(key ^ (uint)(ix + ox) * 0x8DA6B343u ^ (uint)(iy + oy) * 0xD8163841u ^ (uint)(iz + oz) * 0xCB1AB31Fu);
                sum += (draw * (2f / 4294967296f) - 1f) * (ox == 0 ? 1f - fx : fx) * (oy == 0 ? 1f - fy : fy) * (oz == 0 ? 1f - fz : fz);
            }

            return sum;
        }
    }
}
