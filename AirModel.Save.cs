using System;
using System.IO;
using System.IO.Compression;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    internal sealed unsafe partial class AirModel
    {
        private const int Layout = 2;

        // The state in steps of one part in 65,536 of a span. The model itself goes on from the rounded numbers, so that one taken up from this does exactly as it does.
        private static void Round(BinaryWriter to, float[] f, float least, float most)
        {
            float by = 65535f / (most - least), back = (most - least) / 65535f; var bytes = new byte[f.Length * 2]; int was = 0;
            for (int i = 0; i < f.Length; i++)
            {
                float v = f[i]; v = v < least ? least : v > most ? most : v; int k = (int)((v - least) * by + 0.5f); f[i] = least + k * back;
                // Told by how it differs from the one before it, low bytes and high bytes apart: that packs to half.
                int d = k - was; was = k; bytes[i] = (byte)d; bytes[i + f.Length] = (byte)(d >> 8);
            }
            to.Write(least); to.Write(most); to.Write(f.Length); to.Write(bytes);
        }
        private static void Unround(BinaryReader from, float[] f)
        {
            float least = from.ReadSingle(), most = from.ReadSingle(), back = (most - least) / 65535f; int n = from.ReadInt32(); byte[] bytes = from.ReadBytes(n * 2); int k = 0;
            if (n != f.Length || bytes.Length != n * 2) throw new InvalidDataException("a field of another size");
            for (int i = 0; i < n; i++) { k = (k + (bytes[i] | bytes[i + n] << 8)) & 0xFFFF; f[i] = least + k * back; }
        }

        private void Fields(Action<float[], float, float> each)
        {
            each(Warm, -80f, 80f); each(Damp, 0f, 60f); each(Chill, 0f, 12f); each(Heat, 0f, 1f); each(Mixed, 0f, 0.62f * Depth); each(Shade, 0f, 1f); each(Soil, 0f, 1f);
            each(HighDamp, 0f, 1.2f); each(HighWarm, -80f, 80f); each(SunLag, 0f, 4f); each(Tide, -20f, 20f); each(CHeat, 0f, 2f); each(CShow, 0f, 1f);
        }

        /// <summary>The whole state, between two steps. The carried fields are kept afresh first, so that what has been put in since the last keeping need not be saved.</summary>
        public byte[] Pack()
        {
            using (var m = new MemoryStream())
            {
                using (var z = new DeflateStream(m, CompressionLevel.Fastest, true)) using (var w = new BinaryWriter(z))
                {
                    w.Write(Layout); w.Write(Clock); w.Write(Steps); w.Write(Chance); w.Write(Depth);
                    Fields((f, a, b) => Round(w, f, a, b));
                    w.Write(LowCount); for (int n = 0; n < LowCount; n++) { Low l = Lows[n]; foreach (float v in new[] { l.At.X, l.At.Y, l.At.Z, l.Size, l.Want, l.Grown, l.Turns, l.Age, l.Way, l.Contrast, l.Moist, l.Heat, l.Best, l.Born.X, l.Born.Y, l.Born.Z }) w.Write(v); }
                }
                Keep();
                return m.ToArray();
            }
        }

        /// <summary>Takes up a packed state (of the same planet and sun: Measure first).</summary>
        public void TakeUp(byte[] packed)
        {
            using (var z = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress)) using (var r = new BinaryReader(z))
            {
                if (r.ReadInt32() != Layout) throw new InvalidDataException("of another layout");
                Clock = r.ReadDouble(); Steps = r.ReadInt64(); Chance = r.ReadUInt64(); r.ReadSingle();
                Fields((f, a, b) => Unround(r, f));
                LowCount = r.ReadInt32(); Func<float> v = r.ReadSingle;
                for (int n = 0; n < LowCount; n++) { var l = new Low(); l.At.X = v(); l.At.Y = v(); l.At.Z = v(); l.Size = v(); l.Want = v(); l.Grown = v(); l.Turns = v(); l.Age = v(); l.Way = v(); l.Contrast = v(); l.Moist = v(); l.Heat = v(); l.Best = v(); l.Born.X = v(); l.Born.Y = v(); l.Born.Z = v(); Lows[n] = l; }
            }
            Keep(); FindOut();
        }

        private void Keep()
        {
            Array.Copy(Warm, WarmKept, N); Array.Copy(Damp, DampKept, N); Array.Copy(Chill, ChillKept, N);
            Array.Clear(WarmSince, 0, N); Array.Clear(DampSince, 0, N); Array.Clear(ChillSince, 0, N); SinceKept = 0;
        }
    }
}
