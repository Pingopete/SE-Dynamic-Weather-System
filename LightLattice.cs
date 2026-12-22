using System;
using System.Collections.Generic;
using System.Globalization;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The light from all round, by lattices: how much of the sky gets to each place, past the walls and roofs of grids, past rock and trees, with
    /// what is thrown on from surface to surface. (docs-research/refactor/light, papers 4, 6, 8 and 9.)
    ///
    /// Round every grid near the camera lies a lattice of points in the grid's own axes. Each point finds out, with lines through the
    /// picture of the blocks, WHICH PARTS of the sky it sees and what comes to it off walls; it keeps that as shares, not as light. Every frame the shares are
    /// multiplied by the sky and the sun of that frame (Relight), so a cloud, a sunset or a flash is in a room in the same frame, and a ship
    /// under way carries its answers along. The points ask again only where blocks, doors, neighbours or the land change, a piece at a time.
    ///
    /// The game's lighting reads it (Shaders\LightRead.hlsli, put into it by ShaderOverride), in the slots below. Nothing of the game's own textures,
    /// skins or materials is touched. With the switch off, or while this part has stopped, the light from all round is as it was before.
    ///
    /// All of this runs on the drawing thread, once a frame before anything is drawn. LightLattice.Feed.cs says what it is fed in the game; the check
    /// (LightCheck.cs, tools\light-check.ps1) feeds it made-up places and holds the answer against one found by following light path by path.
    /// LightLattice.Card.cs is the card's side.
    /// </summary>
    internal static partial class LightLattice
    {
        private const int Grids = 7, Land = 6, Fields = Grids * 2, Words = 46, SkyList = 200;
        private const int PointsEach = 140000;          // the most points in one lattice
        private const int PointsInAll = 1200000;        // and in all of them: some 200 megabytes
        private const int Rays = 64;                    // lines from a point in one go
        private const int FirstSweeps = 8, AgainSweeps = 4, FinestSweeps = 28;      // (the last: gone on to while nothing else waits, so that walls in deep shade come out even)
        private const float FadeIn = 0.7f;              // seconds in which a lattice that has just become ready is taken up

        // ---- what it is told each frame -----------------------------------------------------------------------------

        /// <summary>All it goes by in one frame.</summary>
        internal sealed class Told
        {
            public Vector3D Camera, CameraThen;         // the camera, and where it was when the grids were where they are said to be
            public FallShadow.Blocks Blocks;            // with their light (Blocks.Light, Blocks.Bright)
            public int Count;
            public readonly FallShadow.Grid[] Grids = new FallShadow.Grid[RainStops.Most];
            public ShaderResourceView Sky;              // the sky all round, 128 x 64
            public Vector3 Sun, Up;
            public float Horizon;                       // the sine of how far under the level the horizon lies, nought or less
            public Vector3 Beam;                        // what the sun gives a surface square to it, over the ground by the camera (pi times what such a white surface shows)
            public Vector3 Ground = new Vector3(0.175f, 0.16f, 0.085f);      // what share of light the open ground throws back
            public float SkyBright = 1f;                // what the sky's picture is multiplied by
            public float ShadeDepth = 1f;               // how much of the shade the lattices find is shown (1 all of it, 0 the open sky everywhere)
            public float Amount = 1f, Floor, Strength = 1f, MirrorWater = 0.44f, MirrorDull = 0.05f;
            public float Bounce = 1f, BounceColour = 1f;        // how strong the light off ground and walls is, and how strong its colours (each 1 as worked out)
            public float Seconds = 1f / 60f;
            public int Budget = 14336;                  // points asked in a frame, of Rays lines each
            public float WaitMs;                        // and of those, how much of the card's time a frame may go to work that could wait, ms (LightLattice.Pace.cs); nought: as much as the points allow
            public CloudMaps.Load CloudWork;
            public LandBox Land;
            public ShaderResourceView Shade;            // the shadow of cloud on what is in view (red: how much of the sun is kept off; green: how much of the place there is anything at), or none
            public bool Bare;                           // no air here: no sky but what stands in it
            public readonly Vector4[] Discs = new Vector4[LightDiscs.Most * 2];     // lights in the sky with a way and a width of their own: the way, the cosine of half the width; what they shine with
            public int DiscCount;
            public Vector3 Around;                      // and a light from all of the sky alike beside them
        }

        /// <summary>The rock and the trees round the camera, as parts (LightLand.cs). Never changed once handed over: where it goes on with the camera or something is dug, there is a new one.</summary>
        internal sealed class LandBox
        {
            public FallShadow.Blocks Parts;             // (Light and Bright of them)
            public long Frame;                          // which set of axes: another number, and all that was known is begun anew
            public MatrixD WorldInv;                    // from the world to the box's own metres
            public double Size;                         // metres to a cell
            public Vector3I Min;                        // which cells it has now
            public Vector3D Focus;                      // the place in the world its fine lattice goes round
            public Vector3I Dims => new Vector3I(Parts.X, Parts.Y, Parts.Z);
        }

        // ---- one lattice, and what it has still to ask ----------------------------------------------------------------

        private struct Asked
        {
            public Vector3I Low, Size;                  // which points, counted as the grid counts them (Field.First)
            public int Sweep, Last, At;                 // which go it is in (-1: they are first to be said to be not known), how many goes it is to have, and how far this one has got
            public bool Again;                          // the points know an answer, and the new one is mixed into it
            public bool Anew;                           // (with Again) what they know is of things as they no longer are: the first two goes take its place, the later ones make a plain mean from the second on
            public float Mix;                           // how much of it is mixed in at each go; nought: less from go to go
            public bool Settled;                        // nothing has come or gone: what lies between the points need not be looked at again
            public bool Linking;                        // what lies between the points is being looked at (after the first go)
            public bool Founding;                       // one of the asks that together cover a lattice not yet begun, for the first time (a move clips them and adds the sides that come in)
            public bool Keeps;                          // no point asks: only what lies between them is looked at again, and of that only what is said of the blocks (Relink)
            public bool Doubt;                          // blocks have changed here, or may have: until what lies between the points has been looked at, what is said of them is not gone by (Doubts)
            public int Count => Size.X * Size.Y * Size.Z;
        }

        private sealed class Field
        {
            public Vector3I First, Many;                // its first point, counted in points from the lowest side of the grid's cell nought, and how many
            public float Step, Off;                     // metres from point to point, and how far on from there the points lie
            public bool Goes;                           // it is a box that goes along with the camera
            public int Z = -1;                          // where it lies in the pictures
            public bool Unlinked;                       // its place in the pictures is new to it
            public Buffer Points;
            public ShaderResourceView PointsView;
            public UnorderedAccessView PointsTo;
            public readonly List<Asked> Asks = new List<Asked>();
            public bool Begun;                          // it has been asked all over at least twice
            public float Ready;
            public bool Unlit = true;                   // it has no light yet, or some of its points are newly known; and where it lay when it was last lit (LightLattice.Often.cs)
            public Vector3I LitFirst;
            public int LitZ = -1;
            public int Turns;                           // how often its points have asked again: each time their lines go other ways
            public Vector3 SunThen;                     // where the sun was, in the grid's own axes, as they last did
            public float Cost;                          // what asking a point of it is found to cost the card, ms; nought: not known yet (LightLattice.Pace.cs)
            public float HeardA, HeardB;                // how far out the card's last two answers were that it was in
            public int Kind;
            public int Count => Many.X * Many.Y * Many.Z;
        }

        private sealed class Own
        {
            public long Id, Frame;
            public double Size;
            public Vector3I Min, Dims;
            public readonly Field[] Of = new Field[2];  // the fine one and the wide one
            public FallShadow.Blocks Blocks;            // the picture its points last went by, and where the grid was in it
            public int AtX;
            public Vector3I WasMin, WasDims;
            public bool Rests, RestKnown, Rested;
            public float Still;                         // seconds it has stood still
            public Vector3D Ahead;
            public uint Near;                           // others at rest whose blocks its points were told of, a bit for each place in the list
            public readonly List<Stood> Beside = new List<Stood>();     // the same, each as it stood when the points were last told of it
            public bool Seen;
            // (For what LLClear says of the blocks between one thing and another, Doubts: where it stood when it came to rest, where it stood a frame ago, for how many
            // frames it has not stirred, and whether it stands where it stood.)
            public MatrixD StoodAt, StoodLast;
            public bool StoodKnown, Steady = true, Resettles;
            public int Calm;
        }

        // Another thing at rest beside one, as it stood: where its box was.
        private struct Stood
        {
            public long Id;
            public MatrixD Inv;                         // from the world to its own metres
            public BoundingBoxD Box;                    // its cells, in its own metres
        }

        private static readonly List<Own> Owns = new List<Own>();
        private static Own _land;
        private static readonly Own[] Now = new Own[Grids];       // by the number the shaders know them by this frame

        /// <summary>For the menu and the log.</summary>
        public static string Status = "Light by lattices: off.";

        private static int _asksLeft;

        /// <summary>Points still waiting to be asked, over all goes; nought: all is worked out.</summary>
        internal static int Waiting => _asksLeft;

        // Which grids there are now, and a pair of lattices for each, sized by its blocks.
        private static void Meet(Told told)
        {
            foreach (Own own in Owns)
                own.Seen = false;
            Array.Clear(Now, 0, Now.Length);
            for (int n = 0; n < told.Count && told.Blocks?.Light != null; n++)
            {
                FallShadow.Grid grid = told.Grids[n];
                Own own = Owns.Find(o => o.Id == grid.Id && o != _land);
                if (own == null)
                {
                    own = new Own { Id = grid.Id, AtX = -1 };
                    Owns.Add(own);
                }

                Is(own, grid.Size, grid.Min, grid.Dims, told, n);
            }

            if (told.Land != null)
            {
                if (_land != null && _land.Frame != told.Land.Frame)
                {
                    foreach (Field field in _land.Of)
                        Let(field);
                    Owns.Remove(_land);
                    _land = null;
                }

                if (_land == null)
                    Owns.Add(_land = new Own { Id = long.MinValue, Frame = told.Land.Frame });
                Is(_land, told.Land.Size, told.Land.Min, told.Land.Dims, told, Land);
            }

            for (int n = Owns.Count - 1; n >= 0; n--)
            {
                if (Owns[n].Seen)
                    continue;
                foreach (Field field in Owns[n].Of)
                    Let(field);
                if (Owns[n] == _land)
                    _land = null;
                Owns.RemoveAt(n);
            }
        }

        private static void Is(Own own, double size, Vector3I min, Vector3I dims, Told told, int n)
        {
            own.Seen = true;
            own.Size = size;
            own.Min = min;
            own.Dims = dims;
            Now[n] = own;
            Shape(own, told, n);
        }

        // How a grid's two lattices are to lie: the fine one with a point in the middle of every second part, a cell out from the blocks on every side, or where that would be
        // too many points a box of it round the camera; the wide one over everything and some way out, as coarse as it must be. (The land's wide one lies over all that is known of it, a point to a cell.)
        private static void Shape(Own own, Told told, int n)
        {
            double part = own.Size / 4.0;
            bool large = own.Size > 1.0, land = n == Land;
            for (int l = 0; l < 2; l++)
            {
                double step = (l == 0 ? 2 : large ? 4 : 8) * part, out_ = land ? 0.0 : l == 0 ? own.Size : own.Size * (large ? 7.0 : 14.0);
                Vector3I low, high, many;
                for (; ; step *= 2.0)
                {
                    low = Round(((Vector3D)own.Min * own.Size - out_) / step, false);
                    high = Round(((Vector3D)(own.Min + own.Dims) * own.Size + out_) / step, true);
                    many = high - low;
                    // (In fours, so that a block put on at the side does not have the whole of it laid out anew each time.)
                    many = new Vector3I(many.X + 3 & ~3, many.Y + 3 & ~3, many.Z + 3 & ~3);
                    if (l == 0 || land || (long)many.X * many.Y * many.Z <= PointsEach && many.X <= 340)
                        break;
                }

                bool goes = false;
                if (land && l == 0)
                {
                    goes = true;
                    many = Vector3I.Min(many, new Vector3I(80, 40, 80));
                }

                while (l == 0 && !land && (long)many.X * many.Y * many.Z > PointsEach)
                {
                    goes = true;
                    if (many.X >= many.Y && many.X >= many.Z)
                        many.X -= 4;
                    else if (many.Y >= many.Z)
                        many.Y -= 4;
                    else
                        many.Z -= 4;
                }

                long others = 0;
                foreach (Own one in Owns)
                    foreach (Field f in one.Of)
                        others += f == null || ReferenceEquals(f, own.Of[l]) ? 0 : f.Count;
                Field field = own.Of[l];
                if (many.X < 2 || others + (long)many.X * many.Y * many.Z > PointsInAll)
                {
                    Let(field);
                    own.Of[l] = null;
                    continue;
                }

                if (goes)
                    low = Middle(own, told, n, low, high, many, step, field != null && field.Goes && field.Many == many ? field.First : (Vector3I?)null);
                if (field != null && field.Many == many && Math.Abs(field.Step - step) < 1e-6)
                {
                    Move(field, low);
                    continue;
                }

                // (Laid out anew: what the old one knew is copied over, and only the rest has to be asked from nothing.)
                var made = new Field { First = low, Many = many, Step = (float)step, Off = (float)((l == 1 ? 2.5 : 0.5) * part), Goes = goes };
                Make(made);
                if (field != null && Math.Abs(field.Step - made.Step) < 1e-6 && field.Begun)
                {
                    CopyOver(field, made);
                    made.Begun = true;
                    made.Ready = field.Ready;
                }

                made.Asks.Add(new Asked { Low = low, Size = many, Last = FirstSweeps, Again = made.Begun, Founding = !made.Begun });
                Let(field);
                own.Of[l] = made;
            }
        }

        private static Vector3I Round(Vector3D v, bool up)
        {
            return up ? new Vector3I((int)Math.Ceiling(v.X - 1e-6), (int)Math.Ceiling(v.Y - 1e-6), (int)Math.Ceiling(v.Z - 1e-6))
                : new Vector3I((int)Math.Floor(v.X + 1e-6), (int)Math.Floor(v.Y + 1e-6), (int)Math.Floor(v.Z + 1e-6));
        }

        // Where the box of a fine lattice that goes along is to begin, for the camera to be in its middle; no further out than the grid, and not moved for less than two points.
        private static Vector3I Middle(Own own, Told told, int n, Vector3I low, Vector3I high, Vector3I many, double step, Vector3I? had)
        {
            Vector3D at = Vector3D.Transform(n == Land ? told.Land.Focus : told.CameraThen, InvOf(told, n)) + own.Size * 0.5;
            return new Vector3I(Along(at.X, low.X, high.X, many.X, step, had?.X), Along(at.Y, low.Y, high.Y, many.Y, step, had?.Y), Along(at.Z, low.Z, high.Z, many.Z, step, had?.Z));
        }

        private static int Along(double at, int low, int high, int many, double step, int? had)
        {
            double want = at / step - many * 0.5;
            int first = had.HasValue && Math.Abs(want - had.Value) < 2.0 ? had.Value : (int)Math.Round(want);
            return Math.Max(Math.Min(first, high - many), Math.Min(low, high - many));
        }

        // Number of already processed samples retained by a clipped box.
        // The shader walks X first, then Y and Z. The intersection with its
        // processed prefix is still a prefix, even when several sides move.
        internal static int Retained(Vector3I oldLow, Vector3I size, int at, Vector3I low, Vector3I keep, bool links)
        {
            if (at <= 0) return 0;
            Vector3I skip = low - oldLow;
            if (links) return Math.Max(0, Math.Min(keep.Z + 1, at - skip.Z));
            int layer = size.X * size.Y;
            int z = at / layer - skip.Z;
            if (z < 0) return 0;
            if (z >= keep.Z) return keep.X * keep.Y * keep.Z;
            int y = (at % layer) / size.X - skip.Y;
            int rows = z * keep.Y;
            if (y < 0) return rows * keep.X;
            if (y >= keep.Y) return (rows + keep.Y) * keep.X;
            return (rows + y) * keep.X + Math.Max(0, Math.Min(keep.X, at % size.X - skip.X));
        }

        // A lattice goes on to begin at another point: what comes in at its sides is not known yet, and is asked first.
        private static void Move(Field field, Vector3I to)
        {
            Vector3I by = to - field.First;
            if (by == Vector3I.Zero)
                return;
            field.First = to;
            Vector3I end = to + field.Many;
            for (int n = field.Asks.Count - 1; n >= 0; n--)
            {
                // Preserve only progress on points still in this field.
                Asked ask = field.Asks[n];
                Vector3I low = Vector3I.Max(ask.Low, to), high = Vector3I.Min(ask.Low + ask.Size, end);
                if (low.X >= high.X || low.Y >= high.Y || low.Z >= high.Z)
                {
                    field.Asks.RemoveAt(n);
                    continue;
                }

                if (low != ask.Low || high - low != ask.Size)
                {
                    int retained = Retained(ask.Low, ask.Size, ask.At, low, high - low, ask.Linking);
                    ask.Low = low;
                    ask.Size = high - low;
                    ask.At = retained;
                    // Let the normal scheduler finish a clipped sweep. It handles
                    // the transition to links and the final bookkeeping.
                }

                field.Asks[n] = ask;
            }

            Vector3I lo = to, size = field.Many;
            for (int k = 0; k < 3; k++)
            {
                int d = by[k];
                if (d == 0)
                    continue;
                int wide = Math.Min(Math.Abs(d), size[k]);
                Vector3I newLow = lo, newSize = size;
                newSize[k] = wide;
                if (d > 0)
                    newLow[k] = lo[k] + size[k] - wide;
                field.Asks.Add(new Asked { Low = newLow, Size = newSize, Sweep = -1, Last = FirstSweeps - 2, Founding = !field.Begun });
                if (d < 0)
                    lo[k] += wide;
                size[k] -= wide;
                if (size[k] <= 0)
                    break;
            }
        }

        // What stands still, what is under way, and which of those that stand still are near each other: their points are told of one another.
        private static void Rest(Told told)
        {
            for (int n = 0; n < Grids; n++)
            {
                Own own = Now[n];
                if (own == null)
                    continue;
                if (n == Land)
                {
                    own.Rests = true;
                    continue;
                }

                MatrixD its = told.Grids[n].WorldInv;
                var ahead = new Vector3D(its.M13 + its.M12, its.M23 + its.M22, its.M33 + its.M32);
                bool goes = told.Grids[n].Velocity.LengthSquared() > 0.04f || own.RestKnown && (own.Ahead - ahead).LengthSquared() > 1e-6;
                // (One met standing still is taken to have stood there always.)
                own.Still = goes ? 0f : own.RestKnown ? own.Still + told.Seconds : 10f;
                if (goes || !own.RestKnown)
                    own.Ahead = ahead;
                own.RestKnown = true;
                bool rested = own.Rests;
                own.Rests = own.Still > 1f;
                Stands(own, MatrixD.Invert(its), rested);
            }

            // A grid that has come to rest beside another thing, or gone from beside it, is new to that thing's points only near where it stands or stood: those ask again,
            // the rest keep what they know (Reach). All of a grid's own points ask again, as they always did, when it comes to rest or gets under way itself, and when the
            // land comes beside it or goes: that is one grid's points, not the land's and every neighbour's.
            // (Anew, not mixed in: what such points knew was the light without the other thing, or with it. Mixed in over four goes a sixth of that stayed, sky under a
            // ship that had landed, and only the next asking of everything took more of it away. One go more than that, since the first is not kept: what it had thrown on
            // to it came off surfaces that had not asked yet.)
            for (int n = 0; n < Grids; n++)
            {
                Own own = Now[n];
                if (own == null)
                    continue;
                own.Near = 0;
                for (int m = 0; m < Grids && own.Rests; m++)
                    if (m != n && Now[m] != null && Now[m].Rests && Beside(told, n, m))
                        own.Near |= 1u << m;
                bool all = own.Rests != own.Rested && (own.Beside.Count > 0 || own.Near != 0);
                own.Rested = own.Rests;
                for (int k = own.Beside.Count - 1; k >= 0; k--)
                {
                    Stood was = own.Beside[k];
                    int m = 0;
                    while (m < Grids && ((own.Near >> m & 1) == 0 || Now[m].Id != was.Id))
                        m++;
                    if (m < Grids)
                        continue;
                    if (was.Id == long.MinValue)
                        all = true;
                    else if (!all)
                        Reach(told, n, was.Box, MatrixD.Invert(was.Inv), AgainSweeps + 1, anew: true);
                    own.Beside.RemoveAt(k);
                }

                for (int m = 0; m < Grids; m++)
                {
                    if ((own.Near >> m & 1) == 0)
                        continue;
                    Own other = Now[m];
                    var stands = new Stood { Id = other.Id, Inv = InvOf(told, m), Box = new BoundingBoxD(((Vector3D)other.Min - 0.5) * other.Size, ((Vector3D)(other.Min + other.Dims) - 0.5) * other.Size) };
                    int k = 0;
                    while (k < own.Beside.Count && own.Beside[k].Id != stands.Id)
                        k++;
                    if (k < own.Beside.Count)
                    {
                        // (The land in other axes, or its box gone on: what it has taken in is new to what LLClear says of the blocks here, and that alone is looked at again.)
                        if (m == Land && !all)
                            LandWent(told, n, own.Beside[k], stands);
                        own.Beside[k] = stands;
                        continue;
                    }

                    if (m == Land)
                        all = true;
                    else if (!all)
                        Reach(told, n, stands.Box, MatrixD.Invert(stands.Inv), AgainSweeps + 1, anew: true);
                    own.Beside.Add(stands);
                }

                for (int l = 0; l < 2 && all; l++)
                    if (own.Of[l] != null && !Unasked(own.Of[l]))
                        Again(own.Of[l], null, AgainSweeps + 1, true);
            }
        }

        // ---- what LLClear says of the blocks (4, 8, 16: Shaders\LightLattice.hlsl, LL_PART 4), and when it is not to be gone by ---------------------------------
        //
        // It is written when what lies between the points is looked at, and the reading goes by it in place of going along its lines. So it must never say what the
        // lines would not find. Three things see to that. Wherever blocks have come or gone, or another thing has come to rest or left, the points round there ask
        // again (Again) and what lies between them is looked at after their first go: until then the reading is told not to go by it there (Doubts). Where only the
        // blocks' say can have changed, a thing that has shifted where it rests, the land's box gone on or laid in other axes, that alone is looked at again (Relink),
        // with the same doubt meanwhile. And while a thing at rest is not where it stood (it creeps, slower than what is taken to be under way), nothing is gone by
        // where its box reaches, in the lattices of the things beside it, nor where theirs reach in its own.

        private const double StoodWithin = 0.001;       // metres a thing at rest may be from where it stood (LightLattice.hlsl allows for 0.005 between two)
        private const int CalmFrames = 30;
        internal const double Lag = 0.25;               // LL_LAG

        // How far the corners of a thing's box are apart as it lies one way and another.
        private static double Shift(Own own, in MatrixD a, in MatrixD b)
        {
            double most = 0.0;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3D at = ((Vector3D)own.Min - 0.5 + new Vector3D((corner & 1) != 0 ? own.Dims.X : 0, (corner & 2) != 0 ? own.Dims.Y : 0, (corner & 4) != 0 ? own.Dims.Z : 0)) * own.Size;
                most = Math.Max(most, (Vector3D.Transform(at, a) - Vector3D.Transform(at, b)).Length());
            }

            return most;
        }

        private static void Stands(Own own, MatrixD world, bool rested)
        {
            if (!own.Rests || !own.StoodKnown || !rested)
            {
                // (Under way no other thing is told of it, and it of none; when it comes to rest the points near it ask again as things then are.)
                own.StoodAt = world;
                own.Steady = true;
                own.Calm = 0;
                own.Resettles = false;
            }
            else
            {
                own.Calm = Shift(own, own.StoodLast, world) <= 1e-5 ? own.Calm + 1 : 0;
                if (Shift(own, own.StoodAt, world) > StoodWithin)
                    own.Steady = false;
                // (Also one that has come back to where it stood: else it would be doubted for good.)
                if (!own.Steady)
                    own.Resettles = own.Calm >= CalmFrames;
            }

            own.StoodLast = world;
            own.StoodKnown = true;
        }

        // A thing at rest that has shifted and now stands: what is said of the blocks is looked at again in its own lattices, and in those of the things beside it
        // round where it stood and where it stands.
        private static void Resettle(Told told)
        {
            for (int n = 0; n < Grids; n++)
            {
                Own own = Now[n];
                if (own == null || !own.Resettles || n == Land)
                    continue;
                MatrixD world = own.StoodLast;
                var box = new BoundingBoxD(((Vector3D)own.Min - 0.5) * own.Size, ((Vector3D)(own.Min + own.Dims) - 0.5) * own.Size);
                foreach (Field field in own.Of)
                    Relink(field, null);
                for (int m = 0; m < Grids; m++)
                {
                    if (m == n || Now[m] == null || (Now[m].Near >> n & 1) == 0)
                        continue;
                    RelinkRound(told, m, box, own.StoodAt);
                    RelinkRound(told, m, box, world);
                }

                own.StoodAt = world;
                own.Steady = true;
                own.Resettles = false;
            }
        }

        private static bool Alike(in MatrixD a, in MatrixD b) => a.M11 == b.M11 && a.M12 == b.M12 && a.M13 == b.M13 && a.M21 == b.M21 && a.M22 == b.M22 && a.M23 == b.M23
            && a.M31 == b.M31 && a.M32 == b.M32 && a.M33 == b.M33 && a.M41 == b.M41 && a.M42 == b.M42 && a.M43 == b.M43;

        private static void LandWent(Told told, int n, in Stood was, in Stood now)
        {
            if (!Alike(was.Inv, now.Inv))
            {
                foreach (Field field in Now[n].Of)
                    Relink(field, null);
                return;
            }

            // (What the box has taken in: a slab at each side it has gone towards.)
            MatrixD out_ = MatrixD.Invert(now.Inv);
            for (int k = 0; k < 3; k++)
            {
                double a = was.Box.Min.GetDim(k), b = was.Box.Max.GetDim(k), c = now.Box.Min.GetDim(k), d = now.Box.Max.GetDim(k);
                if (c < a - 1e-6)
                {
                    BoundingBoxD slab = now.Box;
                    slab.Max.SetDim(k, Math.Min(a, d));
                    RelinkRound(told, n, slab, out_);
                }

                if (d > b + 1e-6)
                {
                    BoundingBoxD slab = now.Box;
                    slab.Min.SetDim(k, Math.Max(b, c));
                    RelinkRound(told, n, slab, out_);
                }
            }
        }

        // What lies between the points of m is looked at again where a box reaches (in the metres of axes that `out_` takes to the world), for what is said of the blocks only.
        private static void RelinkRound(Told told, int m, BoundingBoxD box, MatrixD out_)
        {
            box = box.TransformFast(out_ * InvOf(told, m));
            double half = Now[m].Size * 0.5;
            foreach (Field field in Now[m].Of)
            {
                if (field == null)
                    continue;
                BoundingBoxD wide = box.GetInflated(field.Step + 1.0);
                Relink(field, new BoundingBoxI(Round((wide.Min + half) / field.Step, false) - 1, Round((wide.Max + half) / field.Step, true) + 2));
            }
        }

        private static void Relink(Field field, BoundingBoxI? box)
        {
            // (One of which nothing has been asked yet looks at everything after its first go anyway.)
            if (field == null || Unasked(field))
                return;
            Vector3I low = field.First, high = field.First + field.Many;
            if (box.HasValue)
            {
                low = Vector3I.Max(low, box.Value.Min);
                high = Vector3I.Min(high, box.Value.Max);
                if (low.X >= high.X || low.Y >= high.Y || low.Z >= high.Z)
                    return;
            }

            for (int n = field.Asks.Count - 1; n >= 0; n--)
            {
                Asked had = field.Asks[n];
                if (had.Keeps && had.At == 0 && Vector3I.Max(had.Low, low) == had.Low && Vector3I.Min(had.Low + had.Size, high) == had.Low + had.Size)
                    field.Asks.RemoveAt(n);
            }

            field.Asks.Add(new Asked { Low = low, Size = high - low, Last = 1, Again = true, Linking = true, Keeps = true, Doubt = true });
        }

        // Where the reading is not to go by what LLClear says of the blocks, for each lattice: a box of cubes, from the first to the first beyond; none: nought and nought.
        private static void Doubts(Told told, Vector4[] into, int at)
        {
            bool lags = (told.Camera - told.CameraThen).Length() > Lag - 0.01;
            for (int n = 0; n < Grids; n++)
            {
                Own own = Now[n];
                if (own == null)
                    continue;
                // (Between a grid and the land the reading is out by as far as the camera has gone since the grids were placed; what is said allows for a quarter of a metre.)
                bool all = lags && (n == Land ? own.Near != 0 : (own.Near >> Land & 1) != 0);
                // (One that is not where it stood: nothing in its own lattices beside the land, which is all round it.)
                all |= !own.Steady && (own.Near >> Land & 1) != 0;
                for (int l = 0; l < 2; l++)
                {
                    Field field = own.Of[l];
                    if (field == null)
                        continue;
                    Vector3I low = new Vector3I(int.MaxValue), high = new Vector3I(int.MinValue);
                    // (And between it and another thing, whichever of the two has shifted: not where the other's box now reaches. Whatever a cube was found to hold
                    // when it was looked at, something of the other can only be in it now if its box, as it lies now, reaches the cube.)
                    for (int m = 0; m < Grids && !all; m++)
                    {
                        if (m == Land || m == n || (own.Near >> m & 1) == 0 || Now[m] == null || own.Steady && Now[m].Steady)
                            continue;
                        Own other = Now[m];
                        var box = new BoundingBoxD(((Vector3D)other.Min - 0.5) * other.Size, ((Vector3D)(other.Min + other.Dims) - 0.5) * other.Size);
                        box = box.TransformFast(MatrixD.Invert(InvOf(told, m)) * InvOf(told, n)).GetInflated(field.Step + 1.0);
                        double half = own.Size * 0.5;
                        low = Vector3I.Min(low, Round((box.Min + half) / field.Step, false) - 2 - field.First);
                        high = Vector3I.Max(high, Round((box.Max + half) / field.Step, true) + 2 - field.First);
                    }

                    foreach (Asked ask in field.Asks)
                    {
                        // (Only where blocks may have changed. What has come in at a side, or a lattice laid out anew, has been looked at in the same frame.)
                        if (!ask.Doubt || ask.Settled || ask.Sweep > 0)
                            continue;
                        low = Vector3I.Min(low, ask.Low - 1 - field.First);
                        high = Vector3I.Max(high, ask.Low + ask.Size - field.First);
                    }

                    // (One not begun is not read at all. Its points may have been told of nothing yet when another thing came beside it: Reach.)
                    if (all || !field.Begun)
                    {
                        low = new Vector3I(-1);
                        high = field.Many + 1;
                    }

                    if (low.X < high.X)
                    {
                        into[at + (n * 2 + l) * 2] = new Vector4(low.X, low.Y, low.Z, 0f);
                        into[at + (n * 2 + l) * 2 + 1] = new Vector4(high.X, high.Y, high.Z, 0f);
                    }
                }
            }
        }

        // Whether two grids lie within some twenty metres of each other: the one's box, as it lies in the other's axes.
        private static bool Beside(Told told, int n, int m)
        {
            MatrixD between = MatrixD.Invert(InvOf(told, m)) * InvOf(told, n);
            Own one = Now[n], other = Now[m];
            Vector3D half = (Vector3D)other.Dims * other.Size * 0.5, middle = ((Vector3D)other.Min - 0.5) * other.Size + half, at = Vector3D.Transform(middle, between);
            var reach = new Vector3D(Math.Abs(between.M11) * half.X + Math.Abs(between.M21) * half.Y + Math.Abs(between.M31) * half.Z,
                Math.Abs(between.M12) * half.X + Math.Abs(between.M22) * half.Y + Math.Abs(between.M32) * half.Z, Math.Abs(between.M13) * half.X + Math.Abs(between.M23) * half.Y + Math.Abs(between.M33) * half.Z);
            Vector3D low = ((Vector3D)one.Min - 0.5) * one.Size, high = low + (Vector3D)one.Dims * one.Size;
            const double away = 20.0;
            return at.X - reach.X < high.X + away && at.X + reach.X > low.X - away && at.Y - reach.Y < high.Y + away && at.Y + reach.Y > low.Y - away && at.Z - reach.Z < high.Z + away && at.Z + reach.Z > low.Z - away;
        }

        private static MatrixD InvOf(Told told, int n) => n == Land ? told.Land.WorldInv : told.Grids[n].WorldInv;

        // Asks a box of a lattice's points again (null: all of them), and mixes the new answer into the old one; or with `anew` puts it in its place.
        private static void Again(Field field, BoundingBoxI? box, int goes, bool anew = false)
        {
            if (field == null)
                return;
            Vector3I low = field.First, high = field.First + field.Many;
            if (box.HasValue)
            {
                low = Vector3I.Max(low, box.Value.Min);
                high = Vector3I.Min(high, box.Value.Max);
                if (low.X >= high.X || low.Y >= high.Y || low.Z >= high.Z)
                    return;
            }

            // (One that lies within the new one is done with it.)
            for (int n = field.Asks.Count - 1; n >= 0; n--)
            {
                Asked had = field.Asks[n];
                if (had.Again && Vector3I.Max(had.Low, low) == had.Low && Vector3I.Min(had.Low + had.Size, high) == had.Low + had.Size)
                {
                    // (What the one within was to put right is still to be put right.)
                    anew |= had.Anew;
                    field.Asks.RemoveAt(n);
                }
            }

            field.Asks.Add(new Asked { Low = low, Size = high - low, Last = goes, Again = true, Anew = anew, Doubt = true });
        }

        // What the sun throws back off the walls is kept for the way it stood when the points asked. It goes slowly round, and quickly when a ship turns under it: the points ask
        // again as it goes, a little of the new answer mixed into the old each time, so that nothing is seen to step.
        private static void Sunward(Told told)
        {
            for (int n = 0; n < Grids; n++)
            {
                if (Now[n] == null)
                    continue;
                var sun = (Vector3)Vector3D.TransformNormal((Vector3D)told.Sun, InvOf(told, n));
                foreach (Field field in Now[n].Of)
                {
                    if (field == null)
                        continue;
                    float off = (sun - field.SunThen).Length();
                    if (!field.Begun)
                        field.SunThen = sun;
                    if (off < 0.0035f || !field.Begun || field.Asks.Exists(a => a.Again && !a.Keeps && a.Size == field.Many))
                        continue;
                    field.SunThen = sun;
                    bool far = off > 0.05f;
                    field.Asks.Add(new Asked { Low = field.First, Size = field.Many, Again = true, Last = off > 0.2f ? AgainSweeps + 2 : far ? 2 : 1, Mix = off > 0.2f ? 0f : far ? 0.5f : 0.08f, Settled = !far });
                }
            }
        }

        // Where blocks have come, gone or opened since the last picture of them: the points round there ask again, and those of neighbours.
        private static void Changes(Told told)
        {
            for (int n = 0; n < told.Count; n++)
            {
                Own own = Now[n];
                if (own == null || own.Blocks != null && ReferenceEquals(own.Blocks, told.Blocks))
                    continue;
                FallShadow.Blocks was = own.Blocks;
                int wasX = own.AtX;
                Vector3I wasMin = own.WasMin, wasDims = own.WasDims;
                own.Blocks = told.Blocks;
                own.AtX = told.Grids[n].AtX;
                own.WasMin = own.Min;
                own.WasDims = own.Dims;
                if (was == null || !Differs(was, wasX, wasMin, wasDims, told.Blocks, own.AtX, own.Min, own.Dims, out BoundingBoxI cells))
                    continue;
                for (int m = 0; m < Grids; m++)
                    if (m == n || Now[m] != null && (Now[m].Near >> n & 1) != 0)
                        Touch(told, n, cells, m);
            }

            FallShadow.Blocks land = told.Land?.Parts;
            if (land == null || _land == null || ReferenceEquals(_land.Blocks, land))
                return;
            FallShadow.Blocks had = _land.Blocks;
            Vector3I hadMin = _land.WasMin, hadDims = _land.WasDims;
            _land.Blocks = land;
            _land.WasMin = _land.Min;
            _land.WasDims = _land.Dims;
            if (had == null || !Differs(had, 0, hadMin, hadDims, land, 0, _land.Min, _land.Dims, out BoundingBoxI dug, true))
                return;
            for (int m = 0; m < Grids; m++)
                if (m == Land || Now[m] != null && (Now[m].Near >> Land & 1) != 0)
                    Touch(told, Land, dug, m);
        }

        // Cells `cells` of grid n are not as they were: the points of m within reach of them ask again.
        private static void Touch(Told told, int n, BoundingBoxI cells, int m)
        {
            double size = Now[n].Size;
            var box = new BoundingBoxD(((Vector3D)cells.Min - 0.5) * size, ((Vector3D)cells.Max + 0.5) * size);
            Reach(told, m, box, m == n ? (MatrixD?)null : MatrixD.Invert(InvOf(told, n)), AgainSweeps + 4, true);
        }

        // The points of m within reach of a box ask again: the box, in the metres of axes that `out_` takes to the world (none: m's own), and twelve metres round it.
        // (Further off the box is a small piece of what a point sees, and what it knew stays until it asks again for another reason.)
        private static void Reach(Told told, int m, BoundingBoxD box, MatrixD? out_, int goes, bool always = false, bool anew = false)
        {
            if (out_.HasValue)
                box = box.TransformFast(out_.Value * InvOf(told, m));
            box = box.GetInflated(Math.Min(12.0, 24.0 * Now[m].Size));
            double half = Now[m].Size * 0.5;
            for (int l = 0; l < 2; l++)
            {
                Field field = Now[m].Of[l];
                // (One of which nothing has been asked yet finds everything as it is in its first goes.)
                if (field != null && (always || !Unasked(field)))
                    Again(field, new BoundingBoxI(Round((box.Min + half) / field.Step, false), Round((box.Max + half) / field.Step, true) + 1), goes, anew);
            }
        }

        private static bool Unasked(Field field)
        {
            if (field.Begun || field.Turns != 0)
                return false;
            foreach (Asked ask in field.Asks)
                if (ask.Again || ask.Sweep > 0 || ask.At != 0 || ask.Linking)
                    return false;
            return true;
        }

        private static bool Differs(FallShadow.Blocks was, int wasX, Vector3I wasMin, Vector3I wasDims, FallShadow.Blocks now, int x0, Vector3I min, Vector3I dims, out BoundingBoxI cells, bool within = false)
        {
            Vector3I low = new Vector3I(int.MaxValue), high = new Vector3I(int.MinValue);
            // (`within`: only what both know of. What the land's box takes in as it goes along has not changed, it is only new to it.)
            Vector3I from = within ? Vector3I.Max(wasMin, min) : Vector3I.Min(wasMin, min), to = within ? Vector3I.Min(wasMin + wasDims, min + dims) : Vector3I.Max(wasMin + wasDims, min + dims);
            for (int z = from.Z; z < to.Z; z++)
                for (int y = from.Y; y < to.Y; y++)
                {
                    int a = Row(was, wasX, wasMin, wasDims, y, z), b = Row(now, x0, min, dims, y, z);
                    for (int x = from.X; x < to.X; x++)
                    {
                        int i = a < 0 || x < wasMin.X || x >= wasMin.X + wasDims.X ? -1 : a + x - wasMin.X, j = b < 0 || x < min.X || x >= min.X + dims.X ? -1 : b + x - min.X;
                        if ((i < 0 ? 0UL : was.Light[2 * i]) == (j < 0 ? 0UL : now.Light[2 * j]) && (i < 0 ? 0UL : was.Light[2 * i + 1]) == (j < 0 ? 0UL : now.Light[2 * j + 1])
                            && (i < 0 ? 0u : was.Bright[i]) == (j < 0 ? 0u : now.Bright[j]))
                            continue;
                        var at = new Vector3I(x, y, z);
                        low = Vector3I.Min(low, at);
                        high = Vector3I.Max(high, at);
                    }
                }

            cells = new BoundingBoxI(low, high);
            return high.X >= low.X;
        }

        private static int Row(FallShadow.Blocks of, int x0, Vector3I min, Vector3I dims, int y, int z)
        {
            return y < min.Y || z < min.Z || y >= min.Y + dims.Y || z >= min.Z + dims.Z ? -1 : x0 + of.X * (y - min.Y + of.Y * (z - min.Z));
        }

        /// <summary>The same as it would be said now.</summary>
        internal static string Status2 => Say();

        private static string Say()
        {
            var sb = new System.Text.StringBuilder("Light by lattices: ");
            int points = 0, count = 0, moving = 0;
            foreach (Own own in Owns)
            {
                count++;
                moving += own.Rests ? 0 : 1;
                foreach (Field field in own.Of)
                    points += field?.Count ?? 0;
            }

            return sb.Append(count).Append(" things with a lattice (").Append(moving).Append(" under way), ").Append((points / 1000.0).ToString("0", CultureInfo.InvariantCulture)).Append(" thousand points; ")
                .Append(_asksLeft == 0 ? "all worked out." : (_asksLeft / 1000.0).ToString("0", CultureInfo.InvariantCulture) + " thousand still to ask.").ToString();
        }
    }
}
