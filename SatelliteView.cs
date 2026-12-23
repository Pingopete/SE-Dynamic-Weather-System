using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using VRageMath;
using Color = System.Drawing.Color;
using Pen = System.Drawing.Pen;
using Rectangle = System.Drawing.Rectangle;
using RectangleF = System.Drawing.RectangleF;

namespace WeatherSurfaces
{
    /// <summary>
    /// The planet from a satellite that hangs over its equator, drawn on the processor from the weather's conditions and its cells (Satellite.cs). It is a sketch, made in a second or two: the very domes and
    /// anvils that the real drawing is given (CellRule.Domes, CellRule.DrawAnvil), laid down as a map of the cloud's tops, lit by the sun and seen from the satellite. It has none of the real drawing's
    /// light within the cloud, no ragged edges and no haze. Test code.
    ///
    /// Which way up: a planet here turns the other way round from the Earth, seen with its +Y ("north" in the model) up. So the picture has -Y up. Then the sun goes from right to left, east is on the right, and
    /// a low in the upper half turns anticlockwise: all as in a picture of the Earth.
    /// </summary>
    internal sealed class SatelliteView
    {
        /// <summary>From the planet's middle, in its radii: where a satellite goes round as fast as the Earth turns.</summary>
        public const float Geostationary = 6.61f;

        public static readonly Vector3 PictureUp = new Vector3(0f, -1f, 0f);

        private const float Margin = 1.12f;       // radians round the foot that the map covers; how much larger than the planet the picture is

        public static float LensOf(float from) => 0.675f / (Margin * (float)Math.Tan(Math.Asin(1.0 / from)));

        public readonly Vector3 Foot;
        private readonly Vector3 _right, _up;
        private readonly int _side;
        private readonly float _from, _lens, Reach = 1.7f;
        private readonly Vector3[] _ways;       // of each spot of the map (zero: beyond its edge)

        // The map: the height of the highest cloud, metres over the low ground (under nought: none), and of the lowest base, how much of the spot it hides, how thick it is, and what kind it is of.
        private readonly float[] _top, _under, _hides, _thick, _veil, _full;
        private readonly byte[] _kind;
        private float[] _land;                  // the ground there, metres over the low ground (what lies under that is taken for level with it)
        private readonly Vector3[] _ground = new Vector3[Globe.N];
        private float _low, _depth;
        private List<KeyValuePair<Vector3, float>> _lows;
        private List<Vector3> _odd;

        // What the picture of kinds tells apart, in the order in which one covers another; and its colours.
        public static readonly string[] KindNames = { "fog", "grey sheet", "rain sheet", "heaps", "grown heaps", "showers", "towers", "thunderstorms", "anvils" };
        public static readonly Color[] KindColours =
        {
            Color.FromArgb(0xB9, 0xA7, 0xD8), Color.FromArgb(0xA8, 0xAE, 0xB6), Color.FromArgb(0x4F, 0x78, 0xB8), Color.FromArgb(0xEE, 0xEE, 0xE4), Color.FromArgb(0xF3, 0xD9, 0x6B),
            Color.FromArgb(0x4C, 0xC3, 0xC9), Color.FromArgb(0xF0, 0x8A, 0x2C), Color.FromArgb(0xDB, 0x2B, 0x2B), Color.FromArgb(0xE0, 0x6B, 0xC8),
        };

        /// <summary>`pixels`: how large the picture is to be, for the map to be as fine.</summary>
        public SatelliteView(Vector3 foot, float pixels, float from = Geostationary, float lens = 0f)
        {
            // (From near by with a lens of its own only so much of the planet is in view, and the map is as much finer.)
            _lens = lens > 0f ? lens : LensOf(from);
            if (lens > 0f)
                Reach = Math.Min(1.7f, (from - 1f) * 0.675f / lens * 2.2f + 0.05f);
            Foot = foot;
            _from = from;
            _right = Vector3.Normalize(Vector3.Cross(-foot, PictureUp));
            _up = Vector3.Cross(_right, -foot);
            _side = Math.Max((int)(pixels * 1.7f / Margin), 64);
            int all = _side * _side;
            _ways = new Vector3[all];
            _top = new float[all];
            _under = new float[all];
            _hides = new float[all];
            _thick = new float[all];
            _veil = new float[all];
            _full = new float[all];
            _kind = new byte[all];
            Parallel.For(0, _side, y =>
            {
                for (int x = 0; x < _side; x++)
                {
                    double u = ((x + 0.5) / _side * 2.0 - 1.0) * Reach, v = (1.0 - (y + 0.5) / _side * 2.0) * Reach, a = Math.Sqrt(u * u + v * v);
                    if (a > Reach)
                        continue;
                    float s = a > 1e-6 ? (float)(Math.Sin(a) / a) : 1f;
                    _ways[x + y * _side] = Foot * (float)Math.Cos(a) + _right * ((float)u * s) + _up * ((float)v * s);
                }
            });
        }

        // Where a direction is on the map, in its spots. `far`: how much longer there the way round the foot is drawn than the way from it.
        private void Spot(Vector3 way, out float x, out float y, out float far)
        {
            float c = MathHelper.Clamp(Vector3.Dot(way, Foot), -1f, 1f), s = (float)Math.Sqrt(1f - c * c);
            far = s > 1e-5f ? (float)Math.Acos(c) / s : 1f;
            x = (Vector3.Dot(way, _right) * far / Reach * 0.5f + 0.5f) * _side - 0.5f;
            y = (0.5f - Vector3.Dot(way, _up) * far / Reach * 0.5f) * _side - 0.5f;
        }

        private delegate float Height(Vector3 off, float far2);

