using System;
using System.Collections.Generic;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Only for real glass, per model instance or moving glass subpart. The drawing
    // thread owns the contents. No drop arrays or references back to game entities.
    internal sealed class PaneWater
    {
        public ulong Packed;
    }

    /// <summary>
    /// The rain shadow on windows: how much of what falls reaches each place of the glass near the camera.
    ///
    /// The shared shadow (FallShadow.cs) says it for any one place. But the drops on glass are kept on flat squares, and a place on a square stands for every
    /// pane that lies behind it: a drop does not know which pane it is on, nor how far off that is. So here is a net of half-metre cells laid through the
    /// grid the squares belong to, and in it the cells that glass goes through, one for each axis that glass faces. A few times a second each of them asks the shadow, from
    /// just outside the pane, so that the window does not stand in its own way:
    ///   - whether the fall reaches it as it goes past that grid now (wind, fall and the ship's own speed): `D`
    ///   - and whether the fine spray does, that comes round to faces the rain does not fall on. It comes down along the face and a little towards
    ///     it, on the one side or the other: `P`, never less than D.
    /// Each time they ask from a slightly other place and along a slightly other way, as rain wavers. So the edge of a dry place is soft, the more the further it
    /// is under what makes it.
    ///
    /// Who goes by it:
    ///   - The drops (DropSim.cs). At each place of a square that has glass behind it, so much lands as the best reached pane there gets (Now); and where
    ///     nothing does, what is there dries as it dries when the rain is over.
    ///   - The glass as it is drawn (WS_PaneKept in Overlay.hlsli): mist, film and frost by the pane's own share, and the drops of a square thinned for a
    ///     pane that gets less than another one that shares the place with it. It has this as a picture of the net.
    /// What is drawn goes by a share that follows slowly: it comes as fast as mist gathers and goes as fast as glass dries. A gust does not wipe a pane.
    ///
    /// New glass begins with the lasting fall. Returning glass can also have water
    /// left from its last visit, including while it was brought under cover.
    ///
    /// Nothing in it is about rain: something else that falls gives a way of falling of its own. All of it runs on the drawing thread (ShelterFeed.RunDrops).
    /// With an error in it, it stops alone (Faults.GlassShadow), and windows are dry under any roof and wet everywhere else, as before there was this.
    /// </summary>
    internal sealed unsafe class PaneShadow
    {
        /// <summary>Pixel-shader slot of its picture. Must match Overlay.hlsli.</summary>
        public const int TextureSlot = 45;

        public const int Side = 64;             // cells each way; the net goes round again after so many. Must match WS_PANES_SIDE
        public const float Cell = 0.5f;         // metres. Must match WS_PANES_CELL
        private const float Range = 15.5f;      // how far from the camera, along each axis, glass is asked about: so that all of it is in the net once
        private const int Most = 8000;          // cells with glass: two thousand square metres of it
        private const float Every = 0.25f;      // seconds in which all of them have asked once
        private const int MostAStep = 500;      // but no more than so many at a time
        internal const float Dries = 12f;       // seconds in which the share that is shown goes two thirds of the way down, as drops and mist do once the rain is over
        private const float Wavers = 0.1f;      // how far the fall swings about its way
        private const float Inwards = 0.3f;     // how far spray comes towards the face it runs down along, against the fall

        // A cell that glass goes through, for one of the three axes.
        private struct Spot
        {
            public PaneWater Water;
            public bool Returning;
            public int Key;                     // which cell, and which axis
            public int X, Y, Z;                 // the cell itself, not gone round
            public Vector3 Place, Normal;       // the middle of the glass in it, and one way out of it; metres of the grid the net is of
            public Vector3 Spread;              // how far about the glass in it goes, half
            public long Grid;                   // whose glass it is
            public float D, P;                  // as they are shown: following slowly
            public float NowD, NowP;            // as it is at this moment
            public float At;                    // when it last asked, on this net's own clock
            public bool Known, Backwards;       // asked at all; and which of its faces the spray reached the last time (that is tried first)
            public int Mark;
        }

        /// <summary>The glass of one grid, as the net is told of it.</summary>
        public struct Panes
        {
            public long Grid;
            public Scene.GlassItem[] Items;
            public bool Own;                    // of the grid the net is of: ToNet is not looked at
            public Matrix ToNet;
        }

        private Spot[] _spots = new Spot[256];
        private int _count, _next, _mark;
        private readonly Dictionary<int, int> _at = new Dictionary<int, int>();
        private readonly List<Panes> _had = new List<Panes>();
        // Three projections of all nearby glass, one 64-bit row per half metre.
        private readonly ulong[] _footprint = new ulong[3 * Side];
        private bool _glassOnly, _bounded;
        private struct Coverage
        {
            public int Count;
            public float Direct, Total, Low, High;
        }

        private readonly Dictionary<PaneWater, Coverage> _seen = new Dictionary<PaneWater, Coverage>();
        private static int _nextVisit;
        private readonly uint _visit = (uint)(System.Threading.Interlocked.Increment(ref _nextVisit) % 32767 + 1);
        private double _seconds;

        // Store only on a change of the nearby net. A tick is 1/16 second.
        // The visit tag discards old records after a reset, even for the same block.
        private void Remember()
        {
            _seen.Clear();
            for (int i = 0; i < _count; i++)
            {
                ref Spot s = ref _spots[i];
                if (!s.Known || s.Water == null)
                    continue;
                if (!_seen.TryGetValue(s.Water, out Coverage c))
                    c.Low = 1f;
                c.Count++;
                c.Direct += s.D;
                c.Total += s.P;
                c.Low = Math.Min(c.Low, s.P);
                c.High = Math.Max(c.High, s.P);
                _seen[s.Water] = c;
            }

            ulong stamp = ((ulong)_visit << 49) | ((ulong)(uint)(_seconds * 16) << 17);
            foreach (var pair in _seen)
            {
                Coverage c = pair.Value;
                pair.Key.Packed = stamp | (c.High - c.Low > 0.25f ? 65536u : 0u)
                    | Byte(c.Direct / c.Count) | (Byte(c.Total / c.Count) << 8);
            }
        }

        // A history sample is residual water, never permission for new impacts.
        // Use the local mask at a mixed roof edge instead of spreading the wet
        // half across the entire window. No off-screen steps or per-pane timers.
        private void Restore(ref Spot spot, float gathers, ref float direct, ref float total)
        {
            ulong value = spot.Water.Packed;
            if ((value >> 49) != _visit)
                return;
            double age = _seconds - (uint)(value >> 17) / 16.0;
            if (age < 0 || age > 6 * Dries)
                return;
            float d = (value & 255) / 255f, p = ((value >> 8) & 255) / 255f;
            if ((value & 65536) != 0)
            {
                d = Math.Min(d, direct);
                p = Math.Min(p, total);
            }
            direct += (d - direct) * (float)Math.Exp(-age * (d > direct ? 1f / Dries : gathers));
            total += (p - total) * (float)Math.Exp(-age * (p > total ? 1f / Dries : gathers));
        }
        private long _grid;
        private Vector3 _eye, _builtAt;
        private float _clock, _waited, _laid;
        private bool _new, _asked;              // some have not asked yet; there has been a step with glass in it
        private float _knewAt = -1e3f;          // when the blocks of its grid were last known
        private const float Holds = 3f;         // seconds for which what is known stays good without the blocks

        /// <summary>The blocks have only now come to be known, after drops had been laid: those are to be laid again. Whoever lays them sets it back.</summary>
        public bool Anew;

        // For each map of drops (level * 3 + axis), by the two ways across it: how much reaches the best reached pane there now, and that following slowly. Nothing known: 1.
        private readonly float[][] _now = new float[9][], _late = new float[9][];
        private readonly float[] _open = new float[9];
        private readonly float[][] _uncut = new float[9][];
        private readonly float[] _runoff = new float[9];

        private uint[] _texels;
        private readonly bool[] _dirty = new bool[Side * 3];
        private Texture3D _texture;
        private ShaderResourceView _view;
        private uint _random = 2463534242u;

        /// <summary>The one of the windows round the camera. Null until there is any.</summary>
        public static PaneShadow Main { get; private set; }
        public static ShaderResourceView View => Main?._view;
        internal ShaderResourceView Picture => _view;

        /// <summary>For the menu and the checks.</summary>
        public int Count => _count;
        public static string Status = "";

        // ---- the glass that is about ----------------------------------------------------------------------------------

        /// <summary>Says which glass there is and where the camera is, in metres of the grid `grid`, whose axes the net lies along. What has not moved is left as it is.</summary>
        public void Follow(long grid, List<Panes> panes, Vector3 eye, bool glassOnly = false)
        {
            _eye = eye;
            if (grid != _grid)
            {
                Empty();
                _grid = grid;
            }

            bool same = _glassOnly == glassOnly && _had.Count == panes.Count && Vector3.DistanceSquared(eye, _builtAt) < 0.25f;
            for (int i = 0; i < panes.Count && same; i++)
                same = ReferenceEquals(_had[i].Items, panes[i].Items) && _had[i].Own == panes[i].Own && (panes[i].Own || Near(_had[i].ToNet, panes[i].ToNet));
            if (same)
                return;

            Remember();
            _had.Clear();
            _had.AddRange(panes);
            _builtAt = eye;
            _new |= _glassOnly || glassOnly;
            _glassOnly = glassOnly;
            _bounded = glassOnly && panes.Count > 0;
            if (_bounded)
                Array.Clear(_footprint, 0, _footprint.Length);
            _mark++;
            foreach (Panes of in panes)
            {
                Scene.GlassItem[] items = of.Items;
                for (int i = 0; i < items.Length; i++)
                {
                    Vector3 centre = of.Own ? items[i].Centre : Vector3.Transform(items[i].Centre, of.ToNet);
                    if (_bounded && (centre - eye).AbsMax() - items[i].Radius <= DropSim.FarReach * 1.4f + 1f)
                    {
                        if (!(items[i].Radius > 0f) || items[i].Places == null || items[i].Places.Length == 0)
                            _bounded = false;
                        else
                            IncludeGlass(centre, items[i].Radius);
                    }
                    if ((centre - eye).AbsMax() - items[i].Radius > Range || items[i].Places == null)
                        continue;
                    Matrix at = of.Own ? items[i].At : items[i].At * of.ToNet;
                    foreach (Scene.GlassPlace place in items[i].Places)
                        Add(Vector3.Transform(place.At, at), Vector3.TransformNormal(place.Normal, at), of.Grid, items[i].Water);
                }
            }

            _bounded &= _count > 0 && _count < Most;
            // What no longer has glass in it, or is too far off.
            for (int n = _count - 1; n >= 0; n--)
            {
                if (_spots[n].Mark == _mark)
                    continue;
                Put(_spots[n], 0u);
                _at.Remove(_spots[n].Key);
                if (n != --_count)
                {
                    _spots[n] = _spots[_count];
                    _at[_spots[n].Key] = n;
                }
                _spots[_count] = default;
                _new = true;
            }
            _seen.Clear();
        }

        // Bound the whole model on every axis. Even a pane several metres behind
        // another can read the same drop. Keep 1.5 m for runoff and filtering,
        // plus the normal pre-warm distance before a model enters the square.
        private void IncludeGlass(Vector3 centre, float radius)
        {
            float pad = radius + 1.5f;
            for (int axis = 0; axis < 3; axis++)
            {
                float u = axis == 0 ? centre.Y : centre.X, v = axis == 2 ? centre.Y : centre.Z;
                int x0 = (int)Math.Floor((u - pad) / Cell), x1 = (int)Math.Floor((u + pad) / Cell);
                int y0 = (int)Math.Floor((v - pad) / Cell), y1 = (int)Math.Floor((v + pad) / Cell);
                ulong row = 0;
                for (int x = x0; x <= x1 && x < x0 + Side; x++)
                    row |= 1UL << (x & (Side - 1));
                for (int y = y0; y <= y1 && y < y0 + Side; y++)
                    _footprint[axis * Side + (y & (Side - 1))] |= row;
            }
        }

        private static bool Near(in Matrix one, in Matrix other)
        {
            return Vector3.DistanceSquared(one.Translation, other.Translation) < 0.0025f && Vector3.DistanceSquared(one.Up, other.Up) < 1e-5f && Vector3.DistanceSquared(one.Right, other.Right) < 1e-5f;
        }

        private void Add(Vector3 place, Vector3 normal, long grid, PaneWater water)
        {
            if ((place - _eye).AbsMax() > Range)
                return;
            int axis = Scene.AxisOf(normal), x = (int)Math.Floor(place.X / Cell), y = (int)Math.Floor(place.Y / Cell), z = (int)Math.Floor(place.Z / Cell);
            int key = axis * Side * Side * Side + Index(x, y, z);
            if (normal.GetDim(axis) < 0f)
                normal = -normal;

            if (_at.TryGetValue(key, out int at))
            {
                ref Spot had = ref _spots[at];
                if (had.X == x && had.Y == y && had.Z == z &&
                    (had.Mark == _mark || (had.Grid == grid && ReferenceEquals(had.Water, water))))
                {
                    if (had.Mark != _mark)
                    {
                        // (The first place in it this time: what was known of where the glass is begins again, and what has been found out stays.)
                        had.Mark = _mark;
                        had.Place = place;
                        had.Normal = normal;
                        had.Spread = Vector3.Zero;
                        had.Grid = grid;
                        return;
                    }

                    Vector3 from = (place - had.Place) * 0.5f;
                    had.Place += from;
                    had.Spread = Vector3.Max(had.Spread, Vector3.Abs(from));
                    Vector3 both = had.Normal + normal;
                    if (both.LengthSquared() > 0.01f)
                        had.Normal = Vector3.Normalize(both);
                    return;
                }

                // Another cell that comes to lie on the same place of the net: the camera has gone on.
                Put(had, 0u);
                had = default(Spot);
            }
            else
            {
                if (_count >= Most)
                    return;
                if (_count == _spots.Length)
                    Array.Resize(ref _spots, _count * 2);
                at = _count++;
                _at[key] = at;
            }

            _spots[at] = new Spot { Key = key, X = x, Y = y, Z = z, Place = place, Normal = normal, Grid = grid, Mark = _mark,
                Water = water, Returning = water != null && water.Packed != 0 && !_seen.ContainsKey(water) };
            _new = true;
        }

        private static int Index(int x, int y, int z) => (x & (Side - 1)) + Side * ((y & (Side - 1)) + Side * (z & (Side - 1)));

        // ---- asking -------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Goes on by so many seconds. `now`: the shadow along what falls now, `lasting`: along the mean of the last while, both asked in the metres of the net's
        /// grid. `gathers`: how fast the share that is shown comes up, a second. `wanted`: the maps of drops that are looked at.
        /// </summary>
        public void Step(FallShadow.Asker now, FallShadow.Asker lasting, float seconds, float gathers, bool[] wanted)
        {
            _seconds += seconds;
            _clock += seconds;
            if (now.Knows(_grid))
            {
                // (All of it at once when the blocks come to be known: a world just entered, a grid just come within reach. What had been laid on the glass
                // before that was laid as if nothing stood over it.)
                if (_clock - _knewAt > Holds && _count > 0)
                {
                    _new = true;
                    Anew = _asked;
                }

                _knewAt = _clock;
            }

            _asked |= _count > 0;
            int turn = _count == 0 ? 0 : MathHelper.Clamp((int)(_count * seconds / Every) + 1, 1, Math.Min(MostAStep, _count));
            for (int n = 0; n < turn; n++)
            {
                if (_next >= _count)
                    _next = 0;
                AskOne(ref _spots[_next++], now, lasting, gathers);
            }

            // (Those that are new ask at once, so that no drop is laid on a pane under a roof.)
            if (_new)
            {
                for (int n = 0; n < _count; n++)
                    if (!_spots[n].Known)
                        AskOne(ref _spots[n], now, lasting, gathers);
            }

            _waited += seconds;
            bool lacks = false;
            for (int map = 0; map < 9; map++)
                lacks |= _now[map] == null && (wanted == null || wanted[map]);
            if (_new || _waited >= 0.1f || lacks)
            {
                _new = false;
                _waited = 0f;
                for (int map = 0; map < 9; map++)
                    Across(map, wanted == null || wanted[map]);
                Lay();
            }
        }

        private void AskOne(ref Spot spot, FallShadow.Asker now, FallShadow.Asker lasting, float gathers)
        {
            if (!now.Knows(spot.Grid))
            {
                // (Its blocks are not known. For a moment, as while they are gone through anew, it stays as it was; then nothing is said of it, and what there was before this goes on.)
                if (_clock - spot.At > Holds)
                    spot.Known = false;
                return;
            }

            if (!spot.Known)
            {
                // Twice along the way the rain has had for the last while. (That way has no map of the ground unless somebody keeps one, so the ground is asked along the way it has now.)
                float d = 0f, p = 0f;
                for (int n = 0; n < 2; n++)
                {
                    Reaches(ref spot, lasting, out float d1, out float p1);
                    d += 0.5f * d1;
                    p += 0.5f * p1;
                }

                if (p > 0f && !now.PastGround(spot.Place, spot.Normal) && !now.PastGround(spot.Place, -spot.Normal))
                    d = p = 0f;
                if (spot.Returning)
                {
                    Restore(ref spot, gathers, ref d, ref p);
                    spot.Returning = false;
                }
                spot.D = d;
                spot.P = p;
                spot.At = _clock;
                spot.Known = true;
            }

            Reaches(ref spot, now, out float falls, out float all);
            float since = _clock - spot.At;
            spot.At = _clock;
            spot.NowD = falls;
            spot.NowP = all;
            float up = 1f - (float)Math.Exp(-since * gathers), down = 1f - (float)Math.Exp(-since / Dries);
            spot.D += (falls - spot.D) * (falls > spot.D ? up : down);
            spot.P += (all - spot.P) * (all > spot.P ? up : down);
        }

        // How much of the fall, and of fall and spray together, reaches a place on a pane: whichever of its two faces it comes to.
        private void Reaches(ref Spot spot, FallShadow.Asker ask, out float falls, out float all)
        {
            Vector3 goes = ask.Goes;
            float fast = goes.Length();
            if (fast < 1e-3f)
            {
                falls = all = 1f;
                return;
            }

            goes += new Vector3(Next(), Next(), Next()) * (2f * Wavers * fast);
            Vector3 place = spot.Place + new Vector3(Next(), Next(), Next()) * 2f * spot.Spread;
            place -= spot.Normal * Vector3.Dot(place - spot.Place, spot.Normal);
            float onto = -Vector3.Dot(goes, spot.Normal);
            falls = ask.ReachesBy(place, onto >= 0f ? spot.Normal : -spot.Normal, goes, false);
            all = falls;
            Vector3 along = goes + spot.Normal * onto;
            for (int side = 0; side < 2 && all < 0.999f; side++)
            {
                bool backwards = spot.Backwards != (side == 1);
                Vector3 normal = backwards ? -spot.Normal : spot.Normal;
                float sprayed = ask.ReachesBy(place, normal, along - normal * (Inwards * fast), true);
                if (sprayed > all)
                {
                    all = sprayed;
                    spot.Backwards = backwards;
                }
            }
        }

        // From half under nought to half over it.
        private float Next()
        {
            _random ^= _random << 13;
            _random ^= _random >> 17;
            _random ^= _random << 5;
            return (_random >> 8) * (1f / 16777216f) - 0.5f;
        }

        // ---- for the drops --------------------------------------------------------------------------------------------------

        /// <summary>What lands on a map of drops now, place by place, of what would with nothing in the way (Side by Side cells of Cell metres, the first way across fastest, going round); null: all of it everywhere.</summary>
        public float[] Now(int map) => _now[map];

        /// <summary>The same, following slowly: what has landed lately.</summary>
        public float[] Late(int map) => _late[map];

        /// <summary>The mean of it over the whole square of a map.</summary>
        public float Open(int map) => _now[map] == null ? 1f : _open[map];
        public float[] SoakMask(int map) => _uncut[map] ?? _late[map];
        public float RunoffShare(int map) => _runoff[map];

        private static float Furthest(Vector3 from, in Spot spot)
        {
            return Math.Max(Math.Abs((spot.X + 0.5f) * Cell - from.X), Math.Max(Math.Abs((spot.Y + 0.5f) * Cell - from.Y), Math.Abs((spot.Z + 0.5f) * Cell - from.Z)));
        }

        private static int Column(int axis, int x, int y, int z)
        {
            return axis == 0 ? (y & (Side - 1)) + Side * (z & (Side - 1)) : axis == 1 ? (x & (Side - 1)) + Side * (z & (Side - 1)) : (x & (Side - 1)) + Side * (y & (Side - 1));
        }

        private void Across(int map, bool wanted)
        {
            if (!wanted)
            {
                _now[map] = _late[map] = _uncut[map] = null;
                return;
            }

            float[] now = _now[map] ?? (_now[map] = new float[Side * Side]), late = _late[map] ?? (_late[map] = new float[Side * Side]);
            for (int i = 0; i < now.Length; i++)
                now[i] = late[i] = -1f;

            int level = map / 3, axis = map % 3;
            float reach = DropSim.Reach * DropSim.Scales[level], from = level == 0 ? -1f : DropSim.Reach * DropSim.Scales[level - 1] * 0.8f;     // (the shader goes over to the wider set of maps from there on)
            for (int n = 0; n < _count; n++)
            {
                ref Spot spot = ref _spots[n];
                if (!spot.Known || spot.Key / (Side * Side * Side) != axis)
                    continue;
                float far = Furthest(_eye, spot);
                if (far + 0.5f * Cell < from || far - 0.5f * Cell > reach)
                    continue;
                int column = Column(axis, spot.X, spot.Y, spot.Z);
                now[column] = Math.Max(now[column], spot.NowP);
                late[column] = Math.Max(late[column], spot.P);
            }

            // Preserve all samples and their interpolation ring. On the wider
            // glass-only maps, omit new drops where no pane can read them.
            bool skipEmpty = _bounded && level != 0;
            // Soak must estimate the same number of runs over a square metre
            // as before culling. Only reject invisible drops after that estimate.
            float[] uncut = _uncut[map] = skipEmpty ? (_uncut[map] ?? new float[Side * Side]) : null;
            int middleX = (int)Math.Floor((axis == 0 ? _eye.Y : _eye.X) / Cell), middleY = (int)Math.Floor((axis == 2 ? _eye.Y : _eye.Z) / Cell), wide = Math.Min((int)(reach / Cell) + 2, Side / 2 - 1);
            double sum = 0.0, removed = 0.0, exposed = 0.0;
            float u = (axis == 0 ? _eye.Y : _eye.X) / Cell - middleX;
            float v = (axis == 2 ? _eye.Y : _eye.Z) / Cell - middleY;
            for (int y = -wide; y <= wide; y++)
                for (int x = -wide; x <= wide; x++)
                {
                    int at = (middleX + x & Side - 1) + Side * (middleY + y & Side - 1);
                    bool cut = false;
                    if (now[at] < 0f)
                    {
                        float a = 0f, b = 0f;
                        int some = 0;
                        for (int k = 0; k < 8; k++)
                        {
                            int j = (middleX + x + RoundX[k] & Side - 1) + Side * (middleY + y + RoundY[k] & Side - 1);
                            if (now[j] < 0f || now[j] >= 2f)
                                continue;
                            a += now[j];
                            b += late[j];
                            some++;
                        }

                        // (Two is added while this goes on, to tell what has been filled in from what is glass.)
                        cut = skipEmpty && some == 0 && (_footprint[axis * Side + at / Side] & (1UL << (at & (Side - 1)))) == 0;
                        float empty = cut ? 0f : 1f;
                        now[at] = 2f + (some > 0 ? a / some : empty);
                        late[at] = some > 0 ? b / some : empty;
                    }

                    float wet = now[at] >= 2f ? now[at] - 2f : now[at];
                    sum += wet;
                    if (skipEmpty)
                    {
                        uncut[at] = cut ? 1f : late[at];
                        float area = MathHelper.Clamp(reach / Cell + 0.5f - Math.Abs(x + 0.5f - u), 0f, 1f)
                                   * MathHelper.Clamp(reach / Cell + 0.5f - Math.Abs(y + 0.5f - v), 0f, 1f);
                        if (cut) removed += area;
                        else exposed += Math.Max(wet, late[at]) * area;
                    }
                }

            for (int i = 0; i < now.Length; i++)
            {
                if (now[i] >= 2f)
                    now[i] -= 2f;
                else if (now[i] < 0f)
                {
                    now[i] = late[i] = 1f;
                    if (skipEmpty) uncut[i] = 1f;
                }
            }

            _open[map] = (float)(sum / ((2 * wide + 1) * (2 * wide + 1)));
            _runoff[map] = removed == 0 ? 1f : (float)(exposed / (exposed + removed));
        }

        private static readonly int[] RoundX = { -1, 0, 1, -1, 1, -1, 0, 1 }, RoundY = { -1, -1, -1, 0, 0, 1, 1, 1 };

        // ---- for the splashes on it (Splashes.Panes.cs) ---------------------------------------------------------------------------

        /// <summary>The glass this net is of, whose metres it is in, and where the camera was in them.</summary>
        internal List<Panes> Glass => _had;
        internal long Grid => _grid;
        internal Vector3 Eye => _eye;

        /// <summary>How much of the fall itself, without the spray, reaches a place on a pane at this moment, 0 to 1. Metres of the net's grid. Nothing known of the pane there: none.</summary>
        internal float FallsOn(Vector3 place, Vector3 normal)
        {
            int axis = Scene.AxisOf(normal), x = (int)Math.Floor(place.X / Cell), y = (int)Math.Floor(place.Y / Cell), z = (int)Math.Floor(place.Z / Cell);
            // (A cell is asked for by where the middle of the glass in it is: near the edge of one, that may have been counted to the next.)
            for (int n = 0; n < 7; n++)
            {
                int i = x + (n == 1 ? 1 : n == 2 ? -1 : 0), j = y + (n == 3 ? 1 : n == 4 ? -1 : 0), k = z + (n == 5 ? 1 : n == 6 ? -1 : 0);
                if (!_at.TryGetValue(axis * Side * Side * Side + Index(i, j, k), out int at))
                    continue;
                ref Spot spot = ref _spots[at];
                if (spot.Known && spot.X == i && spot.Y == j && spot.Z == k)
                    return spot.NowD;
            }

            return 0f;
        }

        // ---- for the glass as it is drawn --------------------------------------------------------------------------------------

        // One texel: how much of the fall reaches the pane, how much of fall and spray, that there is something known, and how much the drops at its place on their map have had.
        private void Lay()
        {
            for (int n = 0; n < _count; n++)
            {
                ref Spot spot = ref _spots[n];
                uint texel = 0u;
                if (spot.Known)
                {
                    int axis = spot.Key / (Side * Side * Side), level = 0;
                    float far = Furthest(_eye, spot), had = -1f;
                    while (level < 2 && far > DropSim.Reach * DropSim.Scales[level])
                        level++;
                    float[] late = _late[level * 3 + axis];
                    if (late != null)
                        had = late[Column(axis, spot.X, spot.Y, spot.Z)];
                    texel = Byte(spot.D) | Byte(spot.P) << 8 | 0xFF0000u | Byte(had < 0f ? 1f : Math.Max(had, spot.P)) << 24;
                }

                Put(spot, texel);
            }
        }

        private static uint Byte(float value) => (uint)(MathHelper.Clamp(value, 0f, 1f) * 255f + 0.5f);

        private void Put(in Spot spot, uint texel)
        {
            if (_texels == null)
                _texels = new uint[3 * Side * Side * Side];
            if (_texels[spot.Key] == texel)
                return;
            _texels[spot.Key] = texel;
            _dirty[spot.Key / (Side * Side)] = true;
        }

        /// <summary>The picture of the net for the shader: what has changed in it. Drawing thread.</summary>
        public void Send(Device device)
        {
            if (_texels == null)
                return;

            if (_texture == null)
            {
                _texture = GpuMemory.Made(new Texture3D(device, new Texture3DDescription
                {
                    Width = Side, Height = Side, Depth = Side * 3, MipLevels = 1, Format = Format.R8G8B8A8_UNorm, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                }), "PaneShadow.texture");
                for (int n = 0; n < _dirty.Length; n++)
                    _dirty[n] = true;
            }

            fixed (uint* texels = _texels)
            {
                for (int first = 0; first < _dirty.Length; first++)
                {
                    if (!_dirty[first])
                        continue;
                    int past = first;
                    while (past < _dirty.Length && _dirty[past])
                        _dirty[past++] = false;
                    device.ImmediateContext.UpdateSubresource(new SharpDX.DataBox((IntPtr)(texels + first * Side * Side), Side * 4, Side * Side * 4), _texture, 0, new ResourceRegion(0, 0, first, Side, Side, past));
                    first = past;
                }
            }

            // (Seen only once there is something in it.)
            if (_view == null)
                _view = new ShaderResourceView(device, _texture);
        }

        /// <summary>For the checks: one texel, by the place (metres of the net's grid) and the way it faces.</summary>
        internal uint TexelAt(Vector3 place, Vector3 normal)
        {
            return _texels == null ? 0u : _texels[Scene.AxisOf(normal) * Side * Side * Side + Index((int)Math.Floor(place.X / Cell), (int)Math.Floor(place.Y / Cell), (int)Math.Floor(place.Z / Cell))];
        }

        private void Empty()
        {
            Remember();
            _seen.Clear();
            for (int n = 0; n < _count; n++)
                Put(_spots[n], 0u);
            Array.Clear(_spots, 0, _count);
            _count = _next = 0;
            _asked = Anew = false;
            _knewAt = -1e3f;
            _at.Clear();
            _had.Clear();
            for (int map = 0; map < 9; map++)
                _now[map] = _late[map] = null;
        }

        // ---- the windows round the camera --------------------------------------------------------------------------------------

        private static readonly List<Panes> About = new List<Panes>();

        /// <summary>
        /// Each step of the drops on glass, before it: what the shadow lets reach the glass near the camera. `sim`: which entry of the frame the drops belong to,
        /// `eye`: the camera in that grid's own metres. Null: it is off or has stopped, and everything reaches. Drawing thread.
        /// </summary>
        public static PaneShadow For(Device device, Scene.Frame frame, int sim, Vector3 eye, float seconds, float gathers, bool[] wanted)
        {
            if (!WeatherState.GlassShadow || !WeatherState.ShelterEnabled || frame.Glass == null)
            {
                Drop();
                return null;
            }

            if (Faults.Holds(Faults.GlassShadow))
                return null;

            try
            {
                Faults.Trip(Faults.GlassShadow);
                FallShadow.Keep(FallShadow.Falling);
                long started = Perf.Now();
                ref Scene.Entry on = ref frame.Entries[sim];
                About.Clear();
                bool glassOnly = WeatherState.RainGlassOnly;
                foreach (Scene.GlassList list in frame.Glass)
                {
                    if (list.Unknown || list.Items == null)
                    {
                        glassOnly = false;
                        continue;
                    }
                    if (list.Items.Length == 0)
                        continue;
                    if (list.Grid == on.Id)
                    {
                        About.Add(new Panes { Grid = list.Grid, Items = list.Items, Own = true });
                        continue;
                    }

                    // (Glass that moves against this grid shows no drops of it in any case: WS_Rain.)
                    for (int i = 0; i < frame.Count; i++)
                        if (frame.Entries[i].Id == list.Grid && Vector3.DistanceSquared(frame.Entries[i].Flow, on.Flow) < 0.64f)
                        {
                            About.Add(new Panes { Grid = list.Grid, Items = list.Items, ToNet = (Matrix)(MatrixD.Invert(frame.Entries[i].WorldInv) * on.WorldInv) });
                            break;
                        }
                }

                PaneShadow net = Main ?? (Main = new PaneShadow());
                net.Follow(on.Id, About, eye, glassOnly);
                MatrixD toWorld = MatrixD.Invert(on.WorldInv);
                net.Step(FallShadow.Ask(toWorld, FallShadow.Falling, on.Id), FallShadow.Ask(toWorld, FallShadow.Lasting, on.Id), seconds, gathers, wanted);
                net.Send(device);
                if (net.Anew)
                {
                    net.Anew = false;
                    DropSim.Main.Clear();
                }

                net._laid = net._laid * 0.98f + (float)((System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency) * 0.02f;
                if (ShelterFeed.MenuOpen())
                    Status = "Rain shadow on windows: " + net._count + " places on glass near by, " + net._laid.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " ms a step.";
                return net;
            }
            catch (Exception ex)
            {
                Drop();
                Plugin.Log("The rain shadow on windows stopped: they are dry under any roof meanwhile. " + Faults.Stop(Faults.GlassShadow, ex) + " " + ex);
                return null;
            }
        }

        /// <summary>Release detailed samples, aging the compact record even when no glass is nearby.</summary>
        public static void Rest(float seconds = 0f)
        {
            if (Main == null)
                return;
            if (Main._count > 0)
                Main.Empty();
            Main._seconds += seconds;
        }

        /// <summary>Lets go of everything, here and on the graphics card.</summary>
        public static void Drop()
        {
            PaneShadow net = Main;
            Main = null;
            About.Clear();
            Status = "";
            net?.Release();
        }

        internal void Release()
        {
            ShaderResourceView view = _view;
            Texture3D texture = _texture;
            _view = null;
            _texture = null;
            try { view?.Dispose(); } catch { }
            try { texture?.Dispose(); } catch { }
        }
    }
}
