using System;
using System.Linq;
using VRageMath;

namespace WeatherSurfaces
{
    // Snow goes by the warmth of the surface it lands on and by nothing else (part of Kept in tools\ground-check.ps1): no height from which up it may
    // lie, no latitude, and the same warmth for the ground and for what stands on it.
    internal static partial class GroundCheck
    {
        private static void SnowByWarmth()
        {
            Say("Snow and the warmth of the surface:");
            Paints();
            Lowland();
            Lowlands();
            SameWarmth();
        }

        // How fast it comes to lie in the same fall on ground and on a thing, from mild to hard frost: never faster the warmer, in no step, nothing in the
        // mild and all of it in the frost; and the thing's half of it is as much as the ground's.
        private static void Paints()
        {
            bool valid = WeatherMap.HereValid, typeAuto = WeatherState.TypeAuto, model = WeatherState.SkyModel, drive = WeatherState.SkyDrive, build = WeatherState.BuildAuto, fade = WeatherState.FadeAuto;
            int type = WeatherState.Type;
            float hard = WeatherState.Intensity, air = WeatherState.AirPressure;
            try
            {
                WeatherMap.HereValid = WeatherState.TypeAuto = WeatherState.SkyModel = WeatherState.SkyDrive = WeatherState.BuildAuto = WeatherState.FadeAuto = true;
                WeatherState.Type = Materials.Rain.Number;
                WeatherState.Intensity = WeatherState.AirPressure = 1f;
                Resolved.Fresh();
                const float Seconds = 2f, Fine = 0.05f;
                float last = 0f, steepest = 0f, apart = 0f, full = 0f;
                int back = 0;
                string told = string.Empty;
                for (int n = 60; n >= -100; n--)
                {
                    float warmth = n * Fine, snows = Land.Cold(warmth);
                    Lying lies = After(default, new GroundRecord.Weather { Rain = 1f - snows, Snow = snows, Warmth = warmth, Dries = 900f, Blows = 7200f }, Seconds, 1f, 0.1f);
                    Weathering weather = Scene.WeatherAt(warmth);
                    weather.Snow.Flow = new Vector3(0f, -Math.Max(weather.Snow.FallSpeed, 1f), 0f);
                    weather.Rain.Flow = new Vector3(0f, -Math.Max(weather.Rain.FallSpeed, 1f), 0f);
                    var record = new DepositRecord();
                    for (int k = 0; k < 20; k++)
                        record.Step(Scene.OnThing(weather, 0f, false, warmth), Seconds / 20f);
                    float on = record.Snow.Sides[1];
                    apart = Math.Max(apart, Math.Abs(on - lies.Snow));
                    back += lies.Snow < last - 1e-5f ? 1 : 0;
                    steepest = Math.Max(steepest, lies.Snow - last);
                    last = full = lies.Snow;
                    if (n % 10 == 0 && n <= 20 && n >= -60)
                        told += (told.Length > 0 ? ", " : string.Empty) + N(warmth, "0.0") + ": " + N(lies.Snow / (Seconds / 20f), "0.00");
                }

                Judge(back == 0 && Math.Abs(full - Seconds / 20f) < 0.005f && steepest < 0.08f * full, "how fast snow comes to lie goes smoothly with the warmth of the ground, from none to all of it, with no step: degrees and share of the fastest, "
                    + told + " (over a twentieth of a degree never more than " + N(100f * steepest / full, "0.0") + "% of it)");
                Judge(apart < 0.06f * full, "and on a thing as warm it comes to lie as fast: " + N(100f * apart / full, "0.0") + "% apart at most");

                // What melts it, on either: nothing in the frost (there it goes off into the air, over weeks), and the faster the warmer over it.
                bool falls = true;
                for (float warmth = -10f; warmth < 20f; warmth += 0.25f)
                    falls &= Land.SnowLasts(warmth + 0.25f) < Land.SnowLasts(warmth) && WeatherState.ThinSnowLasts(warmth + 0.25f, 0f) < WeatherState.ThinSnowLasts(warmth, 0f);
                float ratio = Land.SnowLasts(5f) / WeatherState.ThinSnowLasts(5f, 0f), ratioFrost = Land.SnowLasts(-5f) / WeatherState.ThinSnowLasts(-5f, 0f);
                Judge(falls && Math.Abs(ratio - 8f) < 0.05f && Math.Abs(ratioFrost - 8f) < 0.05f, "it goes the faster the warmer it is, on ground and on things by one rule, a thing's thinner cover eight times as fast");
            }
            finally
            {
                WeatherMap.HereValid = valid;
                WeatherState.TypeAuto = typeAuto;
                WeatherState.SkyModel = model;
                WeatherState.SkyDrive = drive;
                WeatherState.BuildAuto = build;
                WeatherState.FadeAuto = fade;
                WeatherState.Type = type;
                WeatherState.Intensity = hard;
                WeatherState.AirPressure = air;
                Resolved.Fresh();
            }
        }

