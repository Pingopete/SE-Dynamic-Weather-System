using System;
using System.Collections.Generic;
using VRageMath;

namespace WeatherSurfaces
{
    // Lightning in every storm that can be seen: from the ground, from a ship, from any height over the planet.
    //
    // Lightning.cs has the storms within some thirty kilometres, with their thunder; and it makes the fewer flashes in one the further off it is, because the light of two flashes is all that the full
    // drawing holds. Here are the rest: every storm the planet itself does not hide (its cloud top may stand over the edge of the world while its foot is far behind it), each as often as it has lightning.
    // They have no thunder and throw no light on the ground: they are light on cloud alone, a cheap one (CloudDrawFar.cs), and only while one of them is lit.
    internal static partial class Lightning
    {
        /// <summary>One flash for the cheap light on cloud (CloudDrawFar.cs).</summary>
        internal struct FarLight
        {
            public Vector4 At;          // where it is, from the camera; how bright
            public Vector4 To;          // the other end of its channel, from the camera; the number its shape goes by, or under nought if there is none to be seen
            public Vector4 Hue;         // its colour; how far the channel has got (as Fill has it)
            public Vector4 Body;        // its storm: half as wide, and how much of it there is over the flash and under it, metres
        }

        internal const int FarMost = 48;

        /// <summary>How much smaller than the stock planet's this planet's storms are, 1 at the most.</summary>
        internal static float FarSmall => MathHelper.Clamp((float)Resolved.Now.Planet.AirDepthLess, 0.05f, 1f);

        /// <summary>Whether the cheap light is drawn (it goes with the new drawing of the cloud). If not, none are made for it and the two full lights keep all they have.</summary>
        internal static volatile bool FarDrawn;

        // A storm at its fiercest has a flash every second and a quarter at the most, however often lightning is set to come: more than one at a time in the same cloud is a lamp and not lightning.
        // (A big storm on the Earth has one every one to six seconds. A weak one here may have one every four at the most.) And from all that is in view there come at the most so many a second: from orbit half the planet's storms are.
        private const double MostOften = 0.8, MostInView = 24.0;

        private static readonly List<Spot> FarSpots = new List<Spot>(), FarFinding = new List<Spot>();
        private static double _farAll, _farRate, _farClock;
        private static long _farAsked, _farCells;
        private static int _farAt = -1, _farBegun, _farLit;

        /// <summary>For the checks: the time the flashes go by, in ticks of the stopwatch (0: the real one).</summary>
        internal static long TestNow;
        internal static long Clock() => TestNow != 0 ? TestNow : System.Diagnostics.Stopwatch.GetTimestamp();

        /// <summary>For the checks: what the search through the storms cost, ticks in all, and how many rounds and cells it was.</summary>
        internal static long FarTicks, FarRounds, FarLooked;

        // How often a storm flashes that is seen from far off, times a second. One ripe storm by the setting as ever (FlashRate); what a high setting asks for beyond what a storm can do comes to MostOften, softly.
        internal static double FarRate(float setting, float strength, double clockRate)
        {
            double wants = FlashRate(setting, strength, clockRate), most = MostOften * Math.Sqrt(strength);
            return most <= 1e-6 ? 0.0 : most * (1.0 - Math.Exp(-wants / most));
        }

        // How much of a storm's lightning is left to be made here, the rest being made in Lightning.cs: none close by, all of it from the edge of what that asks for.
        private static double FarShare(double far)
        {
            double reach = Resolved.Now.Planet.LightningReach;
            return far >= reach ? 1.0 : Eased(0.25 * reach, 0.5 * reach, far) * (1.0 - Seen(far));
        }

        // How much of its light a flash that has one of the two full lights has from that, by how far off it is: all of it near by, none from the edge of their reach. The cheap light has the rest: so nothing
        // jumps where the one gives way to the other.
        internal static float FullShare(double far)
        {
            if (!FarDrawn || Resolved.Now.LightningFar <= 0.001f)
                return 1f;
            double reach = Resolved.Now.Planet.LightningReach;
            return (float)(1.0 - Eased(0.6 * reach, reach, far));
        }

        // Where a storm that was found up to a second ago is by now. (At a hundred times the usual pace of time it goes some kilometres in that: its flash was in the clear air behind it.)
        private static Spot WhereNow(Spot spot)
        {
            if (spot.Wide <= 0f || spot.Moves == Vector3.Zero || !Sky.StormPlanet(out Vector3D centre, out _))
                return spot;
            double clock;
            using (ConditionsView view = Conditions.Take())
                clock = view.Clock;
            Vector3D from = spot.Ground - centre;
            double off = from.Length(), gone = Math.Min(Math.Max(clock - spot.Clock, 0.0), 600.0);
            if (gone <= 0.0 || off < 1.0)
                return spot;
            Vector3D way = Vector3D.Normalize(from + (Vector3D)spot.Moves * gone);
            spot.Up = (Vector3)way;
            spot.Ground = spot.Cloud = centre + way * off;
            return spot;
        }

