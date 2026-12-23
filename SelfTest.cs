using System;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Checks of the sealed-room logic that need no game: run by tools/check.ps1.
    /// </summary>
    internal static class SelfTest
    {
        public static bool Run(out string report)
        {
            var sb = new StringBuilder();
            bool ok = true;

            ok &= Check(sb, "closed box: inside and walls sealed, outside open", ClosedBox());
            ok &= Check(sb, "box with one wall block missing: nothing inside stays sealed", OpenBox());
            ok &= Check(sb, "sliced flood gives the same map as an unsliced one", SlicedMatchesWhole());
            ok &= Check(sb, "ground: the planet's snow is told by its name, and ice, salt and pale rock are not taken for it", SnowByName());
            ok &= Check(sb, "ground: the game's table of ground materials takes that number, and nothing else of it changes", SnowGround.Test());
            ok &= Check(sb, "position-to-cell rows land on the right cell", RowsHitRightCell());
            ok &= Check(sb, "build-up: the side facing the flow fills, then drains after turning away", TurningObject());
            ok &= Check(sb, "build-up: still air fills only the top; wind adds the windward side", FlowDirections());
            ok &= Check(sb, "build-up: where there is only rain, the wet goes as it did when it was the only amount kept", OnlyRain());
            ok &= Check(sb, "build-up: snow stays snow when it turns to rain, and the rain washes it off", RainOnSnow());
            ok &= Check(sb, "build-up: melting snow leaves things wet, snow in the cold does not, and a long time away leaves them dry", Thaw());
            ok &= Check(sb, "build-up: snow on a thing goes sooner than on the ground when it is warm, stays in hard frost, and melts within minutes in a sealed room", ThingsGo());
            ok &= Check(sb, "build-up: near freezing some rain and some snow fall, by the ground's own rule, unless the material is picked by hand", Mix());
            ok &= Check(sb, "object table is written where the shader reads it", TableLayout());
            ok &= Check(sb, "glass grain and mist follow the drop supply and dry after rain", GlassSupply());

            report = sb.ToString();
            return ok;
        }

        private static string GlassSupply()
        {
            foreach (int hz in new[] { 15, 60, 144 })
            {
                float full = 0f, little = 0f, drying = 1f, step = 1f / hz;
                for (int i = 0; i < 10 * hz; i++)
                {
                    full = DropSim.GlassSupplyAfter(full, step, 1f, 15f, 10f);
                    little = DropSim.GlassSupplyAfter(little, step, 1f, 1.5f, 10f);
                    drying = DropSim.GlassSupplyAfter(drying, step, 1f, 0f, 10f);
                }
                if (Math.Abs(full - 0.95f) > 0.003f || Math.Abs(little - full / 10f) > 1e-5f)
                    return "inconsistent buildup at " + hz + " Hz";
                if (drying >= 0.04f || drying <= 0f || DropSim.GlassSupplyAfter(0f, step, 0f, 20f, 10f) != 0f)
                    return "residual supply with no rain or no drops at " + hz + " Hz";
            }
            return null;
        }

        private static bool Check(StringBuilder sb, string name, string failure)
        {
            sb.AppendLine("  " + (failure == null ? "ok     " : "FAILED ") + name + (failure == null ? "" : ": " + failure));
            return failure == null;
        }

        // A 5x5x5 shell of solid blocks (cells 2..6) around a 3x3x3 room, in an 11x11x11 box whose low corner is at -1.
        private static readonly Vector3I BoxMin = new Vector3I(-1, -1, -1);
        private static readonly Vector3I BoxDims = new Vector3I(11, 11, 11);

        private static bool IsShell(Vector3I c, Vector3I? hole)
        {
            if (hole.HasValue && c == hole.Value)
                return false;

            bool inOuter = c.X >= 2 && c.X <= 6 && c.Y >= 2 && c.Y <= 6 && c.Z >= 2 && c.Z <= 6;
            bool inInner = c.X >= 3 && c.X <= 5 && c.Y >= 3 && c.Y <= 5 && c.Z >= 3 && c.Z <= 5;
            return inOuter && !inInner;
        }

        private static byte[] Flood(Vector3I? hole, long budget, out int sealedCells)
        {
            var flood = new ShelterFlood();
            flood.Begin(BoxMin, BoxDims);
            Func<Vector3I, Vector3I, bool> blocked = (a, b) => IsShell(a, hole) || IsShell(b, hole);

            int guard = 0;
            while (!flood.Step(blocked, budget))
            {
                if (++guard > 1000000)
                    throw new InvalidOperationException("flood did not finish");
            }

            return flood.BuildResult(out sealedCells);
        }

        private static byte At(byte[] data, Vector3I cell)
        {
            Vector3I t = cell - BoxMin;
            return data[t.X + BoxDims.X * (t.Y + BoxDims.Y * t.Z)];
        }

        private static string ClosedBox()
        {
            byte[] data = Flood(null, 0, out int sealedCells);
            if (sealedCells != 125)
                return "expected 125 sealed cells (shell + room), got " + sealedCells;
            if (At(data, new Vector3I(4, 4, 4)) != ShelterFlood.Sealed)
                return "room centre is not sealed";
            if (At(data, new Vector3I(2, 4, 4)) != ShelterFlood.Sealed)
                return "wall cell is not sealed";
            if (At(data, new Vector3I(1, 4, 4)) != 0 || At(data, new Vector3I(8, 8, 8)) != 0)
                return "an outside cell is sealed";
            return null;
        }

        private static string OpenBox()
        {
            byte[] data = Flood(new Vector3I(2, 4, 4), 0, out int sealedCells);
            // 98 shell cells minus the missing one; the 27 room cells are now reachable.
            if (sealedCells != 97)
                return "expected 97 sealed cells, got " + sealedCells;
            if (At(data, new Vector3I(5, 5, 5)) != 0)
                return "room corner is still sealed";
            return null;
        }

        private static string SnowByName()
        {
            foreach (string snow in new[] { "Snow", "AlienSnow" })
                if (GroundWords.SnowShare(snow, "Snow") != 1f)
                    return snow + " is not told";
            foreach (string other in new[] { "Ice", "Ice_01", "Ice_02", "Ice_03", "IceEuropa2", "AlienIce", "AlienIce_03", "TritonIce", "Rocks_grass", "Stone", "Sand_02", "Woods_grass", "MoonSoil", "Salt" })
                if (GroundWords.SnowShare(other, "Ice") != 0f || GroundWords.SnowShare(other, "Snow") != 0f)
                    return other + " is taken for snow";
            // (Another maker's, whose name says nothing: by its label. And snow with rock in it is part snow.)
            float mixed = GroundWords.SnowShare("SnowRock", "Rock");
            return GroundWords.SnowShare("Xq17", "Snow") == 1f && GroundWords.SnowShare("Xq17", "Stone") == 0f && mixed > 0f && mixed < 1f ? null : "a name that says nothing, or two things, is not judged as it should be (" + mixed + ")";
        }

        private static string SlicedMatchesWhole()
        {
            byte[] whole = Flood(null, 0, out _);
            byte[] sliced = Flood(null, 1, out _);
            for (int i = 0; i < whole.Length; i++)
            {
                if (whole[i] != sliced[i])
                    return "maps differ at index " + i;
            }

            return null;
        }

        // Side order in a record: +X, +Y, +Z, -X, -Y, -Z. Here +Z is the object's front and +Y its top.
        private static string TurningObject()
        {
            var record = new DepositRecord();
            var headOn = new Vector3(0, 0, -10);   // flow driving into the front (+Z side)
            var fromBehind = new Vector3(0, 0, 10);

            // 20 s facing the storm: build time 30 s, flow well above fall speed (capped at 3x), so the front is full.
            float[] sides = record.Snow.Sides;
            for (int i = 0; i < 200; i++)
                record.Step(Snowing(headOn, 1f, 120f), 0.1f);

            if (sides[2] < 0.99f)
                return "front did not fill (" + sides[2] + ")";
            if (sides[5] > 0.001f)
                return "back collected while facing away (" + sides[5] + ")";

            // Turn around for 60 s: the old front drains at the fade rate (half of 120 s), the back fills.
            for (int i = 0; i < 600; i++)
                record.Step(Snowing(fromBehind, 1f, 120f), 0.1f);

            if (Math.Abs(sides[2] - 0.5f) > 0.02f)
                return "old front should be half faded, is " + sides[2];
            if (sides[5] < 0.99f)
                return "new windward side did not fill (" + sides[5] + ")";
            return record.Wet.Max > 0f || record.Dust.Max > 0f ? "snow alone left something else behind" : null;
        }

        // Weather with one material in it, at a build time of 30 s: the others neither fall nor, with nothing of them there, matter.
        private static Weathering Snowing(Vector3 flow, float strength, float fade)
        {
            return new Weathering
            {
                Rain = new Coming { Build = 30f, Fade = fade, FallSpeed = 7f },
                Snow = new Coming { Flow = flow, Strength = strength, FallSpeed = 1.5f, Build = 30f, Fade = fade },
                Dust = new Coming { Build = 30f, Fade = fade, FallSpeed = 0.5f },
                WashesSnow = 2f,
                WashesDust = 1f,
            };
        }

        private static Weathering Raining(Vector3 flow, float strength, float dries, float melts, float leavesWet)
        {
            return new Weathering
            {
                Rain = new Coming { Flow = flow, Strength = strength, FallSpeed = 7f, Build = 20f, Fade = dries },
                Snow = new Coming { FallSpeed = 1.5f, Build = 20f, Fade = melts },
                Dust = new Coming { FallSpeed = 0.5f, Build = 60f, Fade = dries },
                WashesSnow = 2f,
                WashesDust = 1f,
                LeavesWet = leavesWet,
            };
        }

        // The sum the one amount there used to be was kept by, to the letter: the wet must still come to the same bits by it
        // while nothing but rain is about, since all that the look of heavy rain on a surface goes by is this.
        private static void AsItWas(float[] sides, Vector3 flow, float intensity, float fallSpeed, float seconds, float buildSeconds, float fadeSeconds)
        {
            var normals = new[] { new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1), new Vector3(-1, 0, 0), new Vector3(0, -1, 0), new Vector3(0, 0, -1) };
            float reference = Math.Max(fallSpeed, 1f);
            float loss = seconds / Math.Max(fadeSeconds, 0.1f);
            for (int i = 0; i < 6; i++)
            {
                float into = -Vector3.Dot(normals[i], flow) / reference;
                float gain = intensity > 0f && into > 0f ? intensity * Math.Min(into, 3f) * seconds / Math.Max(buildSeconds, 0.1f) : 0f;
                sides[i] = MathHelper.Clamp(sides[i] + gain - loss, 0f, 1f);
            }
        }

        private static string OnlyRain()
        {
            // An hour of showers, in odd steps, with the thing turning about in them all the while.
            var record = new DepositRecord();
            var was = new float[6];
            for (int i = 0; i < 36000; i++)
            {
                float t = i * 0.1f, seconds = 0.08f + 0.05f * (float)Math.Sin(i * 1.7);
                var flow = new Vector3(9f * (float)Math.Sin(t * 0.013), -7f + 3f * (float)Math.Sin(t * 0.07), 12f * (float)Math.Cos(t * 0.031));
                float strength = Math.Max(0f, (float)Math.Sin(t * 0.004));
                record.Step(Raining(flow, strength, 700f, 2000f, 10f), seconds);
                AsItWas(was, flow, strength, 7f, seconds, 20f, 700f);
                for (int n = 0; n < 6; n++)
                {
                    if (record.Wet.Sides[n] != was[n])
                        return "side " + n + " is " + record.Wet.Sides[n].ToString("R") + " after " + t + " s, and was " + was[n].ToString("R");
                }
            }

            return record.Snow.Max > 0f || record.Dust.Max > 0f ? "rain alone left something else behind" : null;
        }

        private static string RainOnSnow()
        {
            // Snow and dust lie on every side. Rain comes straight down at half strength: it would wet a dry top through in forty seconds.
            var record = new DepositRecord();
            record.Snow.Set(0.8f);
            record.Dust.Set(0.8f);
            for (int i = 0; i < 100; i++)
                record.Step(Raining(new Vector3(0, -7f, 0), 0.5f, 900f, 1e9f, 0f), 0.1f);

            if (Math.Abs(record.Snow.Sides[1] - 0.3f) > 0.01f)
                return "ten seconds of it should take half a cover of snow off the top (0.80 to 0.30), and there is " + record.Snow.Sides[1];
            if (Math.Abs(record.Dust.Sides[1] - 0.54f) > 0.01f)
                return "and a quarter of one of dust (0.80 to 0.54, with a little thinned away), and there is " + record.Dust.Sides[1];
            if (Math.Abs(record.Wet.Sides[1] - 0.24f) > 0.01f)
                return "the top should be 0.24 wet under it, and is " + record.Wet.Sides[1];
            if (Math.Abs(record.Snow.Sides[0] - 0.75f) > 0.005f || !(record.Wet.Sides[0] > 0.01f))
                return "what runs on over a side should have taken a tenth as much off it (0.80 to 0.75) and left it damp, and there is " + record.Snow.Sides[0] + ", wet " + record.Wet.Sides[0];

            for (int i = 0; i < 100; i++)
                record.Step(Raining(new Vector3(0, -7f, 0), 0.5f, 900f, 1e9f, 0f), 0.1f);
            if (record.Snow.Sides[1] != 0f)
                return "the snow on top should be gone after twenty seconds, and there is " + record.Snow.Sides[1];
            for (int i = 0; i < 1500; i++)
                record.Step(Raining(new Vector3(0, -7f, 0), 0.5f, 900f, 1e9f, 0f), 0.1f);
            if (record.Snow.Max > 0f)
                return "and off every side in under three minutes, and there is " + record.Snow.Max;

            // And the other way about: what is wet dries at its own pace under the snow that comes after.
            record.Clear();
            record.Wet.Set(0.5f);
            for (int i = 0; i < 100; i++)
                record.Step(Snowing(new Vector3(0, -1.5f, 0), 1f, 100f), 0.1f);
            if (Math.Abs(record.Wet.Sides[1] - 0.4f) > 0.01f || record.Snow.Sides[1] < 0.2f)
                return "snow on a wet top: wet " + record.Wet.Sides[1] + " (should be 0.40), snow " + record.Snow.Sides[1];
            return null;
        }

        private static string Thaw()
        {
            // A cover that goes in ten minutes, over a surface that dries in ten minutes.
            var record = new DepositRecord();
            record.Snow.Set(1f);
            for (int i = 0; i < 3000; i++)
                record.Step(Raining(Vector3.Zero, 0f, 600f, 600f, 10f), 0.1f);
            if (Math.Abs(record.Snow.Sides[1] - 0.5f) > 0.01f || record.Wet.Sides[1] < 0.99f)
                return "half melted, there should be 0.50 of snow on a soaked surface: snow " + record.Snow.Sides[1] + ", wet " + record.Wet.Sides[1];

            record.Clear();
            record.Snow.Set(1f);
            for (int i = 0; i < 3000; i++)
                record.Step(Raining(Vector3.Zero, 0f, 600f, 600f, 0f), 0.1f);
            if (record.Wet.Max > 0f)
                return "snow going off into cold air left things wet (" + record.Wet.Max + ")";

            // Left for an hour with nobody looking: melted, and dry again. And for fifteen minutes: melted, and still wet from it.
            record.Clear();
            record.Snow.Set(1f);
            record.Away(Raining(new Vector3(0, -7f, 0), 1f, 600f, 600f, 10f), 3600f);
            if (record.Max > 0f)
                return "after an hour away there should be nothing left, and there is " + record.Max;
            record.Snow.Set(1f);
            record.Away(Raining(new Vector3(0, -7f, 0), 1f, 600f, 600f, 10f), 900f);
            if (record.Snow.Max > 0f || record.Wet.Max < 0.4f || record.Wet.Max > 0.6f)
                return "after a quarter of an hour the snow should be gone and the place half dry: snow " + record.Snow.Max + ", wet " + record.Wet.Max;
            return null;
        }

        // What lies on things goes by WeatherState.ThingFadeOf (WeatherState.Mix.cs) and Scene.OnThing; the statics it reads are set here and put back.
        private static string ThingsGo()
        {
            bool valid = WeatherMap.HereValid, auto = WeatherState.FadeAuto;
            float warmth = WeatherMap.HereWarmth, speed = WeatherState.SkySpeed;
            try
            {
                WeatherMap.HereValid = true;
                WeatherState.FadeAuto = true;
                WeatherState.SkySpeed = 1f;

                WeatherMap.HereWarmth = -10f;
                float frost = WeatherState.ThingFadeOf(Materials.Snow, 0f, false), frostWind = WeatherState.ThingFadeOf(Materials.Snow, 10f, false);
                var record = new DepositRecord();
                record.Snow.Set(1f);
                record.Away(Snowing(Vector3.Zero, 0f, frost), 3600f);
                if (frost < 5f * 86400f || frostWind < 3f * 86400f || record.Snow.Max < 0.99f)
                    return "in ten degrees of frost a cover on a thing should stay for days: " + frost / 3600f + " h still, " + frostWind / 3600f + " h in wind, " + record.Snow.Max + " left after an hour";

                WeatherMap.HereWarmth = 0f;
                float freezing = WeatherState.ThingFadeOf(Materials.Snow, 0f, false);
                if (freezing < 2f * 86400f)
                    return "at freezing a cover on a thing should stay for days: " + freezing / 3600f + " h";

                WeatherMap.HereWarmth = 2f;
                float mild = WeatherState.ThingFadeOf(Materials.Snow, 0f, false), mildWind = WeatherState.ThingFadeOf(Materials.Snow, 10f, false), ground = Land.SnowLasts(2f);
                if (mild < 2f * 3600f || mild > 6f * 3600f || mildWind > 0.5f * mild || ground < 24f * 3600f)
                    return "at two degrees a cover on a thing should go in a few hours, sooner in wind, and the ground's in a day or more: " + mild / 3600f + " h, " + mildWind / 3600f + " h, ground " + ground / 3600f + " h";
                record.Clear();
                record.Snow.Set(1f);
                record.Away(Raining(Vector3.Zero, 0f, 900f, mild, 10f), 2f * 3600f);
                if (record.Snow.Max <= 0f || record.Snow.Max > 0.6f)
                    return "after two hours at two degrees about half the cover on a thing should be left: " + record.Snow.Max;

                // In a sealed room, in hard frost outside: gone in minutes, and the thing wet.
                WeatherMap.HereWarmth = -10f;
                Weathering indoors = Scene.OnThing(Raining(Vector3.Zero, 0f, 900f, frost, 0f), 0f, true);
                record.Clear();
                record.Snow.Set(1f);
                float wettest = 0f;
                for (int i = 0; i < 3000; i++)
                {
                    record.Step(indoors, 0.1f);
                    wettest = Math.Max(wettest, record.Wet.Max);
                }
                if (record.Snow.Max > 0f || wettest < 0.5f)
                    return "five minutes in a sealed room should melt a full cover and leave the thing wet: snow " + record.Snow.Max + ", wettest " + wettest;

                WeatherState.FadeAuto = false;
                if (WeatherState.ThingFadeOf(Materials.Snow, 0f, true) != WeatherState.FadeOf(Materials.Snow))
                    return "set by hand, a thing's snow should go as the setting says";
                return null;
            }
            finally
            {
                WeatherMap.HereValid = valid;
                WeatherMap.HereWarmth = warmth;
                WeatherState.FadeAuto = auto;
                WeatherState.SkySpeed = speed;
            }
        }

        private static string Mix()
        {
            bool valid = WeatherMap.HereValid, auto = WeatherState.TypeAuto, model = WeatherState.SkyModel, drive = WeatherState.SkyDrive;
            float warmth = WeatherMap.HereWarmth;
            int type = WeatherState.Type;
            try
            {
                WeatherMap.HereValid = true;
                WeatherState.TypeAuto = WeatherState.SkyModel = WeatherState.SkyDrive = true;
                WeatherState.Type = Materials.Rain.Number;
                string Shares() => "rain " + WeatherState.ShareOf(Materials.Rain) + ", snow " + WeatherState.ShareOf(Materials.Snow) + ", dust " + WeatherState.ShareOf(Materials.Dust);

                WeatherMap.HereWarmth = 0.5f;
                if (Math.Abs(WeatherState.ShareOf(Materials.Snow) - 0.5f) > 1e-5f || Math.Abs(WeatherState.ShareOf(Materials.Rain) - 0.5f) > 1e-5f || WeatherState.ShareOf(Materials.Dust) != 0f
                    || Math.Abs(WeatherState.FlakesWanted - 0.5f) > 1e-5f || Math.Abs(WeatherState.WaterShare - 0.5f) > 1e-5f)
                    return "at half a degree half of each should fall: " + Shares() + ", flakes " + WeatherState.FlakesWanted;
                WeatherState.Type = Materials.Snow.Number;
                if (Math.Abs(WeatherState.ShareOf(Materials.Snow) - 0.5f) > 1e-5f)
                    return "the mixture should not hang on which was falling before: " + Shares();

                WeatherMap.HereWarmth = -2f;
                if (WeatherState.ShareOf(Materials.Snow) != 1f || WeatherState.ShareOf(Materials.Rain) != 0f)
                    return "in two degrees of frost it should all be snow: " + Shares();
                WeatherMap.HereWarmth = 3f;
                if (WeatherState.ShareOf(Materials.Snow) != 0f || WeatherState.ShareOf(Materials.Rain) != 1f)
                    return "at three degrees it should all be rain: " + Shares();

                WeatherMap.HereWarmth = 0.5f;
                WeatherState.TypeAuto = false;
                WeatherState.Type = Materials.Rain.Number;
                if (WeatherState.ShareOf(Materials.Rain) != 1f || WeatherState.ShareOf(Materials.Snow) != 0f)
                    return "rain picked by hand should be all rain at half a degree: " + Shares();
                WeatherState.TypeAuto = true;
                WeatherState.Type = Materials.Dust.Number;
                if (WeatherState.ShareOf(Materials.Dust) != 1f || WeatherState.ShareOf(Materials.Snow) != 0f)
                    return "dust picked should be all dust: " + Shares();

                // Both lie on a thing that stands in it for a minute at freezing, where three parts of what falls are snow and one is rain.
                // (At half a degree, half and half, the rain takes the snow off the top as fast as it lands: wet, and snow only on the sides.)
                WeatherMap.HereWarmth = 0f;
                WeatherState.Type = Materials.Rain.Number;
                if (Math.Abs(WeatherState.ShareOf(Materials.Snow) - 0.75f) > 1e-5f)
                    return "at freezing three parts of what falls should be snow: " + Shares();
                var record = new DepositRecord();
                Weathering both = Raining(new Vector3(0, -3f, 0), 0.25f, 900f, 3600f, 10f);
                both.Snow.Flow = new Vector3(0, -1.5f, 0);
                both.Snow.Strength = 0.75f;
                both.Snow.Build = 30f;
                for (int i = 0; i < 600; i++)
                    record.Step(both, 0.1f);
                if (record.Snow.Sides[1] <= 0.05f || record.Wet.Sides[1] <= 0.05f)
                    return "a minute of what falls at freezing should leave both on top: snow " + record.Snow.Sides[1] + ", wet " + record.Wet.Sides[1];
                return null;
            }
            finally
            {
                WeatherMap.HereValid = valid;
                WeatherMap.HereWarmth = warmth;
                WeatherState.TypeAuto = auto;
                WeatherState.SkyModel = model;
                WeatherState.SkyDrive = drive;
                WeatherState.Type = type;
            }
        }

        private static string FlowDirections()
        {
            // Still air: straight down at fall speed fills the top in exactly the build time (less the fade).
            var record = new DepositRecord();
            float[] calm = record.Snow.Sides;
            for (int i = 0; i < 100; i++)
                record.Step(Snowing(new Vector3(0, -1.5f, 0), 1f, 1e9f), 0.1f);

            if (Math.Abs(calm[1] - 10f / 30f) > 0.01f)
                return "top after 10 s of a 30 s build should be 0.33, is " + calm[1];
            if (calm[0] > 0f || calm[2] > 0f || calm[3] > 0f || calm[5] > 0f || calm[4] > 0f)
                return "a side or the underside collected in still air";

            // Wind towards +X at 6 m/s: the -X side faces into it and fills faster than the top; the +X side gets nothing.
            record = new DepositRecord();
            float[] windy = record.Snow.Sides;
            for (int i = 0; i < 50; i++)
                record.Step(Snowing(new Vector3(6f, -1.5f, 0), 1f, 1e9f), 0.1f);

            if (!(windy[3] > windy[1] && windy[1] > 0f))
                return "windward side should lead the top (windward " + windy[3] + ", top " + windy[1] + ")";
            if (windy[0] > 0f)
                return "lee side collected";

            // No storm: nothing arrives whatever the flow.
            record = new DepositRecord();
            record.Step(Snowing(new Vector3(6f, -1.5f, 0), 0f, 120f), 5f);
            return record.Max > 0f ? "collected with intensity 0" : null;
        }

        // Byte offsets below are the ones tools/check.ps1 reads back from the compiled shader (cbuffer WS_Extra).
        private static unsafe string TableLayout()
        {
            var frame = new Scene.Frame { Count = 2, MaxDepth = 0.75f };
            frame.GroundRow1 = new Vector3(0, 1, 0);
            // (Every material its own amounts, so that one written in another's place is found out.)
            frame.GroundBuilt.Wet.PY = 0.41f;
            frame.GroundBuilt.Snow.PY = 0.42f;
            frame.GroundBuilt.Dust.PY = 0.43f;
            frame.GroundBuilt.Wet.NX = 0.21f;
            frame.GroundBuilt.Snow.NX = 0.22f;
            frame.GroundBuilt.Dust.NX = 0.23f;

            frame.Entries[1].WorldInv = MatrixD.Identity;
            frame.Entries[1].Scale = new Vector3D(0.4);
            frame.Entries[1].Offset = new Vector3D(3.5, 4.5, 5.5);
            frame.Entries[1].Size = new Vector3(10, 20, 30);
            frame.Entries[1].AtlasX = 64f;
            frame.Entries[1].Built.Wet.PZ = 0.91f;
            frame.Entries[1].Built.Snow.PZ = 0.92f;
            frame.Entries[1].Built.Dust.PZ = 0.93f;
            frame.Entries[1].Built.Wet.NY = 0.11f;
            frame.Entries[1].Built.Snow.NY = 0.12f;
            frame.Entries[1].Built.Dust.NY = 0.13f;
            frame.Entries[0].WorldInv = MatrixD.Identity;
            frame.Entries[0].Scale = Vector3D.One;
            frame.Entries[0].Size = Vector3.One;
            frame.Entries[0].AtlasX = -1f;

            float* f = stackalloc float[ShelterFeed.FloatCount];     // (the whole of what Fill writes: a fixed 604 here was overrun when the layout grew)
            frame.GroundFlow = new Vector3(6, -1.5f, 0);
            frame.Entries[1].Flow = new Vector3(-40, -1.5f, 2);
            frame.PlanetCentre = new Vector3D(10, 60000, 0);
            frame.PlanetRadius = 61000f;
            float keepSize = WeatherState.RainDropSize, keepBend = WeatherState.RainBend, keepKind = WeatherState.DropKind;
            WeatherState.RainDropSize = 1.5f;
            WeatherState.DropKind = 1f;
            WeatherState.RainBend = 0.25f;
            frame.GroundMoved = new Vector3(1, 2, 3);
            frame.GroundPath = 5f;
            frame.GroundRate = new Vector3(0, -2, 0);
            frame.Entries[1].Moved = new Vector3(4, 0, 0);
            frame.Entries[1].Path = 1f;
            frame.Entries[1].Rate = new Vector3(2, 0, 0);
            frame.Entries[1].MovedM = new Vector3(0, 7, 0);
            frame.Entries[1].RateM = new Vector3(0, 0, 4);
            frame.GroundMovedS = new Vector3(9, 0, 0);
            frame.Supply = 100f;
            frame.SupplyRate = 1.3f;
            ShelterFeed.Fill(f, frame, new Vector3D(10, 0, 0), true, 0.5f);
            WeatherState.RainDropSize = keepSize;
            WeatherState.DropKind = keepKind;
            WeatherState.RainBend = keepBend;

            if (f[260] != 1.5f || f[262] != 0.25f || f[263] < 1f) return "rain drop settings (ws_rain, byte 1040)";
            if (f[264] != WeatherState.FallSpeedNow || f[266] != WeatherState.AirScale || f[267] != 1f) return "air (ws_air, byte 1056)";
            if (f[268] != 1f || f[269] != 1f || f[271] != 6f || f[273] != -2f || f[275] != 1f) return "drop travel on the ground, carried on half a second (ws_motionGround, byte 1072)";
            if (f[284] != 5f || f[287] != 2f || f[288] != 2f || f[291] != 1f) return "drop travel for entry 1 (ws_motion, byte 1104; entry 1 at byte 1136)";
            if (f[340 + 8 + 8 + 1] != 7f || f[340 + 8 + 8 + 2] != 2f || f[340 + 8 + 8 + 6] != 4f || f[340 + 8 + 8 + 7] != 1f) return "medium drops for entry 1 (ws_motionM, byte 1392; entry 1 at byte 1424)";
            if (f[412] != 9f || f[412 + 7] != 1f) return "small drops on the ground (ws_motionSGround, byte 1648)";
            if (Math.Abs(f[484] - 100.65f) > 1e-3f || f[485] != WeatherState.StormHere || f[486] != WeatherState.RainMist || f[487] != WeatherState.RainFilm) return "storm clock and settings (ws_storm, byte 1936)";
            if (f[491] != -1f || f[496] != DropSim.Period || f[497] != DropSim.Reach) return "rain drop simulation placement (ws_sim, byte 1952; ws_simInfo, byte 1984)";
            float* sets = f + ShelterFeed.SetsIndex;
            if (DropSim.View == null && (sets[0] != DropSim.Reach || sets[3] != 15f || sets[7] != 0.2f || sets[4] <= 0f || sets[8] <= 0f)) return "the sets of water maps (ws_sets, ws_setPixel, ws_setCoarser)";
            if (f[2] != 2f || f[3] != 1f) return "entry count / fed flag (ws_tune.zw, byte 8)";
            if (f[7] != 0.75f) return "deepest build-up (ws_misc.w, byte 28)";
            if (f[13] != 1f) return "ground up row (ws_groundRow1.y, byte 52)";
            SixSides onGround = frame.GroundBuilt.Of(Materials.Now), onOne = frame.Entries[1].Built.Of(Materials.Now);
            if (f[21] != onGround.PY || f[24] != onGround.NX) return "ground build-up in the material in use (ws_groundPos.y byte 84, ws_groundNeg.x byte 96)";

            // The three materials' own, eighteen vectors each: the ground's pair, then a pair for each entry.
            float* wet = f + 2684, snow = wet + 72, dust = snow + 72, loose = dust + 72, look = loose + 4;
            if (wet[1] != 0.41f || wet[4] != 0.21f || snow[1] != 0.42f || snow[4] != 0.22f || dust[1] != 0.43f || dust[4] != 0.23f) return "ground build-up by material (ws_wetOn byte 10736, ws_snowOn byte 11024, ws_dustOn byte 11312)";
            if (wet[18] != 0.91f || wet[21] != 0.11f || snow[18] != 0.92f || snow[21] != 0.12f || dust[18] != 0.93f || dust[21] != 0.13f) return "entry 1 build-up by material (the third pair of each)";
            if (loose[3] != 1f) return "how much there is about that is loose (ws_loose, byte 11600)";
            if (look[0] != Materials.Snow.Colour.X || look[3] != Materials.Snow.Gloss || look[4] != Materials.Snow.Opacity || look[5] != Materials.Snow.Crevice
                || look[8] != Materials.Dust.Colour.X || look[14] != Materials.Dust.WetDarkens) return "how snow and dust look (ws_look, byte 11616)";

            if (f[221] != 60000f || f[223] != 61000f) return "planet (ws_planet, byte 880)";
            if (f[224] != 6f || f[225] != -1.5f) return "ground flow (ws_flowGround, byte 896)";
            if (f[232] != -40f || f[234] != 2f || f[228] != 0f) return "entry flows (ws_entryFlow, byte 912; entry 1 at byte 928)";

            // Entries start at byte 112 and are 96 bytes each.
            float* first = f + 28;
            if (first[15] != -1f) return "entry 0 has no map (box.w, byte 172)";

            float* second = f + 28 + 24;
            if (second[0] != 0.4f || Math.Abs(second[3] - (10 * 0.4f + 3.5f)) > 1e-4f) return "entry 1 row 0 (byte 208)";
            if (second[12] != 10f || second[14] != 30f || second[15] != 64f) return "entry 1 box (byte 256)";
            if (second[18] != onOne.PZ || second[21] != onOne.NY) return "entry 1 build-up in the material in use (bytes 272, 288)";
            return null;
        }

        private static string RowsHitRightCell()
        {
            // A tilted grid a long way from the world origin, as on a planet.
            MatrixD world = MatrixD.CreateFromYawPitchRoll(0.7, 0.3, -0.2);
            world.Translation = new Vector3D(1034567.25, -58211.5, 402233.75);
            MatrixD worldInv = MatrixD.Invert(world);

            const float gridSize = 2.5f;
            var min = new Vector3I(-12, -4, -30);
            var camera = new Vector3D(1034580.0, -58200.0, 402240.0);

            var cells = new[] { new Vector3I(0, 0, 0), new Vector3I(5, -3, 12), new Vector3I(-11, 7, -29), new Vector3I(40, 20, 3) };
            var inside = new[] { new Vector3D(0.3, -0.4, 0.45), new Vector3D(-0.49, 0.49, 0.0), new Vector3D(0.1, 0.1, -0.3) };

            ShelterMath.BuildRows(ref worldInv, camera, new Vector3D(1.0 / gridSize),
                new Vector3D(0.5 - min.X, 0.5 - min.Y, 0.5 - min.Z), out Vector4 r0, out Vector4 r1, out Vector4 r2);

            foreach (Vector3I cell in cells)
            {
                foreach (Vector3D offset in inside)
                {
                    Vector3D local = (new Vector3D(cell.X, cell.Y, cell.Z) + offset) * gridSize;
                    Vector3D worldPoint = Vector3D.Transform(local, world);
                    Vector3 cameraRelative = (Vector3)(worldPoint - camera);

                    Vector3 texel = ShelterMath.Apply(r0, r1, r2, cameraRelative);
                    var got = new Vector3I((int)Math.Floor(texel.X), (int)Math.Floor(texel.Y), (int)Math.Floor(texel.Z));
                    Vector3I expected = cell - min;
                    if (got != expected)
                        return "cell " + cell + " mapped to texel " + got + ", expected " + expected;
                }
            }

            return null;
        }
    }
}
