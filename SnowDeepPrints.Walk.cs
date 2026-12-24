using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Entities.Cube;
using SpaceEngineers.Game.Entities.Blocks;
using VRage.Game.Entity;
using VRageMath;
using VRageRender.Animations;

namespace WeatherSurfaces
{
    // Who presses the snow: the game's own characters by the bones of their feet, wheels by where they touch the ground, landing gear and whatever else has come to rest on it. Only read, on the game's thread;
    // each new print asks the game's physics once whether it is ground that is under it, and not a floor.
    internal static partial class SnowDeepPrints
    {
        private const double Reach = 60.0;              // metres from the camera
        private const int WalkersMost = 16, WheelsMost = 48, RestsMost = 24, RaysMost = 12;

        // ---- a foot ------------------------------------------------------------------------------------------------

        /// <summary>One foot of somebody. It is down where it stands still while the body goes on, near the height it has when standing.</summary>
        internal struct FootDown
        {
            public bool Known, Low, Told;
            public Vector3D Then, Best, Last;           // where the ankle was at the last look; where it went slowest while it was down; where the last print is
            public Vector3 BestWay, LastWay;
            public float Slowest;
            public bool Any;
            public int Still;
        }

        /// <summary>
        /// The next look at a foot. `over`: how high the ankle is over where it is when standing, metres; `body`: how fast the body goes, metres a second. True: a new print, at `at`.
        /// </summary>
        internal static bool Stepped(ref FootDown foot, Vector3D ankle, Vector3 way, float over, float body, float seconds, Vector3 up, out Vector3D at, out Vector3 points)
        {
            at = ankle;
            points = way;
            if (seconds <= 0f)
                return false;
            Vector3D gone = ankle - foot.Then;
            gone -= (Vector3D)up * Vector3D.Dot(gone, up);
            float pace = foot.Known ? (float)(gone.Length() / seconds) : 100f;
            foot.Then = ankle;
            foot.Known = true;
            // (`over` alone does not tell: the ankle of the game's body is 10 cm up when it stands, 8 cm under its own measure, and a shuffling foot hardly rises. One that is faster than the body swings.)
            bool low = (over < 0.05f || over < 0.12f && pace < 0.25f * body) && !(body > 0.5f && pace > 1.15f * body);
            if (!low)
            {
                // (It was down and never quite still, as in a run on a slope: then where it was slowest.)
                bool missed = foot.Low && !foot.Told && foot.Slowest < 0.75f * body + 0.3f;
                foot.Low = foot.Told = false;
                foot.Still = 0;
                if (!missed)
                    return false;
                at = foot.Best;
                points = foot.BestWay;
                return New(ref foot, at, points);
            }

            if (!foot.Low)
            {
                foot.Low = true;
                foot.Told = false;
                foot.Slowest = float.MaxValue;
                foot.Still = 0;
            }

            if (pace < foot.Slowest)
            {
                foot.Slowest = pace;
                foot.Best = ankle;
                foot.BestWay = way;
            }

            foot.Still = pace < Math.Max(0.35f, 0.3f * body) ? foot.Still + 1 : 0;
            if (foot.Still < 2)
                return false;
            // (Within one step only a foot that has been dragged along makes another.)
            bool new_ = (!foot.Told || (foot.Last - at).LengthSquared() > 0.3 * 0.3) && New(ref foot, at, points);
            foot.Told = true;
            return new_;
        }

        private static bool New(ref FootDown foot, Vector3D at, Vector3 way)
        {
            if (foot.Any && (foot.Last - at).LengthSquared() < 0.10 * 0.10 && Vector3.Dot(foot.LastWay, way) > 0.93f)
                return false;
            foot.Any = true;
            foot.Last = at;
            foot.LastWay = way;
            return true;
        }

        /// <summary>The sole of a boot whose ankle is there. (Measured on the game's own bodies, tools\snow-prints-check.ps1 -What models: the man's boot is 34 cm long, the woman's `size` 0.8 of it.)</summary>
        internal static Kept Sole(Vector3D ankle, Vector3 way, float most, float size = 1f) => new Kept { At = ankle + (Vector3D)way * (0.096 * size), Way = way, Long = 0.169f * size, Wide = 0.075f * size, Press = Math.Min(0.32f, 0.72f * most), Kind = Foot };

