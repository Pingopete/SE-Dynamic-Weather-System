using System;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using VRageMath;

namespace WeatherSurfaces
{
    // The maps of rooms, lent to whoever asks how near the open is (RainNear.cs). Read only, the game's thread.
    internal static partial class Scene
    {
        /// <summary>The grid whose map covers a place, as it stands.</summary>
        internal struct NearView
        {
            public MyCubeGrid Grid;
            public byte[] Map;
            public Vector3I Min, Dims;
            public float Cell;          // metres
            public int UpWay;           // which of RainNearSearch.Ways is most nearly up
            public long Flood;
            public bool Changed;        // something on it is no longer as when the map was made
            public bool Shut;           // the place is in a sealed room (or in a block)
            public bool Seat;           // the listener sits closed in on this grid
            public bool Other;          // another grid than at the last look (whoever looks takes this back)

            /// <summary>A place in the world in cells of the map, whole numbers in the middle of a cell.</summary>
            public Vector3 Local(Vector3D world) => (Vector3)Vector3D.Transform(world, Grid.PositionComp.WorldMatrixNormalizedInv) / Cell - (Vector3)Min;
        }

        /// <summary>
        /// The grid that keeps the rain off a place by its map. aboard: the grid whose closed cockpit the listener sits in, if any:
        /// a small one is not asked about itself. False: no map says so.
        /// </summary>
        internal static bool NearAt(Vector3D world, MyCubeGrid aboard, ref NearView view)
        {
            TrackedGrid best = null;
            byte bestIs = 0;
            if (WeatherState.ShelterEnabled)
            {
                foreach (TrackedGrid tracked in Tracked)
                {
                    MyCubeGrid grid = tracked.Grid;
                    if (tracked.Map == null || grid == null || grid.Closed || (ReferenceEquals(grid, aboard) && grid.GridSizeEnum != VRage.Game.MyCubeSize.Large))
                        continue;
                    Vector3I cell = grid.WorldToGridInteger(world) - tracked.MapMin, dims = tracked.MapDims;
                    if (cell.X < 0 || cell.Y < 0 || cell.Z < 0 || cell.X >= dims.X || cell.Y >= dims.Y || cell.Z >= dims.Z)
                        continue;
                    byte is_ = tracked.Map[cell.X + dims.X * (cell.Y + dims.Y * cell.Z)];
                    // (A closed room before a mere roof: a ship's cabin in a hangar. Of two alike the nearer grid, which comes first.)
                    if (is_ > bestIs && ShelterFlood.KeepsOut(is_))
                    {
                        best = tracked;
                        bestIs = is_;
                    }
                }
            }
            if (best == null)
            {
                view.Other |= view.Grid != null;
                view.Grid = null;
                view.Map = null;
                return false;
            }

            view.Other |= !ReferenceEquals(view.Grid, best.Grid);
            view.Grid = best.Grid;
            view.Map = best.Map;
            view.Min = best.MapMin;
            view.Dims = best.MapDims;
            view.Cell = best.Grid.GridSize;
            view.Flood = best.LastFlood;
            view.Changed = best.Changed;
            view.Shut = bestIs == ShelterFlood.Sealed;
            view.Seat = ReferenceEquals(best.Grid, aboard);
            Vector3 up = (Vector3)Vector3D.TransformNormal((Vector3D)WeatherState.Up, best.Grid.PositionComp.WorldMatrixNormalizedInv);
            float ax = Math.Abs(up.X), ay = Math.Abs(up.Y), az = Math.Abs(up.Z);
            view.UpWay = ax >= ay && ax >= az ? (up.X > 0f ? 0 : 1) : ay >= az ? (up.Y > 0f ? 2 : 3) : up.Z > 0f ? 4 : 5;
            return true;
        }

        /// <summary>Which of the six sides of a cell the block that stands in it closes to the air, a bit for each of RainNearSearch.Ways: with the same bit of the neighbour's, what IsBlocked says of the two.</summary>
        internal static byte NearWalls(MyCubeGrid grid, Vector3I cell)
        {
            MySlimBlock block = grid.GetCubeBlock(cell);
            if (block == null)
                return 0;
            int walls = 0;
            for (int way = 0; way < 6; way++)
            {
                Vector3I step = RainNearSearch.Ways[way];
                try
                {
                    bool shut = ReferenceEquals(grid.GetCubeBlock(cell + step), block)
                        ? AirtightByDefinition(block) == true
                        : MyGridGasSystem.IsAirtightBlock(block, cell, new Vector3(step.X, step.Y, step.Z));
                    if (shut)
                        walls |= 1 << way;
                }
                catch
                {
                    // (As IsBlocked has it: a block the game's tables do not cover is open.)
                }
            }
            return (byte)walls;
        }
    }
}
