using System;
using System.Numerics;
using static WeatherSurfaces.Globe;
using Which = System.Numerics.Vector<int>;
using V = System.Numerics.Vector<float>;
using Vector3 = VRageMath.Vector3;

namespace WeatherSurfaces
{
    // GroundBand (AirModel.Step.cs) for eight cells at a time: every sum is the one that stands there, in the same order, and the reasons for it stand there too. A change is made there first and then here;
    // tools\wide-check.ps1 says in which field the two part.
    //
    // It goes along each row in several passes, each a method of its own, and what one finds for the next lies in a few rows of numbers between them. (As one method it had so many numbers in hand that the
    // compiler kept them all in memory, and it took most of the time the plain form does.)
    internal sealed unsafe partial class AirModel
    {
        // (Whoever keeps the books of a step wants its single sums: they stand in the plain form alone.)
        private void Ground(int cy, Vector3 sun, bool keep, float dt)
        {
            if (Wide && Spent == null && Tally == null && !AirBooks.On) GroundWide(cy, sun, keep, dt);
            else GroundBand(cy, sun, keep, dt);
        }

        // What is the same for every cell of a step.
        private struct GroundBy
        {
            public bool Moves, Writes, Keep;
            public Vector3 Sun;
            public float Tall, Scale, HeatBy, Day, Per, Grow, Sinks, Takes, Gives, ChillGone, Dews, Holds, Swing, PerFull, RaisesBy, Source, Climbs1, Climbs2, HeldUp, HeldDown;
        }

        // The rows between the passes.
        private const int RQ = 0, RWater = W, RInto = 2 * W, RSunny = 3 * W, RWarms = 4 * W, RRs = 5 * W, RRa = 6 * W, RFull = 7 * W, RClimate = 8 * W, RFront = 9 * W, RPushes = 10 * W, RLine = 11 * W, RRunsIn = 12 * W, RClimbs = 13 * W,
            RLifted = 14 * W, RHeld = 15 * W, RBlown = 16 * W, RStirs = 17 * W, RRises = 18 * W, RGoesUp = 19 * W, RBlow = 20 * W, RVirga = 21 * W, RDry = 22 * W, RThick = 23 * W, RPours = 24 * W, RDeep = 25 * W, RFalls = 26 * W, RRows = 27 * W;

