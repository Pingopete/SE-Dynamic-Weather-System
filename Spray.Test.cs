using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The haze of splashes looked at and measured outside the game (tools\spray-check.ps1): a made-up base on made-up country, a deck with a hangar open to one side, a building and a railing, a ship on her legs, people at
    /// 25, 40 and 60 metres, grass, trees and dark hills, in a picture of the sky with all that is laid over the world and all that falls (Sky.Picture). What keeps the rain off is as the game would have it for that country.
    /// Its places are metres east, up and north of a place on the ground at the middle of the deck.
    /// </summary>
    internal static unsafe partial class Sky
    {
        public static float TestSpray = 0f;             // over 0: Sky.Picture is of this country, from the place of this number (SprayViews, from 1)
        public static string TestSprayWhat = "", TestSpraySaid = "", TestSprayOut = "";
        public static float TestSprayUp = 0f;           // a camera so much higher than the place says, metres
        public static float TestSprayDown = 0f, TestSprayTurned = 0f;       // and one that looks so much further down, and is turned so much further round, degrees
        public static float TestSprayGrass = 1f;        // the grass so many times as high (1: a foot at the most)
        private static bool SprayOn => TestSpray > 0.5f;

        private struct SprayView
        {
            public string Name;
            public Vector3 Eye;         // metres; Y: over what is solid under it
            public float Turned, Down;  // degrees east of north, and below level
            public bool Night;
        }

        private static readonly SprayView[] SprayViews =
        {
            new SprayView { Name = "deck", Eye = new Vector3(3f, 1.7f, -13f), Turned = -8f, Down = 3.5f },
            new SprayView { Name = "people", Eye = new Vector3(1f, 1.7f, 19f), Turned = 7f, Down = 3f },
            new SprayView { Name = "country", Eye = new Vector3(-60f, 1.7f, 30f), Turned = -28f, Down = 2f },
            new SprayView { Name = "above", Eye = new Vector3(0f, 16f, -24f), Turned = 4f, Down = 47f },
            new SprayView { Name = "roof", Eye = new Vector3(-17.5f, 1.7f, 3.2f), Turned = 74f, Down = 3f },
            new SprayView { Name = "night", Eye = new Vector3(3f, 1.7f, -13f), Turned = -8f, Down = 3.5f, Night = true },
            new SprayView { Name = "field", Eye = new Vector3(-60f, 1.7f, 60f), Turned = -60f, Down = 6f },
            new SprayView { Name = "roof-top", Eye = new Vector3(-13f, 7.5f, -10f), Turned = -3f, Down = 8f },
            new SprayView { Name = "walk", Eye = new Vector3(2f, 1.7f, 17f), Turned = 6f, Down = 9f },
        };

        private static SprayView SprayFrom => SprayViews[MathHelper.Clamp((int)TestSpray, 1, SprayViews.Length) - 1];

        // ---- the country ------------------------------------------------------------------------------------------------------------

        private const float DeckTop = 1.25f, ShipZ = 58f, ShipX = 15f;

        private enum SprayKind : byte { Sky, Deck, Wall, Metal, Hull, Glass, Lamp, Ground, Grass, Leaf, Trunk, Man }

        private struct SprayBox { public BoundingBox Box; public SprayKind Kind; public bool Rail; }

        private sealed class SprayRound         // something not made of boxes: a ball drawn out along its axes, or an upright post
        {
            public Vector3 Middle, Half;
            public bool Post;
            public SprayKind Kind;
            public float Rough;                 // of leaves: how ragged its edge is
        }

        private static List<SprayBox> _sprayBoxes;
        private static List<SprayRound> _sprayRounds;
        private static readonly Vector3 HangarLamp = new Vector3(-9f, DeckTop + 4.2f, 6f), YardLampA = new Vector3(8f, DeckTop + 4.4f, 2.4f), YardLampB = new Vector3(-2f, 4.5f, 24f), ShipLamp = new Vector3(ShipX - 3f, 3.6f, ShipZ - 7f);

        // The grid that keeps the rain off: cells of 2.5 m. Its first cell begins here.
        private static readonly Vector3I SprayDims = new Vector3I(26, 8, 44);
        private static readonly Vector3 SprayFirst = new Vector3(-32.5f, -1.25f, -27.5f);

        private static void SprayMake()
        {
            if (_sprayBoxes != null)
                return;
            _sprayBoxes = new List<SprayBox>();
            _sprayRounds = new List<SprayRound>();
            Action<SprayKind, float, float, float, float, float, float> add = (kind, x0, y0, z0, x1, y1, z1) => _sprayBoxes.Add(new SprayBox { Kind = kind, Box = new BoundingBox(new Vector3(x0, y0, z0), new Vector3(x1, y1, z1)) });
            float d = DeckTop;
            add(SprayKind.Deck, -20f, -1.25f, -15f, 20f, d, 15f);
            // The hangar: open to the east.
            add(SprayKind.Wall, -20f, d, 0f, -7.5f, d + 5f, 0.625f);
            add(SprayKind.Wall, -20f, d, 11.875f, -7.5f, d + 5f, 12.5f);
            add(SprayKind.Wall, -20f, d, 0.625f, -19.375f, d + 5f, 11.875f);
            add(SprayKind.Metal, -20f, d + 5f, 0f, -7.5f, d + 5.625f, 12.5f);
            // The building, with a door in shade and dark windows.
            add(SprayKind.Wall, 7.5f, d, 2.5f, 17.5f, d + 3.75f, 12.5f);
            add(SprayKind.Metal, 8.75f, d + 3.75f, 3.75f, 13.75f, d + 5.625f, 8.75f);
            foreach (float x in new[] { 8.6f, 11.1f, 13.6f })
                add(SprayKind.Glass, x, d + 1.4f, 2.44f, x + 1.7f, d + 2.6f, 2.5f);
            add(SprayKind.Metal, 15.3f, d + 5.6f, 9.3f, 15.6f, d + 13f, 9.6f);
            // Crates, and a low wall.
            add(SprayKind.Metal, 0.625f, d, 6.25f, 2.5f, d + 1.25f, 7.5f);
            add(SprayKind.Metal, 2.5f, d, 6.875f, 3.75f, d + 0.625f, 8.125f);
            add(SprayKind.Wall, -5f, d, -7.5f, -3.75f, d + 1.25f, -5f);
            // The railing along the north edge.
            for (int n = 0; n <= 16; n++)
                _sprayBoxes.Add(new SprayBox { Kind = SprayKind.Metal, Rail = true, Box = new BoundingBox(new Vector3(-20f + n * 2.5f - 0.03f, d, 14.8f), new Vector3(-20f + n * 2.5f + 0.03f, d + 1.05f, 14.86f)) });
            foreach (float high in new[] { 0.55f, 1.05f })
                _sprayBoxes.Add(new SprayBox { Kind = SprayKind.Metal, Rail = true, Box = new BoundingBox(new Vector3(-20f, d + high - 0.03f, 14.8f), new Vector3(20f, d + high + 0.03f, 14.86f)) });
            // The ship, on her legs.
            float sx = ShipX, sz = ShipZ;
            add(SprayKind.Hull, sx - 3.75f, 1.875f, sz - 7.5f, sx + 3.75f, 4.375f, sz + 7.5f);
            add(SprayKind.Hull, sx - 2.5f, 4.375f, sz - 5f, sx + 2.5f, 5.625f, sz + 5f);
            add(SprayKind.Glass, sx - 1.875f, 3.125f, sz - 9.375f, sx + 1.875f, 4.375f, sz - 7.5f);
            add(SprayKind.Metal, sx - 7.5f, 2.5f, sz + 0.625f, sx - 3.75f, 3.75f, sz + 6.25f);
            add(SprayKind.Metal, sx + 3.75f, 2.5f, sz + 0.625f, sx + 7.5f, 3.75f, sz + 6.25f);
            foreach (float x in new[] { sx - 3.2f, sx + 2.6f })
                foreach (float z in new[] { sz - 6.2f, sz + 5.6f })
                {
                    add(SprayKind.Metal, x, -0.3f, z, x + 0.6f, 1.875f, z + 0.6f);
                    add(SprayKind.Metal, x - 0.3f, -0.3f, z - 0.3f, x + 0.9f, 0.18f, z + 0.9f);
                }

            // People.
            SprayMan(0.2f, 44f, 0f);
            SprayMan(6.5f, 59f, 0.4f);
            SprayMan(4.6f, 60.2f, 1.1f);
            SprayMan(1.5f, 79f, 0.2f);
            SprayMan(5.5f, 3.4f, 0.2f);

            // Trees: a belt of them north and west, thinner near by, and the wood on the hills behind.
            var chance = new Random(11);
            for (int n = 0; n < 520; n++)
            {
                double a = -1.9 + 2.75 * chance.NextDouble(), far = n < 26 ? 62 + 40 * chance.NextDouble() : 105 + 330 * Math.Pow(chance.NextDouble(), 0.8);
                float x = -20f + (float)(Math.Sin(a) * far), z = 20f + (float)(Math.Cos(a) * far);
                if (Math.Abs(x - ShipX) < 16f && z < ShipZ + 30f || (x + 60f) * (x + 60f) + (z - 60f) * (z - 60f) < 50f * 50f)
                    continue;
                SprayTree(x, z, 6f + 7f * (float)chance.NextDouble(), chance);
            }

            SprayBins();
        }

        private static void SprayMan(float x, float z, float turned)
        {
            float y = SprayGround(x, z);
            if (Math.Abs(x) < 20f && Math.Abs(z) < 15f)
                y = DeckTop;
            float c = (float)Math.Cos(turned), s = (float)Math.Sin(turned);
            Action<float, float, float, Vector3, bool> part = (side, high, on, half, post) => _sprayRounds.Add(new SprayRound { Kind = SprayKind.Man, Post = post, Middle = new Vector3(x + side * c + on * s, y + high, z - side * s + on * c), Half = half });
            part(-0.13f, 0.43f, 0.05f, new Vector3(0.095f, 0.45f, 0.11f), true);
            part(0.13f, 0.43f, -0.06f, new Vector3(0.095f, 0.45f, 0.11f), true);
            part(-0.13f, 0.06f, 0.1f, new Vector3(0.09f, 0.07f, 0.17f), false);
            part(0.13f, 0.06f, 0f, new Vector3(0.09f, 0.07f, 0.17f), false);
            part(0f, 1.15f, 0f, new Vector3(0.25f, 0.4f, 0.19f), false);
            part(0f, 1.22f, -0.17f, new Vector3(0.2f, 0.28f, 0.13f), false);
            part(-0.31f, 1.1f, 0.02f, new Vector3(0.075f, 0.36f, 0.09f), false);
            part(0.31f, 1.1f, 0.02f, new Vector3(0.075f, 0.36f, 0.09f), false);
            part(0f, 1.66f, 0f, new Vector3(0.15f, 0.17f, 0.17f), false);
        }

        private static void SprayTree(float x, float z, float tall, Random chance)
        {
            float y = SprayGround(x, z);
            _sprayRounds.Add(new SprayRound { Kind = SprayKind.Trunk, Post = true, Middle = new Vector3(x, y + tall * 0.2f, z), Half = new Vector3(0.018f * tall, tall * 0.25f, 0.018f * tall) });
            float wide = tall * (0.2f + 0.08f * (float)chance.NextDouble());
            for (int k = 0; k < 4; k++)
            {
                float up = 0.26f + 0.2f * k;
                _sprayRounds.Add(new SprayRound { Kind = SprayKind.Leaf, Rough = 0.5f, Middle = new Vector3(x + 0.05f * tall * (float)(chance.NextDouble() - 0.5), y + tall * up, z), Half = new Vector3(wide * (1.02f - 0.24f * k), tall * 0.17f, wide * (1.02f - 0.24f * k)) });
            }
        }

        private static float SprayBump(float x, float z, float wide, float turn) => (float)(Math.Sin((x * Math.Cos(turn) + z * Math.Sin(turn)) / wide + 1.7 * Math.Sin((x * Math.Sin(turn) - z * Math.Cos(turn)) / (wide * 1.9f) + turn * 3f)) * Math.Cos((z * Math.Cos(turn * 1.3f) - x * Math.Sin(turn * 1.3f)) / (wide * 1.3f) + turn));

        private static float SprayStep(float from, float to, float x) { float t = MathHelper.Clamp((x - from) / (to - from), 0f, 1f); return t * t * (3f - 2f * t); }

        // How high the ground stands. Nearly flat round the deck, rolling further off, hills beyond.
        private static float SprayGround(float x, float z)
        {
            float far = (float)Math.Sqrt(x * x + z * z), rolls = SprayStep(18f, 90f, far);
            float h = 0.05f * SprayBump(x, z, 1.3f, 0.4f) + 0.09f * SprayBump(x, z, 4.1f, 1.9f) + (0.1f + 0.35f * rolls) * SprayBump(x, z, 14f, 0.9f) + 1.6f * rolls * SprayBump(x, z, 43f, 2.6f);
            float hills = SprayStep(170f, 640f, far + 60f * SprayBump(x, z, 120f, 1.2f)) * (z > -100f ? 1f : 0.4f);
            h += hills * (46f + 22f * SprayBump(x, z, 150f, 0.3f) + 5f * SprayBump(x, z, 37f, 1.1f));
            return h - far * far * (1f / 120000f);
        }

        // Where grass grows: over 0. (Round the base it is trodden down, and there are bare patches everywhere.)
        private static float SprayGrassAt(float x, float z)
        {
            float far = (float)Math.Sqrt(x * x + z * z);
            return SprayStep(26f, 60f, far + 8f * SprayBump(x, z, 9f, 2.2f)) - 0.42f + 0.55f * SprayBump(x, z, 11f, 0.7f) + 0.25f * SprayBump(x, z, 2.7f, 1.4f);
        }

        // For each half degree round the camera, what is there; made again for each place it is at.
        private static List<int>[] _sprayBinned;
        private static Vector3 _sprayBinsAt;

        private static void SprayBins() => SprayBins(Vector3.Zero);

        private static void SprayBins(Vector3 eye)
        {
            _sprayBinsAt = eye;
            var bins = new List<int>[720];
            for (int n = 0; n < bins.Length; n++)
                bins[n] = new List<int>();
            for (int n = 0; n < _sprayRounds.Count; n++)
            {
                SprayRound one = _sprayRounds[n];
                float x = one.Middle.X - eye.X, z = one.Middle.Z - eye.Z, far = (float)Math.Sqrt(x * x + z * z), wide = Math.Max(one.Half.X, one.Half.Z) * 1.1f;
                int middle = (int)Math.Floor((Math.Atan2(x, z) / Math.PI + 1.0) * 360.0), half = far > wide ? (int)Math.Ceiling(Math.Asin(wide / far) / Math.PI * 360.0) + 1 : 360;
                for (int k = -Math.Min(half, 359); k <= Math.Min(half, 360); k++)
                    bins[(middle + k + 1440) % 720].Add(n);
            }

            _sprayBinned = bins;
        }

        private struct SprayHit
        {
            public float Far;           // along the line, in its own lengths; under 0: nothing
            public Vector3 Normal;
            public SprayKind Kind;
            public float Shade;
        }

        private static float SprayNoise(float x, float y, float z)
        {
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y), iz = (int)Math.Floor(z);
            float fx = x - ix, fy = y - iy, fz = z - iz;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy); fz = fz * fz * (3f - 2f * fz);
            float a = MathHelper.Lerp(MathHelper.Lerp(SprayDice(ix, iy, iz), SprayDice(ix + 1, iy, iz), fx), MathHelper.Lerp(SprayDice(ix, iy + 1, iz), SprayDice(ix + 1, iy + 1, iz), fx), fy);
            float b = MathHelper.Lerp(MathHelper.Lerp(SprayDice(ix, iy, iz + 1), SprayDice(ix + 1, iy, iz + 1), fx), MathHelper.Lerp(SprayDice(ix, iy + 1, iz + 1), SprayDice(ix + 1, iy + 1, iz + 1), fx), fy);
            return MathHelper.Lerp(a, b, fz);
        }

        private static float SprayDice(int x, int y, int z)
        {
            uint h = unchecked((uint)(x * 374761393 + y * 668265263 + z * 1274126177));
            h = unchecked((h ^ h >> 13) * 1274126177u);
            return ((h ^ h >> 16) & 0xFFFF) / 65535f;
        }

        // How far the made-up ship in flight of the checks has gone, and whether she is there.
        private static Vector3 _spraySail;
        private static bool _spraySails;
        private static readonly BoundingBox SprayDeckAloft = new BoundingBox(new Vector3(-10f, 6f, 25f), new Vector3(10f, 7.25f, 45f));

        private static SprayHit SprayLook(Vector3 from, Vector3 way, float pixel, bool boxesAlone = false)
        {
            var hit = new SprayHit { Far = -1f, Shade = 1f };
            var ray = new Ray(from, way);
            foreach (SprayBox one in _sprayBoxes)
            {
                float? at = one.Box.Intersects(ray);
                if (at > 1e-3f && (hit.Far < 0f || at.Value < hit.Far))
                    hit = SprayOnBox(one.Box, from, way, at.Value, one.Kind);
            }

            if (_spraySails)
            {
                var box = new BoundingBox(SprayDeckAloft.Min + _spraySail, SprayDeckAloft.Max + _spraySail);
                float? at = box.Intersects(ray);
                if (at > 1e-3f && (hit.Far < 0f || at.Value < hit.Far))
                    hit = SprayOnBox(box, from, way, at.Value, SprayKind.Hull);
            }

            if (boxesAlone)
                return hit;

            foreach (int n in _sprayBinned[(int)Math.Floor((Math.Atan2(way.X, way.Z) / Math.PI + 1.0) * 360.0) % 720])
            {
                SprayRound one = _sprayRounds[n];
                Vector3 o = from - one.Middle, oo = new Vector3(o.X / one.Half.X, o.Y / one.Half.Y, o.Z / one.Half.Z), dd = new Vector3(way.X / one.Half.X, way.Y / one.Half.Y, way.Z / one.Half.Z);
                float a, b, c;
                if (one.Post) { a = dd.X * dd.X + dd.Z * dd.Z; b = oo.X * dd.X + oo.Z * dd.Z; c = oo.X * oo.X + oo.Z * oo.Z - 1f; }
                else { a = dd.LengthSquared(); b = Vector3.Dot(oo, dd); c = oo.LengthSquared() - 1f; }
                float k = b * b - a * c;
                if (k <= 0f)
                    continue;
                float t = (-b - (float)Math.Sqrt(k)) / a;
                if (t <= 1e-3f || hit.Far > 0f && t >= hit.Far)
                    continue;
                Vector3 on = oo + dd * t;
                if (one.Post && Math.Abs(on.Y) > 1f)
                    continue;
                var normal = Vector3.Normalize(new Vector3(on.X / one.Half.X, one.Post ? 0f : on.Y / one.Half.Y, on.Z / one.Half.Z));
                float shade = 1f;
                if (one.Kind == SprayKind.Leaf)
                {
                    // (Ragged: the more so the nearer its rim the line meets it.)
                    Vector3 place = from + way * t;
                    float rough = SprayNoise(place.X * 3.1f, place.Y * 3.1f, place.Z * 3.1f) * 0.6f + SprayNoise(place.X * 9f, place.Y * 9f, place.Z * 9f) * 0.4f, rim = Math.Abs(Vector3.Dot(normal, way)) / way.Length();
                    if (rough > 0.32f + 0.9f * rim)
                        continue;
                    shade = 0.55f + 0.9f * rough;
                }

                hit = new SprayHit { Far = t, Normal = normal, Kind = one.Kind, Shade = shade };
            }

            // The ground, in steps that go with how high the line is over it.
            float step, was = 0.3f, most = hit.Far > 0f ? hit.Far : 1500f, over = from.Y + way.Y * was - SprayGround(from.X + way.X * was, from.Z + way.Z * was);
            for (float t = was; t < most && over > 0f; was = t)
            {
                step = Math.Max(Math.Max(over * 0.55f / Math.Max(-way.Y + 0.3f, 0.05f), 0.012f * t), 0.05f);
                t = Math.Min(t + step, most);
                float now = from.Y + way.Y * t - SprayGround(from.X + way.X * t, from.Z + way.Z * t);
                if (now <= 0f)
                {
                    float lo = was, hi = t;
                    for (int k = 0; k < 14; k++)
                    {
                        float m = 0.5f * (lo + hi);
                        if (from.Y + way.Y * m - SprayGround(from.X + way.X * m, from.Z + way.Z * m) > 0f) lo = m; else hi = m;
                    }

                    float x = from.X + way.X * hi, z = from.Z + way.Z * hi, e = Math.Max(0.03f, 0.5f * pixel * hi);
                    var normal = Vector3.Normalize(new Vector3(SprayGround(x - e, z) - SprayGround(x + e, z), 2f * e, SprayGround(x, z - e) - SprayGround(x, z + e)));
                    hit = new SprayHit { Far = hi, Normal = normal, Kind = SprayKind.Ground, Shade = 1f };
                    float grows = SprayGrassAt(x, z);
                    if (grows > 0f)
                    {
                        // (Grass: a blade stands a little before the ground, at another place in every pixel.)
                        float blade = SprayNoise(x * 23f, z * 23f, 3f), tuft = SprayNoise(x * 2.1f, z * 2.1f, 9f), high = 0.28f * TestSprayGrass * MathHelper.Clamp(grows * 3f, 0f, 1f) * (0.4f + 0.6f * tuft) * blade;
                        if (blade > 0.34f || grows > 0.12f)
                        {
                            hit.Kind = SprayKind.Grass;
                            hit.Shade = 0.45f + 0.75f * blade * (0.6f + 0.6f * tuft);
                            hit.Far = Math.Max(hi - high / Math.Max(-way.Y + 0.25f, 0.1f), 0.2f);
                        }
                    }

                    break;
                }

                over = now;
                if (t >= most)
                    break;
            }

            return hit;
        }

        private static SprayHit SprayOnBox(BoundingBox box, Vector3 from, Vector3 way, float at, SprayKind kind)
        {
            Vector3 on = from + way * at, low = Vector3.Abs(on - box.Min), high = Vector3.Abs(on - box.Max);
            float least = Math.Min(low.Min(), high.Min());
            Vector3 normal = low.X == least ? Vector3.Left : high.X == least ? Vector3.Right : low.Y == least ? Vector3.Down : high.Y == least ? Vector3.Up : low.Z == least ? Vector3.Forward : Vector3.Backward;
            return new SprayHit { Far = at, Normal = normal, Kind = kind, Shade = 1f };
        }

        // ---- the camera, and what it sees ---------------------------------------------------------------------------------------------

        private static Vector3 _sprayEast, _sprayUp, _sprayNorth;
        private static readonly Vector3D SprayAt = new Vector3D(813211.7, -120443.2, 45127.9);

        private static Vector3 SprayWorld(Vector3 v) => _sprayEast * v.X + _sprayUp * v.Y + _sprayNorth * v.Z;
        private static Vector3 SprayOwn(Vector3 v) => new Vector3(Vector3.Dot(v, _sprayEast), Vector3.Dot(v, _sprayUp), Vector3.Dot(v, _sprayNorth));

        // Where the camera is, metres: it walks over the ground and over the deck, at one height over either.
        private static Vector3 SprayEye(Vector3 gone)
        {
            SprayView view = SprayFrom;
            Vector3 went = SprayOwn(gone), eye = view.Eye + went;
            bool deck = Math.Abs(eye.X) < 20f && Math.Abs(eye.Z) < 15f;
            eye.Y += (deck ? DeckTop : 0f) + TestSprayUp + (view.Eye.Y < 3f && !deck ? SprayGround(eye.X, eye.Z) : 0f);
            return eye;
        }

        // The way it looks at first. (`north`, `up`: where it stands.)
        private static Vector3 SprayAhead(Vector3 north, Vector3 up)
        {
            SprayView view = SprayFrom;
            Vector3 east = Vector3.Normalize(Vector3.Cross(up, north));     // (to the left of who looks north: the made-up planet's own way round)
            Vector3 level = north * (float)Math.Cos(MathHelper.ToRadians(view.Turned + TestSprayTurned)) + east * (float)Math.Sin(MathHelper.ToRadians(view.Turned + TestSprayTurned));
            return level * (float)Math.Cos(MathHelper.ToRadians(view.Down + TestSprayDown)) - up * (float)Math.Sin(MathHelper.ToRadians(view.Down + TestSprayDown));
        }

        private sealed class SprayPicture : IDisposable
        {
            public int Wide, Tall;
            public Vector3[] Normals;
            public byte[] Kinds;
            public float[] Shade, Open;         // Open: how much of the sky a place has over it, 0 to 1
            public Texture2D Lies, Cut;
            public ShaderResourceView LiesView, CutView;

            public SprayPicture(Device device, int wide, int tall)
            {
                Wide = wide; Tall = tall;
                Normals = new Vector3[wide * tall]; Kinds = new byte[wide * tall]; Shade = new float[wide * tall]; Open = new float[wide * tall];
                var d = new Texture2DDescription { Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R10G10B10A2_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource };
                Lies = new Texture2D(device, d); LiesView = new ShaderResourceView(device, Lies);
                d.Format = Format.R8G8B8A8_UNorm;
                Cut = new Texture2D(device, d); CutView = new ShaderResourceView(device, Cut);
            }

            public void Dispose() { CutView.Dispose(); Cut.Dispose(); LiesView.Dispose(); Lies.Dispose(); }
        }

        private static SprayPicture _spraySeen;
        private static float[] _spraySheets, _sprayPainted;
        private static Vector3 _sprayPaintedAt, _sprayPaintedOn;
        private static Vector3 _sprayEyeNow, _sprayStood, _sprayLooked;
        private static bool _sprayKeepsDue;
        private static float[] _sprayDepths;
        // What the light on a white sheet is taken times for the country: with it a grey deck stands under a sky of rain as the game shows it (about a fifth as bright as the sky low down, by the owner's own pictures).
        public static float TestSprayLight = 5f;
        // And the rain of the picture's own map times this, for rain as hard as it gets.
        public static float TestSprayRain = 1f;

        private static void SpraySee(Device device, DeviceContext context, float[] depths, int wide, int tall, float lensX, float lensY, Vector3 right, Vector3 up, Vector3 forward, Vector3 gone, Vector3 east, Vector3 out_, Vector3 north)
        {
            _sprayEast = east; _sprayUp = out_; _sprayNorth = north;
            SprayMake();
            if (_spraySeen != null && _spraySeen.Lies.Device.NativePointer == device.NativePointer && _spraySeen.Wide == wide && _spraySeen.Tall == tall && ReferenceEquals(_sprayDepths, depths) && _sprayStood == gone && _sprayLooked == forward && !_spraySails)
                return;
            _sprayStood = gone;
            _sprayDepths = depths;
            _sprayLooked = forward;
            _sprayKeepsDue = true;
            Vector3 eye = _sprayEyeNow = SprayEye(gone);
            SprayBins(eye);
            if (_spraySeen == null || _spraySeen.Wide != wide || _spraySeen.Tall != tall || _spraySeen.Lies.Device.NativePointer != device.NativePointer)
            {
                _spraySeen?.Dispose();
                _spraySeen = new SprayPicture(device, wide, tall);
            }

            SprayPicture into = _spraySeen;
            Vector3 r = SprayOwn(right), u = SprayOwn(up), f = SprayOwn(forward);
            var lies = new uint[wide * tall];
            var cut = new uint[wide * tall];
            var overs = new[] { new Vector3(0f, 1f, 0.03f), new Vector3(0.9f, 0.7f, 0.1f), new Vector3(-0.9f, 0.7f, 0.1f), new Vector3(0.1f, 0.7f, 0.9f), new Vector3(0.1f, 0.7f, -0.9f) };
            Parallel.For(0, tall, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(Environment.ProcessorCount - 6, 2) }, y =>
            {
                for (int x = 0; x < wide; x++)
                {
                    int n = x + y * wide;
                    Vector3 way = r * (((x + 0.5f) / wide * 2f - 1f) * lensX) + u * ((1f - (y + 0.5f) / tall * 2f) * lensY) + f;
                    SprayHit hit = SprayLook(eye, way, 2f * lensY / tall);
                    depths[n] = hit.Far > 0f ? 1f / hit.Far : 0f;
                    into.Kinds[n] = (byte)(hit.Far > 0f ? hit.Kind : SprayKind.Sky);
                    into.Normals[n] = hit.Normal;
                    into.Shade[n] = hit.Shade;
                    into.Open[n] = 1f;
                    if (hit.Far <= 0f)
                        continue;
                    Vector3 at = eye + way * hit.Far;
                    if (Math.Abs(at.X) < 32f && at.Z > -25f && at.Z < 80f && at.Y < 14f)
                    {
                        // (What of the sky the blocks near by leave it.)
                        Vector3 off = at + hit.Normal * 0.04f;
                        float open = 0f, all = 0f;
                        foreach (Vector3 over in overs)
                        {
                            float counts = Math.Max(Vector3.Dot(over, hit.Normal), 0f) + 0.15f;
                            all += counts;
                            open += SprayLook(off, over, 0f, true).Far > 0f ? 0f : counts;
                        }

                        into.Open[n] = 0.12f + 0.88f * open / all;
                    }

                    Vector3 v = new Vector3(Vector3.Dot(hit.Normal, r), Vector3.Dot(hit.Normal, u), -Vector3.Dot(hit.Normal, f));
                    float p = (float)Math.Sqrt(Math.Max(v.Z, -0.999f) * 8f + 8f);
                    bool grows = hit.Kind == SprayKind.Grass || hit.Kind == SprayKind.Leaf || hit.Kind == SprayKind.Trunk;
                    uint mark = hit.Kind == SprayKind.Ground ? 3u : grows ? 1u : 0u;
                    lies[n] = (uint)MathHelper.Clamp((v.X / p + 0.5f) * 1023f + 0.5f, 0f, 1023f) | (uint)MathHelper.Clamp((v.Y / p + 0.5f) * 1023f + 0.5f, 0f, 1023f) << 10 | 1023u << 20 | mark << 30;
                    cut[n] = hit.Kind == SprayKind.Grass || hit.Kind == SprayKind.Leaf ? 0u : 255u << 24;
                }
            });
            fixed (uint* from = lies)
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, wide * 4, 0), into.Lies, 0);
            fixed (uint* from = cut)
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, wide * 4, 0), into.Cut, 0);
        }

        // ---- what keeps the rain off it ------------------------------------------------------------------------------------------------

        private static FallShadow.Blocks _sprayBlocks;
        private static readonly FallShadow.Ground[] SprayMaps = new FallShadow.Ground[4];      // (as the rain falls, and straight down; the fine one and the coarse one of each)
        private static uint[] _sprayPaths;
        private static int[] _sprayFull;
        private static int _sprayDirections = 1;        // 0: the rain is followed through the blocks along each line; 1: by the maps of it that the game has for its grids

        private static void SprayKeeps(Device device, DeviceContext context, float lean)
        {
            if (!_sprayKeepsDue)
                return;
            _sprayKeepsDue = false;
            if (_sprayBlocks == null)
            {
                Vector3I dims = SprayDims;
                var cells = new ulong[2 * dims.X * dims.Y * dims.Z];
                Parallel.For(0, cells.Length / 2, n =>
                {
                    int x = n % dims.X, y = n / dims.X % dims.Y, z = n / (dims.X * dims.Y);
                    for (int part = 0; part < 64; part++)
                    {
                        Vector3 at = SprayFirst + new Vector3(x + ((part & 3) + 0.5f) / 4f, y + ((part >> 2 & 3) + 0.5f) / 4f, z + ((part >> 4) + 0.5f) / 4f) * 2.5f;
                        foreach (SprayBox one in _sprayBoxes)
                            if (!one.Rail && one.Box.Contains(at) != ContainmentType.Disjoint) { BlockCover.Put(cells, n, part, 3); break; }
                    }
                });
                _sprayBlocks = new FallShadow.Blocks { Cells = cells, X = dims.X, Y = dims.Y, Z = dims.Z };
                var some = new List<int>();
                for (int n = 0; n < cells.Length / 2; n++)
                    if ((cells[2 * n] | cells[2 * n + 1]) != 0) some.Add(n);
                _sprayFull = some.ToArray();
                var paths = new RainPaths(dims);
                while (!paths.Step(_sprayBlocks, 0, long.MaxValue)) { }
                _sprayPaths = paths.Ready;
            }

            for (int m = 0; m < 4; m++)
            {
                float leans = m < 2 ? lean : 0f;
                if (SprayMaps[m] == null || SprayMaps[m].Lean.X != leans || SprayMaps[m].East != _sprayEast || Math.Abs(SprayMaps[m].FirstX - SprayCorner(m, true)) > 20 || Math.Abs(SprayMaps[m].FirstY - SprayCorner(m, false)) > 20)
                {
                    // (As RainTops makes them, from half a metre under the ground: a metre to a place, and four.)
                    float place = (m & 1) == 0 ? 1f : 4f;
                    int x0 = SprayCorner(m, true), y0 = SprayCorner(m, false);
                    var high = new float[RainTops.Side * RainTops.Side];
                    Parallel.For(0, high.Length, n =>
                    {
                        float e = (n % RainTops.Side + x0 + 0.5f) * place, z = (n / RainTops.Side + y0 + 0.5f) * place, h = 0f;
                        for (int k = 0; k < 8; k++)
                            h = SprayGround(e - leans * h, z);
                        high[n] = h - 0.5f * place;
                    });
                    SprayMaps[m] = new FallShadow.Ground { High = high, Place = place, At = SprayAt, East = _sprayEast, North = _sprayNorth, Up = _sprayUp, Lean = new Vector2(leans, 0f), FirstX = x0, FirstY = y0 };
                }
            }

            Vector3D camera = SprayAt + (Vector3D)SprayWorld(_sprayEyeNow);
            var state = new FallShadow.State { Camera = camera, CameraThen = camera };
            for (int way = 0; way < FallShadow.Ways; way++)
                state.Goes[way] = SprayWorld(way == FallShadow.Straight ? Vector3.Down * 8f : new Vector3(lean, -1f, 0f) * 8f);
            state.Blocks = _sprayBlocks;
            state.Count = 1;
            var into = MatrixD.Identity;
            into.M11 = _sprayEast.X; into.M21 = _sprayEast.Y; into.M31 = _sprayEast.Z;
            into.M12 = _sprayUp.X; into.M22 = _sprayUp.Y; into.M32 = _sprayUp.Z;
            into.M13 = _sprayNorth.X; into.M23 = _sprayNorth.Y; into.M33 = _sprayNorth.Z;
            into.M41 = -Vector3D.Dot(SprayAt, _sprayEast) - SprayFirst.X - 1.25;
            into.M42 = -Vector3D.Dot(SprayAt, _sprayUp) - SprayFirst.Y - 1.25;
            into.M43 = -Vector3D.Dot(SprayAt, _sprayNorth) - SprayFirst.Z - 1.25;
            state.Grids[0] = new FallShadow.Grid { Id = 7, WorldInv = into, Size = 2.5, Dims = SprayDims, Occupied = _sprayFull, Paths = _sprayPaths };
            state.Grounds[0] = SprayMaps[0];
            state.Grounds[1] = SprayMaps[1];
            state.Grounds[FallShadow.Straight * 2] = SprayMaps[2];
            state.Grounds[FallShadow.Straight * 2 + 1] = SprayMaps[3];
            if (_spraySails)
            {
                // (The deck aloft: a grid of its own under way, all of it solid, as one cell high. It shares the picture of the cells with the base, and lies after it.)
                SprayAloft(state);
            }

            FallShadow.Send(device, context, state);
            FallShadow.Bind(context.PixelShader);
            _testState = state;
            if (_sprayDirections > 0)
            {
                RainDirections.Observe(state);
                RainDirections.Frame(device, RainDirections.Selector | 7);
                if (!RainDirections.Ready)
                    throw new InvalidOperationException("the maps of the rain were not made");
            }
        }

        private static int SprayCorner(int m, bool east)
        {
            float place = (m & 1) == 0 ? 1f : 4f;
            return (int)Math.Round((east ? _sprayEyeNow.X : _sprayEyeNow.Z) / place / 8f) * 8 - RainTops.Side / 2;
        }

        private static FallShadow.Blocks _sprayWithAloft;
        private static Vector3 _spraySpeed;

        private static void SprayAloft(FallShadow.State state)
        {
            Vector3I dims = SprayDims, ship = new Vector3I(8, 1, 8);
            if (_sprayWithAloft == null)
            {
                int wide = dims.X + ship.X;
                var cells = new ulong[2 * wide * dims.Y * dims.Z];
                for (int z = 0; z < dims.Z; z++)
                    for (int y = 0; y < dims.Y; y++)
                        for (int x = 0; x < wide; x++)
                        {
                            int to = 2 * (x + wide * (y + dims.Y * z));
                            if (x < dims.X)
                            {
                                int from = 2 * (x + dims.X * (y + dims.Y * z));
                                cells[to] = _sprayBlocks.Cells[from]; cells[to + 1] = _sprayBlocks.Cells[from + 1];
                            }
                            else if (y == 0 && z < ship.Z)
                                for (int part = 0; part < 64; part++)
                                    if ((part >> 2 & 3) < 2)        // (its deck is half a cell thick)
                                        BlockCover.Put(cells, to / 2, part, 3);
                        }

                _sprayWithAloft = new FallShadow.Blocks { Cells = cells, X = wide, Y = dims.Y, Z = dims.Z };
            }

            state.Blocks = _sprayWithAloft;
            FallShadow.Grid grid = state.Grids[0];
            grid.Id = 8;
            grid.AtX = dims.X;
            grid.Dims = ship;
            grid.Occupied = null; grid.Paths = null;
            grid.Mobile = true;
            grid.Velocity = SprayWorld(_spraySpeed);
            Vector3D at = SprayAt + (Vector3D)SprayWorld(SprayDeckAloft.Min + _spraySail);
            grid.WorldInv.M41 = -Vector3D.Dot(at, _sprayEast) - 1.25;
            grid.WorldInv.M42 = -Vector3D.Dot(at, _sprayUp) - 1.25;
            grid.WorldInv.M43 = -Vector3D.Dot(at, _sprayNorth) - 1.25;
            state.Grids[0].Occupied = null; state.Grids[0].Paths = null;
            state.Grids[1] = grid;
            state.Count = 2;
        }

        // ---- how it is lit and painted ------------------------------------------------------------------------------------------------

        private static void SprayLamps(ref Constants data)
        {
            if (!SprayFrom.Night)
                return;
            Vector4[] at = new Vector4[4], hue = new Vector4[4], aim = new Vector4[4];
            Action<int, Vector3, float, Vector3, float, Vector3> put = (n, place, range, colour, cone, way) =>
            {
                at[n] = new Vector4(SprayWorld(place - _sprayEyeNow), range);
                hue[n] = new Vector4(colour * SprayLampBright, cone);
                aim[n] = new Vector4(SprayWorld(Vector3.Normalize(way)), 0f);
            };
            put(0, HangarLamp, 16f, new Vector3(1f, 0.86f, 0.62f), -1f, Vector3.Down);
            put(1, YardLampA, 22f, new Vector3(1f, 0.95f, 0.85f), 0.35f, new Vector3(-0.35f, -1f, -0.8f));
            put(2, YardLampB, 26f, new Vector3(0.85f, 0.93f, 1f) * 1.3f, 0.2f, new Vector3(0.1f, -1f, 0.5f));
            put(3, ShipLamp, 24f, new Vector3(1f, 0.95f, 0.85f) * 1.6f, 0.75f, new Vector3(-0.55f, -0.55f, -0.8f));
            data.LampAt0 = at[0]; data.LampAt1 = at[1]; data.LampAt2 = at[2]; data.LampAt3 = at[3];
            data.LampHue0 = hue[0]; data.LampHue1 = hue[1]; data.LampHue2 = hue[2]; data.LampHue3 = hue[3];
            data.LampAim0 = aim[0]; data.LampAim1 = aim[1]; data.LampAim2 = aim[2]; data.LampAim3 = aim[3];
            data.Falls4.Y = 4f;
        }

        private const float SprayLampBright = 0.35f;

        private static Vector3 SprayLamplight(Vector3 at, Vector3 normal, Vector4[] lamps)
        {
            Vector3 sum = Vector3.Zero;
            for (int n = 0; n < lamps.Length; n += 3)
            {
                Vector3 to = new Vector3(lamps[n].X, lamps[n].Y, lamps[n].Z) - at;
                float far = to.Length(), reach = MathHelper.Clamp(1f - far / lamps[n].W, 0f, 1f), faces = Vector3.Dot(to, normal) / Math.Max(far, 1e-3f);
                if (reach <= 0f || faces <= 0f)
                    continue;
                float lit = reach * reach * faces;
                if (lamps[n + 1].W > -0.5f)
                    lit *= SprayStep(lamps[n + 1].W, lamps[n + 1].W + 0.12f, -Vector3.Dot(to / far, new Vector3(lamps[n + 2].X, lamps[n + 2].Y, lamps[n + 2].Z)));
                if (lit > 0.002f && SprayLook(at + normal * 0.04f, to, 0f, true) is SprayHit between && between.Far > 0f && between.Far < 0.97f)
                    continue;
                sum += new Vector3(lamps[n + 1].X, lamps[n + 1].Y, lamps[n + 1].Z) * lit;
            }

            return sum;
        }

        // What the game would have drawn of it: four floats a pixel. `sheets`: the light on a white sheet by the way it faces (BenchLight).
        private static float[] SprayPaint(float[] sheets, float[] depths, int wide, int tall, float lensX, float lensY, Vector3 right, Vector3 up, Vector3 forward)
        {
            if (_sprayPainted != null && _sprayPainted.Length == wide * tall * 4 && _sprayPaintedAt == _sprayStood && _sprayPaintedOn == _sprayLooked)
                return _sprayPainted;
            var to = _sprayPainted = new float[wide * tall * 4];
            _sprayPaintedAt = _sprayStood;
            _sprayPaintedOn = _sprayLooked;
            _spraySheets = sheets;
            SprayPicture seen = _spraySeen;
            Vector3 r = SprayOwn(right), u = SprayOwn(up), f = SprayOwn(forward), eye = _sprayEyeNow;
            Vector4[] lamps = null;
            if (SprayFrom.Night)
            {
                Constants data = _testData;
                Vector4[] all = { data.LampAt0, data.LampHue0, data.LampAim0, data.LampAt1, data.LampHue1, data.LampAim1, data.LampAt2, data.LampHue2, data.LampAim2, data.LampAt3, data.LampHue3, data.LampAim3 };
                lamps = all;
                for (int n = 0; n < all.Length; n++)
                {
                    Vector3 v = SprayOwn(new Vector3(all[n].X, all[n].Y, all[n].Z));
                    if (n % 3 == 0) all[n] = new Vector4(v + eye, all[n].W);
                    else if (n % 3 == 2) all[n] = new Vector4(v, 0f);
                }
            }

            Vector3 glows = BenchLightAt(sheets, Vector3.Normalize(_sprayUp + _sprayNorth * 0.5f)) * TestSprayLight;     // (the sky low down, as a wet floor mirrors it)
            Parallel.For(0, tall, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(Environment.ProcessorCount - 6, 2) }, y =>
            {
                for (int x = 0; x < wide; x++)
                {
                    int n = x + y * wide;
                    to[n * 4 + 3] = 1f;
                    var kind = (SprayKind)seen.Kinds[n];
                    if (kind == SprayKind.Sky)
                        continue;
                    Vector3 way = r * (((x + 0.5f) / wide * 2f - 1f) * lensX) + u * ((1f - (y + 0.5f) / tall * 2f) * lensY) + f, at = eye + way / depths[n], normal = seen.Normals[n];
                    float patch = SprayNoise(at.X * 0.45f, at.Y * 0.45f, at.Z * 0.45f), fine = SprayNoise(at.X * 7f, at.Y * 7f, at.Z * 7f), away = way.Length() / depths[n], wet = 0f;
                    float seam = Math.Min(Math.Min(SpraySeam(at.X, normal.X), SpraySeam(at.Y, normal.Y)), SpraySeam(at.Z, normal.Z)), line = MathHelper.Clamp(seam / (0.02f + 0.0006f * away), 0.55f, 1f);
                    line = MathHelper.Lerp(line, 1f, MathHelper.Clamp(away / 60f, 0f, 1f));
                    Vector3 white;
                    switch (kind)
                    {
                        case SprayKind.Deck: white = new Vector3(0.115f, 0.117f, 0.12f) * (0.75f + 0.4f * patch + 0.12f * fine) * line; wet = 0.6f; break;
                        case SprayKind.Wall: white = new Vector3(0.17f, 0.165f, 0.155f) * (0.8f + 0.25f * patch) * line; break;
                        case SprayKind.Metal: white = new Vector3(0.09f, 0.095f, 0.1f) * (0.85f + 0.2f * patch) * line; wet = 0.3f; break;
                        case SprayKind.Hull: white = new Vector3(0.2f, 0.19f, 0.17f) * (0.8f + 0.25f * patch) * line; wet = 0.3f; break;
                        case SprayKind.Glass: white = new Vector3(0.012f, 0.014f, 0.017f); wet = 0.5f; break;
                        case SprayKind.Ground: white = Vector3.Lerp(new Vector3(0.066f, 0.053f, 0.038f), new Vector3(0.095f, 0.082f, 0.064f), patch) * (0.75f + 0.5f * fine); wet = 0.35f * MathHelper.Clamp(2.2f * patch - 0.6f, 0f, 1f); break;
                        case SprayKind.Grass: white = Vector3.Lerp(new Vector3(0.15f, 0.115f, 0.026f), new Vector3(0.2f, 0.145f, 0.03f), patch) * seen.Shade[n]; break;
                        case SprayKind.Leaf: white = new Vector3(0.017f, 0.025f, 0.012f) * seen.Shade[n]; break;
                        case SprayKind.Trunk: white = new Vector3(0.03f, 0.025f, 0.02f); break;
                        default: white = at.Y - eye.Y > -0.3f ? new Vector3(0.12f, 0.11f, 0.1f) : new Vector3(0.035f, 0.04f, 0.05f); break;
                    }

                    Vector3 light = BenchLightAt(sheets, SprayWorld(normal)) * (seen.Open[n] * TestSprayLight);
                    Vector3 shone = lamps != null ? SprayLamplight(at, normal, lamps) : Vector3.Zero;
                    float slant = 1f - MathHelper.Clamp(-Vector3.Dot(way, normal) / way.Length(), 0f, 1f), mirrors = wet * (0.03f + 0.75f * slant * slant * slant * slant * slant) * Math.Max(normal.Y, 0f);
                    Vector3 sum = white * (light + shone) + glows * (0.75f * mirrors * seen.Open[n]) + shone * (0.15f * mirrors);
                    to[n * 4] = sum.X; to[n * 4 + 1] = sum.Y; to[n * 4 + 2] = sum.Z;
                }
            });
            if (lamps != null)
                for (int n = 0; n < lamps.Length; n += 3)
                {
                    // (The lamps themselves, small and bright.)
                    Vector3 to3 = new Vector3(lamps[n].X, lamps[n].Y, lamps[n].Z) - eye;
                    float ahead = Vector3.Dot(to3, f);
                    if (ahead < 0.5f || SprayLook(eye, to3 * 0.98f, 0f, true) is SprayHit between && between.Far > 0f && between.Far < 1f)
                        continue;
                    float cx = (Vector3.Dot(to3, r) / ahead / lensX * 0.5f + 0.5f) * wide, cy = (0.5f - Vector3.Dot(to3, u) / ahead / lensY * 0.5f) * tall, size = Math.Max(0.09f / ahead / lensY * 0.5f * tall, 1.5f);
                    for (int y = Math.Max((int)(cy - size), 0); y < Math.Min(cy + size + 1f, tall); y++)
                        for (int x = Math.Max((int)(cx - size), 0); x < Math.Min(cx + size + 1f, wide); x++)
                            if ((x - cx) * (x - cx) + (y - cy) * (y - cy) < size * size)
                                for (int c = 0; c < 3; c++)
                                    to[(x + y * wide) * 4 + c] = 4f * (c == 0 ? lamps[n + 1].X : c == 1 ? lamps[n + 1].Y : lamps[n + 1].Z);
                }
            return to;
        }

        private static float SpraySeam(float at, float faces)
        {
            if (Math.Abs(faces) > 0.5f)
                return 1f;
            float off = at / 2.5f - (float)Math.Floor(at / 2.5f);
            return Math.Min(off, 1f - off) * 2.5f;
        }

        // ---- in a picture ---------------------------------------------------------------------------------------------------------------

        private static RainDrops.Wanted SprayWant(Resolved use, Vector2 lens, int wide, int tall, Vector3[] axes)
        {
            return new RainDrops.Wanted
            {
                Many = TestRain, Flakes = MathHelper.Clamp(TestSnow, 0f, 1f), Size = _testData.Falls3.X, Shown = _testData.Falls3.Y, Grows = _testData.FallsUp.W, Far = _testData.FallsAt.W,
                Close = WeatherState.RainStreakClose, Crowd = WeatherState.RainStreakCrowd, Length = use.RainStreakLength, FarLong = use.DropsFarLong, Lens = lens, Wide = wide, Tall = tall,
                East = axes[0], North = axes[1], Up = axes[2], Pictures = true,
            };
        }

        // For a film: how deep the haze lies on open ground round about, seen from above, the way the camera looks upwards. 160 metres each way in 400 places, the camera an eighth of the way up; with 50 metres marked.
        private static void SprayFromAbove(Device device, DeviceContext context, Vector3[] axes, string to)
        {
            const int wide = 400;
            const float metres = 160f;
            int side = _rainMap.Description.Width;
            var rain = new float[side * side * 4];
            System.Buffer.BlockCopy(SprayBytes(device, context, _rainMap), 0, rain, 0, rain.Length * 4);
            float reach = Math.Max(_testData.FallsAt.W, 100f) * 2.5f, waves = 0.75f * _testData.Gusty.W;
            Vector3 ahead = SprayOwn(-new Vector3(_testData.Back.X, _testData.Back.Y, _testData.Back.Z)), here = new Vector3(_testData.HerePos.X, _testData.HerePos.Y, _testData.HerePos.Z) - new Vector3(_testData.Gusty.X, _testData.Gusty.Y, _testData.Gusty.Z);
            ahead = Vector3.Normalize(new Vector3(ahead.X, 0f, ahead.Z));
            Vector3 right = SprayOwn(new Vector3(_testData.Right.X, _testData.Right.Y, _testData.Right.Z));
            right = Vector3.Normalize(new Vector3(right.X, 0f, right.Z));
            var all = new byte[wide * wide * 3];
            Parallel.For(0, wide * wide, n =>
            {
                float x = ((n % wide + 0.5f) / wide - 0.5f) * metres, y = (0.875f - (n / wide + 0.5f) / wide) * metres;
                Vector3 p = right * x + ahead * y;
                float u = MathHelper.Clamp((0.5f + p.X / (2f * reach)) * side - 0.5f, 0f, side - 1.001f), v = MathHelper.Clamp((0.5f + p.Z / (2f * reach)) * side - 0.5f, 0f, side - 1.001f);
                int i = (int)u, j = (int)v;
                Func<int, int, float> at = (a, b) => rain[(a + b * side) * 4];
                float falls = MathHelper.Lerp(MathHelper.Lerp(at(i, j), at(i + 1, j), u - i), MathHelper.Lerp(at(i, j + 1), at(i + 1, j + 1), u - i), v - j) / Math.Max(_testData.Tall.Y, 0.01f);
                float over = MathHelper.Clamp((MathHelper.Clamp(falls, 0f, 1f) - 0.12f) / 0.88f, 0f, 1f), many = (float)Math.Pow(over, 2.25);
                float deep = many * Math.Max(1f + waves * Gusts.Signal(Gusts.Wrapped((Vector3D)(SprayWorld(p) + here), Gusts.Wrap)), 0.1f) / (1f + waves);
                float light = 25f + 215f * (float)Math.Sqrt(MathHelper.Clamp(deep, 0f, 1f));
                Vector3 c = new Vector3(light);
                float dot = (float)Math.Sqrt(x * x + y * y), lens = _testData.Lens.X;
                if (dot < 2.2f) c = new Vector3(255f, 90f, 40f);
                else if (y > 0f && Math.Abs(Math.Abs(x) - y * lens) < 0.45f * (1f + lens)) c = Vector3.Lerp(c, new Vector3(255f, 150f, 60f), 0.6f);
                if (x > -74f && x < -24f && y > -13.5f && y < -12f) c = new Vector3(255f);
                all[n * 3] = (byte)c.X; all[n * 3 + 1] = (byte)c.Y; all[n * 3 + 2] = (byte)c.Z;
            });
            using (var file = System.IO.File.Create(to))
            {
                byte[] head = Encoding.ASCII.GetBytes("P6\n" + wide + " " + wide + "\n255\n");
                file.Write(head, 0, head.Length);
                file.Write(all, 0, all.Length);
            }
        }

        private static void SprayHarder(Device device, DeviceContext context, int side)
        {
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            byte[] all = SprayBytes(device, context, _rainMap);
            var map = new float[side * side * 4];
            System.Buffer.BlockCopy(all, 0, map, 0, all.Length);
            for (int n = 0; n < map.Length; n += 4)
                map[n] *= TestSprayRain;
            context.UpdateSubresource(map, _rainMap, 0, side * 16);
        }

        // Where in the gusts the country lies: with a strong one over it at first, for rain as hard as it comes. (Metres added to every place in it; TestSprayGust moves it on along the east.)
        public static float TestSprayGust = 0f;
        private static Vector3 _sprayGustAt;
        private static bool _sprayGustFound;

        private static Vector3 SprayGustAt(Vector3 east, Vector3 north)
        {
            if (!_sprayGustFound)
            {
                float best = float.MinValue;
                Vector3 on = SprayAhead(new Vector3(0f, 0f, 1f), new Vector3(0f, 1f, 0f));
                for (int n = 0; n < 200; n++)
                {
                    Vector3 at = east * (n * 17f);
                    float sum = 0f;
                    foreach (float far in new[] { 0f, 8f, 20f, 35f, 60f })
                        sum += Math.Min(Gusts.Signal(Gusts.Wrapped((Vector3D)(at + (east * on.X + north * on.Z) * far), Gusts.Wrap)), 0.6f);
                    if (sum > best) { best = sum; _sprayGustAt = at; }
                }
                _sprayGustFound = true;
            }

            return _sprayGustAt + east * TestSprayGust;
        }

        // The haze in a picture outside the game, where the game has it: after all has been laid over the world, before the drops.
        private static void SprayInPicture(Device device, DeviceContext context, Resolved use, Texture2D picture, RenderTargetView target, ShaderResourceView solid, Vector2 lens, Vector3[] axes, int shot)
        {
            Texture2DDescription d = picture.Description;
            RainDrops.Wanted want = SprayWant(use, lens, d.Width, d.Height, axes);
            _splashTest = new Splashes.Wanted { Camera = SprayAt + (Vector3D)SprayWorld(_sprayEyeNow), Flow = _testState.Goes[FallShadow.Falling], Seconds = TestDropStep, Lies = _spraySeen.LiesView, Cut = _spraySeen.CutView };
            if (TestShower != 0f)
                TestRainMap(device, context, use);
            if (shot == 0)
            {
                // The light of the drops is a frame old in the game: so it is drawn once before. And the splashes that live already are found.
                if (!RainDrops.MadeFor(device))
                    DropsMake(device);
                TestCopy(device, context, picture);
                Splashes.Wanted steps = _splashTest.Value;
                steps.Seconds = 1f / 60f;
                _splashTest = steps;
                _splashesAlone = 1;
                try { for (int n = 0; n < 18; n++) DropsRun(device, context, target, ref want, solid, _testBehindView, null, null, null); }
                finally { _splashesAlone = 0; }
                steps.Seconds = 0f;
                _splashTest = steps;
            }

            if (TestSprayWhat.Length > 0 && shot == 0)
                SprayChecks(device, context, use, want);
            context.OutputMerger.SetRenderTargets(target);
            SprayRun(device, context, target, want, _testData, solid, _spraySeen.LiesView, null, null, _testState);
            string maps = Environment.GetEnvironmentVariable("WS_SPRAY_MAPS");
            if (!string.IsNullOrEmpty(maps))
                SprayFromAbove(device, context, axes, System.IO.Path.Combine(maps, shot.ToString("000", CultureInfo.InvariantCulture) + ".ppm"));
            if (shot == 0 && TestSprayWhat.Length == 0)
            {
                // (What the rain and the light are there, for whoever looks at the picture.)
                byte[] rain = SprayBytes(device, context, _rainMap);
                int side = _rainMap.Description.Width;
                double most = 0.0, all = 0.0;
                for (int n = 0; n < rain.Length; n += 16) { float v = BitConverter.ToSingle(rain, n); all += v; most = Math.Max(most, v); }
                Vector3 white = BenchLightAt(_spraySheets ?? new float[256], _sprayUp);
                float[] hides = Spray.Told(device, context, out float[] deep, out int w, out int t, out int tiles);
                float hid = 0f;
                foreach (float h in hides) hid = Math.Max(hid, h);
                TestSpraySaid += string.Format(CultureInfo.InvariantCulture, "\n  the haze of splashes: run {0} times, drawn on {1} of {2} tiles, hides {3:0.00} at the most; it rains {4:0.00} on the mean and {5:0.00} at the most, {10:0.00} where the camera is; a white sheet facing up {6:0.000} {7:0.000} {8:0.000}; light {9}", _sprayRuns, tiles, (w + 7) / 8 * ((t + 7) / 8), hid, all * 16 / rain.Length, most, white.X, white.Y, white.Z, RainDrops.HasLight(device), BitConverter.ToSingle(rain, (side / 2 + side / 2 * side) * 16));
            }
            if (Faults.Spray.Stopped)
                TestSpraySaid += "\n  THE HAZE STOPPED: " + Faults.Spray.Message;
            context.OutputMerger.SetRenderTargets(target);
        }
    }
}
