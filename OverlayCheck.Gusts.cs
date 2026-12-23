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
    // -Only glass-gusts-time -Hardware: no pictures, but what a step of the drops takes through the same gust, on the card and on the processor (the card alone: card.ps1 without WS_CARD_SHARE).
    internal static unsafe partial class OverlayCheck
    {
        private const string GlassGustsOnly = "glass-gusts", GlassGustsTime = "glass-gusts-time", GlassGustsSmall = "glass-gusts-small";
        private static bool _glassSmall;       // (-Only glass-gusts-small: both with the gusts on the glass, the first without the smallest size of them and the second with it)

        private static string LookAtGlassGusts(string settings, Overlay overlay, List<IDisposable> held, string folder)
        {
            var said = new StringBuilder();
            Settings.Restore(settings);
            float had = WeatherState.GlassBursts, gusty = Gusts.Strength;
            var view = new View { Surfaces = new Target[6], Lens = 46f };
            for (int n = 0; n < 6; n++)
                view.Surfaces[n] = Keep(held, new Target(_device, Format.R32G32B32A32_Float));
            view.Depth = Keep(held, new Target(_device, Format.R32_Float));
            const float Hard = 0.6f, Wind = 9f, Gusty = 1.2f, Before = 4f, Long = 12f, Warm = 25f;
            MatrixD inverse = MatrixD.Invert(_base);
            Vector3 way = (Vector3)Vector3D.TransformNormal(Vector3D.Normalize(new Vector3D(0.7, 0.0, 0.7)), _base);         // (onto the outer face of the window of the room, which looks along -X)
            way = Vector3.Normalize(way - Up * Vector3.Dot(way, Up));
            try
            {
                // Where in the first ten minutes the plainest gust comes: so much more lands just after so little.
                WeatherState.GlassBursts = 1f;
                var look = new WindowCheck.Gusty(Hard, Wind, Gusty, way, Up) { Small = _glassSmall ? 1f : 0f };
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
                const int Rounds = 3;
                int steps = (int)(Long * 60f);
                var card = new[] { new double[steps], new double[steps] };
                var here = new[] { new double[steps], new double[steps] };
                for (int go = 0; go < (folder == null ? 2 * Rounds : 2); go++)
                {
                    int run = go & 1;
                    WeatherState.GlassBursts = _glassSmall ? 1f : run;
                    Gusts.PutSmall(Vector3D.Zero, Vector3.Zero, Vector3.Up, 0.0, 0f);
                    var test = new Case { Falls = Hard, Wet = Hard, LandWet = 0.5f };
                    SetWeather(test);
                    MakeRecord(test);
                    Look(view, new Vector3(4.35f, 0.45f, -1.35f), new Vector3(3.75f, 0.46f, -1.75f));
                    DrawScene(view);
                    _rainEye = view.Eye;
                    DropSim.Reset();
                    var rain = new WindowCheck.Gusty(Hard, Wind, Gusty, way, Up) { Small = _glassSmall ? run : 0f };
                    string into = folder == null ? null : Path.Combine(folder, run == 0 ? "today" : "new");
                    if (into != null) Directory.CreateDirectory(into);
                    var table = new StringBuilder("seconds,sheet,wind,lands\n");
                    int shot = 0;
                    for (int n = 0; n < first + (int)(Long * 60f); n++)
                    {
                        rain.Step(1f / 60f, Wind);
                        if (n < begin) continue;
                        Vector3 gust = GlassGusts.Gust;
                        var input = new DropSim.Inputs
                        {
                            Grid = 102, Camera = view.Eye, Up = Turn(Up, ref inverse), Air = Turn(rain.Air + GlassGusts.Pushes(gust, rain.Air), ref inverse), Seconds = 1f / 60f, Level = rain.Level, Amount = rain.Amount, Burst = rain.Extra,
                            Size = WeatherState.DropSizeNow, Wander = WeatherState.RainWander, Vary = WeatherState.RainVary, Spread = WeatherState.RainSpread, SmallGrip = WeatherState.RainSmallGrip, Jag = WeatherState.RainJag,
                            WipeSeconds = WeatherState.RainFrostSeconds, Fall = Turn(rain.Fall, ref inverse), Lee = WeatherState.RainLee, Even = true, Soaked = 2000f, Slip = 1f / Math.Max(WeatherState.RainFriction, 0.1f),
                        };
                        if (folder == null)
                        {
                            input.Wanted = new[] { true, true, true, true, false, true, false, false, false };
                            double ms = 0;
                            double spent = Clock(1, () =>
                            {
                                var watch = System.Diagnostics.Stopwatch.StartNew();
                                DropSim.Step(DropSim.Main, _device, ref input);
                                ms = watch.Elapsed.TotalMilliseconds;
                            });
                            if (n < first) continue;
                            if (double.IsNaN(spent)) spent = 1e3;
                            card[run][n - first] = go < 2 ? spent : Math.Min(card[run][n - first], spent);
                            here[run][n - first] = go < 2 ? ms : Math.Min(here[run][n - first], ms);
                            continue;
                        }

                        if (!DropSim.Step(DropSim.Main, _device, ref input))
                            return said.AppendLine("The drop simulation failed: " + Faults.GlassDrops.Message).ToString();
                        if (n < first || (n & 1) != 0) continue;
                        table.AppendLine(N((n - first) / 60.0, "0.000") + "," + N(GlassGusts.Sheet, "0.000") + "," + N(rain.Wind, "0.00") + "," + N(rain.Amount * (1f + rain.Extra), "0.000"));
                        WeatherState.WindDirection = way;
                        WeatherState.WindSpeedNow = rain.Fall.Length() > 0f ? Vector3.Dot(rain.Fall, way) : Wind;
                        WeatherState.GroundFlow = rain.Fall;
                        Shown(DrawOnly(overlay, test, view), Path.Combine(into, (shot++).ToString("0000") + ".jpg"));
                    }

                    if (folder == null) continue;
                    File.WriteAllText(Path.Combine(folder, run == 0 ? "today.csv" : "new.csv"), table.ToString());
                    said.AppendLine((run == 0 ? "today: " : "new: ") + shot + " pictures, " + DropSim.DropCount + " drops at the end, " + DropSim.MovingCount + " of them running");
                }

                if (folder == null)
                    foreach (bool gpu in new[] { true, false })
                        for (int run = 0; run < 2; run++)
                        {
                            double[] took = (gpu ? card : here)[run];
                            double mean = 0;
                            foreach (double ms in took) mean += ms / steps;
                            Array.Sort(took);
                            said.AppendLine((gpu ? "the card, " : "the processor, ") + (run == 0 ? "as before " : "with gusts") + ": a step (five maps) " + N(mean, "0.000") + " ms in the mean, the middle " + N(took[steps / 2], "0.000") + ", one in a hundred over " + N(took[steps * 99 / 100], "0.000") + ", the longest " + N(took[steps - 1], "0.000"));
                        }

                return said.AppendLine("GLASS GUSTS DRAWN").ToString();
            }
            finally
            {
                WeatherState.GlassBursts = had;
                Gusts.Strength = gusty;
                Gusts.PutSmall(Vector3D.Zero, Vector3.Zero, Vector3.Up, 0.0, 0f);
                _rainEye = null;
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
