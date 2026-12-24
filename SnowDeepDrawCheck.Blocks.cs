using System;
using System.Collections.Generic;
using VRage.Game.Models;
using VRageMath;

namespace WeatherSurfaces
{
    // Four of the game's own blocks set into deep snow, for a picture (tools\snow3d-draw-check.ps1 -Views blocks,hallway with $env:WS_DEEP_BLOCKS=1 and WS_SNOW_REAL=1): a hand railing, a half block, a catwalk, a hallway.
    // Nothing here is used by the game.
    internal static unsafe partial class OverlayCheck
    {
        private const float BlocksTurn = 0.35f;
        private static readonly Vector3 BlocksRight = new Vector3((float)Math.Cos(BlocksTurn), (float)Math.Sin(BlocksTurn), 0f);
        private static readonly Vector2[] BlocksAt = new Vector2[4];

        private static readonly Stand[] BlockStands =
        {
            new Stand { Name = "blocks", Lens = 76f },
            new Stand { Name = "hallway", Lens = 65f },
        };

        // On the evenest ground there is near the middle (and off the hole in the made-up ground), and the camera before them.
        private static void PutBlocks(Func<float, float, float> ground)
        {
            Vector2 best = Vector2.Zero; float least = 1e9f;
            for (float y = -14f; y <= 14f; y += 0.5f)
                for (float x = -14f; x <= 14f; x += 0.5f)
                {
                    float low = 1e9f, high = -1e9f;
                    for (float v = -3f; v <= 3f; v += 0.5f)
                        for (float u = -8f; u <= 8f; u += 1f) { float h = ground(x + u, y + v + u * 0.1f); low = Math.Min(low, h); high = Math.Max(high, h); }
                    if (high - low < least && (new Vector2(x, y) - new Vector2(3f, 24f)).Length() > 12f) { least = high - low; best = new Vector2(x, y); }
                }

            for (int n = 0; n < 4; n++) BlocksAt[n] = best + new Vector2(4.1f * (n - 1.5f), 0.41f * (n - 1.5f));
            BlockStands[0].Eye = new Vector3(best + new Vector2(0.8f, -9.2f), 6.4f); BlockStands[0].At = new Vector3(best + new Vector2(0f, 0f), 0.4f);
            BlockStands[1].Eye = new Vector3(BlocksAt[3] + new Vector2(1.6f, -4.6f), 2.3f); BlockStands[1].At = new Vector3(BlocksAt[3], 0.6f);
        }

        // Which way a block's own right looks (east, north): the hallway a quarter further, so that one looks into it.
        private static Vector3 RightOf(int n) => n == 3 ? Vector3.Cross(Vector3.Backward, BlocksRight) : BlocksRight;

        private static SnowDeepPrintsCheck.MadeGrid[] BlockGrids(SnowFrame of, Func<float, float, float> ground)
        {
            var grids = new SnowDeepPrintsCheck.MadeGrid[4];
            for (int n = 0; n < 4; n++)
            {
                Vector3 right = RightOf(n), back = Vector3.Cross(right, Vector3.Backward);      // (east, north, up)
                var world = MatrixD.CreateWorld(Vector3D.Zero, -(Vector3D)World(back), (Vector3D)Up);
                world.Translation = of.Out(new Vector3(BlocksAt[n], ground(BlocksAt[n].X, BlocksAt[n].Y) + 0.05f) - 1.25f * (right + back));
                grids[n] = SnowDeepLiesCheck.RealGrid(world, SnowDeepLiesCheck.RealBlocks[n][1]);
            }

            return grids;
        }

