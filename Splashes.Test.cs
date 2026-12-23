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
    /// The rain's splashes looked at and counted outside the game (tools\splash-check.ps1): a made-up yard of blocks on level ground, with a wall, a slope, a roof on posts and a slab of rock, seen by a camera
    /// that goes where it is told, in the light and the rain of a picture of the sky (Sky.Picture). It has its own picture of how far off things are, and the same shelter as the game's (FallShadow).
    /// </summary>
    internal static unsafe partial class Sky
    {
        public static float TestSplash = 0f;            // over 0: when the drops of a picture are to be drawn, this is run in their place
        public static string TestSplashOut = "", TestSplashWhat = "", TestSplashSaid = "";
        private static float _testShowerRain = 1f;      // how hard it rains in the shower of TestShower, as a share of the hardest

        // ---- the yard: metres east, up and north of a place on its deck -----------------------------------------------------------

        private const float YardLean = 0.35f;           // how far east the rain goes for each metre it falls
        private static readonly BoundingBox[] YardBlocks = MadeYard();
        private static readonly BoundingBox YardRock = new BoundingBox(new Vector3(18f, 3f, -4f), new Vector3(26f, 5f, 4f));
        private const float YardGround = -1.25f;        // where the level ground round the deck lies

        private static BoundingBox[] MadeYard()
        {
            var all = new List<BoundingBox>();
            Action<float, float, float, float, float, float> add = (x0, y0, z0, x1, y1, z1) => all.Add(new BoundingBox(new Vector3(x0, y0, z0), new Vector3(x1, y1, z1)));
            add(-15f, -2.5f, -15f, 15f, 0f, 15f);                   // the deck
            add(0f, 0f, 0f, 0.625f, 3.75f, 7.5f);                   // a wall along the rain's lee
            add(-10f, 3.125f, 1.875f, -5f, 3.75f, 6.875f);          // a roof, and its posts
            foreach (float x in new[] { -10f, -5.625f })
                foreach (float z in new[] { 1.875f, 6.25f })
                    add(x, 0f, z, x + 0.625f, 3.125f, z + 0.625f);
            // A room: its walls, with a window to the west (the rain comes from there), one to the east, and one in its roof.
            add(3.75f, 0f, -7.5f, 8.75f, 3.125f, -6.875f);
            add(3.75f, 0f, -3.125f, 8.75f, 3.125f, -2.5f);
            foreach (float x in new[] { 3.75f, 8.125f })
            {
                add(x, 0f, -6.875f, x + 0.625f, 0.625f, -3.125f);
                add(x, 2.5f, -6.875f, x + 0.625f, 3.125f, -3.125f);
                add(x, 0.625f, -6.875f, x + 0.625f, 2.5f, -6.25f);
                add(x, 0.625f, -3.75f, x + 0.625f, 2.5f, -3.125f);
            }

            add(3.75f, 3.125f, -7.5f, 5f, 3.75f, -2.5f);
            add(7.5f, 3.125f, -7.5f, 8.75f, 3.75f, -2.5f);
            add(5f, 3.125f, -7.5f, 7.5f, 3.75f, -6.25f);
            add(5f, 3.125f, -3.75f, 7.5f, 3.75f, -2.5f);
            return all.ToArray();
        }

        // (And a slope that rises to the east, from its foot at 6.25 m to 2.5 m high at 11.25.)
        private static readonly BoundingBox YardSlope = new BoundingBox(new Vector3(6.25f, 0f, 1.875f), new Vector3(11.25f, 2.5f, 6.875f));
        private static readonly Vector3 SlopeUp = Vector3.Normalize(new Vector3(-0.5f, 1f, 0f));

        // The panes: two in the walls of the room, one in its roof, and one that stands under the roof on posts. Flat boxes of glass, a hand's breadth thick; not in the picture of how far off things are, as in the game.
        private static readonly BoundingBox[] YardPanes =
        {
            new BoundingBox(new Vector3(3.78f, 0.625f, -6.25f), new Vector3(3.84f, 2.5f, -3.75f)),
            new BoundingBox(new Vector3(8.66f, 0.625f, -6.25f), new Vector3(8.72f, 2.5f, -3.75f)),
            new BoundingBox(new Vector3(5f, 3.66f, -6.25f), new Vector3(7.5f, 3.72f, -3.75f)),
            new BoundingBox(new Vector3(-6.22f, 0.625f, 2.5f), new Vector3(-6.16f, 2.5f, 6.25f)),
        };
        private static readonly string[] PaneNames = { "the west window", "the east window", "the roof window", "the pane under the roof" };

        // And what they take up of the parts of their cells.
        private static readonly BoundingBox[] PaneParts =
        {
            new BoundingBox(new Vector3(3.75f, 0.625f, -6.25f), new Vector3(4.375f, 2.5f, -3.75f)),
            new BoundingBox(new Vector3(8.125f, 0.625f, -6.25f), new Vector3(8.75f, 2.5f, -3.75f)),
            new BoundingBox(new Vector3(5f, 3.125f, -6.25f), new Vector3(7.5f, 3.75f, -3.75f)),
            new BoundingBox(new Vector3(-6.25f, 0.625f, 2.5f), new Vector3(-5.625f, 2.5f, 6.25f)),
        };

        private struct YardHit
        {
            public float Far;           // along the line, in its own lengths; under 0: nothing
            public Vector3 Normal;
            public int What;            // 0 blocks, 1 ground, 2 the hands
        }

        private static YardHit YardLook(Vector3 from, Vector3 way, bool rock = true)
        {
            var hit = new YardHit { Far = -1f };
            var ray = new Ray(from, way);
            BoundingBox[] blocks = _yardRails ? YardRailed : _yardFacade ? YardFacaded : YardBlocks;
            for (int n = 0; n <= blocks.Length; n++)
            {
                bool isRock = n == blocks.Length;
                if (isRock && !rock)
                    break;
                BoundingBox box = isRock ? YardRock : blocks[n];
                float? at = box.Intersects(ray);
                if (!(at > 1e-4f) || hit.Far > 0f && at.Value >= hit.Far)
                    continue;
                Vector3 on = from + way * at.Value;
                Vector3 low = Vector3.Abs(on - box.Min), high = Vector3.Abs(on - box.Max);
                float least = Math.Min(low.Min(), high.Min());
                Vector3 normal = low.X == least ? Vector3.Left : high.X == least ? Vector3.Right : low.Y == least ? Vector3.Down : high.Y == least ? Vector3.Up : low.Z == least ? Vector3.Forward : Vector3.Backward;
                hit = new YardHit { Far = at.Value, Normal = normal, What = isRock ? 1 : 0 };
            }

            // The slope: its five sides, by where the line is inside of all of them.
            float into = 0f, outOf = float.MaxValue;
            Vector3 face = Vector3.Up;
            Action<Vector3, float> side = (n, d) =>
            {
                float along = Vector3.Dot(way, n), over = Vector3.Dot(from, n) - d;
                if (Math.Abs(along) < 1e-9f) { if (over > 0f) outOf = -1f; return; }
                float t = -over / along;
                if (along < 0f) { if (t > into) { into = t; face = n; } }
                else outOf = Math.Min(outOf, t);
            };
            side(SlopeUp, Vector3.Dot(SlopeUp, new Vector3(6.25f, 0f, 0f)));
            side(Vector3.Down, 0f);
            side(Vector3.Right, YardSlope.Max.X);
            side(new Vector3(0f, 0f, 1f), YardSlope.Max.Z);
            side(new Vector3(0f, 0f, -1f), -YardSlope.Min.Z);
            if (into > 1e-4f && into < outOf && (hit.Far < 0f || into < hit.Far))
                hit = new YardHit { Far = into, Normal = face };

            if (way.Y < 0f)
            {
                float t = (YardGround - from.Y) / way.Y;
                if (t > 1e-4f && (hit.Far < 0f || t < hit.Far))
                    hit = new YardHit { Far = t, Normal = Vector3.Up, What = 1 };
            }

            return hit;
        }

        private static ulong[] YardCells(Vector3I dims)
        {
            var cells = new ulong[2 * dims.X * dims.Y * dims.Z];
            for (int n = 0; n < cells.Length / 2; n++)
            {
                int x = n % dims.X, y = n / dims.X % dims.Y, z = n / (dims.X * dims.Y);
                for (int part = 0; part < 64; part++)
                {
                    var at = new Vector3((x + ((part & 3) + 0.5f) / 4f - dims.X / 2) * 2.5f, (y + ((part >> 2 & 3) + 0.5f) / 4f - 1f) * 2.5f, (z + ((part >> 4) + 0.5f) / 4f - dims.Z / 2) * 2.5f);
                    bool full = YardSlope.Contains(at) != ContainmentType.Disjoint && Vector3.Dot(at - new Vector3(6.25f, 0f, 0f), SlopeUp) <= 0.01f;
                    foreach (BoundingBox box in _yardFacade ? YardFacaded : YardBlocks)
                        full |= box.Contains(at) != ContainmentType.Disjoint;
                    foreach (BoundingBox box in PaneParts)
                        full |= box.Contains(at) != ContainmentType.Disjoint;
                    if (full)
                        BlockCover.Put(cells, n, part, 3);
                    else if (_yardRails && RailIn(at))
                        BlockCover.Put(cells, n, part, 1);
                }
            }

            return cells;
        }

        private static readonly Vector3I YardDims = new Vector3I(24, 8, 24);
        private static readonly Vector3D YardAt = new Vector3D(813211.7, -120443.2, 45127.9);      // (where it is in the world: far enough from the middle for a float to lose its place)

        // Everything of one moment: where the camera is over the deck and which way it looks, and where the yard has got to (its ground stays).
        private sealed class YardMoment
        {
            public Vector3 Eye, Ahead, Right, Up;
            public Vector3 Went, Speed;         // how far the blocks have gone, and how fast they go
            public Vector3D Camera;
        }

        private static Vector3 _yardEast, _yardNorth, _yardUp;

        private static Vector3 YardWorld(Vector3 v) => _yardEast * v.X + _yardUp * v.Y + _yardNorth * v.Z;
        private static Vector3 YardOwn(Vector3 v) => new Vector3(Vector3.Dot(v, _yardEast), Vector3.Dot(v, _yardUp), Vector3.Dot(v, _yardNorth));

        private static YardMoment YardFrom(Vector3 eye, float turned, float down, Vector3 went = default, Vector3 speed = default)
        {
            float a = MathHelper.ToRadians(turned), b = MathHelper.ToRadians(down);
            var ahead = new Vector3((float)(Math.Sin(a) * Math.Cos(b)), -(float)Math.Sin(b), (float)(Math.Cos(a) * Math.Cos(b)));
            var right = new Vector3((float)Math.Cos(a), 0f, -(float)Math.Sin(a));
            return new YardMoment { Eye = eye, Ahead = ahead, Right = right, Up = Vector3.Cross(ahead, right), Went = went, Speed = speed, Camera = YardAt + (Vector3D)YardWorld(eye) };
        }

        private static FallShadow.State YardState(YardMoment now, Vector3 falls, bool blocks = true)
        {
            var state = new FallShadow.State { Camera = now.Camera, CameraThen = now.Camera };
            for (int way = 0; way < FallShadow.Ways; way++)
                state.Goes[way] = YardWorld(way == FallShadow.Straight ? Vector3.Down * 8f : falls);
            if (blocks)
            {
                if (_yardBlocks == null)
                    _yardBlocks = new FallShadow.Blocks { Cells = YardCells(YardDims), X = YardDims.X, Y = YardDims.Y, Z = YardDims.Z };

                // (Its cells: the deck's upper side is the top of the first row, and its middle the middle of the box across.)
                state.Blocks = _yardBlocks;
                state.Count = 1;
                state.Grids[0] = new FallShadow.Grid { Id = 5, WorldInv = YardInv(now.Went), Size = 2.5, Dims = YardDims, Velocity = YardWorld(now.Speed), Mobile = _yardMaps == 2, Occupied = _yardMaps > 0 ? YardOccupied() : null, Paths = _yardMaps > 0 ? YardPaths() : null };
            }

            if (_yardGround == null)
            {
                // The ground's map along the rain, a metre to a place, as RainTops makes it: the level ground, and the slab of rock where the line meets it first.
                float lean = falls.Y < 0f ? -falls.X / falls.Y : 0f;
                var high = new float[RainTops.Side * RainTops.Side];
                for (int n = 0; n < high.Length; n++)
                {
                    float e = n % RainTops.Side + 0.5f - RainTops.Side / 2, z = n / RainTops.Side + 0.5f - RainTops.Side / 2, top = YardGround;
                    for (float u = 6f; u > YardGround; u -= 0.05f)
                        if (YardRock.Contains(new Vector3(e - lean * u, u, z)) != ContainmentType.Disjoint) { top = u; break; }
                    high[n] = top - 0.5f;
                }

                _yardGround = new FallShadow.Ground { High = high, Place = 1f, At = YardAt, East = _yardEast, North = _yardNorth, Up = _yardUp, Lean = new Vector2(lean, 0f), FirstX = -RainTops.Side / 2, FirstY = -RainTops.Side / 2 };
            }

            state.Grounds[0] = _yardGround;
            return state;
        }

        private static MatrixD YardInv(Vector3 went)
        {
            // From the world into the yard's own metres, whose cells begin half a box west, a cell under the deck's upper side and half a box south.
            var into = MatrixD.Identity;
            into.M11 = _yardEast.X; into.M21 = _yardEast.Y; into.M31 = _yardEast.Z;
            into.M12 = _yardUp.X; into.M22 = _yardUp.Y; into.M32 = _yardUp.Z;
            into.M13 = _yardNorth.X; into.M23 = _yardNorth.Y; into.M33 = _yardNorth.Z;
            Vector3D at = YardAt + (Vector3D)YardWorld(went);
            into.M41 = -Vector3D.Dot(at, _yardEast) + YardFirst.X;
            into.M42 = -Vector3D.Dot(at, _yardUp) + YardFirst.Y;
            into.M43 = -Vector3D.Dot(at, _yardNorth) + YardFirst.Z;
            return into;
        }

        // (Where the yard's own nought is, in the metres of its grid: a cell with index 0 goes from half a cell before nought to half past it.)
        private static readonly Vector3 YardFirst = new Vector3((YardDims.X / 2 - 0.5f) * 2.5f, 0.5f * 2.5f, (YardDims.Z / 2 - 0.5f) * 2.5f);

        private static FallShadow.Blocks _yardBlocks;
        private static FallShadow.Ground _yardGround;

        // ---- a frame of it --------------------------------------------------------------------------------------------------------

        private sealed class YardPicture : IDisposable
        {
            public int Wide, Tall;
            public float[] Ahead;               // one over how far ahead of the camera, as the game's own depth is read
            public Vector3[] Normals;
            public byte[] What;
            public bool[] Glass;                // whether a pane is before it, for the paint alone
            public Texture2D Depth, Picture, Behind, Lies, Cut;
            public ShaderResourceView DepthView, BehindView, LiesView, CutView;      // (Lies and Cut: as the game's own pictures of the surfaces, GBuffer1 and GBuffer2, with the plugin's marks in the first)
            public float[] Shade;               // (of what grows: how light it is)
            public RenderTargetView Target;

            public YardPicture(Device device, int wide, int tall)
            {
                Wide = wide; Tall = tall;
                Ahead = new float[wide * tall]; Normals = new Vector3[wide * tall]; What = new byte[wide * tall]; Glass = new bool[wide * tall]; Shade = new float[wide * tall];
                var d = new Texture2DDescription { Width = wide, Height = tall, ArraySize = 1, MipLevels = 1, Format = Format.R32_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource };
                Depth = new Texture2D(device, d);
                DepthView = new ShaderResourceView(device, Depth);
                d.Format = Format.R10G10B10A2_UNorm;
                Lies = new Texture2D(device, d);
                LiesView = new ShaderResourceView(device, Lies);
                d.Format = Format.R8G8B8A8_UNorm;
                Cut = new Texture2D(device, d);
                CutView = new ShaderResourceView(device, Cut);
                d.Format = Format.R16G16B16A16_Float;
                d.BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget;
                Picture = new Texture2D(device, d);
                Target = new RenderTargetView(device, Picture);
                Behind = new Texture2D(device, d);
                BehindView = new ShaderResourceView(device, Behind);
            }

            public void Dispose()
            {
                CutView.Dispose(); Cut.Dispose(); LiesView.Dispose(); Lies.Dispose(); BehindView.Dispose(); Behind.Dispose(); Target.Dispose(); Picture.Dispose(); DepthView.Dispose(); Depth.Dispose();
            }
        }

        private static void YardSee(DeviceContext context, YardPicture into, YardMoment now, Vector2 lens, bool hands)
        {
            var lies = new uint[into.Wide * into.Tall];
            var cut = new uint[into.Wide * into.Tall];
            Parallel.For(0, into.Tall, y =>
            {
                for (int x = 0; x < into.Wide; x++)
                {
                    Vector3 way = now.Ahead + now.Right * (((x + 0.5f) / into.Wide * 2f - 1f) * lens.X) + now.Up * ((1f - (y + 0.5f) / into.Tall * 2f) * lens.Y);
                    YardHit hit = YardLook(now.Eye, way);
                    if (now.Went != Vector3.Zero)
                    {
                        // (The blocks have gone on, the ground has not.)
                        YardHit moved = YardLook(now.Eye - now.Went, way);
                        hit = moved.What == 0 ? moved : hit.What == 1 ? hit : moved;
                    }

                    // (A pair of hands and a tool: a block in the lower right corner, half a metre to a metre off.)
                    float seen = hit.Far > 0f ? hit.Far : 1e9f;
                    into.Glass[x + y * into.Wide] = false;
                    foreach (BoundingBox pane in YardPanes)
                    {
                        float? through = pane.Intersects(new Ray(now.Eye - now.Went, way));
                        into.Glass[x + y * into.Wide] |= _yardPanes && through > 0f && through.Value < seen;
                    }

                    if (hands && x > into.Wide * 0.62f && y > into.Tall * (1.3f - 0.8f * x / into.Wide))
                        hit = new YardHit { Far = 0.5f + 0.5f * (into.Tall - y) / into.Tall, Normal = Vector3.Up, What = 2 };
                    into.Shade[x + y * into.Wide] = 1f;
                    if (_yardMeadow)
                        MeadowSee(now.Eye, way, ref hit, ref into.Shade[x + y * into.Wide]);
                    if (hit.Far > 0f)
                        lies[x + y * into.Wide] = YardLies(now, way, hit, out cut[x + y * into.Wide]);
                    into.Ahead[x + y * into.Wide] = hit.Far > 0f ? 1f / hit.Far : 0f;
                    into.Normals[x + y * into.Wide] = hit.Normal;
                    into.What[x + y * into.Wide] = (byte)(hit.Far > 0f ? hit.What + 1 : 0);
                }
            });
            fixed (float* from = into.Ahead)
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, into.Wide * 4, 0), into.Depth, 0);
            fixed (uint* from = lies)
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, into.Wide * 4, 0), into.Lies, 0);
            fixed (uint* from = cut)
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, into.Wide * 4, 0), into.Cut, 0);
        }

        // Painted before anything falls: grey concrete, darker earth, lit from above, `white` as a white sheet lies there.
        private static void YardPaint(DeviceContext context, YardPicture into, float white, Vector3 sky)
        {
            var light = new Half4[into.Wide * into.Tall];
            for (int n = 0; n < light.Length; n++)
            {
                // (A pane takes a little of what is behind it, and puts a little grey of its own over it.)
                Vector3 normal = into.Normals[n];
                float grey = into.What[n] == 1 ? 0.22f : into.What[n] == 2 ? 0.13f : 0.10f, face = 0.62f + 0.38f * normal.Y;
                light[n] = into.What[n] == 0 ? new Half4(sky.X, sky.Y, sky.Z, 1f) : new Half4(white * grey * face, white * grey * face * (into.What[n] == 2 ? 0.95f : 1f), white * grey * face * (into.What[n] == 2 ? 0.75f : 1.03f), 1f);
                if (into.What[n] > 3 || _yardMeadow && into.What[n] == 2)
                    light[n] = MeadowPaint(into.What[n], into.Shade[n] * white);
                if (into.Glass[n])
                    light[n] = new Half4(FromHalf(light[n].R) * 0.8f + white * 0.012f, FromHalf(light[n].G) * 0.84f + white * 0.016f, FromHalf(light[n].B) * 0.86f + white * 0.02f, 1f);
            }

            fixed (Half4* from = light)
                context.UpdateSubresource(new SharpDX.DataBox((IntPtr)from, into.Wide * 8, 0), into.Picture, 0);
            context.CopyResource(into.Picture, into.Behind);
        }

        private struct Half4
        {
            public ushort R, G, B, A;
            public Half4(float r, float g, float b, float a) { R = Conditions.Half(r); G = Conditions.Half(g); B = Conditions.Half(b); A = Conditions.Half(a); }
        }

        private static float[] YardRead(Device device, DeviceContext context, YardPicture from)
        {
            Texture2DDescription d = from.Picture.Description;
            d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read;
            var light = new float[from.Wide * from.Tall * 3];
            using (var read = new Texture2D(device, d))
            {
                context.CopyResource(from.Picture, read);
                SharpDX.DataBox box = context.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                for (int y = 0; y < from.Tall; y++)
                {
                    var row = (ushort*)((byte*)box.DataPointer + y * box.RowPitch);
                    for (int x = 0; x < from.Wide; x++)
                        for (int c = 0; c < 3; c++)
                            light[(x + y * from.Wide) * 3 + c] = FromHalf(row[x * 4 + c]);
                }

                context.UnmapSubresource(read, 0);
            }

            return light;
        }

        private static void YardSave(float[] light, int wide, int tall, float white, string path)
        {
            using (var bitmap = new System.Drawing.Bitmap(wide, tall, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                System.Drawing.Imaging.BitmapData bits = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, wide, tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, bitmap.PixelFormat);
                for (int y = 0; y < tall; y++)
                {
                    var row = (byte*)bits.Scan0 + y * bits.Stride;
                    for (int x = 0; x < wide; x++)
                        for (int c = 0; c < 3; c++)
                        {
                            float v = Math.Max(light[(x + y * wide) * 3 + 2 - c], 0f) * white;
                            row[x * 3 + c] = (byte)(255f * Math.Pow(1.0 - Math.Exp(-1.6 * v), 1.0 / 2.2) + 0.5);
                        }
                }

                bitmap.UnlockBits(bits);
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        // ---- what is looked at ------------------------------------------------------------------------------------------------------

        // One more frame: `seconds` later, at this moment. `drops`: the falling drops are drawn as well, into the yard's own picture; if not, only the splashes are found, and drawn if `draw`.
        private static void YardFrame(Device device, DeviceContext context, YardPicture into, YardMoment now, RainDrops.Wanted want, Vector3 falls, float seconds, bool drops, bool draw, ShaderResourceView[] lines, bool blocks = true)
        {
            Constants data = _testData;
            Vector3 right = YardWorld(now.Right), up = YardWorld(now.Up), back = -YardWorld(now.Ahead), under = _yardUp * now.Eye.Y;
            data.Right = new Vector4(right, data.Right.W);
            data.Up = new Vector4(up, data.Up.W);
            data.Back = new Vector4(back, data.Back.W);
            data.Lens = new Vector4(want.Lens.X, want.Lens.Y, 0f, 1f);
            data.Falls.Z = _yardMap ? 1f : 0f;
            YardLamp(ref data, now);
            YardBlows(ref data, now);
            context.UpdateSubresource(ref data, _constants);
            _testState = YardState(now, falls, blocks);
            FallShadow.Send(device, context, _testState);
            YardDrawMaps(device);
            _splashTest = new Splashes.Wanted {
                Camera = now.Camera, Flow = YardWorld(falls), Seconds = seconds, Panes = YardNet(now, blocks, seconds), Lies = _yardTold ? into.LiesView : null, Cut = _yardTold ? into.CutView : null,
                Foot = _yardFoot, Rain = _yardHard, Sheets = _yardMap ? _yardSheets : 0f };
            want.Wide = into.Wide;
            want.Tall = into.Tall;
            RainDrops.Move((Vector3)(now.Camera - _yardWas), new Vector3(falls.X, falls.Z, falls.Y), Math.Max(seconds, 1e-4f), 1f, 1f, -falls.Y, YardCarried(now));
            _yardWas = now.Camera;
            if (drops)
                DropsRun(device, context, into.Target, ref want, into.DepthView, into.BehindView, null, null, null);
            else
                YardSplashes(device, context, into, want, draw);
        }

        private static Vector3D _yardWas;
        private static bool _yardMap;

        private static PaneShadow _yardNet;
        private static List<PaneShadow.Panes> _yardGlass;

        // The net of what reaches the panes, as the drops on glass have it in the game.
        private static PaneShadow YardNet(YardMoment now, bool blocks, float seconds)
        {
            if (!_yardPanes || !blocks)
                return null;
            if (_yardGlass == null)
            {
                var items = new List<Scene.GlassItem>();
                foreach (BoundingBox pane in YardPanes)
                {
                    var triangles = new List<Scene.ModelTriangle>();
                    Vector3 middle = pane.Center, half = pane.HalfExtents;
                    foreach (int axis in new[] { 0, 1, 2 })
                        foreach (float side in new[] { -1f, 1f })
                        {
                            Vector3 out_ = Vector3.Zero, u = Vector3.Zero, v = Vector3.Zero;
                            out_.SetDim(axis, half.GetDim(axis) * side);
                            u.SetDim((axis + 1) % 3, half.GetDim((axis + 1) % 3));
                            v.SetDim((axis + 2) % 3, half.GetDim((axis + 2) % 3));
                            triangles.Add(Scene.TriangleOf(out_ - u - v, out_ + u - v, out_ + u + v, true));
                            triangles.Add(Scene.TriangleOf(out_ - u - v, out_ + u + v, out_ - u + v, true));
                        }

                    middle += YardFirst;
                    items.Add(new Scene.GlassItem { Water = new PaneWater(), Centre = middle, Radius = half.Length(), Faces = new[] { Vector3.Right }, Places = Scene.PlacesOn(triangles), Outer = Scene.OuterOf(triangles), At = Matrix.CreateTranslation(middle) });
                }

                _yardGlass = new List<PaneShadow.Panes> { new PaneShadow.Panes { Grid = 5, Items = items.ToArray(), Own = true } };
            }

            if (_yardNet == null)
                _yardNet = new PaneShadow();
            MatrixD toWorld = MatrixD.Invert(YardInv(now.Went));
            _yardNet.Follow(5, _yardGlass, now.Eye - now.Went + YardFirst);
            _yardNet.Step(FallShadow.Ask(_testState, toWorld, FallShadow.Falling, 5), FallShadow.Ask(_testState, toWorld, FallShadow.Lasting, 5), seconds, 0.3f, null);
            return _yardNet;
        }

        private static bool _yardPanes = true;

        // The splashes alone, with what DropsRun has in place for them.
        private static void YardSplashes(Device device, DeviceContext context, YardPicture into, RainDrops.Wanted want, bool draw)
        {
            _splashesAlone = draw ? 2 : 1;
            try { DropsRun(device, context, into.Target, ref want, into.DepthView, into.BehindView, null, null, null); }
            finally { _splashesAlone = 0; }
        }

        private struct Landed
        {
            public Vector3 At, Normal;      // in the yard's own metres
            public float Shows, Born, Red;
            public long Key;                // its own, for as long as it lives
            public bool Pane, Rides;
        }

        // The splashes born on the last frame, and (all) every one that is still in the ring.
        private static List<Landed> YardLanded(Device device, DeviceContext context, YardMoment now, float seconds, bool all = false)
        {
            Splashes.One[] ring = Splashes.Told(device, context, out float clock, out Vector3[] from, out _, out _);
            var landed = new List<Landed>();
            for (int n = 0; n < ring.Length; n++)
            {
                Splashes.One one = ring[n];
                float old = clock - one.Born;
                if (one.Faces == 0 || old < 0f || old > (all ? Splashes.LifeIs * 1.3f : seconds + 1e-4f))
                    continue;
                bool rides = (one.Kind >> 9 & 7) != 0;
                Vector3 faces = Vector3.Normalize(new Vector3((one.Faces & 2047) / 2047f * 2f - 1f, (one.Faces >> 11 & 1023) / 1023f * 2f - 1f, (one.Faces >> 21) / 2047f * 2f - 1f));
                Vector3 at = rides ? one.At * 2.5f - new Vector3(1.25f) - YardFirst : YardOwn(one.At - from[one.Kind >> 8 & 1]) + now.Eye;
                landed.Add(new Landed { At = at, Normal = rides ? faces : YardOwn(faces), Born = one.Born, Key = (long)n << 32 | (uint)BitConverter.ToInt32(BitConverter.GetBytes(one.Born), 0), Rides = rides, Pane = Splashes.OnPane(one), Shows = FromHalf((ushort)(one.More >> 16)), Red = FromHalf((ushort)one.Light) });
            }

            return landed;
        }

        // Whether anything solid stands in the way the rain comes to a place: the plain truth, by a line through the yard itself.
        private static bool YardDry(Vector3 at, Vector3 normal, Vector3 falls, bool panes = false)
        {
            Vector3 up = -Vector3.Normalize(falls);
            var line = new Ray(at + normal * 0.01f, up);
            for (int n = 0; n < YardPanes.Length && panes; n++)
                if (YardPanes[n].Intersects(line) != null)
                    return true;
            return YardLook(at + normal * 0.01f, up).Far > 0f;
        }

        private static StringBuilder _yardSays;

        // (Written down as it goes, too: a run that takes far too long can be looked at.)
        private static void YardSay(string form, params object[] of)
        {
            string line = string.Format(CultureInfo.InvariantCulture, form, of);
            _yardSays.AppendLine(line);
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(TestSplashOut, "said" + TestSplashTag + ".txt"), DateTime.Now.ToString("HH:mm:ss ") + line + "\r\n"); } catch { }
        }

        private static void YardJudge(bool good, string form, params object[] of) => YardSay((good ? "  ok     " : "  FAULT  ") + form, of);

        private static void TestSplashRun(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3[] axes, ShaderResourceView[] lines)
        {
            _yardEast = axes[0]; _yardNorth = axes[1]; _yardUp = axes[2];
            _yardGround = null;
            _yardSays = new StringBuilder();
            want.Drips = false;
            Vector3 falls = new Vector3(TestSplashLean > 0f ? TestSplashLean : YardLean, -1f, 0f) * 8f;       // (east, up, north)
            float pace = Materials.Seen(use, 0f, m => m.Pace);         // (the owner's drops go faster than rain does: as they are seen, and timed)
            Constants had = _testData;
            // (The yard stands under the cloud of the picture, on the ground there. The air's own volume was made for the picture's camera, and is not read.)
            _testData.AirCells.Y = 0f;
            _testData.VolNorth.W = 0f;
            try
            {
                foreach (string what in TestSplashWhat.Split('+'))
                {
                    _yardMap = false;
                    _yardNet = null;
                    _yardMaps = what == "pictures" || what == "time" ? (int)TestSplashMaps : 0;
                    want.Many = TestRain;
                    YardSay("== {0}", what);
                    switch (what)
                    {
                        case "count": YardCounts(device, context, use, want, falls); break;
                        case "place": YardPlaces(device, context, want, falls); break;
                        case "grass": YardGrass(device, context, use, want, falls); break;
                        case "still": YardStill(device, context, want, falls); break;
                        case "panes": YardWindows(device, context, want, falls); break;
                        case "time": YardTimes(device, context, want, falls * pace); break;
                        case "maps": YardOnMaps(device, context, want, falls); break;
                        case "leaves": YardLeaves(device, context, want, falls); break;
                        case "angles": YardAngles(device, context, want, falls); break;
                        case "same": YardSame(device, context, want, falls); break;
                        case "facing": YardFacing(device, context, use, want, falls * pace); break;
                        case "gusts": YardGusts(device, context, use, want, falls); break;
                        case "vary": YardVary(device, context, want, falls); break;
                        case "numbers": YardNumbers(device, context, use, want, falls); break;
                        case "spread": YardSpread(device, context, use, want, falls * pace); break;
                        case "waves": YardWaves(device, context, use, want, falls * pace); break;
                        case "small": SmallSame(device, context, use, want, falls); break;
                        case "smallfield": SmallField(device, context, use, want); break;
                        case "smallwaves": SmallWaves(device, context, use, want); break;
                        case "smallsnow": SmallWaves(device, context, use, want); break;
                        case "smallcost": SmallCost(device, context, use, want); break;
                        case "cost": YardCost(device, context, use, want, falls * pace); break;
                        case "field": YardField(device, context, use, want, falls); break;
                        case "look": YardLooks(device, context, use, want, falls * pace); break;
                        case "pictures": YardPictures(device, context, use, want, falls * pace); break;
                        case "airdrips": AirDripping(device, context, use, want, pace); break;
                        case "airtime": AirTimes(device, context, use, want, pace); break;
                    }
                }
            }
            finally
            {
                _splashTest = null;
                _yardMeadow = false;
                _yardTold = true;
                _yardMaps = 0;
                _yardRails = _yardFacade = _yardNight = false;
                YardCalm();
                _yardLampAt = null;
                RainDirections.Release();
                _testData = had;
                context.UpdateSubresource(ref _testData, _constants);
                TestSplashSaid = _yardSays.ToString();
            }
        }

        private static void YardRain(Device device, DeviceContext context, Resolved use, float hard)
        {
            // (The card's map of the rain round the camera, as hard everywhere.)
            float shower = TestShower, wide = TestShowerWide;
            TestShower = 1f; TestShowerWide = 1e6f; _testShowerRain = hard;
            TestRainMap(device, context, use);
            TestShower = shower; TestShowerWide = wide; _testShowerRain = 1f;
            _yardMap = true;
        }

        private static readonly Vector3 EyeUp = new Vector3(0f, 1.75f, 0f);

        private static void YardCounts(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            // Over the open deck, looking down a little to the north, from the south edge: how many land on each square metre in a second, near and further off.
            const float dt = 1f / 60f;
            YardMoment now = YardFrom(new Vector3(-3f, 1.75f, -13f), 0f, 30f);
            using (var into = new YardPicture(device, 960, 540))
            {
                YardSee(context, into, now, want.Lens, false);
                Func<float, float, Vector2> many = (from, to) =>
                {
                    // (Straight ahead of the camera, a strip 2 m wide on the deck from so far to so far.)
                    int landed = 0, all = 0, frames = 480;
                    for (int n = 0; n < frames; n++)
                    {
                        YardFrame(device, context, into, now, want, falls, dt, false, false, null);
                        foreach (Landed one in YardLanded(device, context, now, dt))
                        {
                            all++;
                            if (one.Normal.Y > 0.99f && Math.Abs(one.At.Y) < 0.05f && Math.Abs(one.At.X + 3f) < 1f && one.At.Z > -13f + from && one.At.Z < -13f + to)
                                landed++;
                        }
                    }

                    return new Vector2(landed / (2f * (to - from) * frames * dt), all / (frames * dt));
                };
                float full = (float)RainDrops.Near * 8f;
                Vector2 got = many(2f, 4.5f);
                YardJudge(Math.Abs(got.X / (full * want.Many) - 1f) < 0.12f, "hardest rain, drop setting {0:0.00}: {1:0.0} splashes to a square metre in a second within 5 m (the drops say {2:0.0}); {3:0} a second in all", want.Many, got.X, full * want.Many, got.Y);
                Vector2 off = many(9f, 11f);
                YardSay("         at 10 m {0:0.0} (thinned as the drops are: {1:0.0})", off.X, full * want.Many * 0.25f);
                foreach (float set in new[] { 0.25f, 0.5f, 2f })
                {
                    RainDrops.Wanted was = want;
                    want.Many *= set;
                    Vector2 one = many(2f, 4.5f);
                    YardJudge(Math.Abs(one.X / got.X / set - 1f) < 0.15f, "base drop density x{0}: {1:0.0}, {2:0.00} times as many", set, one.X, one.X / got.X);
                    want = was;
                }

                foreach (float set in new[] { 0f, 0.5f, 2f, 3f })
                {
                    float was = WeatherState.Splashes;
                    WeatherState.Splashes = set;
                    Vector2 one = set > 0f ? many(2f, 4.5f) : Vector2.Zero;
                    if (set <= 0f)
                    {
                        int before = _splashRuns;
                        YardFrame(device, context, into, now, want, falls, dt, false, false, null);
                        YardJudge(_splashRuns == before, "Splashes at 0: nothing at all is run");
                    }
                    else
                        YardJudge(Math.Abs(one.X / got.X / set - 1f) < 0.15f, "Splashes x{0}: {1:0.0}, {2:0.00} times as many", set, one.X, one.X / got.X);
                    WeatherState.Splashes = was;
                }

                foreach (float hard in new[] { 1f, 0.7f, 0.4f, 0.2f, 0.1f, 0f })
                {
                    YardRain(device, context, use, hard);
                    Vector2 one = many(2f, 4.5f);
                    double over = Math.Max((hard - 0.12) / 0.88, 0.0), should = Math.Pow(over, 1.5);
                    YardJudge(Math.Abs(one.X / got.X - should) < 0.1 && (should > 0.0 || one.Y == 0f), "by the map of the rain, {0:P0} of the hardest: {1:0.0}, {2:0.000} of the most (the drops: {3:0.000}); {4:0} a second in all", hard, one.X, one.X / got.X, should, one.Y);
                }

                _yardMap = false;
                float speed = 2f;
                Vector2 slower = Vector2.Zero;
                Vector3 full2 = falls;
                falls /= speed;
                slower = many(2f, 4.5f);
                falls = full2;
                YardJudge(Math.Abs(slower.X / got.X * speed - 1f) < 0.15f, "drops at half their speed: {0:0.0}, {1:0.00} times as many", slower.X, slower.X / got.X);
                RainDrops.Wanted snow = want;
                snow.Flakes = 1f;
                YardJudge(Splashes.Many(snow) <= 0f, "snow: none");
            }
        }

        private static void YardPlaces(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            var views = new[]
            {
                new { Name = "the whole yard", At = YardFrom(new Vector3(-2f, 1.75f, -14f), 0f, 8f), Hands = true },
                new { Name = "under the roof", At = YardFrom(new Vector3(-12f, 1.75f, -1f), 35f, 15f), Hands = false },
                new { Name = "the lee of the wall", At = YardFrom(new Vector3(4.5f, 1.75f, 3.5f), -90f, 25f), Hands = false },
                new { Name = "the weather side of the wall", At = YardFrom(new Vector3(-3.5f, 1.75f, 3.5f), 90f, 10f), Hands = false },
                new { Name = "the slope", At = YardFrom(new Vector3(3f, 1.75f, 4f), 90f, 10f), Hands = false },
                new { Name = "the ground under the rock", At = YardFrom(new Vector3(16f, 1f, -8f), 40f, 10f), Hands = false },
                new { Name = "inside the room", At = YardFrom(new Vector3(7.4f, 1.75f, -5f), -90f, 15f), Hands = false },
            };
            using (var into = new YardPicture(device, 960, 540))
            {
                foreach (var view in views)
                {
                    _yardNet = null;
                    YardSee(context, into, view.At, want.Lens, view.Hands);
                    int all = 0, wrong = 0, far = 0, tilted = 0, hands = 0, away = 0;
                    double off = 0.0, worst = 0.0;
                    for (int n = 0; n < 60; n++)
                    {
                        YardFrame(device, context, into, view.At, want, falls, dt, false, false, null);
                        foreach (Landed one in YardLanded(device, context, view.At, dt))
                        {
                            if (one.Pane)
                                continue;       // (those have a check of their own)
                            all++;
                            // How far is the nearest that is solid, along the way it faces?
                            YardHit under = YardLook(one.At + one.Normal * 0.25f, -one.Normal);
                            float gap = under.Far > 0f ? Math.Abs(under.Far - 0.25f) : 9f;
                            float distance = (one.At - view.At.Eye).Length();
                            if (distance < 1.15f) hands++;
                            if (distance > 36f) away++;
                            off += gap;
                            worst = Math.Max(worst, Math.Min(gap, 1.0));
                            if (gap > 0.05f + 0.004f * distance) far++;
                            if (under.Far > 0f && Vector3.Dot(under.Normal, one.Normal) < 0.97f) tilted++;
                            if (YardDry(one.At + one.Normal * 0.01f, one.Normal, falls))
                            {
                                // (Within half a place of the shelter's own map of an edge it may go either way.)
                                bool nearEdge = false;
                                for (int k = 0; k < 8 && !nearEdge; k++)
                                    nearEdge = !YardDry(one.At + one.Normal * 0.02f + new Vector3((float)Math.Cos(k * 0.785), 0.3f * (k & 1), (float)Math.Sin(k * 0.785)) * (under.What == 1 ? 1.3f : 0.7f), one.Normal, falls);
                                if (!nearEdge) wrong++;
                            }
                        }
                    }

                    int dry = 0, wet = 0;
                    for (int y = 0; y < into.Tall; y += 4)
                        for (int x = 0; x < into.Wide; x += 4)
                        {
                            int n = x + y * into.Wide;
                            if (into.Ahead[n] <= 1f / 30f || into.What[n] == 3) continue;
                            Vector3 at = view.At.Eye + (view.At.Ahead + view.At.Right * (((x + 0.5f) / into.Wide * 2f - 1f) * want.Lens.X) + view.At.Up * ((1f - (y + 0.5f) / into.Tall * 2f) * want.Lens.Y)) / into.Ahead[n];
                            if (Vector3.Dot(into.Normals[n], falls) >= 0f || YardDry(at, into.Normals[n], falls)) dry++; else wet++;
                        }

                    YardJudge(wrong == 0 && hands == 0 && away == 0 && far <= all / 100 && tilted <= all / 50, "{0}: {1} splashes in a second; on dry places {2} ({3:P0} of what is seen is dry), off the surface {4} (on the mean {5:0.0} mm, the worst {6:0} mm), facing wrongly {7}, on the hands {8}, further than 36 m {9}",
                        view.Name, all, wrong, dry / (double)Math.Max(dry + wet, 1), far, all > 0 ? off / all * 1000.0 : 0.0, worst * 1000.0, tilted, hands, away);
                }

                // Nothing but sky.
                YardMoment sky = YardFrom(new Vector3(0f, 1.75f, -14f), 180f, -60f);
                YardSee(context, into, sky, want.Lens, false);
                int some = 0;
                for (int n = 0; n < 30; n++)
                {
                    YardFrame(device, context, into, sky, want, falls, dt, false, false, null);
                    foreach (Landed one in YardLanded(device, context, sky, dt)) some += one.Pane ? 0 : 1;
                }

                YardJudge(some == 0, "looking at the sky: {0}", some);
            }
        }

        // The windows: how many land on each, where on it and on which side of it, from outside and from inside, and with the house under way.
        private static void YardWindows(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            var views = new[]
            {
                new { Name = "from outside, before the west window", At = YardFrom(new Vector3(0.8f, 1.7f, -5f), 90f, 0f), Speed = Vector3.Zero },
                new { Name = "from inside the room", At = YardFrom(new Vector3(6.6f, 1.7f, -5f), -90f, -10f), Speed = Vector3.Zero },
                new { Name = "by the pane under the roof", At = YardFrom(new Vector3(-8f, 1.7f, 4.4f), 90f, 0f), Speed = Vector3.Zero },
                new { Name = "inside, the house going east at 12 m/s", At = YardFrom(new Vector3(6.6f, 1.7f, -5f), 90f, -10f), Speed = new Vector3(12f, 0f, 0f) },
            };
            using (var into = new YardPicture(device, 960, 540))
                foreach (var view in views)
                {
                    int[] landed = new int[YardPanes.Length];
                    int wrong = 0, inner = 0, off = 0, moved = 0, frames = 300;
                    double hands = 0.0;
                    _yardNet = null;
                    for (int n = 0; n < frames; n++)
                    {
                        // (Under way it goes on from frame to frame, and the camera rides in it. The picture of it is the same.)
                        Vector3 went = view.Speed * (n * dt);
                        YardMoment now = view.At;
                        if (view.Speed != Vector3.Zero)
                            now = new YardMoment { Eye = now.Eye + went, Ahead = now.Ahead, Right = now.Right, Up = now.Up, Went = went, Speed = view.Speed, Camera = now.Camera + (Vector3D)YardWorld(went) };
                        if (n == 0)
                            YardSee(context, into, now, want.Lens, false);
                        YardFrame(device, context, into, now, want, falls, dt, false, false, null);
                        foreach (Landed one in YardLanded(device, context, now, dt))
                        {
                            if (!one.Pane)
                                continue;
                            Vector3 at = one.Rides ? one.At : one.At - went;
                            if (one.Rides != (view.Speed != Vector3.Zero)) moved++;
                            int which = 0;
                            while (which < YardPanes.Length && (Vector3.Abs(at - YardPanes[which].Center) - YardPanes[which].HalfExtents).Max() > 0.004f) which++;
                            if (which == YardPanes.Length) { off++; continue; }
                            landed[which]++;
                            Vector3 past = falls - view.Speed;
                            // (On the face that the rain comes to, and not on the one behind it.)
                            Vector3 half = YardPanes[which].HalfExtents, from = (at - YardPanes[which].Center) / half;
                            int axis = half.X < half.Y && half.X < half.Z ? 0 : half.Y < half.Z ? 1 : 2;
                            if (from.GetDim(axis) * past.GetDim(axis) > -0.9f * Math.Abs(past.GetDim(axis)) || one.Normal.GetDim(axis) * past.GetDim(axis) >= 0f) inner++;
                            if (YardDry(at + one.Normal * 0.1f, one.Normal, past) && YardDry(at + one.Normal * 0.1f + new Vector3(0f, 0.45f, 0f), one.Normal, past) && YardDry(at + one.Normal * 0.1f - new Vector3(0f, 0.45f, 0f), one.Normal, past)) wrong++;
                        }
                    }

                    var said = new StringBuilder();
                    int all = 0;
                    foreach (int one in landed) all += one;
                    bool good = wrong <= all / 100 && inner == 0 && off == 0 && moved == 0;
                    for (int k = 0; k < landed.Length; k++)
                    {
                        // (Where a pane is partly dry the net has the edge to half a metre.)
                        // (How many there ought to be: thinned with the distance as all are, over the open part of the pane.)
                        Vector3 past = falls - view.Speed;
                        double should = 0.0;
                        BoundingBox pane = YardPanes[k];
                        Vector3 half = pane.HalfExtents;
                        int axis = half.X < half.Y && half.X < half.Z ? 0 : half.Y < half.Z ? 1 : 2;
                        const int cuts = 24;
                        int open = 0;
                        for (int i = 0; i < cuts * cuts; i++)
                        {
                            Vector3 at = pane.Center, out_ = Vector3.Zero;
                            at.SetDim((axis + 1) % 3, at.GetDim((axis + 1) % 3) + ((i % cuts + 0.5f) / cuts * 2f - 1f) * half.GetDim((axis + 1) % 3));
                            at.SetDim((axis + 2) % 3, at.GetDim((axis + 2) % 3) + ((i / cuts + 0.5f) / cuts * 2f - 1f) * half.GetDim((axis + 2) % 3));
                            out_.SetDim(axis, -Math.Sign(past.GetDim(axis)));
                            float away = (at - view.At.Eye).Length();
                            if (away > 0.45f && !YardDry(at + out_ * 0.05f, out_, past, true))
                            {
                                open++;
                                should += Math.Min(Math.Abs(past.GetDim(axis)), 2f * falls.Length()) * 4.0 * half.GetDim((axis + 1) % 3) * half.GetDim((axis + 2) % 3) / (cuts * cuts) * Math.Max(Math.Min(1.0, 25.0 / (away * away)), want.Crowd * Math.Pow(Math.Min(1.0, Math.Max(want.Close, 5f) / away), 4.0)) * MathHelper.Clamp((36f - away) / 16.2f, 0f, 1f);
                            }
                        }

                        should *= RainDrops.Near * want.Many;
                        double got = landed[k] / (frames * dt);
                        good &= should < 0.5 ? got < 0.5 : Math.Abs(got / should - 1.0) < (open < cuts * cuts * 9 / 10 ? 0.35 : 0.1) + 3.0 / Math.Sqrt(should * frames * dt);
                        said.AppendFormat(CultureInfo.InvariantCulture, "; {0} {1:0.0} a second (should be {2:0.0})", PaneNames[k], got, should);
                    }

                    // (What the processor does for them.)
                    Vector2 took = YardTook(device, context, () => { }, () => { YardFrame(device, context, into, view.At, want, falls, dt, false, false, null); });
                    _yardPanes = false;
                    Vector2 less = YardTook(device, context, () => { }, () => { YardFrame(device, context, into, view.At, want, falls, dt, false, false, null); });
                    _yardPanes = true;
                    YardJudge(good, "{0}{1}; on dry places {2} (further than half a metre from where it is wet), on the inner face {3}, off the glass {4}, not kept as they should be {5}; for them {6:0.000} ms more on the card", view.Name, said, wrong, inner, off, moved, took.X - less.X);
                }
        }

        // Whether each stays where it was born on the picture while the camera goes and turns: the light of the splashes alone, on black, against where their first places are to be seen now.
        private static void YardStill(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            foreach (var move in new[]
            {
                new { Name = "standing still", Go = Vector3.Zero, Turn = 0f, Ship = Vector3.Zero, Fps = 60f },
                new { Name = "walking to the side at 5 m/s", Go = new Vector3(5f, 0f, 0f), Turn = 0f, Ship = Vector3.Zero, Fps = 60f },
                new { Name = "going ahead at 8 m/s and turning 90 degrees a second", Go = new Vector3(0f, 0f, 8f), Turn = 90f, Ship = Vector3.Zero, Fps = 60f },
                new { Name = "flying up at 50 m/s", Go = new Vector3(0f, 50f, 0f), Turn = 0f, Ship = Vector3.Zero, Fps = 60f },
                new { Name = "standing by while the blocks go past at 6 m/s", Go = Vector3.Zero, Turn = 0f, Ship = new Vector3(0f, 0f, 6f), Fps = 60f },
            })
            {
                using (var into = new YardPicture(device, 1920, 1080))
                {
                    RainDrops.Wanted few = want;
                    few.Many = Math.Min(want.Many, 0.25f);      // (few, so that they lie apart)
                    var firsts = new Dictionary<long, Vector3>();
                    double sum = 0.0, worst = 0.0, went = 0.0;
                    int looked = 0;
                    var offs = new List<double>();
                    for (int n = 0; n < 24; n++)
                    {
                        float t = n * dt;
                        YardMoment now = YardFrom(new Vector3(-3f, 1.75f, -13f) + move.Go * t, move.Turn * t - move.Turn * 0.2f, 25f, move.Ship * t, move.Ship);
                        YardSee(context, into, now, want.Lens, false);
                        context.ClearRenderTargetView(into.Target, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 1f));
                        YardFrame(device, context, into, now, few, falls, dt, false, true, null);
                        List<Landed> all = YardLanded(device, context, now, dt, true);
                        float clock = _yardClock(device, context);
                        if (n < 12) { foreach (Landed one in all) if (!firsts.ContainsKey(one.Key)) firsts[one.Key] = one.At; continue; }

                        float[] light = YardRead(device, context, into);
                        var seen = new List<Vector4>();
                        foreach (Landed one in all)
                        {
                            Vector3 first = firsts.TryGetValue(one.Key, out Vector3 f) ? f : firsts[one.Key] = one.At;
                            went = Math.Max(went, (first - one.At).Length());
                            Vector3 from = first + (one.Rides ? now.Went : Vector3.Zero) - now.Eye;
                            float z = Vector3.Dot(from, now.Ahead);
                            seen.Add(new Vector4((0.5f + 0.5f * Vector3.Dot(from, now.Right) / z / want.Lens.X) * into.Wide, (0.5f - 0.5f * Vector3.Dot(from, now.Up) / z / want.Lens.Y) * into.Tall, z, clock - one.Born));
                        }

                        foreach (Vector4 one in seen)
                        {
                            // Those from 3 to 25 m off with no other within twice the window, in the first part of their life, when the burst sits over the place itself.
                            float half = 0.10f / one.Z / want.Lens.Y * 0.5f * into.Tall;
                            if (one.Z < 3f || one.Z > 25f || one.W > 0.09f || one.W < dt || one.X < half || one.Y < half || one.X > into.Wide - half || one.Y > into.Tall - half) continue;
                            bool alone = true;
                            foreach (Vector4 other in seen)
                                alone &= other == one || Math.Abs(other.X - one.X) > 2.5f * half || Math.Abs(other.Y - one.Y) > 2.5f * half;
                            if (!alone) continue;
                            double s = 0.0, sx = 0.0;
                            for (int y = (int)(one.Y - half); y <= (int)(one.Y + half); y++)
                                for (int x = (int)(one.X - half); x <= (int)(one.X + half); x++)
                                    if (x >= 0 && y >= 0 && x < into.Wide && y < into.Tall) { float v = light[(x + y * into.Wide) * 3 + 1]; s += v; sx += v * (x + 0.5); }
                            if (s <= 1e-6) continue;
                            // (Across only: up and down the burst stands over its place, by its own height.)
                            double off = Math.Abs(sx / s - one.X) / into.Tall * 2.0 * want.Lens.Y * one.Z;
                            offs.Add(off);
                            sum += off;
                            worst = Math.Max(worst, off);
                            looked++;
                        }
                    }

                    offs.Sort();
                    YardJudge(looked > 20 && sum / looked < 0.012 && went < 0.002, "{0}: {1} looked at on 12 frames: the middle of the light is {2:0.0} mm on the mean from the place they were born at ({3:0.0} mm nineteen times in twenty: a splash is 40 to 80 mm wide and its drops fly by chance); the place kept for them moved {4:0.00} mm at the most",
                        move.Name, looked, sum / Math.Max(looked, 1) * 1000.0, offs.Count > 0 ? offs[(int)(offs.Count * 0.95)] * 1000.0 : 0.0, went * 1000.0);
                }
            }
        }

        private static float _yardClock(Device device, DeviceContext context)
        {
            Splashes.Told(device, context, out float clock, out _, out _, out _);
            return clock;
        }

        // How long the card takes over something, by its own clock (x), and the processor to ask for it (y), milliseconds: the middle one of so many goes, each with the card busy before it.
        private static Vector2 YardTook(Device device, DeviceContext context, Action before, Action what)
        {
            var card = new List<double>();
            var hands = new List<double>();
            using (var whole = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
            using (var begins = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var ends = new Query(device, new QueryDescription { Type = QueryType.Timestamp }))
                for (int go = 0; go < 200; go++)
                {
                    context.Begin(whole);
                    before();
                    context.End(begins);
                    long at = System.Diagnostics.Stopwatch.GetTimestamp();
                    what();
                    hands.Add((System.Diagnostics.Stopwatch.GetTimestamp() - at) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                    context.End(ends);
                    context.End(whole);
                    QueryDataTimestampDisjoint clock;
                    while (!context.GetData(whole, out clock)) { }
                    if (!clock.Disjoint && context.GetData(begins, out long one) && context.GetData(ends, out long two))
                        card.Add((two - one) * 1000.0 / clock.Frequency);
                }

            card.Sort();
            hands.Sort();
            return new Vector2(card.Count > 0 ? (float)card[card.Count / 2] : -1f, (float)hands[hands.Count / 2]);
        }

        private static void YardTimes(Device device, DeviceContext context, RainDrops.Wanted want, Vector3 falls)
        {
            float times = TestTime;
            TestTime = Math.Max(TestTime, 60f);
            foreach (int wide in new[] { 1920, 3840 })
                using (var into = new YardPicture(device, wide, wide * 9 / 16))
                {
                    foreach (var view in new[]
                    {
                        new { Name = "the whole yard", At = YardFrom(new Vector3(-2f, 1.75f, -14f), 0f, 8f), Meadow = false },
                        new { Name = "looking down at the deck", At = YardFrom(new Vector3(-3f, 1.75f, -10f), 0f, 55f), Meadow = false },
                        new { Name = "a meadow before the deck, what grows not told", At = MeadowFrom, Meadow = true },
                        new { Name = "a meadow before the deck", At = MeadowFrom, Meadow = true },
                    })
                    {
                        _yardMeadow = view.Meadow;
                        _yardTold = !view.Name.EndsWith("not told", StringComparison.Ordinal);
                        YardSee(context, into, view.At, want.Lens, false);
                        YardPaint(context, into, 0.1f, new Vector3(0.1f));
                        const float dt = 1f / 90f;
                        for (int n = 0; n < 30; n++)
                            YardFrame(device, context, into, view.At, want, falls, dt, false, true, null);
                        int live = YardLanded(device, context, view.At, dt, true).Count;
                        Splashes.Told(device, context, out _, out _, out _, out int looks);
                        // (Each with all the falling drops found and drawn just before, so that the card is awake and has something to wait for; then with and without, all of it together.)
                        Action drops = () => { WeatherState.Splashes = 0f; YardFrame(device, context, into, view.At, want, falls, dt, true, true, null); };
                        float was = WeatherState.Splashes;
                        Func<float, int, Vector2> took = (many, way) => YardTook(device, context, drops, () => { WeatherState.Splashes = many; YardFrame(device, context, into, view.At, want, falls, dt, way == 2, way > 0, null); });
                        Vector2 nothing = took(0f, 0), find = took(was, 0), all = took(was, 1), without = took(0f, 2), with = took(was, 2);
                        WeatherState.Splashes = was;
                        YardSay("  {0} x {1}, {2}: on the card {3:0.0000} ms (finding {4:0.0000}, drawing {5:0.0000}); all that falls with them {6:0.000}, without {7:0.000}: {8:0.000} more; on the processor {9:0.0000} ms; {10} live, {11} places looked at a frame",
                            into.Wide, into.Tall, view.Name, all.X - nothing.X, find.X - nothing.X, all.X - find.X, with.X, without.X, with.X - without.X, all.Y - nothing.Y, live, looks);
                    }
                }

            _yardMeadow = false;

            // What the windows ask of the processor, with far more of them than there are at most places: 400 panes of 2.5 m round the camera, each of twelve triangles; and a model with 1500 triangles of glass gone through once, when it is first met.
            {
                YardMoment now = YardFrom(new Vector3(0f, 1.7f, 0f), 0f, 0f);
                _testState = YardState(now, falls);
                _yardGlass = null;
                YardNet(now, true, 0.01f);
                Scene.GlassItem one = _yardGlass[0].Items[0];
                var many = new Scene.GlassItem[400];
                for (int n = 0; n < many.Length; n++)
                {
                    many[n] = one;
                    many[n].Centre = now.Eye + YardFirst + new Vector3(n % 20 * 1.5f - 15f, 6f + (n & 3), n / 20 * 1.5f - 15f);
                    many[n].At = Matrix.CreateTranslation(many[n].Centre);
                }

                var net = new PaneShadow();
                net.Follow(5, new List<PaneShadow.Panes> { new PaneShadow.Panes { Grid = 5, Items = many, Own = true } }, now.Eye + YardFirst);
                MatrixD toWorld = MatrixD.Invert(YardInv(Vector3.Zero));
                for (int n = 0; n < 40; n++)
                    net.Step(FallShadow.Ask(_testState, toWorld, FallShadow.Falling, 5), FallShadow.Ask(_testState, toWorld, FallShadow.Lasting, 5), 1f / 60f, 0.3f, null);
                YardSay("  400 windows near by, on the processor: " + Splashes.LayTook(net, _testState, want, new Splashes.Wanted { Camera = now.Camera, Flow = YardWorld(falls), Seconds = 1f / 90f }));
                var glass = new List<Scene.ModelTriangle>();
                for (int n = 0; n < 1500; n++)
                {
                    float a = n * 0.01f, b = a + 0.02f;
                    glass.Add(Scene.TriangleOf(new Vector3((float)Math.Cos(a), n % 7 * 0.2f, (float)Math.Sin(a)), new Vector3((float)Math.Cos(b), n % 7 * 0.2f, (float)Math.Sin(b)), new Vector3((float)Math.Cos(a), n % 7 * 0.2f + 0.2f, (float)Math.Sin(a)), true));
                }

                Scene.OuterOf(glass);
                long began = System.Diagnostics.Stopwatch.GetTimestamp();
                Scene.GlassFace[] outer = Scene.OuterOf(glass);
                YardSay("  a model with 1500 triangles of glass, once: {0:0.00} ms ({1} of them outermost)", (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, outer.Length);
                _yardGlass = null;
                _yardNet = null;
            }

            TestTime = times;
        }

        private static void YardPictures(Device device, DeviceContext context, Resolved use, RainDrops.Wanted want, Vector3 falls)
        {
            const float dt = 1f / 60f;
            var views = new[]
            {
                new { Name = "yard", At = YardFrom(new Vector3(-2f, 1.75f, -14f), 0f, 8f), Hands = true },
                new { Name = "deck", At = YardFrom(new Vector3(-3f, 1.75f, -10f), 0f, 35f), Hands = false },
                new { Name = "wall-edge", At = YardFrom(new Vector3(0.3f, 1.9f, -4f), 0f, 18f), Hands = false },
                new { Name = "roof-edge", At = YardFrom(new Vector3(-12.5f, 1.75f, 0f), 50f, 18f), Hands = false },
                new { Name = "window-outside", At = YardFrom(new Vector3(1.6f, 1.75f, -6.2f), 65f, 2f), Hands = false },
                new { Name = "window-inside", At = YardFrom(new Vector3(6.9f, 1.7f, -4.6f), -98f, -2f), Hands = false },
                new { Name = "window-roof", At = YardFrom(new Vector3(6.25f, 1.7f, -6.3f), 0f, -55f), Hands = false },
                new { Name = "window-dry", At = YardFrom(new Vector3(-8.6f, 1.7f, 3f), 70f, 3f), Hands = false },
                new { Name = "slope", At = YardFrom(new Vector3(3.5f, 1.9f, 4f), 90f, 12f), Hands = false },
            };
            string[] only = TestSplashOnly.Length > 0 ? TestSplashOnly.Split('+') : null;
            using (var into = new YardPicture(device, (int)Math.Max(TestSplashWide, 640f), (int)Math.Max(TestSplashWide, 640f) * 9 / 16))
                foreach (var view in views)
                {
                    if (only != null && Array.IndexOf(only, view.Name) < 0)
                        continue;
                    YardSee(context, into, view.At, want.Lens, view.Hands);
                    foreach (float hard in new[] { 1f, 0.5f, 0.25f })
                    {
                        YardRain(device, context, use, hard);
                        YardPaint(context, into, 0f, Vector3.Zero);
                        for (int n = 0; n < 16; n++)
                            YardFrame(device, context, into, view.At, want, falls, dt, false, false, null);
                        // (A white sheet lit as the splashes are: the picture is painted by it, and shown so that it is nearly white by day.)
                        List<Landed> landed = YardLanded(device, context, view.At, dt, true);
                        float white = YardWhite(landed);
                        YardPaint(context, into, white, new Vector3(0.55f, 0.6f, 0.68f) * white);
                        YardFrame(device, context, into, view.At, want, falls, dt, true, true, null);
                        // (At night the eye opens too, but not all the way.)
                        float shown = TestSplashShown > 0f ? TestSplashShown : 1f / Math.Max(white, 1e-6f);
                        string name = System.IO.Path.Combine(TestSplashOut, "splash-" + view.Name + "-" + (hard * 100f).ToString("0", CultureInfo.InvariantCulture) + TestSplashTag + ".png");
                        YardSave(YardRead(device, context, into), into.Wide, into.Tall, shown, name);
                        YardSay("  {0}: {1} live; the light of one {2:0.00000}", name, landed.Count, white);
                    }
                }
        }

        public static string TestSplashOnly = "", TestSplashTag = "";
        public static float TestSplashWide = 1920f, TestSplashShown = 0f;
        public static float TestSplashLean = 0f, TestSplashMaps = 0f;      // how far the rain leans (0: YardLean); and by which maps the pictures are drawn and the times taken, as _yardMaps has them

        private static float YardWhite(List<Landed> landed)
        {
            var all = new List<float>();
            foreach (Landed one in landed)
                all.Add(one.Red);
            all.Sort();
            return all.Count > 0 ? all[all.Count / 2] : _yardWhite;
        }

        private static float _yardWhite = 0.1f;
    }
}
