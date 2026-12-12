using System;
using System.Collections.Generic;
using System.IO;

namespace WeatherSurfaces
{
    /// <summary>
    /// Thunder, made from the shape of the lightning that causes it, for two ears.
    ///
    /// A lightning channel is a crooked line some kilometres long, and all of it is heated at once.
    /// Every few metres of it throws off one short pulse of pressure, the same pulse everywhere: a
    /// sharp rise, a fall through nothing to as far below, and a sharp return (an "N" on a trace).
    /// What is heard is all of those pulses, each arriving when the sound has had time to travel
    /// from its piece of the channel:
    ///
    ///   - the pieces nearest arrive first and close together, and loud: the crack;
    ///   - the rest arrive over many seconds, by how much further off each is: the rumble. A channel
    ///     three kilometres long, seen end on, rumbles for nine seconds;
    ///   - a stretch of channel that lies square to the listener is all the same distance off and
    ///     arrives together: a clap in the middle of the rumble. A stretch that points at the
    ///     listener arrives drawn out and faint. The crookedness of the channel is the pattern of
    ///     the claps;
    ///   - air takes the high notes out of sound, more for every metre: a near piece cracks, a far
    ///     one only booms. So far thunder is all low;
    ///   - the ground throws each pulse back, a moment later;
    ///   - and the air, the cloud and the country scatter all of it into a tail with no direction.
    ///
    /// Each ear is worked out for itself, from where it is: a pulse reaches the nearer ear up to
    /// two thirds of a millisecond before the other, and a little louder. Thunder is too low and
    /// too wide for that to say "it is over there"; what it does is make the two ears differ all
    /// the time, in a way that changes as the sound travels along the channel, and that is what
    /// makes it sound like something huge all round rather than a noise in the middle of the head.
    /// (For loudspeakers the ears are put a room's width apart instead: see `headphones`.)
    ///
    /// Nothing here touches the game: it is a sum of numbers. The listener is at the middle, looking
    /// along +z, with +x to the right and +y up; distances are metres.
    /// </summary>
    internal static class ThunderSynth
    {
        public const int Rate = 44100;
        private const double Sound = 343.0;         // metres a second
        private const int Bands = 9;                // how far off a piece is, in steps: each step has its own dulling by the air
        private const double BandNear = 60.0, BandFar = 40000.0;

        private struct Piece
        {
            public double X0, Y0, Z0, X1, Y1, Z1;
            public double Gain;         // how hard this stretch of channel was struck against the main one
            public double Later;        // seconds after the flash began that it was struck
        }

        /// <summary>How it is to sound: the settings.</summary>
        public struct Tune
        {
            public bool Headphones;     // the ears a head apart; otherwise set for loudspeakers
            public double Indoors;      // 0 in the open to 1 shut in a sealed room (walls keep out the high notes)
            public double Crack;        // how sharp the pulses from the channel near by are: 0 as dull as far ones, 1 usual, more sharper still
            public double Peals;        // how unevenly the channel sounds along its length: 0 one bang dying away, 1 usual, more: clap after clap
            public double Width;        // how far apart the two ears hear it: 0 the same in both, 1 as a head has it
        }

        public sealed class Made
        {
            public float[] Samples;     // left and right by turns, from the first sound to arrive
            public double Delay;        // seconds from the flash to that first sound
            public string Note;
        }

        /// <summary>What was made, besides the sound: for a test to print.</summary>
        public static string LastNote = "";

        /// <summary>
        /// For trying it outside the game. `far`: metres along the ground to where the bolt lands (or to under the flash, if
        /// it stays in the cloud); `bearing`: degrees round from straight ahead, to the right; `high`: how high its top is.
        /// </summary>
        public static float[] Render(double far, double bearing, double high, bool toGround, int strokes, int seed, bool headphones, double indoors, double crack, double peals, double width)
        {
            var rng = new Random(seed);
            double turn = bearing * Math.PI / 180.0;
            double gx = far * Math.Sin(turn), gz = far * Math.Cos(turn);
            double lean = rng.NextDouble() * Math.PI * 2.0, off = high * (0.1 + 0.3 * rng.NextDouble());
            var top = new[] { gx + Math.Cos(lean) * off, high, gz + Math.Sin(lean) * off };
            Made made = Make(top, toGround ? new[] { gx, -2.0, gz } : null, false, 2.0, strokes, seed, new Tune { Headphones = headphones, Indoors = indoors, Crack = crack, Peals = peals, Width = width });
            LastNote = made.Note;
            return made.Samples;
        }