        // ---- a wheel -----------------------------------------------------------------------------------------------

        /// <summary>The track a wheel is leaving: straight pieces, the last of which grows as it rolls.</summary>
        internal struct Track
        {
            public bool Known;
            public Vector3D From, To;                   // the last piece
            public Vector3 Way;
            public long Print;
            public float Wide;
        }

        /// <summary>The wheel touches the ground at `at`. `rolls`: the way it would roll, length 1; `half`: half its width; `radius`.</summary>
        internal static void Rolled(ref Track track, Vector3D at, Vector3 rolls, float half, float radius, float most, Vector3 up)
        {
            float patch = Math.Min(0.32f * radius + 0.04f, 0.6f);          // half of how long it lies on the ground
            Vector3D gone = at - track.To;
            gone -= (Vector3D)up * Vector3D.Dot(gone, up);
            double far = gone.Length();
            if (track.Known && far < 0.10)
                return;
            float press = Math.Min(0.16f + 0.18f * radius, 0.86f * most);
            if (!track.Known || far > 2.5)
            {
                track.Known = true;
                track.From = track.To = at;
                track.Way = rolls;
                track.Wide = half;
                track.Print = Press(new Kept { At = at, Way = rolls, Long = patch, Wide = half, Press = press, Kind = Wheel });
                return;
            }

            Vector3 way = (Vector3)(gone / far);
            // (A wheel that slides sideways leaves a broader one.)
            float along = Math.Abs(Vector3.Dot(way, rolls)), wide = half * along + 0.6f * radius * (float)Math.Sqrt(Math.Max(1f - along * along, 0f));
            Vector3D whole = at - track.From;
            whole -= (Vector3D)up * Vector3D.Dot(whole, up);
            double length = whole.Length();
            // How far the end of the piece before would lie beside the straight line to here.
            Vector3D between = track.To - track.From;
            between -= (Vector3D)up * Vector3D.Dot(between, up);
            double beside = length < 0.01 ? 1.0 : Vector3D.Cross(between, whole / length).Length();
            if (length < 1.4 && beside < 0.012 + 0.03 * half && length > between.Length() && Math.Abs(wide - track.Wide) < 0.25f * half
                && Longer(track.Print, track.From + whole * 0.5, (Vector3)(whole / length), (float)length * 0.5f + patch))
            {
                track.To = at;
                return;
            }

            track.From = track.To;
            track.To = at;
            track.Way = way;
            track.Wide = wide;
            track.Print = Press(new Kept { At = track.From + gone * 0.5, Way = way, Long = (float)far * 0.5f + patch, Wide = wide, Press = press, Kind = Wheel });
        }

        // ---- who is about ------------------------------------------------------------------------------------------

        private sealed class Walker
        {
            public MyCharacter Who;
            public MyCharacterBone Left, Right;
            public FootDown L, R;
            public Vector3D Then;
            public float Boot;                          // how large its boots are, 1 = the man's
            public bool Known, Seen;
        }

        private sealed class Roller
        {
            public MyWheel What;
            public Track Track;
            public Vector3D Looked;                     // where it was when the ground under it was last asked about
            public bool Seen;
        }

        private sealed class Rest
        {
            public MyEntity What;
            public MatrixD Pose;                        // where it stood when its prints were made
            public bool Pressed, Seen;
            public int Still;
            public List<Under_> Parts;                  // what of it may touch the ground, still to be asked about
        }

        private struct Under_
        {
            public Vector3D Middle;                     // in the world
            public Vector3 Way;
            public float Long, Wide, High;              // half of each
        }

        private static readonly Dictionary<long, Walker> Walkers = new Dictionary<long, Walker>();
        private static readonly Dictionary<long, Roller> Rollers = new Dictionary<long, Roller>();
        private static readonly Dictionary<long, Rest> Rests = new Dictionary<long, Rest>();
        private static readonly List<MyEntity> Round = new List<MyEntity>();
        private static readonly List<MyPhysics.HitInfo> UnderHits = new List<MyPhysics.HitInfo>();
        private static readonly List<long> Gone = new List<long>();
        private static int _walkTick, _rays, _raysAll, _notGround;
        private static double _walkWorst;

