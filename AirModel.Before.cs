using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using VRageMath;
using static WeatherSurfaces.Globe;
using Which = System.Numerics.Vector<int>;
using V = System.Numerics.Vector<float>;
using Vector3 = VRageMath.Vector3;

namespace WeatherSurfaces
{
    // THE WEATHER AS IT WAS BEFORE THE NEW ONE (commit 2adbff8), word for word: what runs while "New weather (trial)" is off. Every sum the new weather does otherwise is here as it was, and nothing here is to be mended:
    // when the new weather is taken over for good this whole file goes, with every place that asks AirControls.New, CellRule.New or WeatherMap.ShowsNew. (What both do alike they share.)

    /// <summary>The numbers of the rules that are others now, as they were.</summary>
    internal static class AirRulesBefore
    {
        public const float FogNight = 0.55f, FrontRaises = 0.12f, Dries = 0.42f, GivesOff = 0.36f, HighLandDries = 0.25f, LowSize = 0.055f, SteadyFrom = 0.21f, HighWarms = 90f;
    }

    internal sealed unsafe partial class AirModel
    {
        /// <summary>One step of the weather.</summary>
        private void AdvanceBefore()
        {
            _watch.Restart(); _at = 0;
            Clock += Dt; Steps++; SinceKept++; Looked = false;
            Vector3 sun = Sun.At(Clock);

            PressureBefore(); Mark(0);
            Push(); Mark(1);
            Winds(); Mark(2);
            Meetings(); Mark(3);

            // Everything is read where its air was when the fields were last kept, and what has been put in since is added where it was put in.
            float back = Dt * SinceKept;
            if (Wide) Bands(cy => PathsWide(CarryE, CarryN, R, back, _fromX, _fromY, cy * 4, cy * 4 + 4));
            else Bands(cy => Carry.Paths(CarryE, CarryN, R, back, _fromX, _fromY, cy * 4, cy * 4 + 4)); Mark(4);
            bool sides = Wide && (_side == null || SinceKept == 1);
            if (sides) { if (_side == null) _side = new float[N * 4]; Bands(cy => SideBySide(cy * 4, cy * 4 + 4)); }
            if (Wide) Bands(cy => CarryWide(cy * 4, cy * 4 + 4));
            else Bands(cy =>
            {
                Carry.Cubic(WarmKept, Warm, _fromX, _fromY, cy * 4, cy * 4 + 4);
                Carry.Cubic(DampKept, Damp, _fromX, _fromY, cy * 4, cy * 4 + 4);
                Carry.Cubic(ChillKept, Chill, _fromX, _fromY, cy * 4, cy * 4 + 4);
                for (int i = cy * 4 * W, end = i + 4 * W; i < end; i++)
                {
                    Warm[i] += WarmSince[i];
                    float q = Damp[i] + DampSince[i], c = Chill[i] + ChillSince[i];
                    Damp[i] = q < 0.05f ? 0.05f : q; Chill[i] = c < 0f ? 0f : c;
                }
            }); Mark(5);
            CarryHighBefore(); Mark(6);
            SunOnAirBefore(sun);
            Spread(HighDamp, HighDampF); Spread(HighWarm, HighWarmF); Spread(SunLag, SunLagF); Mark(7);

            bool keep = SinceKept >= Hold;
            Array.Clear(CShow, 0, CN); Array.Clear(CLift, 0, CN); Array.Clear(CRain, 0, CN); Array.Clear(CHeat, 0, CN);
            Bands(cy => GroundBandBefore(cy, sun, keep, Dt)); Mark(8);
            if (keep) SinceKept = 0;
            HighAirBefore();
            Mean(Damp, CDamp);
            LiveLowsBefore(); Mark(9);
        }

        private void CarryHighBefore()
        {
            float per = 0.6f * Dt / R;
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW; Vector3 n = CWay(x, y);
                    Vector3 e = new Vector3(-CSinLon[x], 0f, CCosLon[x]), u = new Vector3(-CSin[y] * CCosLon[x], CCos[y], -CSin[y] * CSinLon[x]);
                    Vector3 was = Vector3.Normalize(n - (e * CAlongE[i] + u * CAlongN[i]) * per);
                    Place(was, CW, CH, out float px, out float py);
                    _highA[i] = At(HighDamp, CW, CH, px, py); _highB[i] = At(HighWarm, CW, CH, px, py);
                }
            Array.Copy(_highA, HighDamp, CN); Array.Copy(_highB, HighWarm, CN);
        }

