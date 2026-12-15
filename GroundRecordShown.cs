using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;
using MathHelper = VRageMath.MathHelper;
using Vector3 = VRageMath.Vector3;

namespace WeatherSurfaces
{
    // The ground record as everybody else has it (GroundRecord.cs): a copy of the whole planet given out after every pass,
    // read at a place by one formula here and in the terrain's shader, and kept on the graphics card for that.
    internal static unsafe partial class GroundRecord
    {
        // ---- a moment of it, whole ---------------------------------------------------------------------------------

        /// <summary>
        /// The record at one moment: a byte each for wet, snow and dust to every cell (and one left over, always 255), row by
        /// row from the north pole. It is never changed while anyone can read it. Any thread; to be given back (Give) when done.
        /// </summary>
        internal sealed class Picture
        {
            public readonly byte[] Bytes = new byte[Cells * 4];
            public byte[] Coming;           // the same for what is coming down on each cell (rain, snow, dust), for the fault view that shows it; or null
            public bool HasComing;
            public long Key;                // the planet it is of
            public long Number;             // goes up by one with each
            internal int Holds;             // how many are reading it
        }

        private static readonly List<Picture> Pool = new List<Picture>();       // used again and again: half a megabyte each
        private const int PoolMost = 5;
        private static volatile Picture _shown;
        private static long _numbers;

        /// <summary>The record as it was last given out, held for reading, or null if there is none.</summary>
        internal static Picture Take()
        {
            while (true)
            {
                Picture now = _shown;
                if (now == null)
                    return null;
                Interlocked.Increment(ref now.Holds);
                // (Held only if it is still the one given out: otherwise it may be being written over by now.)
                if (ReferenceEquals(now, _shown))
                    return now;
                Interlocked.Decrement(ref now.Holds);
            }
        }

        internal static void Give(Picture held)
        {
            if (held != null)
                Interlocked.Decrement(ref held.Holds);
        }

        /// <summary>The deepest of anything lying anywhere that can be seen from where the camera is, 0 to 1. The terrain's shader does nothing while it is 0.</summary>
        public static float InSight;

        /// <summary>Where the camera is: how wet the ground is, how much snow and how much dust lies on it (0 to 1), and the bearing that snow came from, degrees from north.</summary>
        public static float HereWet, HereSnow, HereDust, HereSnowFrom;

        /// <summary>What was coming down on the ground where the camera is when it was last looked at (0 to 1 each), and how warm that ground was.</summary>
        private static Weather _hereComes;

        /// <summary>How long a pass takes, milliseconds; and how much of the planet's ground has snow on it, is wet, and is dusty, 0 to 1.</summary>
        public static double Milliseconds;
        public static float Snowy, Wetted, Dusty;

