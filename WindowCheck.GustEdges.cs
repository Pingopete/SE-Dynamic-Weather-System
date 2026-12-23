using System;
using VRageMath;

namespace WeatherSurfaces
{
    // The edges of the gusts on glass: the slider at nothing, snow, a pause, a start in the middle of a gust, and a ship that goes fast.
    internal static partial class WindowCheck
    {
        private static void GustEdges()
        {
            // To the bit: every drop after forty seconds, with the slider at nothing and the gusts blowing, against the drops with none of it asked for.
            WeatherState.GlassBursts = 0f;
            Gusts.Strength = 1.2f;
            string none = Drops(null), again = Drops(null), off = Drops(Gusted), on;
            WeatherState.GlassBursts = 1f;
            on = Drops(Gusted);
            Judge(none == off && again == none && on != none, "the slider at 0 in a storm of gusts: the same drops to the bit, " + off + "; at 1 others, " + on);

            // Snow and dust bring no rain: nothing more lands. And a pause: nothing changes, however long.
            var rain = new Gusty(0.6f, 9f, 1.2f);
            var sum = new GlassGusts.Sum();
            float most = 0f, held = 0f;
            for (int i = 0; i < 3600; i++)
            {
                rain.Step(1f / 60f, 9f);
                held = GlassGusts.More(ref sum, rain.Fall, GlassGusts.Gust, 1f / 60f, 0.6f);
                most = Math.Max(most, held);
            }

            Vector3 gust = GlassGusts.Gust;
            bool still = true;
            for (int i = 0; i < 600; i++)
            {
                GlassGusts.Step(rain.At, 0f, rain.Intensity, rain.Ripples, Vector3.Zero, Gusts.Speed(1f, Gusts.At(rain.At)));
                still &= GlassGusts.Gust == gust && GlassGusts.More(ref sum, rain.Fall, gust, 0f, 0.6f) == held;
            }

            Judge(still && most > 0.2f, "a pause in the middle of it: neither what lands nor the push changes");
            GlassGusts.Update(rain.At, 1f / 60f, 0f, 0f);
            Judge(GlassGusts.Lands(ref sum, rain.Fall, GlassGusts.Gust, 1f / 60f, 0f) == 0f, "snow or dust alone, or weather that is not the drawn one: nothing more lands");

            // The plugin loaded anew in a gust, or the camera set down elsewhere: no burst out of nothing.
            GlassGusts.Reset();
            GlassGusts.Step(new Vector3D(5e5, 3e5, 1e5), 1f / 60f, 0.6f, 0.6f, Vector3.Zero, 2f);
            sum = default(GlassGusts.Sum);
            float first = GlassGusts.More(ref sum, rain.Fall, GlassGusts.Gust, 1f / 60f, 0.6f);
            Judge(first == 0f && GlassGusts.Pushes(GlassGusts.Gust, Vector3.Zero) == Vector3.Zero, "a start in the middle of a gust: it begins from what blows then");

            // A ship that goes fast, the wind across its way: how far the gusts turn what blows the drops, and how quickly.
            foreach (float[] way in new[] { new[] { 0f, 9f }, new[] { 30f, 9f }, new[] { 100f, 9f }, new[] { 100f, 15f } })
            {
                float widest = 0f, wide = 0f, quick = 0f, quickWas = 0f, last = 0f, lastWas = 0f, strong = 0f;
                rain = new Gusty(0.6f, way[1], 1.2f);
                Vector3 along = Vector3.Cross(rain.Way, Vector3.Up);
                rain.Ship = along * way[0];
                for (int i = 0; i < 60 * 300; i++)
                {
                    rain.At += (Vector3D)rain.Ship / 60.0;
                    rain.Step(1f / 60f, way[1]);
                    if (i < 600) continue;
                    Vector3 pushed = rain.Air + GlassGusts.Pushes(GlassGusts.Gust, rain.Air);
                    float turn = Turned(rain.Air, along), now = Turned(pushed, along);
                    wide = Math.Max(wide, Math.Abs(turn));
                    widest = Math.Max(widest, Math.Abs(now));
                    if (i > 600) { quick = Math.Max(quick, Math.Abs(now - last)); quickWas = Math.Max(quickWas, Math.Abs(turn - lastWas)); }
                    strong = Math.Max(strong, pushed.Length() / Math.Max(rain.Air.Length(), 0.1f));
                    last = now;
                    lastWas = turn;
                }

                string line = "a ship at " + N(way[0]) + " m/s, wind across it " + N(way[1]) + " m/s: the air that blows the drops comes up to " + N(widest, "0.0") + " degrees off its way (before " + N(wide, "0.0") + "), "
                    + N(quick, "0.00") + " degrees in one step at most (before " + N(quickWas, "0.00") + "), and is at most " + N(strong, "0.00") + " times as fast";
                if (way[0] < 50f) Say("      " + line);
                else Judge(widest < wide + 0.5f && quick < quickWas + 0.05f, line);
            }
        }

        private static GlassGusts.Sum _edgeSum;

        private static void Gusted(ref DropSim.Inputs input, Vector3D at, Vector3 past)
        {
            WeatherState.WindDirection = new Vector3(-0.6f, 0f, 0.8f);
            WeatherState.WindSpeedSteady = 9f;
            GlassGusts.Step(at, 1f / 60f, 0.6f, 0.6f, Vector3.Zero, Gusts.Speed(1f, Gusts.At(at)));
            input.Air += GlassGusts.Pushes(GlassGusts.Gust, input.Air);
            input.Burst = GlassGusts.More(ref _edgeSum, past - Vector3.Up * 8f, GlassGusts.Gust, 1f / 60f, 0.6f);
        }

        private static float Turned(Vector3 air, Vector3 along) =>
            air.LengthSquared() < 0.01f ? 0f : (float)(Math.Acos(MathHelper.Clamp(-Vector3.Dot(Vector3.Normalize(air), along), -1f, 1f)) * 180.0 / Math.PI);
    }
}
