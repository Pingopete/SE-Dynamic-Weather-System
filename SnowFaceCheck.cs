using System;
using System.Globalization;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // tools\snow-face-check.ps1 -What record: one cell of the ground record led through made-up weather, by the very rules of the pass (DeepCell, WorkCell). No card, no game.
    internal static partial class GroundRecord
    {
        // `towards`: degrees, 0 north, 90 east; `step`: seconds of the planet's between passes.
        private static void Go(Depths deep, float hours, float wind, float towards, float snow, float rain, float warmth, float step = 600f, bool own = false)
        {
            float a = MathHelper.ToRadians(towards);
            var blows = new Vector2(wind * (float)Math.Sin(a), wind * (float)Math.Cos(a));
            var here = new Weather { Rain = rain, Snow = snow, Warmth = warmth };
            var by = new Paces { Planet = step, Player = 4f, BuildRain = 600f, BuildSnow = 600f, BuildDust = 600f };
            for (int n = (int)Math.Round(hours * 3600f / step); n > 0; n--)
            {
                float laid = DeepCell(deep, 0, here, 0f, 1f, 0f, 0f, default, 0f, false, by);
                WorkCell(deep, 0, here, 0f, laid, blows, warmth, own, by);
            }
        }

        /// <summary>What a made-up weather leaves, for the pictures ($env:WS_SNOW_WEATHER): xy = Work, z = Thaw, w = how fresh. 1 calm fall; 2 then an hour at 12 m/s and a calm day; 3 new snow on that; 4 a thaw and a day of frost in its place; 5 half a day at 17 m/s.</summary>
        internal static Vector4 Weathered(int which, float towards)
        {
            var deep = new Depths(1);
            Go(deep, 12f, 2.5f, towards, 0.35f, 0f, -6f);
            if (which == 5)
                Go(deep, 12f, 17f, towards, 0f, 0f, -10f);
            else if (which >= 2)
            {
                Go(deep, 1f, 12f, towards, 0f, 0f, -6f);
                Go(deep, 24f, 2f, towards, 0f, 0f, -6f);
            }

            if (which == 3)
                Go(deep, 4f, 2f, towards, 0.5f, 0f, -6f);
            if (which == 4)
            {
                Go(deep, 10f, 3f, towards, 0f, 0f, 3f);
                Go(deep, 24f, 4f, towards, 0f, 0f, -8f);
            }

            return new Vector4(deep.WorkE[0], deep.WorkN[0], deep.Thaw[0], Fresh(deep.Pack[0]));
        }

        internal static bool CheckWorked(Action<string> say)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            bool right = true;
            void Expect(string what, bool holds)
            {
                say((holds ? "  ok      " : "  FAULT   ") + what);
                right &= holds;
            }

            Depths Lying(float metres, float pack = 180f) { var deep = new Depths(1); deep.Water[0] = deep.High[0] = metres * pack; deep.Pack[0] = pack; return deep; }
            Depths Copy(Depths of) { var deep = new Depths(1); for (int k = 0; k < 3; k++) { deep.All[k][0] = of.All[k][0]; deep.Face[k][0] = of.Face[k][0]; } return deep; }
            float Much(Depths deep) => (float)Math.Sqrt(deep.WorkE[0] * deep.WorkE[0] + deep.WorkN[0] * deep.WorkN[0]);
            float Towards(Depths deep) => (MathHelper.ToDegrees((float)Math.Atan2(deep.WorkE[0], deep.WorkN[0])) + 360f) % 360f;
            string Is(Depths deep) => "worked " + Much(deep).ToString("0.00", c) + " towards " + Towards(deep).ToString("0", c) + ", thawed " + deep.Thaw[0].ToString("0.00", c) + ", " + (deep.Pack[0] > 0f ? 100f * deep.Water[0] / deep.Pack[0] : 0f).ToString("0.0", c) + " cm";

            var calm = new Depths(1);
            Go(calm, 12f, 2.5f, 90f, 0.35f, 0f, -6f);
            Expect("calm fall, 12 h at 2.5 m/s, -6 degrees: " + Is(calm), Much(calm) < 0.001f && calm.Thaw[0] < 0.001f && calm.Water[0] > 5f);

            Depths blown = Copy(calm);
            Go(blown, 1f, 12f, 90f, 0f, 0f, -6f);
            float hour = Much(blown);
            Expect("then an hour at 12 m/s: " + Is(blown), hour > 0.2f && hour < 0.8f && Math.Abs(Towards(blown) - 90f) < 1f);
            Go(blown, 24f, 2f, 200f, 0f, 0f, -6f);
            Expect("then a calm day: " + Is(blown), Math.Abs(Much(blown) - hour) < 0.001f);

            Depths fine = Copy(calm);
            Go(fine, 1f, 12f, 90f, 0f, 0f, -6f, 60f);
            Expect("the same hour in passes of a minute: " + Is(fine), Math.Abs(Much(fine) - hour) < 0.03f);

            Depths storm = Copy(calm);
            Go(storm, 12f, 17f, 90f, 0f, 0f, -10f);
            Expect("instead 12 h at 17 m/s: " + Is(storm), Much(storm) > 0.8f);
            Depths other = Copy(storm);
            Go(other, 3f, 7f, 90f, 0f, 0f, -10f);
            Expect("after that a weaker wind the same way leaves it: " + Is(other), Much(other) > Much(storm) - 0.01f);
            Go(other, 12f, 17f, 180f, 0f, 0f, -10f);
            Expect("and as strong a one from the side turns it: " + Is(other), Math.Abs(Towards(other) - 180f) < 15f && Much(other) > 0.6f);

            Depths buried = Copy(blown);
            float before = buried.Water[0];
            Go(buried, 4f, 2f, 90f, 0.5f, 0f, -6f);
            Expect("new snow on the hour's work, 4 h: " + Is(buried) + " (" + ((buried.Water[0] - before) / 1f).ToString("0.0", c) + " mm of water more)", Much(buried) < 0.5f * hour);

            Depths thawed = Copy(blown);
            Go(thawed, 10f, 3f, 90f, 0f, 0f, 3f);
            Expect("instead 10 h at +3 degrees: " + Is(thawed), Much(thawed) < 0.3f * hour && thawed.Thaw[0] > 0.8f);
            float round = thawed.Thaw[0];
            Go(thawed, 24f, 9f, 90f, 0f, 0f, -8f);
            Expect("then a day of frost at 9 m/s, a crust: " + Is(thawed), Math.Abs(thawed.Thaw[0] - round) < 0.01f && Much(thawed) < 0.15f);

            var own = new Depths(1);
            Go(own, 6f, 13f, 45f, 0f, 0f, -15f, 600f, true);
            Expect("the planet's own snow with none on record, 6 h at 13 m/s: " + Is(own), Much(own) > 0.3f);
            var bare = new Depths(1);
            Go(bare, 6f, 13f, 45f, 0f, 0f, -15f);
            Expect("bare ground: " + Is(bare), Much(bare) == 0f);

            // Kept with the world.
            var store = new Store { Key = 7, Radius = 60000f, Begun = true, Deep = new Depths(Cells), Worked = WorkedBefore.Fallen };
            store.Deep.Water[5] = store.Deep.High[5] = 40f;
            store.Deep.Pack[5] = 150f;
            store.Deep.WorkE[5] = -0.4f;
            store.Deep.WorkN[5] = 0.3f;
            store.Deep.Thaw[5] = 0.2f;
            byte[] packed = Pack(store, 0.0, 0.0);
            Store again = Unpack(packed, 0.0, 0.0, out string why);
            Expect("saved and taken up again" + (why == null ? "" : ": " + why), again?.Deep != null && again.Deep.WorkE[5] == -0.4f && again.Deep.WorkN[5] == 0.3f && again.Deep.Thaw[5] == 0.2f && again.Deep.Water[5] == 40f);
            // (A world from before has no such block; one of another name is passed over, which comes to the same, and is what an older plugin does with this one.)
            byte[] name = Encoding.UTF8.GetBytes("\u0006worked");
            int found = -1;
            for (int n = 0; n + name.Length < packed.Length && found < 0; n++)
            {
                int k = 0;
                while (k < name.Length && packed[n + k] == name[k]) k++;
                if (k == name.Length) found = n;
            }

            if (found >= 0) packed[found + 6] = (byte)'x';
            again = Unpack(packed, 0.0, 0.0, out why);
            Expect("a world without it: the depth is there and the surface even", found >= 0 && again?.Deep != null && again.Deep.Water[5] == 40f && again.Deep.WorkE[5] == 0f && again.Deep.Thaw[5] == 0f);

            // What it costs the record's thread.
            var many = new Depths(Cells);
            for (int n = 0; n < Cells; n++) { many.Water[n] = many.High[n] = 40f; many.Pack[n] = 150f; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var pass = new Paces { Planet = 60f, Player = 4f };
            for (int n = 0; n < Cells; n++) WorkCell(many, n, new Weather { Warmth = -5f }, 0f, 0f, new Vector2(9f, 4f), -5f, false, pass);
            say("  time    the rule on all " + Cells + " cells of the planet with wind on each: " + clock.Elapsed.TotalMilliseconds.ToString("0.0", c) + " ms of one thread (every eighth pass; the wind's own reading not in it; the processor is shared with others just now)");
            return right;
        }
    }
}