        private static void LeaveAll()
        {
            Walkers.Clear();
            Rollers.Clear();
            Rests.Clear();
            Round.Clear();
            UnderHits.Clear();
        }

        private static void Walk(SnowFrame frame)
        {
            if (frame.Seconds <= 0f)
                return;     // (the game stands still)
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            _rays = 0;
            if (_walkTick++ % 30 == 0)
                Find(frame);
            const float tick = 1f / 60f;
            float most = SnowDeepLies.Most;
            foreach (Walker one in Walkers.Values)
                Walks(one, frame, tick, most);
            foreach (Roller one in Rollers.Values)
                Rolls(one, frame, most);
            foreach (Rest one in Rests.Values)
                Lies(one, frame, most);
            _walkWorst = Math.Max(_walkWorst * 0.999, (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }

        private static void Find(SnowFrame frame)
        {
            Round.Clear();
            var sphere = new BoundingSphereD(frame.Camera, Reach);
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, Round);
            foreach (Walker one in Walkers.Values) one.Seen = false;
            foreach (Roller one in Rollers.Values) one.Seen = false;
            foreach (Rest one in Rests.Values) one.Seen = false;
            foreach (MyEntity entity in Round)
            {
                if (entity == null || entity.MarkedForClose || entity.Closed || entity.Physics == null)
                    continue;
                if (entity is MyCharacter who)
                {
                    if (!Walkers.TryGetValue(who.EntityId, out Walker one))
                    {
                        if (Walkers.Count >= WalkersMost || who.IsDead || who.Definition == null || who.AnimationController == null)
                            continue;
                        one = new Walker { Who = who, Left = who.AnimationController.FindBone(who.Definition.LeftAnkleBoneName, out _), Right = who.AnimationController.FindBone(who.Definition.RightAnkleBoneName, out _) };
                        if (one.Left == null || one.Right == null)
                            continue;
                        one.Boot = who.Definition.Model != null && who.Definition.Model.IndexOf("Female", StringComparison.OrdinalIgnoreCase) >= 0 ? 0.8f : 1f;
                        Walkers.Add(who.EntityId, one);
                    }

                    one.Seen = !who.IsDead;
                }
                else if (entity is MyCubeGrid grid)
                {
                    if (grid.IsStatic || !RainStops.Stands(grid))
                        continue;
                    MyWheel wheel = null;
                    if (grid.BlocksCount == 1)
                        foreach (MySlimBlock block in grid.CubeBlocks)
                            wheel = block.FatBlock as MyWheel;
                    if (wheel != null)
                    {
                        if (!Rollers.TryGetValue(grid.EntityId, out Roller one))
                        {
                            if (Rollers.Count >= WheelsMost)
                                continue;
                            Rollers.Add(grid.EntityId, one = new Roller { What = wheel });
                        }

                        one.Seen = true;
                    }
                    else
                        Resting(grid);
                }
                else if (entity is MyFloatingObject)
                    Resting(entity);
            }

            Round.Clear();
            Clean(Walkers, w => w.Seen);
            Clean(Rollers, w => w.Seen);
            Clean(Rests, w => w.Seen);
        }

        private static void Resting(MyEntity what)
        {
            if (!Rests.TryGetValue(what.EntityId, out Rest one))
            {
                if (Rests.Count >= RestsMost)
                    return;
                Rests.Add(what.EntityId, one = new Rest { What = what });
            }

            one.Seen = true;
        }

        private static void Clean<T>(Dictionary<long, T> from, Func<T, bool> stays)
        {
            Gone.Clear();
            foreach (KeyValuePair<long, T> one in from)
                if (!stays(one.Value))
                    Gone.Add(one.Key);
            foreach (long id in Gone)
                from.Remove(id);
            Gone.Clear();
        }

        // The first solid thing between two places, but for `not` itself and people: true if that is the ground (voxels), and where.
        private static bool Ground(Vector3D from, Vector3D to, MyEntity not, out Vector3D at)
        {
            _rays++;
            _raysAll++;
            at = to;
            UnderHits.Clear();
            MyPhysics.CastRay(from, to, UnderHits, MyPhysics.CollisionLayers.CollisionLayerWithoutCharacter);
            float first = float.MaxValue;
            bool ground = false;
            foreach (MyPhysics.HitInfo hit in UnderHits)
            {
                float far = hit.HkHitInfo.HitFraction;
                if (far >= first)
                    continue;
                var what = hit.HkHitInfo.GetHitEntity() as MyEntity;
                if (what == null || ReferenceEquals(what, not) || what is MyCharacter)
                    continue;
                first = far;
                ground = what is MyVoxelBase;
                at = hit.Position;
            }

            UnderHits.Clear();
            if (!ground)
                _notGround++;
            return ground;
        }

        private static Vector3 Flat(Vector3 way, Vector3 up)
        {
            way -= up * Vector3.Dot(way, up);
            float length = way.Length();
            return length > 1e-4f ? way / length : Vector3.Zero;
        }

        private static void Walks(Walker one, SnowFrame frame, float seconds, float most)
        {
            MyCharacter who = one.Who;
            if (who.Closed || who.MarkedForClose || who.PositionComp == null || who.JetpackRunning || who.IsOnLadder)
            {
                one.Known = false;
                return;
            }

            MatrixD world = who.PositionComp.WorldMatrixRef;
            Vector3D here = world.Translation;
            float body = one.Known ? (float)((here - one.Then).Length() / seconds) : 0f;
            one.Then = here;
            bool known = one.Known;
            one.Known = true;
            if (!known || body > 40f)
            {
                one.L.Known = one.R.Known = false;
                return;
            }

            float stands = who.PositionComp.LocalAABB.Min.Y + who.Definition.AnkleHeightWhileStanding;       // (the game's own measure for the sound of a step)
            Steps_(ref one.L, one.Left);
            Steps_(ref one.R, one.Right);

            void Steps_(ref FootDown foot, MyCharacterBone bone)
            {
                Matrix is_ = bone.AbsoluteTransform;
                Vector3 ankle = is_.Translation;
                // (Where the boot points: to the toes, if the skeleton has them, or as the body does.)
                Vector3 toes = Vector3.Zero;
                MyCharacterBone toe = bone.GetChildBone(0);
                if (toe != null)
                    toes = Flat(Vector3.TransformNormal(toe.AbsoluteTransform.Translation - ankle, (Matrix)world), frame.Up);
                Vector3 ahead = Flat((Vector3)world.Forward, frame.Up);
                Vector3 way = toes != Vector3.Zero && Vector3.Dot(toes, ahead) > 0.3f ? toes : ahead;
                if (way == Vector3.Zero)
                    return;
                Vector3D place = Vector3D.Transform(ankle, world);
                if (!Stepped(ref foot, place, way, ankle.Y - stands, body, seconds, frame.Up, out Vector3D at, out Vector3 points) || _rays >= RaysMost)
                    return;
                if (Ground(at + (Vector3D)frame.Up * 0.5, at - (Vector3D)frame.Up * 0.55, who, out _))
                    Press(Sole(at, points, most, one.Boot));
            }
        }

        private static void Rolls(Roller one, SnowFrame frame, float most)
        {
            MyWheel wheel = one.What;
            if (wheel.Closed || wheel.MarkedForClose || wheel.CubeGrid?.Physics == null || wheel.Model == null || _rays >= RaysMost)
                return;
            // (Its trail goes by its shape: this here only stands in for that.)
            if (SnowDeepCarve.Takes(wheel.CubeGrid.EntityId))
            {
                one.Track.Known = false;
                return;
            }

            MatrixD world = wheel.PositionComp.WorldMatrixRef;
            Vector3D middle = world.Translation;
            if (one.Track.Known && (middle - one.Looked).LengthSquared() < 0.09 * 0.09)
                return;
            BoundingBox box = wheel.Model.BoundingBox;
            float half = 0.5f * box.Size.Y, radius = 0.25f * (box.Size.X + box.Size.Z);
            // (Its axle is its up. One that lies on its side rolls nowhere.)
            Vector3 axle = (Vector3)world.Up, rolls = Flat(Vector3.Cross(axle, frame.Up), frame.Up);
            float upright = 1f - Math.Abs(Vector3.Dot(axle, frame.Up));
            if (rolls == Vector3.Zero || upright < 0.3f)
                return;
            one.Looked = middle;
            if (Ground(middle, middle - (Vector3D)frame.Up * (radius + 0.10), wheel.CubeGrid, out Vector3D at))
                Rolled(ref one.Track, at, rolls, half * 0.96f, radius, most, frame.Up);
            else
                one.Track.Known = false;
        }

        // Something that has come to rest: once, what of it is on the ground; again when it has stood somewhere else.
        private static void Lies(Rest one, SnowFrame frame, float most)
        {
            MyEntity what = one.What;
            if (what.Closed || what.MarkedForClose || what.Physics == null || what.PositionComp == null)
                return;
            if (SnowDeepCarve.Takes(what.EntityId))
            {
                one.Parts = null;
                return;
            }

            MatrixD pose = what.PositionComp.WorldMatrixRef;
            if (one.Parts != null)
            {
                for (int n = 0; n < 2 && one.Parts.Count > 0 && _rays < RaysMost; n++)
                {
                    Under_ part = one.Parts[one.Parts.Count - 1];
                    one.Parts.RemoveAt(one.Parts.Count - 1);
                    if (Ground(part.Middle + (Vector3D)frame.Up * 0.2, part.Middle - (Vector3D)frame.Up * (part.High + 0.25), what, out Vector3D at))
                        Press(new Kept { At = at, Way = part.Way, Long = part.Long, Wide = part.Wide, Press = Math.Min(0.6f, 0.92f * most), Kind = Pad });
                }

                if (one.Parts.Count == 0)
                    one.Parts = null;
                return;
            }

            if (what.Physics.LinearVelocity.LengthSquared() > 0.02f || what.Physics.AngularVelocity.LengthSquared() > 0.02f)
            {
                one.Still = 0;
                return;
            }

            if (++one.Still < 30)
                return;
            if (one.Pressed && (one.Pose.Translation - pose.Translation).LengthSquared() < 0.01 && Vector3D.Dot(one.Pose.Forward, pose.Forward) > 0.999 && Vector3D.Dot(one.Pose.Up, pose.Up) > 0.999)
                return;
            one.Pressed = true;
            one.Pose = pose;
            one.Parts = new List<Under_>();
            if (what is MyCubeGrid grid)
                Parts(grid, frame.Up, one.Parts);
            else
            {
                BoundingBox box = what.PositionComp.LocalAABB;
                Add(one.Parts, Vector3D.Transform(box.Center, pose), pose, box.HalfExtents * 0.85f, frame.Up);
            }
        }

        // A box that may lie on the ground: its outline as seen from above, the longer side first.
        private static void Add(List<Under_> into, Vector3D middle, in MatrixD axes, Vector3 half, Vector3 up)
        {
            Vector3 x = (Vector3)axes.Right, y = (Vector3)axes.Up, z = (Vector3)axes.Backward;
            float dx = Math.Abs(Vector3.Dot(x, up)), dy = Math.Abs(Vector3.Dot(y, up)), dz = Math.Abs(Vector3.Dot(z, up));
            Vector3 a, b;
            float ha, hb, high;
            if (dy >= dx && dy >= dz) { a = x; ha = half.X; b = z; hb = half.Z; high = half.Y; }
            else if (dx >= dz) { a = y; ha = half.Y; b = z; hb = half.Z; high = half.X; }
            else { a = x; ha = half.X; b = y; hb = half.Y; high = half.Z; }
            if (hb > ha) { a = b; (ha, hb) = (hb, ha); }
            a = Flat(a, up);
            if (a != Vector3.Zero && ha > 0.03f)
                into.Add(new Under_ { Middle = middle, Way = a, Long = ha, Wide = hb, High = high });
        }

        private static void Parts(MyCubeGrid grid, Vector3 up, List<Under_> into)
        {
            const int most = 48;
            if (grid.BlocksCount > 6000)
                return;
            foreach (MyCubeBlock block in grid.GetFatBlocks())
                if (block is MyLandingGear gear && gear.Model != null && into.Count < most)
                {
                    // (It stands on the whole of its underside, the box's lowest face. Where it holds on, LockPositions, is only a spot in the middle of that.)
                    MatrixD stands = gear.PositionComp.WorldMatrixRef;
                    BoundingBox box = gear.Model.BoundingBox;
                    bool upright = Vector3D.Dot(stands.Up, (Vector3D)up) > 0.7;
                    Vector3 middle = box.Center, half = box.HalfExtents;
                    if (upright)
                    {
                        middle.Y = box.Min.Y + 0.03f;
                        half.Y = 0.03f;
                    }

                    Add(into, Vector3D.Transform(middle, stands), stands, half, up);
                }

            // And the lowest of its blocks, along whichever of its axes is nearest to upright.
            MatrixD world = grid.PositionComp.WorldMatrixRef;
            Vector3 down = -(Vector3)Vector3D.TransformNormal((Vector3D)up, MatrixD.Transpose(world));
            Vector3 size = Vector3.Abs(down);
            int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2, sign = down.GetDim(axis) > 0f ? 1 : -1;
            if (size.GetDim(axis) < 0.8f)
                return;
            int lowest = int.MinValue;
            foreach (MySlimBlock block in grid.CubeBlocks)
                lowest = Math.Max(lowest, sign > 0 ? block.Max[axis] : -block.Min[axis]);
            foreach (MySlimBlock block in grid.CubeBlocks)
            {
                if (into.Count >= most)
                    return;
                if ((sign > 0 ? block.Max[axis] : -block.Min[axis]) < lowest || block.FatBlock is MyLandingGear || block.FatBlock is MyMotorSuspension)
                    continue;
                Vector3 half = new Vector3(block.Max - block.Min + Vector3I.One) * (0.5f * grid.GridSize);
                Vector3D middle = Vector3D.Transform((Vector3D)(new Vector3(block.Max + block.Min) * (0.5f * grid.GridSize)), world);
                Add(into, middle, world, half * 0.97f, up);
            }
        }

        private static void TestWalk(StringBuilder into)
        {
            string F(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);
            into.AppendLine(Walkers.Count + " people, " + Rollers.Count + " wheels, " + Rests.Count + " things at rest within " + Reach + " m; the ground asked " + _raysAll + " times, " + _notGround + " times it was none; an update takes " + F(_walkWorst) + " ms at the worst of late");
            SnowFrame frame = SnowDeep.Now;
            foreach (Walker one in Walkers.Values)
            {
                float stands = one.Who.PositionComp.LocalAABB.Min.Y + one.Who.Definition.AnkleHeightWhileStanding;
                into.AppendLine("  " + one.Who.DisplayName + ": ankles " + F(one.Left.AbsoluteTransform.Translation.Y - stands) + " and " + F(one.Right.AbsoluteTransform.Translation.Y - stands) + " m over standing; last prints "
                    + (frame == null || !one.L.Any ? "none" : F((one.L.Last - one.Who.PositionComp.GetPosition()).Length()) + " m") + " and " + (frame == null || !one.R.Any ? "none" : F((one.R.Last - one.Who.PositionComp.GetPosition()).Length()) + " m") + " off; toes "
                    + (one.Left.GetChildBone(0)?.Name ?? "none"));
            }

            foreach (Roller one in Rollers.Values)
                into.AppendLine("  wheel " + one.What.BlockDefinition?.Id.SubtypeName + ": " + (one.What.Model == null ? "no model" : one.What.Model.BoundingBox.Size.ToString()) + ", on the ground: " + one.Track.Known + " (the game says " + one.What.IsConsideredInContactWithStaticSurface + ")");
        }
    }
}