        // The sun of the hour as the air mass and the pressure feel it, and the warmth of the air above.
        private void SunOnAirBefore(Vector3 sun)
        {
            float lag = Sun.Day > 0 ? 1f - (float)Math.Exp(-Dt / (0.05 * Sun.Day)) : 1f, tide = 1f - (float)Math.Exp(-Dt / Math.Min(0.4f * Crossing, 4000f));
            float take = Dt / (1.5f * Crossing);
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW;
                    float now = (float)Math.PI * Math.Max(CCos[y] * (CCosLon[x] * sun.X + CSinLon[x] * sun.Z) + CSin[y] * sun.Y, 0f);
                    SunLag[i] += (now - SunLag[i]) * lag;
                    Tide[i] += (AirRules.Swing * (CHeat[i] - 0.18f) * 0.6f - Tide[i]) * tide;
                    HighWarm[i] += (CSmooth[i] - AirRules.HighCools - AirRules.HighCoolsWarm * Sat((CSmooth[i] + 5f) / 35f) - HighWarm[i]) * take + AirRulesBefore.HighWarms * CShow[i] * Dt / Crossing;
                }
        }

        /// <summary>What sun, ground and air do to each other at every place of four rows: the heating of the ground, how high the air is stirred, cloud, rising air, rain, and what that does back. With dt = 0 it only looks.</summary>
        private void GroundBandBefore(int cy, Vector3 sun, bool keep, float dt)
        {
            if (Wide) { GroundWideBefore(cy, sun, keep, dt); return; }        // (the same sums, eight at a time: AirModel.Wide.cs. So are the other two of these.)
            bool moves = dt > 0f, dayLong = Sun.Day > 0;
            float D = Depth, tall = D / 5700f, scale = AirRules.Scale * tall, perScale = 1f / scale, perD = 1f / D, heatBy = By.Heat, day = DayShare * AirRules.HourWarms * heatBy, per = dt / Crossing;
            float grow = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.07 * Sun.Day : 1200.0)) : 0f, sinks = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.06 * Sun.Day : 1200.0)) : 0f;
            float takes = per / AirRules.AirTakes, gives = per / AirRulesBefore.GivesOff, chillGone = dt / (2400f * (float)Math.Sqrt(tall)), dews = Math.Min(per * 16f, 0.5f), holds = Holds, swing = AirRules.Swing * heatBy, perFull = 1f / (AirRules.CloudFull - AirRules.CloudFrom);
            float perLid = 1f / Math.Max(By.Lid, 0.1f), perComes = 1f / AirRules.ComesBy, raisesBy = Math.Min(By.Instability, 1f);
            const float room = 0.86f;
            fixed (float* warmA = Warm, dampA = Damp, chillA = Chill, warmKept = WarmKept, dampKept = DampKept, chillKept = ChillKept, warmSince = WarmSince, dampSince = DampSince, chillSince = ChillSince, heatA = Heat, mixedA = Mixed, shadeA = Shade, soilA = Soil)
            fixed (float* water0 = Land.Water, airWater = AirWater, airHeats = AirHeats, answers = Answers, colder = Colder, richer = Richer, clime = Clime, mass = Mass, crags = Crags, aridA = Arid, riseE = RiseE, riseN = RiseN)
            fixed (float* conv0 = Conv, front0 = Front, comes0 = Comes, cloudE = CloudE, cloudN = CloudN, groundE = GroundE, groundN = GroundN, highF = HighDampF, highWarm = HighWarmF, sunLag = SunLagF, sinLon = SinLon, cosLon = CosLon)
            fixed (float* outTs = Ts, outCover = Cover, outFog = Fog, outLift = Lift, outRises = Rises, outBreaks = Breaks, outSteady = Steady, outDrizzle = Drizzle, outShowers = Showers, outThunder = Thunder, outFull = TopFull, outBase = BaseOver, outHigh = HighCover, outUnder = Under, outLayer = Layer, outSinks = Sinks)
                for (int y = cy * 4; y < cy * 4 + 4; y++)
                {
                    float sx = Cos[y] * sun.X, sz = Cos[y] * sun.Z, sy = Sin[y] * sun.Y, ny = Cos[y] * sun.Y, sinY = Sin[y];
                    for (int x = 0; x < W; x++)
                    {
                        int i = x + y * W, ci = cy * CW + (x >> 2);
                        float t = warmA[i], q = dampA[i], ch = chillA[i], heats = airHeats[i], water = airWater[i];
                        water += (1f - water) * 0.6f * soilA[i];

                        // ---- the ground and the sun
                        // The sun on the ground stands against the slope's own upright, so that the side that faces it warms first in the morning and the other lies in shade; only while the sun is over the
                        // horizon there, and with the slope held to what a hillside can be (Steepest).
                        float up = sx * cosLon[x] + sz * sinLon[x] + sy;
                        if (up > 0f)
                        {
                            float gE = riseE[i], gN = riseN[i], g2 = gE * gE + gN * gN;
                            if (g2 > Steepest * Steepest) { float k = Steepest / Root(g2); gE *= k; gN *= k; g2 = Steepest * Steepest; }
                            float sunE = cosLon[x] * sun.Z - sinLon[x] * sun.X, sunN = ny - sinY * (cosLon[x] * sun.X + sinLon[x] * sun.Z);
                            up = (up - gE * sunE - gN * sunN) / Root(1f + g2); if (up < 0f) up = 0f;
                        }
                        else up = 0f;
                        float heat = heatA[i]; if (moves) heatA[i] = heat += (up * shadeA[i] - heat) * answers[i];
                        float ground = t - colder[i], warms = swing * heats * (heat - 0.3f), ts = ground + warms - ch, ta = ground + 0.45f * warms - ch;      // degrees at the ground, and in the stirred air over it
                        float full = Full(ts), rs = q / full, ra = q / Full(ta); if (rs > 1.2f) rs = 1.2f; if (ra > 1.2f) ra = 1.2f;                            // how full of water each is
                        float intoAir = heat * heats * (1f - 0.45f * water) * heatBy; CHeat[ci] += intoAir * 0.0625f;
                        float sunny = intoAir > 0.02f ? (intoAir - 0.02f) * (1f + 0.5f * crags[i]) : 0f; intoAir = intoAir > 0.12f ? intoAir - 0.12f : 0f;

                        // ---- air from elsewhere: colder or warmer than this ground asks for at this hour
                        float hour = sunLag[i] - clime[i]; if (hour > 0f) hour /= 1f + 0.35f * hour;
                        float climate = mass[i] + day * hour;
                        float under = (climate - t) * (1f / 7f); under = under > 1f ? 1f : under < -1f ? -1f : under;     // +1: cold air over ground that warms it, -1: warm air over cold ground

                        // ---- lift: air that runs together, fronts, slopes
                        float conv = conv0[i], lift = conv > 0f ? conv / (conv + 5f) : 0f, sink = conv < 0f ? -conv / (2f - conv) : 0f;
                        float front = front0[i]; front = front / (front + 3f);
                        // A cold front: the cold air that comes on throws up the warm air for some way before it, all the more the more water that holds; and behind the line it sinks and spreads.
                        float cold = comes0[i] > 0f ? comes0[i] * perComes : 0f; cold *= cold; cold = cold * cold / (1f + cold * cold);      // (so steeply that a cool wind off the sea is none)
                        float before = 0.5f - 1.5f * under; before = before < 0f ? 0f : before > 1f ? 1f : before;      // (which side of it this is)
                        float line = cold * before, pushes = AirRules.FrontLifts * line;
                        float slope = (cloudE[i] * riseE[i] + cloudN[i] * riseN[i]) * (1f / 1.5f); slope = slope > 1f ? 1f : slope < -1f ? -1f : slope;
                        float climbs = slope > 0f ? slope : 0f;
                        float broad = 1f - (1f - 0.8f * lift) * (1f - 0.9f * front) * (1f - 0.25f * climbs);
                        if (slope < 0f) sink -= 0.5f * slope; sink += AirRules.ColdSinks * cold * (1f - before);
                        float arid = aridA[i]; broad *= 1f - 0.7f * arid; if (sink < 0.8f * arid) sink = 0.8f * arid;

                        // ---- how high the air is stirred
                        float reach = 0.06f + 0.40f * Root(intoAir) * (1f - 0.35f * water) + (under > 0f ? 0.12f * under : 0.03f * under) + 0.08f * broad - 0.10f * sink;
                        reach = D * (reach < 0.03f ? 0.03f : reach > 0.6f ? 0.6f : reach);
                        // Under a sheet that nearly closes the sky the night does not settle the air: the sheet's top cools, the cold sinks and keeps the air under it turning over, so that the sheet holds and
                        // thickens toward morning. Once the sun warms the ground through it that stops, and by day it thins and breaks. (How closed the sky is goes by the shade the last step left, which is
                        // saved: under 0.45 the sky is as good as closed, over 0.55 it is not. This step's cover is not known yet.)
                        float night = D * AirRules.SheetNight * Sat((0.55f - shadeA[i]) * 10f) * (1f - Sat(heat * 4f)); if (reach < night) reach = night;
                        float mixed = mixedA[i]; if (moves) mixedA[i] = mixed += (reach - mixed) * (reach > mixed ? grow : sinks);

                        // ---- rising air
                        float stirs = 2.05f * sunny / Root(sunny + 0.1f) + (under > 0f ? 0.45f * under : 0f), rises = stirs + 1.3f * front + pushes + 0.5f * lift + 0.5f * climbs;
                        if (ch > 0.3f) rises /= 1f + 0.35f * ch;
                        rises *= By.Rising; if (rises > 3f) rises = 3f;

                        // ---- cloud: how full the air is at the top of the stirred layer. A deep stirred layer spreads its water and draws dry air in from above.
                        float high = highF[i], high1 = high > 1f ? 1f : high;
                        float act = rises * 1.4f; if (act > 1f) act = 1f;                    // (by day the base is where air off the warm ground condenses; at night what is left lies by the air's own fullness)
                        float rb = ra + (rs - ra) * act, baseOver = rb < 1f ? scale * (1f - rb) : 0f;
                        float thin = (mixed * perD - 0.2f) * 4f; thin = thin < 0f ? 0f : thin > 1f ? 1f : thin;
                        float top = ra + (0.5f - 0.3f * thin * (1f - high1)) * mixed * perScale * (ra < 1f ? 1f : 0f) + 0.22f * broad - 0.18f * sink - AirRules.AridDries * arid;
                        float cover = (top - AirRules.CloudFrom) * perFull; cover = cover <= 0f ? 0f : cover >= 1f ? 1f : cover * cover * (3f - 2f * cover);
                        // Heaps want air that rises: without it only air that is nearly full holds cloud.
                        float sheet = (top - AirRules.SheetFrom) * AirRules.SheetBy; sheet = sheet < 0f ? 0f : sheet > 1f ? 1f : sheet;
                        float holdsUp = 0.25f + 0.75f * act; if (sheet > holdsUp) holdsUp = sheet; cover *= holdsUp;
                        // Fog: the ground has cooled the air on it until it is full, and there is no wind to stir it.
                        float blow = Root(groundE[i] * groundE[i] + groundN[i] * groundN[i]);
                        float still = Sat((4.5f - blow) * 0.5f), lies = rs + AirRulesBefore.FogNight * still * water * (1f - cover) * (1f - Sat(heat * 4f));      // (on a still, clear night the air that lies on wet ground cools further than the rest of it)
                        float fog = lies > 0.92f ? Sat((lies - 0.92f) * 12f) * (1f - act) * still * (1f - 0.5f * cover) * (1f - arid) : 0f;      // (with wind it lifts into low cloud; and the air that sinks over a desert leaves none, not even beside water)

                        // ---- what low air is worth, lifted, against the air above it
                        float worth = (t + (ts - ground) + (2.5f + AirRules.FrontFeeds * line) * q * richer[i]) - (highWarm[i] + 2.125f * Full(highWarm[i])) - AirRules.AridLid * arid, feeds = AirRules.DryEats + AirRules.DampFeeds * high1, breaks = worth > 0f && feeds > 0f ? worth * feeds * By.Instability / AirRules.BreaksBy : 0f;     // (dry air up there eats what rises through it)
                        breaks = breaks / Root(1f + breaks * breaks * (1f / 2.25f));       // (never over 1.5, and the hottest side of a planet is not all the same)

                        // ---- rain
                        float showery = 1f - 0.7f * Sat(breaks * (stirs + pushes) * 1.2f);      // (where the ground heats air that will rise by itself, lift breaks up into showers)
                        float moist = Sat((top - 0.72f) * 4f) * Sat((high - 0.35f) * 2.5f);
                        float layered = Sat(2.2f * (broad - 0.12f)) * Sat((top - 0.7f) * 4f) * showery; if (layered > cover) cover = layered;
                        float virga = (1f - 0.75f * Sat((baseOver / tall - 800f) * (1f / 1200f))) * (1f - 0.8f * arid);      // (what falls through deep or desert air dries up on the way)
                        float steady = Sat(AirRules.SteadyBy * (broad - AirRulesBefore.SteadyFrom)) * moist * virga * showery;
                        // The share of the ground that has a shower on it, as the cells' own rule gives it: see CellShare.
                        // (How dry the air round the cloud is, as the conditions tell it: in moist air heaps grow higher and rain from lower down.)
                        float dry = DryOf(rs > 1f ? 1f : rs, high, cover, fog, arid, Ease(0.04f, 0.3f, fog));
                        // (What a front raises the lid by goes with the Thunderstorms control too: at 0 nothing breaks through there either.)
                        float lidOver = mixed * AirRules.LidOver; lidOver = baseOver + ((lidOver > baseOver + 0.04f * D ? lidOver - baseOver : 0.04f * D) * Deeper(dry, arid) + D * AirRulesBefore.FrontRaises * raisesBy * line * q * richer[i]) * perLid;
                        float thick = (lidOver - baseOver) * perD, showers = 0f, pours = 0f, thunder = 0f, deep = 0f; if (thick > 0.8f) thick = 0.8f;
                        if (rises > 0.35f && cover > 0.02f && breaks + thick > 0.12f)
                        {
                            // (A heap rains from lower down in moist air than in dry: CellRule.RainsFrom, by the same dryness the conditions tell. Its rain is seen once it stands Seen over that, and pours once it stands Grown over it.)
                            float u = breaks > 0.05f ? breaks : 0.05f, strong = 1f / (1.05f * rises), rainsFrom = CellRule.RainsFrom(dry), rains = rainsFrom + Grown;
                            // (How much of a shower's cloud stands over the lid: only that part warms the air above. A heap that rains under a high lid gives its warmth to the air under it.)
                            deep = thick < rains ? 1f - thick / rains : 0f;
                            showers = CellShare(0.42f * cover * virga, rainsFrom + Seen, thick, u, strong);
                            pours = CellShare(0.42f * cover * virga, rains, thick, u, strong);
                            thunder = CellShare(0.11f * cover * virga, 0.62f, thick, u, strong) * CellRule.GoesOn(breaks);     // (no lightning where nothing goes on rising by itself: the cells' own rule)
                        }
                        float drizzle = cover * Sat((top - AirRules.DrizzleFrom) * 6f) * (1f - steady) * Sat((mixed - 0.6f * baseOver) * perD * 16f) * (1f - Sat(pours * 6f));

                        // ---- the sun through the cloud, for the next step
                        float highCover = (high - 0.45f) * (1f / 0.55f); highCover = highCover <= 0f ? 0f : highCover >= 1f ? 1f : highCover * highCover * (3f - 2f * highCover);
                        highCover *= By.High; if (highCover > 1f) highCover = 1f;

                        outTs[i] = ts; outCover[i] = cover; outFog[i] = fog; outLift[i] = broad; outRises[i] = rises; outBreaks[i] = breaks; outSteady[i] = steady; outDrizzle[i] = drizzle; outShowers[i] = showers; outThunder[i] = thunder;
                        outFull[i] = top; outBase[i] = baseOver; outHigh[i] = highCover; outUnder[i] = under; outLayer[i] = layered; outSinks[i] = sink;
                        if (!moves) continue;

                        float over = cover > fog ? cover : fog;
                        shadeA[i] = 1f - 0.72f * (1f - (1f - over * (0.75f + 0.25f * broad)) * (1f - 0.35f * highCover));

                        // ---- what that does to the air
                        // (What the air loses and how it is cooled go by where the showers pour, not by all the ground where a little of their rain is seen.)
                        float falls = (1.1f * steady + 3.2f * pours * (0.5f + 0.5f * deep) + 0.12f * drizzle) * By.Rain;     // (a heap that rains under its lid rains half as hard as a tower)
                        // Heaps carry water up out of the low air; broad lift carries it up too, but what flows in below is as wet as what left.
                        float heaps = ra * 0.5f * rises * cover * (0.3f + breaks) * per, upward = heaps + ra * 4f * broad * broad * per;
                        CLift[ci] += upward * 0.0625f; CRain[ci] += (steady + 1.5f * pours) * 0.0625f; CShow[ci] += pours * deep * 0.0625f;
                        float lost = (q * (falls + (top > 1f ? 1.5f * (top - 1f) : 0f)) + q * (1f - 0.7f * high1) * AirRulesBefore.Dries * (0.25f + intoAir + 0.8f * sink + (colder[i] > AirRules.HighLandFrom ? AirRulesBefore.HighLandDries * (colder[i] - AirRules.HighLandFrom) : 0f))) * per + heaps * full * 0.5f;
                        float can = full * holds, give = water * (0.4f + 0.1f * blow) * (AirRules.GivesDark + AirRules.GivesSun * heat) * gives; if (give > 1f) give = 1f;
                        float dq = (can > q ? (can - q) * give : 0f) - (q > full ? (q - full) * dews : 0f) - lost; if (q + dq < 0.05f) dq = 0.05f - q;
                        float dt2 = (climate - t) * takes * (0.6f + 0.6f * heats);
                        float wet3 = pours * 3f; if (wet3 > 1f) wet3 = 1f;
                        float dch = (wet3 * By.Rain * 9f * (0.35f + 0.65f * (1f - (rs > 1f ? 1f : rs))) - ch) * chillGone; if (ch + dch < 0f) dch = -ch;

                        q += dq; t += dt2; ch += dch;
                        if (keep) { warmKept[i] = t; dampKept[i] = q; chillKept[i] = ch; warmSince[i] = 0f; dampSince[i] = 0f; chillSince[i] = 0f; }
                        else { warmSince[i] += dt2; dampSince[i] += dq; chillSince[i] += dch; }
                        warmA[i] = t; dampA[i] = q; chillA[i] = ch;
                        float soil = soilA[i]; soil += (Sat(falls) * 3f - soil * (0.25f + 0.8f * heat)) * per; soilA[i] = soil > 1f ? 1f : soil < 0f ? 0f : soil;
                    }
                }
        }

        private void GroundWideBefore(int cy, Vector3 sun, bool keep, float dt)
        {
            bool moves = dt > 0f, dayLong = Sun.Day > 0;
            float D = Depth, tall = D / 5700f, scale = AirRules.Scale * tall, perScale = 1f / scale, perD = 1f / D, heatBy = By.Heat, day = DayShare * AirRules.HourWarms * heatBy, per = dt / Crossing;
            float grow = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.07 * Sun.Day : 1200.0)) : 0f, sinks = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.06 * Sun.Day : 1200.0)) : 0f;
            float takes = per / AirRules.AirTakes, gives = per / AirRulesBefore.GivesOff, chillGone = dt / (2400f * (float)Math.Sqrt(tall)), dews = Math.Min(per * 16f, 0.5f), holds = Holds, swing = AirRules.Swing * heatBy, perFull = 1f / (AirRules.CloudFull - AirRules.CloudFrom);
            float perLid = 1f / Math.Max(By.Lid, 0.1f), perComes = 1f / AirRules.ComesBy, raisesBy = Math.Min(By.Instability, 1f);
            const float room = 0.86f;

            V one = V.One, none = V.Zero, two = new V(2f), three = new V(3f), half = new V(0.5f), seventh = new V(1f / 7f), sixteenth = new V(0.0625f);
            V vD = new V(D), vTall = new V(tall), vScale = new V(scale), vPerScale = new V(perScale), vPerD = new V(perD), vHeatBy = new V(heatBy), vDay = new V(day), vPer = new V(per), vGrow = new V(grow), vSinks = new V(sinks);
            V vTakes = new V(takes), vGives = new V(gives), vChillGone = new V(chillGone), vDews = new V(dews), vHolds = new V(holds), vSwing = new V(swing), vPerFull = new V(perFull), vPerLid = new V(perLid), vPerComes = new V(perComes), leastRoom = new V(0.04f * D);
            V byRising = new V(By.Rising), byInstability = new V(By.Instability), byHigh = new V(By.High), byRain = new V(By.Rain);

            float* room1 = stackalloc float[8 * 20];
            float* hand = room1, aBreaks = room1 + 24, aRises = room1 + 32, aThick = room1 + 40, aCover = room1 + 48, aVirga = room1 + 56, aShowers = room1 + 64, aThunder = room1 + 72, aRs = room1 + 96, aHigh = room1 + 104, aFog = room1 + 112, aArid = room1 + 120, aDry = room1 + 128, aLid = room1 + 136, aDeep = room1 + 144, aPours = room1 + 152;
            int* asks = (int*)(room1 + 80);

            fixed (float* table = _full, coarseHeat = CHeat, coarseLift = CLift, coarseRain = CRain, coarseShow = CShow)
            fixed (float* warmA = Warm, dampA = Damp, chillA = Chill, warmKept = WarmKept, dampKept = DampKept, chillKept = ChillKept, warmSince = WarmSince, dampSince = DampSince, chillSince = ChillSince, heatA = Heat, mixedA = Mixed, shadeA = Shade, soilA = Soil)
            fixed (float* airWater = AirWater, airHeats = AirHeats, answers = Answers, colder = Colder, richer = Richer, clime = Clime, mass = Mass, crags = Crags, aridA = Arid, riseE = RiseE, riseN = RiseN)
            fixed (float* conv0 = Conv, front0 = Front, comes0 = Comes, cloudE = CloudE, cloudN = CloudN, groundE = GroundE, groundN = GroundN, highF = HighDampF, highWarm = HighWarmF, sunLag = SunLagF, sinLon = SinLon, cosLon = CosLon)
            fixed (float* outTs = Ts, outCover = Cover, outFog = Fog, outLift = Lift, outRises = Rises, outBreaks = Breaks, outSteady = Steady, outDrizzle = Drizzle, outShowers = Showers, outThunder = Thunder, outFull = TopFull, outBase = BaseOver, outHigh = HighCover, outUnder = Under, outLayer = Layer, outSinks = Sinks)
                for (int y = cy * 4; y < cy * 4 + 4; y++)
                {
                    V sx = new V(Cos[y] * sun.X), sz = new V(Cos[y] * sun.Z), sy = new V(Sin[y] * sun.Y), ny = new V(Cos[y] * sun.Y), sinY = new V(Sin[y]), sunX = new V(sun.X), sunZ = new V(sun.Z);
                    for (int x = 0; x < W; x += 8)
                    {
                        int i = x + y * W, ci = cy * CW + (x >> 2);
                        V t = Of(warmA + i), q = Of(dampA + i), ch = Of(chillA + i), heats = Of(airHeats + i), water = Of(airWater + i);
                        water += (one - water) * new V(0.6f) * Of(soilA + i);

                        // ---- the ground and the sun
                        // (The sun against the slope's own upright, while it is over the horizon: as in GroundBand.)
                        V cl = Of(cosLon + x), sl = Of(sinLon + x), up = sx * cl + sz * sl + sy;
                        V gE = Of(riseE + i), gN = Of(riseN + i), g2 = gE * gE + gN * gN, cap = Vector.Min(one, new V(Steepest) / Vector.SquareRoot(Vector.Max(g2, new V(1e-12f))));
                        gE *= cap; gN *= cap; g2 = Vector.Min(g2, new V(Steepest * Steepest));
                        V sunE = cl * sunZ - sl * sunX, sunN = ny - sinY * (cl * sunX + sl * sunZ);
                        up = If(Vector.GreaterThan(up, none), Vector.Max((up - gE * sunE - gN * sunN) / Vector.SquareRoot(one + g2), none), none);
                        V heat = Of(heatA + i);
                        if (moves) { heat += (up * Of(shadeA + i) - heat) * Of(answers + i); Into(heatA + i, heat); }
                        V ground = t - Of(colder + i), warms = vSwing * heats * (heat - new V(0.3f)), ts = ground + warms - ch, ta = ground + new V(0.45f) * warms - ch;
                        V full = Full8(ts, table, hand), rs = Vector.Min(q / full, new V(1.2f)), ra = Vector.Min(q / Full8(ta, table, hand), new V(1.2f));
                        V intoAir = heat * heats * (one - new V(0.45f) * water) * vHeatBy;
                        Add8(coarseHeat + ci, intoAir * sixteenth, hand);
                        V sunny = If(Vector.GreaterThan(intoAir, new V(0.02f)), (intoAir - new V(0.02f)) * (one + half * Of(crags + i)), none);
                        intoAir = If(Vector.GreaterThan(intoAir, new V(0.12f)), intoAir - new V(0.12f), none);

                        // ---- air from elsewhere
                        V hour = Of(sunLag + i) - Of(clime + i); hour = If(Vector.GreaterThan(hour, none), hour / (one + new V(0.35f) * hour), hour);
                        V climate = Of(mass + i) + vDay * hour;
                        V under = (climate - t) * seventh; under = Vector.Max(Vector.Min(under, one), -one);

                        // ---- lift: air that runs together, fronts, slopes
                        V conv = Of(conv0 + i), lift = If(Vector.GreaterThan(conv, none), conv / (conv + new V(5f)), none), sink = If(Vector.LessThan(conv, none), -conv / (two - conv), none);
                        V front = Of(front0 + i); front = front / (front + three);
                        V cold = Vector.Max(Of(comes0 + i), none) * vPerComes; cold *= cold; cold = cold * cold / (one + cold * cold);
                        V before = Sat8(half - new V(1.5f) * under), line = cold * before, pushes = new V(AirRules.FrontLifts) * line;
                        V slope = (Of(cloudE + i) * Of(riseE + i) + Of(cloudN + i) * Of(riseN + i)) * new V(1f / 1.5f); slope = Vector.Max(Vector.Min(slope, one), -one);
                        V climbs = Vector.Max(slope, none);
                        V broad = one - (one - new V(0.8f) * lift) * (one - new V(0.9f) * front) * (one - new V(0.25f) * climbs);
                        sink = If(Vector.LessThan(slope, none), sink - half * slope, sink); sink += new V(AirRules.ColdSinks) * cold * (one - before);
                        V arid = Of(aridA + i); broad *= one - new V(0.7f) * arid; sink = Vector.Max(sink, new V(0.8f) * arid);

                        // ---- how high the air is stirred
                        Which warmed = Vector.GreaterThan(under, none);
                        V reach = new V(0.06f) + new V(0.40f) * Vector.SquareRoot(intoAir) * (one - new V(0.35f) * water) + If(warmed, new V(0.12f) * under, new V(0.03f) * under) + new V(0.08f) * broad - new V(0.10f) * sink;
                        reach = vD * Vector.Min(Vector.Max(reach, new V(0.03f)), new V(0.6f));
                        // (Under a sheet that nearly closes the sky the air stays stirred through the night: as in GroundBand.)
                        reach = Vector.Max(reach, vD * new V(AirRules.SheetNight) * Sat8((new V(0.55f) - Of(shadeA + i)) * new V(10f)) * (one - Sat8(heat * new V(4f))));
                        V mixed = Of(mixedA + i);
                        if (moves) { mixed += (reach - mixed) * If(Vector.GreaterThan(reach, mixed), vGrow, vSinks); Into(mixedA + i, mixed); }

                        // ---- rising air
                        V stirs = new V(2.05f) * sunny / Vector.SquareRoot(sunny + new V(0.1f)) + If(warmed, new V(0.45f) * under, none), rises = stirs + new V(1.3f) * front + pushes + half * lift + half * climbs;
                        rises = If(Vector.GreaterThan(ch, new V(0.3f)), rises / (one + new V(0.35f) * ch), rises);
                        rises = Vector.Min(rises * byRising, three);

                        // ---- cloud
                        V high = Of(highF + i), high1 = Vector.Min(high, one);
                        V act = Vector.Min(rises * new V(1.4f), one);
                        V rb = ra + (rs - ra) * act, baseOver = If(Vector.LessThan(rb, one), vScale * (one - rb), none);
                        V thin = Sat8((mixed * vPerD - new V(0.2f)) * new V(4f));
                        V top = ra + (half - new V(0.3f) * thin * (one - high1)) * mixed * vPerScale * If(Vector.LessThan(ra, one), one, none) + new V(0.22f) * broad - new V(0.18f) * sink - new V(AirRules.AridDries) * arid;
                        V cover = Sat8((top - new V(AirRules.CloudFrom)) * vPerFull); cover = cover * cover * (three - two * cover);
                        V sheet = Sat8((top - new V(AirRules.SheetFrom)) * new V(AirRules.SheetBy));
                        cover *= Vector.Max(new V(0.25f) + new V(0.75f) * act, sheet);
                        V ge = Of(groundE + i), gn = Of(groundN + i), blow = Vector.SquareRoot(ge * ge + gn * gn);
                        V still = Sat8((new V(4.5f) - blow) * half), lies = rs + new V(AirRulesBefore.FogNight) * still * water * (one - cover) * (one - Sat8(heat * new V(4f)));
                        V fog = If(Vector.GreaterThan(lies, new V(0.92f)), Sat8((lies - new V(0.92f)) * new V(12f)) * (one - act) * still * (one - half * cover) * (one - arid), none);

                        // ---- what low air is worth, lifted, against the air above it
                        V above = Of(highWarm + i);
                        V worth = (t + (ts - ground) + (new V(2.5f) + new V(AirRules.FrontFeeds) * line) * q * Of(richer + i)) - (above + new V(2.125f) * Full8(above, table, hand)) - new V(AirRules.AridLid) * arid, feeds = new V(AirRules.DryEats) + new V(AirRules.DampFeeds) * high1;
                        V breaks = If(Vector.BitwiseAnd(Vector.GreaterThan(worth, none), Vector.GreaterThan(feeds, none)), worth * feeds * byInstability / new V(AirRules.BreaksBy), none);
                        breaks = breaks / Vector.SquareRoot(one + breaks * breaks * new V(1f / 2.25f));

                        // ---- rain
                        V showery = one - new V(0.7f) * Sat8(breaks * (stirs + pushes) * new V(1.2f));
                        V moist = Sat8((top - new V(0.72f)) * new V(4f)) * Sat8((high - new V(0.35f)) * new V(2.5f));
                        V layered = Sat8(new V(2.2f) * (broad - new V(0.12f))) * Sat8((top - new V(0.7f)) * new V(4f)) * showery; cover = Vector.Max(cover, layered);
                        V virga = (one - new V(0.75f) * Sat8((baseOver / vTall - new V(800f)) * new V(1f / 1200f))) * (one - new V(0.8f) * arid);
                        V steady = Sat8(new V(AirRules.SteadyBy) * (broad - new V(AirRulesBefore.SteadyFrom))) * moist * virga * showery;
                        // (How dry the air round the cloud is, as the conditions tell it, one by one: in moist air heaps grow higher and rain from lower down. What a front raises the lid by goes with the Thunderstorms control too.)
                        Into(aRs, Vector.Min(rs, one)); Into(aHigh, high); Into(aFog, fog); Into(aArid, arid); Into(aCover, cover);
                        for (int n = 0; n < 8; n++) { aDry[n] = DryOf(aRs[n], aHigh[n], aCover[n], aFog[n], aArid[n], Ease(0.04f, 0.3f, aFog[n])); aLid[n] = Deeper(aDry[n], aArid[n]); }
                        V lidOver = mixed * new V(AirRules.LidOver); lidOver = baseOver + (If(Vector.GreaterThan(lidOver, baseOver + leastRoom), lidOver - baseOver, leastRoom) * Of(aLid) + vD * new V(AirRulesBefore.FrontRaises * raisesBy) * line * q * Of(richer + i)) * vPerLid;
                        V thick = Vector.Min((lidOver - baseOver) * vPerD, new V(0.8f)), showers = none, pours = none, thunder = none, deep = none;
                        Which may = Vector.BitwiseAnd(Vector.BitwiseAnd(Vector.GreaterThan(rises, new V(0.35f)), Vector.GreaterThan(cover, new V(0.02f))), Vector.GreaterThan(breaks + thick, new V(0.12f)));
                        if (may != Which.Zero)
                        {
                            // (The logarithms one by one, and only where they are wanted.)
                            *(Which*)asks = may;
                            Into(aBreaks, breaks); Into(aRises, rises); Into(aThick, thick); Into(aCover, cover); Into(aVirga, virga);
                            for (int n = 0; n < 8; n++)
                            {
                                float s1 = 0f, p1 = 0f, t1 = 0f, d1 = 0f;
                                if (asks[n] != 0)
                                {
                                    float u = aBreaks[n] > 0.05f ? aBreaks[n] : 0.05f, strong = 1f / (1.05f * aRises[n]), thick1 = aThick[n], rainsFrom = CellRule.RainsFrom(aDry[n]), rains = rainsFrom + Grown;
                                    d1 = thick1 < rains ? 1f - thick1 / rains : 0f;
                                    s1 = CellShare(0.42f * aCover[n] * aVirga[n], rainsFrom + Seen, thick1, u, strong);
                                    p1 = CellShare(0.42f * aCover[n] * aVirga[n], rains, thick1, u, strong);
                                    t1 = CellShare(0.11f * aCover[n] * aVirga[n], 0.62f, thick1, u, strong) * CellRule.GoesOn(aBreaks[n]);
                                }

                                aShowers[n] = s1; aPours[n] = p1; aThunder[n] = t1; aDeep[n] = d1;
                            }

                            showers = Of(aShowers); pours = Of(aPours); thunder = Of(aThunder); deep = Of(aDeep);
                        }

                        V drizzle = cover * Sat8((top - new V(AirRules.DrizzleFrom)) * new V(6f)) * (one - steady) * Sat8((mixed - new V(0.6f) * baseOver) * vPerD * new V(16f)) * (one - Sat8(pours * new V(6f)));

                        // ---- the sun through the cloud, for the next step
                        V highCover = Sat8((high - new V(0.45f)) * new V(1f / 0.55f)); highCover = highCover * highCover * (three - two * highCover);
                        highCover = Vector.Min(highCover * byHigh, one);

                        Into(outTs + i, ts); Into(outCover + i, cover); Into(outFog + i, fog); Into(outLift + i, broad); Into(outRises + i, rises); Into(outBreaks + i, breaks); Into(outSteady + i, steady); Into(outDrizzle + i, drizzle); Into(outShowers + i, showers); Into(outThunder + i, thunder);
                        Into(outFull + i, top); Into(outBase + i, baseOver); Into(outHigh + i, highCover); Into(outUnder + i, under); Into(outLayer + i, layered); Into(outSinks + i, sink);
                        if (!moves) continue;

                        V over = Vector.Max(cover, fog);
                        Into(shadeA + i, one - new V(0.72f) * (one - (one - over * (new V(0.75f) + new V(0.25f) * broad)) * (one - new V(0.35f) * highCover)));

                        // ---- what that does to the air
                        V falls = (new V(1.1f) * steady + new V(3.2f) * pours * (half + half * deep) + new V(0.12f) * drizzle) * byRain;     // (by where showers pour, as in AirModel.Step.cs)
                        V heaps = ra * half * rises * cover * (new V(0.3f) + breaks) * vPer, upward = heaps + ra * new V(4f) * broad * broad * vPer;
                        Add8(coarseLift + ci, upward * sixteenth, hand); Add8(coarseRain + ci, (steady + new V(1.5f) * pours) * sixteenth, hand); Add8(coarseShow + ci, pours * deep * sixteenth, hand);
                        V lost = (q * (falls + If(Vector.GreaterThan(top, one), new V(1.5f) * (top - one), none)) + q * (one - new V(0.7f) * high1) * new V(AirRulesBefore.Dries) * (new V(0.25f) + intoAir + new V(0.8f) * sink + new V(AirRulesBefore.HighLandDries) * Vector.Max(Of(colder + i) - new V(AirRules.HighLandFrom), none))) * vPer + heaps * full * half;
                        V can = full * vHolds, give = Vector.Min(water * (new V(0.4f) + new V(0.1f) * blow) * (new V(AirRules.GivesDark) + new V(AirRules.GivesSun) * heat) * vGives, one);
                        V dq = If(Vector.GreaterThan(can, q), (can - q) * give, none) - If(Vector.GreaterThan(q, full), (q - full) * vDews, none) - lost; dq = If(Vector.LessThan(q + dq, new V(0.05f)), new V(0.05f) - q, dq);
                        V dt2 = (climate - t) * vTakes * (new V(0.6f) + new V(0.6f) * heats);
                        V wet3 = Vector.Min(pours * three, one);
                        V dch = (wet3 * byRain * new V(9f) * (new V(0.35f) + new V(0.65f) * (one - Vector.Min(rs, one))) - ch) * vChillGone; dch = If(Vector.LessThan(ch + dch, none), -ch, dch);

                        q += dq; t += dt2; ch += dch;
                        if (keep) { Into(warmKept + i, t); Into(dampKept + i, q); Into(chillKept + i, ch); Into(warmSince + i, none); Into(dampSince + i, none); Into(chillSince + i, none); }
                        else { Into(warmSince + i, Of(warmSince + i) + dt2); Into(dampSince + i, Of(dampSince + i) + dq); Into(chillSince + i, Of(chillSince + i) + dch); }
                        Into(warmA + i, t); Into(dampA + i, q); Into(chillA + i, ch);
                        V soil = Of(soilA + i); soil += (Sat8(falls) * three - soil * (new V(0.25f) + new V(0.8f) * heat)) * vPer; Into(soilA + i, Sat8(soil));
                    }
                }
        }

        // The air higher up: filled by what rises into it, emptied by rain, by sinking and by its own slow drying.
        private void HighAirBefore()
        {
            float per = Dt / Crossing;
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW;
                    float s = 0f; int j = x * 4 + y * 4 * W;
                    for (int r = 0; r < 4; r++, j += W) s += Conv[j] + Conv[j + 1] + Conv[j + 2] + Conv[j + 3];
                    float h = HighDamp[i], sinking = Math.Max(-s * 0.0625f, 0f);
                    h += CLift[i] * 4f * (1.15f - h) - (h - 0.25f) * per * AirRules.HighDries - 1.2f * CRain[i] * Math.Max(h - 0.3f, 0f) * per - sinking / (1f + sinking) * (h - 0.1f) * per * 0.8f;
                    HighDamp[i] = MathHelper.Clamp(h, 0f, 1.2f);
                    // Air that sinks is pressed together and warms: a lid over the belts of high pressure. Air that is lifted cools.
                    float lifting = Math.Max(s * 0.0625f, 0f);
                    HighWarm[i] += (AirRules.HighSinks * sinking / (1.5f + sinking) - AirRules.HighLifts * lifting / (3f + lifting)) * per / 1.5f;
                }
        }

        /// <summary>
        /// Pressure over the whole planet but for the lows: the belts, air warmer or colder than its belt, and the ground's
        /// daily warmth. Kept so that its slope for a radian is the push on the air in m/s2, whatever the planet's size: the
        /// same picture on a planet twice as large then has the same winds.
        /// </summary>
        private void PressureBefore()
        {
            Mean(Warm, CWarm);
            Array.Copy(CWarm, CSmooth, CN);
            Smooth(CSmooth, CW, CH, CCos, 0.07f, 2);

            // The mean of each belt of latitude about the sun's axis, in thirty-six belts, eased between.
            Array.Clear(_zone, 0, _zone.Length); Array.Clear(_zoneN, 0, _zoneN.Length);
            double all = 0, area = 0;
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW; float at = (_latC[i] / (float)Math.PI + 0.5f) * 35.999f; int k = (int)at; float f = at - k, w = CCos[y];
                    _zone[k] += CSmooth[i] * w * (1f - f); _zoneN[k] += w * (1f - f); _zone[k + 1] += CSmooth[i] * w * f; _zoneN[k + 1] += w * f;
                    all += CSmooth[i] * w; area += w;
                }
            float globe = (float)(all / area);
            for (int k = 0; k < 38; k++) _zone[k] = _zoneN[k] > 0f ? _zone[k] / _zoneN[k] : globe;

            for (int i = 0; i < CN; i++)
            {
                float at = (_latC[i] / (float)Math.PI + 0.5f) * 35.999f; int k = (int)at; float f = at - k;
                float zone = _zone[k] + (_zone[k + 1] - _zone[k]) * f;
                float warmer = CSmooth[i] - (globe + (zone - globe) * BeltShare);         // where there are belts they already stand for the warmth of their latitude
                warmer /= (float)Math.Sqrt(1f + warmer * warmer / (AirRules.WarmMost * AirRules.WarmMost));
                CPress[i] = _beltC[i] - AirRules.WarmLow * (warmer + Tide[i]);
                CPressUp[i] = AirRules.WarmHigh * CSmooth[i] + 0.4f * CPress[i];
            }

            Spread(CPress, PressLow);
            Spread(CPressUp, PressUp);

            // The wind higher up on the coarse map: what steers the lows and carries the upper air.
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW;
                    int l = (x - 1) & (CW - 1), r = (x + 1) & (CW - 1), turn = (x + CW / 2) & (CW - 1);
                    float ge = (CPressUp[r + y * CW] - CPressUp[l + y * CW]) / (2f * CStep * CCos[y]);
                    float up = y > 0 ? CPressUp[x + (y - 1) * CW] : CPressUp[turn], down = y < CH - 1 ? CPressUp[x + (y + 1) * CW] : CPressUp[turn + y * CW];
                    float gn = (up - down) / (2f * CStep);
                    Balance(-ge, -gn, _fC[i], AirRules.RubUpper, AirRules.RubUpperMore, out float ve, out float vn);
                    float soft = By.Wind / (float)Math.Sqrt(1f + (ve * ve + vn * vn) / (40f * 40f));
                    CSteerE[i] = ve * soft; CSteerN[i] = vn * soft;
                    // The upper air itself goes only along the lines of pressure: what flows across them up there sinks and comes back below.
                    float g = (float)Math.Sqrt(ge * ge + gn * gn), s = (float)Math.Sqrt(ve * ve + vn * vn), rub = AirRules.RubUpper + AirRules.RubUpperMore * s, across = rub / (rub * rub + _fC[i] * _fC[i] + 1e-12f);
                    CAlongE[i] = (ve + ge * across) * soft; CAlongN[i] = (vn + gn * across) * soft;
                }
        }

        private void LiveLowsBefore()
        {
            int keep = 0;
            for (int n = 0; n < LowCount; n++)
            {
                Low low = Lows[n];
                float size = low.Size * Sizes;
                Axes(low.At, out Vector3 east, out Vector3 north);
                // What it has to feed on: how much warmer one side of it is than the other, and how warm and wet its air is.
                float sum1 = 0f, damp = 0f, warm = 0f, heat = 0f;
                for (int ring = 0; ring < 3; ring++)
                {
                    float d = size * (1f + 0.75f * ring), a = 0f, b = 0f;
                    for (int k = 0; k < 8; k++)
                    {
                        Vector3 p = Vector3.Normalize(low.At + (east * RingCos[k] + north * RingSin[k]) * d);
                        Place(p, W, H, out float px, out float py);
                        float t = At(Warm, W, H, px, py);
                        a += t * RingCos[k]; b += t * RingSin[k];
                        if (ring < 2) { int i = Math.Min(Math.Max((int)(py + 0.5f), 0), H - 1) * W + (((int)(px + 0.5f)) & (W - 1)); warm += t / 16f; damp += Damp[i] / 16f; heat += (Heat[i] * AirHeats[i] * (1f - 0.5f * AirWater[i])) / 16f; }
                    }
                    sum1 += (float)Math.Sqrt(a * a + b * b) * 0.25f / 3f;
                }
                float contrast = sum1 / 4f, moist = Sat((warm - 20f) / 8f) * Sat((damp - 8f) / 5f), hot = Sat((heat - 0.25f) / 0.35f);
                float fed = low.Contrast * Math.Min(contrast, 1.6f) + low.Moist * 1.3f * moist + low.Heat * 0.9f * hot;
                // Its own air is wound up and mixed as it turns: after some three turns there is little left in it to feed on.
                float used = low.Turns / AirRules.LowMixes; fed *= (float)Math.Exp(-used * used);
                low.Fed = fed;
                float v = Math.Max(low.Want * low.Grown * By.LowsStrength * By.Wind, 8f), turn = 6.2832f * size * R / v;      // seconds for its wind to go round once
                low.Turns += Dt / turn; low.Age += Dt;
                low.Grown += low.Grown * (AirRules.LowGrows * fed * (1f - low.Grown) - AirRules.LowFades) * Dt / turn;
                low.Grown = Math.Min(low.Grown, 1f);

                Vector3 go = WindAt(CSteerE, CSteerN, low.At) * AirRules.Steer;
                go *= 1f / (float)Math.Sqrt(1f + go.LengthSquared() / (14f * 14f));
                float lat = Vector3.Dot(low.At, Sun.Axis); Vector3 poleward = Sun.Axis * Math.Sign(lat); poleward -= low.At * Vector3.Dot(poleward, low.At);
                go += poleward * (AirRules.LowDrift * low.Grown * BeltShare * (1f - Ease(0.7f, 0.9f, Math.Abs(lat))));
                low.At = Vector3.Normalize(low.At + go * (Dt / R));
                low.Best = Math.Max(low.Best, low.Want * Ease(0f, 1f, low.Grown));
                if (low.Grown > 0.06f) Lows[keep++] = low; else Died?.Invoke(low);
            }
            LowCount = keep;
            BearBefore();
        }

        /// <summary>New lows: how ready each part of the planet is for one, and the draw for whether, where and how large. Two draws a step whatever comes of them, and more when one is born.</summary>
        private void BearBefore()
        {
            // The chance is the same whatever the step: so many in a crossing for so much ready ground.
            double sum = 0; float per = AirRules.Births * Dt / Crossing / (4f * (float)Math.PI) * BirthsFor(By.LowsLikely);
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW, l = (x - 1) & (CW - 1), r = (x + 1) & (CW - 1), turn = (x + CW / 2) & (CW - 1);
                    float te = (CWarm[r + y * CW] - CWarm[l + y * CW]) / (2f * CStep * Math.Max(CCos[y], 0.1f));
                    float tn = ((y > 0 ? CWarm[x + (y - 1) * CW] : CWarm[turn]) - (y < CH - 1 ? CWarm[x + (y + 1) * CW] : CWarm[turn + y * CW])) / (2f * CStep);
                    float contrast = (float)Math.Sqrt(te * te + tn * tn) / 55f, sinLat = Math.Abs((float)Math.Sin(_latC[i]));
                    float spins = SpinRate > 0f ? Sat((sinLat - 0.12f) / 0.3f) * Sat((1f - sinLat) / 0.08f) : 0.3f;
                    float front = Math.Min(contrast * contrast, 4f) * spins;
                    // Down the far side of high ground: the wind higher up goes down the slope at so many m/s.
                    float lee = Sat(-(CSteerE[i] * _cRiseE[i] + CSteerN[i] * _cRiseN[i]) / 1.2f) * Sat(contrast * 1.5f) * spins;
                    float moist = Sat((CWarm[i] - 21f) / 7f) * Sat((CDamp[i] - 9f) / 5f) * Sat((sinLat - 0.05f) / 0.12f);
                    float hot = Sat((CHeat[i] - 0.4f) / 0.3f) * Sat((CWarm[i] - 18f) / 10f);
                    float rate = front + 0.8f * lee + 0.5f * moist + 0.3f * hot;
                    if (rate > 0f)
                    {
                        Vector3 n = CWay(x, y);
                        for (int k = 0; k < LowCount && rate > 0f; k++)
                        {
                            float d2 = (n - Lows[k].At).LengthSquared() / (Lows[k].Size * Lows[k].Size * Sizes * Sizes + 1e-9f);
                            if (d2 < 36f) rate *= Sat((d2 - 5f) / 20f);
                        }
                    }
                    CRate[i] = rate; _kindA[i] = front + 0.8f * lee; _kindB[i] = 0.5f * moist; _kindC[i] = 0.3f * hot;
                    sum += rate * CCos[y] * CStep * CStep;
                }
            double want = Draw(), where = Draw(); ReadyFor = sum;
            if (want >= sum * per || LowCount >= Lows.Length) return;
            double pick = where * sum;
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW; pick -= CRate[i] * CCos[y] * CStep * CStep;
                    if (pick > 0) continue;
                    Vector3 at = CWay(x, y); Axes(at, out Vector3 e, out Vector3 n);
                    at = Vector3.Normalize(at + e * (float)((Draw() - 0.5) * CStep * CCos[y]) + n * (float)((Draw() - 0.5) * CStep));
                    float all = _kindA[i] + _kindB[i] + _kindC[i] + 1e-6f, a = _kindA[i] / all, b = _kindB[i] / all, c = _kindC[i] / all;
                    float f = Vector3.Dot(at, _spin);
                    var low = new Low { At = at, Born = at, Contrast = a, Moist = b, Heat = c, Grown = 0.2f };
                    low.Size = MathHelper.Clamp(AirRulesBefore.LowSize * (float)Math.Exp(AirRules.LowSpread * Bell()) * (a + 0.6f * b + 0.8f * c), 0.02f, 0.16f);
                    low.Want = MathHelper.Clamp(AirRules.LowWind * (float)Math.Exp(AirRules.LowWindSpread * Bell()) * (a + 1.35f * b + 0.5f * c), 4f, 34f);
                    low.Way = Math.Abs(f) > 1e-7f ? Math.Sign(f) : Draw() < 0.5 ? -1f : 1f;
                    Lows[LowCount++] = low; BornSoFar++;
                    return;
                }
        }

        // Depths that a cold front raises the lid by here: the same as in the step (GroundBand), from what that step found.
        private float RaisesBefore(int i)
        {
            float cold = Comes[i] > 0f ? Comes[i] / AirRules.ComesBy : 0f; cold *= cold; cold = cold * cold / (1f + cold * cold);
            return AirRulesBefore.FrontRaises * Math.Min(By.Instability, 1f) * cold * Sat(0.5f - 1.5f * Under[i]) * Damp[i] * Richer[i];
        }

        /// <summary>The weather as everything else is told of it: every number of every cell, from what the last step found.</summary>
        private void TellBefore(Condition[] cells)
        {
            Spread(CSteerE, _upE, windComponent: true);
            Spread(CSteerN, _upN, windComponent: true);
            Dips(); Level();
            float D = Depth, tall = D / 5700f, perLid = 1f / Math.Max(By.Lid, 0.1f), lifts = 7f * (float)Math.Sqrt(Gravity / 9.81f / Math.Max(Density, 0.05f));
            Bands(cy =>
            {
                for (int i = cy * 4 * W, end = i + 4 * W; i < end; i++)
                {
                    Condition c;
                    float land = Math.Max(Region[i], 0f), cover = Cover[i], layered = Layer[i], fog = Fog[i], rises = Rises[i], high = HighCover[i], under = Under[i];
                    float east = CloudE[i], north = CloudN[i], wind = (float)Math.Sqrt(east * east + north * north), ge = GroundE[i], gn = GroundN[i], blow = (float)Math.Sqrt(ge * ge + gn * gn);
                    float warms = AirRules.Swing * By.Heat * AirHeats[i] * (Heat[i] - 0.3f), full = Full(Ts[i]), rh = Math.Min(Damp[i] / full, 1f), fogs = Ease(0.04f, 0.3f, _fogs[i]);

                    // The air mass at the low ground's height, with nearly half of what the sun has put on the ground just now.
                    c.Air = Warm[i] + 0.45f * warms;
                    c.Freeze = land + (c.Air - Colder[i]) * D / 65f;                // (Conditions.FreezeHeight, from the land round here up)
                    float warm = Sat((c.Air - Colder[i] + 10f) / 40f);

                    // Heights: how far over the land the cloud would begin, and how deep it is; then the level its base keeps to (see Level). Only fog lies on the land itself, a shallow sheet by itself; or it fills the air between the land and a deck of layered cloud, which stays as high as it is.
                    float over = OverLand(i), country = Country[i], level = _level[i], floor = Floor[i] + 0.0026f * D, alone = fogs * (1f - _sheet[i]);
                    float dry = DryOf(rh, HighDampF[i], cover, fog, Arid[i], fogs);
                    float lid = level + Math.Max(Mixed[i] * AirRules.LidOver - over, 0.04f * D * (1f + cover)) * Deeper(dry, Arid[i]) * perLid; lid += (floor + 0.0374f * D - lid) * alone;
                    Over[i] = over + (0.0026f * D - over) * fogs;
                    c.Base = level + (floor - level) * (floor < level ? fogs : alone);      // (a high valley whose floor is over a deck's own level stands in the deck: the deck is not raised to it)
                    c.Top = Math.Max(0.5f * country + D * (0.80f + 0.30f * warm), Math.Max(level, c.Base) + 0.35f * D);
                    // (A lid that moist air has deepened (Deeper) still leaves an eighth of the depth over it, for what gets through to go on into.)
                    c.Lid = Math.Max(Math.Min(lid, c.Top - 0.12f * D), c.Base + 0.03f * D);
                    if (c.Top > Ends)
                        c.Top = Math.Max(Ends, c.Lid + 0.05f * D);
                    c.Lid = Math.Max(c.Lid, Math.Min(c.Lid + D * RaisesBefore(i) * perLid * (1f - fogs), c.Top - 0.15f * D));      // (before a cold front; and what breaks through there still has room over it)

                    // (Quite full only where the sky round about is full too, so that a sheet ends in lumps and gaps over a few kilometres and not in an upright wall.)
                    c.Low = Math.Max(Math.Min(cover, 0.92f + 0.08f * Ease(0.6f, 0.97f, _inner[i])), fog);
                    c.Steady = Sat(Steady[i] * By.Rain);
                    // (Where steady rain falls the cloud is at least as much of one piece as it rains hard: a band of rain can be narrower than what `_sheet` is evened out over.)
                    c.Layered = Math.Max(Math.Max(_sheet[i], c.Steady), 0.2f * Sat((TopFull[i] - 0.9f) * 5f) * (1f - Sat(rises)));
                    float deep = level + Math.Min(D * (0.06f + 0.65f * _deep[i]), 0.8f * (c.Top - level));
                    c.Deck = Math.Max(deep + (c.Lid - deep) * alone - c.Base, 0.03f * D);

                    // Cold air over warm wet ground boils in open rings; a wide sheet under sinking air that nothing heats lies in closed ones.
                    float open = Sat(under * 1.5f) * Sat(AirWater[i] * 1.5f) * Sat((wind - 4f) / 6f), closed = Sat((cover - 0.5f) * 2.5f) * Sat(0.3f + Sinks[i] - under) * (1f - Sat(rises * 1.2f));
                    c.Open = open * (1f - closed) - closed * (1f - fogs);

                    c.Rising = rises;
                    c.Unstable = Breaks[i];
                    c.Rows = Ease(5f, 10f, wind) * (1f - Ease(24f, 36f, wind)) * Sat(rises * 1.5f) * (1f - Sat((rises - 1.6f) / 0.8f)) * (1f - c.Layered);
                    c.Dry = dry;

                    c.High = high;
                    c.HighDeep = D * (0.04f + 0.16f * high);
                    c.HighBase = Math.Max(Math.Min(0.5f * country + D * (0.72f + 0.08f * warm), c.Top - c.HighDeep), c.Base + c.Deck + 0.02f * D);

                    float r = blow * (1f + 0.35f * Math.Min(rises, 1.5f)) / (lifts * (1f + Land.Rough[i])),     // (rising air brings the wind from higher up down in gusts)
                          loose = Land.Dust[i] * (1f - Sat(3f * Soil[i])) * (1f - Land.Frozen[i]);
                    c.Dust = r > 1f && loose > 0f && By.Dust > 0f ? LiftDustBefore(r, loose, By.Dust, rh, Shelter(i)) : 0f;

                    c.Drizzle = Sat(Drizzle[i] * By.Rain);
                    c.Snow = Sat((1.5f - Ts[i]) * 0.5f);                            // (Land.Cold)

                    c.WindE = east; c.WindN = north;
                    c.ShearE = _upE[i] - 0.75f * east; c.ShearN = _upN[i] - 0.75f * north;
                    c.Press = Math.Max(Math.Min((PressLow[i] + _dips[i]) * 1000f, 100f), -100f);       // (held to its range: with every control at its most a low went a little past it)
                    cells[i] = c;
                }
            });
        }

        private static float LiftDustBefore(float ratio, float loose, float amount, float rh, float shelter)
        {
            if (amount <= 0f || loose <= 0f || ratio <= 1f || rh >= 0.95f) return 0f;
            // At low settings require stronger gusts as well as less dust.
            // Bound the cubic before scaling so a very fast wind cannot
            // silently turn a 0.07 storm setting into a full-strength wall.
            ratio *= (0.45f + 0.55f * Sat(amount)) * (1f - 0.45f * shelter);
            if (ratio <= 1f) return 0f;
            float dry = 1f - Ease(0.60f, 0.95f, rh);
            float lifted = Sat(loose * (ratio * ratio * ratio - ratio) / 12f);
            return Sat(lifted * amount * dry);
        }
    }
}
