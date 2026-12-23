using System;
using System.Collections.Generic;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    // Drops from edges (EdgeDrips.cs): whether the edges found are the true ones of a canopy and of an arch of rock, whether they stay where they are, and how the drops fall.
    internal static unsafe partial class ShelterCheck
    {
        private static void Drips()
        {
            Say("Drips from edges (EdgeDrips.cs):");
            float had = WeatherState.EdgeDrips;
            try
            {
                DripsOfBlocks();
                DripsOfRock();
            }
            finally
            {
                WeatherState.EdgeDrips = had;
                EdgeDrips.Reset();
            }
        }

        private static void DripsOfBlocks()
        {
            // The deck of Left: 60 m a side, a canopy of 20 m on four posts over its middle, three blocks clear, a free wall; and a house with a sloping roof of steps.
            Vector3D camera = BlocksCamera;
            Made deck = New("deck", camera + new Vector3D(0, -6, 0), Vector3.Zero, 2.5, new Vector3I(24, 8, 24), Vector3.Zero);
            deck.Fill(new Vector3I(0, 0, 0), new Vector3I(23, 0, 23));
            deck.Fill(new Vector3I(8, 4, 8), new Vector3I(15, 4, 15));
            foreach (Vector2I post in new[] { new Vector2I(8, 8), new Vector2I(15, 8), new Vector2I(8, 15), new Vector2I(15, 15) })
                deck.Fill(new Vector3I(post.X, 1, post.Y), new Vector3I(post.X, 3, post.Y));
            deck.Fill(new Vector3I(2, 1, 4), new Vector3I(2, 3, 19));
            var blocks = new FallShadow.Blocks { Cells = deck.Cells, X = 24, Y = 8, Z = 24 };
            var falls = new Vector3(3f, -8f, 0f);
            FallShadow.State state = StateOf(new[] { deck }, blocks, camera, falls);
            state.Goes[FallShadow.Straight] = new Vector3(0f, -8f, 0f);
            const double floor = -6.0 + 1.25, under = floor + 7.5;

            var watch = Stopwatch.StartNew();
            List<EdgeDrips.Edge> edges = EdgeDrips.Find(state, null, Vector3.Up, 1f);
            double ms = watch.Elapsed.TotalMilliseconds;
            var places = new EdgeDrips.Places(state);
            int rim = 0, low = 0, wrong = 0;
            var sides = new int[4];
            foreach (EdgeDrips.Edge edge in edges)
            {
                places.Of(edge, out Vector3 at, out _);
                bool onX = Math.Abs(at.X + 11.25) < 0.02 || Math.Abs(at.X - 8.75) < 0.02, onZ = Math.Abs(at.Z + 11.25) < 0.02 || Math.Abs(at.Z - 8.75) < 0.02;
                if (Math.Abs(at.Y - under) < 0.01 && (onX || onZ) && at.X > -11.3 && at.X < 8.8 && at.Z > -11.3 && at.Z < 8.8)
                {
                    rim++;
                    sides[Math.Abs(at.X + 11.25) < 0.02 ? 0 : Math.Abs(at.X - 8.75) < 0.02 ? 1 : Math.Abs(at.Z + 11.25) < 0.02 ? 2 : 3]++;
                }
                else if (Math.Abs(at.Y - (floor - 2.5)) < 0.01 && Math.Max(Math.Abs(at.X + 1.25), Math.Abs(at.Z + 1.25)) > 29.9)
                    low++;
                else
                    wrong++;
            }

            // (Seventy metres of rim: where a post stands under it the water runs on down.)
            Judge(wrong == 0 && rim > 85 && rim < 135 && Math.Min(Math.Min(sides[0], sides[1]), Math.Min(sides[2], sides[3])) > 15, "a canopy open on four sides drips from " + rim + " places along its 70 m of open rim (" + string.Join(", ", sides)
                + " to a side), the deck under it from " + low + " along its own foot, and " + wrong + " are anywhere else; found in " + N(ms) + " ms");

            // Seen from ten metres on, and with the box round the camera cut otherwise: the same places with the same numbers.
            var known = new Dictionary<uint, Vector3D>();
            foreach (EdgeDrips.Edge edge in edges)
                known[edge.Seed] = edge.At;
            FallShadow.State on = StateOf(new[] { deck }, blocks, camera + new Vector3D(10, 1, 5), falls);
            on.Goes[FallShadow.Straight] = state.Goes[FallShadow.Straight];
            int same = 0, moved = 0, came = 0;
            foreach (EdgeDrips.Edge edge in EdgeDrips.Find(on, null, Vector3.Up, 1f))
            {
                if (!known.TryGetValue(edge.Seed, out Vector3D was))
                    came++;
                else if (was == edge.At)
                    same++;
                else
                    moved++;
            }

            Judge(moved == 0 && same > edges.Count * 0.75 && known.Count == edges.Count, "seen from eleven metres on, " + same + " of " + edges.Count + " are the same, " + moved + " have moved and " + came + " have come in with the distance");
            int none = EdgeDrips.Find(state, null, Vector3.Up, 0f).Count, many = EdgeDrips.Find(state, null, Vector3.Up, 4f).Count;
            Judge(none == 0 && many > edges.Count * 3.3 && many < edges.Count * 4.6, "with the setting at 0 there are none, at 4 there are " + many);

            // How long they fall: the way of a drop that is let go at rest and comes to 8 m/s, along a fine sum.
            EdgeDrips.Found found = EdgeDrips.Made(edges, state, falls);
            double height = 0.0, speed = 0.0, truth = 0.0;
            while (height < 7.5)
            {
                speed += (8.0 - speed) / (8.0 / 9.81) * 1e-4;
                height += speed * 1e-4;
                truth += 1e-4;
            }

            float least = 99f, most = 0f;
            for (int n = 0; n < edges.Count; n++)
            {
                places.Of(edges[n], out Vector3 at, out _);
                // (Those of the edge to the lee are blown off no deck: it goes on for twenty metres. Those to windward land under the canopy.)
                if (at.Y < under - 0.1)
                    continue;
                least = Math.Min(least, found.Lands[n]);
                most = Math.Max(most, found.Lands[n]);
            }

            Judge(Math.Abs(least - truth) < 0.1 && Math.Abs(most - truth) < 0.1, "from the canopy to the deck they fall for " + N(least) + " to " + N(most) + " s (worked out apart: " + N(truth) + ")");

            // Followed for ten seconds at a hundred frames a second, all round: none jumps, none is under the deck or over the canopy, and how many there are goes by how wet it is.
            for (int n = 0; n < edges.Count; n++)
                found.Edges[n].Sure = true;
            var told = new List<string>();
            var counts = new List<double>();
            bool good = true;
            foreach (float wet in new[] { 1f, 0.3f, 0.1f, 0.02f })
            {
                EdgeDrips.Put(found, wet, new Vector3(3f, 0f, -8f), 5000.0);
                double sum = 0.0;
                int frames = 0, bad = 0;
                for (int n = 0; n < 1000; n++, frames++)
                {
                    EdgeDrips.Weather(wet, 0f, true, new Vector3(3f, 0f, -8f), 0.01f);
                    sum += All(state);
                    for (int k = 0; k < EdgeDrips.LivesNow; k++)
                    {
                        Vector3 at = EdgeDrips.Lives[k].At;
                        bool inside = Math.Abs(at.X + 1.25) < 29.9 && Math.Abs(at.Z + 1.25) < 29.9;
                        bad += at.Y > under + 0.01 || inside && at.Y < floor - 0.4 && at.Y > floor - 2.4 ? 1 : 0;
                    }
                }

                good &= bad == 0;
                counts.Add(sum / frames);
                told.Add(N(sum / frames, "0") + " at " + N(wet));
            }

            Judge(good && counts[0] > counts[1] * 1.5 && counts[1] > counts[2] * 1.3 && counts[2] > counts[3] * 1.3 && counts[3] > 1.0, "drops in the air at once, by how wet it is (1: the heaviest rain for long): " + string.Join(", ", told) + "; none through the deck");

            // The rain stops.
            EdgeDrips.Put(found, 1f, new Vector3(3f, 0f, -8f), 9000.0);
            told.Clear();
            counts.Clear();
            for (int minute = 0; minute <= 12; minute++)
            {
                double sum = 0.0;
                for (int n = 0; n < 1200; n++)
                {
                    EdgeDrips.Weather(0f, 0f, true, new Vector3(3f, 0f, -8f), 0.05f);
                    if (n % 10 == 0)
                        sum += All(state);
                }

                counts.Add(sum / 120.0);
                told.Add(N(sum / 120.0, "0.#"));
            }

            bool fewer = true;
            for (int n = 1; n < counts.Count; n++)
                fewer &= counts[n] <= counts[n - 1] + 0.5;
            Judge(fewer && counts[0] > 50.0 && counts[3] > 5.0 && counts[12] == 0.0, "when the rain stops they go on, fewer by the minute: " + string.Join(", ", told));

            // One drop by itself: along its way from one frame to the next it goes no faster than it can, and leans with the wind.
            var one = new EdgeDrips.Found { Edges = new[] { found.Edges[0] }, Lands = new[] { 3f } };
            EdgeDrips.Put(one, 1f, new Vector3(3f, 0f, -8f), 100.0);
            places.Of(one.Edges[0], out Vector3 foot, out _);
            EdgeDrips.Fall fall = EdgeDrips.Fall.Of(falls, Vector3.Up);
            Vector3 last = Vector3.Zero, gone = Vector3.Zero;
            float quickest = 0f;
            for (int n = 1; n <= 300; n++)
            {
                gone = fall.Gone(n * 0.01f, Vector3.Zero, out _);
                quickest = Math.Max(quickest, (gone - last).Length() * 100f);
                last = gone;
            }

            Judge(quickest < 8.6f && Math.Abs(gone.X / -gone.Y - 3f / 8f) < 0.01f, "a drop goes no faster than " + N(quickest) + " m/s and leans as the rain does, " + N(gone.X / -gone.Y) + " along for each metre down");

            DripsInGusts(found, state);

            // What it costs the processor, with as many places as there can be.
            EdgeDrips.Found full = EdgeDrips.Made(EdgeDrips.Find(state, null, Vector3.Up, 4f), state, falls);
            for (int n = 0; n < full.Edges.Length; n++)
                full.Edges[n].Sure = true;
            EdgeDrips.Put(found, 1f, new Vector3(3f, 0f, -8f), 20000.0);
            double usual = Each(state);
            EdgeDrips.Put(full, 1f, new Vector3(3f, 0f, -8f), 20000.0);
            double worst = Each(state);
            Say("         a frame of them takes the processor " + N(usual, "0.000") + " ms with " + found.Edges.Length + " places (" + EdgeDrips.LivesNow + " drops with " + full.Edges.Length + " places, the setting at 4: " + N(worst, "0.000") + ")");
        }

        // Looked at all round: two views a half turn apart, each of a little more than half of everything.
        private static int All(FallShadow.State state)
        {
            return EdgeDrips.Drop(state, Vector3.Right, Vector3.Forward, Vector3.Up, Vector3.Right, Vector3.Up, Vector3.Forward, new Vector2(1.2f, 0.7f));
        }

        private static double Each(FallShadow.State state)
        {
            All(state);
            var watch = Stopwatch.StartNew();
            for (int n = 0; n < 400; n++)
            {
                EdgeDrips.Weather(1f, 0f, true, new Vector3(3f, 0f, -8f), 0.016f);
                All(state);
            }

            return watch.Elapsed.TotalMilliseconds / 400.0;
        }

        // The made-up country of Country, from under its arch of rock: a slab from 60 to 140 m east, 40 m to each side, its underside 25 m up.
        private static void DripsOfRock()
        {
            var middle = new Vector3D(-402134.5, 61200.25, 190877.75);
            Vector3 up = Vector3.Normalize(new Vector3(0.3f, 0.8f, -0.2f)), east = Vector3.Normalize(Vector3.Cross(up, new Vector3(0.3f, 0.2f, 0.9f))), north = Vector3.Cross(up, east);
            MatrixD into = MatrixD.Invert(MatrixD.CreateFromYawPitchRoll(0.7, 0.2, 1.1));
            into.Translation = new Vector3D(2048) - Vector3D.TransformNormal(middle, into);
            var grounds = new RainGround[] { new MadeUp(Hills, into, Vector3I.Zero, new Vector3I(4096), middle, east, north, up) };
            var camera = middle + (Vector3D)(east * 80f + up * 8f);
            var maker = new RainTopsMaker();
            var high = new float[RainTops.Side * RainTops.Side];
            for (int goes = 0; goes < 5000 && !maker.Make(RainTopsMaker.Fine, grounds, camera, east, north, up, Vector2.Zero, -RainTops.Side / 2, -RainTops.Side / 2, 0f, 0.005, high); goes++) { }
            var map = new FallShadow.Ground { High = high, Place = 1f, At = camera, East = east, North = north, Up = up, FirstX = -RainTops.Side / 2, FirstY = -RainTops.Side / 2 };
            var lips = new List<RainTops.Lip>();
            var watch = Stopwatch.StartNew();
            int passes = 1;
            for (; passes < 200 && !maker.Lips(grounds, map, 0.005, lips); passes++) { }
            double ms = watch.Elapsed.TotalMilliseconds;

            int good = 0, wrong = 0, floors = 0;
            string told = "";
            double off = 0.0;
            foreach (RainTops.Lip lip in lips)
            {
                Vector3D at = lip.At - middle;
                double e = Vector3D.Dot(at, east), n = Vector3D.Dot(at, north), u = Vector3D.Dot(at, up);
                double side = Math.Min(Math.Min(Math.Abs(e - 60.0), Math.Abs(e - 140.0)), Math.Min(Math.Abs(n - 40.0), Math.Abs(n + 40.0)));
                if (side < 0.8 && Math.Abs(u - 25.0) < 0.6)
                    good++;
                else if (wrong++ < 3)
                    told += " (" + N(e) + " east, " + N(n) + " north, " + N(u) + " up)";
                off += side;
                double ground = 4.0 * Math.Sin(e * 0.03) * Math.Cos(n * 0.025);
                floors += Math.Abs(lip.Floor - (u - ground)) < 1.0 ? 1 : 0;
            }

            // (Within the 46 m that are looked at: the west side but for its pillar, 65 m, and 66 m of each of the other two.)
            Judge(good > 160 && wrong == 0 && floors > good * 0.97, "an arch of rock has " + good + " places along the lower edge of its slab, " + N(off / Math.Max(good, 1)) + " m from the true edge on the mean, and " + wrong
                + " anywhere else" + told + "; how far down the ground is is right for " + floors + "; found in " + N(ms) + " ms, " + passes + " goes");

            // The map made anew from twenty metres on, and so counted from another place: an edge that was known keeps its place.
            var camera2 = camera + (Vector3D)(east * 20.37f + north * 3.61f);
            for (int goes = 0; goes < 5000 && !maker.Make(RainTopsMaker.Fine, grounds, camera2, east, north, up, Vector2.Zero, -RainTops.Side / 2, -RainTops.Side / 2, 0f, 0.005, high = goes == 0 ? new float[high.Length] : high); goes++) { }
            var map2 = new FallShadow.Ground { High = high, Place = 1f, At = camera2, East = east, North = north, Up = up, FirstX = -RainTops.Side / 2, FirstY = -RainTops.Side / 2 };
            var after = new List<RainTops.Lip>();
            for (int goes = 0; goes < 200 && !maker.Lips(grounds, map2, 0.005, after); goes++) { }
            int fresh = after.Count;
            RainTopsMaker.Steady(lips.ToArray(), after);
            var seeds = new HashSet<uint>();
            foreach (RainTops.Lip lip in lips)
                seeds.Add(lip.Seed);
            int kept = 0, could = 0;
            foreach (RainTops.Lip lip in after)
            {
                Vector3D at = lip.At - camera;
                bool seen = Math.Abs(Vector3D.Dot(at, east)) < 44.0 && Math.Abs(Vector3D.Dot(at, north)) < 44.0;
                could += seen ? 1 : 0;
                kept += seen && seeds.Contains(lip.Seed) ? 1 : 0;
            }

            Judge(could > 80 && kept > could * 0.95, "with the map counted from another place, " + kept + " of the " + could + " that were in both keep where they were (" + fresh + " found, " + after.Count + " handed on)");

            var state = new FallShadow.State { Camera = camera, CameraThen = camera };
            state.Goes[FallShadow.Straight] = up * -8f;
            state.Grounds[FallShadow.Straight * 2] = map;
            List<EdgeDrips.Edge> edges = EdgeDrips.Find(state, lips.ToArray(), up, 1f);
            EdgeDrips.Found found = EdgeDrips.Made(edges, state, up * -8f);
            float least = 99f, most = 0f;
            foreach (float lands in found.Lands)
            {
                least = Math.Min(least, lands);
                most = Math.Max(most, lands);
            }

            Judge(edges.Count > 80 && found.OfRock == edges.Count && least > 2.8f && most < 4.8f, edges.Count + " of them drip, and a drop falls for " + N(least) + " to " + N(most) + " s");
        }
    }
}
