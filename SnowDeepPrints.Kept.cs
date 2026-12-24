using System;
using System.Threading;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static partial class SnowDeepPrints
    {
        internal const int Bins = 256, ListMost = 16384, KeptMost = 8192, BinMost = 24;
        internal const float Bin = 0.5f;
        internal const int Foot = 0, Wheel = 1, Pad = 2;

        /// <summary>One thing pressed into the snow. Kept in the world, so that it outlives the frame of measure.</summary>
        internal struct Kept
        {
            public Vector3D At;             // its middle
            public Vector3 Way;             // the way it points, length 1, in the world
            public float Long, Wide;        // half of each, metres
            public float Press;             // how far down at the most, metres
            public float Filled;            // how much had been filled in all by then (_filled)
            public int Kind;
        }

        // (Round and round: the oldest is forgotten for the newest. `_next` counts all there have ever been.)
        private static Kept[] _kept;
        private static long _next;
        private static int _many;
        private static bool _changed, _all;
        private static double _filled, _filledShown;    // metres that snow and wind have filled in since the start
        private static float _mostThen = -1f;
        private static int _sinceListed, _listed;
        private static Vector3 _listedFrom;
        private static int _listedLaid = -1;
        private static float _listedDial = -1f;

        /// <summary>Metres of new and blown snow that have filled whatever was pressed or empty, since the start.</summary>
        internal static double FilledNow => _filled;

        /// <summary>A new print; the answer is its number, for Keep.</summary>
        internal static long Press(in Kept one)
        {
            if (_kept == null)
                _kept = new Kept[KeptMost];
            long n = _next++;
            _kept[n % KeptMost] = one;
            _kept[n % KeptMost].Filled = (float)_filled;
            _many = Math.Min(_many + 1, KeptMost);
            _changed = true;
            Tell(one);
            return n;
        }

        /// <summary>The same print, longer than it was (a wheel that rolls on). False if it has been forgotten meanwhile.</summary>
        internal static bool Longer(long number, Vector3D at, Vector3 way, float half)
        {
            if (number < 0 || number >= _next || number < _next - _many)
                return false;
            ref Kept one = ref _kept[number % KeptMost];
            one.At = at;
            one.Way = way;
            one.Long = half;
            _changed = true;
            Tell(one);
            return true;
        }

        internal static void Forget()
        {
            _many = 0;
            _kept = null;
            _changed = true;
            _mostThen = -1f;
        }

        // How far from its outline a print still has its rim and its leaning wall: as the shader has it, for the coarsest cells that show it.
        private static float Rim(in Kept one) => 0.05f + 0.55f * Math.Min(one.Press, 0.4f) + (one.Kind == Foot ? 0.12f : 0.2f);

        private static void Tell(in Kept one)
        {
            SnowFrame frame = SnowDeep.Now;
            if (frame == null)
                return;
            Vector3 at = frame.In(one.At);
            Vector2 half = Half(frame.WayIn(one.Way), one);
            Say(new Vector2(at.X, at.Y) - half, new Vector2(at.X, at.Y) + half, one.Kind == Foot ? 4 : 5);
        }

        private static Vector2 Half(Vector3 way, in Kept one)
        {
            float x = Math.Abs(way.X), y = Math.Abs(way.Y), rim = Rim(one);
            return new Vector2(x * one.Long + y * one.Wide + rim, y * one.Long + x * one.Wide + rim);
        }

        // New snow and blown snow fill them: by as much as has fallen, and in a strong wind by a centimetre in two minutes.
        private static void Fill(SnowFrame frame)
        {
            float most = SnowDeepLies.Most;
            if (_mostThen >= 0f && most > _mostThen)
                _filled += Math.Min(most - _mostThen, 0.004f * Math.Max(frame.Seconds, 0.001f));       // (more than that is another place, not a fall)
            _mostThen = most;
            _filled += 0.00008 * _blows * _blows * frame.Seconds;
            if (_filled - _filledShown > 0.004)
            {
                _filledShown = _filled;
                _changed = _all = true;
            }
        }

        // Which squares of 4 m near by have prints in them. Those that have just come into the reach of the bins are told (their coarser heights were made while they had none), or all: every print is a little
        // shallower than it was.
        private static readonly bool[] Square = new bool[32 * 32];
        private static readonly Vector2I[] Told = new Vector2I[32 * 32];
        private static readonly Vector2I NotTold = new Vector2I(int.MinValue, 0);
        private static void Squares(SnowFrame frame, bool all)
        {
            Array.Clear(Square, 0, Square.Length);
            int x0 = (int)Math.Floor((frame.Eye.X - 56f) / 4f), y0 = (int)Math.Floor((frame.Eye.Y - 56f) / 4f);
            for (int n = 0; n < _many; n++)
            {
                ref Kept one = ref _kept[(_next - 1 - n) % KeptMost];
                if (one.Press - (_filled - one.Filled) < -0.01)
                    continue;
                Vector3 at = frame.In(one.At);
                int x = (int)Math.Floor(at.X / 4f) - x0, y = (int)Math.Floor(at.Y / 4f) - y0;
                if (x >= 0 && y >= 0 && x < 29 && y < 29)
                    Square[x + 32 * y] = true;
            }

            for (int k = 0; k < Told.Length; k++)
                if (Told[k].X < x0 || Told[k].Y < y0 || Told[k].X >= x0 + 29 || Told[k].Y >= y0 + 29)
                    Told[k] = NotTold;
            for (int k = 0; k < Square.Length; k++)
            {
                if (!Square[k])
                    continue;
                var at = new Vector2I(x0 + k % 32, y0 + k / 32);
                ref Vector2I told = ref Told[(at.X & 31) + 32 * (at.Y & 31)];
                if (!all && told == at)
                    continue;
                told = at;
                Say(new Vector2(at.X * 4f - 0.6f, at.Y * 4f - 0.6f), new Vector2(at.X * 4f + 4.6f, at.Y * 4f + 4.6f), 5);
            }
        }

        // ---- the list and the bins ---------------------------------------------------------------------------------

        /// <summary>What is handed to the drawing thread: made by the game's thread, which takes it back once a newer one has been taken.</summary>
        internal sealed class Sheet
        {
            public readonly uint[] InBins = new uint[Bins * Bins];
            public readonly Vector4[] List = new Vector4[ListMost * 2];
            public int Many, Laid;
        }

        private static Sheet _making, _ready;       // (exchanged: at most three there are, with the one the drawing thread holds)
        private static readonly ushort[] Count = new ushort[Bins * Bins];
        private static readonly int[] Starts = new int[Bins * Bins];

        // A print that is near, as the first look over them all found it.
        private struct Found
        {
            public int Of, X0, Y0, X1, Y1;
            public Vector3 At, Way;
            public float Press;
        }

        private static Found[] _found = new Found[256];

        // Made anew when something has been pressed or the camera has gone on, at most every third update.
        private static void Listed(SnowFrame frame)
        {
            _sinceListed++;
            if (_listedLaid != frame.Laid || (_listedFrom - frame.Eye).LengthSquared() > 1f || _listedDial != frame.Prints)
                _changed = true;
            if (!_changed || _sinceListed < 3 || _many == 0 && _ready == null && ListView == null)
                return;
            bool all = _all || _listedLaid != frame.Laid || _listedDial != frame.Prints;
            _changed = _all = false;
            _sinceListed = 0;
            _listedLaid = frame.Laid;
            _listedFrom = frame.Eye;
            _listedDial = frame.Prints;
            Sheet into = Interlocked.Exchange(ref _making, null) ?? new Sheet();
            _listed = List(into, frame);
            Sheet old = Interlocked.Exchange(ref _ready, into);
            if (old != null)
                _making = old;
            Squares(frame, all);
            Volatile.Write(ref _toldLaid, frame.Laid);
        }

        // A print and which bins it reaches into, in frame metres. False: too far off, or filled in.
        private static bool Near(in Kept one, SnowFrame frame, int bx, int by, out Vector3 at, out Vector3 way, out float press, out int x0, out int y0, out int x1, out int y1)
        {
            press = Math.Min(one.Press, 0.6f) * frame.Prints - (float)(_filled - one.Filled);
            at = way = Vector3.Zero;
            x0 = y0 = x1 = y1 = 0;
            if (press < 0.003f)
                return false;
            at = frame.In(one.At);
            // (The heights at which a boot is still seen end some 37 m away, those for a wheel with the bins.)
            float reach = one.Kind == Foot ? 38f : 61f;
            if (Math.Abs(at.X - frame.Eye.X) > reach || Math.Abs(at.Y - frame.Eye.Y) > reach || Math.Abs(at.Z) > 500f)
                return false;
            way = frame.WayIn(one.Way);
            Vector2 half = Half(way, one);
            x0 = Math.Max((int)Math.Floor((at.X - half.X) / Bin), bx);
            y0 = Math.Max((int)Math.Floor((at.Y - half.Y) / Bin), by);
            x1 = Math.Min((int)Math.Floor((at.X + half.X) / Bin), bx + Bins - 1);
            y1 = Math.Min((int)Math.Floor((at.Y + half.Y) / Bin), by + Bins - 1);
            return x0 <= x1 && y0 <= y1;
        }

        /// <summary>The prints near the camera into bins, the newest first where there are too many. How many there are.</summary>
        internal static int List(Sheet into, SnowFrame frame)
        {
            int bx = (int)Math.Floor(frame.Eye.X / Bin) - Bins / 2, by = (int)Math.Floor(frame.Eye.Y / Bin) - Bins / 2, near = 0, room = ListMost;
            Array.Clear(Count, 0, Count.Length);
            for (int n = 0; n < _many; n++)
            {
                int of = (int)((_next - 1 - n) % KeptMost);
                if (!Near(_kept[of], frame, bx, by, out Vector3 at, out Vector3 way, out float press, out int x0, out int y0, out int x1, out int y1))
                    continue;
                // (Too many: the oldest are left out.)
                room -= (x1 - x0 + 1) * (y1 - y0 + 1);
                if (room < 0)
                    break;
                if (near == _found.Length)
                    Array.Resize(ref _found, 2 * near);
                _found[near++] = new Found { Of = of, X0 = x0, Y0 = y0, X1 = x1, Y1 = y1, At = at, Way = way, Press = press };
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        ref ushort count = ref Count[(x & (Bins - 1)) + Bins * (y & (Bins - 1))];
                        if (count < BinMost)
                            count++;
                    }
            }

            int all = 0;
            for (int k = 0; k < Count.Length; k++)
            {
                int many = Math.Min((int)Count[k], ListMost - all);
                Starts[k] = all;
                into.InBins[k] = many == 0 ? 0u : (uint)all << 8 | (uint)many;
                Count[k] = (ushort)many;
                all += many;
            }

            into.Many = all;
            into.Laid = frame.Laid;
            for (int n = 0; n < near; n++)
            {
                ref Found it = ref _found[n];
                ref Kept one = ref _kept[it.Of];
                Vector3 at = it.At, way = it.Way;
                float flat = (float)Math.Sqrt(way.X * way.X + way.Y * way.Y), sharp = MathHelper.Clamp(1f - (float)(_filled - one.Filled) / 0.05f, 0f, 1f);
                if (flat < 0.01f)
                    continue;
                var where = new Vector4(at.X, at.Y, way.X / flat * one.Long, way.Y / flat * one.Long);
                var how = new Vector4(one.Wide, it.Press, one.Kind, sharp);
                for (int y = it.Y0; y <= it.Y1; y++)
                    for (int x = it.X0; x <= it.X1; x++)
                    {
                        int k = (x & (Bins - 1)) + Bins * (y & (Bins - 1));
                        if (Count[k] == 0)
                            continue;
                        Count[k]--;
                        int to = 2 * Starts[k]++;
                        into.List[to] = where;
                        into.List[to + 1] = how;
                    }
            }

            // (A bin whose last places nobody has taken, a print without a way: nothing in them.)
            for (int k = 0; k < Count.Length; k++)
                for (; Count[k] > 0; Count[k]--)
                    into.List[2 * Starts[k]] = into.List[2 * Starts[k]++ + 1] = Vector4.Zero;
            return near;
        }

        // ---- for the checks (SnowDeepPrintsCheck.cs) ---------------------------------------------------------------

        internal static bool Peek(int back, out Kept one)
        {
            one = back < _many ? _kept[(_next - 1 - back) % KeptMost] : default;
            return back < _many;
        }

        internal static void PutFilled(double more) => _filled += more;
        internal static void PutListed(SnowFrame frame) => Listed(frame);
        internal static void PutList(SnowFrame frame)
        {
            _changed = true;
            _sinceListed = 99;
            Listed(frame);
        }

        // Nothing of them in the next picture; PutList brings them back.
        internal static void Hide(SnowFrame frame)
        {
            int many = _many;
            _many = 0;
            PutList(frame);
            _many = many;
        }

        internal static void ReleaseForCheck() => Release();

        // ---- on the card -------------------------------------------------------------------------------------------

        private static Texture2D _bins;
        private static int _cardLaid = -1, _toldLaid = -1;      // the frame of measure of the list on the card, and of the last one whose places have been told to the drawing
        private static int _listWaits, _listLaid = -1;          // frames that have gone by without a list by the frame of measure there is now

        /// <summary>Whether the list on the card is by this frame of measure. (By another its prints would be pressed in at places that are none.)</summary>
        internal static bool ListOf(SnowFrame frame) => ListView != null && BinsView != null && (_bins == null || _cardLaid == frame.Laid);

        // The prints there are lie in the maps by the new frame of measure, and the heights under them have been told; or there are none; or the game's thread takes too long (it may be paused).
        private static bool ListReady => _listWaits == 0 || _listWaits > 60;

        private static void ListAwaited(SnowFrame frame)
        {
            if (_listLaid != frame.Laid)
            {
                _listLaid = frame.Laid;
                _listWaits = 1;
            }

            if (_many == 0 || _cardLaid == frame.Laid && Volatile.Read(ref _toldLaid) == frame.Laid)
                _listWaits = 0;
            else if (_listWaits > 0 && _listWaits <= 60)
                _listWaits++;
        }

        private static Buffer _list;

        internal static unsafe void HandList(Device device, DeviceContext context, SnowFrame frame)
        {
            Sheet now = Volatile.Read(ref _ready);
            if (now == null || now.Laid != frame.Laid)
                return;
            now = Interlocked.Exchange(ref _ready, null);
            if (now == null)
                return;
            if (_list == null)
            {
                _list = GpuMemory.Made(new Buffer(device, new BufferDescription(ListMost * 32, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 32)), "SnowDeepPrints.list");
                _bins = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = Bins, Height = Bins, ArraySize = 1, MipLevels = 1, Format = Format.R32_UInt, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                }), "SnowDeepPrints.bins");
                ListView = new ShaderResourceView(device, _list);
                BinsView = new ShaderResourceView(device, _bins);
            }

            OnCard(now.InBins);
            fixed (uint* bins = now.InBins)
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)bins, Bins * 4, 0), _bins, 0);
            if (now.Many > 0)
                fixed (Vector4* list = now.List)
                    context.UpdateSubresource(new SharpDX.DataBox((IntPtr)list, 0, 0), _list, 0, new ResourceRegion(0, 0, 0, now.Many * 32, 1, 1));
            _cardLaid = now.Laid;
            Interlocked.CompareExchange(ref _making, now, null);
        }

        private static void ReleaseList()
        {
            ListView?.Dispose();
            BinsView?.Dispose();
            _list?.Dispose();
            _bins?.Dispose();
            ListView = BinsView = null;
            _list = null;
            _bins = null;
            _making = _ready = null;
            _listedLaid = -1;       // (made and handed over anew when it comes back)
            _cardLaid = _toldLaid = _listLaid = -1;
            _listWaits = 0;
        }
    }
}
