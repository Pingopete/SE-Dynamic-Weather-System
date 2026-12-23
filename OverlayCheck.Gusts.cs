using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using SharpDX.DXGI;
using VRageMath;

namespace WeatherSurfaces
{
    // A gust going over a window (GlassGusts.cs), as a moving picture without the game: overlay-check.ps1 -Only glass-gusts -Out <folder> -Hardware -NoGame.
    // The same rain and wind twice, with the slider at 0 and at 1: numbered pictures, thirty to a second, and a table of what fell and blew.
    internal static unsafe partial class OverlayCheck
    {
        private const string GlassGustsOnly = "glass-gusts";

        private static string LookAtGlassGusts(string settings, Overlay overlay, List<IDisposable> held, string folder)
        {
            var said = new StringBuilder();
            Settings.Restore(settings);
            float had = WeatherState.GlassBursts, gusty = Gusts.Strength;
            var view = new View { Surfaces = new Target[6], Lens = 80f };
            for (int n = 0; n < 6; n++)
                view.Surfaces[n] = Keep(held, new Target(_device, Format.R32G32B32A32_Float));
            view.Depth = Keep(held, new Target(_device, Format.R32_Float));
            const float Hard = 0.6f, Wind = 9f, Gusty = 1.2f, Before = 4f, Long = 12f, Warm = 25f;
            MatrixD inverse = MatrixD.Invert(_base);
            Vector3 way = (Vector3)Vector3D.TransformNormal(Vector3D.Normalize(new Vector3D(-0.6, 0.0, 0.8)), _base);
            way = Vector3.Normalize(way - Up * Vector3.Dot(way, Up));
            try
            {
                // Where in the first ten minutes the plainest gust comes: so much more lands just after so little.
                WeatherState.GlassBursts = 1f;
                var look = new WindowCheck.Gusty(Hard, Wind, Gusty, way, Up);
                int best = 0;
                float most = 0f;
                var lands = new List<float>();
                for (int n = 0; n < 600 * 60; n++)
                {
                    look.Step(1f / 60f, Wind);
                    lands.Add(look.Amount * (1f + look.Extra));
                    if (n > (Warm + Before + 3f) * 60f && n > 180 && lands[n] - lands[n - 180] > most && lands[n] < 25f) { most = lands[n] - lands[n - 180]; best = n; }
                }

                int first = best - (int)((Before + 1.5f) * 60f), begin = first - (int)(Warm * 60f);
                said.AppendLine("the gust comes " + N(best / 60.0, "0.0") + " s after the start");
                for (int run = 0; run < 2; run++)
                {
                    WeatherState.GlassBursts = run;
                    var test = new Case { Falls = Hard, Wet = Hard, LandWet = 0.5f };
                    SetWeather(test);
                    MakeRecord(test);
                    Look(view, new Vector3(4.45f, 0.45f, -1.35f), new Vector3(3.75f, 0.42f, -1.2f));
                    DrawScene(view);
                    DropSim.Reset();
                    var rain = new WindowCheck.Gusty(Hard, Wind, Gusty, way, Up);
                    string into = Path.Combine(folder, run == 0 ? "today" : "new");
                    Directory.CreateDirectory(into);
                    var table = new StringBuilder("seconds,sheet,wind,lands\n");
                    int shot = 0;
                    for (int n = 0; n < first + (int)(Long * 60f); n++)
                    {
                        rain.Step(1f / 60f, Wind);
                        if (n < begin) continue;
                        Vector3 gust = GlassGusts.Gust;
                        var input = new DropSim.Inputs
                        {
                            Grid = 102, Camera = view.Eye, Up = Turn(Up, ref inverse), Air = Turn(rain.Air + GlassGusts.Pushes(gust), ref inverse), Seconds = 1f / 60f, Level = rain.Level, Amount = rain.Amount, Burst = rain.Extra,
                            Size = WeatherState.DropSizeNow, Wander = WeatherState.RainWander, Vary = WeatherState.RainVary, Spread = WeatherState.RainSpread, SmallGrip = WeatherState.RainSmallGrip, Jag = WeatherState.RainJag,
                            WipeSeconds = WeatherState.RainFrostSeconds, Fall = Turn(rain.Fall, ref inverse), Lee = WeatherState.RainLee, Even = true, Soaked = 2000f, Slip = 1f / Math.Max(WeatherState.RainFriction, 0.1f),
                        };
                        if (!DropSim.Step(DropSim.Main, _device, ref input))
                            return said.AppendLine("The drop simulation failed: " + Faults.GlassDrops.Message).ToString();
                        if (n < first || (n & 1) != 0) continue;
                        table.AppendLine(N((n - first) / 60.0, "0.000") + "," + N(GlassGusts.Sheet, "0.000") + "," + N(rain.Wind, "0.00") + "," + N(rain.Amount * (1f + rain.Extra), "0.000"));
                        WeatherState.WindDirection = way;
                        WeatherState.WindSpeedNow = rain.Fall.Length() > 0f ? Vector3.Dot(rain.Fall, way) : Wind;
                        WeatherState.GroundFlow = rain.Fall;
                        Shown(DrawOnly(overlay, test, view), Path.Combine(into, (shot++).ToString("0000") + ".jpg"));
                    }

                    File.WriteAllText(Path.Combine(folder, run == 0 ? "today.csv" : "new.csv"), table.ToString());
                    said.AppendLine((run == 0 ? "today: " : "new: ") + shot + " pictures, " + DropSim.DropCount + " drops at the end, " + DropSim.MovingCount + " of them running");
                }

                return said.AppendLine("GLASS GUSTS DRAWN").ToString();
            }
            finally
            {
                WeatherState.GlassBursts = had;
                Gusts.Strength = gusty;
                GlassGusts.Reset();
            }
        }

        private static Vector3 Turn(Vector3 v, ref MatrixD by) => (Vector3)Vector3D.TransformNormal((Vector3D)v, by);

        private static void Shown(byte[] picture, string path)
        {
            using (var whole = new Bitmap(Wide, Tall, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                System.Drawing.Imaging.BitmapData into = whole.LockBits(new System.Drawing.Rectangle(0, 0, Wide, Tall), System.Drawing.Imaging.ImageLockMode.WriteOnly, whole.PixelFormat);
                System.Runtime.InteropServices.Marshal.Copy(picture, 0, into.Scan0, Wide * Tall * 4);
                whole.UnlockBits(into);
                whole.Save(path, System.Drawing.Imaging.ImageFormat.Jpeg);
            }
        }
    }
}
