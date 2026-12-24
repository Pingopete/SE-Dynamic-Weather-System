using System;
using System.Collections.Generic;
using System.Diagnostics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.Models;
using VRageMath;

namespace WeatherSurfaces
{
    // SHAPES, what a grid is made of: the models of its blocks and the tiles of its armour where they sit, and what on it moves by itself (doors, drills, pistons' tubes). Read on the game's thread, a tenth of
    // a millisecond an update, when a grid comes near the ground and when its blocks have changed; the triangles themselves are the worker's.
    internal static partial class SnowDeepCarve
    {
        private const int BlocksMost = 30000;
        private static One _surveying;
        private static IEnumerator<bool> _survey;
        private static long _until;

        private static void Hook(One one)
        {
            one.Hooked = true;
            // (One that is no longer known here takes itself off: the drawing thread may let everything go, and cannot do it.)
            one.OnBlock = block =>
            {
                if (!Known(one)) Unhook(one);
                else Changes(one);
            };
            one.OnGrids = (a, b) =>
            {
                if (!Known(one)) Unhook(one);
                else Changes(one);
            };
            one.Grid.OnBlockAdded += one.OnBlock;
            one.Grid.OnBlockRemoved += one.OnBlock;
            one.Grid.OnBlockIntegrityChanged += one.OnBlock;
            one.Grid.OnGridSplit += one.OnGrids;
            one.Grid.OnGridMerge += one.OnGrids;
        }

        private static bool Known(One one) => Ones.TryGetValue(one.Hull.Id, out One is_) && ReferenceEquals(is_, one);

        private static void Changes(One one)
        {
            one.Changed = true;
            one.ChangedTick = _look;
        }

        private static void Unhook(One one)
        {
            if (!one.Hooked)
                return;
            one.Hooked = false;
            try { one.Grid.OnBlockAdded -= one.OnBlock; } catch { }
            try { one.Grid.OnBlockRemoved -= one.OnBlock; } catch { }
            try { one.Grid.OnBlockIntegrityChanged -= one.OnBlock; } catch { }
            try { one.Grid.OnGridSplit -= one.OnGrids; } catch { }
            try { one.Grid.OnGridMerge -= one.OnGrids; } catch { }
        }

        private static void EndSurvey()
        {
            _survey?.Dispose();
            _survey = null;
            _surveying = null;
            _partsHad.Clear();
            Array.Clear(_blocks, 0, _blocksMany);
            _blocksMany = 0;
        }

        private static MySlimBlock[] _blocks = new MySlimBlock[0];      // of the grid that is being read
        private static int _blocksMany;

        // Whether it is to be read again. While it goes on changing, as when somebody welds: when it has been quiet for a third of a second, or after two seconds. A large one, whose underside is half a second's
        // work and more: when it has been quiet for three seconds, or after fifteen.
        private static bool Due(One one)
        {
            if (!one.Changed)
                return false;
            if (!one.Looked)
                return true;
            bool large = one.Grid.BlocksCount > 600;
            int quiet = _look - one.ChangedTick, since = _look - one.LookedTick;
            return large ? quiet > 180 && since > 180 || since > 900 : quiet > 20 && since > 30 || since > 120;
        }

        private static void Survey(long until)
        {
            _until = until;
            if (_survey == null)
            {
                One next = null;
                foreach (One one in Order)
                {
                    if (one.Grid == null || one.NoRoom || one.Grid.Closed || one.Grid.MarkedForClose || one.Coming != null)
                        continue;
                    if (!one.Grid.IsStatic)
                    {
                        // Only what comes down to the ground.
                        SnowFrame frame = SnowDeep.Now;
                        if (frame == null || !one.Hull.Asked || !one.Hull.Ground || Lowest(frame, one.Hull, out _, out _, out _) - one.Hull.High(frame) > Ready_)
                            continue;
                        if (!one.Single)
                            Turned(one, frame.Up);
                    }

                    if (Due(one))
                    {
                        next = one;
                        break;
                    }
                }

                if (next == null)
                    return;
                Begin(next);
            }

            GoOn();
        }

        private static void Begin(One one)
        {
            one.Changed = false;
            one.LookedTick = _look;
            _surveying = one;
            _survey = Read(one);
        }