        private static double Eased(double from, double to, double v)
        {
            double t = Math.Min(Math.Max((v - from) / (to - from), 0.0), 1.0);
            return t * t * (3.0 - 2.0 * t);
        }

        // Whether anything of a storm shows past the planet: `apart`, the cosine between the ways to it and to the camera from the planet's middle; `away`, how far the camera is from that; `high`, how high
        // the storm stands over the low ground. (A kilometre and a half more: the light of a flash in its top shows on what cloud stands or lies over it.)
        internal static bool OverTheEdge(double apart, double away, double low, double high)
        {
            double camera = Math.Acos(Math.Min(low / Math.Max(away, 1.0), 1.0)), storm = Math.Acos(low / (low + Math.Max(high, 0.0) + 1500.0));
            return apart > Math.Cos(Math.Min(camera + storm, Math.PI));
        }

        // Goes through the cells that can make lightning (CloudInterval.Charged: they are known one by one all over the side of the planet that is in view), so many at each update, a round of them a second.
        private static void FarStorms(Vector3D camera, long now, float setting)
        {
            if (_farAt < 0 && _farAsked != 0 && Seconds(_farAsked, now) < 1.0)
                return;
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            Vector3D centre;
            float low;
            if (!Sky.StormPlanet(out centre, out low))
            {
                FarSpots.Clear();
                _farAll = 0.0;
                _farAt = -1;
                return;
            }

            Vector3D rel = camera - centre;
            double away = rel.Length();
            Vector3 way = away > 1.0 ? (Vector3)(rel / away) : Vector3.Up;
            double clock;
            using (ConditionsView view = Conditions.Take())
            {
                clock = view.Clock;
                _farClock = view.Rate;
                if (!view.Weather)
                {
                    FarSpots.Clear();
                    _farAll = 0.0;
                    _farAt = -1;
                    return;
                }
            }

            float reach = Resolved.Now.LightningReach;
            using (CloudCells.ReadCurrent(out CloudInterval cells))
            {
                if (cells?.Rule == null)
                {
                    FarSpots.Clear();
                    _farAll = 0.0;
                    _farAt = -1;
                    return;
                }

                // (Other cells since the last few: begun again, but not over and over, where there are very many. Then a storm may be found twice or missed, for a second.)
                if (_farAt < 0 || _farCells != cells.Number && _farBegun < 3)
                {
                    _farBegun = _farAt < 0 ? 0 : _farBegun + 1;
                    _farAt = 0;
                    FarFinding.Clear();
                }

                _farCells = cells.Number;
                int large = cells.Charged[2].Count, all = large + cells.Charged[1].Count, until = Math.Min(_farAt + 96, all);
                for (; _farAt < until; _farAt++)
                {
                    int kind = _farAt < large ? 2 : 1, n = cells.Charged[kind][_farAt < large ? _farAt : _farAt - large];
                    // (What is well past the edge of the world whatever its height is not worked out.)
                    if (!OverTheEdge(Vector3.Dot(cells.A.Cells[kind][n].Way, way), away, low, 12000.0 * Resolved.Now.Planet.AirDepth))
                        continue;
                    Cell one = cells.At(kind, n, clock);
                    float strength = MathHelper.Clamp(one.Charge * reach, 0f, 1f);
                    if (one.Charge < CloudInterval.MinimumCharge || strength < 0.02f || !OverTheEdge(Vector3.Dot(one.Way, way), away, low, one.Base + one.Height))
                        continue;
                    Vector3D foot = centre + (Vector3D)one.Way * (low + one.Base);
                    double often = FarShare(Math.Max(Vector3D.Distance(foot, camera) - one.Radius, 0.0)) * FarRate(setting, strength, _farClock);
                    if (often > 0.0)
                        FarFinding.Add(new Spot { Ground = foot, Cloud = foot, Strength = strength, Often = (float)often, Seen = now, Wide = one.Radius, Tall = one.Height, Lean = one.Lean, Up = one.Way, Moves = cells.Moves(kind, n, one), Clock = clock });
                    FarLooked++;
                }

                if (_farAt >= all)
                {
                    FarSpots.Clear();
                    FarSpots.AddRange(FarFinding);
                    _farAll = 0.0;
                    foreach (Spot spot in FarSpots)
                        _farAll += spot.Often;
                    _farAt = -1;
                    _farAsked = now;
                    FarRounds++;
                }
            }

            FarTicks += System.Diagnostics.Stopwatch.GetTimestamp() - began;
        }