        // The last part of a pass: the store as it now stands is copied out and given out.
        internal static void Show(Ask ask, int generation)
        {
            Picture into = Spare();
            if (into == null)
                return;     // (everybody is still reading the last ones: the next pass shows it)

            Store store = ask.Store;
            Ways(0f, 0f, LonCos, LonSin, LatCos, LatSin);

            // How far round the planet the camera can see ground: to its horizon, and beyond that the mountains that stand over
            // it. (And a cell more. From far out it comes to the half of the planet that is turned this way.)
            double low = Math.Max(ask.LowRadius, 1f), sight = Math.Acos(Math.Min(low / Math.Max(ask.Far, low), 1.0)) + Math.Acos(Math.Min(low / Math.Max(ask.MaxRadius, low), 1.0)) + Math.PI / Tall * 1.5;
            float seen = (float)Math.Cos(Math.Min(sight, Math.PI)), inSight = 0f, snowy = 0f, wetted = 0f, dusty = 0f, whole = 0f;
            Vector3 camera = ask.Camera;
            fixed (byte* bytes = into.Bytes)
            {
                for (int y = 0; y < Tall; y++)
                {
                    float up = LatSin[y] * camera.Y, level = LatCos[y];
                    whole += level * Wide;
                    for (int x = 0, at = y * Wide; x < Wide; x++, at++)
                    {
                        float wet = store.Wet[at], snow = store.Snow[at], dust = store.Dust[at], most = Math.Max(wet, Math.Max(snow, dust));
                        *(uint*)(bytes + at * 4) = 0xFF000000u | (uint)(wet * 255f + 0.5f) | (uint)(snow * 255f + 0.5f) << 8 | (uint)(dust * 255f + 0.5f) << 16;
                        if (most <= 0f)
                            continue;
                        if (most > inSight && up + level * (LonCos[x] * camera.X + LonSin[x] * camera.Z) > seen)
                            inSight = most;
                        snowy += snow > 0.05f ? level : 0f;
                        wetted += wet > 0.05f ? level : 0f;
                        dusty += dust > 0.05f ? level : 0f;
                    }
                }
            }

            Looks looks = _looks;
            bool looked = looks != null && looks.Key == store.Key && looks.Round > 0;
            into.HasComing = ask.Coming && looked;
            if (into.HasComing)
            {
                byte[] coming = into.Coming ?? (into.Coming = new byte[Cells * 4]);
                for (int at = 0; at < Cells; at++)
                {
                    coming[at * 4] = (byte)(MathHelper.Clamp(looks.Rain[at], 0f, 1f) * 255f + 0.5f);
                    coming[at * 4 + 1] = (byte)(MathHelper.Clamp(looks.Snow[at], 0f, 1f) * 255f + 0.5f);
                    coming[at * 4 + 2] = (byte)(MathHelper.Clamp(looks.Dust[at], 0f, 1f) * 255f + 0.5f);
                    coming[at * 4 + 3] = 255;
                }
            }

            into.Key = store.Key;
            lock (Pool)
            {
                if (_generation != generation)
                    return;
                into.Number = ++_numbers;
                _shown = into;
            }

            InSight = inSight;
            Snowy = snowy / whole;
            Wetted = wetted / whole;
            Dusty = dusty / whole;
            Lying here = At(into, camera);
            HereWet = here.Wet;
            HereSnow = here.Snow;
            HereDust = here.Dust;
            Around(camera, out int cx, out int cy, out _, out _);
            int under = (cx & (Wide - 1)) + Math.Min(cy, Tall - 1) * Wide;
            HereSnowFrom = (MathHelper.ToDegrees((float)Math.Atan2(store.FromE[under], store.FromN[under])) + 540f) % 360f;       // (the way it came from: against the wind)
            _hereComes = looked ? new Weather { Rain = looks.Rain[under], Snow = looks.Snow[under], Dust = looks.Dust[under], Warmth = looks.Warmth[under], Dries = looks.Dries[under], Blows = looks.Blows[under] } : default;
        }

        // One to be written over: not the one that is given out, and not one that somebody is still reading.
        private static Picture Spare()
        {
            lock (Pool)
            {
                foreach (Picture one in Pool)
                    if (!ReferenceEquals(one, _shown) && Volatile.Read(ref one.Holds) == 0)
                        return one;
                if (Pool.Count >= PoolMost)
                    return null;
                var made = new Picture();
                Pool.Add(made);
                return made;
            }
        }

        // ---- at a place --------------------------------------------------------------------------------------------
        //
        // The shader reads the record at each piece of ground by the same formula (WS_RecordAt in Shaders\Overlay.hlsli: keep
        // them alike; tools\ground-check.ps1 sets one against the other at thousands of places). A place is a direction from the
        // planet's middle, and the latitude comes of two sides and not of one (asin), which near a pole would be kilometres out.
        //
        // What is read is between the nine cells nearest, each counting for more the nearer it is, along the curve that three
        // evenly spread weights make (a quadratic B-spline). It has no corner and no crease anywhere, so the cells do not show in
        // what is drawn from it; the four nearest alone leave the outline of every cell to be seen on a hillside. Across a pole
        // the next row is the same row on the far side.

        private static void Around(Vector3 way, out int x, out int y, out float across, out float down)
        {
            double u = (Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5) * Wide;
            double v = (0.5 - Math.Atan2(way.Y, Math.Sqrt((double)way.X * way.X + (double)way.Z * way.Z)) / Math.PI) * Tall;
            x = (int)Math.Floor(u);
            y = (int)Math.Floor(v);
            across = (float)(u - x);
            down = (float)(v - y);
        }

        // How much the cell before, the cell itself and the cell after count for, at so far through the cell (0 to 1).
        private static Vector3 Three(float part)
        {
            return new Vector3(0.5f * (1f - part) * (1f - part), 0.75f - (part - 0.5f) * (part - 0.5f), 0.5f * part * part);
        }

