using System;
using System.Collections.Generic;
using System.Linq;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The check of "Bounce light updates" on the PERFORMANCE page (LightLattice.Often.cs; tools\light-check.ps1 -What often): the same sixty to a hundred and twenty frames are gone through with
    // the sky taken every frame and at each of the other steps, and at every frame what some two hundred places get is held against what they got when nothing waited. The first step must
    // take the sky every frame; nothing may show the light of another place or a flash too late; and what is off must not jump.
    internal static partial class LightCheck
    {
        private static void Often(Device device)
        {
            _say("== the light brought up to date every frame, every second, fourth and eighth");
            int had = WeatherState.PerfBounce;
            Vector3D stands = Base == null ? Vector3D.Zero : Base.At(48, 10, 90);
            try
            {
                Build();
                Light(0);
                stands = Base.At(48, 10, 90);
                MatrixD home = Ship.World;
                List<Spot> spots = Spots().Where(s => !s.Where.Contains("ship")).ToList();
                var tales = new List<(string Name, int Frames, double Most, Action<int> Then, Func<int, Vector3D> Camera, Action<int, LightLattice.Told> Tells)>
                {
                    ("standing, the sky a tenth brighter within two seconds", 120, 0.02, n => ScaledSky(device, 1.0 + 0.1 * Math.Min(n / 120.0, 1.0)), n => stands, null),
                    ("walking at 6 m/s", 120, 0.02, null, n => stands + new Vector3D(0.1 * n, 0, 0.02 * n), null),
                    ("flying at 90 m/s", 60, 0.02, null, n => stands + new Vector3D(1.5 * n - 45, 10, 0), null),
                    ("lightning for four frames", 60, 0.04, null, n => stands, (n, told) =>
                    {
                        if (n < 21 || n > 24)
                            return;
                        told.DiscCount = 1;
                        told.Discs[0] = new Vector4(Vector3.Normalize(new Vector3(0.3f, 0.6f, -0.5f)), 0.906f);
                        told.Discs[1] = new Vector4(40f, 45f, 60f, 0f);
                        told.Around = new Vector3(3f, 3f, 4f) * (n - 20);
                    }),
                    ("the ship turning thirty degrees a second", 90, 0.03, n =>
                    {
                        MatrixD at = MatrixD.CreateRotationY(n * 0.5 * Math.PI / 180.0) * home;
                        Ship.Place(at);
                        Ship.Velocity = new Vector3(0f, 0f, 1f);
                    }, n => stands, null),
                    ("a wall taken out of the closed room", 90, 0.5, n =>
                    {
                        if (n == 10)
                            Base.Fill(60, 5, 24, 72, 16, 26, 0, 0);
                    }, n => stands, null),
                };
                foreach (var tale in tales)
                {
                    Vector4[][] true_ = null;
                    for (int step = 0; step <= PerfPage.Bounce.Last; step++)
                    {
                        WeatherState.PerfBounce = step;
                        Build();
                        ScaledSky(device, 1.0);
                        LightLattice.Release();
                        _ground = null;
                        Settle(device, tale.Camera(0));
                        int from = LightLattice.SkyTaken, frames = tale.Frames;
                        var got = new Vector4[frames][];
                        for (int n = 0; n < frames; n++)
                        {
                            tale.Then?.Invoke(n);
                            LightLattice.Told told = Tell(tale.Camera(n));
                            tale.Tells?.Invoke(n, told);
                            LightLattice.Run(device, told);
                            got[n] = Answers(device, tale.Camera(n), spots);
                        }

                        int taken = LightLattice.SkyTaken - from;
                        if (step == 0)
                        {
                            true_ = got;
                            if (taken != frames)
                            {
                                _failed = true;
                                _say("   " + tale.Name + ": AT THE FIRST STEP THE SKY WAS TAKEN IN " + taken + " OF " + frames + " FRAMES");
                            }

                            continue;
                        }

                        double sum = 0.0, most = 0.0, jump = 0.0;
                        int late = 0, where = 0;
                        for (int n = 0; n < frames; n++)
                        {
                            bool off = false;
                            for (int k = 0; k < spots.Count; k++)
                            {
                                double open = Math.Max(Lum(true_[n][2 * k + 1]), 1e-6), e = (Lum(got[n][2 * k]) - Lum(true_[n][2 * k])) / open;
                                sum += Math.Abs(e);
                                if (Math.Abs(e) > most)
                                {
                                    most = Math.Abs(e);
                                    where = n;
                                }

                                off |= Math.Abs(e) > 0.01;
                                if (n > 0)
                                    jump = Math.Max(jump, Math.Abs(e - (Lum(got[n - 1][2 * k]) - Lum(true_[n - 1][2 * k])) / Math.Max(Lum(true_[n - 1][2 * k + 1]), 1e-6)));
                            }

                            late += off ? 1 : 0;
                        }

                        bool wrong = most > tale.Most;
                        _failed |= wrong;
                        _say("   " + tale.Name.PadRight(56) + " every " + (int)PerfPage.Bounce.Values[step] + ": the sky taken in " + taken + " of " + frames + " frames; off by " + F(100.0 * sum / frames / spots.Count, "0.000") + "% of the open sky's light, at the most "
                            + F(100.0 * most, "0.00") + "% (frame " + where + "), over 1% in " + late + " frames; jumps by " + F(100.0 * jump, "0.00") + "% at the most" + (wrong ? "   TOO FAR" : ""));
                    }
                }

                // What it takes of the card, all steps in turns: the mean of whole rounds of eight frames.
                Build();
                ScaledSky(device, 1.0);
                LightLattice.Release();
                _ground = null;
                WeatherState.PerfBounce = 0;
                Settle(device, stands);
                LightLattice.Told all = Tell(stands);
                double[] best = Enumerable.Repeat(1e9, PerfPage.Bounce.Last + 1).ToArray();
                for (int round = 0; round < 12; round++)
                    for (int step = 0; step <= PerfPage.Bounce.Last; step++)
                    {
                        WeatherState.PerfBounce = step;
                        best[step] = Math.Min(best[step], Timed(device, 9, () =>
                        {
                            for (int n = 0; n < 32; n++)
                                LightLattice.Run(device, all);
                        }, null) / 32.0);
                    }

                _say("   a frame of the lattices with nothing to ask, the mean over the frames: " + string.Join(", ", best.Select((v, k) => "every " + (int)PerfPage.Bounce.Values[k] + " " + F(v, "0.000") + " ms")));
            }
            finally
            {
                WeatherState.PerfBounce = had;
                LightLattice.Release();
                _ground = null;
            }
        }

        private static void ScaledSky(Device device, double by)
        {
            SkyTimes = by;
            SendSky(device);
            SkyTimes = 1.0;
        }
    }
}
