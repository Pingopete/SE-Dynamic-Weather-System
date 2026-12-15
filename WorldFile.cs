using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace WeatherSurfaces
{
    /// <summary>
    /// The form of the one file the plugin keeps with a world (WorldStore.cs says when it is written and read): plain
    /// bytes to sections and back, with no game in it and nothing done to any disk.
    ///
    ///   8 bytes   WSWORLD and the byte 1A: what kind of file this is
    ///   int       the number of this form (Format)
    ///   int       how long the whole file is, in bytes
    ///   int       how many sections there are
    ///   sections  each: its name, the version its owner gave it, how its bytes are packed (one byte), how long they are
    ///             unpacked, the mark of them unpacked, how long they are packed, and then the bytes
    ///   8 bytes   the mark of everything before it
    ///
    /// The first section is "about": lines of plain text, name=value, saying which world it is, when it was written and
    /// the number that stands for the world. It is never packed, so a person who finds such a file can see what it is.
    /// A line this build does not know is left alone, so a line can be added without a new form.
    ///
    /// A file cut short fails by its length and its mark, and a file with any byte changed fails by its mark: either
    /// nothing is taken from a file or all of it can be trusted.
    /// </summary>
    internal sealed class WorldFile
    {
        public const int Format = 1;
        private const string About = "about";
        private static readonly byte[] Kind = { (byte)'W', (byte)'S', (byte)'W', (byte)'O', (byte)'R', (byte)'L', (byte)'D', 0x1A };
        private const int Least = 8 + 4 + 4 + 4 + 8;

        public string World = string.Empty;     // the world's name, for a person who finds the file
        public long Played;                     // game time played in the world when the state was copied, ticks
        public long Written;                    // when, ticks of universal time
        public string Build = string.Empty;     // the build of the plugin that wrote it
        public ulong Seed;                      // the number that stands for the world (WorldStore.WorldSeed)

        public readonly List<Section> Sections = new List<Section>();

        // ---- one section ------------------------------------------------------------------------------------------------

        // How a section's bytes are packed. A form that is not known here comes from a later build: such a section
        // cannot be read, but it can still be handed on as it is.
        private const byte Plain = 0, Deflated = 1, Planes = 2;

        /// <summary>One part's state as bytes. Nothing in it changes once it is made, so any thread can hold one.</summary>
        internal sealed class Section
        {
            public readonly string Name;
            public readonly int Version;
            public readonly byte Form;
            public readonly int Length;         // bytes once unpacked
            public readonly ulong Mark;         // of the unpacked bytes
            public readonly byte[] Bytes;       // as packed
            public readonly bool Loose;         // not packed yet, only for want of time: to be packed before it goes into a file

            public Section(string name, int version, byte form, int length, ulong mark, byte[] bytes, bool loose)
            {
                Name = name;
                Version = version;
                Form = form;
                Length = length;
                Mark = mark;
                Bytes = bytes;
                Loose = loose;
            }

            /// <summary>The bytes as they are, not packed: quick, for what is to be done on the game's own thread.</summary>
            public static Section Of(string name, int version, byte[] plain)
            {
                return new Section(name, version, Plain, plain.Length, Sum(plain, plain.Length), plain, true);
            }

            /// <summary>
            /// The same section packed as small as is quick: for a worker. Two ways are tried on a piece out of the middle, and
            /// the better one is used for the whole: the bytes as they come, or the first bytes of every four together,
            /// then the second bytes and so on, each told by how it differs from the one before it. The second suits long
            /// runs of numbers that change little from one to the next, which is what most of the weather is (the whole
            /// state of the weather model came to 3.4 MB that way against 4.4 MB, and took less time). What does not get
            /// smaller is left as it is.
            /// </summary>
            public Section Packed()
            {
                if (!Loose)
                    return this;
                if (Bytes.Length < 64)
                    return new Section(Name, Version, Plain, Length, Mark, Bytes, false);

                int piece = Math.Min(Bytes.Length, 256 * 1024) & ~3, from = (Bytes.Length - piece) / 2 & ~3;
                byte form = Deflate(Split(Bytes, from, piece), piece).Length < Deflate(Bytes, from, piece).Length ? Planes : Deflated;
                byte[] packed = form == Planes ? Deflate(Split(Bytes, 0, Bytes.Length), Bytes.Length) : Deflate(Bytes, 0, Bytes.Length);
                return packed.Length < Bytes.Length - Bytes.Length / 32
                    ? new Section(Name, Version, form, Length, Mark, packed, false)
                    : new Section(Name, Version, Plain, Length, Mark, Bytes, false);
            }

            /// <summary>The bytes as their owner wrote them, or null and why they cannot be had.</summary>
            public byte[] Unpacked(out string why)
            {
                why = null;
                try
                {
                    byte[] plain;
                    if (Form == Plain)
                        plain = Bytes;
                    else if (Form == Deflated)
                        plain = Inflate(Bytes, Length);
                    else if (Form == Planes)
                        plain = Join(Inflate(Bytes, Length));
                    else
                    {
                        why = "it is packed in a way this build does not know";
                        return null;
                    }

                    if (plain.Length == Length && Sum(plain, plain.Length) == Mark)
                        return plain;
                    why = "its bytes do not come out as they went in";
                }
                catch (Exception ex)
                {
                    why = "it cannot be unpacked (" + ex.Message + ")";
                }

                return null;
            }
        }

        // ---- the whole file -------------------------------------------------------------------------------------------

        /// <summary>The file's bytes. (Sections that are still loose are packed first.)</summary>
        public byte[] ToBytes()
        {
            var about = new StringBuilder();
            about.Append("what=the weather of Weather Surfaces, kept with this world\n");
            about.Append("world=").Append((World ?? string.Empty).Replace('\n', ' ').Replace('\r', ' ')).Append('\n');
            about.Append("played=").Append(Played.ToString(CultureInfo.InvariantCulture)).Append('\n');
            about.Append("written=").Append(Written.ToString(CultureInfo.InvariantCulture)).Append('\n');
            about.Append("build=").Append((Build ?? string.Empty).Replace('\n', ' ')).Append('\n');
            about.Append("seed=").Append(Seed.ToString(CultureInfo.InvariantCulture)).Append('\n');
            byte[] words = Encoding.UTF8.GetBytes(about.ToString());

            using (var memory = new MemoryStream())
            using (var to = new BinaryWriter(memory, Encoding.UTF8))
            {
                to.Write(Kind);
                to.Write(Format);
                to.Write(0);                        // the length: put in below
                to.Write(Sections.Count + 1);
                Put(to, new Section(About, 1, Plain, words.Length, Sum(words, words.Length), words, false));
                foreach (Section section in Sections)
                    Put(to, section.Packed());

                to.Flush();
                int length = checked((int)memory.Length + 8);
                memory.Position = Kind.Length + 4;
                to.Write(length);
                to.Flush();
                memory.Position = length - 8;
                to.Write(Sum(memory.GetBuffer(), length - 8));
                to.Flush();
                return memory.ToArray();
            }
        }

        private static void Put(BinaryWriter to, Section section)
        {
            to.Write(section.Name);
            to.Write(section.Version);
            to.Write(section.Form);
            to.Write(section.Length);
            to.Write(section.Mark);
            to.Write(section.Bytes.Length);
            to.Write(section.Bytes);
        }

        /// <summary>The file those bytes are, or null and why they are not one that can be used.</summary>
        public static WorldFile Read(byte[] bytes, out string why)
        {
            why = null;
            if (bytes == null || bytes.Length < Least)
            {
                why = "it is cut short (" + (bytes == null ? 0 : bytes.Length) + " bytes)";
                return null;
            }

            for (int i = 0; i < Kind.Length; i++)
            {
                if (bytes[i] != Kind[i])
                {
                    why = "it is not a file of this plugin's";
                    return null;
                }
            }

            // (The form comes before everything else: what the rest of a file of another form looks like is not known.)
            int format = BitConverter.ToInt32(bytes, Kind.Length);
            if (format != Format)
            {
                why = format > Format ? "it was written by a newer version of the plugin (form " + format + ", this one reads " + Format + ")"
                    : "it was written by an older version of the plugin (form " + format + ", this one reads " + Format + ")";
                return null;
            }

            int length = BitConverter.ToInt32(bytes, Kind.Length + 4);
            if (length != bytes.Length)
            {
                why = bytes.Length < length ? "it is cut short (" + bytes.Length + " of " + length + " bytes)" : "it is longer than it says (" + bytes.Length + " bytes, not " + length + ")";
                return null;
            }

            if (Sum(bytes, length - 8) != BitConverter.ToUInt64(bytes, length - 8))
            {
                why = "it is damaged (its bytes do not match their mark)";
                return null;
            }

            try
            {
                var file = new WorldFile();
                using (var from = new BinaryReader(new MemoryStream(bytes, 0, length - 8, false), Encoding.UTF8))
                {
                    from.BaseStream.Position = Kind.Length + 8;
                    int count = from.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        string name = from.ReadString();
                        int version = from.ReadInt32();
                        byte form = from.ReadByte();
                        int plain = from.ReadInt32();
                        ulong mark = from.ReadUInt64();
                        int packed = from.ReadInt32();
                        if (plain < 0 || packed < 0 || packed > length - from.BaseStream.Position)
                            throw new InvalidDataException("a section longer than the file");
                        var section = new Section(name, version, form, plain, mark, from.ReadBytes(packed), false);
                        if (name == About)
                            file.TakeAbout(section);
                        else
                            file.Sections.Add(section);
                    }
                }

                return file;
            }
            catch (Exception ex)
            {
                why = "it is damaged (" + ex.Message + ")";
                return null;
            }
        }

        private void TakeAbout(Section section)
        {
            byte[] words = section.Unpacked(out _);
            if (words == null)
                return;

            foreach (string line in Encoding.UTF8.GetString(words).Split('\n'))
            {
                int at = line.IndexOf('=');
                if (at <= 0)
                    continue;
                string value = line.Substring(at + 1);
                switch (line.Substring(0, at))
                {
                    case "world": World = value; break;
                    case "build": Build = value; break;
                    case "played": long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out Played); break;
                    case "written": long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out Written); break;
                    case "seed": ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out Seed); break;
                }
            }
        }

        // ---- the bytes themselves ---------------------------------------------------------------------------------------

        /// <summary>The mark of a run of bytes (FNV-1a, 64 bits): bytes that differ anywhere have another.</summary>
        public static ulong Sum(byte[] bytes, int count)
        {
            ulong sum = 14695981039346656037UL;
            for (int i = 0; i < count; i++)
                sum = (sum ^ bytes[i]) * 1099511628211UL;
            return sum;
        }

        // The first bytes of every four together, then the second, the third and the fourth, each as how it differs from the
        // one before it. What is over at the end goes after them, told the same way.
        private static byte[] Split(byte[] plain, int from, int count)
        {
            var split = new byte[count];
            int at = 0, whole = count & ~3;
            byte was = 0;
            for (int plane = 0; plane < 4; plane++)
            {
                for (int i = from + plane; i < from + whole; i += 4)
                {
                    byte now = plain[i];
                    split[at++] = (byte)(now - was);
                    was = now;
                }
            }

            for (int i = from + whole; i < from + count; i++)
            {
                byte now = plain[i];
                split[at++] = (byte)(now - was);
                was = now;
            }

            return split;
        }

        private static byte[] Join(byte[] split)
        {
            var plain = new byte[split.Length];
            int at = 0, whole = split.Length & ~3;
            byte was = 0;
            for (int plane = 0; plane < 4; plane++)
            {
                for (int i = plane; i < whole; i += 4)
                    plain[i] = was = (byte)(was + split[at++]);
            }

            for (int i = whole; i < plain.Length; i++)
                plain[i] = was = (byte)(was + split[at++]);
            return plain;
        }

        private static byte[] Deflate(byte[] plain, int count)
        {
            return Deflate(plain, 0, count);
        }

        private static byte[] Deflate(byte[] plain, int from, int count)
        {
            using (var memory = new MemoryStream(count / 2 + 64))
            {
                using (var packing = new DeflateStream(memory, CompressionLevel.Fastest, true))
                    packing.Write(plain, from, count);
                return memory.ToArray();
            }
        }

        private static byte[] Inflate(byte[] packed, int length)
        {
            // (The length is a claim of the file's: memory for it is asked for only if the packed bytes could come to that much.
            // This packing never gets below a thousandth.)
            if (length < 0 || length > packed.Length * 1100L + 1024L)
                throw new InvalidDataException("more bytes than it could hold");

            var plain = new byte[length];
            using (var unpacking = new DeflateStream(new MemoryStream(packed, false), CompressionMode.Decompress))
            {
                int at = 0;
                while (at < length)
                {
                    int got = unpacking.Read(plain, at, length - at);
                    if (got <= 0)
                        throw new InvalidDataException("it ends too soon");
                    at += got;
                }

                if (unpacking.ReadByte() >= 0)
                    throw new InvalidDataException("it goes on too long");
            }

            return plain;
        }
    }
}