        /// <summary>
        /// One flash's thunder. `top`: where the flash is in the cloud; `end`: where its channel goes to from there (the
        /// ground, or for a bolt across the sky its other end), or null if it has none to see; `across`: that channel runs
        /// across the sky and not to the ground; `eye`: how high the listener's ears are above the ground.
        /// </summary>
        public static Made Make(double[] top, double[] end, bool across, double eye, int strokes, int seed, Tune tune)
        {
            return Make(top, end, across, eye, strokes, seed, tune, null);
        }

        /// <summary>
        /// The same, with a question asked first. `heard` is given how far off the nearest of the channel is, in metres
        /// (the distance the first sound comes from), once the channel is laid out and before any sound is made; if it
        /// says no, nothing is made, and what comes back has its delay but no samples (null). Null: always made.
        /// </summary>
        public static Made Make(double[] top, double[] end, bool across, double eye, int strokes, int seed, Tune tune, Func<double, bool> audible)
        {
            var rng = new Random(seed);
            var pieces = new List<Piece>();
            bool headphones = tune.Headphones;
            double indoors = Math.Min(Math.Max(tune.Indoors, 0.0), 1.0), peals = Math.Min(Math.Max(tune.Peals, 0.0), 3.0);
            double tx = top[0], ty = top[1], tz = top[2];
            double high = Math.Max(ty + eye, 300.0);
            bool toGround = end != null && !across;
            eye = Math.Max(eye, 1.0);

            if (end != null)
            {
                // The channel, struck once for each stroke of the flash, some tens of milliseconds apart.
                var main = new List<double[]>();
                Crooked(rng, new[] { tx, ty, tz }, end, main);
                for (int s = 0; s < Math.Max(strokes, 1); s++)
                    Add(pieces, main, s == 0 ? 1.0 : 0.45 + 0.4 * rng.NextDouble(), s * (0.05 + 0.05 * rng.NextDouble()), rng, peals);

                // Its branches: off the channel part of the way along, outwards and downwards, ending in the air. Struck once.
                int branches = 3 + rng.Next(5);
                for (int b = 0; b < branches; b++)
                {
                    double[] from = main[(int)(main.Count * (0.15 + 0.6 * rng.NextDouble()))];
                    double reach = high * (0.12 + 0.3 * rng.NextDouble()), round = rng.NextDouble() * Math.PI * 2.0, drop = 0.4 + 0.5 * rng.NextDouble();
                    var to = new[] { from[0] + Math.Cos(round) * reach, Math.Max(from[1] - reach * drop, 30.0 - eye), from[2] + Math.Sin(round) * reach };
                    var branch = new List<double[]>();
                    Crooked(rng, from, to, branch);
                    Add(pieces, branch, 0.3 + 0.25 * rng.NextDouble(), 0.0, rng, peals);
                }
            }

            // The channels through the cloud, which every flash has and which are most of the length: level, several
            // kilometres, spreading from the top of the bolt. These are the long rumble.
            int spread = end != null ? 2 + rng.Next(3) : 4 + rng.Next(3);
            for (int c = 0; c < spread; c++)
            {
                double round = rng.NextDouble() * Math.PI * 2.0, reach = (end != null ? 800.0 : 1500.0) + 3000.0 * rng.NextDouble();
                var to = new[] { tx + Math.Cos(round) * reach, ty + (rng.NextDouble() - 0.3) * 1200.0, tz + Math.Sin(round) * reach };
                var inCloud = new List<double[]>();
                Crooked(rng, new[] { tx, ty, tz }, to, inCloud);
                Add(pieces, inCloud, end != null ? 0.35 + 0.25 * rng.NextDouble() : 0.6 + 0.4 * rng.NextDouble(), 0.01 * c, rng, peals);

                double[] fork = inCloud[(int)(inCloud.Count * (0.3 + 0.5 * rng.NextDouble()))];
                double round2 = round + (rng.NextDouble() - 0.5) * 2.0, reach2 = reach * (0.3 + 0.4 * rng.NextDouble());
                var twig = new List<double[]>();
                Crooked(rng, fork, new[] { fork[0] + Math.Cos(round2) * reach2, fork[1] + (rng.NextDouble() - 0.5) * 500.0, fork[2] + Math.Sin(round2) * reach2 }, twig);
                Add(pieces, twig, 0.3, 0.02, rng, peals);
            }

            // When each piece is heard, and so how long the whole lasts.
            double first = double.MaxValue, last = 0.0, length = 0.0;
            foreach (Piece p in pieces)
            {
                double d = Math.Sqrt(Sq((p.X0 + p.X1) * 0.5) + Sq((p.Y0 + p.Y1) * 0.5) + Sq((p.Z0 + p.Z1) * 0.5));
                first = Math.Min(first, d / Sound + p.Later);
                last = Math.Max(last, d / Sound + p.Later);
                length += Math.Sqrt(Sq(p.X1 - p.X0) + Sq(p.Y1 - p.Y0) + Sq(p.Z1 - p.Z0));
            }

            // Too far off to be heard at all: then none of what follows is done. (Everything up to here is a few hundred
            // short lines laid out; everything after is some two dozen arrays of the whole length of the sound, filled
            // and filtered. It used to be done for every flash, and the result thrown away if it was too faint to play.)
            if (audible != null && !audible(first * Sound))
                return new Made { Samples = null, Delay = first, Note = pieces.Count + " pieces of channel; first heard after " + first.ToString("0.0") + " s; too faint to hear, so not made" };

            double seconds = Math.Min(last - first, 45.0) + 7.0;       // (and time for the tail to die away)
            int count = (int)(seconds * Rate);
            double begins = first - 0.02;

            // The ears: 17.5 cm apart for headphones. For loudspeakers, 70 cm: the two speakers then differ by more
            // than ears do, which is what gives width when each ear hears both speakers, but not by so much that the low notes of
            // one cancel the other's in the room.
            double width = Math.Min(Math.Max(tune.Width, 0.0), 2.0);
            double ear = (headphones ? 0.0875 : 0.35) * width;

            // Each band of distance has its own two pictures of the pulses, left and right; they are dulled apart and added.
            var band = new float[Bands][][];
            for (int b = 0; b < Bands; b++)
                band[b] = new[] { new float[count], new float[count] };

            foreach (Piece p in pieces)
            {
                double mx = (p.X0 + p.X1) * 0.5, my = (p.Y0 + p.Y1) * 0.5, mz = (p.Z0 + p.Z1) * 0.5;
                double sx = p.X1 - p.X0, sy = p.Y1 - p.Y0, sz = p.Z1 - p.Z0, run = Math.Sqrt(sx * sx + sy * sy + sz * sz);
                if (run < 1e-3)
                    continue;

                // How long this piece's pulse is: by how hard it was struck (a few milliseconds; the hardest the longest and lowest).
                // And by how near it is, if asked (`Crack`): close to a channel the pulse is still the sharp shock it began as, a
                // millisecond or two, and that is the tearing crack of a near strike; it lengthens and softens as it travels,
                // and from half a kilometre is the same low thump as any other.
                double near = Math.Sqrt(mx * mx + my * my + mz * mz);
                double lasts = (0.004 + 0.006 * rng.NextDouble()) * (0.7 + 0.6 * Math.Min(p.Gain, 1.5)) / (1.0 + 3.0 * Math.Max(tune.Crack, 0.0) * Math.Exp(-near / 600.0));
                // (The ground does not throw sound back like a mirror: it is rough, and each piece comes back a little late
                // by its own amount. As a mirror, the echo fell into step with the sound itself and slid against it as the
                // sound came down the channel: a sweeping, hollow note at the start that no thunder has.)
                double rough = 0.004 * rng.NextDouble();

                // Straight, and thrown back by the ground (as if from as far below the ground as it is above).
                for (int image = 0; image < 2; image++)
                {
                    double py = image == 0 ? my : -2.0 * eye - my;
                    double d = Math.Sqrt(mx * mx + py * py + mz * mz);
                    if (d < 1.0)
                        d = 1.0;

                    // A stretch lying across the line to the listener sends all of itself that way; one pointing at the
                    // listener, little.
                    double along = Math.Abs(sx * mx + (image == 0 ? sy : -sy) * py + sz * mz) / (run * d);
                    // (How much that counts goes with `Peals`: at nothing every piece sends alike.)
                    double square = 1.0 + Math.Min(peals * 2.0, 1.0) * (0.15 + 0.85 * Math.Pow(Math.Max(1.0 - along * along, 0.0), 0.5 + 0.5 * peals) - 1.0);
                    double loud = p.Gain * run * square / d * (image == 0 ? 1.0 : 0.3);

                    double step = Math.Log(Math.Min(Math.Max(d, BandNear), BandFar) / BandNear) / Math.Log(BandFar / BandNear) * (Bands - 1);
                    int b0 = Math.Min((int)step, Bands - 2);
                    double share = step - b0;

                    for (int side = 0; side < 2; side++)
                    {
                        double ex = side == 0 ? -ear : ear;
                        double de = Math.Sqrt(Sq(mx - ex) + py * py + mz * mz);
                        // (The nearer ear a little louder: the head is in the way of the other. A fifth at most; these are low notes.)
                        double heard = loud * (1.0 + (headphones ? 0.18 : 0.35) * width * (side == 0 ? -mx : mx) / d);
                        int at = (int)((de / Sound + p.Later + (image == 0 ? 0.0 : rough) - begins) * Rate);
                        int n = Math.Max((int)(lasts * Rate), 8);
                        if (at < 0 || at + n >= count)
                            continue;

                        float[] nearBand = band[b0][side], farBand = band[b0 + 1][side];
                        float a0 = (float)(heard * (1.0 - share)), a1 = (float)(heard * share);
                        for (int k = 0; k < n; k++)
                        {
                            float shape = 1f - 2f * k / (n - 1);       // the "N": up at once, down steadily through nothing, back at once
                            nearBand[at + k] += shape * a0;
                            farBand[at + k] += shape * a1;
                        }
                    }
                }
            }

            // The air's dulling, band by band. What air takes out goes with the square of the pitch and with the distance
            // (about five decibels at a thousand cycles over a kilometre, in ordinary damp air): so the pitch that is down
            // by half falls as the square root of the distance. A wall takes out more again.
            var both = new[] { new float[count], new float[count] };
            for (int b = 0; b < Bands; b++)
            {
                double d = BandNear * Math.Pow(BandFar / BandNear, b / (double)(Bands - 1));
                double pitch = Math.Min(Math.Sqrt(3.0 / (5e-9 * d)), 9000.0 + 5000.0 * Math.Min(Math.Max(tune.Crack, 0.0), 2.0));
                pitch = pitch / (1.0 + 9.0 * indoors);
                for (int side = 0; side < 2; side++)
                {
                    float[] x = band[b][side];
                    Dull(x, pitch);
                    Dull(x, pitch);
                    Dull(x, pitch * 1.5);
                    float[] sum = both[side];
                    for (int i = 0; i < count; i++)
                        sum[i] += x[i];
                }
            }

            // The tail: all of it scattered about by the air, the cloud and the country, arriving from everywhere a little
            // later and for some seconds. Each ear has its own, from the same sound, so the tail is different in the two
            // ears from one moment to the next: that is what has no direction and sounds wide.
            var tail = new[] { Scattered(both, 0, 1553, 1811, 2143, 2503), Scattered(both, 1, 1637, 1901, 2269, 2423) };
            for (int side = 0; side < 2; side++)
                for (int i = 0; i < count; i++)
                    both[side][i] += tail[side][i] * 0.45f;

            // Nothing below the lowest note a headphone can give is of use, and a steady push of the cone is harm: out with it.
            double peak = 0.0;
            for (int side = 0; side < 2; side++)
            {
                Rumble(both[side], 22.0);
                foreach (float v in both[side])
                    peak = Math.Max(peak, Math.Abs(v));
            }

            var samples = new float[count * 2];
            float scale = peak > 1e-9 ? (float)(0.9 / peak) : 0f;
            for (int i = 0; i < count; i++)
            {
                samples[i * 2] = both[0][i] * scale;
                samples[i * 2 + 1] = both[1][i] * scale;
            }

            string note = pieces.Count + " pieces of channel, " + (length / 1000.0).ToString("0.0") + " km in all; first heard after " + first.ToString("0.0") + " s, " + seconds.ToString("0.0")
                + " s long; loudness before it was brought up to full: " + peak.ToString("0.000");
            return new Made { Samples = samples, Delay = first, Note = note };
        }

