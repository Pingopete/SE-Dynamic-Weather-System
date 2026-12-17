using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Sandbox.Game.Entities;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRageMath;

namespace WeatherSurfaces
{
    // Where an edge of a block truly is. The shadow knows a block by parts of a quarter of a cell, so an edge found in it is off by up to six tenths of a metre:
    // drops would come out of the air beside a thin roof. So the block's own model is asked, with two lines: one from below up to its underside, and one from outside
    // in, just over that. A few a game update, the nearest first; what was found is kept for as long as that edge is there.
    internal static partial class EdgeDrips
    {
        private const float FaceWithin = 32f;       // metres from the camera
        private const int FacesMost = 20000;
        private static readonly long FaceSlice = Stopwatch.Frequency / 5000;        // a fifth of a thousandth of a second an update

        // By the edge's number: where it is in its grid's metres, and whether the model was met.
        private static readonly Dictionary<uint, KeyValuePair<Vector3D, bool>> Faces = new Dictionary<uint, KeyValuePair<Vector3D, bool>>();
        private static readonly object FaceGate = new object();
        private static readonly List<int> Asking = new List<int>();     // which edges of `_askingOf` are still to be asked for, the nearest last
        private static Found _askingOf;
        private static int _askedNow;
        private static long _askedAt;
        private static MyCubeGrid.MyCubeGridHitInfo _met;

        private static void ForgetFaces()
        {
            lock (FaceGate)
                Faces.Clear();
            Asking.Clear();
            _askingOf = null;
            _askedNow = 0;
        }

        // Puts those that are known into edges just found. From any thread.
        private static void WithFaces(Edge[] edges)
        {
            lock (FaceGate)
            {
                for (int n = 0; n < edges.Length; n++)
                {
                    if (edges[n].Grid == 0 || !Faces.TryGetValue(edges[n].Seed, out KeyValuePair<Vector3D, bool> face))
                        continue;
                    edges[n].At = face.Key;
                    edges[n].Sure = true;
                }
            }
        }

        // The game's thread.
        private static void FaceSome()
        {
            Found found = Volatile.Read(ref _found);
            if (!ReferenceEquals(found, _askingOf))
            {
                _askingOf = found;
                Asking.Clear();
                Order(found);
            }

            long began = Stopwatch.GetTimestamp();
            while (Asking.Count > 0 && Stopwatch.GetTimestamp() - began < FaceSlice)
            {
                Edge edge = found.Edges[Asking[Asking.Count - 1]];
                Asking.RemoveAt(Asking.Count - 1);
                bool met = Face(edge, out Vector3D at);
                lock (FaceGate)
                {
                    if (Faces.Count >= FacesMost)
                        Faces.Clear();
                    Faces[edge.Seed] = new KeyValuePair<Vector3D, bool>(at, met);
                }

                _askedNow++;
            }

            // (Handed over a few times a second, and not one by one: the drawing thread has the list as it is, and it is not to be written in.)
            if (_askedNow == 0 || Asking.Count > 0 && began - _askedAt < Stopwatch.Frequency / 3)
                return;
            _askedNow = 0;
            _askedAt = began;
            var with = new Found { Edges = (Edge[])found.Edges.Clone(), Lands = found.Lands, OfRock = found.OfRock, TookMs = found.TookMs };
            WithFaces(with.Edges);
            if (Interlocked.CompareExchange(ref _found, with, found) == found)
                _askingOf = with;       // (the same edges in the same order: what is still to be asked for stays as it is)
        }

        private static void Order(Found found)
        {
            FallShadow.State state = FallShadow.Said;
            var places = new Places(state);
            var away = new List<KeyValuePair<float, int>>();
            for (int n = 0; n < found.Edges.Length; n++)
            {
                if (!found.Edges[n].Sure && places.Of(found.Edges[n], out Vector3 at, out _) && at.LengthSquared() < FaceWithin * FaceWithin)
                    away.Add(new KeyValuePair<float, int>(at.LengthSquared(), n));
            }

            away.Sort((one, two) => two.Key.CompareTo(one.Key));
            foreach (KeyValuePair<float, int> one in away)
                Asking.Add(one.Value);
        }

        // The very edge, in the grid's own metres; where the model is not met as it was thought to be, the edge as it was found.
        private static bool Face(in Edge edge, out Vector3D at)
        {
            at = edge.At;
            if (!MyEntities.TryGetEntityById(edge.Grid, out MyEntity entity) || !(entity is MyCubeGrid grid) || grid.Closed || grid.MarkedForClose)
                return false;
            MatrixD world = grid.WorldMatrix;
            Vector3 gravity = WeatherState.Up * -1f, down = Vector3.Zero;
            var local = (Vector3)Vector3D.TransformNormal((Vector3D)gravity, MatrixD.Transpose(world.GetOrientation()));
            int axis = Math.Abs(local.X) > Math.Abs(local.Y) ? (Math.Abs(local.X) > Math.Abs(local.Z) ? 0 : 2) : Math.Abs(local.Y) > Math.Abs(local.Z) ? 1 : 2;
            down.SetDim(axis, local.GetDim(axis) > 0f ? 1f : -1f);

            // Up from below, under the middle of the part and then nearer its outer side, as far as the part over it goes.
            for (int go = 0; go < 2; go++)
            {
                Vector3D under = edge.At - (Vector3D)edge.Out * (edge.Part * (go == 0 ? 0.5 : 0.2));
                if (!Meets(grid, world, under + (Vector3D)down * (edge.Part * 0.9), under - (Vector3D)down * (edge.Part * 1.9), out Vector3D foot))
                    continue;

                // In from outside, four centimetres over that.
                Vector3D level = foot - (Vector3D)down * 0.04;
                if (!Meets(grid, world, level + (Vector3D)edge.Out * (edge.Part * 1.4), level, out Vector3D side))
                    continue;
                at = side + (Vector3D)down * 0.04 + (Vector3D)edge.Out * 0.005;
                return true;
            }

            return false;
        }

        // Where a line through a grid, in its own metres, first meets a face of a block.
        private static bool Meets(MyCubeGrid grid, in MatrixD world, Vector3D from, Vector3D to, out Vector3D at)
        {
            var line = new LineD(Vector3D.Transform(from, world), Vector3D.Transform(to, world));
            _met = _met ?? new MyCubeGrid.MyCubeGridHitInfo();
            _met.Reset();
            at = default;
            if (!grid.GetIntersectionWithLine(ref line, ref _met, IntersectionFlags.ALL_TRIANGLES))
                return false;
            at = Vector3D.Transform(_met.Triangle.IntersectionPointInWorldSpace, grid.PositionComp.WorldMatrixNormalizedInv);
            double along = Vector3D.Dot(at - from, Vector3D.Normalize(to - from));
            return along >= -0.01 && along <= Vector3D.Distance(from, to) + 0.01;
        }
    }
}
