using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.Game.Entities.Character;
using VRageMath;
using VRageRender.Animations;

namespace WeatherSurfaces
{
    // SHAPES, people and beasts: bars with round ends that hang on the bones the game moves. The game's own two bodies (and every one made on their skeleton) by the table below; any other by the pairs of bones
    // its definition names for its falling body; one without either is a bar as high as itself.
    internal static partial class SnowDeepCarve
    {
        internal sealed class Body
        {
            // One end of a bar: a place that goes with a bone.
            private struct End
            {
                public int Bone;
                public Vector3 Off;                     // in the bone's own metres
            }

            /// <summary>The bars of one kind of body: made once for each.</summary>
            internal sealed class Plan
            {
                private readonly List<End> _ends = new List<End>();
                private readonly List<float> _round = new List<float>();
                public int Many => _round.Count;

                // The game's skeleton as it stands in its file: x to the right, y up, z behind, metres. Bars measured on the two bodies (tools\snow-carve-shapes-check.ps1 -What body); the left side alone,
                // the right is its mirror. The first bone, where the end is; the second.
                private static readonly (string, Vector3, string, Vector3, float)[] Sides =
                {
                    ("SE_RigLThigh", new Vector3(-0.105f, 0.80f, -0.005f), "SE_RigLCalf", new Vector3(-0.11f, 0.51f, 0.02f), 0.10f),
                    ("SE_RigLCalf", new Vector3(-0.11f, 0.48f, 0.025f), "SE_RigLFoot", new Vector3(-0.115f, 0.17f, 0.045f), 0.095f),
                    ("SE_RigLFoot", new Vector3(-0.124f, 0.055f, 0.075f), "SE_RigLR_Foot_tip1", new Vector3(-0.133f, 0.050f, -0.115f), 0.07f),
                    ("SE_RigLUpperarm", new Vector3(-0.23f, 1.41f, 0.024f), "SE_RigLForearm1", new Vector3(-0.392f, 1.237f, 0.05f), 0.075f),
                    ("SE_RigLForearm1", new Vector3(-0.42f, 1.21f, 0.05f), "SE_RigLPalm", new Vector3(-0.63f, 0.985f, 0.045f), 0.065f),
                };

                private static readonly (string, Vector3, string, Vector3, float)[] Middle =
                {
                    ("SE_RigPelvis", new Vector3(-0.085f, 0.90f, -0.015f), "SE_RigPelvis", new Vector3(0.085f, 0.90f, -0.015f), 0.155f),
                    ("SE_RigSpine2", new Vector3(0f, 1.08f, -0.012f), "SE_RigSpine3", new Vector3(0f, 1.25f, -0.012f), 0.175f),
                    ("SE_RigRibcage", new Vector3(-0.09f, 1.35f, -0.02f), "SE_RigRibcage", new Vector3(0.09f, 1.35f, -0.02f), 0.17f),
                    ("SE_RigRibcageBone001", new Vector3(0f, 0.95f, 0.235f), "SE_RigRibcageBone001", new Vector3(0f, 1.54f, 0.235f), 0.165f),
                    ("SE_RigHead", new Vector3(0f, 1.63f, 0f), "SE_RigHead", new Vector3(0f, 1.66f, 0f), 0.15f),
                };

                internal Plan(MyCharacterBone[] bones, IEnumerable<string[]> pairs)
                {
                    var by = new Dictionary<string, MyCharacterBone>();
                    foreach (MyCharacterBone bone in bones)
                        by[bone.Name] = bone;
                    // (The game writes the tips of the feet LR_Foot and RR_Foot.)
                    string Other(string name) => name.StartsWith("SE_RigL", StringComparison.Ordinal) ? "SE_RigR" + name.Substring(7) : name;
                    bool all = true;
                    foreach (var one in Sides)
                        all &= by.ContainsKey(one.Item1) && by.ContainsKey(one.Item3) && by.ContainsKey(Other(one.Item1)) && by.ContainsKey(Other(one.Item3));
                    foreach (var one in Middle)
                        all &= one.Item1 == "SE_RigRibcageBone001" || by.ContainsKey(one.Item1) && by.ContainsKey(one.Item3);
                    if (all)
                    {
                        var turned = new Vector3(-1f, 1f, 1f);
                        foreach (var one in Sides)
                        {
                            Add(by[one.Item1], one.Item2, by[one.Item3], one.Item4, one.Item5);
                            Add(by[Other(one.Item1)], one.Item2 * turned, by[Other(one.Item3)], one.Item4 * turned, one.Item5);
                        }

                        foreach (var one in Middle)
                            if (by.ContainsKey(one.Item1))
                                Add(by[one.Item1], one.Item2, by[one.Item3], one.Item4, one.Item5);
                        return;
                    }

                    foreach (string[] pair in pairs)
                    {
                        if (Many >= 16 || pair.Length == 0 || !by.TryGetValue(pair[0], out MyCharacterBone a) || !by.TryGetValue(pair[pair.Length - 1], out MyCharacterBone b))
                            continue;
                        float length = (a.GetAbsoluteRigTransform().Translation - b.GetAbsoluteRigTransform().Translation).Length();
                        Add(a, a.GetAbsoluteRigTransform().Translation, b, b.GetAbsoluteRigTransform().Translation, MathHelper.Clamp(0.25f * length, 0.04f, 0.15f));
                    }
                }