        private static double Sq(double v)
        {
            return v * v;
        }

        // A crooked line from one place to another, in pieces a few metres long: the middle of each stretch is pushed aside by
        // a share of its length, and each half done again, down to pieces of about four metres. (Crooked at every size, as a
        // channel is: bends of a kilometre, of a hundred metres and of ten.)
        private static void Crooked(Random rng, double[] from, double[] to, List<double[]> into)
        {
            into.Add(from);
            Bend(rng, from, to, into);
        }

        private static void Bend(Random rng, double[] a, double[] b, List<double[]> into)
        {
            double dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2], run = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (run <= 4.0)
            {
                into.Add(b);
                return;
            }

            double push = run * 0.17;
            var mid = new[]
            {
                (a[0] + b[0]) * 0.5 + Bell(rng) * push,
                (a[1] + b[1]) * 0.5 + Bell(rng) * push * 0.6,
                (a[2] + b[2]) * 0.5 + Bell(rng) * push,
            };
            Bend(rng, a, mid, into);
            Bend(rng, mid, b, into);
        }

        private static double Bell(Random rng)
        {
            return (rng.NextDouble() + rng.NextDouble() + rng.NextDouble() - 1.5) * 1.15;
        }

        // A channel is not struck evenly along its length: stretches of a few hundred metres carry more of the current or
        // less, and are hotter or cooler for it. Each such stretch is a body of sound of its own, arriving in its own time:
        // a strong one far along the channel is a clap that swells up out of the rumble seconds after the first. `peals` is
        // how unlike one another the stretches are: at nothing all alike (one bang and a steady dying away, as far as the
        // channel's shape allows); at 1, some twice or three times the others; beyond, a few stretches carry nearly all of it.
        private static void Add(List<Piece> pieces, List<double[]> line, double gain, double later, Random rng, double peals)
        {
            double left = 0.0, stretch = 1.0;
            for (int i = 1; i < line.Count; i++)
            {
                double run = Math.Sqrt(Sq(line[i][0] - line[i - 1][0]) + Sq(line[i][1] - line[i - 1][1]) + Sq(line[i][2] - line[i - 1][2]));
                left -= run;
                if (left <= 0.0)
                {
                    left = 150.0 + 450.0 * rng.NextDouble();
                    stretch = Math.Exp(peals * 1.1 * Bell(rng));
                }

                pieces.Add(new Piece { X0 = line[i - 1][0], Y0 = line[i - 1][1], Z0 = line[i - 1][2], X1 = line[i][0], Y1 = line[i][1], Z1 = line[i][2], Gain = gain * stretch, Later = later });
            }
        }