        // One piece of low country, with its valley floor at the lowest ground the planet has: in the cold it goes white from top to bottom, in no warmer than freezing it does
        // not, and when it thaws it goes bare from the bottom up.
        private static void Lowland()
        {
            const float Degree = 88f, Floor = -600f, Hills = 500f, Ground = -250f;
            var rise = new GroundRecord.Rise { Ground = Ground, Degree = Degree, Least = Floor - 2f * Degree, Most = Hills + 2f * Degree };
            GroundRecord.Paces by = Paces(5f, 1f);
            float wet = 0f, snow = 0f, dust = 0f, foot = GroundRecord.Nowhere, line = GroundRecord.Nowhere;
            void Run(float zero, float falls, float seconds, float clock)
            {
                rise.Zero = zero;
                by = Paces(5f, clock);
                for (float gone = 0f; gone < seconds; gone += 5f)
                {
                    float warmth = (zero - Ground) / Degree, share = Land.Cold(warmth), was = snow;
                    var here = new GroundRecord.Weather { Rain = falls * (1f - share), Snow = falls * share, Warmth = warmth, Dries = 900f, Blows = 7200f };
                    GroundRecord.Step(ref wet, ref snow, ref dust, here, by);
                    GroundRecord.Slope(ref foot, ref line, was, snow, here, rise, by);
                }
            }

            float At(float height) => GroundRecord.SnowAt(snow, foot, line, height, Degree);
            Run(Floor - 4f * Degree, 0.2f, 600f, 1f);       // four degrees of frost on the valley floor, an ordinary snowfall for ten minutes
            float floorCold = At(Floor), hillsCold = At(Hills);
            Run(Floor + 300f, 0f, 12f * 3600f, 1f);         // half a day with the floor three and a half degrees over freezing, and the hills in frost
            float floorThaw = At(Floor), hillsThaw = At(Hills);
            snow = wet = 0f;
            foot = line = GroundRecord.Nowhere;
            Run(Floor + 300f, 0.2f, 600f, 1f);              // and the same fall where it freezes only from 300 m over the floor
            float floorMild = At(Floor), hillsMild = At(Hills);
            Judge(floorCold >= 0.999f && hillsCold >= 0.999f, "low country in four degrees of frost is white after ten minutes of ordinary snow down to its valley floor, the lowest ground there is: " + N(floorCold, "0.00") + " on the floor, " + N(hillsCold, "0.00") + " on the hills 1,100 m over it");
            Judge(floorThaw < 0.5f && hillsThaw > 0.95f, "half a day with three degrees and a half on that floor takes it off from below: " + N(floorThaw, "0.00") + " and " + N(hillsThaw, "0.00"));
            Judge(floorMild <= 0f && hillsMild >= 0.999f, "and where it freezes only from 300 m over the floor the same fall leaves the floor bare and the hills white: " + N(floorMild, "0.00") + " and " + N(hillsMild, "0.00"));
        }