                // `a`, `b`: where the ends are while the skeleton stands as in its file.
                private void Add(MyCharacterBone first, Vector3 a, MyCharacterBone second, Vector3 b, float round)
                {
                    _ends.Add(new End { Bone = first.Index, Off = Vector3.Transform(a, Matrix.Invert(first.GetAbsoluteRigTransform())) });
                    _ends.Add(new End { Bone = second.Index, Off = Vector3.Transform(b, Matrix.Invert(second.GetAbsoluteRigTransform())) });
                    _round.Add(round);
                }

                internal void Now(MyCharacterBone[] bones, CarveBone[] into)
                {
                    for (int n = 0; n < Many; n++)
                    {
                        Matrix a = bones[_ends[2 * n].Bone].AbsoluteTransform, b = bones[_ends[2 * n + 1].Bone].AbsoluteTransform;
                        into[n] = new CarveBone { A = Vector3.Transform(_ends[2 * n].Off, a), B = Vector3.Transform(_ends[2 * n + 1].Off, b), Radius = _round[n] };
                    }
                }
            }

            private static readonly Dictionary<string, Plan> Plans = new Dictionary<string, Plan>();
            internal static void Forget() => Plans.Clear();

            private MyCharacter _who;
            private Plan _plan;
            private CarveBone[] _now, _then;

            internal int Many => _now.Length;

            internal static Body Of(MyCharacter who)
            {
                var body = new Body { _who = who };
                MyCharacterBone[] bones = who.AnimationController?.CharacterBones;
                string name = who.Definition?.Model;
                if (bones != null && bones.Length > 0 && name != null)
                {
                    if (!Plans.TryGetValue(name, out Plan plan))
                    {
                        var pairs = new List<string[]>();
                        if (who.Definition.RagdollBonesMappings != null)
                            foreach (MyCharacterDefinition.RagdollBoneSet one in who.Definition.RagdollBonesMappings.Values)
                                pairs.Add(one.Bones);
                        Plans.Add(name, plan = new Plan(bones, pairs));
                    }

                    if (plan.Many > 0)
                        body._plan = plan;
                }

                body._now = new CarveBone[body._plan?.Many ?? 1];
                body._then = new CarveBone[body._now.Length];
                return body;
            }

            /// <summary>Whether any bar of it has gone by a millimetre and more since it was last so; as it is now.</summary>
            internal bool Moved()
            {
                MyCharacterBone[] bones = _who.AnimationController?.CharacterBones;
                if (_plan != null && bones != null && bones.Length > 0)
                    _plan.Now(bones, _now);
                else
                {
                    BoundingBox box = _who.PositionComp.LocalAABB;
                    float round = Math.Min(0.4f * Math.Min(box.Size.X, box.Size.Z), 0.45f * box.Size.Y);
                    Vector3 middle = box.Center;
                    _now[0] = new CarveBone { A = new Vector3(middle.X, box.Min.Y + round, middle.Z), B = new Vector3(middle.X, box.Max.Y - round, middle.Z), Radius = round };
                }

                bool moved = false;
                for (int n = 0; n < _now.Length && !moved; n++)
                    moved = (_now[n].A - _then[n].A).LengthSquared() > 1e-6f || (_now[n].B - _then[n].B).LengthSquared() > 1e-6f;
                if (moved)
                    Array.Copy(_now, _then, _now.Length);
                return moved;
            }

            internal void Into(CarveBone[] into, int first) => Array.Copy(_then, 0, into, first, _then.Length);
        }
    }
}