        // Lays a round thing on the map: `height` gives how high it stands at a place so far from its middle (metres over the low ground), `under` its base, `hides` how much of the spot it hides.
        private void Lay(Vector3 way, float radius, float under, float thick, byte kind, Height height, Height hides)
        {
            Spot(way, out float mx, out float my, out float far);
            if (Vector3.Dot(way, Foot) < -0.1f)
                return;
            float half = radius / _low / (2f * Reach) * _side * Math.Max(far, 1f) + 1f;
            int x0 = Math.Max((int)Math.Floor(mx - half), 0), x1 = Math.Min((int)Math.Ceiling(mx + half), _side - 1), y0 = Math.Max((int)Math.Floor(my - half), 0), y1 = Math.Min((int)Math.Ceiling(my + half), _side - 1);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    int n = x + y * _side;
                    if (_ways[n] == Vector3.Zero)
                        continue;
                    Vector3 off = (_ways[n] - way) * _low;
                    float d2 = off.LengthSquared();
                    if (d2 > radius * radius)
                        continue;
                    float high = height(off, d2);
                    float hide = hides == null ? 1f : hides(off, d2);
                    if (hide <= 0.01f)
                        continue;
                    if (kind > _kind[n] && hide > 0.25f)
                        _kind[n] = kind;
                    _thick[n] = Math.Max(_thick[n], thick * hide);
                    _under[n] = Math.Min(_under[n], under);
                    if (high > _top[n])
                        _top[n] = _hides[n] < 0.02f ? high : _top[n] + (high - _top[n]) * Math.Min(hide * 1.5f, 1f);
                    _hides[n] = 1f - (1f - _hides[n]) * (1f - hide);
                }
        }

        /// <summary>The map made of a moment: the conditions, and all the cells there are.</summary>
        public void Build(WeatherMap map, ConditionsView view, CellRule rule, CellSet set, float scale)
        {
            AirModel air = map.SatAir;
            _low = view.LowGround;
            _depth = view.Depth;
            Paint(air);
            if (_land == null)
            {
                _land = new float[_ways.Length];
                Parallel.For(0, _side, y =>
                {
                    for (int n = y * _side, end = n + _side; n < end; n++)
                        _land[n] = _ways[n] == Vector3.Zero ? 0f : Math.Max(Globe.At(air.Land.Height, Globe.W, Globe.H, _ways[n]), 0f);
                });
            }

            Parallel.For(0, _side, y =>
            {
                for (int n = y * _side, end = n + _side; n < end; n++)
                {
                    _top[n] = -1e6f;
                    _under[n] = 1e6f;
                    _hides[n] = _thick[n] = _veil[n] = 0f;
                    _kind[n] = 0;
                    if (_ways[n] == Vector3.Zero)
                        continue;
                    Condition c = view.At(_ways[n]);
                    float fog = MathHelper.Clamp(Globe.At(air.Fog, Globe.W, Globe.H, _ways[n]) * 2f - 0.6f, 0f, 1f);
                    float t = MathHelper.Clamp((c.Low - 0.93f) / 0.065f, 0f, 1f), closing = Math.Max(t * t * (3f - 2f * t), fog);
                    _veil[n] = c.High;
                    _full[n] = c.Low;
                    if (closing <= 0f)
                        continue;
                    float sheet = CellRule.SheetTop(ref c, _depth) * (0.55f + 0.45f * closing);
                    _top[n] = c.Base + sheet;
                    _under[n] = c.Base;
                    _hides[n] = closing;
                    _thick[n] = sheet / _depth * closing;
                    if (closing > 0.25f)
                        _kind[n] = (byte)(fog > 0.5f ? 1 : c.Steady > 0.05f ? 3 : 2);
                }
            });

            var domes = new Dome[CellRule.DomesMost];
            float least = Sky.TestLeast > 0f ? Sky.TestLeast : Math.Max(0.35f * 2f * Reach * _low / _side, 30f);
            _odd = new List<Vector3>();
            Condition[] told = view.New.Cells;
            for (int kind = (int)Sky.TestSizes; kind < 3; kind++)
                for (int n = 0; n < set.Count[kind]; n++)
                {
                    ref Cell cell = ref set.Cells[kind][n];
                    if (Vector3.Dot(cell.Way, Foot) < -0.12f || cell.Radius < 9f && cell.Spread < 9f)
                        continue;
                    int at = WeatherMap.SatCellAt(cell.Way);
                    var one = new WeatherMap.SatCell(ref cell, told[at].Top, air.Land.Height[at], _depth, scale);
                    byte what = (byte)(one.Seen ? one.Storm ? 8 : one.Tower ? 7 : one.Raining ? 6 : one.Grown ? 5 : 4 : told[at].Steady > 0.05f ? 3 : 2);
                    if (one.Spiky || one.Tilted)
                        _odd.Add(cell.Way);
                    int many = rule.Domes(ref cell, least, 2f * least, domes);
                    for (int d = 0; d < many; d++)
                    {
                        Dome dome = domes[d];
                        if (dome.Radius < least && (d > 0 || Sky.TestLeast <= 0f))
                            continue;
                        float r = dome.Radius, basis = cell.Base, high = dome.Height;
                        if (dome.Ball > 0.5f)
                        {
                            // A ball: its top is at Height.
                            float middle = high - r;
                            Lay(Vector3.Normalize(dome.At + dome.Leans * (middle / _low)), r, basis + Math.Max(middle - r, 0f), high / _depth, what, (off, d2) => basis + middle + (float)Math.Sqrt(Math.Max(r * r - d2, 0f)), null);
                            continue;
                        }

                        // A column: it stands on the base, leans, gets narrower and has a round top.
                        float round = Math.Min(high, r), shaft = high - round;
                        int parts = Math.Min((int)(dome.Leans.Length() * shaft / (0.5f * r)), 6);
                        for (int k = parts; k >= 0; k--)
                        {
                            float up = parts == 0 ? 1f : k / (float)parts, z = shaft * up, wide = r * (1f - 0.3f * up * up);
                            bool crown = k == parts;
                            Lay(Vector3.Normalize(dome.At + dome.Leans * (z / _low)), wide * 13f / 12f, basis, high / _depth, what, (off, d2) => basis + z + (crown ? round * (float)Math.Sqrt(Math.Max(1f - d2 / (wide * wide), 0f)) : 0f), (off, d2) => MathHelper.Clamp((1f - (float)Math.Sqrt(d2) / wide) * 6f + 0.5f, 0f, 1f));      // (its rim is soft, half of that inside its edge and half outside: all of it inside, each heap hid a sixth less than it does)
                        }
                    }

                    if (kind < 2)
                        continue;
                    AnvilShape own = rule.DrawAnvil(ref cell);
                    Anvil(own);
                    Anvil(cell.LeftAnvil);
                }

            _lows = new List<KeyValuePair<Vector3, float>>();
            for (int n = 0; n < air.LowCount; n++)
                _lows.Add(new KeyValuePair<Vector3, float>(air.Lows[n].At, air.Lows[n].Size * Math.Max(air.By.LowsSize, 0.1f)));
        }

