using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MathHelper = VRageMath.MathHelper;
using Vector2 = VRageMath.Vector2;
using Vector3 = VRageMath.Vector3;
using Vector3D = VRageMath.Vector3D;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// Rain and snow seen falling close to the camera, made by the graphics card as things (Shaders\RainDrops.hlsl, where
    /// how it is arranged is told).
    ///
    /// They used to be searched for: every pixel of the screen went along its line of sight through the squares the rain
    /// was ruled into and looked in each for lines of drops, some hundreds of tries, whether or not there was a drop to be
    /// seen. That cost the same thirty frames a second however little rain there was, and no setting moved it. Now the
    /// card goes once over the field of drops round the camera, a brick of it at a time and only where it rains and is in
    /// sight, writes down the drops that are there, and draws those. So the cost goes by the drops that are seen.
    ///
    /// The field stands still and the camera goes through it: Move keeps where the camera is in it, in doubles, from its own
    /// steps and the one motion all drops share. The drops therefore know nothing of the player: fly past and they stay
    /// behind, fly with them and they hang in the air. What a drop looks like does go by the camera: it is seen drawn out
    /// along the way it goes past it in the time of one look.
    /// </summary>
    internal static unsafe class RainDrops
    {
        // (DROP_SIDE, DROP_HALF and DROP_LOT in the shader, and the struct Drop there.)
        private const int Levels = 12, Side = 33, Half = 16, DropBytes = 32;

        // The picture behind the drops made small, for what each drop shows of the world round it (PSDropWide), pixels.
        private const int WideX = 64, WideY = 36;

        /// <summary>The most drops that are ever drawn at once, and the most lots of places that are looked at for them.</summary>
        internal const int DropsMost = 1 << 21, LotsMost = 65535;

        // And the most of those so near that they are large enough to be looked at: they are kept apart and drawn last, so that no far speck is seen in front of them.
        private const int NearMost = 1 << 17;

        // Of the room for drops, what the rain out to `NearTo` and beyond it may take up; the rest is for the crowd close by that the setting for dense rain puts on top of it (CloseTo). So
        // however far that reaches, the far drops stay as they were. And how many places may be looked at for it: most of them, in the outer half, hold nothing.
        private const double RoomFar = 0.88 * (1 << 20), RoomClose = 0.88 * (DropsMost - (1 << 20)), PlacesClose = 5.5e6;
        private const double NearIs = 8.0;      // metres

        // How many drops there are to a cubic metre near the camera in the heaviest rain, for each one of the setting; how many times as many flakes; and how far out that
        // full number goes, metres: from there on there are fewer, by the square of the distance.
        internal const double Near = 5.85, NearTo = 5.0;
        private const double Flakier = 3.2;

        // The time of one look, seconds: a drop is seen drawn out over as far as it goes past the eye in it. (A flake is followed by the eye and looks less drawn out.)
        private const float Look = 0.033f, FlakeLook = 0.0167f;

        // However fast one flies, no drop and no flake is drawn out longer than this, metres (before the setting for their length). It is come near to little by little.
        private const float Longest = 1.8f, FlakeLongest = 0.9f;

        // How many times over the picture may be drawn upon by all the drops together, on the mean. That is what drawing them costs, and it goes up with every setting that makes
        // them more, longer, thicker or wider far off: past this there are fewer of them, and each shows the more.
        private const double LaysMost = 22.0;

        [StructLayout(LayoutKind.Sequential)]
        private struct Frame
        {
            public Vector4 Go, Long, Wide, Sway;
            public int Most, Lots, LevelCount, Pictures;
            public Vector4 Crowd, Fewer, Light, PowderGo;
            public fixed float PowderHere[Levels];
            public fixed int Brick[Levels * 4];
            public fixed float Here[Levels * 4];
            public fixed float Reach[Levels * 4];
            public Vector4 Gust, Wind, Past, Gust2;
        }

        /// <summary>The gust where each drop is (DropCarried in the shader): what is handed on for it.</summary>
        internal struct Carried
        {
            public float Wind;              // the steady wind they are carried by, m/s, as fast as they are drawn going (0: the gust at the camera is in `flow`, for all of them alike)
            public float Strength, Gain;    // how gusty it is, and how much stronger the short gusts are here (Gusts.Strength, WeatherState.WindGain)
            public Vector2 Way;             // which way it blows, east and north
            public float Over;              // how high the camera is over the ground, metres
        }

        private const float Tall = 6f;          // (DropTall in the shader)
        private const float Lives = 1.2f;       // how long a flake goes at the speed of its gust before it begins again, seconds
        private const float Furthest = 6f;      // how far a full gust sets a drop back, or a flake forward and back, at the most, metres. (The gusts are ten metres across: further, and drops from both sides of one would pile up in it.)
        private static Carried _carried;
        private static double _livesNow, _datum;
        private static bool _datumKnown;

        private static float LivesFor(in Carried by) => Math.Min(Lives, 2f * Furthest / Math.Max(by.Wind * by.Strength, 0.01f));

        /// <summary>What the drops are to look like and how many there are, for one frame: from the settings and the game, or made up for a picture outside it.</summary>
        internal struct Wanted
        {
            public float Many;              // how many, in the heaviest rain (the setting, eased)
            public float Flakes;            // how much of what falls is snow, 0 to 1
            public float Close;             // out to how far from the camera every drop is there, metres (the setting for dense rain; `NearTo` at the least)
            public float Crowd;             // and how many times as many there are out to there (1: no more than the setting for how many has it)
            public float Size, Shown, Grows, Far;   // how thick, how strongly they show, how wide far ones are drawn (1: about a pixel), how far off they are drawn, metres
            public float Length;            // how long a drop is drawn, as the setting has it
            public float FarLong;           // how long at the most one further off is drawn, as a share of how far a drop going by is really seen drawn out (0: as Length has it, however far off); and how much light it is given of its own (DropThere)
            public Vector2 Lens;            // the tangent of half the field of view each way
            public int Wide, Tall;          // the picture, pixels
            public Vector3 East, North, Up;
            public bool Pictures;           // the pictures of the cloud, the rain and the air on each line are to hand
            public bool Drips;              // there are drops from edges to be drawn besides (EdgeDrips.Lives)
            public bool ShelterView;        // every drop drawn, coloured by what keeps it off (WeatherState.ShelterView)
        }

        // ---- the field's motion -----------------------------------------------------------------------------------------

        // Powder shares horizontal advection, but integrates its own vertical phase.
        private static double _powderAt;
        private static float _powderDown;
        internal static double PowderStep(float cameraZ, float share, float down, float seconds)
            => (double)cameraZ * share + (double)down * seconds;

        private static Vector3D _at;        // where the camera is in the field, metres east, north and up of where it began
        private static Vector3 _flow;       // how fast the drops go, metres a second east, north and up; and the camera
        private static Vector3 _speed;
        private static Vector3 _felt;       // and how much of that the drops are let go past by (SlidesBy)
        private static double _swayOne, _swayTwo;
        private static bool _going;
        private static int _jumped;

        /// <summary>One frame on. `moved`: how far the camera has gone since the last, metres east, north and up; `flow`: how fast what falls goes, likewise, metres a second;
        /// `pace`: the setting for how fast the drops go, which `flow` has in it; `slides`: how much they slide as one moves, 1 as they should.</summary>
        internal static void Move(Vector3 moved, Vector3 flow, float seconds, float pace, float slides, float powderDown, in Carried by = default)
        {
            if (seconds <= 0f)
                return;
            // (How high the camera is over the ground jumps with every stone; the drops are set back by it, so it is taken over a second or two, but for the camera's own step.)
            _carried = by;
            _datum += moved.Z;
            _datum = _datumKnown && Math.Abs(by.Over - _datum) < 30.0 ? _datum + (by.Over - _datum) * (1.0 - Math.Exp(-seconds / 1.5)) : by.Over;
            _datumKnown = true;
            _livesNow = (_livesNow + seconds / LivesFor(by)) % 1.0;
            Passed += seconds;
            // (A gust leans the rain over in a second or so, not at once. The camera's own speed is taken over a twentieth of one: the game moves it sixty times a second,
            // and drawn more often than that it stands still on some frames and goes two steps' worth on others. It was a tenth: on a short step to the side the drops were off sideways while they were
            // still drawn upright, and seemed to slip.)
            _flow = _going ? _flow + (flow - _flow) * Math.Min(1f, seconds * 1.5f) : flow;
            Vector3 speed = moved / seconds;

            // (From one's own eyes to the view from behind, or into a cockpit, the camera jumps some metres in one frame, which is not a speed: the drops would be drawn out into long
            // lines for a moment. So a step some metres longer than the camera has been going is left out, unless the next two are as long as well: then that is how fast it goes now.)
            bool jumped = _going && moved.Length() > _speed.Length() * Math.Max(seconds, 1f / 30f) * 1.2f + 2f;
            _jumped = jumped ? _jumped + 1 : 0;
            if (_jumped >= 3)
                _speed = speed;
            else if (jumped)
                speed = _speed;
            _speed = _going ? _speed + (speed - _speed) * (1f - (float)Math.Exp(-seconds / 0.05f)) : speed;
            _going = true;
            float share = SlidesBy(_speed.Length(), pace, slides);
            _felt = _speed * share;
            _powderDown = powderDown;
            _powderAt += PowderStep(moved.Z, share, powderDown, seconds);
            _at += (Vector3D)moved * share - (Vector3D)_flow * seconds;
            double fell = -_flow.Z * seconds;
            _swayOne = (_swayOne + fell * 2.3) % (2.0 * Math.PI);
            _swayTwo = (_swayTwo + fell * 1.909) % (2.0 * Math.PI);
        }

        /// <summary>How much of the camera's own way the drops go past it by. Set to fall at half their speed, they are as drops seen in slow motion: one's own steps have to count for half as well, or a step to
        /// the side slants the rain twice as far as it ever would (the owner, 16 December: a small movement makes the rain close to the face slide about). On foot and hovering only: in flight it is the speed
        /// of the flight that is seen in them, all of it.</summary>
        internal static float SlidesBy(float speed, float pace, float slides)
        {
            float fast = MathHelper.Clamp((speed - 12f) / 28f, 0f, 1f);
            return MathHelper.Lerp(MathHelper.Clamp(pace, 0f, 1f) * Math.Max(slides, 0f), 1f, fast * fast * (3f - 2f * fast));
        }

        /// <summary>How fast the drops go through the world just now, metres a second east, north and up: what the blocks that keep them off are walked through by (Sky.NoteFalls).</summary>
        internal static Vector3 Flow => _flow;

        /// <summary>The same with the gust at the camera in it, which with the smallest gusts on is not in Flow (Carried): what the shelter, the drips and the splashes go by.</summary>
        internal static Vector3 Leans;

        /// <summary>How long the drops have been falling, seconds: it stands still when they do (the game paused).</summary>
        internal static double Passed { get; private set; }

        /// <summary>And how fast the camera goes, likewise.</summary>
        internal static Vector3 Speed => _speed;

        /// <summary>For pictures outside the game: the camera's place in the field, how fast it and the drops go.</summary>
        internal static void Put(Vector3D at, Vector3 flow, Vector3 speed)
        {
            _at = at;
            _powderAt = at.Z;
            _powderDown = -flow.Z * Resolved.Now.SnowDriftFall;
            _flow = flow;
            _speed = _felt = speed;
            _going = true;
            _carried = default;
        }

        /// <summary>And besides: the gusts, for how far through its time a flake is (0 to 1).</summary>
        internal static void PutGusts(in Carried by, double lives)
        {
            _carried = by;
            _datum = by.Over;
            _livesNow = lives - Math.Floor(lives);
        }

        /// <summary>One drop as the card has it, for the checks (Drop in the shader).</summary>
        internal struct One
        {
            public Vector3 At;
            public int Kind;                // the bits that stay with it: how big it is, which way it slides, whether it is a flake
            public float Faster;            // how much faster than the steady wind it goes
        }

        /// <summary>For the checks: all that were found on the last frame. (Waits for the card.)</summary>
        internal static One[] Told(Device device, DeviceContext context)
        {
            if (_counts == null)
                return new One[0];
            using (var count = new Buffer(device, new BufferDescription(16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            {
                context.CopyResource(_counts, count);
                SharpDX.DataBox box = context.MapSubresource(count, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                int far = Math.Min(((int*)box.DataPointer)[1], DropsMost), near = Math.Min(((int*)box.DataPointer)[2], NearMost);
                context.UnmapSubresource(count, 0);
                var all = new One[far + near];
                for (int part = 0; part < 2; part++)
                {
                    int many = part == 0 ? far : near;
                    if (many == 0)
                        continue;
                    using (var read = new Buffer(device, new BufferDescription(many * DropBytes, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
                    {
                        context.CopySubresourceRegion(part == 0 ? _drops : _dropsNear, 0, new ResourceRegion(0, 0, 0, many * DropBytes, 1, 1), read, 0);
                        box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        for (int n = 0; n < many; n++)
                        {
                            byte* one = (byte*)box.DataPointer + n * DropBytes;
                            all[(part == 0 ? 0 : far) + n] = new One { At = *(Vector3*)one, Kind = (int)(*(uint*)(one + 24) >> 16), Faster = Sky.HalfOf((ushort)*(uint*)(one + 28)) };
                        }

                        context.UnmapSubresource(read, 0);
                    }
                }

                return all;
            }
        }

        internal static void Carrying(out Vector4 gust, out Vector4 gust2) { gust = _last.Gust; gust2 = _last.Gust2; }

        // How far a drop, and a flake, going past at such a speed is seen drawn out in one look, metres. (A drop never less than a few centimetres, unless it hardly goes past at all.)
        internal static float DrawnOut(float speed, float setting)
        {
            float least = MathHelper.Clamp(speed * 0.5f, 0f, 1f);
            return MathHelper.Clamp(Math.Max(HeldBack(speed * Look, Longest), 0.15f * least) * setting, 0.05f * least, 5f);
        }

        /// <summary>How far a drop going past so fast is really seen drawn out in one look, metres.</summary>
        internal static float InOneLook(float speed) => HeldBack(speed * Look, Longest);

        /// <summary>The least half width anything falling is drawn with, for each metre it is off.</summary>
        internal static float LeastWide(in Wanted want) => Math.Max(2f * want.Lens.Y / Math.Max(want.Tall, 1), 0.0011f * want.Grows);

        private static float FlakeDrawnOut(float speed)
        {
            return HeldBack(speed * FlakeLook * MathHelper.Lerp(0.2f, 1f, MathHelper.Clamp((speed - 3f) / 17f, 0f, 1f)), FlakeLongest);
        }

        private static float HeldBack(float length, float most)
        {
            return most * (1f - (float)Math.Exp(-length / most));
        }

        // Drawn out longer than they are for somebody standing still, drops so many times the shorter then (`share`, up to 1) are fewer and fainter: the light of all of them together stays what it
        // was, for a drop's light is spread along the whole of its line. Most of that by their number, so that each line is still plain to see: all of them, each a little fainter, ran together into
        // an even blur with no drop in it. (Never under `least` of them, and none fainter than `faintest`, or nobody flying fast would see any.)
        private static void AtSpeed(float share, float least, float faintest, out float fewer, out float fainter)
        {
            fewer = Math.Max((float)Math.Pow(share, 0.7), least);
            fainter = MathHelper.Clamp(share / fewer, faintest, 1f);
        }

        // ---- what is handed to the card each frame --------------------------------------------------------------------------

        // Out to how far the full number of drops can be drawn and what is in view still fit in nine tenths of the buffer: NearTo, unless the settings ask for more than that.
        // (So the buffer is never full, and nothing has to be left out by chance from frame to frame: what gives way is the far drops, all of them a little.)
        private static double FullTo(double near, double far, double view)
        {
            double room = RoomFar;
            double low = 0.05, high = Math.Min(NearTo, far);
            Func<double, double> seen = d => view * near * (d * d * d / 3.0 + d * d * Math.Max(far * 0.92 - d, 0.0));
            if (seen(high) <= room)
                return high;
            for (int n = 0; n < 24; n++)
            {
                double mid = 0.5 * (low + high);
                if (seen(mid) > room)
                    high = mid;
                else
                    low = mid;
            }

            return low;
        }

        // How many drops one drop stands for at a distance, as the side of a square: 1 out to `close`, where every drop is there. From twice that on as if the full number had gone out to `full` and no
        // further, and between the two it goes over evenly. (With `close` at `full` it is one line all the way: the square of the distance.)
        private static double Stands(double d, double full, double close)
        {
            return d <= close ? 1.0 : d < 2.0 * close ? Math.Pow(d / close, Steep(full, close)) : d / full;
        }

        private static double Steep(double full, double close)
        {
            return Math.Log(2.0 * close / full, 2.0);
        }

        // Out to how far the full number is drawn when the setting asks for more of it than `full`: as far as asked, or as far as its own room goes.
        private static double CloseTo(double near, double full, double asked, double far, double view)
        {
            double high = Math.Min(asked, far * 0.45), low = full;
            if (high <= full * 1.001 || near <= 0.0)
                return full;
            Func<double, bool> fits = close =>
            {
                double more = 0.0, step = (2.0 * close - full) / 64.0;
                for (double d = full + 0.5 * step; d < 2.0 * close; d += step)
                {
                    double stands = Stands(d, full, close);
                    more += (1.0 / (stands * stands) - full * full / (d * d)) * d * d * step;
                }

                return view * near * more <= RoomClose && view * near * 8.0 * close * close * close / 3.0 <= PlacesClose;
            };
            if (fits(high))
                return high;
            for (int n = 0; n < 16; n++)
            {
                double mid = 0.5 * (low + high);
                if (fits(mid))
                    low = mid;
                else
                    high = mid;
            }

            return low;
        }

        // How much of the sphere round the eye is in the picture, as a solid angle (and a little over, for drops that reach into it from the sides).
        private static double InView(Vector2 lens)
        {
            return 4.0 * Math.Asin(Math.Min(lens.X * lens.Y / Math.Sqrt((1.0 + lens.X * lens.X) * (1.0 + lens.Y * lens.Y)), 1.0)) * 1.08;
        }

        // How much of a line of sight drops so many, so wide, so long and so strong cover between here and as far as they are drawn, one behind another: 1 is as much as there is of it.
        // And how many times over the picture is drawn upon for them (`lays`): by their strips whole, with the pixel more that the card goes over along their edges, and as long as a line that lies any way is seen on the mean.
        // (Added up in steps that grow with the distance; a drop's shape covers half of its strip.)
        private static double Covers(double near, double full, double fullNow, double close, double far, double own, double least, double pixel, double length, double longest, double shown, double stronger, out double lays)
        {
            double sum = 0.0, grows = 1.15;
            lays = 0.0;
            for (double d = 0.4; d < far; d *= grows)
            {
                double longer = Math.Max(Math.Min(least * d / own, longest / length), 1.0), stands = Math.Max(d / full, 1.0), there = Stands(d, fullNow, close), wide = Math.Max(own, least * d * Math.Pow(longer, -0.3)), shows = Math.Min(Math.Min(own / wide * stands * stands * stronger, 1.0) * 0.7 * shown, 1.0) / Math.Sqrt(longer);
                double fades = MathHelper.Clamp((float)((1.0 - d / far) / 0.22), 0f, 1f), each = near / (there * there) * d * (grows - 1.0), edge = pixel * d;
                double along = length * longer;      // (DropFar in the shader)
                sum += each * wide * (along + wide) * shows * fades;
                lays += each * (2.0 * wide + edge) * (0.8 * along + 2.0 * wide + edge);
            }

            return sum;
        }

        private static void Fill(ref Wanted want, out Frame frame)
        {
            frame = new Frame();
            float flakes = MathHelper.Clamp(want.Flakes, 0f, 1f), far = Math.Max(want.Far, 10f);
            double near = Math.Max(want.Many, 0f) * Near * (1.0 + (Flakier - 1.0) * flakes), view = InView(want.Lens), full = FullTo(near, far, view), fullNow = full, close = full;
            // (More of them close by, and further out: so many times as many, with the far ones as they were. Far off there are near * full * full to the square of the distance, so that stays what it is.)
            double crowd = MathHelper.Clamp(want.Crowd, 1f, 10f);
            if (crowd > 1.001 || want.Close > NearTo * 1.001)
            {
                near *= crowd;
                fullNow = full / Math.Sqrt(crowd);
                close = CloseTo(near, fullNow, Math.Max(want.Close, full), far, view);
            }

            // How a drop goes past the camera: its own way less the camera's.
            Vector3 past = _flow - _felt;
            float speed = past.Length();
            Vector3 go = speed > 0.02f ? (want.East * past.X + want.North * past.Y + want.Up * past.Z) / speed : want.Up;
            float still = _flow.Length(), drop = DrawnOut(speed, want.Length), dropStill = DrawnOut(still, want.Length), flake = FlakeDrawnOut(speed), flakeStill = FlakeDrawnOut(still);
            float dropWide = 0.0025f * want.Size, flakeWide = 0.009f * want.Size;
            frame.Go = new Vector4(go, (float)full);
            Vector3 powder = want.East * past.X + want.North * past.Y - want.Up * (_powderDown + _felt.Z);
            float powderSpeed = powder.Length();
            frame.PowderGo = new Vector4(powderSpeed > 0.02f ? powder / powderSpeed : Vector3.Zero,
                FlakeDrawnOut(powderSpeed));
            AtSpeed(Math.Min((dropStill + 2f * dropWide) / (drop + 2f * dropWide), 1f), 0.2f, 0.3f, out float fewer, out float fainter);
            AtSpeed(Math.Min((flakeStill + 2f * flakeWide) / (flake + 2f * flakeWide), 1f), 0.25f, 0.4f, out float fewerFlakes, out float fainterFlakes);
            // (A drop is made fainter for how fast it crosses the picture by itself, in the shader: against how long it is drawn for one standing still, and the share of them drawn for the speed.)
            frame.Long = new Vector4(drop, flake, dropStill, fainterFlakes);
            float longest = Math.Max(drop, HeldBack(speed * Look, Longest) * want.FarLong);
            frame.Light = new Vector4(fewer, 0.3f, longest, Math.Min(want.FarLong, 2f));
            // (The least half width: a whole pixel, so that the parts of a drop that fall in neighbouring pixels always come to as much, and it neither crawls nor sparkles as it goes by.)
            frame.Wide = new Vector4(dropWide, flakeWide, LeastWide(want), want.Shown);
            frame.Sway = new Vector4((float)_swayOne, (float)_swayTwo, 1f / Math.Max(want.Wide, 1), 1f / Math.Max(want.Tall, 1));
            if (_carried.Wind > 0.05f && _carried.Strength > 0.001f)
            {
                float down = Math.Max(-_flow.Z, 0.5f), blows = _carried.Wind * _carried.Strength, back = Math.Min(Tall / down, Furthest / blows), lives = LivesFor(_carried);
                frame.Gust = new Vector4(_carried.Wind, back, (float)_datum, blows * (flakes >= 1f ? 0.5f * lives : flakes <= 0f && Resolved.Now.SnowDrift <= 0f ? back : Math.Max(back, 0.5f * lives)));
                frame.Wind = new Vector4(_carried.Way.X, _carried.Way.Y, lives, (float)_livesNow);
                frame.Past = new Vector4(past, -(_powderDown + _felt.Z));
                frame.Gust2 = new Vector4(_carried.Gain, back * down / Tall, 0f, 0f);
            }
            frame.Most = DropsMost;
            frame.Lots = LotsMost;
            frame.Pictures = (want.Pictures ? 1 : 0) | (want.ShelterView ? 2 : 0);

            // (Drawn over too many times? Then fewer, and each the stronger for it.)
            double least = frame.Wide.Z, pixel = 2.0 * want.Lens.Y / Math.Max(want.Tall, 1), rain = near * (1.0 - flakes) * fewer, snow = near * flakes * fewerFlakes, stronger = 1.0;
            double covers = 0.0;
            for (int again = 0; again < 2; again++)
            {
                covers = Covers(rain, full, fullNow, close, far, dropWide, least, pixel, drop, longest, want.Shown * fainter, stronger, out double lays) + Covers(snow, full, fullNow, close, far, flakeWide, least, pixel, flake, flake, want.Shown * fainterFlakes, stronger, out double more);
                _lays = lays + more;
                double left = Math.Min(LaysMost / Math.Max(_lays, 1e-6), 1.0);
                if (left > 0.999)
                    break;
                rain *= left;
                snow *= left;
                fewer *= (float)left;
                fewerFlakes *= (float)left;
                stronger /= left;
            }

            frame.Fewer = new Vector4(fewer, fewerFlakes, (float)stronger, flakes <= 0f ? fewer : flakes >= 1f ? fewerFlakes : Math.Max(fewer, fewerFlakes));

            // (The near ones: out to eight metres, or as far as nine tenths of their own room goes.)
            double nearTo = Math.Min(NearIs, Math.Pow(3.0 * 0.88 * NearMost / Math.Max(view * near, 1e-6), 1.0 / 3.0));
            // (And how far a flake's line may lie across the way they all go: its own sliding from side to side is as fast as half its fall, and in a wind no two are carried quite alike. Beside the speed of a
            // gale or of a flight that comes to little: the flakes come at one as lines from ahead then, side by side.)
            float slides = MathHelper.Clamp((0.45f * Math.Abs(_flow.Z) + 0.1f * still) / Math.Max(speed, 0.1f), 0f, 0.45f);
            frame.Crowd = new Vector4((float)covers, (float)nearTo, NearMost, slides);

            // The levels. The smallest bricks are a half to a quarter of as far as the full number reaches (and half that size
            // again if there are drops enough to fill them: smaller bricks fit the view better, and fewer places are looked
            // at in vain). Each level's bricks are twice the last's, but none so large that the rain map's own coarse
            // places could miss what is in them.
            // (The first level holds all that is given up between `close` and twice that, the others what goes on further: with no dense rain asked for that is three in four, and a quarter of what is left each time.)
            double further = fullNow * fullNow / (close * close), steep = Steep(fullNow, close);
            double first = Math.Pow(2.0, Math.Floor(Math.Log(close / 2.0, 2.0)));
            if ((1.0 - 0.25 * further) * near * Math.Pow(first * 0.5, 3.0) >= 96.0)
                first *= 0.5;
            int levels = MathHelper.Clamp(1 + (int)Math.Ceiling(Math.Log(Math.Max(far / close, 1.0), 2.0)), 1, Levels);
            frame.LevelCount = _levelsNow = levels;
            for (int n = 0; n < levels; n++)
            {
                double gone = close * Math.Pow(2.0, n), reach = Math.Min(2.0 * gone, far);
                double side = first * Math.Pow(2.0, Math.Ceiling(Math.Log(reach / (2.0 * close), 2.0) - 1e-6));
                var brick = new Vector3D(Math.Floor(_at.X / side), Math.Floor(_at.Y / side), Math.Floor(_at.Z / side));
                frame.Brick[n * 4] = (int)(long)brick.X;
                frame.Brick[n * 4 + 1] = (int)(long)brick.Y;
                frame.Brick[n * 4 + 2] = (int)(long)brick.Z;
                double powderBrick = Math.Floor(_powderAt / side);
                frame.Brick[n * 4 + 3] = (int)(long)powderBrick;
                frame.PowderHere[n] = (float)(_powderAt - powderBrick * side);
                frame.Here[n * 4] = (float)(_at.X - brick.X * side);
                frame.Here[n * 4 + 1] = (float)(_at.Y - brick.Y * side);
                frame.Here[n * 4 + 2] = (float)(_at.Z - brick.Z * side);
                frame.Here[n * 4 + 3] = (float)side;
                frame.Reach[n * 4] = (float)gone;
                frame.Reach[n * 4 + 1] = (float)reach;
                frame.Reach[n * 4 + 2] = (float)((n == 0 ? 1.0 - 0.25 * further : 0.75 * further * Math.Pow(0.25, n)) * near * side * side * side);
                frame.Reach[n * 4 + 3] = (float)(n == 0 ? steep : 1.0);
            }
        }

        // ---- the card's side -----------------------------------------------------------------------------------------------

        private static Device _device;
        private static ComputeShader _bricks, _orders, _places;
        private static PixelShader _sky, _wide, _draw;
        private static VertexShader _strip;
        private static Buffer _frame, _counts, _told, _lots, _drops, _dropsNear;
        private static UnorderedAccessView _countsInto, _toldInto, _lotsInto, _dropsInto, _dropsNearInto;
        private static ShaderResourceView _lotsView, _dropsView, _dropsNearView;
        private static Texture2D _skyPicture;
        private static RenderTargetView _skyTarget;
        private static ShaderResourceView _skyView;
        private static Texture2D _widePicture;
        private static RenderTargetView _wideTarget;
        private static ShaderResourceView _wideView;
        private static BlendState _over;
        private static int _levelsNow;
        private static double _lays;
        private static Frame _last;
        private static long _idleSince, _particlesIdleSince;

        private static string After(string sky) => sky + "\n" + ShaderText.Get("RainDrops.hlsl");
        private static readonly string[] Names = { "PSDropSky:ps_5_0", "CSDropBricks:cs_5_0", "CSDropOrders:cs_5_0", "CSDropPlaces:cs_5_0", "VSDrop:vs_5_0", "PSDrop:ps_5_0", "PSDropWide:ps_5_0" };

        /// <summary>The shaders' text: the sky's own (of either weather), and the drops' after it. Put together once for each.</summary>
        private static readonly Dictionary<string, string> Texts = new Dictionary<string, string>();

        internal static string TextOf(string sky)
        {
            lock (Texts)
                return Texts.TryGetValue(sky, out string text) ? text : Texts[sky] = After(sky);
        }

        /// <summary>Adds these shaders to the list of those to be built, for one of the sky's texts.</summary>
        internal static void Shaders(string sky, List<string[]> into)
        {
            foreach (string one in Names)
            {
                string[] named = one.Split(':');
                into.Add(new[] { TextOf(sky), named[0], named[1] });
            }

            // (The sky's own corners, which the common light is drawn with: named with these so that the two are met by the card together, see ShaderBin.Meet.)
            into.Add(new[] { TextOf(sky), "VS", "vs_5_0" });
        }

        private static ShaderBin.Built Built(string sky, int which)
        {
            string[] named = Names[which].Split(':');
            return ShaderBin.Compile(TextOf(sky), named[0], named[1]);
        }

        /// <summary>Whether the shaders are on this card.</summary>
        internal static bool MadeFor(Device device) => _device != null && ReferenceEquals(_device, device) && _draw != null;

        /// <summary>Makes the shaders, from the text of the sky they go with.</summary>
        internal static void Create(Device device, string sky)
        {
            Release();
            _device = device;
            using (ShaderBin.Built light = Built(sky, 0))
            using (ShaderBin.Built bricks = Built(sky, 1))
            using (ShaderBin.Built orders = Built(sky, 2))
            using (ShaderBin.Built places = Built(sky, 3))
            using (ShaderBin.Built strip = Built(sky, 4))
            using (ShaderBin.Built draw = Built(sky, 5))
            using (ShaderBin.Built wide = Built(sky, 6))
            {
                _wide = new PixelShader(device, wide.Bytecode);
                _sky = new PixelShader(device, light.Bytecode);
                _bricks = new ComputeShader(device, bricks.Bytecode);
                _orders = new ComputeShader(device, orders.Bytecode);
                _places = new ComputeShader(device, places.Bytecode);
                _strip = new VertexShader(device, strip.Bytecode);
                _draw = new PixelShader(device, draw.Bytecode);
            }
        }

        // Shared lighting is also used by edge drips. They need none of the large rain particle buffers.
        private static void Make(Device device)
        {
            _frame = GpuMemory.Made(new Buffer(device, new BufferDescription(sizeof(Frame), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "RainDrops.frame");
            _skyPicture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = 16, Height = 17, ArraySize = 1, MipLevels = 1, Format = Format.R16G16B16A16_Float,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            }), "RainDrops.skyPicture");
            _skyTarget = new RenderTargetView(device, _skyPicture);
            _skyView = new ShaderResourceView(device, _skyPicture);
            _widePicture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = WideX, Height = WideY, ArraySize = 1, MipLevels = 1, Format = Format.R16G16B16A16_Float,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            }), "RainDrops.widePicture");
            _wideTarget = new RenderTargetView(device, _widePicture);
            _wideView = new ShaderResourceView(device, _widePicture);

            // Each drop is laid over the picture by how much it hides of it.
            BlendStateDescription blend = BlendStateDescription.Default();
            blend.RenderTarget[0] = new RenderTargetBlendDescription
            {
                IsBlendEnabled = true,
                SourceBlend = BlendOption.One,
                DestinationBlend = BlendOption.InverseSourceAlpha,
                BlendOperation = BlendOperation.Add,
                SourceAlphaBlend = BlendOption.Zero,
                DestinationAlphaBlend = BlendOption.One,
                AlphaBlendOperation = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue,
            };
            _over = new BlendState(device, blend);
        }

        // Made only when rain or snow is actually searched for: about 60 MiB at the maximum counts.
        private static void MakeParticles(Device device)
        {
            _counts = GpuMemory.Made(new Buffer(device, new BufferDescription(16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferAllowRawViews, 0)), "RainDrops.counts");
            _told = GpuMemory.Made(new Buffer(device, new BufferDescription(48, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferAllowRawViews | ResourceOptionFlags.DrawIndirectArguments, 0)), "RainDrops.told");
            _countsInto = new UnorderedAccessView(device, _counts, Raw(4));
            _toldInto = new UnorderedAccessView(device, _told, Raw(12));
            _lots = GpuMemory.Made(new Buffer(device, new BufferDescription(LotsMost * 8, ResourceUsage.Default, BindFlags.UnorderedAccess | BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 8)), "RainDrops.lots");
            _lotsInto = new UnorderedAccessView(device, _lots);
            _lotsView = new ShaderResourceView(device, _lots);
            _drops = GpuMemory.Made(new Buffer(device, new BufferDescription(DropsMost * DropBytes, ResourceUsage.Default, BindFlags.UnorderedAccess | BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, DropBytes)), "RainDrops.drops");
            _dropsInto = new UnorderedAccessView(device, _drops);
            _dropsView = new ShaderResourceView(device, _drops);
            _dropsNear = GpuMemory.Made(new Buffer(device, new BufferDescription(NearMost * DropBytes, ResourceUsage.Default, BindFlags.UnorderedAccess | BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, DropBytes)), "RainDrops.dropsNear");
            _dropsNearInto = new UnorderedAccessView(device, _dropsNear);
            _dropsNearView = new ShaderResourceView(device, _dropsNear);
        }

        private static UnorderedAccessViewDescription Raw(int words)
        {
            return new UnorderedAccessViewDescription
            {
                Format = Format.R32_Typeless,
                Dimension = UnorderedAccessViewDimension.Buffer,
                Buffer = new UnorderedAccessViewDescription.BufferResource { FirstElement = 0, ElementCount = words, Flags = UnorderedAccessViewBufferFlags.Raw },
            };
        }

        /// <summary>The frame's own constants put on the card, and the light that is the same for all the drops worked out, with everything the sky's own shaders read still in place.</summary>
        internal static void Begin(Device device, DeviceContext context, ref Wanted want)
        {
            if (_frame == null)
                Make(device);
            Fill(ref want, out Frame frame);
            _last = frame;
            context.UpdateSubresource(ref frame, _frame);
            context.OutputMerger.SetBlendState(null);
            context.OutputMerger.SetRenderTargets(_skyTarget);
            context.Rasterizer.SetViewport(0, 0, 16, 17);
            context.PixelShader.Set(_sky);
            context.Draw(3, 0);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
        }

        /// <summary>Whether the light that is the same for all of them has been drawn, on this frame or the one before it: for the haze of splashes, which comes before them (Spray.cs).</summary>
        internal static bool HasLight(Device device) => _skyView != null && _frame != null && MadeFor(device);

        /// <summary>The picture behind the drops made small, for the light each drop gathers from round it. `seen`: the copy of the finished picture. (The sky's corners are on the vertex stage, and its samplers on the pixel stage.)</summary>
        internal static void Gather(DeviceContext context, ShaderResourceView seen)
        {
            context.OutputMerger.SetRenderTargets(_wideTarget);
            context.Rasterizer.SetViewport(0, 0, WideX, WideY);
            context.PixelShader.SetShaderResource(13, seen);
            context.PixelShader.Set(_wide);
            context.Draw(3, 0);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
        }

        /// <summary>
        /// The drops found and lit. What the sky has for them (its constants, the maps of the rain, how far off things are, the game's shadow maps, the grids' maps,
        /// the air) is on the compute stage already: see Sky.DropsRun.
        /// </summary>
        internal static void Find(DeviceContext context)
        {
            if (_counts == null)
                MakeParticles(_device);
            ComputeShaderStage card = context.ComputeShader;
            context.ClearUnorderedAccessView(_countsInto, new SharpDX.Mathematics.Interop.RawInt4(0, 0, 0, 0));
            card.SetConstantBuffer(1, _frame);
            card.SetShaderResource(72, _skyView);
            card.SetShaderResource(74, _wideView);

            card.SetUnorderedAccessView(0, _countsInto);
            card.SetUnorderedAccessView(2, _lotsInto);
            card.Set(_bricks);
            context.Dispatch((Side * Side * Side + 63) / 64, _levelsNow, 1);
            card.SetUnorderedAccessView(2, null);

            card.SetUnorderedAccessView(1, _toldInto);
            card.Set(_orders);
            context.Dispatch(1, 1, 1);
            card.SetUnorderedAccessView(1, null);

            card.SetShaderResource(70, _lotsView);
            card.SetUnorderedAccessView(3, _dropsInto);
            card.SetUnorderedAccessView(4, _dropsNearInto);
            card.Set(_places);
            context.DispatchIndirect(_told, 0);
            card.SetUnorderedAccessView(3, null);
            card.SetUnorderedAccessView(4, null);
            card.SetShaderResource(70, null);

            card.SetUnorderedAccessView(1, _toldInto);
            card.Set(_orders);
            context.Dispatch(1, 1, 1);
            card.SetUnorderedAccessView(1, null);
            card.SetUnorderedAccessView(0, null);
            card.SetShaderResource(72, null);
            card.SetShaderResource(74, null);
            card.Set(null);
        }

        /// <summary>The drops drawn, over whatever picture is drawn into. (The sky's constants are on the vertex and pixel stages already, with the picture of how far off things are and the copy of the picture behind.)</summary>
        internal static void Draw(DeviceContext context)
        {
            context.OutputMerger.SetBlendState(_over);
            context.VertexShader.Set(_strip);
            context.VertexShader.SetConstantBuffer(1, _frame);
            context.VertexShader.SetShaderResource(71, _dropsView);
            context.VertexShader.SetShaderResource(72, _skyView);
            context.PixelShader.Set(_draw);
            context.PixelShader.SetConstantBuffer(1, _frame);
            context.DrawInstancedIndirect(_told, 16);
            context.VertexShader.SetShaderResource(71, _dropsNearView);
            context.DrawInstancedIndirect(_told, 32);
            context.VertexShader.SetShaderResource(71, null);
            context.VertexShader.SetShaderResource(72, null);
            context.OutputMerger.SetBlendState(null);
        }

        /// <summary>What the light of a drop goes by, on the compute stage for the drops from edges (EdgeDrips.Light), and off it again. After Begin and Gather.</summary>
        internal static void Lend(ComputeShaderStage card, bool on)
        {
            card.SetConstantBuffer(1, on ? _frame : null);
            card.SetShaderResource(72, on ? _skyView : null);
            card.SetShaderResource(74, on ? _wideView : null);
        }

        /// <summary>The drawing of a drop, with other strips than the rain's own.</summary>
        internal static void DrawWith(DeviceContext context, VertexShader strip, PixelShader draw = null)
        {
            context.OutputMerger.SetBlendState(_over);
            context.VertexShader.Set(strip);
            context.VertexShader.SetConstantBuffer(1, _frame);
            context.PixelShader.Set(draw ?? _draw);
            context.PixelShader.SetConstantBuffer(1, _frame);
        }

        /// <summary>For pictures outside the game: how the levels were set out on the last frame.</summary>
        internal static string Said()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} levels, the full number of drops out to {1:0.0} m, each drawn out to {2:0.00} m (a flake {3:0.00}), bricks from {4:0.##} m; they cover {5:0.00} of a line of sight, near ones out to {6:0.0} m; {7:0.00} of them drawn (flakes {8:0.00}), the picture drawn over {9:0.0} times", _levelsNow, _last.Go.W, _last.Long.X, _last.Long.Y, _last.Here[3], _last.Crowd.X, _last.Crowd.Y, _last.Fewer.X, _last.Fewer.Y, _lays);
        }

        /// <summary>For pictures outside the game: how many lots of places were looked at and how many drops drawn, of the last frame. (Waits for the card.)</summary>
        internal static int[] Counted(Device device, DeviceContext context)
        {
            if (_counts == null) return new int[3];      // a drips-only offline picture has no rain buffers
            using (var read = new Buffer(device, new BufferDescription(16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            {
                context.CopyResource(_counts, read);
                DataBox box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                int* counts = (int*)box.DataPointer;
                var said = new[] { counts[0], counts[1], counts[2] };
                context.UnmapSubresource(read, 0);
                return said;
            }
        }

        /// <summary>On the render thread, keep a ten-second reserve across short gaps in a shower. Shaders and
        /// field motion survive; the next rain recreates only its storage. Edge drips keep their shared lighting.</summary>
        internal static void TrimIdle(bool rain, bool drips, long now)
        {
            if (rain) _particlesIdleSince = 0;
            else if (_counts != null && IdleLongEnough(ref _particlesIdleSince, now)) ReleaseParticles();
            if (rain || drips) _idleSince = 0;
            else if (_frame != null && IdleLongEnough(ref _idleSince, now)) ReleaseStorage();
        }

        private static bool IdleLongEnough(ref long since, long now)
        {
            if (since == 0) since = now;
            return now - since >= 10L * System.Diagnostics.Stopwatch.Frequency;
        }

        private static void ReleaseStorage()
        {
            Drop(ref _over);
            Drop(ref _skyView); Drop(ref _skyTarget); Drop(ref _skyPicture);
            Drop(ref _wideView); Drop(ref _wideTarget); Drop(ref _widePicture);
            ReleaseParticles();
            Drop(ref _frame);
            _idleSince = 0;
        }

        private static void ReleaseParticles()
        {
            Drop(ref _dropsNearView); Drop(ref _dropsNearInto); Drop(ref _dropsNear);
            Drop(ref _dropsView); Drop(ref _dropsInto); Drop(ref _drops);
            Drop(ref _lotsView); Drop(ref _lotsInto); Drop(ref _lots);
            Drop(ref _toldInto); Drop(ref _told);
            Drop(ref _countsInto); Drop(ref _counts);
            Splashes.ReleaseStorage();
            _particlesIdleSince = 0;
        }

        /// <summary>Lets go of everything on the card. (Where the camera is in the field is kept.)</summary>
        internal static void Release()
        {
            ReleaseStorage();
            Drop(ref _wide); Drop(ref _draw); Drop(ref _strip); Drop(ref _places); Drop(ref _orders); Drop(ref _bricks); Drop(ref _sky);
            _device = null;
        }

        private static void Drop<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }
    }

    internal static unsafe partial class Sky
    {
        // Whether there are drops to be drawn on this frame, and their shaders to hand. (None where nothing falls anywhere near: nothing of all this is run then.)
        private static bool DropsWanted(Device device)
        {
            if (_falls.W <= 0.001f || Faults.Holds(Faults.Drops))
                return false;
            if (!RainDrops.MadeFor(device))
                DropsMake(device);
            return RainDrops.MadeFor(device);
        }

        // The drops of this frame of the game, over the finished picture: `_shownView` is the copy of it. `kept`: which of the kept pictures of the cloud, the rain and the air is this frame's, under 0 if there is none.
        private static void DropsFall(Device device, RenderTargetView target, ref Constants data, int width, int height, ShaderResourceView depth, ShaderResourceView maps, Buffer mapSettings, int kept, bool drips)
        {
            RainDrops.Wanted want = DropsNow(data, width, height, kept, drips);
            DropsTried(device, _context, target, ref want, depth, _shownView, maps, mapSettings, kept < 0 ? null : KeptLines(kept));
        }

        private static RainDrops.Wanted DropsNow(in Constants data, int width, int height, int kept, bool drips)
        {
            return new RainDrops.Wanted
            {
                Many = _falls.W,
                Flakes = _flakes,
                Size = data.Falls3.X,
                Shown = data.Falls3.Y,
                Grows = _fallsUp.W,
                Far = _fallsAt.W,
                Close = Materials.Seen(Resolved.Now, _flakes, m => m.Close),
                Crowd = Materials.Seen(Resolved.Now, _flakes, m => m.Crowd),
                Length = Resolved.Now.RainStreakLength,
                FarLong = Resolved.Now.DropsFarLong,
                Lens = new Vector2(data.Lens.X, data.Lens.Y),
                Wide = width,
                Tall = height,
                East = new Vector3(_fallsSide.X, _fallsSide.Y, _fallsSide.Z),
                North = new Vector3(_fallsNorth.X, _fallsNorth.Y, _fallsNorth.Z),
                Up = new Vector3(_fallsUp.X, _fallsUp.Y, _fallsUp.Z),
                Pictures = kept >= 0,
                Drips = drips,
            };
        }

        // An error in the drops stops the drops, and nothing else: the picture of the world is finished without them.
        private static void DropsTried(Device device, DeviceContext context, RenderTargetView target, ref RainDrops.Wanted want, ShaderResourceView depth, ShaderResourceView seen, ShaderResourceView maps, Buffer mapSettings, ShaderResourceView[] lines)
        {
            try
            {
                Faults.Trip(Faults.Drops);
                want.ShelterView |= WeatherState.ShelterView;   // (or asked for already: Sky.TestShelterView)
                DropsRun(device, context, target, ref want, depth, seen, maps, mapSettings, lines);
            }
            catch (Exception ex)
            {
                DropsStopped(ex);
            }
        }

        private static readonly ShaderResourceView[] LinesNow = new ShaderResourceView[5];

        // The kept pictures of the cloud, of the cloud in front of what is solid, of the air before it and beyond it, and of the rain: for how bright what is in front of the world is where a drop is seen.
        private static ShaderResourceView[] KeptLines(int kept)
        {
            LinesNow[0] = KeptView[kept];
            LinesNow[1] = KeptUpView[kept];
            LinesNow[2] = KeptAirView[kept];
            LinesNow[3] = KeptBehindView[kept];
            LinesNow[4] = KeptRainView[kept];
            return LinesNow;
        }

        // The falling drops, over the finished picture of the world. `seen`: a copy of that picture as it is without them, for them to bend; `maps`, `mapSettings`: the game's
        // shadow maps, if they are to hand. Everything the sky's own last pass reads is still on the pixel stage, and the sky's constants are this frame's.
        // Leaves the vertex shader of the sky's own passes in place behind it, and nothing of its own.
        private static void DropsRun(Device device, DeviceContext context, RenderTargetView target, ref RainDrops.Wanted want, ShaderResourceView depth, ShaderResourceView seen, ShaderResourceView maps, Buffer mapSettings, ShaderResourceView[] lines)
        {
            ComputeShaderStage card = context.ComputeShader;
            try
            {
                RainDrops.Begin(device, context, ref want);
                RainDrops.Gather(context, seen);

                card.SetConstantBuffer(0, _constants);
                card.SetSampler(0, _round);
                card.SetSampler(1, _exact);
                card.SetSampler(2, _tile);
                card.SetSampler(3, _smooth);
                card.SetShaderResource(1, depth);
                FallShadow.Bind(card);          // (what keeps them off, blocks and ground)
                RainDirections.Bind(card);
                card.SetShaderResource(15, _rainMapView);
                card.SetShaderResource(22, _rainMostView);
                for (int n = 0; n < 3; n++)
                    card.SetShaderResource(30 + n, AirSee(n));
                if (lines != null)
                {
                    card.SetShaderResource(5, lines[0]);
                    card.SetShaderResource(18, lines[1]);
                    card.SetShaderResource(19, lines[2]);
                    card.SetShaderResource(20, lines[3]);
                    card.SetShaderResource(25, lines[4]);
                }

                if (maps != null && mapSettings != null)
                {
                    card.SetConstantBuffer(4, mapSettings);
                    card.SetShaderResource(8, maps);
                }

                bool rain = want.Many > 0.001f, drips = want.Drips && DripsLight(context, want);
                if (rain)
                {
                    SplashesRun(device, context, target, want, depth);      // (first: drops that fall in front of them are drawn over them)
                    if (_splashesAlone > 0)
                        return;
                    RainDrops.Find(context);
                }

                context.OutputMerger.SetRenderTargets(target);
                context.Rasterizer.SetViewport(0, 0, want.Wide, want.Tall);
                context.VertexShader.SetConstantBuffer(0, _constants);
                context.PixelShader.SetShaderResource(1, depth);
                context.PixelShader.SetShaderResource(13, seen);
                if (rain)
                    RainDrops.Draw(context);
                if (drips)
                    EdgeDrips.Draw(context);
            }
            finally
            {
                foreach (int slot in DropSlots)
                    card.SetShaderResource(slot, null);
                for (int n = 0; n < 5; n++)
                    card.SetUnorderedAccessView(n, null);
                card.SetConstantBuffer(4, null);
                FallShadow.Unbind(card);
                RainDirections.Unbind(card);
                card.Set(null);
                context.PixelShader.SetShaderResource(13, null);
                context.VertexShader.Set(_vs);
                context.OutputMerger.SetBlendState(null);
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            }
        }

        // The drops' shaders, with the sky's. An error in them leaves the sky as it is, without drops.
        private static void DropsMake(Device device)
        {
            if (Faults.Holds(Faults.Drops))
                return;
            try
            {
                RainDrops.Create(device, GustText);
            }
            catch (Exception ex)
            {
                DropsStopped(ex);
            }
        }

        private static void DropsStopped(Exception ex)
        {
            string then = Faults.Stop(Faults.Drops, ex);
            Plugin.Log("The falling drops stopped (none are drawn meanwhile; all else goes on). " + then + " " + ex);
            RainDrops.Release();
        }

        private static readonly int[] DropSlots = { 1, 5, 8, 15, 18, 19, 20, 22, 25, 30, 31, 32, 70, 72, 74, 75 };
    }
}