        // Whether one of them flashes at this update, and which.
        private static bool FarPick(Vector3D camera, long now, double dt, float setting, out Spot chosen, out Vector3 east, out Vector3 north)
        {
            chosen = default(Spot);
            east = north = Vector3.Zero;
            _farRate = 0.0;
            if (!FarDrawn || Resolved.Now.LightningFar <= 0.001f || WeatherState.Held)
            {
                FarSpots.Clear();
                _farAt = -1;
                return false;
            }

            FarStorms(camera, now, setting);
            if (_farAll <= 0.0)
                return false;
            _farRate = _farAll / (1.0 + _farAll / MostInView);
            if (_farLit >= FarMost - 12 || Rng.NextDouble() >= _farRate * dt)
                return false;
            double pick = Rng.NextDouble() * _farAll;
            foreach (Spot spot in FarSpots)
            {
                chosen = spot;
                pick -= spot.Often;
                if (pick <= 0.0)
                    break;
            }

            // (Which way is east there and not here: they may be a quarter of the planet apart.)
            east = Vector3.Cross(chosen.Up, Math.Abs(chosen.Up.Y) < 0.9f ? Vector3.Up : Vector3.Right);
            east.Normalize();
            north = Vector3.Cross(east, chosen.Up);
            return true;
        }

        // Gives a new flash one of the two full lights, if it is near enough to have any use for it and one is free, or is held by a flash that is plainly less to be seen from here. It keeps it for
        // as long as it lasts: taken by turns as they flickered, two storms would have changed their look with every stroke. (Under the lock.)
        private static void GiveFull(ref Flash flash, Vector3D camera, long now)
        {
            double shows = Shows(flash, camera);
            if (TestNoFull || FullShare(Vector3D.Distance(flash.At, camera)) <= 0f)
                return;
            int held = 0, least = -1;
            double leastShows = double.MaxValue;
            for (int i = 0; i < Flashes.Count; i++)
            {
                if (!Flashes[i].Full || Seconds(Flashes[i].Start, now) >= Flashes[i].Lasts)
                    continue;
                held++;
                double other = Shows(Flashes[i], camera);
                if (other < leastShows)
                {
                    leastShows = other;
                    least = i;
                }
            }

            if (held >= 2)
            {
                if (shows < 1.5 * leastShows)
                    return;
                Flash gives = Flashes[least];
                gives.Full = false;
                Flashes[least] = gives;
            }

            flash.Full = true;
        }

        private static double Shows(in Flash flash, Vector3D camera) => flash.Power * Seen(Vector3D.Distance(flash.At, camera));

        /// <summary>Drawing thread: the flashes lit just now that have the cheap light, whole or in part. Gives how many.</summary>
        internal static int FarFill(Vector3D camera, FarLight[] into)
        {
            Resolved use = Resolved.Now;
            if (use.LightningFar <= 0.001f)
                return 0;
            long now = Clock();
            double reach = use.Planet.LightningReach;
            int count = 0;
            float small = FarSmall;
            lock (Sync)
            {
                foreach (Flash flash in Flashes)
                {
                    double aged = Seconds(flash.Start, now);
                    float bright = Bright(flash, aged) * use.LightningLight;
                    if (bright <= 0.002f || count == into.Length)
                        continue;
                    double far = Vector3D.Distance(flash.At, camera);
                    if (flash.Full)
                        bright *= 1f - FullShare(far);
                    // ("Distant lightning" is for what is far off: near by they are as bright as the two that are lit in full.)
                    bright *= MathHelper.Lerp(1f, use.LightningFar, (float)Eased(0.6 * reach, reach, far));
                    if (bright <= 0.002f)
                        continue;
                    into[count++] = new FarLight
                    {
                        At = new Vector4((Vector3)(flash.At - camera), bright),
                        To = new Vector4((Vector3)(flash.To - camera), flash.Bolt ? flash.Seed : -1f),
                        Hue = new Vector4(Coloured(flash, use.LightningColour), Grown(flash, aged)),
                        Body = new Vector4(Math.Max(flash.Wide, 300f * small), Math.Max(flash.Over, 150f * small), Math.Max(flash.Under, 150f * small), 0f),
                    };
                }
            }

            return count;
        }

        // For the status page.
        private static string FarSays()
        {
            if (Resolved.Now.LightningFar <= 0.001f)
                return " Distant lightning: off.";
            return " Distant: " + FarSpots.Count + " storm" + (FarSpots.Count == 1 ? "" : "s") + " in view, " + _farRate.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " flashes a second.";
        }

        private static void FarStop()
        {
            FarSpots.Clear();
            FarFinding.Clear();
            _farAt = -1;
            _farAsked = 0;
            _farAll = _farRate = 0.0;
        }
    }
}