        // (Its outline and how much there is of it are PSAnvils's, in CloudMaps.hlsl.)
        private void Anvil(AnvilShape a)
        {
            if (a.Amount <= 0.02f || a.Radius <= 9f)
                return;
            float In(Vector3 off)
            {
                float along = Vector3.Dot(off, a.Along), across = (float)Math.Sqrt(Math.Max(off.LengthSquared() - along * along, 0f)), down = MathHelper.Clamp(along / (a.Radius * a.Stretch), 0f, 1f), u = along / (along > 0f ? a.Stretch : 0.7f), v = across / (1f + 0.5f * down);
                return MathHelper.Clamp(1f - (float)Math.Sqrt(u * u + v * v) / a.Radius, 0f, 1f);
            }

            Lay(a.Way, a.Radius * Math.Max(a.Stretch, 1.5f), a.Top - 0.09f * _depth, 0.5f, 9, (off, d2) => a.Top, (off, d2) =>
            {
                float in1 = In(off);
                return 1f - (float)Math.Exp(-1.6f * a.Amount * 3.2f * (1f - 0.4f * a.Old) * in1 * Math.Sqrt(in1));
            });
        }

        // The ground in plain colours (as TourView.Lit has them), for the whole map of the model.
        private void Paint(AirModel air)
        {
            AirGround land = air.Land;
            for (int n = 0; n < Globe.N; n++)
            {
                Vector3 colour = Vector3.Lerp(Vector3.Lerp(new Vector3(0.30f, 0.27f, 0.20f), new Vector3(0.13f, 0.19f, 0.07f), MathHelper.Clamp(land.Water[n], 0f, 1f)), new Vector3(0.50f, 0.38f, 0.22f), MathHelper.Clamp(land.Dust[n], 0f, 1f));
                colour = Vector3.Lerp(colour, new Vector3(0.27f, 0.25f, 0.23f), MathHelper.Clamp(land.Steep[n] * 1.2f - 0.2f, 0f, 1f));
                colour = Vector3.Lerp(colour, new Vector3(0.50f, 0.53f, 0.58f), 0.8f * MathHelper.Clamp(land.Frozen[n], 0f, 1f));
                _ground[n] = colour * (0.75f + 0.25f * MathHelper.Clamp(land.Height[n] / 4000f, 0f, 1f));
            }
        }