        /// <summary>What lies on the ground in a direction from the planet's middle (the world's axes; any length). Any thread. Nothing where there is no record.</summary>
        public static Lying At(Vector3 way)
        {
            Picture now = Take();
            if (now == null)
                return default;
            try
            {
                return At(now, way);
            }
            finally
            {
                Give(now);
            }
        }

        /// <summary>The same from one moment of it, for many places together (Take, and Give when done).</summary>
        internal static Lying At(Picture from, Vector3 way)
        {
            Around(way, out int x, out int y, out float across, out float down);
            Vector3 columns = Three(across), rows = Three(down);
            Vector3 sum = Vector3.Zero;
            fixed (byte* bytes = from.Bytes)
            {
                for (int j = 0; j < 3; j++)
                {
                    int row = y + j - 1, over = 0;
                    if (row < 0)
                    {
                        row = -1 - row;
                        over = Wide / 2;
                    }
                    else if (row >= Tall)
                    {
                        row = 2 * Tall - 1 - row;
                        over = Wide / 2;
                    }

                    for (int i = 0; i < 3; i++)
                    {
                        byte* cell = bytes + (((x + i - 1 + over + Wide) & (Wide - 1)) + row * Wide) * 4;
                        sum += new Vector3(cell[0], cell[1], cell[2]) * (columns.GetDim(i) * rows.GetDim(j) / 255f);
                    }
                }
            }

            return new Lying { Wet = sum.X, Snow = sum.Y, Dust = sum.Z };
        }

        /// <summary>
        /// For the sky's own map of the ground, which the blown snow is drawn from (the third lot of its bytes: WeatherMap.Fill):
        /// how much snow lies in each cell, and how wet it is, into the second and third byte of every four from `start` on.
        /// Nothing where there is no record of this planet.
        /// </summary>
        internal static void GiveSky(byte[] into, int start, long key)
        {
            Picture now = Take();
            try
            {
                bool known = now != null && (now.Key == key || key == 0L);
                for (int at = 0; at < Cells; at++)
                {
                    into[start + at * 4 + 1] = known ? now.Bytes[at * 4 + 1] : (byte)0;
                    into[start + at * 4 + 2] = known ? now.Bytes[at * 4] : (byte)0;
                }
            }
            finally
            {
                Give(now);
            }
        }

        // ---- on the graphics card (the drawing thread) -------------------------------------------------------------

        private static Device _device;
        private static Texture2D _texture, _comingTexture;
        private static ShaderResourceView _view, _comingView;
        private static long _sent, _sentKey;
        private static Vector3D _lastCentre;
        private static float _lastReach;

        /// <summary>The record on the graphics card (red wet, green snow, blue dust), and what is coming down, for the fault view that shows it. Null until there is one.</summary>
        internal static ShaderResourceView View => _view;
        internal static ShaderResourceView ComingView => WeatherState.GroundView == 5 ? _comingView : null;
        internal static ShaderResourceView ComingKept => _comingView;       // (for the check outside the game)

        /// <summary>Whether the record on the card is of the ground that is being drawn. (From so far out that the planet's weather is let go, it is still that of the last planet.)</summary>
        internal static bool Drawn
        {
            get
            {
                PlanetFacts sky = Planets.Now.Sky;
                return _sent > 0 && _shown != null && (sky == null || sky.Key == _sentKey);
            }
        }

        /// <summary>Once a frame, before anything is drawn: the newest of it is sent to the card, if it is not there yet.</summary>
        internal static void Send(Device device)
        {
            if (!ReferenceEquals(device, _device))
                Release();

            Picture now = Take();
            if (now == null)
                return;
            try
            {
                if (now.Number == _sent)
                    return;
                if (_texture == null)
                {
                    _device = device;
                    _texture = Make(device, out _view);
                }

                fixed (byte* bytes = now.Bytes)
                    device.ImmediateContext.UpdateSubresource(new DataBox((IntPtr)bytes, Wide * 4, 0), _texture, 0);
                if (now.HasComing)
                {
                    if (_comingTexture == null)
                        _comingTexture = Make(device, out _comingView);
                    fixed (byte* bytes = now.Coming)
                        device.ImmediateContext.UpdateSubresource(new DataBox((IntPtr)bytes, Wide * 4, 0), _comingTexture, 0);
                }

                _sent = now.Number;
                _sentKey = now.Key;
            }
            finally
            {
                Give(now);
            }
        }

