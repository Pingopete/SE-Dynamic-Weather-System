using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using VRage.Game.Models;
using VRageMath;
using VRageRender.Animations;
using VRageRender.Import;

namespace WeatherSurfaces
{
    // The game's own rover, ship and walking body for the carving's pictures (SnowDeepDrawCheck.Carve.cs): every triangle of them to be drawn, and the undersides and bars the plugin itself makes of them. Not used by the game.
    internal static partial class SnowDeepCarveShapesCheck
    {
        /// <summary>One grid of a prefab: all its triangles in its own metres, three corners each, what each is made of (0 armour, 1 machines, 2 glass, 3 a wheel), and its underside.</summary>
        internal sealed class Whole
        {
            public readonly List<Vector3> Points = new List<Vector3>();
            public readonly List<int> Made = new List<int>();
            public SnowDeepCarve.SkinJob Under;
            public MatrixD Place;
            public int Blocks;
        }

        /// <summary>The grids of a prefab, the body first and then its wheels.</summary>
        internal static List<Whole> Things(string prefab)
        {
            if (!SnowDeepPrintsCheck.GameFiles())
                throw new InvalidOperationException("the game's own models are not to be had");
            Blocks();
            var things = new List<Whole>();
            foreach (XElement grid in XDocument.Load(Game + @"Data\Prefabs\" + prefab + ".sbc").Descendants("CubeGrid").ToArray())
            {
                List<SnowDeepCarve.SkinPiece> pieces = Put(grid, out float size, out int blocks, out _, out _);
                var one = new Whole { Blocks = blocks, Under = SnowDeepCarve.JobFor(new List<SnowDeepCarve.SkinPiece>(pieces), blocks == 1 ? Vector3.Zero : Vector3.Down, size, blocks == 1 ? 8000 : 40000) };
                SnowDeepCarve.Make(one.Under);
                Vector3 V(XElement of) => new Vector3(Number(of, "x"), Number(of, "y"), Number(of, "z"));
                XElement place = grid.Element("PositionAndOrientation");
                one.Place = place == null ? MatrixD.Identity : MatrixD.CreateWorld(V(place.Element("Position")), V(place.Element("Forward")), V(place.Element("Up")));
                Dictionary<SnowDeepCarve.SkinModel, MyModel> from = Read.ToDictionary(r => r.Value, r => r.Key);
                var placed = new Vector3[0];
                foreach (SnowDeepCarve.SkinPiece piece in pieces)
                {
                    MyModel model = from[piece.Model];
                    piece.Model.Ready();
                    if (placed.Length < piece.Model.Points.Length)
                        placed = new Vector3[piece.Model.Points.Length];
                    piece.Model.Placed(piece, placed);
                    int kind = blocks == 1 ? 3 : model.AssetName.IndexOf("armor", StringComparison.OrdinalIgnoreCase) >= 0 || model.AssetName.IndexOf("Cubes\\Small\\Armor", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1;
                    for (int t = 0; t < model.GetTrianglesCount(); t++)
                    {
                        string how = model.GetDrawTechnique(t).ToString();
                        if (how.StartsWith("DECAL", StringComparison.Ordinal) || how == "HOLO" || how.StartsWith("SHIELD", StringComparison.Ordinal))
                            continue;
                        MyTriangleVertexIndices c = model.GetTriangle(t);
                        one.Points.Add(placed[c.I0]); one.Points.Add(placed[c.I1]); one.Points.Add(placed[c.I2]);
                        one.Made.Add(how == "GLASS" ? 2 : kind);
                    }
                }

                things.Add(one);
            }

            return things.OrderByDescending(t => t.Blocks).ToList();
        }

        /// <summary>The game's man, by the game's own walk: as many metres as he has gone, his skin and the bars the plugin carves with.</summary>
        internal sealed class Man
        {
            private readonly MyCharacterBone[] _bones;
            private readonly MyCharacterBone _left, _right;
            private readonly Matrix[] _stand;
            private readonly List<KeyValuePair<MyCharacterBone, MyAnimationClip.Bone>> _moves = new List<KeyValuePair<MyCharacterBone, MyAnimationClip.Bone>>();
            private readonly double _long;
            private readonly MyModel _model;
            private readonly Vector3[] _rest;
            private readonly Vector4UByte[] _which;
            private readonly Vector4[] _much;
            private readonly SnowDeepCarve.Body.Plan _plan;
            private readonly SnowDeepPrints.FootDown[] _feet = new SnowDeepPrints.FootDown[2];
            public readonly float Pace;             // metres a second at which the clip's own feet stand still
            public readonly int[] Corners;
            public readonly bool[] Glass;
            public readonly Vector3[] Points;
            public readonly CarveBone[] Bars;

            public Man()
            {
                if (!SnowDeepPrintsCheck.GameFiles())
                    throw new InvalidOperationException("the game's own models are not to be had");
                _model = new MyModel(@"Models\Characters\Astronaut\SE_astronaut.mwm");
                _model.LoadData();
                _model.LoadAnimationData(true);
                _bones = SnowDeepPrintsCheck.BonesOf(_model);
                _plan = new SnowDeepCarve.Body.Plan(_bones, new List<string[]>());
                Bars = new CarveBone[_plan.Many];
                _stand = _bones.Select(b => Matrix.Invert(b.GetAbsoluteRigTransform())).ToArray();
                _left = _bones.First(b => b.Name == "SE_RigLFoot");
                _right = _bones.First(b => b.Name == "SE_RigRFoot");
                int many = _model.GetTrianglesCount();
                Corners = new int[many * 3];
                Glass = new bool[many];
                Points = new Vector3[_model.GetVerticesCount()];
                _rest = new Vector3[Points.Length];
                _which = new Vector4UByte[Points.Length];
                _much = new Vector4[Points.Length];
                for (int v = 0; v < _rest.Length; v++)
                    _rest[v] = _model.GetVertex(v);
                for (int t = 0; t < many; t++)
                {
                    MyTriangleVertexIndices c = _model.GetTriangle(t);
                    var w = _model.GetBoneIndicesWeights(t).Value;
                    Corners[3 * t] = c.I0; _which[c.I0] = w.Vertex0.Indices; _much[c.I0] = w.Vertex0.Weights;
                    Corners[3 * t + 1] = c.I1; _which[c.I1] = w.Vertex1.Indices; _much[c.I1] = w.Vertex1.Weights;
                    Corners[3 * t + 2] = c.I2; _which[c.I2] = w.Vertex2.Indices; _much[c.I2] = w.Vertex2.Weights;
                    Glass[t] = _model.GetDrawTechnique(t) == MyMeshDrawTechnique.GLASS;
                }

                var walks = new MyModel(@"Models\Characters\Animations\walk.mwm");
                walks.LoadAnimationData(true);
                MyAnimationClip clip = walks.Animations.Clips[0];
                _long = clip.Duration;
                foreach (MyCharacterBone bone in _bones)
                    bone.SetCompleteBindTransform();
                foreach (MyAnimationClip.Bone one in clip.Bones)
                {
                    MyCharacterBone bone = _bones.FirstOrDefault(b => b.Name == one.Name);
                    if (bone != null && one.Keyframes.Length > 0)
                        _moves.Add(new KeyValuePair<MyCharacterBone, MyAnimationClip.Bone>(bone, one));
                }

                // (How fast the lower foot goes back under him: the middle of it, as SnowDeepPrintsCheck.Steps.)
                var own = new List<float>();
                Vector3 thenL = Vector3.Zero, thenR = Vector3.Zero;
                const float tick = 1f / 60f;
                for (int n = 0; n < 240; n++)
                {
                    Pose(n * tick);
                    Vector3 l = _left.AbsoluteTransform.Translation, r = _right.AbsoluteTransform.Translation;
                    if (n > 0 && l.Y < r.Y - 0.02f) own.Add((thenL - l).Length() / tick);
                    if (n > 0 && r.Y < l.Y - 0.02f) own.Add((thenR - r).Length() / tick);
                    thenL = l; thenR = r;
                }

                own.Sort();
                Pace = own[own.Count / 2];
            }

            // (As the game draws it: between two keys.)
            private void Pose(double t)
            {
                t = (t % _long + _long) % _long;
                foreach (KeyValuePair<MyCharacterBone, MyAnimationClip.Bone> one in _moves)
                {
                    MyAnimationClip.Keyframe[] keys = one.Value.Keyframes;
                    int k = 1;
                    while (k < keys.Length - 1 && keys[k].Time < t) k++;
                    MyAnimationClip.Keyframe a = keys[Math.Min(k - 1, keys.Length - 1)], b = keys[Math.Min(k, keys.Length - 1)];
                    Quaternion turned = Quaternion.Slerp(a.Rotation, b.Rotation, b.Time > a.Time ? MathHelper.Clamp((float)((t - a.Time) / (b.Time - a.Time)), 0f, 1f) : 0f);
                    Vector3 at = Vector3.Lerp(a.Translation, b.Translation, b.Time > a.Time ? MathHelper.Clamp((float)((t - a.Time) / (b.Time - a.Time)), 0f, 1f) : 0f);
                    one.Key.SetCompleteTransform(ref at, ref turned);
                }

                MyCharacterBone.ComputeAbsoluteTransforms(_bones);
            }

            /// <summary>Where he stands after `gone` metres (own metres: x to the right, y up, z behind). `draws`: his skin too.</summary>
            public void Go(float gone, bool draws)
            {
                Pose(gone / Pace);
                _plan.Now(_bones, Bars);
                if (!draws)
                    return;
                var turns = new Matrix[_bones.Length];
                for (int b = 0; b < turns.Length; b++)
                    turns[b] = _stand[b] * _bones[b].AbsoluteTransform;
                for (int v = 0; v < Points.Length; v++)
                {
                    Vector3 at = Vector3.Zero;
                    for (int k = 0; k < 4; k++)
                        if (_much[v][k] > 0f)
                            at += _much[v][k] * Vector3.Transform(_rest[v], turns[_which[v][k]]);
                    Points[v] = at;
                }
            }

            public void Begin() => _feet[0] = _feet[1] = default;

            /// <summary>Whether a foot has just been set down, by the plugin's own reading of it; `world`: from his metres.</summary>
            public bool Stepped(int side, in MatrixD world, float pace, float seconds, out Vector3D at)
            {
                Vector3 ankle = (side == 0 ? _left : _right).AbsoluteTransform.Translation;
                return SnowDeepPrints.Stepped(ref _feet[side], Vector3D.Transform(ankle, world), (Vector3)world.Forward, ankle.Y - 0.187f, pace, seconds, (Vector3)world.Up, out at, out _);
            }
        }
    }
}