        private Vector3 GroundAt(Vector3 way)
        {
            Globe.Place(way, Globe.W, Globe.H, out float x, out float y);
            int x0 = (int)Math.Floor(x), y0 = MathHelper.Clamp((int)Math.Floor(y), 0, Globe.H - 2);
            float fx = x - x0, fy = MathHelper.Clamp(y - y0, 0f, 1f);
            Vector3 At(int cx, int cy) => _ground[(cx & (Globe.W - 1)) + cy * Globe.W];
            return Vector3.Lerp(Vector3.Lerp(At(x0, y0), At(x0 + 1, y0), fx), Vector3.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), fx), fy);
        }

        // How much of the sun's light gets to a height over a spot, past the cloud round it.
        private float Sunlit(Vector3 way, float high, Vector3 sun)
        {
            float up = Vector3.Dot(way, sun);
            if (up < 0.03f)
                return 1f;
            Vector3 toward = (sun - way * up) / (float)Math.Sqrt(Math.Max(1f - up * up, 1e-6f));
            float climbs = up / (float)Math.Sqrt(Math.Max(1f - up * up, 1e-6f)), lit = 1f;
            for (int k = 1; k <= 9; k++)
            {
                float off = _depth * 0.06f * k * (1f + 0.35f * k);
                Spot(Vector3.Normalize(way + toward * (off / _low)), out float x, out float y, out _);
                int n = (int)(x + 0.5f) + (int)(y + 0.5f) * _side;
                if (x < 0f || y < 0f || x >= _side - 1 || y >= _side - 1)
                    break;
                float over = _top[n] - (high + off * climbs);
                if (over > 0f)
                    lit = Math.Min(lit, 1f - 0.75f * _hides[n] * MathHelper.Clamp(over / (0.04f * _depth), 0f, 1f));
            }

            return lit;
        }

        /// <summary>Where a direction, at a height, is in a picture, in pixels; false if it is behind the planet.</summary>
        public bool Where(Vector3 way, float high, int wide, int tall, out float x, out float y)
        {
            Vector3 eye = Foot * (_from * _low), to = way * (_low + high) - eye;
            float ahead = -Vector3.Dot(to, Foot), lensY = 0.675f / _lens, lensX = lensY * wide / tall;
            x = (Vector3.Dot(to, _right) / ahead / lensX * 0.5f + 0.5f) * wide;
            y = (0.5f - Vector3.Dot(to, _up) / ahead / lensY * 0.5f) * tall;
            return Vector3.Dot(way, Foot) > 1f / _from;
        }

        /// <summary>The picture: red, green, blue and full, four bytes a pixel. `kinds`: what the cloud is, in colours, and not how it looks.</summary>
        public byte[] Disc(int wide, int tall, Vector3 sun, bool kinds)
        {
            var bytes = new byte[wide * tall * 4];
            float lensY = 0.675f / _lens, lensX = lensY * wide / tall, shell = _low + 1.35f * _depth;
            Vector3 eye = Foot * (_from * _low);
            Parallel.For(0, tall, py =>
            {
                for (int px = 0; px < wide; px++)
                {
                    Vector3 line = Vector3.Normalize(-Foot + _right * (((px + 0.5f) / wide * 2f - 1f) * lensX) + _up * ((1f - (py + 0.5f) / tall * 2f) * lensY));
                    // (In double: the eye is far off, and the square of that has no digits left for a hill.)
                    double b = (double)eye.X * line.X + (double)eye.Y * line.Y + (double)eye.Z * line.Z, off2 = (double)_from * _from * _low * _low - b * b;
                    Vector3 colour = new Vector3(0.01f, 0.012f, 0.02f);
                    if (off2 < (double)shell * shell)
                    {
                        double enters = -b - Math.Sqrt((double)shell * shell - off2), leaves = off2 < (double)_low * _low ? -b - Math.Sqrt((double)_low * _low - off2) : -b + Math.Sqrt((double)shell * shell - off2);
                        float left = 1f;
                        Vector3 sum = Vector3.Zero;
                        double t = enters;
                        float most = 0f, before = 1f;       // (of the cloud the line is in: how much of what is behind it hides so far, and what was left before it)
                        Vector3 way = Vector3.Zero;
                        int hit = -1;
                        for (int k = 0; k < 220 && t < leaves && left > 0.03f; k++)
                        {
                            Vector3 at = eye + line * (float)t;
                            float r = (float)Math.Sqrt(Math.Max(off2 + (t + b) * (t + b), 1.0)), high = r - _low;
                            way = at / at.Length();
                            Spot(way, out float mx, out float my, out _);
                            int n = MathHelper.Clamp((int)(mx + 0.5f), 0, _side - 1) + MathHelper.Clamp((int)(my + 0.5f), 0, _side - 1) * _side;
                            if (high <= _land[n])
                            {
                                hit = n;
                                break;
                            }

                            if (_top[n] >= high && _under[n] <= high && _hides[n] > 0.01f)
                            {
                                if (_hides[n] > most)
                                {
                                    sum += Cloud(n, way, high, sun, kinds) * (before * (_hides[n] - most));
                                    most = _hides[n];
                                    left = before * (1f - most);
                                }
                            }
                            else if (most > 0f)
                            {
                                most = 0f;
                                before = left;
                            }

                            t += Math.Max(high > _top[n] ? 0.45 * (high - Math.Max(_top[n], _land[n])) : 0.0, _depth * 0.015);
                        }

                        if ((hit >= 0 || off2 < (double)_low * _low) && left > 0.01f)
                        {
                            if (hit < 0)
                                way = Vector3.Normalize(eye + line * (float)(-b - Math.Sqrt((double)_low * _low - off2)));
                            float up = Vector3.Dot(way, sun), day = MathHelper.Clamp(up * 5f + 0.35f, 0f, 1f);
                            Vector3 ground = GroundAt(way), stands = way;
                            Spot(way, out float gx, out float gy, out _);
                            int g = MathHelper.Clamp((int)(gx + 0.5f), 1, _side - 2) + MathHelper.Clamp((int)(gy + 0.5f), 1, _side - 2) * _side;
                            float over = 4f * Reach * _low / _side;
                            Vector3 across = Vector3.Normalize(_right - way * Vector3.Dot(_right, way)), along = Vector3.Normalize(_up - way * Vector3.Dot(_up, way));
                            stands = Vector3.Normalize(way - across * ((_land[g + 1] - _land[g - 1]) / over) - along * ((_land[g - _side] - _land[g + _side]) / over));
                            if (kinds)
                                ground = new Vector3(0.10f, 0.11f, 0.12f) + 0.45f * new Vector3(ground.X + ground.Y + ground.Z) / 3f;
                            else
                            {
                                // (With the air over it: bluer and paler, the more the slanter one looks through it.)
                                float slant = 1f / Math.Max(-Vector3.Dot(line, way), 0.12f);
                                ground = ground * (Math.Max(Vector3.Dot(stands, sun), 0f) * MathHelper.Clamp(up * 8f, 0f, 1f) * Sunlit(way, _land[g], sun) * 0.95f + 0.12f * day);
                                ground = Vector3.Lerp(ground, new Vector3(0.24f, 0.35f, 0.52f) * day * MathHelper.Clamp(0.25f + up, 0f, 1f), 1f - (float)Math.Exp(-0.16f * slant));
                            }

                            ground = Veiled(ground, g, up, kinds);
                            sum += ground * left;
                            left = 0f;
                        }

                        colour = sum + colour * left;
                    }

                    int o = (px + py * wide) * 4;
                    // (As a screen has it: the values above are light.)
                    for (int c = 0; c < 3; c++)
                    {
                        float v = MathHelper.Clamp(c == 0 ? colour.X : c == 1 ? colour.Y : colour.Z, 0f, 1f);
                        bytes[o + c] = (byte)((kinds ? v : (float)Math.Pow(v, 0.62)) * 255f + 0.5f);
                    }

                    bytes[o + 3] = 255;
                }
            });
            if (kinds)
                Marks(bytes, wide, tall);
            return bytes;
        }

        /// <summary>What the cells and the conditions say of each pixel of the picture: how much of the ground on its line low cloud and anvils hide, how much of the sky the high sheet is told to fill where the line comes
        /// down, what kind the cloud is (0: none), and 1 and the share of the sky that low cloud is told to fill there (0: the line does not come to the ground). Four numbers a pixel.</summary>
        public float[] Covers(int wide, int tall)
        {
            var told = new float[wide * tall * 4];
            float lensY = 0.675f / _lens, lensX = lensY * wide / tall, shell = _low + 1.35f * _depth;
            Vector3 eye = Foot * (_from * _low);
            Parallel.For(0, tall, py =>
            {
                for (int px = 0; px < wide; px++)
                {
                    Vector3 line = Vector3.Normalize(-Foot + _right * (((px + 0.5f) / wide * 2f - 1f) * lensX) + _up * ((1f - (py + 0.5f) / tall * 2f) * lensY));
                    double b = (double)eye.X * line.X + (double)eye.Y * line.Y + (double)eye.Z * line.Z, off2 = (double)_from * _from * _low * _low - b * b;
                    if (off2 >= (double)_low * _low)
                        continue;
                    double t = Math.Max(-b - Math.Sqrt((double)shell * shell - off2), 0.0), leaves = -b - Math.Sqrt((double)_low * _low - off2);
                    float left = 1f, before = 1f, most = 0f;
                    int n = 0;
                    byte kind = 0;
                    for (int k = 0; k < 400 && t < leaves; k++)
                    {
                        Vector3 at = eye + line * (float)t;
                        float high = (float)Math.Sqrt(Math.Max(off2 + (t + b) * (t + b), 1.0)) - _low;
                        Spot(at / at.Length(), out float mx, out float my, out _);
                        n = MathHelper.Clamp((int)(mx + 0.5f), 0, _side - 1) + MathHelper.Clamp((int)(my + 0.5f), 0, _side - 1) * _side;
                        if (high <= _land[n])
                            break;
                        if (_top[n] >= high && _under[n] <= high && _hides[n] > 0.01f)
                        {
                            if (_hides[n] > most)
                            {
                                most = _hides[n];
                                left = before * (1f - most);
                            }

                            kind = Math.Max(kind, _kind[n]);
                        }
                        else if (most > 0f)
                        {
                            most = 0f;
                            before = left;
                        }

                        t += Math.Max(high > _top[n] ? 0.45 * (high - Math.Max(_top[n], _land[n])) : 0.0, _depth * 0.008);
                    }

                    int o = (px + py * wide) * 4;
                    told[o] = 1f - left;
                    told[o + 1] = _veil[n];
                    told[o + 2] = kind;
                    told[o + 3] = 1f + _full[n];
                }
            });
            return told;
        }

        private Vector3 Veiled(Vector3 under, int n, float up, bool kinds)
        {
            float veil = 0.42f * MathHelper.Clamp(_veil[n], 0f, 1f);
            return kinds ? Vector3.Lerp(under, new Vector3(0.45f, 0.62f, 0.62f), 0.8f * veil) : Vector3.Lerp(under, new Vector3(0.62f, 0.66f, 0.74f) * MathHelper.Clamp(up * 1.3f + 0.08f, 0f, 1f), veil);
        }

        private Vector3 Cloud(int n, Vector3 way, float high, Vector3 sun, bool kinds)
        {
            // How its top slopes, over two spots each way.
            int x = n % _side, y = n / _side;
            float Top(int cx, int cy) { int at = MathHelper.Clamp(cx, 0, _side - 1) + MathHelper.Clamp(cy, 0, _side - 1) * _side; return Math.Max(_top[at], _top[n] - 0.25f * _depth); }
            float spot = 2f * Reach * _low / _side, sx = (Top(x + 1, y) - Top(x - 1, y)) / (2f * spot), sy = (Top(x, y - 1) - Top(x, y + 1)) / (2f * spot);
            Vector3 across = Vector3.Normalize(_right - way * Vector3.Dot(_right, way)), along = Vector3.Cross(across, way);
            if (Vector3.Dot(along, _up) < 0f)
                along = -along;
            Vector3 stands = Vector3.Normalize(way - (across * sx + along * sy) * 0.6f);
            float up = Vector3.Dot(way, sun), day = MathHelper.Clamp(up * 5f + 0.3f, 0f, 1f), light = MathHelper.Clamp(Vector3.Dot(stands, sun) * 0.8f + 0.2f * up, 0f, 1f);
            if (kinds)
            {
                Color c = KindColours[Math.Max(_kind[n], (byte)1) - 1];
                return Veiled(new Vector3(c.R, c.G, c.B) / 255f * (0.72f + 0.28f * MathHelper.Clamp(Vector3.Dot(stands, Vector3.Normalize(Foot - _right * 0.6f + _up * 0.6f)) * 1.3f, 0f, 1f)), n, up, true);
            }

            // Thick cloud is white, thin cloud is grey; what stands in another's shadow is dark.
            float white = 0.42f + 0.5f * (1f - (float)Math.Exp(-6f * _thick[n]));
            Vector3 lit = new Vector3(1f, 0.985f, 0.96f) * (white * light * Sunlit(way, Math.Max(high, _top[n]) + 0.01f * _depth, sun)) + new Vector3(0.10f, 0.125f, 0.165f) * day;
            return _kind[n] == 9 ? lit : Veiled(lit, n, up, false);
        }

        // The lows (a ring at their strongest wind) and the odd shapes (a small cross).
        private void Marks(byte[] bytes, int wide, int tall)
        {
            void Dot(float x, float y, byte r, byte g, byte b)
            {
                int px = (int)x, py = (int)y;
                if (px < 0 || py < 0 || px >= wide || py >= tall)
                    return;
                int o = (px + py * wide) * 4;
                bytes[o] = r; bytes[o + 1] = g; bytes[o + 2] = b;
            }

            foreach (KeyValuePair<Vector3, float> low in _lows)
            {
                Vector3 east = Conditions.East(low.Key), north = Conditions.North(low.Key);
                for (int k = 0; k < 220; k++)
                {
                    double a = k * Math.PI / 110.0;
                    if (Where(Vector3.Normalize(low.Key + (east * (float)Math.Cos(a) + north * (float)Math.Sin(a)) * low.Value), 0.5f * _depth, wide, tall, out float x, out float y))
                        Dot(x, y, 255, 255, 255);
                }
            }

            foreach (Vector3 one in _odd)
                if (Where(one, 0.5f * _depth, wide, tall, out float x, out float y))
                    for (int k = -4; k <= 4; k++)
                    {
                        Dot(x + k, y + k, 0, 0, 0);
                        Dot(x + k + 1, y + k, 0, 0, 0);
                        Dot(x + k, y - k, 0, 0, 0);
                        Dot(x + k + 1, y - k, 0, 0, 0);
                    }
        }
    }

    // The sheets that the satellite's pictures are put on.
    internal static class SatelliteSheets
    {
        private static readonly Color Back = Color.FromArgb(20, 21, 25), Ink = Color.FromArgb(0xEC, 0xEC, 0xEC), Faint = Color.FromArgb(0xA8, 0xAC, 0xB2);

        private static string F(string how, params object[] with) => string.Format(CultureInfo.InvariantCulture, how, with);

        internal static Bitmap Picture(byte[] rgba, int wide, int tall)
        {
            var bitmap = new Bitmap(wide, tall, PixelFormat.Format32bppArgb);
            BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, wide, tall), ImageLockMode.WriteOnly, bitmap.PixelFormat);
            var row = new byte[wide * 4];
            for (int y = 0; y < tall; y++)
            {
                for (int x = 0; x < wide; x++)
                    for (int b = 0; b < 4; b++)
                        row[x * 4 + b] = rgba[(y * wide + x) * 4 + (b == 3 ? 3 : 2 - b)];
                System.Runtime.InteropServices.Marshal.Copy(row, 0, bits.Scan0 + y * bits.Stride, row.Length);
            }

            bitmap.UnlockBits(bits);
            return bitmap;
        }

        private static void Page(string path, int wide, int tall, Action<System.Drawing.Graphics, Font, Font> draw)
        {
            using (var sheet = new Bitmap(wide, tall, PixelFormat.Format24bppRgb))
            using (System.Drawing.Graphics on = System.Drawing.Graphics.FromImage(sheet))
            using (var big = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var small = new Font("Segoe UI", 13f, GraphicsUnit.Pixel))
            {
                on.Clear(Back);
                on.TextRenderingHint = TextRenderingHint.AntiAlias;
                on.InterpolationMode = InterpolationMode.HighQualityBicubic;
                draw(on, big, small);
                sheet.Save(path, ImageFormat.Png);
            }
        }

        private static void Text(System.Drawing.Graphics on, string text, Font font, Color colour, float x, float y, float wide = 5000f, float tall = 60f)
        {
            using (var brush = new SolidBrush(colour))
                on.DrawString(text, font, brush, new RectangleF(x, y, wide, tall));
        }

        /// <summary>Both sides of the planet as they look, and under them what the cloud is.</summary>
        public static void Discs(string path, string title, string line, byte[][] discs, int side)
        {
            const int Gap = 8, Head = 62, Foot = 50;
            Page(path, 2 * side + 3 * Gap, Head + 2 * (side + Gap) + Foot, (on, big, small) =>
            {
                Text(on, title, big, Ink, Gap, 6);
                Text(on, line, small, Faint, Gap, 28, 2 * side, 34);
                for (int n = 0; n < 4; n++)
                    using (Bitmap one = Picture(discs[n], side, side))
                    {
                        int x = Gap + n % 2 * (side + Gap), y = Head + n / 2 * (side + Gap);
                        on.DrawImageUnscaled(one, x, y);
                        if (n < 2)
                            Text(on, n == 0 ? "one side, 14:00 in the middle" : "the other side, half a day later, 14:00 in the middle", small, Faint, x + 6, y + side - 22, 400);
                        Text(on, "-Y up; east is right", small, Faint, x + 6, y + 4, 200);
                    }

                float at = Gap;
                for (int k = 0; k < SatelliteView.KindNames.Length; k++)
                {
                    using (var brush = new SolidBrush(SatelliteView.KindColours[k]))
                        on.FillRectangle(brush, at, Head + 2 * (side + Gap) + 4, 14, 14);
                    Text(on, SatelliteView.KindNames[k], small, Ink, at + 18, Head + 2 * (side + Gap) + 1, 200);
                    at += 34 + on.MeasureString(SatelliteView.KindNames[k], small).Width;
                }

                Text(on, "white ring: a low, at its strongest wind. Black cross: a spiky cloud or one that leans far. Greenish film: the high veil.", small, Faint, Gap, Head + 2 * (side + Gap) + 24);
            });
        }

        /// <summary>Several moments in a row, with the light held.</summary>
        public static void Hours(string path, string title, List<byte[]> frames, List<string> titles, int side)
        {
            const int Gap = 6, Head = 30, Across = 4;
            int down = (frames.Count + Across - 1) / Across;
            Page(path, Across * (side + Gap) + Gap, Head + down * (side + Gap), (on, big, small) =>
            {
                Text(on, title + " (the light is held)", big, Ink, Gap, 5);
                for (int n = 0; n < frames.Count; n++)
                    using (Bitmap one = Picture(frames[n], side, side))
                    {
                        int x = Gap + n % Across * (side + Gap), y = Head + n / Across * (side + Gap);
                        on.DrawImageUnscaled(one, x, y);
                        Text(on, titles[n], small, Ink, x + 5, y + 3, 100);
                    }
            });
        }

        // The colours of an amount on a flat map: dark for none, then blue to yellow to white.
        private static Color Ramp(double v)
        {
            double t = Math.Min(Math.Max(v, 0.0), 1.0) * 4.0;
            int[][] stops = { new[] { 18, 22, 34 }, new[] { 38, 74, 140 }, new[] { 60, 150, 160 }, new[] { 232, 200, 90 }, new[] { 255, 252, 235 } };
            int n = Math.Min((int)t, 3);
            double f = t - n;
            return Color.FromArgb((int)(stops[n][0] + (stops[n + 1][0] - stops[n][0]) * f), (int)(stops[n][1] + (stops[n + 1][1] - stops[n][1]) * f), (int)(stops[n][2] + (stops[n + 1][2] - stops[n][2]) * f));
        }

        /// <summary>Flat maps of the whole run's mean: where the cloud, the thunder, the anvils and the odd shapes are, and the height of the ground beside them. +Y (the model's north) is up and east is right, unlike the discs.</summary>
        public static void Maps(string path, string title, double days, AirGround land, float[] low, float[] high, float[] thunder, float[] anvils, float[] spikes, int looks, int looksOfCells)
        {
            const int W = Globe.W, H = Globe.H, Gap = 10, Head = 52, Under = 22;
            // (Counted cells are few and stand on single points: they are spread over a few hundred metres to three kilometres, and are to a thousand square kilometres.)
            float[] Spread(float[] counts)
            {
                var into = new float[Globe.N];
                double unit = Globe.Step * Globe.Step * (land.Radius / 1000.0) * (land.Radius / 1000.0);
                for (int n = 0; n < Globe.N; n++)
                    into[n] = (float)(1000.0 * counts[n] / looksOfCells / (unit * Math.Max(Globe.Cos[n / W], 0.02f)));
                Globe.Smooth(into, W, H, Globe.Cos, 0.03f, 2);
                return into;
            }

            var panels = new[]
            {
                Tuple.Create("height of the ground, 0 to 5000 m", land.Height, 5000f, 0f), Tuple.Create("low cloud, 0 to 100% of the time", low, (float)looks, 0f), Tuple.Create("high cloud, 0 to 100%", high, (float)looks, 0f),
                Tuple.Create("ground under thunder, 0 to 0.5%", thunder, 0.005f * looks, 0f), Tuple.Create("anvils at a time to 1000 square km, 0 to 0.5", Spread(anvils), 0.5f, 0f), Tuple.Create("spiky or far leaning clouds at a time to 1000 square km, 0 to 1", Spread(spikes), 1f, 0f),
            };
            Page(path, 2 * W + 3 * Gap, Head + 3 * (H + Under + Gap), (on, big, small) =>
            {
                Text(on, title, big, Ink, Gap, 6);
                Text(on, F("the mean of {0:0.#} days of the planet; +Y up", days), small, Faint, Gap, 27);
                for (int p = 0; p < panels.Length; p++)
                {
                    int x0 = Gap + p % 2 * (W + Gap), y0 = Head + p / 2 * (H + Under + Gap);
                    using (var one = new Bitmap(W, H, PixelFormat.Format24bppRgb))
                    {
                        for (int y = 0; y < H; y++)
                            for (int x = 0; x < W; x++)
                                one.SetPixel(x, y, Ramp(panels[p].Item2[x + y * W] / panels[p].Item3));
                        on.DrawImageUnscaled(one, x0, y0);
                    }

                    using (var pen = new Pen(Color.FromArgb(90, 255, 255, 255)))
                        for (int k = 1; k < 6; k++)
                            on.DrawLine(pen, x0, y0 + H * k / 6, x0 + (k == 3 ? W : 8), y0 + H * k / 6);
                    Text(on, panels[p].Item1, small, Faint, x0, y0 + H + 2, W, 20);
                }
            });
        }

        // How light a picture is, a number for each pixel, evened over so many pixels each way.
        private static float[] Light(byte[] rgba, int wide, int tall, int over)
        {
            var light = new float[wide * tall];
            for (int n = 0; n < light.Length; n++)
                light[n] = (0.3f * rgba[n * 4] + 0.6f * rgba[n * 4 + 1] + 0.1f * rgba[n * 4 + 2]) / 255f;
            for (int pass = 0; pass < 2; pass++)
                light = Evened(light, wide, tall, over);
            return light;
        }

        private static float[] Evened(float[] from, int wide, int tall, int over)
        {
            var mid = new float[from.Length];
            var into = new float[from.Length];
            Parallel.For(0, tall, y =>
            {
                for (int x = 0; x < wide; x++)
                {
                    float sum = 0f;
                    for (int k = -over; k <= over; k++) sum += from[MathHelper.Clamp(x + k, 0, wide - 1) + y * wide];
                    mid[x + y * wide] = sum / (2 * over + 1);
                }
            });
            Parallel.For(0, tall, y =>
            {
                for (int x = 0; x < wide; x++)
                {
                    float sum = 0f;
                    for (int k = -over; k <= over; k++) sum += mid[x + MathHelper.Clamp(y + k, 0, tall - 1) * wide];
                    into[x + y * wide] = sum / (2 * over + 1);
                }
            });
            return into;
        }

        // How far two pictures go together over the disc, -1 to 1; the second one moved by so many pixels, or turned half round.
        private static double Together(float[] a, float[] b, int wide, int tall, int dx, int dy, bool turned)
        {
            double n = 0, sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0, radius = 0.5 * tall / 1.12 * 0.9;
            for (int y = 0; y < tall; y++)
                for (int x = 0; x < wide; x++)
                {
                    double ox = x - 0.5 * wide, oy = y - 0.5 * tall;
                    if (ox * ox + oy * oy > radius * radius)
                        continue;
                    int bx = turned ? wide - 1 - x : x + dx, by = turned ? tall - 1 - y : y + dy;
                    if (bx < 0 || by < 0 || bx >= wide || by >= tall)
                        continue;
                    double u = a[x + y * wide], v = b[bx + by * wide];
                    n++; sa += u; sb += v; saa += u * u; sbb += v * v; sab += u * v;
                }

            return (n * sab - sa * sb) / Math.Sqrt(Math.Max((n * saa - sa * sa) * (n * sbb - sb * sb), 1e-20));
        }

        /// <summary>
        /// The real drawing and the cheap one side by side (path-beside.png), the largest towers and anvils ringed at the same places in both, and in numbers how far they go together: by how light they are, evened over some
        /// 2 km, less the same evened over some 13 km (so that the light from the limb to the middle counts for nothing); beside that the same with the cheap one turned half round or moved aside, which has to come to nothing.
        /// </summary>
        public static string Beside(string path, byte[] cheap, SatelliteView eye, CellSet set, int wide, int tall, Vector3 sun)
        {
            var real = new byte[wide * tall * 4];
            using (var picture = new Bitmap(path))
            using (Bitmap whole = picture.Clone(new Rectangle(0, 0, wide, tall), PixelFormat.Format32bppArgb))
            {
                BitmapData bits = whole.LockBits(new Rectangle(0, 0, wide, tall), ImageLockMode.ReadOnly, whole.PixelFormat);
                System.Runtime.InteropServices.Marshal.Copy(bits.Scan0, real, 0, real.Length);
                whole.UnlockBits(bits);
                for (int n = 0; n < real.Length; n += 4)
                {
                    byte blue = real[n];
                    real[n] = real[n + 2];
                    real[n + 2] = blue;
                }
            }

            int fine = Math.Max(tall / 160, 1), broad = Math.Max(tall / 24, 2);
            float[] Of(byte[] one)
            {
                float[] a = Light(one, wide, tall, fine), b = Light(one, wide, tall, broad);
                for (int n = 0; n < a.Length; n++) a[n] -= b[n];
                return a;
            }

            float[] ours = Of(cheap), theirs = Of(real);
            double same = Together(theirs, ours, wide, tall, 0, 0, false), turned = Together(theirs, ours, wide, tall, 0, 0, true), aside = 0.0, best = -1.0;
            int at = tall / 14, bestX = 0, bestY = 0;
            foreach (int[] by in new[] { new[] { at, 0 }, new[] { -at, 0 }, new[] { 0, at }, new[] { 0, -at }, new[] { at, at }, new[] { -at, -at } })
                aside = Math.Max(aside, Math.Abs(Together(theirs, ours, wide, tall, by[0], by[1], false)));
            for (int dy = -12; dy <= 12; dy += 2)
                for (int dx = -12; dx <= 12; dx += 2)
                {
                    double one = Together(theirs, ours, wide, tall, dx, dy, false);
                    if (one > best) { best = one; bestX = dx; bestY = dy; }
                }

            float metres = 2f * 1.12f * WeatherMap.TourAir.Land.Radius / tall;

            // The greatest of the storms in view, and how much lighter than what is round them each picture is there.
            var great = new List<KeyValuePair<float, PointF>>();
            for (int n = 0; n < set.Count[2]; n++)
            {
                ref Cell c = ref set.Cells[2][n];
                bool cap = c.OwnAnvil.Amount > 0.3f;
                if (c.Radius < 200f && !cap)
                    continue;
                Vector3 way = cap ? c.OwnAnvil.Way : c.Way;
                if (Vector3.Dot(way, eye.Foot) > 0.45f && Vector3.Dot(way, sun) > 0.2f && eye.Where(way, cap ? c.OwnAnvil.Top : c.Base + c.Height, wide, tall, out float x, out float y))
                    great.Add(new KeyValuePair<float, PointF>(cap ? c.OwnAnvil.Radius * c.OwnAnvil.Amount * 2f : c.Height * 0.4f, new PointF(x, y)));
            }

            great = great.OrderByDescending(p => p.Key).Take(24).ToList();
            double Lighter(float[] of) => great.Count == 0 ? 0.0 : great.Average(p => of[MathHelper.Clamp((int)p.Value.X, 0, wide - 1) + MathHelper.Clamp((int)p.Value.Y, 0, tall - 1) * wide]);
            double Spread(float[] of) => Math.Sqrt(of.Average(v => (double)v * v));

            int side = tall;
            Page(path.Substring(0, path.Length - 4) + "-beside.png", 2 * side + 24, side + 60, (on, big, small) =>
            {
                Text(on, "left: the real drawing. Right: the cheap view through the same camera. Ringed: the same 24 greatest storms and anvils", big, Ink, 8, 6);
                Text(on, F("they go together by {0:0.00} (1: the same; the cheap one turned half round {1:0.00}, moved aside {2:0.00})", same, turned, aside), small, Faint, 8, 27);
                for (int k = 0; k < 2; k++)
                    using (Bitmap one = Picture(k == 0 ? real : cheap, wide, tall))
                    using (var pen = new Pen(Color.FromArgb(255, 220, 60), 1.3f))
                    {
                        int x0 = 8 + k * (side + 8), from = (wide - side) / 2;
                        on.DrawImage(one, new Rectangle(x0, 50, side, side), new Rectangle(from, 0, side, side), GraphicsUnit.Pixel);
                        foreach (KeyValuePair<float, PointF> p in great)
                            on.DrawEllipse(pen, x0 + p.Value.X - from - 13f, 50 + p.Value.Y - 13f, 26f, 26f);
                    }
            });
            return F("\nthe cheap view beside it: they go together by {0:0.000}; the cheap one turned half round {1:0.000}; moved aside by {2:0} km {3:0.000}; it fits best moved by {4}, {5} pixels of {6:0} m ({7:0.000}); at the {8} greatest storms the real one is lighter than round about by {9:0.0} of its usual unevenness, the cheap one by {10:0.0}",
                same, turned, at * metres / 1000f, aside, bestX, bestY, metres, best, great.Count, Lighter(theirs) / Math.Max(Spread(theirs), 1e-6), Lighter(ours) / Math.Max(Spread(ours), 1e-6));
        }

        /// <summary>Pictures of several runs on one sheet, each with its line: for laying runs side by side. `crop`: only the upper left part of each, so many pixels (0: all of it).</summary>
        public static void Gather(string[] paths, string[] lines, string title, string into, int across, int wide, int cropWide, int cropTall, int cropX, int cropY)
        {
            const int Gap = 8, Head = 32, Under = 40;
            int tall = wide * cropTall / cropWide, down = (paths.Length + across - 1) / across;
            Page(into, across * (wide + Gap) + Gap, Head + down * (tall + Under + Gap), (on, big, small) =>
            {
                Text(on, title, big, Ink, Gap, 6);
                for (int n = 0; n < paths.Length; n++)
                {
                    int x = Gap + n % across * (wide + Gap), y = Head + n / across * (tall + Under + Gap);
                    if (System.IO.File.Exists(paths[n]))
                        using (var one = new Bitmap(paths[n]))
                            on.DrawImage(one, new Rectangle(x, y, wide, tall), new Rectangle(cropX, cropY, cropWide, cropTall), GraphicsUnit.Pixel);
                    Text(on, lines[n], small, Ink, x, y + tall + 2, wide, Under);
                }
            });
        }
    }

    internal sealed partial class WeatherMap
    {
        internal AirModel SatAir => _air;
        internal static int SatCellAt(Vector3 way) => SatPlaces.Cell(way);
    }
}
