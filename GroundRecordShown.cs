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
        /// The record at one moment: four numbers of two bytes to every cell, row by row from the north pole (PutCell): how wet it is;
        /// how much snow; the foot of the snow and how dusty, in one; and the snow's line.
        /// (Wet keeps both bytes: light rain is drawn from fine steps of it, and the owner judged that look as it is.) It is never changed
        /// while anyone can read it. Any thread; to be given back (Give) when done.
        /// </summary>
        internal sealed class Picture
        {
            public readonly ushort[] Lies = new ushort[Cells * 4];
            public readonly float[] LooseSnow = new float[Cells];       // CPU only, separate from the terrain texture
            public Heights By;              // what its heights are told by
            public ushort[] Coming;         // what is coming down on each cell in the same form, rain as wet and snow as snow at every height, for the fault view that shows it; or null
            public bool HasComing;
            public bool HasLooseSnow;       // in sight on the planet, or in the squares near the camera
            public readonly Shown[] Squares = new Shown[NearMost];     // the finer levels round the camera, the coarsest first,
            public int Near;                // and how many of them there are
            public double CameraU, CameraV; // where the camera was, in the planet's cells: what is read of those fades out with how far off it is
            public long Key;                // the planet it is of
            public long Number;             // goes up by one with each
            internal int Holds;             // how many are reading it
        }

        /// <summary>One of the finer squares at that moment: its cells like the planet's, each in the place it has in the square (Square.At), and where the square lay. (What is coming down on them is in the same form: rain as wet, snow as snow.)</summary>
        internal sealed class Shown
        {
            public int X, Y, Times;
            public readonly ushort[] Lies = new ushort[Square.Held * 4];
            public readonly float[] LooseSnow = new float[Square.Held];
            public ushort[] Coming;
        }

        /// <summary>
        /// How heights are written in a picture: by 65,535 even steps from a little under the lowest ground the planet can have to a little over the
        /// highest (some ten centimetres each on a 60 km planet). A foot or a line that is out of all ground is at the one end or the other.
        /// </summary>
        internal struct Heights
        {
            public float LowRadius;         // metres: the radius of the low ground, which heights are measured from;
            public float Radius;            // the planet's average radius, which the game flattens far ground towards;
            public float From, Span;        // the height where the steps begin, and from there to where they end;
            public float Edge;              // and over how much height the edges of the snow are spread (SnowAt)

            public Heights(float lowRadius, float radius, float minRadius, float maxRadius, float degree)
            {
                LowRadius = lowRadius;
                Radius = radius;
                Edge = Math.Max(GroundRecord.Edge * degree, 0.01f);
                From = Math.Min(minRadius - lowRadius, 0f) - 3f * Edge;
                Span = Math.Max(maxRadius - lowRadius, 0f) + 3f * Edge - From;
            }

            public ushort Number(float height) => (ushort)(MathHelper.Clamp((height - From) / Span, 0f, 1f) * 65535f + 0.5f);

            /// <summary>A height as the part of the way, 0 to 1: never so near to an end that a foot or a line there were to be seen.</summary>
            public float Part(float height) => MathHelper.Clamp((height - From) / Span, Edge / Span, 1f - Edge / Span);
        }

        // One cell of it: wet, snow, the snow's foot in the upper half of the third number and dust in the lower, and the snow's line.
        // (The foot to a 255th of the heights: it only says where the snow of a cell that is partly covered begins.)
        private static void PutCell(ushort* cell, float wet, float snow, float dust, ushort foot, ushort line)
        {
            cell[0] = (ushort)(wet * 65535f + 0.5f);
            cell[1] = (ushort)(snow * 65535f + 0.5f);
            cell[2] = (ushort)((uint)(foot + 128) / 257u << 8 | (uint)(dust * 255f + 0.5f));
            cell[3] = line;
        }

        internal static float WetOf(ushort[] cells, int at) => cells[at] / 65535f;
        internal static float DustOf(ushort[] cells, int at) => (cells[at + 2] & 255) / 255f;

        // And read again: wet, snow and dust at a height (`part`, as Heights.Part has it; less than nothing: at the cell's own height), by so much of `into`. The shader does the same: WS_CellAt.
        private static void AddCell(ushort* cell, float looseSnow, float part, float perEdge, float counts, ref Vector4 into)
        {
            float snow = cell[1] / 65535f;
            if (part >= 0f)
                snow = Math.Max(snow * MathHelper.Clamp((part - (cell[2] >> 8) / 255f) * perEdge + 0.5f, 0f, 1f), MathHelper.Clamp((part - cell[3] / 65535f) * perEdge + 0.5f, 0f, 1f));
            into.X += cell[0] / 65535f * counts;
            into.Y += snow * counts;
            into.Z += (cell[2] & 255) / 255f * counts;
            // Apply the snow line before blending cells, so bare cells never contribute powder.
            into.W += Math.Min(looseSnow, snow) * counts;
        }

        private static readonly List<Picture> Pool = new List<Picture>();       // used again and again: a megabyte each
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
        public static float HereWet, HereSnow, HereLooseSnow, HereDust, HereSnowFrom;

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
            // (Read once: when the world is left it is let go of on the game's thread, whatever pass is still running.)
            Looks looks = _looks;
            bool lined = store.Lined, surveyed = lined && looks != null && looks.Key == store.Key && looks.Surveyed != null;
            Heights by = into.By = new Heights(ask.LowRadius, store.Radius, Math.Min(ask.MinRadius, ask.LowRadius), ask.MaxRadius, lined && looks != null && looks.Key == store.Key && looks.Degree > 0f ? looks.Degree : 1f);
            float[] height = surveyed ? looks.Surveyed.Height : null, relief = surveyed ? looks.Surveyed.Relief : null;
            double low = Math.Max(ask.LowRadius, 1f), sight = Math.Acos(Math.Min(low / Math.Max(ask.Far, low), 1.0)) + Math.Acos(Math.Min(low / Math.Max(ask.MaxRadius, low), 1.0)) + Math.PI / Tall * 1.5;
            float seen = (float)Math.Cos(Math.Min(sight, Math.PI)), inSight = 0f, snowy = 0f, wetted = 0f, dusty = 0f, whole = 0f;
            Vector3 camera = ask.Camera;
            bool powder = false;
            Array.Copy(store.LooseSnow, into.LooseSnow, Cells);
            fixed (ushort* cells = into.Lies)
            {
                for (int y = 0; y < Tall; y++)
                {
                    float up = LatSin[y] * camera.Y, level = LatCos[y];
                    whole += level * Wide;
                    for (int x = 0, at = y * Wide; x < Wide; x++, at++)
                    {
                        float wet = store.Wet[at], snow = store.Snow[at], dust = store.Dust[at], most = Math.Max(wet, Math.Max(snow, dust));
                        PutCell(cells + at * 4, wet, snow, dust, lined ? by.Number(store.Foot[at]) : (ushort)0, lined ? by.Number(store.Line[at]) : ushort.MaxValue);
                        // (There may be more of it on the heights of the cell than where it lies on the whole.)
                        if (surveyed && store.Line[at] < Nowhere)
                            most = Math.Max(most, SnowAt(snow, store.Foot[at], store.Line[at], height[at] + relief[at], by.Edge));
                        if (!powder && store.LooseSnow[at] > 0f && up + level * (LonCos[x] * camera.X + LonSin[x] * camera.Z) > seen)
                            powder = true;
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

            bool looked = looks != null && looks.Key == store.Key && looks.Round > 0;
            into.HasLooseSnow = powder;
            into.HasComing = ask.Coming && looked;
            inSight = Math.Max(inSight, ShowSquares(ask, looks, into));
            if (into.HasComing)
            {
                ushort[] coming = into.Coming ?? (into.Coming = new ushort[Cells * 4]);
                fixed (ushort* cells = coming)
                    for (int at = 0; at < Cells; at++)
                        PutCell(cells + at * 4, MathHelper.Clamp(looks.Rain[at], 0f, 1f), MathHelper.Clamp(looks.Snow[at], 0f, 1f), MathHelper.Clamp(looks.Dust[at], 0f, 1f), 0, ushort.MaxValue);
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
            Lying here = At(into, camera, ask.Under);
            HereWet = here.Wet;
            HereSnow = here.Snow;
            HereLooseSnow = here.LooseSnow;
            HereDust = here.Dust;
            int under = Under(camera);
            HereSnowFrom = (MathHelper.ToDegrees((float)Math.Atan2(store.FromE[under], store.FromN[under])) + 540f) % 360f;       // (the way it came from: against the wind)
            _hereComes = looked ? new Weather { Rain = looks.Rain[under], Snow = looks.Snow[under], Dust = looks.Dust[under], Warmth = looks.Warmth[under], Dries = looks.Dries[under], Blows = looks.Blows[under] } : default;
            if (looked && into.Near > 0 && looks.NearKey == store.Key)
            {
                // (And on the smallest cell there is under it.)
                Square finest = store.Squares[into.Near - 1];
                SquareLooks near = looks.Near[into.Near - 1];
                if (near.There && near.X == finest.X && near.Y == finest.Y)
                {
                    int at = Square.At((int)(into.CameraU * finest.Times), (int)(into.CameraV * finest.Times));
                    _hereComes.Rain = near.Rain[at];
                    _hereComes.Snow = near.Snow[at];
                }
            }
        }

        // The finer squares copied out. Gives the deepest of anything that lies in them. (They are under the camera: all of them is in sight, or near enough.)
        private static float ShowSquares(Ask ask, Looks looks, Picture into)
        {
            Store store = ask.Store;
            Around(ask.Camera, out into.CameraU, out into.CameraV);
            into.Near = 0;
            float deepest = 0f;
            bool powder = into.HasLooseSnow;
            foreach (Square one in store.Squares)
            {
                if (!one.There)
                    break;
                Shown shown = into.Squares[into.Near] ?? (into.Squares[into.Near] = new Shown());
                shown.X = one.X;
                shown.Y = one.Y;
                shown.Times = one.Times;
                bool lined = store.Lined;
                Array.Copy(one.LooseSnow, shown.LooseSnow, Square.Held);
                fixed (ushort* cells = shown.Lies)
                    for (int at = 0; at < Square.Held; at++)
                    {
                        float wet = one.Wet[at], snow = one.Snow[at], dust = one.Dust[at];
                        PutCell(cells + at * 4, wet, snow, dust, lined ? into.By.Number(one.Foot[at]) : (ushort)0, lined ? into.By.Number(one.Line[at]) : ushort.MaxValue);
                        powder |= one.LooseSnow[at] > 0f;
                        deepest = Math.Max(deepest, Math.Max(wet, Math.Max(lined && one.Line[at] < Nowhere ? 1f : snow, dust)));
                    }

                if (into.HasComing)
                {
                    ushort[] coming = shown.Coming ?? (shown.Coming = new ushort[Square.Held * 4]);
                    SquareLooks seen = Near(looks)[into.Near];
                    bool known = looks.NearKey == store.Key && seen.There && seen.X == one.X && seen.Y == one.Y;
                    fixed (ushort* cells = coming)
                        for (int j = 0; j < Square.Side; j++)
                        for (int i = 0; i < Square.Side; i++)
                        {
                            int at = Square.At(one.X + i, one.Y + j);
                            PutCell(cells + at * 4, known ? MathHelper.Clamp(seen.Rain[at], 0f, 1f) : 0f, known ? MathHelper.Clamp(seen.Snow[at], 0f, 1f) : 0f,
                                known ? MathHelper.Clamp(Between(looks.Dust, seen, i, j), 0f, 1f) : 0f, 0, ushort.MaxValue);
                        }
                }

                into.Near++;
            }

            into.HasLooseSnow = powder;
            return deepest;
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
        //
        // Round the camera it is read on the finer levels, each by the same nine cells. A level counts whole out to so many of
        // its cells from the camera and then less and less (Counts): there it goes over into the level above it, which holds the
        // mean of the same ground. It goes by how far off the camera is and not by where the square ends, so that nothing is seen
        // to change when a square moves.
        //
        // And each of the cells is asked what lies at the height of the place, not at its own (AddCell): so one hillside is bare at the
        // foot and white at the top, though the same nine cells are read all the way up. Whoever names no height gets what lies where
        // each cell's ground lies on the whole.

        private const double NearWhole = 44.0, NearEnds = 56.0;     // (cells. The shader has the same: WS_NEAR_WHOLE, WS_NEAR_ENDS)

        // How much a level counts at a place: `x` and `y` in its cells from the first of its square, and the camera's place in the same.
        private static float Counts(double x, double y, double cameraX, double cameraY)
        {
            double far = Math.Sqrt((x - cameraX) * (x - cameraX) + (y - cameraY) * (y - cameraY)), rim = Math.Min(Math.Min(x, Square.Side - x), Math.Min(y, Square.Side - y));
            double part = Math.Max(Math.Min(Math.Min((NearEnds - far) / (NearEnds - NearWhole), (rim - 1.5) / 8.0), 1.0), 0.0);
            return (float)(part * part * (3.0 - 2.0 * part));
        }

        // Where a direction is, in the planet's cells: whole numbers are the edges between them.
        private static void Around(Vector3 way, out double u, out double v)
        {
            u = Within((Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5) * Wide, Wide);
            v = Within((0.5 - Math.Atan2(way.Y, Math.Sqrt((double)way.X * way.X + (double)way.Z * way.Z)) / Math.PI) * Tall, Tall);
        }

        // (What is not a number comes to nought. The cells are read by a pointer that goes by these, and reading past the end of them could not be caught.)
        private static double Within(double v, double most) => v > 0.0 ? Math.Min(v, most) : 0.0;

        private static void Around(Vector3 way, out int x, out int y, out float across, out float down)
        {
            Around(way, out double u, out double v);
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

        /// <summary>What lies on the ground in a direction from the planet's middle (the world's axes; any length), at so many metres over the low ground, or with no height given where the ground there lies on the whole. Any thread. Nothing where there is no record.</summary>
        public static Lying At(Vector3 way, float height = float.NaN)
        {
            Picture now = Take();
            if (now == null)
                return default;
            try
            {
                return At(now, way, height);
            }
            finally
            {
                Give(now);
            }
        }

        /// <summary>The same from one moment of it, for many places together (Take, and Give when done).</summary>
        internal static Lying At(Picture from, Vector3 way, float height = float.NaN)
        {
            Around(way, out double u, out double v);
            Vector4 found = Vector4.Zero;
            float left = 1f, part = float.IsNaN(height) ? -1f : from.By.Part(height), perEdge = from.By.Span / from.By.Edge;
            for (int n = from.Near - 1; n >= 0 && left > 0f; n--)
            {
                // (In the cells of its square; the camera beside it, the short way round the planet.)
                Shown square = from.Squares[n];
                double round = (double)Wide * square.Times, x = Off(u * square.Times - square.X, (int)round) + Square.Side / 2, cameraX = Off(from.CameraU * square.Times - square.X, (int)round) + Square.Side / 2;
                double y = v * square.Times - square.Y, cameraY = from.CameraV * square.Times - square.Y;
                float counts = Counts(x, y, cameraX, cameraY) * left;
                if (counts <= 0f)
                    continue;
                found += At(square, x, y, part, perEdge) * counts;
                left -= counts;
            }

            if (left > 0f)
                found += At(from, u, v, part, perEdge) * left;
            return new Lying { Wet = found.X, Snow = found.Y, Dust = found.Z, LooseSnow = found.W };
        }

        // Between the nine cells of a square nearest to a place in it.
        private static Vector4 At(Shown from, double u, double v, float part, float perEdge)
        {
            int x = (int)Math.Floor(u), y = (int)Math.Floor(v);
            Vector3 columns = Three((float)(u - x)), rows = Three((float)(v - y));
            Vector4 sum = Vector4.Zero;
            fixed (ushort* cells = from.Lies)
                for (int j = 0; j < 3; j++)
                    for (int i = 0; i < 3; i++)
                    {
                        int at = Square.At(from.X + x + i - 1, from.Y + y + j - 1);
                        AddCell(cells + at * 4, from.LooseSnow[at], part, perEdge, columns.GetDim(i) * rows.GetDim(j), ref sum);
                    }
            return sum;
        }

        // Between the nine of the planet's cells nearest to a place.
        private static Vector4 At(Picture from, double u, double v, float part, float perEdge)
        {
            int x = (int)Math.Floor(u), y = (int)Math.Floor(v);
            Vector3 columns = Three((float)(u - x)), rows = Three((float)(v - y));
            Vector4 sum = Vector4.Zero;
            fixed (ushort* cells = from.Lies)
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
                        int at = ((x + i - 1 + over + Wide) & (Wide - 1)) + row * Wide;
                        AddCell(cells + at * 4, from.LooseSnow[at], part, perEdge, columns.GetDim(i) * rows.GetDim(j), ref sum);
                    }
                }
            }

            return sum;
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
                    into[start + at * 4 + 1] = known ? (byte)((now.Lies[at * 4 + 1] + 128) / 257) : (byte)0;
                    into[start + at * 4 + 2] = known ? (byte)((now.Lies[at * 4] + 128) / 257) : (byte)0;
                }
            }
            finally
            {
                Give(now);
            }
        }

        // ---- on the graphics card (the drawing thread) -------------------------------------------------------------

        private static Device _device;
        private static Texture2D _texture, _comingTexture, _nearTexture;
        private static ShaderResourceView _view, _comingView, _nearView;
        private static long _sent, _sentKey;
        private static readonly int[] SentX = new int[NearMost], SentY = new int[NearMost];     // where the squares that are on the card lay,
        private static int _sentNear;               // how many there are,
        private static bool _sentNearComing;        // and whether what is coming down on them is there too
        private static Heights _sentBy;             // what the heights on the card are told by
        private static Vector3D _lastCentre;
        private static float _lastReach;

        /// <summary>The record on the graphics card (a cell as PutCell has it, red to alpha), and what is coming down (red rain, green snow, blue dust), for the fault view that shows it. Null until there is one.</summary>
        internal static ShaderResourceView View => _view;
        internal static ShaderResourceView ComingView => WeatherState.GroundView == 5 ? _comingView : null;
        internal static ShaderResourceView ComingKept => _comingView;       // (for the check outside the game)

        /// <summary>The finer squares round the camera, a slice to each, the coarsest first; and after NearMost of them what is coming down on each, while the fault view that shows it is on. Null until there is one.</summary>
        internal static ShaderResourceView NearView => _nearView;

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

                fixed (ushort* cells = now.Lies)
                    device.ImmediateContext.UpdateSubresource(new DataBox((IntPtr)cells, Wide * 8, 0), _texture, 0);
                if (now.HasComing)
                {
                    if (_comingTexture == null)
                        _comingTexture = Make(device, out _comingView);
                    fixed (ushort* cells = now.Coming)
                        device.ImmediateContext.UpdateSubresource(new DataBox((IntPtr)cells, Wide * 8, 0), _comingTexture, 0);
                }

                if (now.Near > 0 && _nearTexture == null)
                    _nearTexture = Make(device, out _nearView, Square.Side, Square.Side, NearMost * 2);
                for (int n = 0; n < now.Near; n++)
                {
                    Shown square = now.Squares[n];
                    fixed (ushort* cells = square.Lies)
                        device.ImmediateContext.UpdateSubresource(new DataBox((IntPtr)cells, Square.Side * 8, 0), _nearTexture, n);
                    if (now.HasComing)
                        fixed (ushort* cells = square.Coming)
                            device.ImmediateContext.UpdateSubresource(new DataBox((IntPtr)cells, Square.Side * 8, 0), _nearTexture, NearMost + n);
                    SentX[n] = square.X;
                    SentY[n] = square.Y;
                }

                _sentNear = now.Near;
                _sentNearComing = now.HasComing;
                _sentBy = now.By;
                _sent = now.Number;
                _sentKey = now.Key;
            }
            finally
            {
                Give(now);
            }
        }

        /// <summary>How many numbers Fill writes, four to a vector: WS_Extra in Shaders\Overlay.hlsli has them last of all.</summary>
        internal const int FillVectors = 2 + 1 + 4 + HeightVectors;

        private const int HeightVectors = 3;        // the heights of the snow, and how steep the ground can be that a material lies on

        /// <summary>
        /// Once a frame, after Send: where the shader finds the camera in the cells of each level, and which squares are on the card.
        /// The shader works out where a piece of ground is from how far it is from the camera's place, east and north, as angles:
        /// the angle of a place by itself is only good to some ten metres on a very large planet, and that difference is exact enough for the smallest cells.
        /// (`off`: the camera from the planet's middle, metres.)
        /// </summary>
        internal static void Fill(float* f, Vector3D off)
        {
            double flat = Math.Sqrt(off.X * off.X + off.Z * off.Z), longitude = flat > 1e-9 ? Math.Atan2(off.Z, off.X) : 0.0, latitude = Math.Atan2(off.Y, flat);
            double u = (longitude / (Math.PI * 2.0) + 0.5) * Wide, v = (0.5 - latitude / Math.PI) * Tall;
            int near = Drawn ? _sentNear : 0;
            f[0] = near;
            f[1] = _sentNearComing && ComingView != null ? near : 0f;
            f[2] = NearMost;
            f[4] = (float)Math.Cos(longitude);
            f[5] = (float)Math.Sin(longitude);
            f[6] = (float)Math.Cos(latitude);
            f[7] = (float)Math.Sin(latitude);
            f[8] = (float)u;
            f[9] = (float)v;
            for (int n = 0; n < near; n++)
            {
                float* at = f + 12 + n * 4;
                int times = 1 << 2 * (n + 1);
                at[0] = (float)(Off(u * times - SentX[n], Wide * times) + Square.Side / 2);
                at[1] = (float)(v * times - SentY[n]);
                at[2] = SentX[n] & (Square.Side - 1);
                at[3] = SentY[n] & (Square.Side - 1);
            }

            FillHeights(f + (FillVectors - HeightVectors) * 4, _sentBy);
        }

        /// <summary>
        /// By what the shader knows how high a piece of ground is, as a part of the way that the record's heights are written by (WS_HighAt): the
        /// radius where that begins, how much of the way a metre is, and how many of the snow's edges go to all of it; then the radius that the game
        /// flattens far ground to. And how steep ground can be that snow and dust lie on: as the cosine of the slope where none lies any more, and
        /// what brings it from there to 1 where all of it does.
        /// </summary>
        internal static void FillHeights(float* f, in Heights by)
        {
            float span = Math.Max(by.Span, 0.01f), edge = Math.Max(by.Edge, 1e-4f);
            f[0] = by.LowRadius + by.From;
            f[1] = 1f / span;
            f[2] = span / edge;
            f[3] = edge / span;
            f[4] = by.Radius;
            f[5] = f[6] = f[7] = 0f;
            f[8] = Materials.Snow.SlopeNone;
            f[9] = 1f / Math.Max(Materials.Snow.SlopeFull - Materials.Snow.SlopeNone, 0.01f);
            f[10] = Materials.Dust.SlopeNone;
            f[11] = 1f / Math.Max(Materials.Dust.SlopeFull - Materials.Dust.SlopeNone, 0.01f);
        }

        internal static Texture2D Make(Device device, out ShaderResourceView view, int wide = Wide, int tall = Tall, int slices = 1)
        {
            var made = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = slices, MipLevels = 1, Format = Format.R16G16B16A16_UNorm, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            }), "GroundRecordShown.made");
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
            ShaderResourceView view = _view, comingView = _comingView, nearView = _nearView;
            Texture2D texture = _texture, coming = _comingTexture, near = _nearTexture;
            _view = _comingView = _nearView = null;
            _texture = _comingTexture = _nearTexture = null;
            _device = null;
            _sent = 0;
            _sentNear = 0;
            // (Direct3D keeps its own reference to anything still bound, so letting go here is safe.)
            try { view?.Dispose(); } catch { }
            try { comingView?.Dispose(); } catch { }
            try { texture?.Dispose(); } catch { }
            try { coming?.Dispose(); } catch { }
            try { nearView?.Dispose(); } catch { }
            try { near?.Dispose(); } catch { }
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
            string finer = string.Empty;
            for (int n = 0, times = Square.Finer; n < _sentNear; n++, times *= Square.Finer)
                finer += (n == 0 ? " Round you it is finer: cells of " : " and of ") + (cell / times).ToString(cell / times < 10f ? "0.0" : "0", c) + " m for " + (cell / times * Square.Side / 2000f).ToString("0.0", c) + " km to every side";
            return "Ground record: " + Wide + " by " + Tall + " cells, " + cell.ToString("0", c) + " m from north to south each." + finer + (finer.Length > 0 ? "." : string.Empty) + " Snow lies on " + Percent(Snowy) + " of the planet, "
                + Percent(Wetted) + " of it is wet, " + Percent(Dusty) + " dusty; the deepest in sight from here " + Number(InSight) + ". " + SaysHere()
                + (frame.Bare != null ? string.Empty
                    : " Coming down on it: rain " + Number(comes.Rain) + ", snow " + Number(comes.Snow) + ", dust " + Number(comes.Dust) + "; the ground at " + comes.Warmth.ToString("0.0", c)
                        + " degrees, soaked ground dries in " + (comes.Dries / 60f).ToString("0", c) + " min.")
                + " A pass takes " + Milliseconds.ToString("0.0", c) + " ms, twice a second, on a thread of its own.";
        }
    }
}