        // The high notes taken out, above about `pitch` cycles a second.
        private static void Dull(float[] x, double pitch)
        {
            float k = (float)(1.0 - Math.Exp(-2.0 * Math.PI * pitch / Rate)), y = 0f;
            for (int i = 0; i < x.Length; i++)
            {
                y += (x[i] - y) * k;
                x[i] = y;
            }
        }

        // The very lowest taken out, below about `pitch` cycles a second.
        private static void Rumble(float[] x, double pitch)
        {
            float k = (float)(1.0 - Math.Exp(-2.0 * Math.PI * pitch / Rate)), y = 0f;
            for (int i = 0; i < x.Length; i++)
            {
                y += (x[i] - y) * k;
                x[i] -= y;
            }
        }

        // One ear's tail: the sound of both ears together, a little late, sent round four loops of different lengths that
        // feed one another and lose their high notes as they go. (The lengths are in samples and share no factor, so the
        // loops never fall into step.)
        private static float[] Scattered(float[][] both, int side, int l0, int l1, int l2, int l3)
        {
            int count = both[0].Length;
            var result = new float[count];
            int[] lengths = { l0 * 3, l1 * 3, l2 * 3, l3 * 3 };
            var loops = new float[4][];
            var at = new int[4];
            var soft = new float[4];
            for (int n = 0; n < 4; n++)
                loops[n] = new float[lengths[n]];

            const int late = Rate / 12;
            const float keeps = 0.86f, dulls = 0.06f;       // how much goes round again; how fast the loops lose their high notes
            for (int i = 0; i < count; i++)
            {
                int j = i - late - side * 311;
                float fed = j >= 0 ? (both[0][j] + both[1][j]) * 0.5f : 0f;
                float o0 = loops[0][at[0]], o1 = loops[1][at[1]], o2 = loops[2][at[2]], o3 = loops[3][at[3]];
                result[i] = (o0 - o1 + o2 - o3) * 0.5f;

                // (Each loop is fed by all four, turned about so that none of the sound is lost or gained in the turning.)
                float m0 = (o0 + o1 + o2 + o3) * 0.5f, m1 = (o0 - o1 + o2 - o3) * 0.5f, m2 = (o0 + o1 - o2 - o3) * 0.5f, m3 = (o0 - o1 - o2 + o3) * 0.5f;
                soft[0] += (m0 - soft[0]) * dulls; soft[1] += (m1 - soft[1]) * dulls; soft[2] += (m2 - soft[2]) * dulls; soft[3] += (m3 - soft[3]) * dulls;
                loops[0][at[0]] = fed + soft[0] * keeps;
                loops[1][at[1]] = fed + soft[1] * keeps;
                loops[2][at[2]] = fed + soft[2] * keeps;
                loops[3][at[3]] = fed + soft[3] * keeps;
                for (int n = 0; n < 4; n++)
                    at[n] = at[n] + 1 == lengths[n] ? 0 : at[n] + 1;
            }

            return result;
        }

