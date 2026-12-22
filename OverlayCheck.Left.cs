using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;

namespace WeatherSurfaces
{
    // The scenes in which something stands over a part of the deck and of the ground, for the wet and the puddles to keep to where the rain lands (Shaders\FallLeft.hlsl). What
    // stands there is not drawn: what is to be seen is the dry place under it. Over the deck a canopy of four cells by three, a cell up, on nothing; over the
    // ground a slab of rock of fourteen metres by fourteen, two metres thick and six over the ground. Everything else is the base as it is drawn.
    internal static unsafe partial class OverlayCheck
    {
        private static readonly Vector3I CanopyLow = new Vector3I(-2, 1, -5), CanopyHigh = new Vector3I(1, 1, -3);
        private static readonly Vector3 RockOver = new Vector3(-26f, 0f, 8f);       // (in the base's metres)
        private static ShaderResourceView _mapUnder;

        // The base's map as the game side would have it with the canopy there: the cells under it are under cover, and no more than that (Scene.ShareByte).
        private static void MakeUnder(System.Collections.Generic.List<System.IDisposable> held)
        {
            byte[] map = MakeMap();
            for (int z = CanopyLow.Z; z <= CanopyHigh.Z; z++)
                for (int x = CanopyLow.X; x <= CanopyHigh.X; x++)
                    for (int y = MapLow.Y; y <= CanopyLow.Y; y++)
                    {
                        int at = x - MapLow.X + MapSize.X * (y - MapLow.Y + MapSize.Y * (z - MapLow.Z));
                        map[at] = map[at] == 0 ? Scene.ShareByte(0f, true) : map[at];
                    }

            fixed (byte* bytes = map)
            {
                var made = Keep(held, new Texture3D(_device, new Texture3DDescription
                {
                    Width = MapSize.X, Height = MapSize.Y, Depth = MapSize.Z, MipLevels = 1, Format = Format.R8_UNorm, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                }, new[] { new SharpDX.DataBox((System.IntPtr)bytes, MapSize.X, MapSize.X * MapSize.Y) }));
                _mapUnder = Keep(held, new ShaderResourceView(_device, made));
            }
        }

        // Hands the shadow of a scene over, or nothing at all. `canopy` says how long the canopy has been there: all of it, or the base under way.
        private static void Over(Case test, View view)
        {
            if (!test.Canopy && test.Leans <= 0f)
            {
                FallShadow.Release();
                RainDirections.Release();
                return;
            }

            var cells = new ulong[2 * MapSize.X * MapSize.Y * MapSize.Z];
            byte[] map = MakeMap();
            for (int n = 0; n < map.Length; n++)
            {
                int x = n % MapSize.X + MapLow.X, y = n / MapSize.X % MapSize.Y + MapLow.Y, z = n / (MapSize.X * MapSize.Y) + MapLow.Z;
                if (map[n] == 255 || test.Canopy && x >= CanopyLow.X && x <= CanopyHigh.X && y == CanopyLow.Y && z >= CanopyLow.Z && z <= CanopyHigh.Z)
                    cells[2 * n] = cells[2 * n + 1] = ulong.MaxValue;
            }

            var state = new FallShadow.State { Camera = view.Camera, CameraThen = view.Camera, Count = 1, Keeps = WeatherState.WetKeeps, Blocks = new FallShadow.Blocks { Cells = cells, X = MapSize.X, Y = MapSize.Y, Z = MapSize.Z } };
            state.Grids[0] = new FallShadow.Grid { Id = 1, WorldInv = MatrixD.Invert(_base), Size = 2.5, Min = MapLow, Dims = MapSize, Stands = 1f };
            var paths = new RainPaths(MapSize);
            paths.Step(state.Blocks, 0, long.MaxValue);
            state.Grids[0].Paths = paths.Ready;
            var filled = new System.Collections.Generic.List<int>();
            for (int n = 0; n < map.Length; n++)
                if ((cells[2 * n] | cells[2 * n + 1]) != 0)
                    filled.Add(n);
            state.Grids[0].Occupied = filled.ToArray();
            if (test.Leans > 0f)
            {
                for (int way = 0; way < FallShadow.Ways; way++)
                    state.Goes[way] = Up * -5f + (way == FallShadow.Straight ? Vector3.Zero : WindWay * (5f * test.Leans));
                FallShadow.Send(_device, _context, state);
                RainDirections.Bake(_device, state, 1);
                return;
            }

            Vector3D rock = Vector3D.Transform((Vector3D)RockOver, _base);
            for (int way = 0; way < FallShadow.Ways; way++)
            {
                state.Goes[way] = way == FallShadow.Straight ? Up * -8f : WeatherState.GroundFlow;
                float down = -Vector3.Dot(state.Goes[way], Up);
                var lean = new Vector2(Vector3.Dot(state.Goes[way], East) / down, Vector3.Dot(state.Goes[way], North) / down);
                var high = new float[RainTops.Side * RainTops.Side];
                for (int n = 0; n < high.Length; n++)
                {
                    float e = n % RainTops.Side + 0.5f - RainTops.Side / 2, o = n / RainTops.Side + 0.5f - RainTops.Side / 2;
                    high[n] = RainTops.None;
                    for (float u = 4f; u > 2f && high[n] == RainTops.None; u -= 0.25f)
                        high[n] = System.Math.Abs(e - lean.X * u) < 7f && System.Math.Abs(o - lean.Y * u) < 7f ? u : high[n];
                }

                state.Grounds[way * 2] = new FallShadow.Ground { High = high, Place = 1f, At = rock, East = East, North = North, Up = Up, Lean = lean, FirstX = -RainTops.Side / 2, FirstY = -RainTops.Side / 2 };
            }

            FallShadow.Send(_device, _context, state);
            RainDirections.Bake(_device, state, state.Count);
        }
    }
}
