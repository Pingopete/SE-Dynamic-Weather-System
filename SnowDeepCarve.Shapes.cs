using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Entities.Cube;
using SharpDX.Direct3D11;
using VRage.Game.Entity;
using VRage.Game.Models;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // SHAPES. What is in the snow, or may be in a moment; the underside of each; where it stands. Owner: that part.
    //
    //   SnowDeepCarve.Shapes.cs         who is near, how high over the ground, what is given (game thread); the buffers (drawing thread)
    //   SnowDeepCarve.Shapes.Grids.cs   what a grid is made of, read off its blocks a little at a time (game thread)
    //   SnowDeepCarve.Shapes.Bodies.cs  people and beasts, by their bones
    //   SnowDeepCarve.Shapes.Skin.cs    the undersides, out of the triangles of the models (beside the game)
    //
    //   game thread      Look: twice a second who is near; now and then a ray for how high the ground stands under one that moves; each update where those stand that may be in the snow, and only if one of
    //                    them has moved a set is filled (Empty) and given (Give): what stands still costs a comparison.
    //   beside the game  one underside at a time.
    //   drawing thread   Shape: one is put on the card a frame, those nobody names any more are let go of.
    internal static partial class SnowDeepCarve
    {
        private const double NearMost = 60.0, LargeMost = 150.0;        // metres from the camera; things over LargeFrom go by the second
        private const float LargeFrom = 10f;
        private const int OnesMost = 64, PartsMost = 400;
        private const int SkinBytesMost = 6 << 20;
        private const int HullMost = 40000, FarMost = 20000, ModelMost = 8000;      // triangles
        private const float Ready_ = 25f;               // metres over the snow: from there on down the underside is made, so that it is there in time
        private static readonly double Tick = 1.0 / Stopwatch.Frequency;

        // ---- undersides ----------------------------------------------------------------------------------------------

        /// <summary>One underside on its way: asked for, made beside the game, put on the card, in use.</summary>
        private sealed class Mould
        {
            public SkinJob Job;
            public Task Work;
            public CarveSkin Skin;                      // made; on the card once its Vertices are there (OnCard)
            public Vector3[] Points;                    // until it is on the card
            public int[] Corners;
            public volatile bool OnCard;
            public int Bytes, Users;
            public bool Failed;
            public bool Shared;                         // by all that have the same model
            public long Print;                          // what it was made of, as a number
            public Vector3 Side;                        // the way down it was made for; zero: all
            public string Name;
        }

        // What the drawing thread holds. (Game thread and drawing thread, under its lock.)
        private sealed class Card
        {
            public readonly Queue<Mould> Make = new Queue<Mould>();
            public readonly List<CarveSkin> Free = new List<CarveSkin>();       // nobody is to name them any more
            public readonly List<CarveSkin> Held = new List<CarveSkin>();
            public bool Gone;                                                   // all of it was let go of: start again
        }

        // ---- things --------------------------------------------------------------------------------------------------

        /// <summary>Something that may be given: a hull, a wheel, a door, a stone, somebody.</summary>
        private sealed class Thing
        {
            public MyEntity What;                       // whose place it goes by
            public long Id, Whose;
            public Mould Mould;                         // or null: none yet, or bones
            public Body Body;                           // or null
            public float Leaves, Scale = 1f, Size;      // Size: the length of its box
            public MatrixD At;                          // where it stood when it was last given
            public bool Placed, In;                     // In: may be in the snow
            // The ground under it, when it was last asked for.
            public bool Asked, Ground;                  // Ground: there was some
            public Vector3D Top;                        // the highest of it that was found (in the world: it holds over a new frame of measure)
            public double High(SnowFrame frame) => Vector3D.Dot(Top - frame.Origin, (Vector3D)frame.Up);
            public Vector3D AskedAt;
            public int AskedTick;
        }

        /// <summary>Something on its own near by, with what moves on it.</summary>
        private sealed class One
        {
            public MyEntity What;
            public MyCubeGrid Grid;                     // or null
            public readonly Thing Hull = new Thing();
            public readonly List<Thing> Parts = new List<Thing>();
            public Mould Coming;                        // the next underside of its hull
            public double Off;                          // metres from the camera
            public float Speed;                         // metres a second
            public bool Seen, Single, Hooked, NoRoom, Fixed;
            public volatile bool Changed = true;
            public int Wants;                           // bytes its underside had when there was no room for it
            public bool Looked;                         // its blocks have been read once
            public int ChangedTick, LookedTick = -100000;
            public Action<MySlimBlock> OnBlock;
            public Action<MyCubeGrid, MyCubeGrid> OnGrids;
            public Vector3 Side;                        // the way down of its hull, one of its own axes
        }

        private static Card _card = new Card();
        private static readonly Dictionary<long, One> Ones = new Dictionary<long, One>();
        private static readonly Dictionary<(MyModel, int), Mould> Moulds = new Dictionary<(MyModel, int), Mould>();     // by model, and scale in thousandths
        private static readonly List<Mould> Waiting = new List<Mould>();
        private static readonly List<MyEntity> Near = new List<MyEntity>();
        private static readonly List<MyPhysics.HitInfo> Hits = new List<MyPhysics.HitInfo>();
        private static readonly List<One> Order = new List<One>();
        private static readonly List<Thing> ToAsk = new List<Thing>();
        private static readonly List<long> Left = new List<long>();
        private static Mould _working;
        private static int _look, _askNext, _rays, _near, _inSnow, _sets;
        private static volatile bool _known;            // something may be remembered of the world
        private static bool _other;                      // what is given has changed, though nothing may have moved
        private static double _lookWorst, _lookMean, _workMs, _worstWorkMs;
        private static int _made, _skinBytes;
        private static string _lastMade = "";

        private static void Look(SnowFrame frame)
        {
            long started = Stopwatch.GetTimestamp();
            Card card = _card;
            if (card.Gone)
                LeaveAll();
            _known = true;
            Rest();
            _look++;
            if (_look % 30 == 1)
                Find(frame);
            AskGround(frame);
            Survey(started + (long)(0.00012 / Tick));
            Work();
            Give(frame);
            double took = (Stopwatch.GetTimestamp() - started) * Tick * 1000.0;
            _lookWorst = Math.Max(_lookWorst * 0.999, took);
            _lookMean += (took - _lookMean) * 0.01;
        }

        // ---- who is near ---------------------------------------------------------------------------------------------

        private static void Find(SnowFrame frame)
        {
            foreach (One one in Ones.Values)
                one.Seen = false;
            Near.Clear();
            var sphere = new BoundingSphereD(frame.Camera, LargeMost);
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, Near);
            float most = SnowDeepLies.Most;
            bool bodies = most > 0.30f;                 // (SnowWades: under that nobody's body counts, only the prints)
            foreach (MyEntity what in Near)
            {
                if (what == null || what.MarkedForClose || what.Closed || what.Physics == null || what.PositionComp == null || what is MyVoxelBase)
                    continue;
                var grid = what as MyCubeGrid;
                var who = what as MyCharacter;
                if (grid != null ? !RainStops.Stands(grid) : who == null && (what.Physics.IsStatic || what.Model == null) || who != null && !bodies)
                    continue;
                BoundingBox box = what.PositionComp.LocalAABB;
                float size = box.Size.Length();
                double off = box.Distance((Vector3)Vector3D.Transform(frame.Camera, what.PositionComp.WorldMatrixNormalizedInv));
                if (off > (size > LargeFrom ? LargeMost : NearMost) || size < 0.15f)
                    continue;
                if (!Ones.TryGetValue(what.EntityId, out One one))
                {
                    if (Ones.Count >= OnesMost)
                        continue;
                    one = Begin(what, grid, who);
                    if (one == null)
                        continue;
                    Ones.Add(what.EntityId, one);
                }

                one.Seen = ReferenceEquals(one.What, what);
                if (grid != null && one.Fixed != grid.IsStatic)
                {
                    one.Fixed = grid.IsStatic;
                    one.Changed = true;
                }

                one.Off = off;
                one.Hull.Size = size;
                one.Speed = what.Physics.LinearVelocity.Length() + what.Physics.AngularVelocity.Length() * 0.5f * size;
            }

            Near.Clear();
            Left.Clear();
            foreach (KeyValuePair<long, One> one in Ones)
                if (!one.Value.Seen)
                    Left.Add(one.Key);
            foreach (long id in Left)
            {
                Leave(Ones[id]);
                Ones.Remove(id);
            }

            Room();
            Near_(frame, most);
        }

        private static One Begin(MyEntity what, MyCubeGrid grid, MyCharacter who)
        {
            var one = new One { What = what, Grid = grid };
            Thing hull = one.Hull;
            hull.What = what;
            hull.Id = hull.Whose = what.EntityId;
            hull.Leaves = 0.04f;
            if (who != null)
            {
                hull.Leaves = 0.10f;
                hull.Body = Body.Of(who);
                one.Changed = false;
            }
            else if (grid != null)
                Hook(one);
            else
            {
                one.Changed = false;
                OfModel(hull, what);
            }

            return one;
        }

        // A thing that goes by the shape of one model alone, which it shares with all others that have it.
        private static void OfModel(Thing thing, MyEntity what)
        {
            thing.What = what;
            MyModel model = what.Model as MyModel;
            thing.Scale = (float)what.PositionComp.WorldMatrixRef.Right.Length();
            if (model == null || thing.Scale < 0.01f)
                return;
            var key = (model, (int)Math.Round(thing.Scale * 1000f));
            if (!Moulds.TryGetValue(key, out Mould mould))
            {
                var solid = new SkinModel(model);
                mould = new Mould { Shared = true, Name = System.IO.Path.GetFileNameWithoutExtension(model.AssetName) };
                float size = model.BoundingBox.Size.Length() * thing.Scale;
                if (solid.Any)
                {
                    mould.Job = JobFor(new List<SkinPiece> { new SkinPiece { Model = solid, At = Matrix.CreateScale(thing.Scale) } }, Vector3.Zero, size > 3f ? 2.5f : 0.5f, ModelMost);
                    Waiting.Add(mould);
                }
                else
                    mould.Failed = true;
                Moulds.Add(key, mould);
            }

            if (ReferenceEquals(thing.Mould, mould))
                return;
            Free(thing.Mould);
            thing.Mould = mould;
            mould.Users++;
        }

        private static void Leave(One one)
        {
            Unhook(one);
            if (ReferenceEquals(_surveying, one))
                EndSurvey();
            Free(one.Hull.Mould);
            Free(one.Coming);
            foreach (Thing part in one.Parts)
                Free(part.Mould);
            one.Hull.Mould = one.Coming = null;
            one.Parts.Clear();
            _other = true;
        }

        // Nobody (or one fewer) goes by it.
        private static void Free(Mould mould)
        {
            if (mould == null || --mould.Users > 0)
                return;
            foreach (KeyValuePair<(MyModel, int), Mould> one in Moulds)
                if (ReferenceEquals(one.Value, mould))
                {
                    Moulds.Remove(one.Key);
                    break;
                }

            Waiting.Remove(mould);
            if (mould.Job != null)
                mould.Job.Cancelled = true;
            Card card = _card;
            lock (card)
                if (mould.Skin != null)
                {
                    card.Free.Add(mould.Skin);
                    // (One that still waits to be put on the card is passed over there: Shape.)
                    mould.Points = null;
                    mould.Corners = null;
                }
            _skinBytes -= mould.Bytes;
            mould.Bytes = 0;
            _other = true;
        }

        // All undersides together stay within their share of the card: the nearest first; one that finds no room has none until it does.
        private static void Room()
        {
            Order.Clear();
            Order.AddRange(Ones.Values);
            Order.Sort((a, b) => (a.Off / Math.Max(a.Hull.Size, 4.0)).CompareTo(b.Off / Math.Max(b.Hull.Size, 4.0)));
            int bytes = 0;
            foreach (KeyValuePair<(MyModel, int), Mould> one in Moulds)
                bytes += one.Value.Bytes;
            foreach (One one in Order)
            {
                int its = one.Hull.Mould != null && one.Hull.Mould.Shared ? 0 : Math.Max(one.Hull.Mould?.Bytes ?? 0, one.Coming?.Bytes ?? 0);        // (those are counted already)
                bool room = bytes + (one.NoRoom ? one.Wants + SkinBytesMost / 10 : its) < SkinBytesMost;
                if (room)
                {
                    if (one.NoRoom)
                        one.Changed = true;
                    bytes += one.NoRoom ? one.Wants : its;
                    one.NoRoom = false;
                    continue;
                }

                if (one.NoRoom || its == 0)
                    continue;
                one.NoRoom = true;
                one.Wants = its;
                Free(one.Hull.Mould);
                Free(one.Coming);
                one.Hull.Mould = one.Coming = null;
            }
        }

        // ---- how high over the ground ----------------------------------------------------------------------------------

        // Its lowest point, as far as its box says, along the frame's up, metres from the frame's origin; and how far it reaches level.
        private static double Lowest(SnowFrame frame, Thing thing, out Vector3D middle, out float round, out float tall)
        {
            BoundingBox box = thing.What.PositionComp.LocalAABB;
            MatrixD at = thing.What.PositionComp.WorldMatrixRef;
            middle = Vector3D.Transform((Vector3D)box.Center, at);
            Vector3 half = box.HalfExtents, up = frame.Up;
            tall = Math.Abs(Vector3.Dot((Vector3)at.Right, up)) * half.X + Math.Abs(Vector3.Dot((Vector3)at.Up, up)) * half.Y + Math.Abs(Vector3.Dot((Vector3)at.Backward, up)) * half.Z;
            round = (float)Math.Sqrt(Math.Max(half.LengthSquared() * at.Right.LengthSquared() - tall * tall, 0.0));
            return Vector3D.Dot(middle - frame.Origin, (Vector3D)up) - tall;
        }

        private static void Near_(SnowFrame frame, float most)
        {
            ToAsk.Clear();
            _near = _inSnow = 0;
            foreach (One one in Order)
            {
                Thing hull = one.Hull;
                bool fixed_ = one.Grid != null && one.Grid.IsStatic;
                if (!fixed_)
                    Judge(hull, one.Speed);
                foreach (Thing part in one.Parts)
                {
                    if (part.What.Closed || part.What.MarkedForClose || part.What.PositionComp == null)
                    {
                        one.Changed = true;
                        part.In = false;
                        continue;
                    }

                    part.Size = part.What.PositionComp.LocalAABB.Size.Length();
                    if ((part.What.PositionComp.WorldMatrixRef.Translation - frame.Camera).LengthSquared() > NearMost * NearMost)
                    {
                        part.In = false;
                        continue;
                    }

                    // (What moves on a grid goes by the ground the grid itself has asked for, if that is not large.)
                    if (!fixed_ && hull.Asked && hull.Size < LargeFrom)
                    {
                        part.Asked = true;
                        part.Ground = hull.Ground;
                        part.Top = hull.Top;
                        part.AskedAt = part.What.PositionComp.WorldMatrixRef.Translation;
                        part.AskedTick = _look;
                    }

                    Judge(part, one.Speed);
                }

                void Judge(Thing thing, float speed)
                {
                    _near++;
                    double low = Lowest(frame, thing, out Vector3D middle, out float round, out _);
                    bool asks = !thing.Asked || _look - thing.AskedTick > 1200 || (middle - thing.AskedAt).LengthSquared() > Math.Max(1.0, 0.04 * round * round);
                    if (asks)
                        ToAsk.Add(thing);
                    bool was = thing.In;
                    // (Half a second at the speed it has: that is when it is looked at next.)
                    thing.In = thing.Asked && thing.Ground && low - thing.High(frame) < most + 0.5 + speed * 0.6 + 0.2 * Math.Min(round, 6f);
                    _other |= was != thing.In;
                    // (The shape of a door or a drill is made once it comes near the snow.)
                    if (thing.In && thing.Mould == null && thing.Body == null && !ReferenceEquals(thing, one.Hull))
                        OfModel(thing, thing.What);
                    _inSnow += thing.In ? 1 : 0;
                }
            }

            _askNext = 0;
        }

        // At most two rays an update (five for one large thing): those that have waited are asked first when the next look comes.
        private static void AskGround(SnowFrame frame)
        {
            int rays = 0;
            while (_askNext < ToAsk.Count && rays < 2)
            {
                Thing thing = ToAsk[_askNext++];
                if (thing.What.Closed || thing.What.MarkedForClose || thing.What.PositionComp == null)
                    continue;
                Lowest(frame, thing, out Vector3D middle, out float round, out float tall);
                thing.Asked = true;
                thing.AskedAt = middle;
                thing.AskedTick = _look;
                thing.Ground = false;
                double highest = double.MinValue;
                Vector3D up = frame.Up, a = frame.East, b = frame.North;
                int many = round > 4f ? 5 : 1;
                for (int n = 0; n < many; n++)
                {
                    Vector3D at = middle + (n == 0 ? Vector3D.Zero : (n == 1 ? a : n == 2 ? -a : n == 3 ? b : -b) * (round * 0.6));
                    // (From over it: what stands in a hollow has the ground beside it higher than its foot.)
                    Vector3D from = at + up * (tall + 2.0), to = at - up * (tall + Ready_ + 5.0);
                    Hits.Clear();
                    MyPhysics.CastRay(from, to, Hits, MyPhysics.CollisionLayers.CollisionLayerWithoutCharacter);
                    rays++;
                    foreach (MyPhysics.HitInfo hit in Hits)
                        if (hit.HkHitInfo.GetHitEntity() is MyVoxelBase)
                        {
                            double high = Vector3D.Dot(hit.Position - frame.Origin, up);
                            if (high > highest)
                                thing.Top = hit.Position;
                            highest = Math.Max(highest, high);
                            thing.Ground = true;
                        }

                    Hits.Clear();
                }
            }

            _rays += rays;
        }

        // ---- making undersides -----------------------------------------------------------------------------------------

        private static void Work()
        {
            Mould done = _working;
            if (done != null)
            {
                if (!done.Work.IsCompleted)
                    return;
                _working = null;
                SkinJob job = done.Job;
                done.Job = null;
                done.Work.GetAwaiter().GetResult();     // (an error there is one of this part)
                done.Work = null;
                _workMs = job.Ms;
                _worstWorkMs = Math.Max(_worstWorkMs, job.Ms);
                if (!job.Cancelled && done.Users > 0)
                {
                    if (job.Corners.Length == 0)
                        done.Failed = true;
                    else
                    {
                        _made++;
                        done.Points = job.Points;
                        done.Corners = job.Corners;
                        done.Bytes = job.Points.Length * 12 + job.Corners.Length * 4;
                        _skinBytes += done.Bytes;
                        done.Skin = new CarveSkin { Many = job.Corners.Length, Low = job.Low, High = job.High };
                        _lastMade = done.Name + ": " + job.Of + " triangles, " + job.Corners.Length / 3 + " left, " + job.Ms.ToString("0", CultureInfo.InvariantCulture) + " ms";
                        Card card = _card;
                        lock (card)
                            card.Make.Enqueue(done);
                    }
                }
            }

            if (Waiting.Count == 0)
                return;
            _workedAt = _look;
            _working = Waiting[0];
            Waiting.RemoveAt(0);
            SkinJob next = _working.Job;
            _working.Work = Task.Run(() => MakeAside(next));
        }

        // ---- giving -----------------------------------------------------------------------------------------------------

        private static bool Moved(in MatrixD a, in MatrixD b, float size)
        {
            // (A millimetre, at its ends too.)
            return (a.Translation - b.Translation).LengthSquared() > 1e-6 || ((a.Forward - b.Forward).LengthSquared() + (a.Up - b.Up).LengthSquared()) * size * size > 1e-6;
        }

        private static bool Can(Thing thing) => thing.In && (thing.Body != null || thing.Mould != null && thing.Mould.OnCard);

        private static void Give(SnowFrame frame)
        {
            bool moved = _other;
            foreach (One one in Order)
            {
                if (one.Coming != null && (one.Coming.OnCard || one.Coming.Failed))
                {
                    Free(one.Hull.Mould);
                    one.Hull.Mould = one.Coming.Failed ? null : one.Coming;
                    one.Coming = null;
                    _other = moved = true;
                }

                Look_(one.Hull);
                foreach (Thing part in one.Parts)
                    Look_(part);
            }

            void Look_(Thing thing)
            {
                bool can = Can(thing) && !thing.What.Closed && thing.What.PositionComp != null;
                if (can != thing.Placed)
                {
                    thing.Placed = can;
                    _other = moved = true;
                    if (can)
                        thing.At = thing.What.PositionComp.WorldMatrixRef;
                }

                if (!can)
                    return;
                MatrixD at = thing.What.PositionComp.WorldMatrixRef;
                bool goes = Moved(at, thing.At, Math.Max(thing.Size, 1f));
                if (goes)
                    thing.At = at;
                if (thing.Body != null)
                    goes |= thing.Body.Moved();
                moved |= goes;
            }

            if (!moved)
                return;
            CarveSet set = Empty();
            HashSet<long> takes = _other ? new HashSet<long>() : null;
            bool wades = false;
            foreach (One one in Order)
            {
                bool given_ = Into(one.Hull);
                foreach (Thing part in one.Parts)
                    Into(part);
                if (takes != null && given_ && one.Hull.Body == null)
                    takes.Add(one.What.EntityId);
            }

            // (False: there was no room for it, or it is not in the snow.)
            bool Into(Thing thing)
            {
                if (!thing.Placed || set.Many >= ThingsMost)
                    return false;
                var given = new CarveThing { Id = thing.Id, Whose = thing.Whose, At = thing.At, Leaves = thing.Leaves };
                if (thing.Scale != 1f)
                {
                    double per = 1.0 / thing.Scale;
                    given.At.Right *= per;
                    given.At.Up *= per;
                    given.At.Backward *= per;
                }

                if (thing.Body != null)
                {
                    if (set.BonesMany + thing.Body.Many > BonesMost)
                        return false;
                    given.First = set.BonesMany;
                    given.Many = thing.Body.Many;
                    given.Wades = wades = true;
                    thing.Body.Into(set.Bones, set.BonesMany);
                    set.BonesMany += given.Many;
                }
                else
                    given.Skin = thing.Mould.Skin;
                set.Things[set.Many++] = given;
                return true;
            }

            if (wades)
                Wading = true;
            if (takes != null)
                TakesNow(takes);
            _other = false;
            _sets++;
            Give(set);
        }

        // ---- the drawing thread ------------------------------------------------------------------------------------------

        private static void Shape(Device device, DeviceContext context, SnowFrame frame)
        {
            Card card = _card;
            if (card.Make.Count == 0 && card.Free.Count == 0)
                return;
            lock (card)
            {
                // One a frame: it is copied to the card as it is made.
                while (card.Make.Count > 0)
                {
                    Mould mould = card.Make.Dequeue();
                    if (mould.Points == null)
                        continue;
                    mould.Skin.Vertices = GpuMemory.Made(Buffer.Create(device, BindFlags.VertexBuffer, mould.Points, 0, ResourceUsage.Immutable), "3D snow: undersides");
                    mould.Skin.Indices = GpuMemory.Made(Buffer.Create(device, BindFlags.IndexBuffer, mould.Corners, 0, ResourceUsage.Immutable), "3D snow: undersides");
                    mould.Points = null;
                    mould.Corners = null;
                    card.Held.Add(mould.Skin);
                    mould.OnCard = true;
                    break;
                }

                for (int n = card.Free.Count - 1; n >= 0; n--)
                {
                    CarveSkin skin = card.Free[n];
                    if (Named(_set, skin) || Named(Volatile.Read(ref _given), skin))
                        continue;
                    card.Free.RemoveAt(n);
                    card.Held.Remove(skin);
                    skin.Vertices?.Dispose();
                    skin.Indices?.Dispose();
                }
            }
        }

        private static bool Named(CarveSet set, CarveSkin skin)
        {
            for (int n = 0; set != null && n < set.Many; n++)
                if (ReferenceEquals(set.Things[n].Skin, skin))
                    return true;
            return false;
        }

        // Everything on the card goes; the game's thread begins anew when it looks next. (Called each frame while the part is held up: then there is nothing to do.)
        private static void ReleaseShapes()
        {
            if (_known)
            {
                // (With the snow switched off nobody looks again: what is remembered of the world is let go of where it belongs, or a world left later would be held on to.)
                _known = false;
                try { Sandbox.MySandboxGame.Static?.Invoke(() => { if (!_known) LeaveAll(); }, "WeatherSurfaces"); } catch (Exception) { }
            }

            Card card = _card;
            lock (card)
            {
                if (card.Held.Count == 0 && card.Make.Count == 0 && card.Free.Count == 0)
                    return;
                foreach (CarveSkin skin in card.Held)
                {
                    skin.Vertices?.Dispose();
                    skin.Indices?.Dispose();
                    skin.Vertices = skin.Indices = null;
                    skin.Many = 0;
                }

                card.Held.Clear();
                card.Make.Clear();
                card.Free.Clear();
                card.Gone = true;
                // (What was given names them.)
                _set = null;
                Interlocked.Exchange(ref _given, null);
            }
        }

        // The game's thread forgets everything it knows.
        private static void LeaveAll()
        {
            foreach (One one in Ones.Values)
                Unhook(one);
            Ones.Clear();
            Order.Clear();
            ToAsk.Clear();
            foreach (Mould mould in Waiting)
                mould.Job.Cancelled = true;
            if (_working?.Job != null)
                _working.Job.Cancelled = true;
            Waiting.Clear();
            Moulds.Clear();
            _working = null;
            _workedAt = -RestAfter;
            Rest();
            EndSurvey();
            _skinBytes = 0;
            _look = _workedAt = 0;
            _other = true;
            _card = new Card();
            TakesNow(new HashSet<long>());
            Wading = false;
        }

        private static void ResetShapes()
        {
            _known = false;
            LeaveAll();
            Near.Clear();
            Hits.Clear();
            Body.Forget();
            _made = _rays = _sets = 0;
            _worstWorkMs = _lookWorst = 0.0;
        }

        private static string ShapesStatus => _near + " things near, " + _inSnow + " of them may be in the snow, " + (_skinBytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB of undersides"
            + (_working != null || Waiting.Count > 0 || _surveying != null ? " (" + (Waiting.Count + (_working != null ? 1 : 0) + (_surveying != null ? 1 : 0)) + " being made)" : "");

        private static void TestShapes(StringBuilder into)
        {
            string N(double v, string how = "0.000") => v.ToString(how, CultureInfo.InvariantCulture);
            into.AppendLine("shapes: " + ShapesStatus + "; a look takes " + N(_lookMean) + " ms, " + N(_lookWorst) + " at the worst of late; " + _rays + " rays; " + _sets + " sets given in " + _look + " looks; " + _made + " undersides made, the last in " + N(_workMs, "0") + " ms, the longest " + N(_worstWorkMs, "0") + " (" + _lastMade + ")");
            foreach (One one in Order)
            {
                Tell(one.Hull, (one.Grid == null ? one.What.GetType().Name : "grid of " + one.Grid.BlocksCount + (one.Grid.IsStatic ? ", fixed" : "")) + (one.NoRoom ? ", NO ROOM" : "") + (one.Single ? ", one block" : "") + (one.Coming != null ? ", next underside on its way" : ""), one);
                int more = 0;
                foreach (Thing part in one.Parts)
                    if (part.In)
                        Tell(part, "    part " + part.What.GetType().Name, one);
                    else
                        more++;
                if (more > 0)
                    into.AppendLine("      " + more + " moving parts not near the snow");
            }

            void Tell(Thing thing, string name, One one)
            {
                SnowFrame frame = SnowDeep.Now;
                if (frame == null || thing.What.Closed)
                    return;
                double low = Lowest(frame, thing, out _, out _, out _);
                into.AppendLine("  " + name + " " + thing.Id + ", " + N(one.Off, "0") + " m off, " + N(one.Speed, "0.0") + " m/s: " + (!thing.Asked ? "ground not asked for" : !thing.Ground ? "no ground under it" : N(low - thing.High(frame), "0.00") + " m over the ground")
                    + (thing.In ? ", may be in the snow" : "") + ", " + (thing.Body != null ? thing.Body.Many + " bones" : thing.Mould == null ? "no underside" : thing.Mould.Failed ? "NO TRIANGLES (" + thing.Mould.Name + ")" : !thing.Mould.OnCard ? "underside not ready" : thing.Mould.Skin.Many / 3 + " triangles, " + thing.Mould.Name)
                    + (thing.Placed ? ", given" : ""));
            }
        }
    }
}
