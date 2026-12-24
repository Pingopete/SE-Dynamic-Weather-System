using System;
using System.Collections.Generic;
using System.Linq;
using VRage.Game.Models;
using VRageMath;
using VRageRender.Animations;

namespace WeatherSurfaces
{
    // The game's own body, its own walk, run and sprint, its wheels and landing gear, read from its files by its own classes: do the feet that go like that leave one print to a step, is the sole as large as
    // the boot, and does a wheel turn about the axis we take for its axle?
    internal static partial class SnowDeepPrintsCheck
    {
        private const string GameAt = @"H:\SteamLibrary\steamapps\common\SpaceEngineers\";

        // Whether the game's own files are to be had; its classes can read them from then on.
        internal static bool GameFiles()
        {
            if (VRage.FileSystem.MyFileSystem.IsInitialized)
                return true;
            string content = GameAt + "Content";
            if (!System.IO.Directory.Exists(content))
                return false;
            Type log = typeof(VRage.Utils.MyLog);
            System.Reflection.PropertyInfo standard = log.GetProperty("Default");
            if (standard.GetValue(null) == null)
            {
                object one = Activator.CreateInstance(log, new object[] { false });
                if (standard.CanWrite) standard.SetValue(null, one);
                else log.GetField("<Default>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).SetValue(null, one);
            }

            VRage.FileSystem.MyFileSystem.Init(content, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ws-snow-prints"), "Mods", null, null);
            return true;
        }

        private static void Models()
        {
            if (!GameFiles())
            {
                _say("  the game's own models: not looked at (no game found at " + GameAt + ")");
                return;
            }

            string content = GameAt + "Content";
            foreach (string who in new[] { @"Models\Characters\Astronaut\SE_astronaut.mwm", @"Models\Characters\Astronaut\Female\SE_astronaut.mwm" })
                Body(who);
            foreach (string name in new[] { @"Large\Wheel1x1", @"Large\Wheel3x3", @"Large\Wheel5x5", @"Small\Wheel1x1", @"Small\Wheel3x3", @"Small\Wheel5x5", @"Small\OffroadWheel3x3" })
            {
                if (!System.IO.File.Exists(content + @"\Models\Cubes\" + name + ".mwm")) continue;
                var model = new MyModel(@"Models\Cubes\" + name + ".mwm");
                model.LoadData();
                Vector3 size = model.BoundingBox.Size;
                // (As Walk has it: width along Y, round in X and Z.)
                Expect("the axle of " + name + " is its Y", Math.Abs(size.X - size.Z) < 0.04f * size.X && size.Y <= size.X, F(size.Y, "0.00") + " m wide, " + F(size.X, "0.00") + " by " + F(size.Z, "0.00") + " m round");
            }

            foreach (string name in new[] { @"Large\LandingGear", @"Small\LandingGear", @"Large\LandingGearReskin", @"Small\LandingGearReskin" })
            {
                var model = new MyModel(@"Models\Cubes\" + name + ".mwm");
                model.LoadData();
                var pads = model.Dummies.Where(d => d.Key.ToLower().Contains("gear_lock")).Select(d => Vector3.Abs(((MatrixD)d.Value.Matrix).Scale)).ToList();
                Expect(name + " says where its pads are", pads.Count > 0, string.Join("; ", pads.Select(s => F(s.X, "0.00") + " x " + F(s.Y, "0.00") + " x " + F(s.Z, "0.00") + " m")));
                // (And it stands on the whole of its underside: Parts.)
                Vector3 lo = new Vector3(99f), hi = new Vector3(-99f);
                for (int n = 0; n < model.GetVerticesCount(); n++)
                {
                    Vector3 v = model.GetVertex(n);
                    if (v.Y > model.BoundingBox.Min.Y + 0.06f * model.BoundingBox.Size.X) continue;
                    lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v);
                }

                Expect("its underside is as large as its box", hi.X - lo.X > 0.9f * model.BoundingBox.Size.X && hi.Z - lo.Z > 0.9f * model.BoundingBox.Size.Z, F(hi.X - lo.X, "0.00") + " by " + F(hi.Z - lo.Z, "0.00") + " m");
            }
        }

        // (As MySkinnedEntity.ObtainBones.)
        internal static MyCharacterBone[] BonesOf(MyModel model)
        {
            var relative = new Matrix[model.Bones.Length];
            var whole = new Matrix[model.Bones.Length];
            var bones = new MyCharacterBone[model.Bones.Length];
            for (int i = 0; i < bones.Length; i++)
                bones[i] = new MyCharacterBone(model.Bones[i].Name, model.Bones[i].Parent != -1 ? bones[model.Bones[i].Parent] : null, model.Bones[i].Transform, i, relative, whole);
            return bones;
        }

        private static void Body(string file)
        {
            var model = new MyModel(file);
            model.LoadData();
            model.LoadAnimationData(true);
            MyCharacterBone[] bones = BonesOf(model);
            MyCharacterBone left = bones.First(b => b.Name == "SE_RigLFoot"), right = bones.First(b => b.Name == "SE_RigRFoot");
            Vector3 ankle = left.AbsoluteTransform.Translation, toe = left.GetChildBone(0)?.AbsoluteTransform.Translation ?? Vector3.Zero;
            Vector3 low = new Vector3(99f), high = new Vector3(-99f);
            for (int n = 0; n < model.GetVerticesCount(); n++)
            {
                Vector3 v = model.GetVertex(n);
                if (v.Y > 0.05f || v.X * ankle.X < 0f) continue;
                low = Vector3.Min(low, v);
                high = Vector3.Max(high, v);
            }

            Vector3 points = Vector3.Normalize(new Vector3(toe.X - ankle.X, 0f, toe.Z - ankle.Z));
            Kept_(file, ankle, toe, low, high, points, left.GetChildBone(0)?.Name);

            foreach (var one in new[] { ("walk", 1.3f, 3f), ("walkback", 1.3f, -3f), ("run", 1f, 6f), ("runback", 1f, -6f), ("sprint", 1f, 10f), ("crouchwalk", 1f, 2f), ("runstrafe_left", 1f, 0f), ("walk_rightfront", 1.3f, 3f) })
            {
                var moves = new MyModel(@"Models\Characters\Animations\" + one.Item1 + ".mwm");
                moves.LoadAnimationData(true);
                MyAnimationClip clip = moves.Animations.Clips[0];
                Steps(one.Item1, clip, bones, left, right, one.Item2, one.Item3);
            }

            foreach (MyCharacterBone bone in bones)
                bone.SetCompleteBindTransform();
            MyCharacterBone.ComputeAbsoluteTransforms(bones);
        }

        private static void Kept_(string file, Vector3 ankle, Vector3 toe, Vector3 low, Vector3 high, Vector3 points, string toeName)
        {
            SnowDeepPrints.Kept sole = SnowDeepPrints.Sole(Vector3D.Zero, Vector3.Forward, 1f, file.Contains("Female") ? 0.8f : 1f);
            float front = ankle.Z - low.Z, back = high.Z - ankle.Z, ahead = (float)-sole.At.Z, mine = ahead + sole.Long, mineBack = sole.Long - ahead;
            Expect("the sole of " + file.Substring(18), Math.Abs(front - mine) < 0.02f && Math.Abs(back - mineBack) < 0.02f && Math.Abs(high.X - low.X - 2f * sole.Wide) < 0.02f,
                "ankle " + F(ankle.Y) + " m up; the boot " + F(front) + " m before it and " + F(back) + " behind (ours " + F(mine) + " and " + F(mineBack) + "), " + F(high.X - low.X) + " m wide (ours " + F(2f * sole.Wide) + "); the bone after it is " + F(new Vector2(toe.X - ankle.X, toe.Z - ankle.Z).Length()) + " m on, " + toeName + ", " + F(points.X, "0.00") + " " + F(points.Z, "0.00") + " that way");
        }

        // One goes on level ground for ten seconds with the game's own steps. (As the game draws it: between two keys of the clip.)
        private static void Steps(string name, MyAnimationClip clip, MyCharacterBone[] bones, MyCharacterBone left, MyCharacterBone right, float speed, float pace)
        {
            var with = new List<KeyValuePair<MyCharacterBone, MyAnimationClip.Bone>>();
            foreach (MyAnimationClip.Bone one in clip.Bones)
            {
                MyCharacterBone bone = bones.FirstOrDefault(b => b.Name == one.Name);
                if (bone != null && one.Keyframes.Length > 0) with.Add(new KeyValuePair<MyCharacterBone, MyAnimationClip.Bone>(bone, one));
            }

            foreach (MyCharacterBone bone in bones)
                bone.SetCompleteBindTransform();
            void Pose(double t)
            {
                t %= clip.Duration;
                foreach (KeyValuePair<MyCharacterBone, MyAnimationClip.Bone> one in with)
                {
                    MyAnimationClip.Keyframe[] keys = one.Value.Keyframes;
                    int k = 1;
                    while (k < keys.Length - 1 && keys[k].Time < t) k++;
                    MyAnimationClip.Keyframe a = keys[Math.Min(k - 1, keys.Length - 1)], b = keys[Math.Min(k, keys.Length - 1)];
                    float on = b.Time > a.Time ? MathHelper.Clamp((float)((t - a.Time) / (b.Time - a.Time)), 0f, 1f) : 0f;
                    Quaternion turned = Quaternion.Slerp(a.Rotation, b.Rotation, on);
                    Vector3 at = Vector3.Lerp(a.Translation, b.Translation, on);
                    one.Key.SetCompleteTransform(ref at, ref turned);
                }

                MyCharacterBone.ComputeAbsoluteTransforms(bones);
            }

            // How fast the feet go back under the body while they are down is how fast the clip itself walks.
            Vector3 way = Vector3.Forward;
            const float tick = 1f / 60f;
            var own = new List<Vector3>();
            Vector3 thenL = Vector3.Zero, thenR = Vector3.Zero;
            for (int n = 0; n < 240; n++)
            {
                Pose(n * tick * speed);
                Vector3 l = left.AbsoluteTransform.Translation, r = right.AbsoluteTransform.Translation;
                if (n > 0 && l.Y < r.Y - 0.02f) own.Add((thenL - l) / tick);
                if (n > 0 && r.Y < l.Y - 0.02f) own.Add((thenR - r) / tick);
                thenL = l; thenR = r;
            }

            own.Sort((a, b) => a.Length().CompareTo(b.Length()));
            Vector3 clips = own.Count > 0 ? own[own.Count / 2] : Vector3.Zero;
            way = Math.Abs(pace) > 0f ? Vector3.Forward * Math.Sign(pace) : Vector3.Left;
            float goes = Math.Abs(pace) > 0f ? Math.Abs(pace) : 6f;
            if (name == "walk_rightfront") way = Vector3.Normalize(Vector3.Forward + Vector3.Right);

            foreach (float at in new[] { goes, clips.Length() })
            {
                var feet = new SnowDeepPrints.FootDown[2];
                int made = 0;
                double lowest = 9, slid = 0;
                var places = new List<Vector3D>[] { new List<Vector3D>(), new List<Vector3D>() };
                const int most = 600;
                for (int n = 0; n < most; n++)
                {
                    Pose(n * tick * speed);
                    Vector3D body = (Vector3D)way * (at * n * tick);
                    for (int side = 0; side < 2; side++)
                    {
                        Vector3 ankle = (side == 0 ? left : right).AbsoluteTransform.Translation;
                        lowest = Math.Min(lowest, ankle.Y);
                        if (!SnowDeepPrints.Stepped(ref feet[side], body + ankle, Vector3.Forward, ankle.Y - 0.187f, at, tick, Vector3.Up, out Vector3D print, out _)) continue;
                        made++;
                        places[side].Add(print);
                    }
                }

                // One step a foot each time round.
                double steps = 2.0 * most * tick * speed / clip.Duration;
                foreach (List<Vector3D> foot in places)
                    for (int k = 2; k < foot.Count; k++)
                        slid = Math.Max(slid, Math.Abs((foot[k] - foot[k - 1]).Length() - (foot[k - 1] - foot[k - 2]).Length()));
                Expect(name + " at " + F(at, "0.0") + " m/s, the game's own steps", Math.Abs(made - steps) <= 0.12 * steps + 2, made + " prints for " + F(steps, "0.0") + " steps (one way round " + F(clip.Duration / speed, "0.00") + " s); a step is " + F(at * clip.Duration / speed / 2.0, "0.00") + " m, uneven by " + F(slid, "0.00") + "; the ankle is " + F(lowest) + " m up at the lowest; the clip itself goes " + F(clips.Length(), "0.0") + " m/s");
            }
        }
    }
}
