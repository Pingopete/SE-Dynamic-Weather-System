using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using static WeatherSurfaces.Globe;
using Which = System.Numerics.Vector<int>;
using V = System.Numerics.Vector<float>;
using Vector3 = VRageMath.Vector3;
using Vector4 = System.Numerics.Vector4;

namespace WeatherSurfaces
{
    // The slow parts of a step again, worked out for eight cells at a time.
    //
    // Every sum here is the one that stands in the model's own files (AirModel.Step.cs, AirModel.Winds.cs, Carry.cs), in the same
    // order, so that what comes out is the same number for number: there it is written to be read and changed, here to be quick. A
    // change of a rule is made there first and then here; tools\state-check.ps1 -New runs both beside each other and says in
    // which field they part. (Until it has been made here too, Plain = true runs the model as it stands there.)
    //
    // The processor does eight sums at once through System.Numerics.Vectors, which the game ships and uses itself. Where that is not
    // to be had, or goes by fours, the plain form runs.
    internal sealed unsafe partial class AirModel
    {
        /// <summary>For the checks, and while a rule is being changed: the plain form of every part, whatever the processor can do.</summary>
        public static bool Plain;

        private static readonly bool EightWide = Eight();

        /// <summary>The quick form runs.</summary>
        public static bool Wide => EightWide && !Plain && AirRules.TryPlain == 0f;

        private static bool Eight()
        {
            try
            {
                return Asked();
            }
            catch (Exception)
            {
                return false;       // (the assembly is not there)
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Asked()
        {
            return Vector.IsHardwareAccelerated && V.Count == 8;
        }

        // ---- small sums ------------------------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static V Of(float* at) { return *(V*)at; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Into(float* at, V v) { *(V*)at = v; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static V Sat8(V v) { return Vector.Min(Vector.Max(v, V.Zero), V.One); }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static V If(Which which, V then, V otherwise) { return Vector.ConditionalSelect(which, then, otherwise); }

        // Full (AirModel.cs) for eight at once. `hand` is room for twenty-four numbers.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static V Full8(V t, float* table, float* hand)
        {
            V at = Vector.Min(Vector.Max((t + new V(70f)) * new V(10f), V.Zero), new V(1400f));
            Which k = Vector.ConvertToInt32(at);
            int* ks = (int*)hand;
            *(Which*)ks = k;
            float* lo = hand + 8, hi = hand + 16;
            float* p = table + ks[0]; lo[0] = p[0]; hi[0] = p[1];
            p = table + ks[1]; lo[1] = p[0]; hi[1] = p[1];
            p = table + ks[2]; lo[2] = p[0]; hi[2] = p[1];
            p = table + ks[3]; lo[3] = p[0]; hi[3] = p[1];
            p = table + ks[4]; lo[4] = p[0]; hi[4] = p[1];
            p = table + ks[5]; lo[5] = p[0]; hi[5] = p[1];
            p = table + ks[6]; lo[6] = p[0]; hi[6] = p[1];
            p = table + ks[7]; lo[7] = p[0]; hi[7] = p[1];
            V a = Of(lo), b = Of(hi);
            return a + (b - a) * (at - Vector.ConvertToSingle(k));
        }

        // Eight cells' worth added to the sums of the two coarse cells they lie in, one after another as the plain form adds them.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Add8(float* sums, V v, float* hand)
        {
            Into(hand, v);
            float a = sums[0], b = sums[1];
            a += hand[0]; b += hand[4];
            a += hand[1]; b += hand[5];
            a += hand[2]; b += hand[6];
            a += hand[3]; b += hand[7];
            sums[0] = a; sums[1] = b;
        }

        // ---- the physics of every cell (GroundBand, AirModel.Step.cs) --------------------------------------------------

        private void GroundWide(int cy, Vector3 sun, bool keep, float dt)
        {
            bool moves = dt > 0f, dayLong = Sun.Day > 0;
            float D = Depth, tall = D / 5700f, scale = AirRules.Scale * tall, perScale = 1f / scale, perD = 1f / D, heatBy = By.Heat, day = DayShare * AirRules.HourWarms * heatBy, per = dt / Crossing;
            float grow = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.07 * Sun.Day : 1200.0)) : 0f, sinks = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.06 * Sun.Day : 1200.0)) : 0f;
            float takes = per / AirRules.AirTakes, gives = per / AirRules.GivesOff, chillGone = dt / (2400f * (float)Math.Sqrt(tall)), dews = Math.Min(per * 16f, 0.5f), holds = Holds, swing = AirRules.Swing * heatBy, perFull = 1f / (AirRules.CloudFull - AirRules.CloudFrom);
            float perLid = By.LidHigh, lidWarms = By.LidWarms, keeps = AirRules.StormsKeep * Math.Min(By.Rising, 1f), perComes = 1f / AirRules.ComesBy, raisesBy = Math.Min(By.Instability, 1f), storms = By.Storms;
            float source = AirRules.TrySource > 0f ? By.Moisture * By.Moisture * By.Moisture : 1f;
            const float room = 0.86f;