        internal static Texture2D Make(Device device, out ShaderResourceView view)
        {
            var made = new Texture2D(device, new Texture2DDescription
            {
                Width = Wide, Height = Tall, ArraySize = 1, MipLevels = 1, Format = Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            });
            view = new ShaderResourceView(device, made);
            return made;
        }

        /// <summary>
        /// Which planet's ground is painted, where none is given out: a planet left so far behind that its weather has been let
        /// go (Planets.HoldRadii) is still to be seen, and goes on being drawn with what lies on it, as it was when last known.
        /// (While a planet's weather is held, a reach of nothing is the answer: the camera is at a moon without air that stands
        /// in that planet's reach, and would be painted with its snow. Planets.Terrain.)
        /// </summary>
        internal static void Place(ref Vector3D centre, ref float reach)
        {
            if (reach > 0f || Planets.Now.Sky != null || _lastReach <= 0f || !Drawn)
                return;
            centre = _lastCentre;
            reach = _lastReach;
        }

        /// <summary>On unload, once nothing draws with it any more.</summary>
        internal static void Release()
        {
            ShaderResourceView view = _view, comingView = _comingView;
            Texture2D texture = _texture, coming = _comingTexture;
            _view = _comingView = null;
            _texture = _comingTexture = null;
            _device = null;
            _sent = 0;
            // (Direct3D keeps its own reference to anything still bound, so letting go here is safe.)
            try { view?.Dispose(); } catch { }
            try { comingView?.Dispose(); } catch { }
            try { texture?.Dispose(); } catch { }
            try { coming?.Dispose(); } catch { }
        }

        // ---- in words ----------------------------------------------------------------------------------------------

        private static string Number(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        private static string Percent(float v) => (100f * v).ToString("0", CultureInfo.InvariantCulture) + "%";

        /// <summary>For the menu: what lies on the ground where the camera is. (At a body without air nothing: what is kept is the planet's, far below it.)</summary>
        public static string SaysHere()
        {
            if (Planets.Now.Bare != null)
                return "Lying on the ground here: nothing. " + Planets.NoAirSays();
            if (_shown == null)
                return "Lying on the ground here: nothing is known yet.";
            return "Lying on the ground here: snow " + Number(HereSnow) + (HereSnow > 0.01f ? " (it came from " + HereSnowFrom.ToString("0", CultureInfo.InvariantCulture) + " degrees)" : string.Empty)
                + ", wet " + Number(HereWet) + ", dust " + Number(HereDust) + ".";
        }

        /// <summary>For the ground fault view: how the record stands, the planet over, and what goes into it here.</summary>
        public static string Says()
        {
            var c = CultureInfo.InvariantCulture;
            if (Faults.GroundRecord.Stopped)
                return "Ground record: " + Faults.Says(Faults.GroundRecord);
            if (_shown == null)
                return "Ground record: none yet" + (Planets.Now.Sky == null ? " (no planet with air is near)." : ".");

            Weather comes = _hereComes;
            PlanetFrame frame = Planets.Now;
            float cell = (frame.Sky != null ? frame.Sky.MaxRadius : _lastReach / 1.02f) * MathHelper.Pi / Tall;
            return "Ground record: " + Wide + " by " + Tall + " cells, " + cell.ToString("0", c) + " m from north to south each. Snow lies on " + Percent(Snowy) + " of the planet, "
                + Percent(Wetted) + " of it is wet, " + Percent(Dusty) + " dusty; the deepest in sight from here " + Number(InSight) + ". " + SaysHere()
                + (frame.Bare != null ? string.Empty
                    : " Coming down on it: rain " + Number(comes.Rain) + ", snow " + Number(comes.Snow) + ", dust " + Number(comes.Dust) + "; the ground at " + comes.Warmth.ToString("0.0", c)
                        + " degrees, soaked ground dries in " + (comes.Dries / 60f).ToString("0", c) + " min.")
                + " A pass takes " + Milliseconds.ToString("0.0", c) + " ms, twice a second, on a thread of its own.";
        }
    }
}
