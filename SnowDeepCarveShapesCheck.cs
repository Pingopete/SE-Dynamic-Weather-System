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
using VRageRender.Animations;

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
                Grids(@"Scenarios\Scrap\Scrap_Truck", 40000);
                Grids(@"LegacyContent\AtmosphericLander", 40000);
                Grids(@"PlanetaryEncounters\P18_FrozenShuttle", 40000);
                Grids(@"PlanetaryEncounters\P26_HaulerWreck", 40000);
                Grids(@"LegacyContent\LargeShipRedQS1", 40000);
            }

            if (Asked("one") && Environment.GetEnvironmentVariable("WS_PREFAB") != null)
            {
                Blocks();
                Grids(Environment.GetEnvironmentVariable("WS_PREFAB"), 60000);
            }

            if (Asked("cost"))
            {
                Blocks();
                Cost(@"Respawn\RespawnRover");
                Cost(@"PlanetaryEncounters\P22_FrozenColonyShip");
                Cost(@"LegacyContent\LargeShipRedQS1");
                Cost(@"LegacyContent\GM2-411_Combat_Destroyer");
                Cost(@"LegacyContent\PZK_Coockie_monster_hull");
            }

            if (Asked("built"))
            {
                Blocks();
                Whole_(@"LegacyContent\LargeShipRedQS1", 60);
                Whole_(@"LegacyContent\PZK_Coockie_monster_hull", 60);
            }

            if (Asked("life"))
                SnowDeepCarve.TestLife(Expect);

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

        // (As MySlimBlock.GetLocalMatrix.)
        private static void Place(XElement one, Kind kind, out Vector3I min, out Vector3I max, out Matrix local, float size)
        {
            XElement at = one.Element("Min"), turned = one.Element("BlockOrientation");
            min = at == null ? Vector3I.Zero : new Vector3I((int)Number(at, "x"), (int)Number(at, "y"), (int)Number(at, "z"));
            MyBlockOrientation way = turned == null ? MyBlockOrientation.Identity : new MyBlockOrientation((Base6Directions.Direction)Enum.Parse(typeof(Base6Directions.Direction), turned.Attribute("Forward").Value), (Base6Directions.Direction)Enum.Parse(typeof(Base6Directions.Direction), turned.Attribute("Up").Value));
            way.GetMatrix(out local);
            max = min + Vector3I.Abs(Vector3I.Round(Vector3.TransformNormal((Vector3)kind.Size, local))) - Vector3I.One;
            if (kind.Armour == null)
                local.Translation = (min + max) * 0.5f * size + Vector3.TransformNormal(kind.Offset, local);
        }

        // (As MyCubeGrid.UpdatePartInstanceData.)
        private static List<MyCubeInstanceData> Tiles(Kind kind, Vector3I min, Matrix local, float size, Dictionary<Vector3I, Vector3> bones, out List<string> models)
        {
            models = new List<string>();
            var places = new List<MatrixD>();
            var tiles = new List<MyCubeInstanceData>();
            MyCubeGrid.GetCubeParts(kind.Armour, min, local, size, models, places, new List<Vector3>(), new List<Vector4UByte>(), true);
            for (int n = 0; n < models.Count; n++)
            {
                MyModel model = MyModels.GetModelOnlyData(models[n]);
                var tile = new MyCubeInstanceData();
                tile.ResetBones();
                tile.BoneRange = size;
                tile.LocalMatrix = (Matrix)places[n];
                bool bent = false;
                if (model.BoneMapping != null && bones != null && bones.Count > 0)
                    for (int b = 0; b < Math.Min(model.BoneMapping.Length, 9); b++)
                    {
                        Vector3I pos = Vector3I.Round(Vector3.Transform(model.BoneMapping[b] * 1f - Vector3.One, tile.LocalMatrix.GetOrientation()) + Vector3.One);
                        bones.TryGetValue(min * 2 + pos, out Vector3 off);
                        Vector3UByte packed = Vector3UByte.Normalize(off, size);
                        bent |= !Vector3UByte.IsMiddle(packed);
                        tile[b] = packed;
                    }

                tile.EnableSkinning = bent;
                tiles.Add(tile);
            }

            return tiles;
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
            foreach (XElement one in grid.Element("CubeBlocks").Elements())
            {
                blocks++;
                string type = (one.Attributes().FirstOrDefault(a => a.Name.LocalName == "type")?.Value ?? "MyObjectBuilder_CubeBlock").Replace("MyObjectBuilder_", ""), subtype = one.Element("SubtypeName")?.Value ?? "";
                if (!_kinds.TryGetValue(type + "/" + subtype, out Kind kind))
                {
                    lost.Add(type + "/" + subtype);
                    continue;
                }

                Place(one, kind, out Vector3I min, out _, out Matrix local, size);
                if (kind.Armour != null)
                {
                    int n = 0;
                    foreach (MyCubeInstanceData tile in Tiles(kind, min, local, size, bones, out List<string> models))
                    {
                        dented += tile.EnableSkinning ? 1 : 0;
                        SnowDeepCarve.SkinPiece piece = SnowDeepCarve.TileOf(ModelOf(models[n++]), tile);
                        if (piece.Model.Any)
                            pieces.Add(piece);
                    }

                    continue;
                }

                if (string.IsNullOrEmpty(kind.Model))
                    continue;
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
            var had = new HashSet<string>();
            foreach (XElement grid in file.Descendants("CubeGrid").ToArray())
            {
                List<SnowDeepCarve.SkinPiece> pieces = Put(grid, out float size, out int blocks, out int dented, out string missing);
                // (Of wheels that are alike one is enough.)
                if (pieces.Count == 0 || blocks == 1 && !had.Add(grid.Element("CubeBlocks").Elements().First().Element("SubtypeName")?.Value ?? ""))
                    continue;
                string name = Path.GetFileName(prefab) + (number++ == 0 ? "" : "-" + number);
                Judge(name, blocks, dented, missing, pieces, size, most, blocks == 1);
            }
        }

        // ---- the reading itself, off a grid of the game's own classes -----------------------------------------------------

        // The game's grid, blocks and tiles, as far as they can be put together with no world: what Read (SnowDeepCarve.Shapes.Grids.cs) goes through. Its underside must be the same as that of the list above.
        private static void Cost(string prefab) => Whole_(prefab, 0);

        // Somebody builds on it for so many seconds, three blocks a second put on and taken off: no update may take over a millisecond for it.
        private static void Built(MyCubeGrid grid, string name, int seconds)
        {
            var set = grid.GetBlocks();
            Sandbox.Game.Entities.Cube.MySlimBlock[] all = set.ToArray();
            var took = new List<(double, double, string)>();
            Own();
            // (Two seconds before it counts: the ship is known by then, and the runtime has made its machine code of what reads it, once in a game.)
            void Build(int n) { var block = all[n / 2 * 97 % all.Length]; if (n % 2 == 0) set.Remove(block); else set.Add(block); }
            SnowDeepCarve.TestBuilt(grid, 2, 1000, Build, Own, took, out _, out _);
            double once = took.Max(t => t.Item2);
            took.Clear();
            GC.Collect();
            AppDomain.MonitoringIsEnabled = true;
            long before = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
            int second = GC.CollectionCount(2), first = GC.CollectionCount(0);
            // (Another block each time: first one goes, then it is there again.)
            SnowDeepCarve.TestBuilt(grid, seconds, 20, Build, Own, took, out int made, out int reads);
            long passing = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - before;
            took.Sort((x, y) => x.Item2.CompareTo(y.Item2));
            double most = took[took.Count - 1].Item2, clock = took.Max(t => t.Item1);
            string Of((double, double, string) t) => F(t.Item2) + " (" + F(t.Item1) + " by the clock; update " + t.Item3 + ")";
            Expect(name + " built on for " + seconds + " s", most < 1.0, all.Length + " blocks, 3 changes a second: read " + reads + " times, " + made + " undersides made; of " + took.Count + " updates the longest had the processor for " + F(most) + " ms, 99 of 100 under " + F(took[took.Count * 99 / 100].Item2) + "; by the clock, other programs beside it, " + F(clock) + " at the most, " + took.Count(t => t.Item1 > 1.0) + " over one millisecond; "
                + F(passing / 1048576.0, "0") + " MB of passing memory in all, " + (GC.CollectionCount(0) - first) + " clearings, " + (GC.CollectionCount(2) - second) + " of them whole; (the first look at it at all, once in a game: " + F(once) + " ms)");
            _say("      the longest: " + string.Join("; ", Enumerable.Reverse(took).Take(4).Select(Of)));
            _say("      by the clock: " + string.Join("; ", took.OrderByDescending(t => t.Item1).Take(4).Select(Of)));
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
        private static double _cycles;          // of the processor's own clock in a millisecond

        // Milliseconds this thread has had the processor.
        private static double Own()
        {
            if (_cycles == 0.0)
            {
                // (The most of many short tries: in some of them it has to wait for others.)
                for (int n = 0; n < 200; n++)
                {
                    QueryThreadCycleTime(GetCurrentThread(), out ulong a);
                    long t = Stopwatch.GetTimestamp();
                    while (Stopwatch.GetTimestamp() - t < Stopwatch.Frequency / 2000) { }
                    QueryThreadCycleTime(GetCurrentThread(), out ulong b);
                    _cycles = Math.Max(_cycles, (b - a) * (double)Stopwatch.Frequency / (Stopwatch.GetTimestamp() - t) / 1000.0);
                }
            }

            QueryThreadCycleTime(GetCurrentThread(), out ulong now);
            return now / _cycles;
        }

        private static void Whole_(string prefab, int seconds)
        {
            XElement from = XDocument.Load(Game + @"Data\Prefabs\" + prefab + ".sbc").Descendants("CubeGrid").OrderByDescending(g => g.Element("CubeBlocks").Elements().Count()).First();
            List<SnowDeepCarve.SkinPiece> pieces = Put(from, out float size, out int blocks, out _, out _);
            const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            void Set(object of, string name, object value)
            {
                for (Type t = of.GetType(); t != null; t = t.BaseType)
                    if (t.GetField(name, any | System.Reflection.BindingFlags.DeclaredOnly) is System.Reflection.FieldInfo field)
                    {
                        field.SetValue(of, value);
                        return;
                    }

                throw new MissingFieldException(of.GetType().Name, name);
            }

            var grid = (MyCubeGrid)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(MyCubeGrid));
            var cubes = new System.Collections.Concurrent.ConcurrentDictionary<Vector3I, MyCube>(Vector3I.Comparer);
            var set = new HashSet<Sandbox.Game.Entities.Cube.MySlimBlock>();
            Set(grid, "m_cubes", cubes);
            Set(grid, "m_cubeBlocks", set);
            Set(grid, "<GridSize>k__BackingField", size);
            Vector3I min = new Vector3I(int.MaxValue), max = new Vector3I(int.MinValue);
            foreach (XElement one in from.Element("CubeBlocks").Elements())
            {
                string type = (one.Attributes().FirstOrDefault(a => a.Name.LocalName == "type")?.Value ?? "MyObjectBuilder_CubeBlock").Replace("MyObjectBuilder_", ""), subtype = one.Element("SubtypeName")?.Value ?? "";
                if (!_kinds.TryGetValue(type + "/" + subtype, out Kind kind))
                    continue;
                var block = new Sandbox.Game.Entities.Cube.MySlimBlock { CubeGrid = grid, BlockDefinition = kind.Armour ?? new MyCubeBlockDefinition { Size = kind.Size } };
                Place(one, kind, out block.Min, out block.Max, out Matrix local, size);
                min = Vector3I.Min(min, block.Min);
                max = Vector3I.Max(max, block.Max);
                set.Add(block);
                if (kind.Armour != null)
                {
                    Set(block, "<ShowParts>k__BackingField", true);
                    var tiles = new List<MyCubePart>();
                    foreach (MyCubeInstanceData tile in Tiles(kind, block.Min, local, size, null, out List<string> models))
                    {
                        var part = new MyCubePart { Model = MyModels.GetModelOnlyData(models[tiles.Count]) };
                        part.InstanceData = tile;
                        tiles.Add(part);
                    }

                    cubes[block.Min] = new MyCube { CubeBlock = block, Parts = tiles.ToArray() };
                }
                else if (!string.IsNullOrEmpty(kind.Model))
                {
                    var fat = new MyCubeBlock();
                    fat.Render.ModelStorage = MyModels.GetModelOnlyData(kind.Model);
                    fat.PositionComp.SetLocalMatrix(ref local);
                    Set(block, "<FatBlock>k__BackingField", fat);
                }
            }

            Set(grid, "m_min", min);
            Set(grid, "m_max", max);
            if (seconds > 0)
            {
                Built(grid, Path.GetFileName(prefab), seconds);
                return;
            }

            // (Several times: other programs run beside this. The middle one of the worst updates counts.)
            var worsts = new List<double>();
            SnowDeepCarve.SkinJob job = null;
            double all = 0.0, cleaned = 0.0;
            int slices = 0, many = 0;
            for (int n = 0; n < 9; n++)
            {
                job = SnowDeepCarve.TestRead(grid, 0.12, out all, out double its, out double withGarbage, out slices, out many);
                cleaned = Math.Max(cleaned, withGarbage);
                worsts.Add(its);
            }

            worsts.Sort();
            double worst = worsts[4];
            SnowDeepCarve.Make(job);
            SnowDeepCarve.SkinJob like = SnowDeepCarve.JobFor(new List<SnowDeepCarve.SkinPiece>(pieces), Vector3.Down, size, 40000);
            SnowDeepCarve.Make(like);
            Expect("reading " + Path.GetFileName(prefab) + " off the game's own classes", Math.Abs(job.Corners.Length - like.Corners.Length) < 0.03 * like.Corners.Length + 300 && worst < 0.5, blocks + " blocks, " + many + " of " + pieces.Count + " pieces kept, " + F(all, "0.00") + " ms on the game's thread in " + slices + " updates, " + F(worst, "0.000") + " at the worst (" + (cleaned > 0.0 ? "with the runtime's clearing of garbage in it up to " + F(cleaned, "0.0") : "no garbage cleared") + "); its underside " + job.Corners.Length / 3 + " triangles, of the list " + like.Corners.Length / 3 + "; beside the game " + F(job.Ms, "0") + " ms");
        }

        private static void Models()
        {
            foreach (string name in new[] { @"Cubes\Large\Wheel5x5", @"Cubes\Small\Wheel3x3", @"Cubes\Small\OffroadWheel5x5", @"Cubes\Large\LandingGear" , @"Components\steel_plate_component", @"Cubes\Large\PistonTop"})
            {
                if (!File.Exists(Game + @"Models\" + name + ".mwm"))
                {
                    _say("  (no " + name + ")");
                    continue;
                }

                Judge(Path.GetFileName(name), 1, 0, "", new List<SnowDeepCarve.SkinPiece> { new SnowDeepCarve.SkinPiece { Model = ModelOf(@"Models\" + name + ".mwm"), At = Matrix.Identity } }, name.Contains("Large") ? 2.5f : 0.5f, 8000, true);
            }
        }

        // ---- somebody who walks ------------------------------------------------------------------------------------------

        private static void Bodies()
        {
            foreach (string file in new[] { @"Models\Characters\Astronaut\SE_astronaut.mwm", @"Models\Characters\Astronaut\Female\SE_astronaut.mwm" })
            {
                var model = new MyModel(file);
                model.LoadData();
                model.LoadAnimationData(true);
                MyCharacterBone[] bones = SnowDeepPrintsCheck.BonesOf(model);
                var plan = new SnowDeepCarve.Body.Plan(bones, new List<string[]>());
                var stand = bones.Select(b => Matrix.Invert(b.GetAbsoluteRigTransform())).ToArray();
                int many = model.GetTrianglesCount();
                var corners = new int[many * 3];
                var which = new Vector4UByte[model.GetVerticesCount()];
                var much = new Vector4[which.Length];
                for (int t = 0; t < many; t++)
                {
                    MyTriangleVertexIndices c = model.GetTriangle(t);
                    var w = model.GetBoneIndicesWeights(t).Value;
                    corners[3 * t] = c.I0; which[c.I0] = w.Vertex0.Indices; much[c.I0] = w.Vertex0.Weights;
                    corners[3 * t + 1] = c.I1; which[c.I1] = w.Vertex1.Indices; much[c.I1] = w.Vertex1.Weights;
                    corners[3 * t + 2] = c.I2; which[c.I2] = w.Vertex2.Indices; much[c.I2] = w.Vertex2.Weights;
                }

                string whose = file.Contains("Female") ? "her" : "him";
                foreach ((string name, double at) in new[] { ("walk", 0.0), ("walk", 0.25), ("walk", 0.6), ("sprint", 0.3), ("crouchwalk", 0.4) })
                {
                    var moves = new MyModel(@"Models\Characters\Animations\" + name + ".mwm");
                    moves.LoadAnimationData(true);
                    MyAnimationClip clip = moves.Animations.Clips[0];
                    foreach (MyCharacterBone bone in bones)
                        bone.SetCompleteBindTransform();
                    foreach (MyAnimationClip.Bone one in clip.Bones)
                    {
                        MyCharacterBone bone = bones.FirstOrDefault(b => b.Name == one.Name);
                        if (bone == null || one.Keyframes.Length == 0)
                            continue;
                        MyAnimationClip.Keyframe key = one.Keyframes.OrderBy(k => Math.Abs(k.Time - at * clip.Duration)).First();
                        bone.SetCompleteTransform(ref key.Translation, ref key.Rotation);
                    }

                    MyCharacterBone.ComputeAbsoluteTransforms(bones);
                    var points = new Vector3[which.Length];
                    Vector3 low = new Vector3(9f), high = new Vector3(-9f);
                    for (int v = 0; v < points.Length; v++)
                    {
                        Vector3 from = model.GetVertex(v);
                        for (int k = 0; k < 4; k++)
                            if (much[v][k] > 0f)
                                points[v] += much[v][k] * Vector3.Transform(Vector3.Transform(from, stand[which[v][k]]), bones[which[v][k]].AbsoluteTransform);
                        low = Vector3.Min(low, points[v]);
                        high = Vector3.Max(high, points[v]);
                    }

                    var bars = new CarveBone[plan.Many];
                    plan.Now(bones, bars);
                    if (name == "sprint")
                    {
                        long started = System.Diagnostics.Stopwatch.GetTimestamp();
                        for (int n = 0; n < 1000; n++)
                            plan.Now(bones, bars);
                        _say("  (" + whose + ": the bars of one body are read in " + F((System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, "0.0") + " thousandths of a millisecond)");
                    }

                    low -= 0.1f;
                    high += 0.1f;
                    var full = new SnowDeepCarve.FromBelow(Vector3.Down, low, high, 0.01f, 4000000);
                    full.Add(points, points.Length, corners, corners.Length, 0, low, high, true);
                    var mine = new SnowDeepCarve.FromBelow(Vector3.Down, low, high, 0.01f, 4000000);
                    foreach (CarveBone bar in bars)
                        for (int y = 0; y < mine.Deep; y++)
                            for (int x = 0; x < mine.Wide; x++)
                            {
                                Vector3 foot = mine.X * (mine.Left + (x + 0.5f) * mine.Cell) + mine.Y * (mine.Front + (y + 0.5f) * mine.Cell);
                                for (int k = 0; k <= 24; k++)
                                {
                                    Vector3 c = Vector3.Lerp(bar.A, bar.B, k / 24f);
                                    float away = new Vector2(c.X - foot.X, c.Z - foot.Z).LengthSquared();
                                    if (away < bar.Radius * bar.Radius)
                                        mine.High[x + y * mine.Wide] = Math.Min(mine.High[x + y * mine.Wide], c.Y - (float)Math.Sqrt(bar.Radius * bar.Radius - away));
                                }
                            }

                    // How far the outline and the height go, up to 60 cm and up to 1 m of snow.
                    float ground = -0.02f;
                    string says = "";
                    bool good = true;
                    foreach (float deep in new[] { 0.6f, 1.0f, 1.4f })
                    {
                        int both = 0, less = 0, more = 0;
                        double off = 0;
                        for (int n = 0; n < full.Wide * full.Deep; n++)
                        {
                            bool a = full.High[n] < ground + deep, b = mine.High[n] < ground + deep;
                            both += a && b ? 1 : 0;
                            less += a && !b ? 1 : 0;
                            more += b && !a ? 1 : 0;
                            off += a && b ? Math.Abs(full.High[n] - mine.High[n]) : 0f;
                        }

                        double match = (double)both / (both + less + more);
                        good &= match > 0.62;
                        says += (says == "" ? "" : "; ") + "in " + F(deep * 100, "0") + " cm: " + F((both + less) / 1e4, "0.000") + " m2 of the body, " + F(100.0 * less / (both + less), "0") + " % of it not covered, " + F(100.0 * more / (both + less), "0") + " % more than it, height off by " + F(100 * off / Math.Max(both, 1), "0.0") + " cm";
                    }

                    Expect(plan.Many + " bars for " + whose + ", " + name + " at " + F(at, "0.00"), good, says + "; lowest " + F(100 * mine.High.Min(), "0.0") + " cm, the body " + F(100 * full.High.Min(), "0.0"));
                    if (_pictures != null)
                        Picture(Path.Combine(_pictures, "body-" + whose + "-" + name + F(at * 100, "0") + ".png"), full, mine, 0f);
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
            AppDomain.MonitoringIsEnabled = true;
            long before = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
            SnowDeepCarve.Make(again);
            long passing = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - before;
            Vector3 low = Vector3.Min(job.Low, again.Low), high = Vector3.Max(job.High, again.High);
            _say(name + ": " + blocks + " blocks, " + pieces.Count + " pieces (" + dented + " dented), " + job.Of + " triangles; its underside " + job.Corners.Length / 3 + " triangles, " + job.Points.Length + " corners, " + F((job.Points.Length * 12 + job.Corners.Length * 4) / 1048576.0, "0.00") + " MB, joined over " + F(job.Joined * 100, "0.0") + " cm, " + F(high.X - low.X, "0.0") + " x " + F(high.Y - low.Y, "0.0") + " x " + F(high.Z - low.Z, "0.0") + " m; made in " + F(first, "0") + " ms, again " + F(again.Ms, "0") + " ms, " + F(passing / 1048576.0, "0") + " MB of passing memory" + (missing == "" ? "" : "; not known: " + missing));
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

                // (What is over 60 m long is coarser on purpose, and most of all where it lies further over than it was made for.)
                bool huge = (highs - lows).AbsMax() > 60f;
                Expect(name + ", " + how + (huge ? " (huge: judged more mildly)" : ""), bare < 0.01 * of + 6 && off < (huge ? 0.15 : 0.05) * of + 10 && deep < (huge ? 0.04 : 0.02) * of + 8, of + " cells of " + F(cell * 100, "0.0") + " cm in its lowest 2 m: " + F(100.0 * bare / of, "0.00") + " % bare, " + F(100.0 * more / of, "0.00") + " % too many, " + F(100.0 * off / of, "0.00") + " % off by over 3 cm, " + F(100.0 * deep / of, "0.00") + " % higher by over 10 cm; on the average off by " + F(1000.0 * sum / Math.Max(of - bare, 1), "0.0") + " mm; lowest too low by " + F(worstLow * 100, "0.0") + " cm");
                if (_pictures != null)
                    Picture(Path.Combine(_pictures, name + "-" + how.Split(' ')[0] + ".png"), full, skin, bottom);
                if (how == "12 degrees over" && job.Of < 150000)
                    Rays(name, pieces, full, skin, job, bottom);
            }

            Vector3 Tilted(double by, double round) => new Vector3((float)(Math.Sin(MathHelper.ToRadians(by)) * Math.Cos(MathHelper.ToRadians(round))), -(float)Math.Cos(MathHelper.ToRadians(by)), (float)(Math.Sin(MathHelper.ToRadians(by)) * Math.Sin(MathHelper.ToRadians(round))));
        }

        // The drawing from below is the same for both that are compared: so it is tried itself, by straight lines from below against each triangle of the whole model and of its underside.
        private static void Rays(string name, List<SnowDeepCarve.SkinPiece> pieces, SnowDeepCarve.FromBelow full, SnowDeepCarve.FromBelow skin, SnowDeepCarve.SkinJob job, float bottom)
        {
            var all = new List<Vector3>();
            foreach (SnowDeepCarve.SkinPiece piece in pieces)
            {
                var placed = new Vector3[piece.Model.Points.Length];
                piece.Model.Placed(piece, placed);
                for (int n = 0; n < piece.Model.Triangles * 3; n++)
                    all.Add(placed[piece.Model.Corners[n]]);
            }

            var its = job.Corners.Select(c => job.Points[c]).ToList();
            var random = new Random(5);
            int looked = 0, wrong = 0, wrongSkin = 0;
            for (int tries = 0; tries < 4000 && looked < 300; tries++)
            {
                int x = random.Next(full.Wide), y = random.Next(full.Deep), n = x + y * full.Wide;
                if (full.High[n] > bottom + 2f)
                    continue;
                looked++;
                Vector3 foot = full.X * (full.Left + (x + 0.5f) * full.Cell) + full.Y * (full.Front + (y + 0.5f) * full.Cell);
                wrong += Math.Abs(Lowest(all, foot, full.Up) - full.High[n]) > 0.01f ? 1 : 0;
                float mine = Lowest(its, foot, full.Up);
                wrongSkin += mine == float.MaxValue || Math.Abs(mine - full.High[n]) > 0.03f ? 1 : 0;
            }

            Expect(name + ", by straight lines", looked >= 100 && wrong <= looked / 50 && wrongSkin <= looked / 20 + 2, looked + " lines from below: the drawing of the whole model is off by over 1 cm at " + wrong + ", the underside by over 3 cm at " + wrongSkin);

            float Lowest(List<Vector3> of, Vector3 foot, Vector3 up)
            {
                float least = float.MaxValue;
                for (int t = 0; t < of.Count; t += 3)
                {
                    Vector3 a = of[t] - foot, e = of[t + 1] - of[t], f = of[t + 2] - of[t], c = Vector3.Cross(up, f);
                    float d = Vector3.Dot(e, c);
                    if (Math.Abs(d) < 1e-12f)
                        continue;
                    float u = -Vector3.Dot(a, c) / d;
                    Vector3 q = Vector3.Cross(-a, e);
                    float v = Vector3.Dot(up, q) / d;
                    if (u >= 0f && v >= 0f && u + v <= 1f)
                        least = Math.Min(least, Vector3.Dot(f, q) / d + 0f);
                }

                // (The foot lies in the plane through the middle of the thing's own metres.)
                return least;
            }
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

namespace WeatherSurfaces
{
    internal static partial class SnowDeepCarve
    {
        /// <summary>(Outside the game only.) The road of the undersides with entities of the game's own kind: asked for, made, put on the card, given, named, let go of; and what an update costs.</summary>
        internal static void TestLife(Action<string, bool, string> expect)
        {
            string F(double v, string how = "0.0000") => v.ToString(how, CultureInfo.InvariantCulture);
            SnowFrame frame = SnowDeepCheck.Frame(new Vector3(0f, 0f, 1.7f), 0f, 0f, 1920, 1080);
            MyModel wheel = MyModels.GetModelOnlyData(@"Models\Cubes\Small\Wheel3x3.mwm"), gear = MyModels.GetModelOnlyData(@"Models\Cubes\Large\LandingGear.mwm");
            using (var device = new SharpDX.Direct3D11.Device(SharpDX.Direct3D.DriverType.Warp, SharpDX.Direct3D11.DeviceCreationFlags.None))
            {
                LeaveAll();
                const int many = 100;
                for (int n = 0; n < many; n++)
                {
                    var block = new MyCubeBlock();
                    block.Render.ModelStorage = n % 2 == 0 ? wheel : gear;
                    block.PositionComp.LocalAABB = (n % 2 == 0 ? wheel : gear).BoundingBox;
                    Put(block, n, 0.0);
                    var one = new One { What = block, Changed = false, Off = n };
                    one.Hull.What = block;
                    one.Hull.Id = one.Hull.Whose = 1000 + n;
                    one.Hull.Leaves = 0.06f;
                    one.Hull.Size = block.PositionComp.LocalAABB.Size.Length();
                    OfModel(one.Hull, block);
                    // (The last ten hang 9 m up.)
                    one.Hull.Asked = one.Hull.Ground = true;
                    one.Hull.Top = block.PositionComp.WorldMatrixRef.Translation - (Vector3D)frame.Up * (n < 90 ? 1.0 : 9.5);
                    one.Hull.AskedAt = block.PositionComp.WorldMatrixRef.Translation;
                    Ones.Add(one.Hull.Id, one);
                }

                void Put(MyCubeBlock block, int n, double along)
                {
                    MatrixD at = MatrixD.CreateWorld(frame.Out(new Vector3(n % 10 * 4f, n / 10 * 4f + (float)along, 0.5f)), frame.North, frame.Up);
                    block.PositionComp.SetWorldMatrix(ref at);
                }

                expect("one underside for all that have the same model", Moulds.Count == 2 && Waiting.Count == 2, Moulds.Count + " for " + many + " things");
                int looks = 0;
                for (; looks < 4000 && _working != null | Waiting.Count > 0 | _card.Make.Count > 0 | looks == 0; looks++)
                {
                    Work();
                    Room();
                    Near_(frame, 0.5f);
                    Give(frame);
                    Shape(device, device.ImmediateContext, frame);
                    System.Threading.Thread.Sleep(1);
                }

                Give(frame);
                List<CarveBody> moved = Moved(frame);
                expect("those that may be in the snow are given once their undersides are there", moved.Count == 90 && moved.TrueForAll(b => b.New && b.Skin.Vertices != null && b.Skin.Many > 300), moved.Count + " of " + many + ", after " + looks + " looks; " + _card.Held.Count + " undersides on the card, " + F(_skinBytes / 1048576.0, "0.00") + " MB");
                foreach (CarveBody body in moved)
                    Done(body);

                // At rest nothing is given; when all move all are.
                double Take(bool moves, out int given)
                {
                    int before = _sets;
                    var took = new List<double>();
                    for (int n = 0; n < 400; n++)
                    {
                        if (moves)
                            foreach (One one in Order)
                                Put((MyCubeBlock)one.What, (int)(one.Hull.Id - 1000), n * 0.02);
                        long started = Stopwatch.GetTimestamp();
                        Give(frame);
                        took.Add((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency);
                    }

                    given = _sets - before;
                    took.Sort();
                    return took[200];
                }

                Take(true, out _);
                double rest = Take(false, out int still), goes = Take(true, out int going);
                expect("what stands still is not given again", still <= 1 && going >= 399, still + " sets in 400 looks at rest, " + going + " while all move; " + F(rest) + " ms a look at rest, " + F(goes) + " while 90 things move");
                foreach (CarveBody body in Moved(frame))
                    Done(body);

                // A new frame of measure: nothing drops out until the ground is asked for again.
                var next = new SnowFrame { Number = 2, Eye = Vector3.Zero, Prints = 1f };
                SnowDeep.Lay(next, frame.Planet, frame.Middle, frame.Out(new Vector3(30f, 20f, 0f)));
                Near_(next, 0.5f);
                expect("over a new frame of measure all stay in", _inSnow == 90, _inSnow + " of 90");
                Near_(frame, 0.5f);

                // Eight hulls of 1.4 MB on 6 MB: the far ones have none, and do not come and go.
                var hulls = new List<One>();
                for (int n = 0; n < 8; n++)
                {
                    var one = new One { What = Order[0].What, Off = 200.0 + 10 * n, Changed = false };
                    one.Hull.Size = 4f;
                    one.Hull.Mould = new Mould { Users = 1, Bytes = 1468006 };
                    _skinBytes += 1468006;
                    hulls.Add(one);
                    Ones.Add(5000 + n, one);
                }

                Room();
                int without = hulls.FindAll(o => o.NoRoom).Count, back = 0;
                for (int n = 0; n < 10; n++)
                {
                    Room();
                    back += hulls.FindAll(o => o.Changed).Count;
                }

                expect("undersides without room stay away until there is some", without == 4 && back == 0 && _skinBytes < SkinBytesMost, without + " of 8 without, " + back + " asked for again, " + F(_skinBytes / 1048576.0, "0.0") + " MB");
                Free(hulls[0].Hull.Mould);
                Free(hulls[1].Hull.Mould);
                Ones.Remove(5000);
                Ones.Remove(5001);
                Room();
                expect("and come back then", hulls.FindAll(o => o.Changed).Count >= 1, hulls.FindAll(o => o.Changed).Count + " asked for again");
                for (int n = 2; n < 8; n++)
                {
                    Free(hulls[n].Hull.Mould);
                    Ones.Remove(5000 + n);
                }

                Room();
                Near_(frame, 0.5f);

                // Another underside, nothing moved: carved again where it stands.
                One first = Order[0];
                var fresh = new Mould { Users = 1, Skin = first.Hull.Mould.Skin == null ? null : new CarveSkin { Vertices = first.Hull.Mould.Skin.Vertices, Indices = first.Hull.Mould.Skin.Indices, Many = first.Hull.Mould.Skin.Many, Low = first.Hull.Mould.Skin.Low, High = first.Hull.Mould.Skin.High }, OnCard = true };
                first.Coming = fresh;
                Give(frame);
                moved = Moved(frame);
                expect("another underside is carved where it stands", moved.Count == 1 && moved[0].Id == first.Hull.Id && !moved[0].New, moved.Count + " to carve");
                foreach (CarveBody body in moved)
                    Done(body);

                // Half of them leave: the underside nobody has goes once no set names it.
                foreach (One one in new List<One>(Order))
                    if (one.What.Render.ModelStorage == gear)
                    {
                        Leave(one);
                        Ones.Remove(one.Hull.Id);
                    }

                Room();
                Near_(frame, 0.5f);
                Shape(device, device.ImmediateContext, frame);
                int named = _card.Held.Count;
                Give(frame);
                Shape(device, device.ImmediateContext, frame);
                int between = _card.Held.Count;
                Moved(frame);
                Shape(device, device.ImmediateContext, frame);
                expect("an underside nobody has is let go of when no set names it any more", named == 2 && between == 2 && _card.Held.Count == 1, named + ", " + between + ", then " + _card.Held.Count + " held");
                // Two are made in the same moment and one is freed at once, before its turn on the card: it is passed over, and nothing of it is left behind there.
                Mould Fresh()
                {
                    var made = new Mould { Users = 1, Points = new[] { Vector3.Zero, Vector3.Right, Vector3.Forward }, Corners = new[] { 0, 1, 2 }, Skin = new CarveSkin { Many = 3 }, Name = "check" };
                    lock (_card)
                        _card.Make.Enqueue(made);
                    return made;
                }

                int heldThen = _card.Held.Count;
                Mould stays = Fresh(), goes_ = Fresh();
                Free(goes_);
                for (int n = 0; n < 4; n++)
                    Shape(device, device.ImmediateContext, frame);
                expect("an underside freed before its turn is never put on the card", stays.OnCard && !goes_.OnCard && goes_.Skin.Vertices == null && _card.Held.Count == heldThen + 1 && _card.Make.Count == 0, _card.Held.Count - heldThen + " put there of 2, 1 of them freed before");
                Free(stays);
                for (int n = 0; n < 2; n++)
                    Shape(device, device.ImmediateContext, frame);
                expect("and the other goes when it is freed", _card.Held.Count == heldThen && _card.Free.Count == 0, _card.Held.Count - heldThen + " left, " + _card.Free.Count + " to be let go of");

                ReleaseShapes();
                expect("all is let go of", _card.Gone && _card.Held.Count == 0 && _set == null, _card.Held.Count + " held");
                LeaveAll();
                expect("and forgotten", Ones.Count == 0 && Moulds.Count == 0 && _skinBytes == 0, Ones.Count + " things");
                Places.Clear();
            }
        }
    }
}