        // The whole made-up planet under a weak sun (Sun's heat at 0.4: it has no frost in its low country otherwise), after hours of weather from ground
        // that was bare at its beginning: how much of what is white is low country, and how low it goes.
        private static void Lowlands()
        {
            float heat = WeatherState.ModelHeat;
            GroundRecord.Store store;
            try
            {
                WeatherState.ModelHeat = 0.4f;
                Resolved.Fresh();
                GroundRecord.Reset();
                WeatherMap.SelfCheck(400, out _);
                WeatherMap.ConditionsNow();
                store = new GroundRecord.Store { Key = Planets.Now.Sky.Key, Radius = Planets.Now.Sky.Radius };
                RunOn(store, Vector3.Up, 0, KeptBefore);
            }
            finally
            {
                WeatherState.ModelHeat = heat;
                Resolved.Fresh();
            }

            GroundSurvey survey = GroundSurvey.Of(store.Key);
            GroundRecord.Picture shown = GroundRecord.Take();
            int white = 0, low = 0, cold = 0, bare = 0;
            float lowest = float.MaxValue, least = float.MaxValue;
            try
            {
                float[] sorted = survey.Height.Where((h, at) => (at & 7) == 0).OrderBy(h => h).ToArray();
                float median = sorted[sorted.Length / 2];
                for (int y = 0; y < GroundRecord.Tall; y++)
                    for (int x = 0; x < GroundRecord.Wide; x++)
                    {
                        int at = x + y * GroundRecord.Wide;
                        Vector3 way = Conditions.Way(x, y);
                        float floor = survey.Height[at] - survey.Relief[at];
                        least = Math.Min(least, floor);
                        if (GroundRecord.At(shown, way, floor).Snow < 0.9f)
                            continue;
                        white++;
                        low += survey.Height[at] <= median ? 1 : 0;
                        lowest = Math.Min(lowest, floor);
                    }

                // And the other way about: in low country as the weather has it now, with frost on its lowest ground and snow coming down on it, is any bare?
                for (int y = 0; y < GroundRecord.Tall; y++)
                    for (int x = 0; x < GroundRecord.Wide; x++)
                    {
                        int at = x + y * GroundRecord.Wide;
                        Vector3 way = Conditions.Way(x, y);
                        float floor = survey.Height[at] - survey.Relief[at];
                        if (survey.Height[at] > median || !Conditions.WarmthAt(way, floor, out float warmth) || warmth > -4f || Conditions.At(way).Steady < 0.2f)
                            continue;
                        cold++;
                        bare += GroundRecord.At(shown, way, floor).Snow < 0.5f ? 1 : 0;
                    }

                Judge(low > 0 && lowest < least + 200f, "on the whole planet " + N(white, "#,0") + " cells are white down to their lowest ground, and " + N(low, "#,0") + " of those lie in the lower half of all the land; the lowest white ground is at "
                    + N(lowest, "#,0") + " m, of the planet's lowest at " + N(least, "#,0") + " m");
                Judge(bare == 0, "no low country in frost with snow coming down on it is bare: " + bare + " of " + N(cold, "#,0") + " cells");
            }
            finally
            {
                GroundRecord.Give(shown);
            }
        }

        // The warmth that a thing is told of is the ground record's for that height.
        private static void SameWarmth()
        {
            float worst = 0f;
            int asked = 0;
            using (ConditionsView view = Conditions.Take())
            {
                var dice = new Random(3);
                float degree = Conditions.FreezeHeight(1f, view.Depth);
                for (int n = 0; n < 2000; n++)
                {
                    int x = dice.Next(GroundRecord.Wide), y = 8 + dice.Next(GroundRecord.Tall - 16), at = x + y * GroundRecord.Wide;
                    float height = (float)(3000.0 * dice.NextDouble()), most = float.MinValue, least = float.MaxValue;
                    if (!Conditions.WarmthAt(Conditions.Way(x, y), height, out float warmth))
                        continue;
                    asked++;
                    for (int b = -1; b <= 1; b++)
                        for (int a = -1; a <= 1; a++)
                        {
                            int cell = ((x + a) & (GroundRecord.Wide - 1)) + (y + b) * GroundRecord.Wide;
                            float zero = view.Old.Frost[cell] + (view.New.Frost[cell] - view.Old.Frost[cell]) * view.Share, has = (zero - height) / degree;
                            most = Math.Max(most, has);
                            least = Math.Min(least, has);
                        }

                    worst = Math.Max(worst, Math.Max(least - warmth, warmth - most));
                }
            }

            Judge(asked == 2000 && worst < 0.2f, "a thing at any place and height is told the same warmth as the ground's record has for that height: between those of the nine cells round it at " + N(asked, "#,0") + " places (" + N(Math.Max(worst, 0f), "0.000") + " degrees outside them at most)");
        }
    }
}
