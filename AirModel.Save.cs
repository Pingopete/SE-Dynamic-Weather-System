using System;
using System.IO;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    internal sealed unsafe partial class AirModel
    {
        // The carried fields are kept afresh: what was kept is what stands now, and nothing has been put in since.
        private void Keep()
        {
            Array.Copy(Warm, WarmKept, N); Array.Copy(Damp, DampKept, N); Array.Copy(Chill, ChillKept, N);
            Array.Clear(WarmSince, 0, N); Array.Clear(DampSince, 0, N); Array.Clear(ChillSince, 0, N); SinceKept = 0;
        }

        /// <summary>
        /// The fields a state consists of, for AirState. After a step that has kept the carried fields afresh (SinceKept is 0) the first
        /// fourteen are all of it, since what was kept then follows from what stands. After any other step (`whole`) what was kept, and
        /// what has been put in since, belong to it as well.
        /// </summary>
        internal float[][] Carries(bool whole)
        {
            return whole
                ? new[] { Warm, Damp, Chill, Heat, Mixed, Shade, Soil, HighDamp, HighWarm, SunLag, Tide, CHeat, CShow, CDamp, WarmKept, DampKept, ChillKept, WarmSince, DampSince, ChillSince }
                : new[] { Warm, Damp, Chill, Heat, Mixed, Shade, Soil, HighDamp, HighWarm, SunLag, Tide, CHeat, CShow, CDamp };
        }

        /// <summary>The state as it was when it was copied out. What follows from it is still to be worked out: Measure, and FindOut.</summary>
        internal void PutBack(AirState state)
        {
            float[][] to = Carries(state.Whole);
            for (int n = 0; n < to.Length; n++)
                Array.Copy(state.Fields[n], to[n], to[n].Length);
            using (var numbers = new BinaryReader(new MemoryStream(state.Numbers, false)))
            {
                Read(numbers);
                ReadLows(numbers);
                Sun.Read(numbers);
                Land.Read(numbers);
            }

            Land.Put(state.Ground);
            if (!state.Whole)
                Keep();
        }
    }

    /// <summary>
    /// The new model's state as it stood after one of its steps, copied out: what a weather goes on from when it is taken up again
    /// in a later visit to the world (WeatherMap.KeepNew.cs).
    ///
    /// Every number is kept as it is, to the last bit, the ground's as well: a weather put back then does exactly what it would
    /// have done, and there are the same cells in the sky. (In steps of sixteen bits it would be half the size, and the sky
    /// after a load nearly the same.)
    ///
    /// It is filled on the thread that steps, which takes a millisecond or two. Once it has been asked for by a save it is never
    /// written to again, and may be read on any thread.
    /// </summary>
    internal sealed unsafe class AirState
    {
        public double Clock;                    // the weather's clock at that step, seconds
        public bool Whole;                      // it was taken between two keepings of the carried fields (see AirModel.Carries)
        public float[][] Fields;
        public byte[] Numbers;                  // what the model was told, its chance, its lows and its sun
        public float[][] Ground;                // shared by all the copies taken while the ground did not move: nobody writes to it
        public volatile bool Asked;             // a save has it

        /// <summary>The model's state as it stands, between two steps. The arrays it has already are used again.</summary>
        public void Take(AirModel air)
        {
            Clock = air.Clock;
            Whole = air.SinceKept != 0;
            float[][] from = air.Carries(Whole);
            if (Fields == null || Fields.Length != from.Length)
                Fields = new float[from.Length][];
            for (int n = 0; n < from.Length; n++)
            {
                if (Fields[n] == null)
                    Fields[n] = new float[from[n].Length];
                Array.Copy(from[n], Fields[n], from[n].Length);
            }

            using (var bytes = new MemoryStream())
            using (var numbers = new BinaryWriter(bytes))
            {
                air.Write(numbers);
                air.WriteLows(numbers);
                air.Sun.Write(numbers);
                air.Land.Write(numbers);
                numbers.Flush();
                Numbers = bytes.ToArray();
            }

            Ground = air.Land.Still();
        }

        public void Write(BinaryWriter to)
        {
            to.Write(Clock);
            to.Write(Whole);
            to.Write(Numbers.Length);
            to.Write(Numbers);
            foreach (float[][] many in new[] { Fields, Ground })
            {
                to.Write(many.Length);
                foreach (float[] field in many)
                    Put(to, field);
            }
        }

        public static AirState Read(BinaryReader from)
        {
            var state = new AirState { Clock = from.ReadDouble(), Whole = from.ReadBoolean() };
            state.Numbers = Bytes(from, from.ReadInt32());
            state.Fields = Many(from);
            state.Ground = Many(from);
            return state;
        }

        private static float[][] Many(BinaryReader from)
        {
            int count = from.ReadInt32();
            if (count < 0 || count > 64)
                throw new InvalidDataException("it has " + count + " fields");
            var many = new float[count][];
            for (int n = 0; n < count; n++)
                many[n] = Get(from);
            return many;
        }

        /// <summary>Whether it has all the fields of this build's model, in this build's sizes. (As AirModel.Carries has them: seven of the fine map, seven of the coarse, and six more of the fine one if it is whole.)</summary>
        public bool Fits()
        {
            if (Fields.Length != (Whole ? 20 : 14) || Ground.Length != AirGround.Names.Length)
                return false;
            for (int n = 0; n < Fields.Length; n++)
                if (Fields[n].Length != (n >= 7 && n < 14 ? CN : N))
                    return false;
            return Array.TrueForAll(Ground, field => field.Length == N);
        }

        /// <summary>Whether one of its numbers is none. Such a one spreads over the whole planet in a few steps and never goes away again.</summary>
        public bool Astray()
        {
            foreach (float[][] many in new[] { Fields, Ground })
                foreach (float[] field in many)
                    foreach (float value in field)
                        if (float.IsNaN(value) || float.IsInfinity(value))
                            return true;
            return false;
        }

        // ---- a field in bytes ----------------------------------------------------------------------------------------
        //
        // Each number is told by how far it is from the one before it, counted in numbers: from one to the next larger one that a
        // float can be is one, however large they are. Places side by side are much alike, so most of these are small, and their four
        // bytes are put apart: all the lowest, then all the next. The file's own packing makes a third less of that than of
        // the numbers as they stand, and they come back to the last bit.

        private static void Put(BinaryWriter to, float[] field)
        {
            int count = field.Length, was = 0;
            var bytes = new byte[count * 4];
            fixed (float* numbers = field)
            fixed (byte* put = bytes)
            {
                int* bits = (int*)numbers;
                byte* a = put, b = put + count, c = b + count, d = c + count;
                for (int i = 0; i < count; i++)
                {
                    // (In the order of their size: those under nought count downwards from minus one, which is minus nought.)
                    int now = bits[i] >= 0 ? bits[i] : ~(bits[i] & int.MaxValue), apart = unchecked(now - was);
                    was = now;
                    uint small = unchecked((uint)((apart << 1) ^ (apart >> 31)));     // (near nought either way)
                    a[i] = (byte)small;
                    b[i] = (byte)(small >> 8);
                    c[i] = (byte)(small >> 16);
                    d[i] = (byte)(small >> 24);
                }
            }

            to.Write(count);
            to.Write(bytes);
        }

        private static float[] Get(BinaryReader from)
        {
            int count = from.ReadInt32(), was = 0;
            if (count < 0 || count > 1 << 24)
                throw new InvalidDataException("a field of it has " + count + " numbers");
            byte[] bytes = Bytes(from, count * 4);
            var field = new float[count];
            fixed (float* numbers = field)
            fixed (byte* put = bytes)
            {
                int* bits = (int*)numbers;
                byte* a = put, b = put + count, c = b + count, d = c + count;
                for (int i = 0; i < count; i++)
                {
                    uint small = a[i] | (uint)b[i] << 8 | (uint)c[i] << 16 | (uint)d[i] << 24;
                    was = unchecked(was + ((int)(small >> 1) ^ -(int)(small & 1u)));
                    bits[i] = was >= 0 ? was : ~was | int.MinValue;
                }
            }

            return field;
        }

        internal static byte[] Bytes(BinaryReader from, int count)
        {
            byte[] bytes = count < 0 ? null : from.ReadBytes(count);
            if (bytes == null || bytes.Length != count)
                throw new InvalidDataException("it ends too early");
            return bytes;
        }
    }
}