        /// <summary>For listening to it outside the game: left and right by turns, as sixteen-bit sound.</summary>
        public static void WriteWav(string path, float[] samples)
        {
            using (var file = new BinaryWriter(File.Create(path)))
            {
                int bytes = samples.Length * 2;
                file.Write(new[] { 'R', 'I', 'F', 'F' });
                file.Write(36 + bytes);
                file.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
                file.Write(16);
                file.Write((short)1);
                file.Write((short)2);
                file.Write(Rate);
                file.Write(Rate * 4);
                file.Write((short)4);
                file.Write((short)16);
                file.Write(new[] { 'd', 'a', 't', 'a' });
                file.Write(bytes);
                foreach (float v in samples)
                    file.Write((short)(Math.Max(-1f, Math.Min(1f, v)) * 32767f));
            }
        }

        /// <summary>For a test: how alike the two ears are over the whole (1 the same, 0 nothing in common), and where the weight of the pitch lies in cycles a second.</summary>
        public static string Measure(float[] samples)
        {
            double ll = 0, rr = 0, lr = 0, crossings = 0;
            int count = samples.Length / 2;
            for (int i = 0; i < count; i++)
            {
                double l = samples[i * 2], r = samples[i * 2 + 1];
                ll += l * l; rr += r * r; lr += l * r;
                if (i > 0 && (samples[i * 2] >= 0f) != (samples[i * 2 - 2] >= 0f))
                    crossings++;
            }

            return "ears alike " + (lr / Math.Sqrt(Math.Max(ll * rr, 1e-20))).ToString("0.00") + ", about " + (crossings * 0.5 * Rate / Math.Max(count, 1)).ToString("0") + " Hz";
        }
    }
}