            V one = V.One, none = V.Zero, two = new V(2f), three = new V(3f), half = new V(0.5f), seventh = new V(1f / 7f), sixteenth = new V(0.0625f);
            V vD = new V(D), vTall = new V(tall), vScale = new V(scale), vPerScale = new V(perScale), vPerD = new V(perD), vHeatBy = new V(heatBy), vDay = new V(day), vPer = new V(per), vGrow = new V(grow), vSinks = new V(sinks);
            V vTakes = new V(takes), vGives = new V(gives), vChillGone = new V(chillGone), vDews = new V(dews), vHolds = new V(holds), vSwing = new V(swing), vPerFull = new V(perFull), vPerLid = new V(perLid), vPerComes = new V(perComes), leastRoom = new V(0.04f * D);
            V byRising = new V(By.Rising), byInstability = new V(By.StormsWorth), byHigh = new V(By.High), byRain = new V(By.Rain);

            float* room1 = stackalloc float[8 * 20];
            float* hand = room1, aBreaks = room1 + 24, aRises = room1 + 32, aThick = room1 + 40, aCover = room1 + 48, aVirga = room1 + 56, aShowers = room1 + 64, aThunder = room1 + 72, aRs = room1 + 96, aHigh = room1 + 104, aFog = room1 + 112, aArid = room1 + 120, aDry = room1 + 128, aLid = room1 + 136, aDeep = room1 + 144, aPours = room1 + 152;
            int* asks = (int*)(room1 + 80);

            fixed (float* table = _full, coarseHeat = CHeat, coarseLift = CLift, coarseRain = CRain, coarseShow = CShow)
            fixed (float* warmA = Warm, dampA = Damp, chillA = Chill, warmKept = WarmKept, dampKept = DampKept, chillKept = ChillKept, warmSince = WarmSince, dampSince = DampSince, chillSince = ChillSince, heatA = Heat, mixedA = Mixed, shadeA = Shade, soilA = Soil)
            fixed (float* airWater = AirWater, airHeats = AirHeats, answers = Answers, colder = Colder, richer = Richer, clime = Clime, mass = Mass, crags = Crags, aridA = Arid, thinsA = Thins, riseE = RiseE, riseN = RiseN)
            fixed (float* conv0 = Conv, front0 = Front, comes0 = Comes, cloudE = CloudE, cloudN = CloudN, groundE = GroundE, groundN = GroundN, highF = HighDampF, highWarm = HighWarmF, sunLag = SunLagF, sinLon = SinLon, cosLon = CosLon)
            fixed (float* outTs = Ts, outCover = Cover, outFog = Fog, outLift = Lift, outRises = Rises, outBreaks = Breaks, outSteady = Steady, outDrizzle = Drizzle, outShowers = Showers, outThunder = Thunder, outFull = TopFull, outBase = BaseOver, outHigh = HighCover, outUnder = Under, outLayer = Layer, outSinks = Sinks)
                for (int y = cy * 4; y < cy * 4 + 4; y++)
                {
                    V sx = new V(Cos[y] * sun.X), sz = new V(Cos[y] * sun.Z), sy = new V(Sin[y] * sun.Y), ny = new V(Cos[y] * sun.Y), sinY = new V(Sin[y]), sunX = new V(sun.X), sunZ = new V(sun.Z);
                    for (int x = 0; x < W; x += 8)
                    {
                        int i = x + y * W, ci = cy * CW + (x >> 2);
                        V thins = Of(thinsA + i), t = Of(warmA + i), q = Of(dampA + i) * thins, ch = Of(chillA + i), heats = Of(airHeats + i), water = Of(airWater + i);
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
                        V broad = one - (one - new V(0.8f) * lift) * (one - new V(0.9f) * front) * (one - new V(AirRules.TryClimbs) * climbs);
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
                        V deepens = Vector.Min(mixed * vPerD * new V(AirRules.StirsDeep), new V(1.2f));
                        V bySun = new V(2.05f) * sunny / Vector.SquareRoot(sunny + new V(0.1f)) * (new V(1f - AirRules.StirsLag) + new V(AirRules.StirsLag) * deepens), stirs = bySun + If(warmed, new V(0.45f) * under, none), rises = stirs + new V(1.3f) * front + pushes + half * lift + half * climbs;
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
                        V goesUp = cover; cover *= one - new V(AirRules.HeapsOpen) * (one - new V(0.7f) * high1) * Sat8(bySun * new V(AirRules.HeapsOpenBy));      // (between heaps that the sun stirs the sky opens, all the more the drier the air above)
                        V ge = Of(groundE + i), gn = Of(groundN + i), blow = Vector.SquareRoot(ge * ge + gn * gn);
                        V still = Sat8((new V(AirRules.FogStill) - blow) * new V(AirRules.FogStillBy)), lies = rs + new V(AirRules.FogNight) * still * water * (one - cover) * (one - Sat8(heat * new V(4f)));
                        V fog = If(Vector.GreaterThan(lies, new V(0.92f)), Sat8((lies - new V(0.92f)) * new V(12f)) * (one - act) * still * (one - half * cover) * (one - arid), none);

                        // ---- what low air is worth, lifted, against the air above it
                        V above = Of(highWarm + i);
                        V over1 = If(Vector.LessThan(warms, none), warms * new V(1f - AirRules.NightKept), warms) - ch;
                        V worth = (t + over1 + (new V(2.5f) + new V(AirRules.FrontFeeds) * line) * q * Of(richer + i)) - (above + new V(2.125f) * Full8(above, table, hand)) - new V(AirRules.AridLid) * arid - new V(lidWarms), feeds = new V(AirRules.DryEats) + new V(AirRules.DampFeeds) * high1;
                        V breaks = If(Vector.BitwiseAnd(Vector.GreaterThan(worth, none), Vector.GreaterThan(feeds, none)), worth * feeds * byInstability / new V(AirRules.BreaksBy), none);
                        breaks = breaks / Vector.SquareRoot(one + breaks * breaks * new V(1f / 2.25f));
                        rises = Vector.Max(rises, Sat8((breaks - new V(0.1f)) / new V(0.2f)) * new V(keeps));

                        // ---- rain
                        V showery = one - new V(0.7f) * Sat8(breaks * (stirs + pushes) * new V(1.2f));
                        V moist = Sat8((top - new V(0.72f)) * new V(4f)) * Sat8((high - new V(0.35f)) * new V(2.5f));
                        V layered = Sat8(new V(2.2f) * (broad - new V(0.12f))) * Sat8((top - new V(0.7f)) * new V(4f)) * showery; cover = Vector.Max(cover, layered); goesUp = Vector.Max(goesUp, layered);
                        V virga = (one - new V(0.75f) * Sat8((baseOver / vTall - new V(800f)) * new V(1f / 1200f))) * (one - new V(0.8f) * arid);
                        V steady = Sat8(new V(AirRules.SteadyBy) * (broad - new V(AirRules.SteadyFrom))) * moist * virga * showery;
                        // (How dry the air round the cloud is, as the conditions tell it, one by one: in moist air heaps grow higher and rain from lower down. What a front raises the lid by goes with the Thunderstorms control too.)
                        Into(aRs, Vector.Min(rs, one)); Into(aHigh, high); Into(aFog, fog); Into(aArid, arid); Into(aCover, cover);
                        for (int n = 0; n < 8; n++) { aDry[n] = DryOf(aRs[n], aHigh[n], aCover[n], aFog[n], aArid[n], Ease(0.04f, 0.3f, aFog[n])); aLid[n] = Deeper(aDry[n], aArid[n]); }
                        V lidOver = mixed * new V(AirRules.LidOver); lidOver = baseOver + (If(Vector.GreaterThan(lidOver, baseOver + leastRoom), lidOver - baseOver, leastRoom) * Of(aLid) + vD * new V(AirRules.FrontRaises * raisesBy) * line * q * Of(richer + i)) * vPerLid;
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
                                    t1 = CellShare(0.11f * aCover[n] * aVirga[n], Thunders(thick1), thick1, u, strong) * CellRule.GoesOn(aBreaks[n]) * storms;
                                }

                                aShowers[n] = s1; aPours[n] = p1; aThunder[n] = t1; aDeep[n] = d1;
                            }

