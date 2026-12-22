using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using VRageMath;

namespace WeatherSurfaces
{
    internal static partial class MoonCheck
    {
        /// <summary>
        /// The far shadow maps while the game leaves them out (RestingMaps.cs), by the game's own code: whenever a map is marked as good, the matrix that goes to the card must be the one its picture was
        /// drawn with, and a map must not be good in one frame and no good in the next while nothing is drawn. (moon-check.ps1 -What rest-off: as the game has it; then this must fail.)
        /// </summary>
        private static void Rest(bool off, Vector3 night, Vector3 moon)
        {
            RestingMaps.TestOff = off ? 1f : 0f;
            OwnersMaps();
            MoonLight.Share = 0f;
            Vector3 sun = Vector3.Normalize(new Vector3(-0.3f, -1f, 0.2f));
            SunIs(sun);
            var counts = _cascades.GetType().GetField("m_cascadeStats", All).GetValue(_cascades);
            var used = counts.GetType().GetFields(All).Where(f => f.FieldType == typeof(uint[]) && f.Name.Contains("PixelCounts")).Select(f => (uint[])f.GetValue(counts)).First();
            var states = (Array)_states.GetValue(_cascades);
            Vector3D camera = new Vector3D(120000, 65800, -30000);
            Matrix lens = Matrix.CreatePerspectiveFieldOfView(1.22f, 16f / 9f, 0.05f, 20000f);
            var drawnBy = new MatrixD[6];
            var drawnAt = new Vector3D[6];
            var known = new bool[6];
            var was = new bool[6];
            double worst = 0;
            int bad = 0, flips = 0, looked = 0, draws = 0, late = 0;
            void Pass(int frames, Func<int, double> pitch, Func<int, Vector3D> place, bool seen, bool judged)
            {
                for (int n = 0; n < 8; n++)
                    used[n] = n < 3 || seen ? 1000000u : 0u;
                for (int f = 0; f < frames; f++)
                {
                    double up = pitch(f) * Math.PI / 180.0;
                    Vector3D at = place(f);
                    Look(at, Matrix.CreateLookAt(Vector3.Zero, new Vector3(0f, (float)Math.Sin(up), -(float)Math.Cos(up)), new Vector3(0f, (float)Math.Cos(up), (float)Math.Sin(up))), lens);
                    Frame(1);
                    uint good = (uint)_valid.GetValue(_cascades);
                    var drawn = new HashSet<int>(((IEnumerable)_queries).Cast<object>().Select(q => (int)q.GetType().GetField("ViewIndex", All).GetValue(q)));
                    for (int k = 4; k < 6; k++)
                    {
                        object info = states.GetValue(k).GetType().GetField("Info", All).GetValue(states.GetValue(k));
                        var whole = (MatrixD)info.GetType().GetProperty("CurrentLocalToProjection", All).GetValue(info);      // (as FillConstantBuffer writes it: from the camera as it is now)
                        if (drawn.Contains(k))
                        {
                            drawnBy[k] = whole;
                            drawnAt[k] = at;
                            known[k] = true;
                            draws += judged ? 1 : 0;
                        }

                        bool is_ = (good & (1u << k)) != 0;
                        if (judged && known[k])
                        {
                            looked++;
                            // A place 600 m up: where it lies in the map by the matrix of now, and by the one the picture was drawn with; metres.
                            Vector3D p = at + new Vector3D(0, 600, 0);
                            double half = 1.0 / Math.Abs(((Matrix)info.GetType().GetField("Projection", All).GetValue(info)).M11);
                            Vector3D here = Vector3D.Transform(p - at, whole), there = Vector3D.Transform(p - drawnAt[k], drawnBy[k]);
                            double gone = Math.Sqrt((here.X - there.X) * (here.X - there.X) + (here.Y - there.Y) * (here.Y - there.Y)) * half;
                            if (is_ && gone > 1.0)
                                bad++;
                            if (is_)
                                worst = Math.Max(worst, gone);
                            if (is_ != was[k] && !drawn.Contains(k))
                                flips++;
                        }

                        was[k] = is_;
                    }
                }
            }

            Vector3D Stands(int f) => camera;
            Pass(60, f => 10, Stands, true, false);
            Pass(120, f => 10 + 0.5 * f, Stands, false, true);
            Pass(400, f => 70, Stands, false, true);
            int turning = draws;
            Judge(bad == 0 && worst < 0.5, "the view turned up to the sky and held there: of " + looked + " looks at a far map none is read by a matrix its picture was not drawn with (" + bad + " are, by up to " + N(worst, "0") + " m)");
            Judge(flips == 0, "and none goes from good to no good or back without having been drawn (" + flips + " do)");
            draws = 0;
            Pass(400, f => 70, Stands, false, true);
            Judge(draws <= 0 && turning <= 24, "nothing is drawn for a view that stands still (" + draws + " far maps in 400 frames), and little for one that turns by 60 degrees (" + turning + " in 120 frames; looking at the ground it is 45)");
            draws = bad = flips = 0;
            worst = 0;
            Pass(600, f => 70, f => camera + new Vector3D(0, 0, -100.0 / 60.0 * f), false, true);
            Judge(bad == 0 && worst < 0.5 && draws < 12, "flying on at 100 m/s for ten seconds: " + bad + " looks by a wrong matrix, " + draws + " far maps drawn");
            // The sun goes on by a degree: the maps are to follow.
            Vector3 moved = Vector3.Normalize(sun + new Vector3(0.0175f, 0f, 0f));
            SunIs(moved);
            draws = bad = 0;
            Pass(200, f => 70, f => camera + new Vector3D(0, 0, -1000), false, true);
            Judge(bad == 0 && draws >= 2 && draws <= 6 && Off(moved) < 0.4, "the sun goes on by a degree: each far map is drawn again (" + draws + " times in all), and looks along it (" + N(Off(moved), "0.00") + " degrees off)");
            // And the ground is seen again.
            draws = 0;
            Pass(40, f => 10, f => camera + new Vector3D(0, 0, -1000), true, true);
            Judge(draws >= 14 && bad == 0, "the ground in view again: the game draws them as ever (" + draws + " in 40 frames)");
            // Turned over to a moon while they rest: all of them are to look along its light before their shadow counts (MoonShadow.FramesToTurn).
            for (int n = 0; n < 8; n++)
                used[n] = n < 3 ? 1000000u : 0u;
            Frame(60);
            SunIs(night);
            MoonLight.Share = 1f;
            Frame(MoonShadow.FramesToTurn);
            Judge(MoonShadow.Holds && Off(-moon) < 0.6, "turned over to a moon while they rest: within " + MoonShadow.FramesToTurn + " frames every map is the moon's (" + N(Off(-moon), "0.00") + " degrees off it)");
            for (int n = 0; n < 8; n++)
                used[n] = 1000000u;
            RestingMaps.TestOff = 0f;
        }
    }
}
