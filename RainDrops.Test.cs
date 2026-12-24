using System;
using System.Collections.Generic;
using System.Globalization;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>The falling drops in a picture drawn outside the game (Sky.Picture): what the game would say of them, made up, and how long the card takes over them.</summary>
    internal static unsafe partial class Sky
    {
        //   TestDropsTrue 1 (with TestRain, how many): the drops are drawn as the loaded settings have them, size, length, distance, brightness and the bending of what is behind them, and not
        //                 plain ones. With TestTime the card's time for laying all over the world is said too. (With TestTime and TestRain the time for the drops is said either way.)
        //   TestFly       metres a second the camera goes forward through the drops; TestFlyUp, TestFlyAside likewise.  TestFallen  how many metres the drops have fallen: another picture of the same rain.
        //   TestShower    metres: it rains only in a round shower whose middle is so far ahead, TestShowerWide metres from its middle to its side. Under 0: by the card's own map of the rain round the camera, as in the game.
        //   TestLamp      how bright a lamp to the right of the camera is that shines across the view (0: none).
        //   TestDropStep  seconds of rain between one measured frame and the next (TestFlicker).
        //   TestNoDrops   1: none are drawn, with all else as it is with them (for tools\fault-check.ps1).
        //   TestShelterView 1: the coloured view of what keeps the drops off (as the setting shelterView), every drop drawn green, red or blue.
        //   TestDrips     how wet the edges of the roof of TestRoof are, 0 to 1: drops fall from them (EdgeDrips.cs), with or without TestRain.  TestDripsAt  seconds: another moment of it.
        public static float TestDrips = 0f, TestDripsAt = 0f;
        public static float TestShelterView = 0f;
        public static float TestNoDrops = 0f, TestDropsTrue = 0f, TestFly = 0f, TestFlyUp = 0f, TestFlyAside = 0f, TestFallen = 0f, TestShower = 0f, TestShowerWide = 15f, TestLamp = 0f, TestDropStep = 0.0166667f;

        // The made-up roof of TestRoof, two cells over the camera over half of the grid, two words a cell (RainStops' picture). TestRoof 1: solid.
        // TestRoof 2: in three strips across the view, a plate, a grating that lets three fifths of the rain by (the stock Grating mask is 0.40
        // solid), and a girder roof whose beams cover a sixth of each part; the grating and the beams only in the top quarter of the cell.
        private static ulong[] TestRoofCells()
        {
            var cells = new ulong[2 * 16 * 16 * 16];
            for (int z = 0; z < 16; z++)
                for (int x = 0; x < 9; x++)
                {
                    int cell = x + 6 * 16 + z * 256;
                    if (TestRoof < 1.5f || z < 5)
                    {
                        cells[2 * cell] = cells[2 * cell + 1] = ulong.MaxValue;
                        continue;
                    }

                    float cover = z < 11 ? 0.40f : 1f / 6f;
                    for (int part = 0; part < 64; part++)
                    {
                        if ((part >> 2 & 3) == 3)       // (the top layer of parts: the cell's y is the second of a part's three)
                            BlockCover.Put(cells, cell, part, BlockCover.Level(cover, cell * 64 + part));
                    }
                }

            return cells;
        }

        // The shelter of TestRoof 3 and 4: forty metres a side, open all round, its underside twenty metres over the camera, which stands under its middle; 3 of blocks, on a post
        // at each corner, 4 of ground. It is there for what falls and in what is solid in the picture (black, if no ground is drawn with it).
        // And 5 a gazebo of blocks: ten metres a side on four posts, its underside five metres over a deck, its middle eleven metres ahead of the camera, which is two and a half over the deck.
        private const int ShelterCells = 24;        // the box of it: cells of 2.5 m
        private static Vector3 _testRoofOff;        // how far its middle is from the camera, east, up and north
        private static bool Gazebo => TestRoof > 4.5f;
        private static FallShadow.Blocks _testBlocks;
        private static FallShadow.Ground _testGround;
        private static float _testRoofFor = -1f;    // which of them those two are of

        // What keeps the rain off in a picture: nothing, or what TestRoof says. `lean`: how far the rain goes east for each metre it falls.
        private static void TestKeeps(Device device, DeviceContext context, Vector3 east, Vector3 up, Vector3 north, float lean, Vector3 ahead)
        {
            _testRoofOff = Gazebo ? Vector3.Normalize(new Vector3(Vector3.Dot(ahead, east), 0f, Vector3.Dot(ahead, north))) * 11f : Vector3.Zero;
            var state = new FallShadow.State();
            for (int way = 0; way < FallShadow.Ways; way++)
                state.Goes[way] = (east * lean - up) * 8f;
            if (_testRoofFor != TestRoof)
            {
                _testBlocks = null;
                _testGround = null;
                _testRoofFor = TestRoof;
            }

            if (TestRoof > 3.5f && !Gazebo)
            {
                if (_testGround == null || _testGround.Lean.X != lean)
                {
                    var high = new float[RainTops.Side * RainTops.Side];
                    for (int n = 0; n < high.Length; n++)
                    {
                        // (Over each line that meets the slab on its way down: what is met first is its upper side, or one of its sides.)
                        float e = n % RainTops.Side + 0.5f - RainTops.Side / 2, top = RainTops.None;
                        for (float u = 24f; u > 20f && top < 0f; u -= 0.25f)
                            top = Math.Abs(e - lean * u) < 20f && Math.Abs(n / RainTops.Side + 0.5f - RainTops.Side / 2) < 20f ? u : top;
                        high[n] = top;
                    }

                    _testGround = new FallShadow.Ground { High = high, Place = 1f, East = east, North = north, Up = up, Lean = new Vector2(lean, 0f), FirstX = -RainTops.Side / 2, FirstY = -RainTops.Side / 2 };
                }

                state.Grounds[0] = _testGround;
            }
            else if (TestRoof > 0.5f)
            {
                bool shelter = TestRoof > 2.5f;
                int side = shelter ? ShelterCells : 16;
                if (_testBlocks == null)
                    _testBlocks = new FallShadow.Blocks { Cells = shelter ? TestShelterCells() : TestRoofCells(), X = side, Y = 16, Z = side };
                // (The camera is at the middle of the box across, and four cells up in it, or at half a cell over the foot of the shelter's posts.)
                float foot = Gazebo ? 2f : shelter ? 1f : 4f;
                MatrixD into = MatrixD.Identity;
                into.M11 = east.X; into.M21 = east.Y; into.M31 = east.Z; into.M41 = (side / 2 - 0.5) * 2.5 - _testRoofOff.X;
                into.M12 = up.X; into.M22 = up.Y; into.M32 = up.Z; into.M42 = (foot - 0.5) * 2.5;
                into.M13 = north.X; into.M23 = north.Y; into.M33 = north.Z; into.M43 = (side / 2 - 0.5) * 2.5 - _testRoofOff.Z;
                state.Blocks = _testBlocks;
                state.Count = 1;
                state.Grids[0] = new FallShadow.Grid { Id = 1, WorldInv = into, Size = 2.5, Dims = new Vector3I(side, 16, side) };
            }

            FallShadow.Send(device, context, state);
            FallShadow.Bind(context.PixelShader);
            _testState = state;
        }

        private static FallShadow.State _testState;

        // The drips of the made-up roof: the edges found as in the game, at a moment of the clock. (Of rock there is no body here to be read, only its map: shelter-check has that.)
        private static bool TestDripsFind(Vector3[] axes, Vector3 flow, Vector2 lens, float seconds)
        {
            if (TestDrips <= 0f || _testState == null)
                return false;
            List<EdgeDrips.Edge> edges = EdgeDrips.Find(_testState, null, axes[2], Math.Max(WeatherState.EdgeDrips, 0f));
            for (int n = 0; n < edges.Count; n++)
            {
                EdgeDrips.Edge edge = edges[n];
                edge.Sure = true;       // (the made-up blocks have no model to be asked)
                edges[n] = edge;
            }

            Vector3 goes = axes[0] * flow.X + axes[1] * flow.Y + axes[2] * flow.Z;
            EdgeDrips.Put(EdgeDrips.Made(edges, _testState, goes), TestDrips, flow, 1000.0 + TestDripsAt + seconds);
            int live = EdgeDrips.Drop(_testState, axes[0], axes[1], axes[2], new Vector3(_testData.Right.X, _testData.Right.Y, _testData.Right.Z), new Vector3(_testData.Up.X, _testData.Up.Y, _testData.Up.Z),
                -new Vector3(_testData.Back.X, _testData.Back.Y, _testData.Back.Z), lens);
            _fallsSaid += string.Format(CultureInfo.InvariantCulture, "\n  drips from edges: {0} places, {1} in sight, {2} drops", edges.Count, EdgeDrips.PointsNow, live);
            return live > 0;
        }


        private static ulong[] TestShelterCells()
        {
            var cells = new ulong[2 * ShelterCells * 16 * ShelterCells];
            if (Gazebo)
            {
                for (int n = 0; n < cells.Length / 2; n++)
                {
                    int x = n % ShelterCells, y = n / ShelterCells % 16, z = n / (ShelterCells * 16);
                    bool deck = y == 0 && x >= 6 && x < 18 && z >= 6 && z < 18, over = x >= 10 && x < 14 && z >= 10 && z < 14, post = (x == 10 || x == 13) && (z == 10 || z == 13);
                    // (The roof is the lowest quarter of its cells, and a post is one part wide.)
                    for (int part = 0; part < 64; part++)
                    {
                        if (deck || over && (y == 3 && (part >> 2 & 3) == 0 || post && y > 0 && y < 3 && (part & 3) == (x == 10 ? 0 : 3) && part >> 4 == (z == 10 ? 0 : 3)))
                            BlockCover.Put(cells, n, part, 3);
                    }
                }

                return cells;
            }

            for (int z = 4; z < 20; z++)
                for (int x = 4; x < 20; x++)
                    for (int y = 0; y < 10; y++)
                        if (y == 9 || (x == 4 || x == 19) && (z == 4 || z == 19))
                            cells[2 * (x + ShelterCells * (y + 16 * z))] = cells[2 * (x + ShelterCells * (y + 16 * z)) + 1] = ulong.MaxValue;
            return cells;
        }

        // The shelter in what is solid in the picture: for each pixel one over how far in front of the camera it is, where it is nearer than what is there already.
        private static void TestRoofSeen(float[] depths, int wide, int tall, float lensX, float lensY, Vector3 right, Vector3 up, Vector3 forward, Vector3 gone, Vector3 east, Vector3 out_, Vector3 north)
        {
            var boxes = new List<BoundingBox> { new BoundingBox(new Vector3(-20f, 20f, -20f), new Vector3(20f, TestRoof > 3.5f ? 24f : 22.5f, 20f)) };
            if (TestRoof < 3.5f)
            {
                foreach (float x in new[] { -20f, 17.5f })
                    foreach (float z in new[] { -20f, 17.5f })
                        boxes.Add(new BoundingBox(new Vector3(x, -2.5f, z), new Vector3(x + 2.5f, 20f, z + 2.5f)));
            }

            if (Gazebo)
            {
                boxes.Clear();
                boxes.Add(new BoundingBox(new Vector3(-5f, 2.5f, -5f), new Vector3(5f, 3.125f, 5f)));
                boxes.Add(new BoundingBox(new Vector3(-15f, -5f, -15f), new Vector3(15f, -2.5f, 15f)));
                foreach (float x in new[] { -5f, 4.375f })
                    foreach (float z in new[] { -5f, 4.375f })
                        boxes.Add(new BoundingBox(new Vector3(x, -2.5f, z), new Vector3(x + 0.625f, 2.5f, z + 0.625f)));
            }

            _testRoofLit = new float[wide * tall];
            var from = new Vector3(Vector3.Dot(gone, east), Vector3.Dot(gone, out_), Vector3.Dot(gone, north)) - (Gazebo ? Vector3.Normalize(new Vector3(Vector3.Dot(forward, east), 0f, Vector3.Dot(forward, north))) * 11f : Vector3.Zero);
            for (int y = 0; y < tall; y++)
                for (int x = 0; x < wide; x++)
                {
                    Vector3 line = right * (((x + 0.5f) / wide * 2f - 1f) * lensX) + up * ((1f - (y + 0.5f) / tall * 2f) * lensY) + forward;
                    var ray = new Ray(from, new Vector3(Vector3.Dot(line, east), Vector3.Dot(line, out_), Vector3.Dot(line, north)));
                    foreach (BoundingBox box in boxes)
                    {
                        float? at = box.Intersects(ray);
                        if (!(at > 0.05f) || 1f / at.Value <= depths[x + y * wide])
                            continue;
                        depths[x + y * wide] = 1f / at.Value;

                        // (As bright as its side is turned to the sky, with the seams of its blocks and some patches, for the drops to have something behind them.)
                        Vector3 on = ray.Position + ray.Direction * at.Value;
                        float face = Math.Abs(on.Y - box.Max.Y) < 0.01f ? 1f : Math.Abs(on.Y - box.Min.Y) < 0.01f ? 0.18f : 0.55f;
                        float seam = Math.Min(Math.Min(Seam(on.X), Seam(on.Y)), Seam(on.Z)), patch = 0.85f + 0.15f * (float)(Math.Sin(on.X * 3.1 + on.Z * 1.7 + on.Y * 2.3) * Math.Sin(on.Z * 4.3 - on.X * 1.1 + on.Y));
                        _testRoofLit[x + y * wide] = face * patch * (seam < 0.02f ? 0.5f : 1f);
                    }
                }
        }

        private static float[] _testRoofLit;        // how bright each pixel of it is in the picture, 0 where it is not

        // The picture before the sky is laid over it: the shelter, and what is behind all.
        private static float[] TestRoofPaint(float red, float green, float blue)
        {
            var light = new float[_testRoofLit.Length * 4];
            for (int n = 0; n < _testRoofLit.Length; n++)
            {
                float lit = _testRoofLit[n] * 2.5f / TestGain;
                light[n * 4] = lit > 0f ? lit : red;
                light[n * 4 + 1] = lit > 0f ? lit : green;
                light[n * 4 + 2] = lit > 0f ? lit * 1.05f : blue;
                light[n * 4 + 3] = 1f;
            }

            return light;
        }

        // (How far from the nearest seam, for a place on a face; one that lies along the seam itself is not on it.)
        private static float Seam(float at)
        {
            float off = at / 2.5f - (float)Math.Floor(at / 2.5f);
            off = Math.Min(off, 1f - off) * 2.5f;
            return off < 0.002f ? 1f : off;
        }

        private static string _fallsSaid = "";
        private static Texture2D _testBehind;
        private static ShaderResourceView _testBehindView;

        // What the game's frame would say of the drops (NoteFalls), from the settings.
        private static void TestFalls(Resolved use, ref Frame frame, Instead instead)
        {
            float snow = MathHelper.Clamp(TestSnow, 0f, 1f);
            instead.StreakBend = null;
            frame.Flakes = snow;
            frame.Falls.Z = TestShower != 0f ? 1f : 0f;
            frame.Falls2 = new Vector4(0f, 1f, 0f, use.RainStreakLight);
            frame.FallsUp.W = Materials.Seen(use, snow, m => m.Grows);
            frame.FallsAt.W = Materials.Seen(use, snow, m => m.Far);
            frame.RainWay.W = Materials.Seen(use, snow, m => m.LampLit);
            frame.NearLamps = TestLamp > 0f ? 2f : 0f;
        }

        // Two lamps near the camera: one that shines across the view from the right, and a bare one to the left further on.
        private static void TestLamps(ref Constants data)
        {
            if (TestLamp <= 0f)
                return;
            var right = new Vector3(data.Right.X, data.Right.Y, data.Right.Z);
            var up = new Vector3(data.Up.X, data.Up.Y, data.Up.Z);
            var ahead = -new Vector3(data.Back.X, data.Back.Y, data.Back.Z);
            data.LampAt0 = new Vector4(right * 4f + up * 1.5f + ahead * 5f, 40f);
            data.LampHue0 = new Vector4(new Vector3(1f, 0.95f, 0.85f) * TestLamp, 0.8f);
            data.LampAim0 = new Vector4(Vector3.Normalize(right * -1f + ahead * 0.6f - up * 0.1f), 0f);
            data.LampAt1 = new Vector4(right * -5f + up * 1f + ahead * 12f, 12f);
            data.LampHue1 = new Vector4(new Vector3(1f, 0.7f, 0.4f) * TestLamp, -1f);
            data.LampAim1 = new Vector4(0f, 1f, 0f, 0f);
        }

        // A copy of the picture so far, for the drops to bend.
        private static void TestCopy(Device device, DeviceContext context, Texture2D picture)
        {
            Texture2DDescription d = picture.Description;
            d.BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget;
            if (_testBehind == null || _testBehind.Device.NativePointer != device.NativePointer)
            {
                TestBehindDone();
                _testBehind = new Texture2D(device, d);
                _testBehindView = new ShaderResourceView(device, _testBehind);
            }

            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            context.CopyResource(picture, _testBehind);
        }

        private static void TestBehindDone()
        {
            Dispose(ref _testBehindView);
            Dispose(ref _testBehind);
        }

        // The pass that lays all over the world timed (TestTime times over, into a picture of its own): the drops used to be searched for in it.
        private static void TestBehind(Device device, DeviceContext context, Texture2D picture, RenderTargetView target)
        {
            _fallsSaid = "";
            if (TestDropsTrue < 0.5f)
                return;
            TestCopy(device, context, picture);
            if (TestTime > 0.5f)
            {
                using (var scrap = new Texture2D(device, _testBehind.Description))
                using (var into = new RenderTargetView(device, scrap))
                {
                    context.OutputMerger.SetRenderTargets(into);
                    double ms = TestTook(device, context, () => context.Draw(3, 0));
                    _fallsSaid = string.Format(CultureInfo.InvariantCulture, "\n  laying all over the world: {0:0.000} ms for {1} x {2}", ms, scrap.Description.Width, scrap.Description.Height);
                }
            }

            context.OutputMerger.SetRenderTargets(target);
        }

        // The drops themselves, over the finished picture, as DrawHeld does it.
        private static void TestDropsRun(Device device, DeviceContext context, Resolved use, Texture2D picture, RenderTargetView target, ShaderResourceView solid, int kept, Vector2 lens, Vector3[] axes, int shot)
        {
            if (TestRain <= 0f && TestDrips <= 0f || TestNoDrops > 0.5f || Faults.Holds(Faults.Drops))
                return;

            float snow = MathHelper.Clamp(TestSnow, 0f, 1f);
            Vector3 forward = -new Vector3(_testData.Back.X, _testData.Back.Y, _testData.Back.Z), right = new Vector3(_testData.Right.X, _testData.Right.Y, _testData.Right.Z);
            Vector3 fly = forward * TestFly + right * TestFlyAside + axes[2] * TestFlyUp;
            var speed = new Vector3(Vector3.Dot(fly, axes[0]), Vector3.Dot(fly, axes[1]), Vector3.Dot(fly, axes[2]));
            Vector3 flow = new Vector3(_testData.Falls.X, _testData.Falls.Y, -1f) * (MathHelper.Lerp(7.5f, 1.5f, snow) * Materials.Seen(use, snow, m => m.Pace));
            RainDrops.Put(new Vector3D(1013.3, 407.1, 4.9) - (Vector3D)flow * (TestFallen / 7.5) + (Vector3D)(speed - flow) * (shot * TestDropStep), flow, speed);

            if (TestShower != 0f)
                TestRainMap(device, context, use);
            TestCopy(device, context, picture);
            if (!RainDrops.MadeFor(device))
                DropsMake(device);
            if (!RainDrops.MadeFor(device))
            {
                _fallsSaid += "\n  THE DROPS WERE NOT MADE: " + Faults.Drops.Message;
                return;
            }

            Texture2DDescription d = picture.Description;
            var want = new RainDrops.Wanted
            {
                Many = TestRain,
                Flakes = snow,
                Size = _testData.Falls3.X,
                Shown = _testData.Falls3.Y,
                Grows = _testData.FallsUp.W,
                Far = _testData.FallsAt.W,
                Close = TestDropsTrue > 0.5f ? WeatherState.RainStreakClose : 5f,
                Crowd = TestDropsTrue > 0.5f ? WeatherState.RainStreakCrowd : 1f,
                Length = use.RainStreakLength,
                FarLong = use.DropsFarLong,
                Lens = lens,
                Wide = d.Width,
                Tall = d.Height,
                East = axes[0], North = axes[1], Up = axes[2],
                Pictures = true,
                ShelterView = WeatherState.ShelterView || TestShelterView > 0.5f,
                Drips = TestDripsFind(axes, flow, lens, shot * TestDropStep),
            };
            _dripsCamera = fly;
            if (want.Drips && !EdgeDrips.MadeFor(device))
                EdgeDrips.Create(device, GustText);

            ShaderResourceView[] lines = KeptLines(kept);
            if (TestStandsOn > 0f)
            {
                TestStandsRun(device);
                return;
            }

            if (TestSplash > 0f)
            {
                TestSplashRun(device, context, use, want, axes, lines);
                return;
            }

            if (TestTime > 0.5f && shot == 0)
            {
                // (Into pictures of the two kinds the game can have here, by its setting for a fine picture: MyGBuffer.LBufferFormat. The picture being drawn is of neither, and laying over it takes another time.)
                double found = TestTook(device, context, () => TestFind(device, context, ref want, solid, lines));
                double map = TestShower < 0f ? TestTook(device, context, () => TestRainMap(device, context, use)) : 0.0;
                _fallsSaid += string.Format(CultureInfo.InvariantCulture, "\n  the drops: finding and lighting them {0:0.000} ms; the map of the rain round the camera {1:0.000}", found, map);
                foreach (Format kind in new[] { Format.R11G11B10_Float, Format.R16G16B16A16_Float })
                {
                    Texture2DDescription like = _testBehind.Description;
                    like.Format = kind;
                    using (var scrap = new Texture2D(device, like))
                    using (var into = new RenderTargetView(device, scrap))
                    using (var behind = new Texture2D(device, like))
                    using (var behindView = new ShaderResourceView(device, behind))
                    {
                        context.ClearRenderTargetView(into, new SharpDX.Mathematics.Interop.RawColor4(0.3f, 0.3f, 0.3f, 1f));
                        double all = TestTook(device, context, () => DropsRun(device, context, into, ref want, solid, behindView, null, null, lines));
                        double copy = TestTook(device, context, () => context.CopyResource(scrap, behind));
                        _fallsSaid += string.Format(CultureInfo.InvariantCulture, "\n    all of it in a picture of {0}: {1:0.000} ms, and the copy of the picture {2:0.000}", kind, all, copy);
                        if (want.Drips)
                        {
                            RainDrops.Wanted without = want;
                            without.Drips = false;
                            double less = TestTook(device, context, () => DropsRun(device, context, into, ref without, solid, behindView, null, null, lines));
                            RainDrops.Wanted only = want;
                            only.Many = 0f;
                            double alone = TestTook(device, context, () => DropsRun(device, context, into, ref only, solid, behindView, null, null, lines));
                            _fallsSaid += string.Format(CultureInfo.InvariantCulture, "\n      without the drips {0:0.000}: they take {1:0.000} ms; only they, no rain, {2:0.000} ms", less, all - less, alone);
                        }
                    }
                }
            }

            DropsTried(device, context, target, ref want, solid, _testBehindView, null, null, lines);
            if (Faults.Drops.Stopped)
                return;
            int[] counted = RainDrops.Counted(device, context);
            _fallsSaid += string.Format(CultureInfo.InvariantCulture, "\n  {0:N0} drops drawn (room for {1:N0}) and {5:N0} near ones, from {2:N0} lots of 256 places (room for {3:N0}); {4}", counted[1], RainDrops.DropsMost, counted[0], RainDrops.LotsMost, RainDrops.Said(), counted[2]);
            context.OutputMerger.SetRenderTargets(target);
        }

        // (Only the finding of them, for its own time: drawn into a picture of one pixel.)
        private static void TestFind(Device device, DeviceContext context, ref RainDrops.Wanted want, ShaderResourceView solid, ShaderResourceView[] lines)
        {
            DropsRun(device, context, null, ref want, solid, _testBehindView, null, null, lines);
        }

        private static float[] _testShowerGusts;        // (what the gusts make of a made-up shower at each place of the map)

        // The card's map of the rain round the camera: the real one, or a made-up round shower.
        private static void TestRainMap(Device device, DeviceContext context, Resolved use)
        {
            const int side = 384;
            if (_rainMap != null && _rainMap.Device.NativePointer != device.NativePointer)
            {
                Dispose(ref _rainMapView); Dispose(ref _rainMapTarget); Dispose(ref _rainMap);
                Dispose(ref _rainMostView); Dispose(ref _rainMostTarget); Dispose(ref _rainMost);
            }

            if (_rainMap == null)
                Target(device, side, side, Format.R32G32B32A32_Float, out _rainMap, out _rainMapTarget, out _rainMapView);
            if (_rainMost == null)
                Target(device, 48, 48, Format.R16G16_Float, out _rainMost, out _rainMostTarget, out _rainMostView);
            context.OutputMerger.SetBlendState(null);
            if (TestShower > 0f)
            {
                float reach = Math.Max(_testData.FallsAt.W, 100f) * 2.5f;
                var map = new float[side * side * 4];
                for (int y = 0; y < side; y++)
                {
                    for (int x = 0; x < side; x++)
                    {
                        float east = ((x + 0.5f) / side * 2f - 1f) * reach, north = ((y + 0.5f) / side * 2f - 1f) * reach - TestShower;
                        map[(x + y * side) * 4] = MathHelper.Clamp((TestShowerWide - (float)Math.Sqrt(east * east + north * north)) / 3f, 0f, 1f) * use.PrecipDensity * _testShowerRain * (_testShowerGusts == null ? 1f : _testShowerGusts[x + y * side]);
                        map[(x + y * side) * 4 + 2] = 2f;
                    }
                }

                context.UpdateSubresource(map, _rainMap, 0, side * 16);
            }
            else
            {
                context.OutputMerger.SetRenderTargets(_rainMapTarget);
                context.Rasterizer.SetViewport(0, 0, side, side);
                context.PixelShader.Set(_rainMapShader);
                context.Draw(3, 0);
                if (SprayOn && TestSprayRain != 1f)
                    SprayHarder(device, context, side);
            }

            context.OutputMerger.SetRenderTargets(_rainMostTarget);
            context.Rasterizer.SetViewport(0, 0, 48, 48);
            context.PixelShader.Set(_rainMostShader);
            context.PixelShader.SetShaderResource(15, _rainMapView);
            context.Draw(3, 0);
            context.PixelShader.SetShaderResource(15, null);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
        }

        // How long the card takes over something, in milliseconds: done TestTime times over, so that the card's clock is up, with the card waited for before and after; the quickest of five such goes.
        private static double TestTook(Device device, DeviceContext context, Action what)
        {
            int times = Math.Max((int)TestTime, 1);
            double least = double.MaxValue;
            using (var done = new Query(device, new QueryDescription { Type = QueryType.Event }))
            {
                for (int go = 0; go < 5; go++)
                {
                    context.End(done);
                    while (!context.GetData(done, out int before) || before == 0) { device.DeviceRemovedReason.CheckError(); }
                    long began = System.Diagnostics.Stopwatch.GetTimestamp();
                    for (int again = 0; again < times; again++)
                        what();
                    context.End(done);
                    while (!context.GetData(done, out int after) || after == 0) { device.DeviceRemovedReason.CheckError(); }
                    least = Math.Min(least, (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / times);
                }
            }

            return least;
        }
    }
}