        private void GroundWide(int cy, Vector3 sun, bool keep, float dt)
        {
            bool moves = dt > 0f, dayLong = Sun.Day > 0, begins = _begins;
            float tall = Depth / 5700f, heatBy = By.Heat, per = dt / Crossing;
            var by = new GroundBy
            {
                Moves = moves, Writes = moves || begins, Keep = keep, Sun = sun,
                Tall = tall, Scale = AirRules.Scale * tall, HeatBy = heatBy, Day = DayShare * AirRules.HourWarms * heatBy, Per = per,
                Grow = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.07 * Sun.Day : 1200.0)) : 0f, Sinks = moves ? 1f - (float)Math.Exp(-dt / (dayLong ? 0.06 * Sun.Day : 1200.0)) : 0f,
                Takes = per / AirRules.AirTakes, Gives = per / AirRules.GivesOff, ChillGone = dt / (2400f * (float)Math.Sqrt(tall)), Dews = Math.Min(per * 16f, 0.5f), Holds = Holds, Swing = AirRules.Swing * heatBy,
                PerFull = 1f / (AirRules.CloudFull - AirRules.CloudFrom), RaisesBy = Math.Min(By.Instability, 1f), Source = By.Moisture * By.Moisture * By.Moisture,
                Climbs1 = begins ? 1f : 1f - (float)Math.Exp(-dt / (AirRules.TryClimb * tall)), Climbs2 = begins ? 1f : 1f - (float)Math.Exp(-dt / (AirRules.TryRise * tall)),
                HeldUp = begins ? 1f : 1f - (float)Math.Exp(-dt / (AirRules.TryHeldUp * tall)), HeldDown = begins ? 1f : 1f - (float)Math.Exp(-dt / (AirRules.TryHeld * tall))
            };
            float* rows = stackalloc float[RRows];
            for (int y = cy * 4; y < cy * 4 + 4; y++)
            {
                SunRow(y, ref by, rows);
                LiftRow(y, ref by, rows);
                CloudRow(y, ref by, rows);
                WorthRow(y, ref by, rows);
                ShareRow(y, rows);
                RainRow(y, ref by, rows);
                if (moves) AirRow(y, ref by, rows);
            }
        }

        // The ground and the sun, and the air from elsewhere.
        private void SunRow(int y, ref GroundBy by, float* rows)
        {
            int row = y * W, ci = (y >> 2) * CW;
            Vector3 sun = by.Sun;
            V one = V.One, none = V.Zero, half = new V(0.5f), sx = new V(Cos[y] * sun.X), sz = new V(Cos[y] * sun.Z), sy = new V(Sin[y] * sun.Y), ny = new V(Cos[y] * sun.Y), sinY = new V(Sin[y]), sunX = new V(sun.X), sunZ = new V(sun.Z);
            V swing = new V(by.Swing), heatBy = new V(by.HeatBy), day = new V(by.Day), sixteenth = new V(0.0625f), steep = new V(Steepest * Steepest), steepest = new V(Steepest), most = new V(1.2f);
            float* hand = stackalloc float[24];
            fixed (float* table = _full, coarseHeat = CHeat, thinsA = Thins, warmA = Warm, dampA = Damp, chillA = Chill, heatA = Heat, shadeA = Shade, soilA = Soil, airWater = AirWater, airHeats = AirHeats, answers = Answers, colder = Colder, clime = Clime, mass = Mass, crags = Crags)
            fixed (float* riseE = RiseE, riseN = RiseN, sunLag = SunLagF, sinLon = SinLon, cosLon = CosLon, outTs = Ts, outUnder = Under)
                for (int x = 0; x < W; x += 8)
                {
                    int i = x + row;
                    float* r = rows + x;
                    V t = Of(warmA + i), q = Of(dampA + i) * Of(thinsA + i), ch = Of(chillA + i), heats = Of(airHeats + i), water = Of(airWater + i);
                    water += (one - water) * new V(0.6f) * Of(soilA + i);
                    Into(r + RQ, q); Into(r + RWater, water);

                    V cl = Of(cosLon + x), sl = Of(sinLon + x), up = sx * cl + sz * sl + sy, gE = Of(riseE + i), gN = Of(riseN + i), g2 = gE * gE + gN * gN;
                    Which over = Vector.GreaterThan(g2, steep);
                    V cap = If(over, steepest / Vector.SquareRoot(g2), one);
                    gE *= cap; gN *= cap; g2 = If(over, steep, g2);
                    V sunE = cl * sunZ - sl * sunX, sunN = ny - sinY * (cl * sunX + sl * sunZ);
                    up = If(Vector.GreaterThan(up, none), Vector.Max((up - gE * sunE - gN * sunN) / Vector.SquareRoot(one + g2), none), none);
                    V heat = Of(heatA + i);
                    if (by.Moves) { heat += (up * Of(shadeA + i) - heat) * Of(answers + i); Into(heatA + i, heat); }
                    V ground = t - Of(colder + i), warms = swing * heats * (heat - new V(0.3f)), ts = ground + warms - ch, ta = ground + new V(0.45f) * warms - ch;
                    V full = Full8(ts, table, hand);
                    Into(outTs + i, ts); Into(r + RWarms, warms); Into(r + RFull, full); Into(r + RRs, Vector.Min(q / full, most)); Into(r + RRa, Vector.Min(q / Full8(ta, table, hand), most));
                    V into = heat * heats * (one - new V(0.45f) * water) * heatBy;
                    Add8(coarseHeat + ci + (x >> 2), into * sixteenth, hand);
                    Into(r + RSunny, If(Vector.GreaterThan(into, new V(0.02f)), (into - new V(0.02f)) * (one + half * Of(crags + i)), none));
                    Into(r + RInto, If(Vector.GreaterThan(into, new V(0.12f)), into - new V(0.12f), none));

                    V hour = Of(sunLag + i) - Of(clime + i); hour = If(Vector.GreaterThan(hour, none), hour / (one + new V(0.35f) * hour), hour);
                    V climate = Of(mass + i) + day * hour, under = (climate - t) * new V(1f / 7f);
                    Into(r + RClimate, climate); Into(outUnder + i, Vector.Max(Vector.Min(under, one), -one));
                }
        }

        // Lift: air that runs together, fronts, slopes, layers that were raised.
        private void LiftRow(int y, ref GroundBy by, float* rows)
        {
            int row = y * W;
            V one = V.One, none = V.Zero, two = new V(2f), three = new V(3f), half = new V(0.5f), heldUp = new V(by.HeldUp), heldDown = new V(by.HeldDown), perComes = new V(1f / AirRules.ComesBy);
            V tryGlide = new V(AirRules.TryGlide), glideSinks = new V(AirRules.TryGlideSinks), layerCalm = new V(AirRules.TryLayerCalm), coldSinks = new V(AirRules.ColdSinks), heldSinks = new V(AirRules.TryHeldSinks), frontLifts = new V(AirRules.FrontLifts);
            fixed (float* conv0 = Conv, front0 = Front, comes0 = Comes, cloudE = CloudE, cloudN = CloudN, riseE = RiseE, riseN = RiseN, glides0 = Glides, loadedA = Loaded, raisedA = Raised, aridA = Arid, outUnder = Under, outLift = Lift, outSinks = Sinks)
                for (int x = 0; x < W; x += 8)
                {
                    int i = x + row;
                    float* r = rows + x;
                    V conv = Of(conv0 + i), lift = If(Vector.GreaterThan(conv, none), conv / (conv + new V(5f)), none), sink = If(Vector.LessThan(conv, none), -conv / (two - conv), none);
                    V front = Of(front0 + i); front = front / (front + three);
                    V cold = Vector.Max(Of(comes0 + i), none) * perComes; cold *= cold; cold = cold * cold / (one + cold * cold);
                    V before = Sat8(half - new V(1.5f) * Of(outUnder + i)), line = cold * before;
                    V blown = Of(cloudE + i) * Of(riseE + i) + Of(cloudN + i) * Of(riseN + i), slope = Vector.Max(Vector.Min(blown * new V(1f / 1.5f), one), -one), climbs = Vector.Max(slope, none);
                    Into(r + RRunsIn, lift); Into(r + RFront, front); Into(r + RLine, line); Into(r + RPushes, frontLifts * line); Into(r + RBlown, blown); Into(r + RClimbs, climbs);
                    V glide = Of(glides0 + i);
                    V lifted = one - (one - new V(0.8f) * lift) * (one - new V(0.9f) * front) * If(Vector.GreaterThan(glide, none), one - tryGlide * glide, one), calm = one - Sat8(layerCalm * Of(loadedA + i));
                    V held = Of(raisedA + i), to = lifted * calm;
                    if (by.Writes) held += (to - held) * If(Vector.GreaterThan(to, held), heldUp, heldDown);
                    V raised = held; held = Vector.Max(held, to);
                    Into(r + RLifted, lifted); Into(r + RHeld, held);
                    V broad = one - (one - Vector.Max(held, lifted)) * (one - new V(0.25f) * climbs);
                    sink = If(Vector.LessThan(slope, none), sink - half * slope, sink); sink += coldSinks * cold * (one - before);
                    sink = If(Vector.LessThan(glide, none), sink - glideSinks * glide, sink);
                    if (by.Moves) raised = If(Vector.GreaterThan(sink, none), raised - raised * Vector.Min(sink * heldDown * heldSinks, one), raised);
                    if (by.Writes) Into(raisedA + i, raised);
                    V arid = Of(aridA + i);
                    Into(outLift + i, broad * (one - new V(0.7f) * arid)); Into(outSinks + i, Vector.Max(sink, new V(0.8f) * arid));
                }
        }

        // How high the air is stirred, how it rises, the cloud and the fog.
        private void CloudRow(int y, ref GroundBy by, float* rows)
        {
            int row = y * W;
            float D = Depth;
            V one = V.One, none = V.Zero, two = new V(2f), three = new V(3f), half = new V(0.5f), four = new V(4f), vD = new V(D), perD = new V(1f / D), scale = new V(by.Scale), perScale = new V(1f / by.Scale), perFull = new V(by.PerFull);
            V night = new V(D * AirRules.SheetNight), grow = new V(by.Grow), sinks = new V(by.Sinks), byRising = new V(By.Rising), deep = new V(AirRules.StirsDeep), less = new V(1f - AirRules.StirsLag), lag = new V(AirRules.StirsLag), gusts = new V(AirRules.TryGust);
            V fills = new V(AirRules.TryFills), fillsFrom = new V(AirRules.TryFillsFrom), fillsArid = new V(AirRules.TryFillsArid), aridDries = new V(AirRules.AridDries), from = new V(AirRules.CloudFrom), sheetFrom = new V(AirRules.SheetFrom), sheetBy = new V(AirRules.SheetBy);
            V opens = new V(AirRules.HeapsOpen), opensBy = new V(AirRules.HeapsOpenBy), fogStill = new V(AirRules.FogStill), stillBy = new V(AirRules.FogStillBy), fogNight = new V(AirRules.FogNight);
            fixed (float* chillA = Chill, heatA = Heat, mixedA = Mixed, shadeA = Shade, aridA = Arid, gustA = Gust, highF = HighDampF, groundE = GroundE, groundN = GroundN, outUnder = Under, outLift = Lift, outSinks = Sinks, outBase = BaseOver, outFull = TopFull, outCover = Cover, outFog = Fog)
                for (int x = 0; x < W; x += 8)
                {
                    int i = x + row;
                    float* r = rows + x;
                    V under = Of(outUnder + i), broad = Of(outLift + i), sink = Of(outSinks + i), water = Of(r + RWater), ch = Of(chillA + i), bright = one - Sat8(Of(heatA + i) * four);
                    Which warmed = Vector.GreaterThan(under, none);
                    V reach = new V(0.06f) + new V(0.40f) * Vector.SquareRoot(Of(r + RInto)) * (one - new V(0.35f) * water) + If(warmed, new V(0.12f) * under, new V(0.03f) * under) + new V(0.08f) * broad - new V(0.10f) * sink;
                    reach = vD * Vector.Min(Vector.Max(reach, new V(0.03f)), new V(0.6f));
                    reach = Vector.Max(reach, night * Sat8((new V(0.55f) - Of(shadeA + i)) * new V(10f)) * bright);
                    V mixed = Of(mixedA + i);
                    if (by.Moves) { mixed += (reach - mixed) * If(Vector.GreaterThan(reach, mixed), grow, sinks); Into(mixedA + i, mixed); }

                    V sunny = Of(r + RSunny), pushes = Of(r + RPushes);
                    V bySun = new V(2.05f) * sunny / Vector.SquareRoot(sunny + new V(0.1f)) * (less + lag * Vector.Min(mixed * perD * deep, new V(1.2f)));
                    V stirs = bySun + If(warmed, new V(0.45f) * under, none), rises = stirs + new V(1.3f) * Of(r + RFront) + pushes + half * Of(r + RRunsIn) + half * Of(r + RClimbs);
                    rises = If(Vector.GreaterThan(ch, new V(0.3f)), rises / (one + new V(0.35f) * ch), rises);
                    rises += gusts * Of(gustA + i);
                    rises = Vector.Min(rises * byRising, three);
                    Into(r + RStirs, stirs + pushes); Into(r + RRises, rises);

                    V high1 = Vector.Min(Of(highF + i), one), act = Vector.Min(rises * new V(1.4f), one), rs = Of(r + RRs), ra = Of(r + RRa), arid = Of(aridA + i);
                    V rb = ra + (rs - ra) * act, thin = Sat8((mixed * perD - new V(0.2f)) * four);
                    Into(outBase + i, If(Vector.LessThan(rb, one), scale * (one - rb), none));
                    V top = ra + (half - new V(0.3f) * thin * (one - high1)) * mixed * perScale * If(Vector.LessThan(ra, one), one, none) + new V(0.22f) * broad * (new V(1f - AirRules.TryShare) + new V(AirRules.TryShare) * ra * new V(1f / 0.7f))
                        + fills * Vector.Max(Of(r + RHeld) - fillsFrom, none) * ra * (one - fillsArid * arid) - new V(0.18f) * sink - aridDries * arid;
                    V cover = Sat8((top - from) * perFull); cover = cover * cover * (three - two * cover);
                    cover *= Vector.Max(new V(0.25f) + new V(0.75f) * act, Sat8((top - sheetFrom) * sheetBy));
                    Into(r + RGoesUp, cover); cover *= one - opens * (one - new V(0.7f) * high1) * Sat8(bySun * opensBy);
                    Into(outFull + i, top); Into(outCover + i, cover);
                    V ge = Of(groundE + i), gn = Of(groundN + i), blow = Vector.SquareRoot(ge * ge + gn * gn);
                    V still = Sat8((fogStill - blow) * stillBy), lies = rs + fogNight * still * water * (one - cover) * bright;
                    Into(r + RBlow, blow);
                    Into(outFog + i, If(Vector.GreaterThan(lies, new V(0.92f)), Sat8((lies - new V(0.92f)) * new V(12f)) * (one - act) * still * (one - half * cover) * (one - arid), none));
                }
        }

        // What low air is worth, lifted, against the air above it; the layers of cloud, the steady rain, and how much room there is under the lid.
        private void WorthRow(int y, ref GroundBy by, float* rows)
        {
            int row = y * W;
            float D = Depth;
            V one = V.One, none = V.Zero, two = new V(2f), three = new V(3f), half = new V(0.5f), four = new V(4f), tall = new V(by.Tall), perD = new V(1f / D), leastRoom = new V(0.04f * D), perLid = new V(By.LidHigh), lidWarms = new V(By.LidWarms), byBreaks = new V(By.StormsWorth);
            V night = new V(1f - AirRules.NightKept), feedsBy = new V(AirRules.FrontFeeds), aridLid = new V(AirRules.AridLid), dryEats = new V(AirRules.DryEats), dampFeeds = new V(AirRules.DampFeeds), breaksBy = new V(AirRules.BreaksBy), climbs1 = new V(by.Climbs1);
            V steadyBy = new V(AirRules.SteadyBy), steadyFrom = new V(AirRules.SteadyFrom), lidOverBy = new V(AirRules.LidOver), lidMoist = new V(AirRules.LidMoist), raises = new V(D * AirRules.FrontRaises * by.RaisesBy), fogsOver = new V(0.3f - 0.04f);
            float* hand = stackalloc float[24];
            fixed (float* table = _full, warmA = Warm, chillA = Chill, mixedA = Mixed, richer = Richer, highF = HighDampF, highWarm = HighWarmF, aridA = Arid, loadedA = Loaded, outLift = Lift, outBase = BaseOver, outFull = TopFull, outCover = Cover, outFog = Fog, outBreaks = Breaks, outLayer = Layer, outSteady = Steady)
                for (int x = 0; x < W; x += 8)
                {
                    int i = x + row;
                    float* r = rows + x;
                    V warms = Of(r + RWarms), above = Of(highWarm + i), over = If(Vector.LessThan(warms, none), warms * night, warms) - Of(chillA + i), line = Of(r + RLine), q = Of(r + RQ), rich = Of(richer + i), arid = Of(aridA + i), high = Of(highF + i);
                    V worth = (Of(warmA + i) + over + (new V(2.5f) + feedsBy * line) * q * rich) - (above + new V(2.125f) * Full8(above, table, hand)) - aridLid * arid - lidWarms, feeds = dryEats + dampFeeds * Vector.Min(high, one);
                    V now = If(Vector.BitwiseAnd(Vector.GreaterThan(worth, none), Vector.GreaterThan(feeds, none)), worth * feeds * byBreaks / breaksBy, none), breaks = Of(loadedA + i);
                    now = now / Vector.SquareRoot(one + now * now * new V(1f / 2.25f));
                    if (by.Writes) { breaks += (now - breaks) * climbs1; Into(loadedA + i, breaks); }
                    Into(outBreaks + i, breaks);

                    V showery = one - new V(0.7f) * Sat8(breaks * Of(r + RStirs) * new V(1.2f)), top = Of(outFull + i), broad = Of(outLift + i), baseOver = Of(outBase + i), cover = Of(outCover + i), fog = Of(outFog + i);
                    V moist = Sat8((top - new V(0.72f)) * four) * Sat8((high - new V(0.35f)) * new V(2.5f));
                    V layered = Sat8(new V(2.2f) * (broad - new V(0.12f))) * Sat8((top - new V(0.7f)) * four) * showery; cover = Vector.Max(cover, layered);
                    Into(outLayer + i, layered); Into(outCover + i, cover); Into(r + RGoesUp, Vector.Max(Of(r + RGoesUp), layered));
                    V virga = (one - new V(0.75f) * Sat8((baseOver / tall - new V(800f)) * new V(1f / 1200f))) * (one - new V(0.8f) * arid);
                    Into(r + RVirga, virga);
                    Into(outSteady + i, Sat8(steadyBy * (broad - half * Vector.Max(Of(r + RHeld) - Of(r + RLifted), none) - steadyFrom)) * moist * virga * showery);

                    V fogs = Sat8((fog - new V(0.04f)) / fogsOver); fogs = fogs * fogs * (three - two * fogs);
                    V dry = Vector.Max(Vector.Min(one - Sat8(new V(0.55f) * Vector.Min(Of(r + RRs), one) + new V(0.45f) * high), one - new V(0.55f) * Vector.Max(cover, fog)), new V(0.8f) * arid * (one - fogs));     // (DryOf)
                    V deeper = one + lidMoist * Sat8((half - dry) * new V(5f)) * (one - arid);        // (Deeper)
                    V lid = Of(mixedA + i) * lidOverBy; lid = baseOver + (If(Vector.GreaterThan(lid, baseOver + leastRoom), lid - baseOver, leastRoom) * deeper + raises * line * q * rich) * perLid;
                    Into(r + RDry, dry); Into(r + RThick, Vector.Min((lid - baseOver) * perD, new V(0.8f)));
                }
        }

        // The share of the ground that has a shower on it, or a thunderstorm: one by one, since most cells have none and the rest want logarithms.
        private void ShareRow(int y, float* rows)
        {
            int row = y * W;
            fixed (float* outCover = Cover, outBreaks = Breaks, outShowers = Showers, outThunder = Thunder)
                for (int x = 0; x < W; x++)
                {
                    int i = x + row;
                    float* r = rows + x;
                    float rises = r[RRises], cover = outCover[i], breaks = outBreaks[i], thick = r[RThick], showers = 0f, pours = 0f, thunder = 0f, deep = 0f;
                    if (rises > 0.35f && cover > 0.02f && breaks + thick > 0.12f)
                    {
                        float u = breaks > 0.05f ? breaks : 0.05f, strong = 1f / (1.05f * rises), rainsFrom = CellRule.RainsFrom(r[RDry]), rains = rainsFrom + Grown, most = 0.42f * cover * r[RVirga], goesOn = CellRule.GoesOn(breaks);
                        deep = thick < rains ? 1f - thick / rains : 0f;
                        showers = CellShare(most, rainsFrom + Seen, thick, u, strong);
                        if (showers > 0f) pours = CellShare(most, rains, thick, u, strong);      // (what cannot get so high cannot get higher)
                        if (goesOn > 0f) thunder = CellShare(0.11f * cover * r[RVirga], Thunders(thick), thick, u, strong) * goesOn;
                    }

                    outShowers[i] = showers; r[RPours] = pours; outThunder[i] = thunder; r[RDeep] = deep;
                }
        }

        // Drizzle and fine rain, rain on slopes, the high cloud, and the sun that all of it lets through at the next step.
        private void RainRow(int y, ref GroundBy by, float* rows)
        {
            int row = y * W;
            V one = V.One, none = V.Zero, perD = new V(1f / Depth), byHigh = new V(By.High), byRain = new V(By.Rain), crossing = new V(Crossing), climbs2 = new V(by.Climbs2);
            V drizzleFrom = new V(AirRules.DrizzleFrom), drizzleClosed = new V(AirRules.DrizzleClosed), tryFine = new V(AirRules.TryFine), highFrom = new V(AirRules.TryHighFrom), highOver = new V(AirRules.TryHighFull - AirRules.TryHighFrom), slopeBy = new V(AirRules.TrySlopeRain), slopeShown = new V(AirRules.TrySlopeShown);
            fixed (float* mixedA = Mixed, shadeA = Shade, highF = HighDampF, loadedRise = LoadedRise, outCover = Cover, outFog = Fog, outFull = TopFull, outLift = Lift, outBase = BaseOver, outLayer = Layer, outSteady = Steady, outDrizzle = Drizzle, outHigh = HighCover, outSlopes = Slopes, outRises = Rises)
                for (int x = 0; x < W; x += 8)
                {
                    int i = x + row;
                    float* r = rows + x;
                    V cover = Of(outCover + i), top = Of(outFull + i), steady = Of(outSteady + i), pours = Of(r + RPours), dryer = one - steady;
                    V pourless = one - Sat8(pours * new V(6f)), closed = Sat8((cover - drizzleClosed) * new V(8f));
                    V drizzle = cover * Sat8((top - drizzleFrom) * new V(6f)) * dryer * Sat8((Of(mixedA + i) - new V(0.6f) * Of(outBase + i)) * perD * new V(16f)) * pourless * closed;
                    V fine = tryFine * cover * Sat8((Of(outLayer + i) - new V(0.3f)) * new V(2.5f)) * Sat8((top - new V(0.75f)) * new V(6f)) * Of(r + RVirga) * dryer * pourless * closed; drizzle = Vector.Max(drizzle, fine);
                    Into(outDrizzle + i, drizzle);

                    V high = Vector.Min((one - Vector.SquareRoot(one - Sat8((Of(highF + i) - highFrom) / highOver))) * byHigh, one);
                    Into(outHigh + i, high);
                    V slopeRain = slopeBy * Vector.Max(Of(r + RBlown), none) * crossing / new V(4000f) * Sat8((top - new V(0.8f)) * new V(5f)), slopes = Vector.Max(Sat8((slopeRain - slopeShown) * new V(1f / 1.1f)) - steady, none);
                    slopeRain -= new V(1.1f) * slopes; steady += slopes;
                    Into(outSlopes + i, slopes); Into(outSteady + i, steady);
                    V risen = Of(loadedRise + i); if (by.Writes) { risen += (Of(r + RRises) - risen) * climbs2; Into(loadedRise + i, risen); }
                    Into(outRises + i, risen);
                    if (!by.Moves) continue;

                    Into(shadeA + i, one - new V(0.72f) * (one - (one - Vector.Max(cover, Of(outFog + i)) * (new V(0.75f) + new V(0.25f) * Of(outLift + i))) * (one - new V(0.35f) * high)));
                    Into(r + RFalls, (new V(1.1f) * steady + new V(1.6f) * (pours * (one - Of(r + RDeep))) + new V(0.12f) * drizzle + slopeRain) * byRain);
                }
        }

        // What all that does to the air.
        private void AirRow(int y, ref GroundBy by, float* rows)
        {
            int row = y * W, ci = (y >> 2) * CW;
            V one = V.One, none = V.Zero, three = new V(3f), half = new V(0.5f), four = new V(4f), sixteenth = new V(0.0625f), per = new V(by.Per), takes = new V(by.Takes), gives = new V(by.Gives), source = new V(by.Source), chillGone = new V(by.ChillGone), dews = new V(by.Dews), holds = new V(by.Holds), byRain = new V(By.Rain);
            V dries = new V(AirRules.Dries), highDries = new V(AirRules.HighLandDries), highFrom = new V(AirRules.HighLandFrom), givesDark = new V(AirRules.GivesDark), givesSun = new V(AirRules.GivesSun), least = new V(0.05f);
            float* hand = stackalloc float[24];
            fixed (float* coarseLift = CLift, coarseRain = CRain, thinsA = Thins, warmA = Warm, dampA = Damp, chillA = Chill, warmKept = WarmKept, dampKept = DampKept, chillKept = ChillKept, warmSince = WarmSince, dampSince = DampSince, chillSince = ChillSince, heatA = Heat, soilA = Soil)
            fixed (float* airHeats = AirHeats, colder = Colder, highF = HighDampF, outBreaks = Breaks, outSteady = Steady, outFull = TopFull, outLift = Lift, outSinks = Sinks)
                for (int x = 0; x < W; x += 8)
                {
                    int i = x + row;
                    float* r = rows + x;
                    V q = Of(r + RQ), ra = Of(r + RRa), full = Of(r + RFull), broad = Of(outLift + i), top = Of(outFull + i), falls = Of(r + RFalls), under = Of(r + RPours) * (one - Of(r + RDeep)), heat = Of(heatA + i);
                    V heaps = ra * half * Of(r + RRises) * Of(r + RGoesUp) * (new V(0.3f) + Of(outBreaks + i)) * per, upward = heaps + ra * four * broad * broad * per;
                    Add8(coarseLift + ci + (x >> 2), upward * sixteenth, hand); Add8(coarseRain + ci + (x >> 2), (Of(outSteady + i) + new V(1.5f) * under) * sixteenth, hand);
                    V lost = (q * (falls + If(Vector.GreaterThan(top, one), new V(1.5f) * (top - one), none)) + q * (one - new V(0.7f) * Vector.Min(Of(highF + i), one)) * dries * (new V(0.25f) + Of(r + RInto) + new V(0.8f) * Of(outSinks + i) + highDries * Vector.Max(Of(colder + i) - highFrom, none))) * per + heaps * full * half;
                    V can = full * holds, give = Vector.Min(Of(r + RWater) * (new V(0.4f) + new V(0.1f) * Of(r + RBlow)) * (givesDark + givesSun * heat) * gives * source, one);
                    V dq = If(Vector.GreaterThan(can, q), (can - q) * give, none) - If(Vector.GreaterThan(q, full), (q - full) * dews, none) - lost; dq = If(Vector.LessThan(q + dq, least), least - q, dq);
                    V t = Of(warmA + i), ch = Of(chillA + i), dt = (Of(r + RClimate) - t) * takes * (new V(0.6f) + new V(0.6f) * Of(airHeats + i));
                    V dch = (Vector.Min(under * three, one) * byRain * new V(9f) * (new V(0.35f) + new V(0.65f) * (one - Vector.Min(Of(r + RRs), one))) - ch) * chillGone; dch = If(Vector.LessThan(ch + dch, none), -ch, dch);

                    V thins = Of(thinsA + i);
                    q = (q + dq) / thins; t += dt; ch += dch; dq /= thins;
                    if (by.Keep) { Into(warmKept + i, t); Into(dampKept + i, q); Into(chillKept + i, ch); Into(warmSince + i, none); Into(dampSince + i, none); Into(chillSince + i, none); }
                    else { Into(warmSince + i, Of(warmSince + i) + dt); Into(dampSince + i, Of(dampSince + i) + dq); Into(chillSince + i, Of(chillSince + i) + dch); }
                    Into(warmA + i, t); Into(dampA + i, q); Into(chillA + i, ch);
                    V soil = Of(soilA + i); soil += (Sat8(falls) * three - soil * (new V(0.25f) + new V(0.8f) * heat)) * per; Into(soilA + i, Sat8(soil));
                }
        }
    }
}
