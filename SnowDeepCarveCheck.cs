using System;
using System.Collections.Generic;
using System.Globalization;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, carving, outside the game (tools\snow3d-carve-check.ps1): that what its two halves hand each other holds together. The made-up ground is the same on the processor as on the card; things given are
    /// told where they were and where they are, whatever is missed between, over a new frame of measure too; the carved map is read as it was written, and the snow goes down for it. Nothing in the game calls this.
    /// </summary>
    internal static class SnowDeepCarveCheck
    {
        private static bool _right;
        private static Action<string> _say;

        private static void Expect(string what, bool holds, string said = "")
        {
            _say((holds ? "  ok      " : "  FAULT   ") + what + (said.Length > 0 ? ": " + said : ""));
            _right &= holds;
        }

        private static string F(double v, string form = "0.000") => v.ToString(form, CultureInfo.InvariantCulture);

        internal static bool Run(bool hardware, Action<string> say)
        {
            _right = true;
            _say = say;
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                DeviceContext c = device.ImmediateContext;
                SnowFrame frame = SnowDeepCheck.Frame(new Vector3(0f, 0f, 1.7f), 0f, 25f, 1920, 1080);

                // 1. From look to look.
                CarveBody Of(List<CarveBody> all, long id) => all.Find(b => b.Id == id);
                SnowDeepCarve.Reset();
                SnowDeepCarve.Give(SnowDeepCarveStubs.Things(device, frame, 0f));
                List<CarveBody> moved = SnowDeepCarve.Moved(frame);
                Expect("all seven are new, and stand where they are", moved.Count == 7 && moved.TrueForAll(b => b.New && b.Moved == 0f), moved.Count + " things");
                foreach (CarveBody one in moved.ToArray())
                    SnowDeepCarve.Done(one);
                Expect("nothing that has not moved is told again", SnowDeepCarve.Moved(frame).Count == 0);
                // (Two looks that nobody has taken, then one that somebody has: the way is that of all three.)
                SnowDeepCarve.Give(SnowDeepCarveStubs.Things(device, frame, 1f / 60f));
                SnowDeepCarve.Give(SnowDeepCarveStubs.Things(device, frame, 2f / 60f));
                SnowDeepCarve.Give(SnowDeepCarveStubs.Things(device, frame, 3f / 60f));
                moved = SnowDeepCarve.Moved(frame);
                CarveBody hull = Of(moved, 1), wheel = Of(moved, 2), walker = Of(moved, 7);
                Expect("missed looks leave no gap", moved.Count == 7 && Math.Abs(hull.Now.M42 - hull.Then.M42 - 0.4f) < 0.002f && Math.Abs(hull.Moved - 0.4f) < 0.03f, "8 m/s for 3 updates: " + F(hull.Now.M42 - hull.Then.M42) + " m");
                Expect("a wheel stands on the ground, a hull over it", Math.Abs(wheel.Now.M43 - SnowDeepCarveStubs.WheelRadius - SnowDeepCarveStubs.Ground(wheel.Now.M41, wheel.Now.M42)) < 0.01f && wheel.Low.Z <= wheel.Now.M43 - SnowDeepCarveStubs.WheelRadius && hull.Low.Z > SnowDeepCarveStubs.Ground(8f, -7.6f) + 0.2f,
                    "wheel " + F(wheel.Now.M43 - SnowDeepCarveStubs.WheelRadius - SnowDeepCarveStubs.Ground(wheel.Now.M41, wheel.Now.M42)) + " m, hull " + F(hull.Low.Z - SnowDeepCarveStubs.Ground(8f, -7.6f)) + " m over it");
                Expect("bones come in frame metres", walker.Many == 13 && Math.Abs(SnowDeepCarve.BonesNow[walker.First + 12].A.Z - SnowDeepCarveStubs.Ground(0f, 1.07f) - 1.62f) < 0.05f && walker.Moved > 0.05f, "its head " + F(SnowDeepCarve.BonesNow[walker.First + 12].A.Z) + " m up");
                foreach (CarveBody one in moved.ToArray())
                    if (one.Id != 1)
                        SnowDeepCarve.Done(one);
                SnowDeepCarve.Give(SnowDeepCarveStubs.Things(device, frame, 4f / 60f));
                hull = Of(SnowDeepCarve.Moved(frame), 1);
                Expect("one that had no room starts from where it was carved", Math.Abs(hull.Now.M42 - hull.Then.M42 - 4f * 8f / 60f) < 0.002f, F(hull.Now.M42 - hull.Then.M42) + " m");
                // (A new frame of measure: the old place is told by the new axes.)
                var next = new SnowFrame { Number = 2, Eye = Vector3.Zero, Prints = 1f };
                SnowDeep.Lay(next, frame.Planet, frame.Middle, frame.Out(new Vector3(30f, 20f, 0f)));
                CarveBody again = Of(SnowDeepCarve.Moved(next), 1);
                Vector3 there = frame.In(next.Out(new Vector3(again.Then.M41, again.Then.M42, again.Then.M43)));
                Expect("and over a new frame of measure", (there - new Vector3(hull.Then.M41, hull.Then.M42, hull.Then.M43)).Length() < 0.01f && !again.New, "off by " + F((there - new Vector3(hull.Then.M41, hull.Then.M42, hull.Then.M43)).Length(), "0.0000") + " m");

                // 2. The carved map, and the finished heights by it.
                SnowDeepStubs.Depth = 0.9f;
                SnowDeepStubs.Fill(device, c, frame, "gl");
                string sheet = ShaderText.Get("Snow3dSheet.hlsl");
                SnowNumbers told = SnowDeep.Told(frame);
                SnowDeepStubs.Drive(ref told);
                told.Ends = new Vector4(70f, 110f, 32f, 2.4f);
                Expect("without a map nothing is said to be carved", told.SparePrints == Vector4.Zero);
                float[][] whole = SnowDeepCheck.Tops(device, c, frame, told, sheet);
                SnowDeepCarveStubs.Fill(device, c, frame);
                told.SparePrints = SnowDeep.Told(frame).SparePrints;
                Expect("with one it is", told.SparePrints.X == 1f && told.SparePrints.Y == 1f);
                float[][] carved = SnowDeepCheck.Tops(device, c, frame, told, sheet);
                const int n = SnowDeepStubs.TopCells;
                double At(float[][] of, int slice, double x, double y)
                {
                    double t = SnowDeepStubs.Finest * (1 << slice);
                    return of[slice][((int)Math.Floor(x / t) & (n - 1)) + n * ((int)Math.Floor(y / t) & (n - 1))];
                }

                foreach (int slice in new[] { 1, 3, 5 })
                {
                    double y = slice == 1 ? 2.0 : 6.0, ground = SnowDeepCarveStubs.Ground(2.4f, (float)y), rut = At(carved, slice, 2.4, y) - ground, belly = At(carved, slice, 3.3, y) - SnowDeepCarveStubs.Ground(3.3f, (float)y),
                        beside = At(carved, slice, 9.0, -9.0) - At(whole, slice, 9.0, -9.0), stands = At(whole, slice, 3.3, y) - SnowDeepCarveStubs.Ground(3.3f, (float)y);
                    if (slice > 1)
                        Expect("slice " + slice + ": where nothing has been the snow is the same to the bit", beside == 0.0);
                    // (The ground's own edges are evened out under deep snow: a few centimetres.)
                    Expect("slice " + slice + ": the rut goes down, the belly leaves what is under it", rut > -0.12 && rut < 0.14 + 0.04 * slice && belly > 0.18 && belly < 0.52 && stands > 0.6, "rut " + F(rut) + " m, under the belly " + F(belly) + " m, uncarved " + F(stands) + " m");
                }

                double steepest = 0.0, across = 0.0;
                for (double x = 4.3; x < 5.1; x += 0.01)
                {
                    double up = (At(carved, 1, x + 0.01, 2.0) - At(carved, 1, x, 2.0)) / 0.01;
                    if (up > steepest)
                    {
                        steepest = up;
                        across = x;
                    }
                }

                Expect("its wall leans", steepest > 3.0 && steepest < 14.0, F(Math.Atan(steepest) * 180.0 / Math.PI, "0") + " degrees at x = " + F(across, "0.00"));
                Expect("the card is well", device.DeviceRemovedReason.Success);
                SnowDeepStubs.LetGo();
                SnowDeepCarveStubs.LetGo();
                SnowDeepCarve.Reset();
            }

            return _right;
        }
    }
}