        // Their faces, two rows a corner (east, north, up; Shaders\Snow3dSheetTest.hlsl); and boxes in the place of the wall and the ship, which throw their shadows.
        private static Vector4[] BlockModels(Func<float, float, float> ground, params int[] without)
        {
            if (!SnowDeepPrintsCheck.GameFiles())
                throw new InvalidOperationException("the game's own models are not to be had");
            PutBlocks(ground);
            var into = new List<Vector4>();
            void Face(Vector3 a, Vector3 b, Vector3 c, float cut)
            {
                Vector3 way = Vector3.Cross(b - a, c - a);
                if (way.LengthSquared() < 1e-14f)
                    return;
                way.Normalize();
                foreach (Vector3 p in new[] { a, b, c }) { into.Add(new Vector4(p, cut)); into.Add(new Vector4(way, 0f)); }
            }

            for (int k = 0; k < 8; k++) DeepLow[k] = DeepHigh[k] = new Vector3(0f, -900f, 0f);
            int box = 0;
            for (int n = 0; n < 4; n++)
            {
                if (Array.IndexOf(without, n) >= 0)
                    continue;
                Vector3 right = RightOf(n), back = Vector3.Cross(right, Vector3.Backward), middle = new Vector3(BlocksAt[n], ground(BlocksAt[n].X, BlocksAt[n].Y) + 1.3f);
                Vector3 At(Vector3 v) => middle + right * v.X + back * v.Z + Vector3.Backward * v.Y;
                void Solid(Vector3 low, Vector3 high)
                {
                    Vector3 a = At(low), b = At(high), away = Vector3.Cross(BlocksRight, Vector3.Backward);
                    Vector3 one = new Vector3(Vector3.Dot(a, BlocksRight), a.Z, Vector3.Dot(a, away)), two = new Vector3(Vector3.Dot(b, BlocksRight), b.Z, Vector3.Dot(b, away));
                    DeepLow[box] = Vector3.Min(one, two);
                    DeepHigh[box++] = Vector3.Max(one, two);
                }

                string file = SnowDeepLiesCheck.RealBlocks[n][1];
                if (file == null)
                {
                    var low = new Vector3(-1.25f); var high = new Vector3(1.25f, 1.25f, 0f);
                    // (The half that its hull fills.)
                    if ((RainStops.TestHalf() & 1UL) == 0) { low.Z = 0f; high.Z = 1.25f; }
                    for (int axis = 0; axis < 3; axis++)
                        for (int side = 0; side < 2; side++)
                        {
                            Vector3 P(int u, int v) { Vector3 p = low; p.SetDim(axis, (side == 0 ? low : high).GetDim(axis)); int i = (axis + 1) % 3, j = (axis + 2) % 3; p.SetDim(i, (u == 0 ? low : high).GetDim(i)); p.SetDim(j, (v == 0 ? low : high).GetDim(j)); return At(p); }
                            Face(P(0, 0), P(1, 0), P(1, 1), 0f);
                            Face(P(0, 0), P(1, 1), P(0, 1), 0f);
                        }
                    Solid(low, high);
                    continue;
                }

                var model = new MyModel(file);
                model.LoadData();
                foreach (VRageRender.Models.MyMesh mesh in model.GetMeshList())
                {
                    var kind = mesh.Material?.DrawTechnique ?? VRageRender.Import.MyMeshDrawTechnique.MESH;
                    string name = kind.ToString();
                    if (name.StartsWith("DECAL") && name != "DECAL_CUTOUT" || name == "HOLO" || name == "GLASS")
                        continue;
                    float cut = name.StartsWith("ALPHA") || name == "DECAL_CUTOUT" ? 1f : 0f;
                    for (int t = mesh.TriStart; t < mesh.TriStart + mesh.TriCount; t++)
                    {
                        MyTriangleVertexIndices at = model.GetTriangle(t);
                        Face(At(model.GetVertex(at.I0)), At(model.GetVertex(at.I1)), At(model.GetVertex(at.I2)), cut);
                    }
                }

                if (n == 0) Solid(new Vector3(-1.22f, -0.2f, -1.2f), new Vector3(-1.18f, -0.15f, 1.2f));
                if (n == 2) Solid(new Vector3(-1.2f, -1.2f, -1.2f), new Vector3(1.2f, -1.17f, 1.2f));
                if (n == 3)
                {
                    Solid(new Vector3(-1.25f, -1.25f, -1.2f), new Vector3(1.25f, -1.2f, 1.2f));
                    Solid(new Vector3(-1.25f, 1.2f, -1.2f), new Vector3(1.25f, 1.25f, 1.2f));
                    Solid(new Vector3(-1.25f, -1.25f, -1.22f), new Vector3(1.25f, 1.25f, -1.18f));
                    Solid(new Vector3(-1.25f, -1.25f, 1.18f), new Vector3(1.25f, 1.25f, 1.22f));
                }
            }

            return into.ToArray();
        }
    }
}
