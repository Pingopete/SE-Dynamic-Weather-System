using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using VRage;
using VRage.Game;
using VRage.Game.Models;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, the undersides of what moves (SHAPES), outside the game (tools\snow-carve-shapes-check.ps1): the game's own prefabs are put together from its own block models and tiles of armour, their
    /// undersides made by the plugin's worker, and both drawn from below and compared, upright and leaning; the wheels; a walking body by its bones. Counts, times and pictures.
    /// </summary>
    internal static partial class SnowDeepCarveShapesCheck
    {
        private const string Game = @"H:\SteamLibrary\steamapps\common\SpaceEngineers\Content\";
        private static Action<string> _say;
        private static bool _ok;
        private static string _pictures;

        private static string F(double v, string how = "0.000") => v.ToString(how, CultureInfo.InvariantCulture);

        private static void Expect(string what, bool holds, string but)
        {
            _ok &= holds;
            _say((holds ? "  ok    " : "  WRONG ") + what + ": " + but);
        }

        internal static bool Run(string part, string pictures, Action<string> say)
        {
            _say = say;
            _ok = true;
            _pictures = string.IsNullOrEmpty(pictures) || pictures == "-" ? null : pictures;
            if (_pictures != null)
                Directory.CreateDirectory(_pictures);
            Type log = typeof(VRage.Utils.MyLog);
            System.Reflection.PropertyInfo standard = log.GetProperty("Default");
            if (standard.GetValue(null) == null)
            {
                object one = Activator.CreateInstance(log, new object[] { false });
                if (standard.CanWrite) standard.SetValue(null, one);
                else log.GetField("<Default>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).SetValue(null, one);
            }

            VRage.FileSystem.MyFileSystem.Init(Game.TrimEnd('\\'), Path.Combine(Path.GetTempPath(), "ws-snow-shapes"), "Mods", null, null);
            bool Asked(string name) => part == "" || part == "all" || part.Split(',').Contains(name);
            if (Asked("grids"))
            {
                Blocks();
                Grids(@"Respawn\RespawnRover", 40000);
                Grids(@"PlanetaryEncounters\P18_FrozenShuttle", 40000);
                Grids(@"PlanetaryEncounters\P26_HaulerWreck", 60000);
                Grids(@"PlanetaryEncounters\P22_FrozenColonyShip", 60000);
            }

            if (Asked("one"))
            {
                Blocks();
                Grids(Environment.GetEnvironmentVariable("WS_PREFAB"), 60000);
            }

            if (Asked("models"))
                Models();
            if (Asked("body"))
                Bodies();
            return _ok;
        }

        // ---- the game's blocks and prefabs, read from their files ------------------------------------------------------

        private sealed class Kind
        {
            public string Model;
            public Vector3I Size;
            public Vector3 Offset;
            public MyCubeBlockDefinition Armour;
        }

        private static Dictionary<string, Kind> _kinds;

        private static float Number(XElement of, string name) => of?.Attribute(name) is XAttribute a ? float.Parse(a.Value, CultureInfo.InvariantCulture) : 0f;

        private static void Blocks()
        {
            if (_kinds != null)
                return;
            _kinds = new Dictionary<string, Kind>();
            foreach (string file in Directory.GetFiles(Game + @"Data\CubeBlocks", "*.sbc"))
                foreach (XElement one in XDocument.Load(file).Descendants("Definition"))
                {
                    XElement id = one.Element("Id"), size = one.Element("Size"), offset = one.Element("ModelOffset"), armour = one.Element("CubeDefinition");
                    if (id == null || size == null)
                        continue;
                    string type = id.Element("TypeId")?.Value ?? id.Attribute("Type")?.Value ?? "", subtype = id.Element("SubtypeId")?.Value ?? id.Attribute("Subtype")?.Value ?? "";
                    var kind = new Kind { Model = one.Element("Model")?.Value, Size = new Vector3I((int)Number(size, "x"), (int)Number(size, "y"), (int)Number(size, "z")), Offset = new Vector3(Number(offset, "x"), Number(offset, "y"), Number(offset, "z")) };
                    if (armour != null)
                    {
                        XElement[] sides = armour.Descendants("Side").ToArray();
                        kind.Armour = new MyCubeBlockDefinition
                        {
                            Size = kind.Size,
                            CubeDefinition = new MyCubeDefinition
                            {
                                CubeTopology = (MyCubeTopology)Enum.Parse(typeof(MyCubeTopology), armour.Element("CubeTopology").Value),
                                Model = sides.Select(s => s.Attribute("Model").Value).ToArray(),
                                PatternSize = sides.Select(s => new Vector2I(4, 4)).ToArray(),
                                ScaleTile = sides.Select(s => new Vector2I(1, 1)).ToArray(),
                            },
                        };
                    }

                    _kinds[type.Replace("MyObjectBuilder_", "") + "/" + subtype] = kind;
                }
        }

        private static readonly Dictionary<MyModel, SnowDeepCarve.SkinModel> Read = new Dictionary<MyModel, SnowDeepCarve.SkinModel>();

        private static SnowDeepCarve.SkinModel ModelOf(string name)
        {
            MyModel model = MyModels.GetModelOnlyData(name);
            if (!Read.TryGetValue(model, out SnowDeepCarve.SkinModel one))
                Read.Add(model, one = new SnowDeepCarve.SkinModel(model));
            return one;
        }

        private static List<SnowDeepCarve.SkinPiece> Put(XElement grid, out float size, out int blocks, out int dented, out string missing)
        {
            size = grid.Element("GridSizeEnum")?.Value == "Small" ? 0.5f : 2.5f;
            var bones = new Dictionary<Vector3I, Vector3>();
            foreach (XElement one in grid.Element("Skeleton")?.Elements("BoneInfo") ?? new XElement[0])
            {
                XElement p = one.Element("BonePosition"), o = one.Element("BoneOffset");
                bones[new Vector3I((int)Number(p, "x"), (int)Number(p, "y"), (int)Number(p, "z"))] = Vector3UByte.Denormalize(new Vector3UByte((byte)Number(o, "x"), (byte)Number(o, "y"), (byte)Number(o, "z")), size);
            }

            var pieces = new List<SnowDeepCarve.SkinPiece>();
            var lost = new SortedSet<string>();
            blocks = dented = 0;
            List<string> models = new List<string>();
            var places = new List<MatrixD>();
            var normals = new List<Vector3>();
            var patterns = new List<Vector4UByte>();
            foreach (XElement one in grid.Element("CubeBlocks").Elements())
            {
                blocks++;
                string type = (one.Attributes().FirstOrDefault(a => a.Name.LocalName == "type")?.Value ?? "MyObjectBuilder_CubeBlock").Replace("MyObjectBuilder_", ""), subtype = one.Element("SubtypeName")?.Value ?? "";
                if (!_kinds.TryGetValue(type + "/" + subtype, out Kind kind))
                {
                    lost.Add(type + "/" + subtype);
                    continue;
                }

                XElement at = one.Element("Min"), turned = one.Element("BlockOrientation");
                var min = at == null ? Vector3I.Zero : new Vector3I((int)Number(at, "x"), (int)Number(at, "y"), (int)Number(at, "z"));
                MyBlockOrientation way = turned == null ? MyBlockOrientation.Identity : new MyBlockOrientation((Base6Directions.Direction)Enum.Parse(typeof(Base6Directions.Direction), turned.Attribute("Forward").Value), (Base6Directions.Direction)Enum.Parse(typeof(Base6Directions.Direction), turned.Attribute("Up").Value));
                way.GetMatrix(out Matrix local);
                if (kind.Armour != null)
                {
                    MyCubeGrid.GetCubeParts(kind.Armour, min, local, size, models, places, normals, patterns, true);
                    for (int n = 0; n < models.Count; n++)
                    {
                        // (As MyCubeGrid.UpdatePartInstanceData.)
                        MyModel model = MyModels.GetModelOnlyData(models[n]);
                        var tile = new MyCubeInstanceData();
                        tile.ResetBones();
                        tile.BoneRange = size;
                        tile.LocalMatrix = (Matrix)places[n];
                        bool bent = false;
                        if (model.BoneMapping != null && bones.Count > 0)
                            for (int b = 0; b < Math.Min(model.BoneMapping.Length, 9); b++)
                            {
                                Vector3I pos = Vector3I.Round(Vector3.Transform(model.BoneMapping[b] * 1f - Vector3.One, tile.LocalMatrix.GetOrientation()) + Vector3.One);
                                bones.TryGetValue(min * 2 + pos, out Vector3 off);
                                Vector3UByte packed = Vector3UByte.Normalize(off, size);
                                bent |= !Vector3UByte.IsMiddle(packed);
                                tile[b] = packed;
                            }

                        dented += bent ? 1 : 0;
                        tile.EnableSkinning = bent;
                        SnowDeepCarve.SkinPiece piece = SnowDeepCarve.Tile(ModelOf(models[n]), tile);
                        if (piece.Model.Any)
                            pieces.Add(piece);
                    }

                    continue;
                }

                if (string.IsNullOrEmpty(kind.Model))
                    continue;
                Vector3I turnedSize = Vector3I.Abs(Vector3I.Round(Vector3.TransformNormal((Vector3)kind.Size, local)));
                local.Translation = (min + (min + turnedSize - Vector3I.One)) * 0.5f * size + Vector3.TransformNormal(kind.Offset, local);
                SnowDeepCarve.SkinModel whole = ModelOf(kind.Model);
                if (whole.Any)
                    pieces.Add(new SnowDeepCarve.SkinPiece { Model = whole, At = local });
            }

            missing = string.Join(", ", lost);
            return pieces;
        }

        private static void Grids(string prefab, int most)
        {
            XDocument file = XDocument.Load(Game + @"Data\Prefabs\" + prefab + ".sbc");
            int number = 0;
            foreach (XElement grid in file.Descendants("CubeGrid").ToArray())
            {
                List<SnowDeepCarve.SkinPiece> pieces = Put(grid, out float size, out int blocks, out int dented, out string missing);
                if (pieces.Count == 0)
                    continue;
                string name = Path.GetFileName(prefab) + (number++ == 0 ? "" : "-" + number);
                Judge(name, blocks, dented, missing, pieces, size, most, blocks == 1);
            }
        }

        private static void Models()
        {
            foreach (string name in new[] { @"Cubes\Large\Wheel5x5", @"Cubes\Small\Wheel3x3", @"Cubes\Small\OffroadWheel5x5", @"Cubes\Large\LandingGear" , @"Items\steel_plate_component", @"Items\angle_grinder", @"Cubes\Large\PistonTop"})
            {
                if (!File.Exists(Game + @"Models\" + name + ".mwm"))
                {
                    _say("  (no " + name + ")");
                    continue;
                }

                Judge(Path.GetFileName(name), 1, 0, "", new List<SnowDeepCarve.SkinPiece> { new SnowDeepCarve.SkinPiece { Model = ModelOf(@"Models\" + name + ".mwm"), At = Matrix.Identity } }, name.Contains("Large") ? 2.5f : 0.5f, 6000, true);
            }
        }

        private static void Bodies()
        {
            foreach (string file in new[] { @"Models\Characters\Astronaut\SE_astronaut.mwm", @"Models\Characters\Astronaut\Female\SE_astronaut.mwm" })
            {
                var model = new MyModel(file);
                model.LoadData();
                model.LoadAnimationData(true);
                var bones = SnowDeepPrintsCheck.BonesOf(model);
                var at = new Dictionary<int, List<Vector3>>();
                for (int t = 0; t < model.GetTrianglesCount(); t++)
                {
                    var w = model.GetBoneIndicesWeights(t);
                    if (w == null) { _say("no weights"); break; }
                    void One(int v, Vector4UByte i, Vector4 k)
                    {
                        int best = 0; for (int n = 1; n < 4; n++) if (k[n] > k[best]) best = n;
                        if (!at.TryGetValue(i[best], out var l)) at.Add(i[best], l = new List<Vector3>());
                        l.Add(model.GetVertex(v));
                    }
                    var tri = model.GetTriangle(t);
                    One(tri.I0, w.Value.Vertex0.Indices, w.Value.Vertex0.Weights); One(tri.I1, w.Value.Vertex1.Indices, w.Value.Vertex1.Weights); One(tri.I2, w.Value.Vertex2.Indices, w.Value.Vertex2.Weights);
                }
                foreach (var b in bones)
                {
                    Vector3 p = b.GetAbsoluteRigTransform().Translation;
                    string has = "";
                    if (at.TryGetValue(b.Index, out var l)) { Vector3 lo = l[0], hi = l[0]; foreach (var v in l) { lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v); } has = l.Count + " from " + F(lo.X) + " " + F(lo.Y) + " " + F(lo.Z) + " to " + F(hi.X) + " " + F(hi.Y) + " " + F(hi.Z); }
                    if (has != "" && !b.Name.Contains("RigR") && !b.Name.Contains("Index") && !b.Name.Contains("Ring") && !b.Name.Contains("Midd") && !b.Name.Contains("Litt")) _say(b.Index + " " + b.Name + " < " + b.Parent?.Name + " at " + F(p.X) + " " + F(p.Y) + " " + F(p.Z) + "   " + has);
                }
            }
        }

        // ---- both drawn from below, and compared -------------------------------------------------------------------------

        private static void Judge(string name, int blocks, int dented, string missing, List<SnowDeepCarve.SkinPiece> pieces, float size, int most, bool turns)
        {
            SnowDeepCarve.SkinJob job = SnowDeepCarve.JobFor(new List<SnowDeepCarve.SkinPiece>(pieces), turns ? Vector3.Zero : Vector3.Down, size, most);
            SnowDeepCarve.Make(job);
            double first = job.Ms;
            SnowDeepCarve.SkinJob again = SnowDeepCarve.JobFor(new List<SnowDeepCarve.SkinPiece>(pieces), turns ? Vector3.Zero : Vector3.Down, size, most);
            SnowDeepCarve.Make(again);
            Vector3 low = Vector3.Min(job.Low, again.Low), high = Vector3.Max(job.High, again.High);
            _say(name + ": " + blocks + " blocks, " + pieces.Count + " pieces (" + dented + " dented), " + job.Of + " triangles; its underside " + job.Corners.Length / 3 + " triangles, " + job.Points.Length + " corners, " + F((job.Points.Length * 12 + job.Corners.Length * 4) / 1048576.0, "0.00") + " MB, joined over " + F(job.Joined * 100, "0.0") + " cm, " + F(high.X - low.X, "0.0") + " x " + F(high.Y - low.Y, "0.0") + " x " + F(high.Z - low.Z, "0.0") + " m; made in " + F(first, "0") + " ms, again " + F(again.Ms, "0") + " ms" + (missing == "" ? "" : "; not known: " + missing));
            Vector3 lows = new Vector3(1e9f), highs = new Vector3(-1e9f);
            var placed = new Vector3[pieces.Max(p => p.Model.Points.Length)];
            foreach (SnowDeepCarve.SkinPiece piece in pieces)
            {
                piece.Model.Placed(piece, placed);
                for (int n = 0; n < piece.Model.Points.Length; n++)
                {
                    lows = Vector3.Min(lows, placed[n]);
                    highs = Vector3.Max(highs, placed[n]);
                }
            }

            var poses = new List<(string, Vector3)> { ("upright", Vector3.Down), ("12 degrees over", Tilted(12, 40)), ("37 degrees over", Tilted(37, 200)), ("52 degrees over", Tilted(52, 310)) };
            if (turns)
                poses.Add(("on its side", Vector3.Normalize(new Vector3(0.9f, 0.1f, -0.3f))));
            foreach ((string how, Vector3 down) in poses)
            {
                float cell = Math.Min(0.04f, (highs - lows).Length() / 60f);
                var full = new SnowDeepCarve.FromBelow(down, lows, highs, cell, 40000000);
                int all = 0;
                foreach (SnowDeepCarve.SkinPiece piece in pieces)
                {
                    piece.Model.Placed(piece, placed);
                    // (No bounds: everything is drawn, nothing taken for hidden.)
                    full.Add(placed, piece.Model.Points.Length, piece.Model.Corners, piece.Model.Corners.Length, all, lows, highs, true);
                    all += piece.Model.Triangles;
                }

                var skin = new SnowDeepCarve.FromBelow(down, lows, highs, cell, 40000000);
                skin.Add(job.Points, job.Points.Length, job.Corners, job.Corners.Length, 0, lows, highs, true);
                float bottom = float.MaxValue;
                for (int n = 0; n < full.Wide * full.Deep; n++)
                    bottom = Math.Min(bottom, full.High[n]);
                // What matters is what can be in snow: its lowest two metres.
                int of = 0, bare = 0, more = 0, off = 0, deep = 0;
                double sum = 0.0;
                float worstLow = 0f;
                for (int n = 0; n < full.Wide * full.Deep; n++)
                {
                    bool a = full.High[n] < bottom + 2f, b = skin.High[n] < bottom + 2f;
                    if (!a)
                    {
                        more += b && full.High[n] == float.MaxValue ? 1 : 0;
                        continue;
                    }

                    of++;
                    if (skin.High[n] == float.MaxValue)
                    {
                        bare++;
                        continue;
                    }

                    float d = skin.High[n] - full.High[n];
                    sum += Math.Abs(d);
                    off += Math.Abs(d) > 0.03f ? 1 : 0;
                    deep += d > 0.10f ? 1 : 0;
                    worstLow = Math.Max(worstLow, -d);
                }

                Expect(name + ", " + how, bare < 0.01 * of + 6 && off < 0.05 * of + 10 && deep < 0.02 * of + 8, of + " cells of " + F(cell * 100, "0.0") + " cm in its lowest 2 m: " + F(100.0 * bare / of, "0.00") + " % bare, " + F(100.0 * more / of, "0.00") + " % too many, " + F(100.0 * off / of, "0.00") + " % off by over 3 cm, " + F(100.0 * deep / of, "0.00") + " % higher by over 10 cm; on the average off by " + F(1000.0 * sum / Math.Max(of - bare, 1), "0.0") + " mm; lowest too low by " + F(worstLow * 100, "0.0") + " cm");
                if (_pictures != null)
                    Picture(Path.Combine(_pictures, name + "-" + how.Split(' ')[0] + ".png"), full, skin, bottom);
            }

            Vector3 Tilted(double by, double round) => new Vector3((float)(Math.Sin(MathHelper.ToRadians(by)) * Math.Cos(MathHelper.ToRadians(round))), -(float)Math.Cos(MathHelper.ToRadians(by)), (float)(Math.Sin(MathHelper.ToRadians(by)) * Math.Sin(MathHelper.ToRadians(round))));
        }

        // Left the whole model, right its underside alone, both seen from below; lowest bright.
        private static void Picture(string file, SnowDeepCarve.FromBelow a, SnowDeepCarve.FromBelow b, float bottom)
        {
            int step = Math.Max(1, Math.Max(a.Wide, a.Deep) / 900), wide = a.Wide / step, tall = a.Deep / step;
            using (var picture = new Bitmap(wide * 2 + 8, tall, PixelFormat.Format32bppArgb))
            {
                BitmapData data = picture.LockBits(new System.Drawing.Rectangle(0, 0, picture.Width, picture.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                var line = new int[picture.Width];
                for (int y = 0; y < tall; y++)
                {
                    for (int side = 0; side < 2; side++)
                        for (int x = 0; x < wide; x++)
                            line[x + side * (wide + 8)] = Shade(side == 0 ? a : b, x * step, (tall - 1 - y) * step, bottom);
                    for (int x = wide; x < wide + 8; x++)
                        line[x] = unchecked((int)0xffffffff);
                    System.Runtime.InteropServices.Marshal.Copy(line, 0, data.Scan0 + y * data.Stride, line.Length);
                }

                picture.UnlockBits(data);
                picture.Save(file, ImageFormat.Png);
            }
        }

        private static int Shade(SnowDeepCarve.FromBelow of, int x, int y, float bottom)
        {
            float High(int i, int j) => of.High[MathHelper.Clamp(i, 0, of.Wide - 1) + MathHelper.Clamp(j, 0, of.Deep - 1) * of.Wide];
            float h = High(x, y);
            if (h == float.MaxValue)
                return unchecked((int)0xff202838);
            float r = High(x + 1, y), t = High(x, y + 1);
            r = r == float.MaxValue ? h : r;
            t = t == float.MaxValue ? h : t;
            Vector3 n = Vector3.Normalize(new Vector3((h - r) / of.Cell, (h - t) / of.Cell, 1f));
            float light = 0.25f + 0.75f * Math.Max(Vector3.Dot(n, Vector3.Normalize(new Vector3(-0.5f, 0.6f, 0.7f))), 0f), near = 1f / (1f + 0.35f * (h - bottom));
            int v = (int)MathHelper.Clamp(255f * light * (0.25f + 0.75f * near), 0f, 255f);
            return unchecked((int)0xff000000) | v << 16 | (int)(v * 0.95f) << 8 | (int)(v * (0.75f + 0.25f * (1f - near)));
        }
    }
}