        private static void GoOn()
        {
            try
            {
                if (_survey.MoveNext())
                    return;
                _unread = 0;
            }
            catch (Exception)
            {
                // (A block that went while the list was gone through: its going has been told, and it is read again. Anything else shows by coming again.)
                if (!_surveying.Changed && _surveying.Looked && ++_unread > 20)
                    throw;
                Changes(_surveying);
                _surveying.Looked = true;
            }

            EndSurvey();
        }

        private static int _unread;
        private static readonly Dictionary<long, Thing> _partsHad = new Dictionary<long, Thing>();

        // Which of its sides is down: another once it leans more than 56 degrees from the one its underside was made for.
        private static void Turned(One one, Vector3 up)
        {
            MatrixD at = one.Grid.PositionComp.WorldMatrixRef;
            var down = new Vector3(-Vector3.Dot((Vector3)at.Right, up), -Vector3.Dot((Vector3)at.Up, up), -Vector3.Dot((Vector3)at.Backward, up));
            if (one.Side != Vector3.Zero && Vector3.Dot(one.Side, down) > 0.56f)
                return;
            one.Side = Vector3.DominantAxisProjection(down);
            one.Side.Normalize();
            one.Changed = true;
            one.ChangedTick = _look - 1000;
        }

        private static IEnumerator<bool> Read(One one)
        {
            MyCubeGrid grid = one.Grid;
            bool fixed_ = grid.IsStatic;
            if (grid.BlocksCount == 0 || grid.BlocksCount > BlocksMost)
                yield break;
            HashSet<MySlimBlock> all = grid.GetBlocks();
            int many = all.Count;
            MySlimBlock[] blocks = Bench.Room(ref _blocks, many);
            _blocksMany = many;
            all.CopyTo(blocks);
            var parts = new List<Thing>();
            _partsHad.Clear();
            foreach (Thing had in one.Parts)
                _partsHad[had.Id] = had;
            bool Late() => Stopwatch.GetTimestamp() >= _until;

            // A wheel, the head of a rotor: one block, shared with all of its kind, and it turns.
            if (many == 1 && blocks[0].FatBlock is MyCubeBlock only && !blocks[0].ShowParts)
            {
                if (!fixed_)
                {
                    one.Single = true;
                    OfModel(one.Hull, only);
                    one.Hull.Leaves = only is MyWheel ? 0.06f : 0.04f;
                    if (only is MyAttachableTopBlockBase top && top.Stator?.CubeGrid != null)
                        one.Hull.Whose = top.Stator.CubeGrid.EntityId;
                }

                PartsOf(only, only.EntityId, one, parts);
                Swap(one, parts);
                one.Looked = true;
                yield break;
            }

            if (one.Single)
            {
                // (Something was built on to it.)
                one.Single = false;
                Free(one.Hull.Mould);
                one.Hull.Mould = null;
                one.Hull.What = grid;
                one.Hull.Scale = 1f;
                one.Hull.Whose = one.Hull.Id;
                one.Hull.Leaves = 0.04f;
                _other = true;
            }

            // Which cells are whole cubes of armour: what has them on all six sides is seen from nowhere.
            Vector3I min = grid.Min, dims = grid.Max - grid.Min + 1;
            // (A bit to a cell: a byte to each was 4 MB to clear in one update.)
            if (Late())
                yield return true;
            byte[] full = (long)dims.X * dims.Y * dims.Z <= 4000000 && !fixed_ ? new byte[dims.X * dims.Y * dims.Z / 8 + 1] : null;
            int Full(int at) => full[at >> 3] >> (at & 7) & 1;
            int n = 0;
            if (full != null)
                for (; n < many; n++)
                {
                    MySlimBlock block = blocks[n];
                    if ((n & 63) == 63 && Late())
                        yield return true;
                    if (block.ShowParts && block.BlockDefinition.CubeDefinition?.CubeTopology == MyCubeTopology.Box)
                    {
                        int at = RainStops.Index(block.Min, min, dims);
                        if (at >= 0)
                            full[at >> 3] |= (byte)(1 << (at & 7));
                    }
                }

            bool Shut(Vector3I p)
            {
                if (full == null || p.X <= min.X || p.Y <= min.Y || p.Z <= min.Z || p.X >= min.X + dims.X - 1 || p.Y >= min.Y + dims.Y - 1 || p.Z >= min.Z + dims.Z - 1)
                    return false;
                int at = RainStops.Index(p, min, dims);
                return Full(at - 1) + Full(at + 1) + Full(at - dims.X) + Full(at + dims.X) + Full(at - dims.X * dims.Y) + Full(at + dims.X * dims.Y) == 6;
            }

            SkinModel Of(MyModel model)
            {
                if (!Models.TryGetValue(model, out SkinModel has))
                    Models.Add(model, has = new SkinModel(model));
                return has;
            }

            var pieces = new List<SkinPiece[]>();
            int last = Chunk;
            void Piece(in SkinPiece piece)
            {
                if (last == Chunk)
                {
                    pieces.Add(ChunkOf());
                    last = 0;
                }

                pieces[pieces.Count - 1][last++] = piece;
            }

            long print = 17;
            void Print(MyModel model, in Matrix at) => print = unchecked((print * 1000003 ^ model.UniqueId) * 1000003 ^ at.GetHashCode());
            for (n = 0; n < many; n++)
            {
                if (Late())
                    yield return true;
                MySlimBlock block = blocks[n];
                if (block.FatBlock is MyCubeBlock fat)
                {
                    if (fat.Closed)
                        continue;
                    PartsOf(fat, fat.EntityId, one, parts);
                    if (!fixed_ && fat.Model is MyModel model && !(block.Min == block.Max && Shut(block.Min)))
                    {
                        SkinModel solid = Of(model);
                        Matrix at = fat.PositionComp.LocalMatrixRef;
                        if (solid.Any)
                        {
                            Piece(new SkinPiece { Model = solid, At = at });
                            Print(model, at);
                        }
                    }
                }

                if (fixed_ || !block.ShowParts || Shut(block.Min) || !grid.TryGetCube(block.Min, out MyCube cube) || cube.Parts == null)
                    continue;
                foreach (MyCubePart tile in cube.Parts)
                {
                    if (tile?.Model == null)
                        continue;
                    SkinModel solid = Of(tile.Model);
                    if (!solid.Any)
                        continue;
                    SkinPiece piece = TileOf(solid, tile.InstanceData);
                    Piece(piece);
                    Print(tile.Model, piece.At);
                    if (piece.Dents > 0f)
                        for (int b = 0; b < 9; b++)
                            print = unchecked(print * 1000003 ^ tile.InstanceData[b].GetHashCode());
                }
            }

            Swap(one, parts);
            one.Looked = true;
            if (fixed_ || pieces.Count == 0)
            {
                if (one.Hull.Mould != null)
                {
                    Free(one.Hull.Mould);
                    one.Hull.Mould = null;
                }

                yield break;
            }

            // (Somebody grinding or welding changes the blocks' health, and mostly not their shape.)
            if (one.Hull.Mould != null && !one.Hull.Mould.Failed && one.Hull.Mould.Print == print && one.Hull.Mould.Side == one.Side)
                yield break;
            var mould = new Mould { Print = print, Side = one.Side, Users = 1, Name = grid.DisplayName ?? "a grid" };
            mould.Job = JobFor(null, one.Side, grid.GridSize, one.Off > NearMost ? FarMost : HullMost);
            mould.Job.Read = pieces;
            mould.Job.Last = last;
            one.Coming = mould;
            Waiting.Insert(0, mould);
        }