                            showers = Of(aShowers); pours = Of(aPours); thunder = Of(aThunder); deep = Of(aDeep);
                        }

                        V drizzle = cover * Sat8((top - new V(AirRules.DrizzleFrom)) * new V(6f)) * (one - steady) * Sat8((mixed - new V(0.6f) * baseOver) * vPerD * new V(16f)) * (one - Sat8(pours * new V(6f))) * Sat8((cover - new V(AirRules.DrizzleClosed)) * new V(8f));

                        // ---- the sun through the cloud, for the next step
                        V highCover = Sat8((high - new V(AirRules.TryHighFrom)) / new V(AirRules.TryHighFull - AirRules.TryHighFrom)); highCover = AirRules.TryHighRoot > 0f ? one - Vector.SquareRoot(one - highCover) : highCover * highCover * (three - two * highCover);
                        highCover = Vector.Min(highCover * byHigh, one);

                        V slopeRain = new V(AirRules.TrySlopeRain) * Vector.Max(Of(cloudE + i) * Of(riseE + i) + Of(cloudN + i) * Of(riseN + i), none) * new V(Crossing / 4000f) * Sat8((top - new V(0.8f)) * new V(5f));
                        if (AirRules.TrySlopeShown > 0f) { V all = Vector.Max(Sat8((slopeRain - new V(AirRules.TrySlopeShown)) * new V(1f / 1.1f)), steady); slopeRain -= new V(1.1f) * (all - steady); steady = all; }
                        Into(outTs + i, ts); Into(outCover + i, cover); Into(outFog + i, fog); Into(outLift + i, broad); Into(outRises + i, rises); Into(outBreaks + i, breaks); Into(outSteady + i, steady); Into(outDrizzle + i, drizzle); Into(outShowers + i, showers); Into(outThunder + i, thunder);
                        Into(outFull + i, top); Into(outBase + i, baseOver); Into(outHigh + i, highCover); Into(outUnder + i, under); Into(outLayer + i, layered); Into(outSinks + i, sink);
                        if (!moves) continue;

                        V over = Vector.Max(cover, fog);
                        Into(shadeA + i, one - new V(0.72f) * (one - (one - over * (new V(0.75f) + new V(0.25f) * broad)) * (one - new V(0.35f) * highCover)));

                        // ---- what that does to the air
                        V falls = (new V(1.1f) * steady + new V(3.2f) * pours * (half + half * deep) + new V(0.12f) * drizzle + slopeRain) * byRain * new V(AirRules.TryRainDries);     // (by where showers pour, as in AirModel.Step.cs)
                        V heaps = ra * half * rises * goesUp * (new V(0.3f) + breaks) * vPer, upward = heaps + ra * new V(4f) * broad * broad * vPer;
                        Add8(coarseLift + ci, upward * sixteenth, hand); Add8(coarseRain + ci, (steady + new V(1.5f) * pours) * sixteenth, hand); Add8(coarseShow + ci, pours * deep * sixteenth, hand);
                        V lost = (q * (falls + If(Vector.GreaterThan(top, one), new V(1.5f) * (top - one), none)) + q * (one - new V(0.7f) * high1) * new V(AirRules.Dries) * (new V(0.25f) + intoAir + new V(0.8f) * sink + new V(AirRules.HighLandDries) * Vector.Max(Of(colder + i) - new V(AirRules.HighLandFrom), none))) * vPer + heaps * full * new V(AirRules.TryVents);
                        V can = full * vHolds, give = Vector.Min(water * (new V(0.4f) + new V(0.1f) * blow) * (new V(AirRules.GivesDark) + new V(AirRules.GivesSun) * heat) * vGives * new V(source), one);
                        V dq = If(Vector.GreaterThan(can, q), (can - q) * give, none) - If(Vector.GreaterThan(q, full), (q - full) * vDews, none) - lost; dq = If(Vector.LessThan(q + dq, new V(0.05f)), new V(0.05f) - q, dq);
                        V dt2 = (climate - t) * vTakes * (new V(0.6f) + new V(0.6f) * heats);
                        V wet3 = Vector.Min(pours * three, one);
                        V dch = (wet3 * byRain * new V(9f) * (new V(0.35f) + new V(0.65f) * (one - Vector.Min(rs, one))) - ch) * vChillGone; dch = If(Vector.LessThan(ch + dch, none), -ch, dch);

                        q += dq; t += dt2; ch += dch; q /= thins; dq /= thins;
                        if (keep) { Into(warmKept + i, t); Into(dampKept + i, q); Into(chillKept + i, ch); Into(warmSince + i, none); Into(dampSince + i, none); Into(chillSince + i, none); }
                        else { Into(warmSince + i, Of(warmSince + i) + dt2); Into(dampSince + i, Of(dampSince + i) + dq); Into(chillSince + i, Of(chillSince + i) + dch); }
                        Into(warmA + i, t); Into(dampA + i, q); Into(chillA + i, ch);
                        V soil = Of(soilA + i); soil += (Sat8(falls / new V(AirRules.TryRainDries)) * three - soil * (new V(0.25f) + new V(0.8f) * heat)) * vPer; Into(soilA + i, Sat8(soil));
                    }
                }
        }

        // ---- the winds, and where they meet (WindRow and MeetRow, AirModel.Winds.cs) ----------------------------------

        // A row with its last number again before its first, and its first after its last: so the neighbours to the west and to the east of
        // any eight cells lie in one piece. (Gives back where the row begins in it.)
        private static float* Ringed(float* row, float* room)
        {
            for (int x = 0; x < W; x += 8)
                Into(room + 8 + x, Of(row + x));
            room[7] = row[W - 1];
            room[8 + W] = row[0];
            return room + 8;
        }

        // For the rows that have a row to both sides of them: the two at the poles go by the plain form.
        private void WindWide(int y)
        {
            float chillPer = 1000f / R, wind = By.Wind, pe = 1f / (2f * Step * Math.Max(Cos[y], 0.02f)), pn = 1f / (2f * Step), cosY = Cos[y], sinSpin = Sin[y] * _spin.Y;
            int row = y * W;
            V one = V.One, tiny = new V(1e-12f), vPe = new V(pe), vPn = new V(pn), vChill = new V(chillPer), vWind = new V(wind), vRub = new V(AirRules.Rub), vMore = new V(AirRules.RubMore), vCos = new V(cosY), vSpinX = new V(_spin.X), vSpinZ = new V(_spin.Z), vSpinY = new V(sinSpin);
            float* room = stackalloc float[2 * (W + 16)];
            fixed (float* press = PressLow, chill = Chill, forceE = ForceE, forceN = ForceN, turn = Turn, drag = Drag, groundE = GroundE, groundN = GroundN, cloudE = CloudE, cloudN = CloudN, carryE = CarryE, carryN = CarryN, cosLon = CosLon, sinLon = SinLon)
            {
                float* pr = Ringed(press + row, room), cr = Ringed(chill + row, room + W + 16);
                for (int x = 0; x < W; x += 8)
                {
                    int i = x + row;
                    V be = -(Of(pr + x + 1) - Of(pr + x - 1)) * vPe, bn = -(Of(press + i - W) - Of(press + i + W)) * vPn;
                    V ge = Of(forceE + i) + be, gn = Of(forceN + i) + bn, f = Of(turn + i), rub = vRub * Of(drag + i);
                    V chillE = -(Of(cr + x + 1) - Of(cr + x - 1)) * vPe * vChill, chillN = -(Of(chill + i - W) - Of(chill + i + W)) * vPn * vChill, out2 = chillE * chillE + chillN * chillN;
                    Which pushes = Vector.GreaterThan(out2, new V(1e-4f));
                    V k = new V(1.1e-3f) / (one + new V(0.3f) * Vector.SquareRoot(out2));
                    V se = If(pushes, ge + chillE * k, ge), sn = If(pushes, gn + chillN * k, gn);
                    V g = Vector.SquareRoot(se * se + sn * sn);
                    V s = g / Vector.SquareRoot(rub * rub + f * f + vMore * g + tiny), rr = rub + vMore * s, den = vWind / (rr * rr + f * f + tiny);
                    V groundEast = (rr * se - f * sn) * den, groundNorth = (rr * sn + f * se) * den;
                    Into(groundE + i, groundEast); Into(groundN + i, groundNorth);
                    V rc = rr * new V(AirRules.RubCloud); den = vWind / (rc * rc + f * f + new V(1e-9f));
                    V ce = (rc * ge - f * gn) * den, cn = (rc * gn + f * ge) * den, cap = one / (one + (ce * ce + cn * cn) * new V(1f / 3600f));
                    ce *= cap; cn *= cap;
                    Into(cloudE + i, ce); Into(cloudN + i, cn);
                    V bf = vCos * (Of(cosLon + x) * vSpinX + Of(sinLon + x) * vSpinZ) + vSpinY, back = vWind * (new V(0.35f) * rr / (rr * rr + bf * bf + tiny) + new V(0.65f) * cap * rc / (rc * rc + bf * bf + tiny));
                    Into(carryE + i, groundEast * new V(0.35f) + ce * new V(0.65f) - be * back);
                    Into(carryN + i, groundNorth * new V(0.35f) + cn * new V(0.65f) - bn * back);
                }
            }
        }

        private void MeetWide(int y)
        {
            int row = y * W;
            float cos = Math.Max(Cos[y], 0.05f), pe = 1f / (2f * Step * cos), pn = 1f / (2f * Step), tan = Sin[y] / cos, to = Crossing / R;
            V one = V.One, vPe = new V(pe), vPn = new V(pn), vTan = new V(tan), vTo = new V(to), sharp = new V(150f * 150f);
            float* room = stackalloc float[3 * (W + 16)];
            fixed (float* groundE = GroundE, groundN = GroundN, warm = Warm, conv = Conv, front = Front, comes = Comes)
            {
                float* er = Ringed(groundE + row, room), nr = Ringed(groundN + row, room + W + 16), wr = Ringed(warm + row, room + 2 * (W + 16));
                for (int x = 0; x < W; x += 8)
                {
                    int i = x + row;
                    V ux = (Of(er + x + 1) - Of(er + x - 1)) * vPe, vx = (Of(nr + x + 1) - Of(nr + x - 1)) * vPe, uy = (Of(groundE + i - W) - Of(groundE + i + W)) * vPn, vy = (Of(groundN + i - W) - Of(groundN + i + W)) * vPn;
                    V tx = (Of(wr + x + 1) - Of(wr + x - 1)) * vPe, ty = (Of(warm + i - W) - Of(warm + i + W)) * vPn, s2 = tx * tx + ty * ty;
                    Into(conv + i, -(ux + vy - Of(groundN + i) * vTan) * vTo);
                    V f = -(tx * tx * ux + ty * ty * vy + tx * ty * (vx + uy)) * vTo / (s2 + one);
                    Into(front + i, If(Vector.GreaterThan(f, V.Zero), f * s2 / (s2 + sharp), V.Zero));
                    V brings = (Of(groundE + i) * tx + Of(groundN + i) * ty) * vTo; Into(comes + i, If(Vector.GreaterThan(brings, V.Zero), brings, brings * new V(AirRules.WarmCounts)));
                }
            }
        }

        // ---- the lows' push on the air (Push, AirModel.Winds.cs) ---------------------------------------------------------

        private void PushWide()
        {
            V two = new V(2f), one = V.One;
            int* columns = stackalloc int[W];
            for (int x = 0; x < W; x++) columns[x] = x;
            Which round = new Which(W - 1);
            fixed (float* forceE = ForceE, forceN = ForceN, turnA = Turn, cosLon = CosLon, sinLon = SinLon)
            {
                V spinX = new V(_spin.X), spinZ = new V(_spin.Z);
                for (int y = 0; y < H; y++)
                {
                    V cosY = new V(Cos[y]), sinY = new V(Sin[y] * _spin.Y);
                    for (int x = 0; x < W; x += 8)
                    {
                        int i = x + y * W;
                        Into(forceE + i, V.Zero); Into(forceN + i, V.Zero);
                        Into(turnA + i, cosY * (Of(cosLon + x) * spinX + Of(sinLon + x) * spinZ) + sinY);
                    }
                }

                for (int n = 0; n < LowCount; n++)
                {
                    ref Low low = ref Lows[n];
                    float turn = LowsTurn(ref low, out float push);
                    float size = low.Size * Sizes, reach = AirRules.LowReach * size, per = 1f / (size * size), whole = 1f / (AirRules.LowReach * AirRules.LowReach);
                    Vector3 c = low.At; float lat = (float)Math.Asin(VRageMath.MathHelper.Clamp(c.Y, -1f, 1f)), lon = (float)Math.Atan2(c.Z, c.X);
                    int y0 = Math.Max((int)((0.5f - (lat + reach) / Math.PI) * H), 0), y1 = Math.Min((int)((0.5f - (lat - reach) / Math.PI) * H) + 1, H - 1);
                    float span = Math.Abs(lat) + reach >= 1.5f ? (float)Math.PI : (float)Math.Asin(Math.Min(Math.Sin(reach) / Math.Cos(lat), 1.0));
                    int mid = (int)((lon / (2f * Math.PI) + 0.5f) * W), half = Math.Min((int)(span / (2f * Math.PI) * W) + 2, W / 2);
                    // (By eights that begin where the map's columns do. Only the columns that the plain form goes through are touched.)
                    Which from = new Which((mid - half) & (W - 1)), many = new Which(2 * half);
                    int first = (mid - half) & ~7, eights = Math.Min((mid + half - first + 7) >> 3, W / 8);
                    V vX = new V(c.X), vZ = new V(c.Z), vPer = new V(per), vWhole = new V(whole), vPush = new V(push * 2.216f), vSize = new V(size), vTurn = new V(turn);
                    for (int y = y0; y <= y1; y++)
                    {
                        V cosY = new V(Cos[y]), sinY = new V(Sin[y]), sinC = new V(Sin[y] * c.Y), cosC = new V(Cos[y] * c.Y);
                        for (int e = 0; e < eights; e++)
                        {
                            int x = (first + e * 8) & (W - 1), i = x + y * W;
                            V cosX = Of(cosLon + x), sinX = Of(sinLon + x), along = vX * cosX + vZ * sinX, dot = cosY * along + sinC;
                            V x2 = (two - two * dot) * vPer, w = one - x2 * vWhole;
                            Which inside = Vector.BitwiseAnd(Vector.GreaterThan(w, V.Zero), Vector.LessThan(Vector.BitwiseAnd(*(Which*)(columns + x) - from, round), many));
                            if (inside == Which.Zero) continue;
                            w *= w;
                            V g = vPush / (one + x2) * w / vSize, was = Of(turnA + i);
                            Into(forceE + i, Of(forceE + i) + If(inside, g * (vZ * cosX - vX * sinX), V.Zero));
                            Into(forceN + i, Of(forceN + i) + If(inside, g * (cosC - sinY * along), V.Zero));
                            Into(turnA + i, was + If(inside, (vTurn - was) * w, V.Zero));
                        }
                    }
                }
            }
        }

        // ---- smoothing (Globe.Smooth) -----------------------------------------------------------------------------------

        // (It stands before the one of Globe for whoever calls Smooth in this class.)
        private static void Smooth(float[] field, int wide, int tall, float[] cos, float reach, int passes)
        {
            if (Wide) SmoothWide(field, wide, tall, cos, reach, passes);
            else Globe.Smooth(field, wide, tall, cos, reach, passes);
        }

        // Eight rings at a time: first eight rows, each with its own fading, and then eight pairs of opposite meridians.
        private static void SmoothWide(float[] field, int wide, int tall, float[] cos, float reach, int passes)
        {
            float step = (float)(Math.PI / tall), l = reach / (float)Math.Sqrt(2.0 * passes), ky = (float)Math.Exp(-step / l);
            int longest = Math.Max(wide, tall * 2);
            float* ring = stackalloc float[longest * 8], ahead = stackalloc float[longest * 8], ks = stackalloc float[8];
            fixed (float* f = field)
            {
                for (int n = 0; n < passes; n++)
                {
                    for (int y = 0; y < tall; y += 8)
                    {
                        for (int r = 0; r < 8; r++)
                        {
                            float* from = f + (y + r) * wide, to = ring + r;
                            for (int x = 0; x < wide; x++) to[x * 8] = from[x];
                            ks[r] = (float)Math.Exp(-step * Math.Max(cos[y + r], 1e-3f) / l);
                        }

                        Rings(ring, ahead, wide, ks);
                        for (int r = 0; r < 8; r++)
                        {
                            float* to = f + (y + r) * wide, from = ring + r;
                            for (int x = 0; x < wide; x++) to[x] = from[x * 8];
                        }
                    }

                    for (int r = 0; r < 8; r++) ks[r] = ky;
                    for (int x = 0; x < wide / 2; x += 8)
                    {
                        float* a = f + x, b = f + x + wide / 2;
                        for (int y = 0; y < tall; y++) { Into(ring + y * 8, Of(a + y * wide)); Into(ring + (2 * tall - 1 - y) * 8, Of(b + y * wide)); }
                        Rings(ring, ahead, tall * 2, ks);
                        for (int y = 0; y < tall; y++) { Into(a + y * wide, Of(ring + y * 8)); Into(b + y * wide, Of(ring + (2 * tall - 1 - y) * 8)); }
                    }
                }
            }
        }

        private static void Rings(float* v, float* ahead, int n, float* ks)
        {
            float* wholes = stackalloc float[8], norms = stackalloc float[8];
            for (int r = 0; r < 8; r++) { wholes[r] = 1f / (1f - (float)Math.Pow(ks[r], n)); norms[r] = (1f - ks[r]) / (1f + ks[r]); }
            V k = Of(ks), norm = Of(norms), plus = V.Zero, minus = V.Zero;
            for (int i = 0; i < n; i++) plus = plus * k + Of(v + i * 8);
            for (int i = n - 1; i >= 0; i--) minus = minus * k + Of(v + i * 8);
            plus *= Of(wholes); minus *= Of(wholes);
            for (int i = 0; i < n; i++) { plus = plus * k + Of(v + i * 8); Into(ahead + i * 8, plus); }
            for (int i = n - 1; i >= 0; i--) { V one = Of(v + i * 8); minus = minus * k + one; Into(v + i * 8, (Of(ahead + i * 8) + minus - one) * norm); }
        }

        // ---- where the air came from (Carry.Paths, Carry.cs) -------------------------------------------------------------

        // For a row far enough from the poles; those within twelve degrees of one go by the plain form.
        private static void PathsWide(float[] windE, float[] windN, float radius, float dt, float[] fromX, float[] fromY, int y0, int y1)
        {
            float perRow = dt / radius / Step;
            float* hand = stackalloc float[8 * 12];
            int* ixs = (int*)hand, iys = (int*)(hand + 8);
            float* e00 = hand + 16, e10 = hand + 24, e01 = hand + 32, e11 = hand + 40, n00 = hand + 48, n10 = hand + 56, n01 = hand + 64, n11 = hand + 72, ca = hand + 80, cb = hand + 88;
            float* columns = stackalloc float[W];
            for (int x = 0; x < W; x++) columns[x] = x;
            V half = new V(0.5f), one = V.One, far = new V(4096f), vPerRow = new V(perRow);
            Which far1 = new Which(4096), last = new Which(H - 2);
            fixed (float* we = windE, wn = windN, px = fromX, py = fromY, cos = Cos)
                for (int y = y0; y < y1; y++)
                {
                    float c = cos[y];
                    if (c < 0.2f) { Carry.Paths(windE, windN, radius, dt, fromX, fromY, y, y + 1); continue; }
                    V vY = new V(y), vPerColumn = new V(perRow / c);
                    for (int x = 0; x < W; x += 8)
                    {
                        int at = x + y * W;
                        V column = Of(columns + x), hx = column - Of(we + at) * vPerColumn * half, hy = vY + Of(wn + at) * vPerRow * half;
                        Which ix = Vector.ConvertToInt32(hx + far) - far1, iy = Vector.Min(Vector.Max(Vector.ConvertToInt32(hy), Which.Zero), last);
                        V fx = hx - Vector.ConvertToSingle(ix), fy = hy - Vector.ConvertToSingle(iy);
                        *(Which*)ixs = ix; *(Which*)iys = iy;
                        for (int n = 0; n < 8; n++)
                        {
                            int xa = ixs[n] & (W - 1), xb = (ixs[n] + 1) & (W - 1), row = iys[n];
                            float* ea = we + row * W, eb = ea + W, na = wn + row * W, nb = na + W;
                            e00[n] = ea[xa]; e10[n] = ea[xb]; e01[n] = eb[xa]; e11[n] = eb[xb];
                            n00[n] = na[xa]; n10[n] = na[xb]; n01[n] = nb[xa]; n11[n] = nb[xb];
                            ca[n] = cos[row]; cb[n] = cos[row + 1];
                        }

                        V w00 = (one - fx) * (one - fy), w10 = fx * (one - fy), w01 = (one - fx) * fy, w11 = fx * fy;
                        V ve = Of(e00) * w00 + Of(e10) * w10 + Of(e01) * w01 + Of(e11) * w11;
                        V vn = Of(n00) * w00 + Of(n10) * w10 + Of(n01) * w01 + Of(n11) * w11;
                        V cm = Of(ca) + (Of(cb) - Of(ca)) * fy;
                        Into(px + at, column - ve * vPerRow / cm);
                        Into(py + at, vY + vn * vPerRow);
                    }
                }
        }

        // ---- carrying three fields at once (Carry.Cubic, Carry.cs) -----------------------------------------------------

        // The three fields that are carried lie here side by side, cell by cell: warmth, water, chill and nothing. So the sixteen cells
        // round a place are sixteen readings and not forty-eight, and how much each counts for is worked out once.
        // (Laid out afresh at the first step after the fields were kept; and a model put back from a kept state has none yet.)
        private float[] _side;

        private void SideBySide(int y0, int y1)
        {
            fixed (float* to = _side, warm = WarmKept, damp = DampKept, chill = ChillKept)
                for (int i = y0 * W, end = y1 * W; i < end; i++)
                {
                    float* at = to + i * 4;
                    at[0] = warm[i]; at[1] = damp[i]; at[2] = chill[i]; at[3] = 0f;
                }
        }

        private static int Past(int y, out int turn)
        {
            turn = 0;
            if (y < 0) { y = -1 - y; turn = W / 2; }
            else if (y >= H) { y = 2 * H - 1 - y; turn = W / 2; }
            return y;
        }

        // Cubic for the three of them, and what has been put in since added to each, as Advance does.
        private void CarryWide(int y0, int y1)
        {
            const int m = W - 1;
            fixed (float* side = _side, px = _fromX, py = _fromY, warm = Warm, damp = Damp, chill = Chill, warmSince = WarmSince, dampSince = DampSince, chillSince = ChillSince)
            {
                Vector4* f = (Vector4*)side;
                for (int at = y0 * W, end = y1 * W; at < end; at++)
                {
                    float sx = px[at], sy = py[at];
                    int ix = (int)(sx + 4096f) - 4096, iy = (int)(sy + 4096f) - 4096;
                    float fx = sx - ix, fy = sy - iy;
                    int b0 = ix & m, a0 = (b0 - 1) & m, c0 = (b0 + 1) & m, d0 = (b0 + 2) & m;
                    float gx = 1f - fx, gy = 1f - fy;
                    float wx0 = -fx * gx * (gx + 1f) * (1f / 6f), wx1 = (fx + 1f) * gx * (gx + 1f) * 0.5f, wx2 = (fx + 1f) * fx * (gx + 1f) * 0.5f, wx3 = -(fx + 1f) * fx * gx * (1f / 6f);
                    float wy0 = -fy * gy * (gy + 1f) * (1f / 6f), wy1 = (fy + 1f) * gy * (gy + 1f) * 0.5f, wy2 = (fy + 1f) * fy * (gy + 1f) * 0.5f, wy3 = -(fy + 1f) * fy * gy * (1f / 6f);
                    Vector4 p, q, r, s, v;
                    if (iy >= 1 && iy < H - 2)
                    {
                        Vector4* rb = f + iy * W, ra = rb - W, rc = rb + W, rd = rc + W;
                        p = rb[b0]; q = rb[c0]; r = rc[b0]; s = rc[c0];
                        v = (ra[a0] * wx0 + ra[b0] * wx1 + ra[c0] * wx2 + ra[d0] * wx3) * wy0 + (rb[a0] * wx0 + p * wx1 + q * wx2 + rb[d0] * wx3) * wy1
                            + (rc[a0] * wx0 + r * wx1 + s * wx2 + rc[d0] * wx3) * wy2 + (rd[a0] * wx0 + rd[b0] * wx1 + rd[c0] * wx2 + rd[d0] * wx3) * wy3;
                    }
                    else
                    {
                        Vector4* ra = f + Past(iy - 1, out int ta) * W, rb = f + Past(iy, out int tb) * W, rc = f + Past(iy + 1, out int tc) * W, rd = f + Past(iy + 2, out int td) * W;
                        p = rb[(b0 + tb) & m]; q = rb[(c0 + tb) & m]; r = rc[(b0 + tc) & m]; s = rc[(c0 + tc) & m];
                        v = (ra[(a0 + ta) & m] * wx0 + ra[(b0 + ta) & m] * wx1 + ra[(c0 + ta) & m] * wx2 + ra[(d0 + ta) & m] * wx3) * wy0 + (rb[(a0 + tb) & m] * wx0 + p * wx1 + q * wx2 + rb[(d0 + tb) & m] * wx3) * wy1
                            + (rc[(a0 + tc) & m] * wx0 + r * wx1 + s * wx2 + rc[(d0 + tc) & m] * wx3) * wy2 + (rd[(a0 + td) & m] * wx0 + rd[(b0 + td) & m] * wx1 + rd[(c0 + td) & m] * wx2 + rd[(d0 + td) & m] * wx3) * wy3;
                    }

                    Vector4 lo = Vector4.Min(Vector4.Min(p, q), Vector4.Min(r, s)), hi = Vector4.Max(Vector4.Max(p, q), Vector4.Max(r, s));
                    v = Vector4.Min(Vector4.Max(v, lo), hi);
                    float w1 = v.Y + dampSince[at], w2 = v.Z + chillSince[at];
                    warm[at] = v.X + warmSince[at]; damp[at] = w1 < 0.05f ? 0.05f : w1; chill[at] = w2 < 0f ? 0f : w2;
                }
            }
        }
    }
}
