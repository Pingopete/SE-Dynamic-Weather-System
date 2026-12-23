using System;
using VRageMath;

namespace WeatherSurfaces
{
    // Forty seconds of gusty rain on five maps, and a number made of every bit of every drop after it: the same number, the same drops. It asks nothing of GlassGusts.cs, so that a build
    // from before the gusts on glass can be asked the same (window-check.ps1 -What same).
    internal static partial class WindowCheck
    {
        private delegate void Before(ref DropSim.Inputs input, Vector3D at, Vector3 past);

        private static string Drops(Before each)
        {
            DropSim.Reset();
            const float Steady = 9f, Gusty = 1.2f, Second = 1f / 60f;
            Vector3 way = new Vector3(-0.6f, 0f, 0.8f), air = Vector3.Zero, fall = way * Steady - Vector3.Up * 8f;
            var at = new Vector3D(100.0, 40.0, 300.0);
            DropSim.Inputs input = Owner(0.6f, fall);
            input.Wanted = new[] { true, true, true, true, false, true, false, false, false };
            input.Soaked = 2000f;
            for (int i = 0; i < 60 * 40; i++)
            {
                at -= (Vector3D)way * (Steady * Second);
                Vector3 past = way * Math.Max(0.1f * Steady, Steady * (1f + Gusty * Gusts.At(at)));
                air += (past * WeatherState.AirScale - air) * Math.Min(1f, Second / 0.25f);
                fall += (past - Vector3.Up * 8f - fall) * Math.Min(1f, Second / 1.5f);
                input.Air = air;
                input.Fall = fall;
                each?.Invoke(ref input, at, past);
                DropSim.Move(DropSim.Main, ref input);
            }

            ulong sum = 14695981039346656037UL;
            int sits = 0, runs = 0;
            foreach (DropSim.Plane plane in DropSim.Main.Planes)
            {
                if (plane == null) continue;
                for (int i = 0; i < plane.Used; i++) { Bits(ref sum, plane.Sitting[i].X); Bits(ref sum, plane.Sitting[i].Y); Bits(ref sum, plane.Sitting[i].R); Bits(ref sum, plane.Grip[i]); }
                for (int i = 0; i < plane.MovingCount; i++) { Bits(ref sum, plane.Moving[i].X); Bits(ref sum, plane.Moving[i].Y); Bits(ref sum, plane.Moving[i].R); Bits(ref sum, plane.Moving[i].VX); Bits(ref sum, plane.Moving[i].VY); }
                Bits(ref sum, plane.Landing);
                sits += plane.Count;
                runs += plane.MovingCount;
            }

            return sum.ToString("X16") + " (" + sits + " sit, " + runs + " run)";
        }

        private static void Bits(ref ulong sum, float value)
        {
            unchecked { sum = (sum ^ (uint)BitConverter.ToInt32(BitConverter.GetBytes(value), 0)) * 1099511628211UL; }
        }
    }
}