        // What of a block moves by itself, each with a place of its own.
        private static void PartsOf(MyEntity of, long id, One one, List<Thing> into)
        {
            if (of.Subparts == null || of.Subparts.Count == 0)
                return;
            int n = 0;
            foreach (KeyValuePair<string, MyEntitySubpart> part in of.Subparts)
            {
                n++;
                if (part.Value?.PositionComp == null || into.Count >= PartsMost)
                    continue;
                // (The same number for the same part each time.)
                long its = unchecked((id ^ n) * (long)0x9E3779B97F4A7C15);
                if (_partsHad.TryGetValue(its, out Thing had) && ReferenceEquals(had.What, part.Value))
                    into.Add(had);
                else
                    into.Add(new Thing { What = part.Value, Id = its, Whose = one.Hull.Id, Leaves = 0.04f });
                PartsOf(part.Value, its, one, into);
            }
        }

        private static void Swap(One one, List<Thing> parts)
        {
            var stay = new HashSet<Thing>(parts);
            foreach (Thing had in one.Parts)
                if (!stay.Contains(had))
                {
                    Free(had.Mould);
                    _other = true;
                }

            one.Parts.Clear();
            one.Parts.AddRange(parts);
        }

        /// <summary>
        /// (Outside the game only.) A grid is built on for so many seconds, sixty updates a second by the clock, a block every `each` updates: what each update takes of the game's thread to read it and to hand it to the
        /// worker, which works beside it as in the game. In `took`: milliseconds by the clock, those the processor was at it (`own`: of this thread, so far), and what was done.
        /// </summary>
        internal static void TestBuilt(MyCubeGrid grid, int seconds, int each, Action<int> build, Func<double> own, List<(double, double, string)> took, out int made, out int reads)
        {
            LeaveAll();
            var one = new One { Grid = grid, What = grid, Side = Vector3.Down };
            one.Hull.Leaves = 0.04f;
            int madeThen = _made, blocks = 0;
            reads = 0;
            var clock = Stopwatch.StartNew();
            for (int n = 0; n < seconds * 60; n++)
            {
                while (clock.Elapsed.TotalSeconds < n / 60.0)
                    System.Threading.Thread.Sleep(1);
                if (n > 0 && n % each == 0)
                {
                    build(blocks++);
                    Changes(one);
                }

                int had = GC.CollectionCount(0);
                string did = "";
                double mine = own();
                long started = Stopwatch.GetTimestamp();
                _look++;
                Rest();
                if (_survey == null && one.Coming == null && Due(one))
                {
                    Begin(one);
                    did += " begins";
                    reads++;
                }

                if (_survey != null)
                {
                    _until = started + (long)(0.00012 / Tick);
                    GoOn();
                    did += _survey == null ? " reads to the end" : " reads";
                }

                Mould works = _working;
                Work();
                did += works == _working ? "" : _working != null ? " gives work" : " takes work";
                double by = (Stopwatch.GetTimestamp() - started) * Tick * 1000.0;
                took.Add((by, own() - mine, n + ":" + did + (GC.CollectionCount(0) != had ? " garbage" : "")));
                // (The drawing thread takes what is made, and the next look sets it in the place of the one before.)
                if (one.Coming != null && one.Coming.Job == null && _working != one.Coming && !Waiting.Contains(one.Coming))
                {
                    Free(one.Hull.Mould);
                    one.Hull.Mould = one.Coming;
                    one.Coming = null;
                    lock (_card)
                        _card.Make.Clear();
                }
            }

            _working?.Work?.Wait();
            made = _made - madeThen;
            LeaveAll();
        }

        /// <summary>(Outside the game only.) Reads a grid as it would be read, so many milliseconds at a time, and gives what the worker would get. `worstCleaned`: the longest update of those in which the runtime cleared away garbage meanwhile.</summary>
        internal static SkinJob TestRead(MyCubeGrid grid, double slice, out double all, out double worst, out double worstCleaned, out int slices, out int pieces)
        {
            var one = new One { Grid = grid, What = grid, Side = Vector3.Down };
            all = worst = worstCleaned = 0.0;
            slices = 0;
            IEnumerator<bool> reads = Read(one);
            for (bool more = true; more; slices++)
            {
                int cleaned = GC.CollectionCount(0);
                long started = Stopwatch.GetTimestamp();
                _until = started + (long)(slice / 1000.0 * Stopwatch.Frequency);
                more = reads.MoveNext();
                double took = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
                all += took;
                if (GC.CollectionCount(0) != cleaned)
                    worstCleaned = Math.Max(worstCleaned, took);
                else
                    worst = Math.Max(worst, took);
            }

            Waiting.Clear();
            pieces = (one.Coming.Job.Read.Count - 1) * Chunk + one.Coming.Job.Last;
            return one.Coming.Job;
        }
    }
}
