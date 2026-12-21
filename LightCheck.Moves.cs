using System;
using System.Collections.Generic;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    // The check of the light from all round while things move (tools\light-check.ps1 -What moves, swap): a camera that goes along while the lattices are first asked;
    // a ship that goes from among the nearest grids, comes back, and drives to another place.
    internal static partial class LightCheck
    {
        private static void Moves(Device device)
        {
            Build();
            Light(0);
            SendSky(device);
            LightLattice.Release();
            _ground = null;
            Vector3D camera = Base.At(48, 10, 90);

            // The camera goes along at half a metre a frame for a second while everything is asked for the first time (the land's lattices are clipped at
            // every step), then stands. Every lattice must be begun when all is worked out.
            for (int n = 0; n < 60; n++)
            {
                LightLattice.Run(device, Tell(camera + new Vector3D(0.5 * n, 0.0, 0.0)));
                device.ImmediateContext.Flush();
            }

            int frames = Settle(device, camera + new Vector3D(30.0, 0.0, 0.0));
            string left = LightLattice.Unbegun();
            _say("== a camera going along at 30 m/s while the lattices are first asked, then standing: " + (left.Length == 0 ? "all begun" : "NOT BEGUN: " + left) + " after " + (60 + frames) + " frames");
            if (left.Length != 0)
                _failed = true;
        }

        // ---- a grid that comes among the nearest, goes from them, or drives and comes to rest (tools\light-check.ps1 -What swap) -------------------------------

        // The ship goes from among the grids the lattices are told of, comes back, and drives ten metres along the base. Each time: how many points ask again, against
        // asking everything four times over (what one such change cost before); and once worked out, how far the light is off the truth and off lattices asked from
        // nothing with things as they then are, near where the ship stands or stood and further off.
        private static void Swap(Device device, int paths)
        {
            Build();
            Light(0);
            SendSky(device);
            LightLattice.Release();
            _ground = null;
            Vector3D camera = Base.At(48, 10, 90);
            Settle(device, camera);
            MatrixD home = Ship.World;
            var places = new List<MatrixD> { home };

            Ship.Away = true;
            Changed(device, camera, "the ship is no longer among the nearest grids", paths, places);
            Ship.Away = false;
            Changed(device, camera, "the ship is among the nearest grids again", paths, places);

            // (Two thirds of a second under way at 15 m/s, then at rest there.)
            MatrixD there = home;
            there.Translation += Base.Way(10.0, 0.0, 0.0);
            places.Add(there);
            Changed(device, camera, "the ship has driven 10 m along the base and stands", paths, places, () =>
            {
                Ship.Velocity = (Vector3)Base.Way(15.0, 0.0, 0.0);
                for (int n = 1; n <= 40; n++)
                {
                    MatrixD at = home;
                    at.Translation += Base.Way(10.0 * n / 40.0, 0.0, 0.0);
                    Ship.Place(at);
                    LightLattice.Run(device, Tell(camera));
                    device.ImmediateContext.Flush();
                }

                // (And a second and a half there: after a second it is taken to rest.)
                Ship.Velocity = Vector3.Zero;
                for (int n = 0; n < 90; n++)
                {
                    LightLattice.Run(device, Tell(camera));
                    device.ImmediateContext.Flush();
                }
            }, 2);
            Ship.Place(home);
        }

        // Metres from a place to the ship's box as it lies at `world`.
        private static double FromShip(Vector3D at, MatrixD world)
        {
            Vector3D p = Vector3D.Transform(at, MatrixD.Invert(world)), low = ((Vector3D)Ship.Min - 0.5) * Ship.Size, high = low + (Vector3D)Ship.Dims * Ship.Size;
            return Vector3D.Max(Vector3D.Max(low - p, p - high), Vector3D.Zero).Length();
        }

        // Places on the open ground round where the ship stands or stood, out to 45 m from its box.
        private static void RoundShip(List<Spot> all, List<MatrixD> places)
        {
            var dice = new Random(11);
            Vector3D low = ((Vector3D)Base.Min - 0.5) * Base.Size - 1.0, high = low + (Vector3D)Base.Dims * Base.Size + 2.0;
            for (int n = 0; n < 60; )
            {
                Vector3D at = Vector3D.Transform(new Vector3D(dice.NextDouble() * 130.0 - 55.0, 0.0, dice.NextDouble() * 140.0 - 55.0), places[0]);
                at.Y = 0.0;
                Vector3D inBase = Vector3D.Transform(at, Base.Inv);
                double off = double.MaxValue;
                foreach (MatrixD place in places)
                    off = Math.Min(off, FromShip(at, place));
                if (off > 45.0 || off < 0.5 || inBase.X > low.X && inBase.X < high.X && inBase.Z > low.Z && inBase.Z < high.Z)
                    continue;
                all.Add(new Spot { Where = "ground round the ship", At = at, Normal = new Vector3D(0, 1, 0) });
                n++;
            }
        }

        // After something has come or gone (`does`: what happens first, frame by frame): how many points ask again until all is worked out; and then how far off the
        // truth, against lattices asked from nothing with things as they are now.
        private static void Changed(Device device, Vector3D camera, string what, int paths, List<MatrixD> places, Action does = null, int changes = 1)
        {
            long asked = LightLattice.PointsAsked, own = LightLattice.PointsInUse;
            does?.Invoke();
            int frames = Settle(device, camera);
            asked = LightLattice.PointsAsked - asked;
            // (A grid that is new has all of its own points to ask, in twenty-eight goes: that is not asking again.)
            long whole = 4L * LightLattice.PointsInUse;
            own = Math.Max(LightLattice.PointsInUse - own, 0L) * 28L;
            List<Spot> spots = Spots();
            RoundShip(spots, places);
            Follow(spots.ToArray(), paths);
            double open = Lum(Truth(new Vector3D(-900.0, 0.0, 900.0), new Vector3D(0, 1, 0), 20000));
            Vector4[] has = Answers(device, camera, spots);
            double kept = Compare("== " + what + ": " + (asked / 1000) + " thousand points asked" + (own > 0 ? ", of them at most " + (own / 1000) + " thousand of the new grid's own for the first time" : "") + " (asking all " + (whole / 4000) + " thousand four times over: " + (whole / 1000) + " thousand); worked out after " + frames + " frames",
                spots, has, open, 0.25);
            LightLattice.Release();
            Settle(device, camera);
            Vector4[] anew = Answers(device, camera, spots);
            double fresh = Compare("   the same asked from nothing", spots, anew, open, 0.25);

            // How far what was kept is from what is asked from nothing, in stops, by how far a place is from where the ship stands or stood.
            double floor = open * 0.001;
            var sum = new double[3];
            var most = new double[3];
            var count = new int[3];
            for (int n = 0; n < spots.Count; n++)
            {
                double off = double.MaxValue;
                foreach (MatrixD place in places)
                    off = Math.Min(off, FromShip(spots[n].At, place));
                int k = off <= 12.0 ? 0 : off <= 45.0 ? 1 : 2;
                double e = Math.Abs(Math.Log((Lum(has[n * 2]) + floor) / (Lum(anew[n * 2]) + floor), 2.0));
                sum[k] += e;
                most[k] = Math.Max(most[k], e);
                count[k]++;
            }

            string[] rings = { "within 12 m of the ship's box", "12 to 45 m from it", "further off" };
            for (int k = 0; k < 3; k++)
                _say("   kept against asked from nothing, " + rings[k].PadRight(30) + count[k].ToString().PadLeft(4) + " places: " + F(sum[k] / Math.Max(count[k], 1), "0.000") + " stops apart on average, " + F(most[k], "0.000") + " at most");
            bool near = asked <= changes * whole / 3 + own, right = kept <= fresh + 0.03, far = sum[1] / Math.Max(count[1], 1) <= 0.03 && sum[2] / Math.Max(count[2], 1) <= 0.03;
            _say("   " + (near ? "ok: asked again near it only" : "ASKED FAR TOO MUCH AGAIN (at most a third of everything four times over" + (changes > 1 ? ", for each of the " + changes + " changes" : "") + ")") + "; " + (right ? "ok: as right as asked from nothing" : "FURTHER OFF THE TRUTH THAN ASKED FROM NOTHING (by more than 0.03 stops)")
                + " (" + F(kept, "0.000") + " against " + F(fresh, "0.000") + "); " + (far ? "ok: beyond 12 m as asked from nothing" : "BEYOND 12 M NOT AS ASKED FROM NOTHING (more than 0.03 stops apart on average)"));
            if (!near || !right || !far)
                _failed = true;
        }
    }
}
