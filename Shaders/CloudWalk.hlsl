        // The walk through the new cloud: it stands in PSWalk (Sky.cs) in the place of the old weather's walk, and uses what is
        // declared there. (Sky.cs puts this file into its shaders' text where the new weather is on.)
        //
        // The new cloud's shape says at every place how far it is to its surface (CloudIn). The walk goes by that. Outside, a step is
        // as long as it is to the nearest cloud: never less than a share of the ordinary step, never more than the ordinary step.
        // Where a look finds cloud and the last did not, the surface is between the two, as much nearer to the one as that is nearer
        // to it: the walk looks there next, until it has it to within a few metres, and from there goes on in steps that fit the cloud:
        // short where light is lost fast, and each longer than the last. So the same part of the cloud, the few tens of metres under its
        // surface that light comes from, is lit in every pixel and every frame, and the picture has next to no grain. Nothing here goes
        // by chance. (Steps that are set by distance alone land anywhere under the surface, and the new cloud is hard: one pixel was lit at
        // the surface and the next a hundred metres in, in the dark.)
        //
        // The high sheet of ice has no surface, and is walked by itself: in long stretches that begin and end at the same distances from the
        // camera on every line, each asking what the whole of the stretch meets of it. The two walks take turns: the ice is always seen to
        // as far as the other has come, so that what is in front is in front. (Begun wherever the sheet begins, as the map of what can be
        // passed over has it, the stretches of neighbouring lines fell differently, and the sheet was cut into squares.)
        float stepNear = more.z, stepGrow = tuneG.z, mostLooks = more.y;
#ifdef NEAR_RAYS
        // (The map's places are walked finer, with as many more looks allowed: CloudDraw.cs, TestDrawFine.)
        stepNear /= NearFine;
        stepGrow /= NearFine;
        mostLooks *= NearFine;
#endif

        // The air between the camera and the cloud: how much there is out to space along this line, from the camera.
        float airHere = AirOut(-planet.xyz, dir);

        // (How cloud throws light on: the same as for the old cloud.)
        float towards = dot(dir, sun.xyz);
        float onward = 0.64 / pow(max(1.36 - 1.2 * towards, 0.05), 1.5);
        float phase = 0.7 + 0.3 * min(onward / 0.4, 6.0);
        [flatten] if (airy.z != 0.0)                // ("Cloud glow towards sun"; asked first, so that the sum above keeps its last bit where nothing is set)
            phase += (phase - 1.0) * airy.z;
        // Scaling squared chord distance widens the lining without changing its peak.
        float rimDistance = 0.0025 + 1.9 * max(1.0 - towards, 0.0) * tuneB.y;
        float rim = tuneB.x * min(0.00195 / pow(rimDistance, 1.5), 9.0);
        bool byVolume = volNorth.w > 0.5;

        float edge = from, last = to;               // how far along the line the walk has come, and where this stretch of it ends
        bool second = false, inside = false;        // inside: in cloud
        float outAt = from, outBy = 0.0;            // the last place that was clear, and how far it was from there to the cloud
        float hitAt = -1.0, hitBy = 0.0;            // beyond it, a place that is in cloud, and how far inside (less than nothing: none has been found)
        float pace = stepNear, looks = 0.0;         // in cloud: how long the next step is
        float hides = stepNear;                     // and how long a step there is that hides about half of what is behind it (CloudPace, at the last place in cloud)
        float fits = 1e9;                           // the longest step that does not go over the cloud of these blocks: a seventh of the way the line has to go through it
        float iceTo = from, iceSize = 2.0;          // how far along the line the high sheet has been seen to; which of the smaller copies of the map was read for it last (see cloudSize)
        float longer = log2(1.0 + 2.0 * stepGrow);  // (the stretches of the ice: each two ordinary steps long)
        bool lit = false;
        float4 shade = 0.0;                         // the light of the last step that was lit: see below
        float hazes = 0.0;
        float3 warms = 1.0, airLit = 0.0, airFlash = 0.0;
        [loop] for (int k = 0; k < 4096; k++)
        {
            if (through < 0.02 || looks > mostLooks * 3.0)
                break;

            // Whose turn it is. The ice's: when the other walk has passed the end of its next stretch, has come into cloud, or has come to its own end;
            // and when it has passed what the game drew, so that the ice in front of that is in what is set aside below.
            bool ends = edge >= last;
            if (!passed && edge >= really && iceTo >= min(really, last) - 1.0)
            {
                passed = true;
                sumsTo = sums;
                whereTo = where4;
                hazedTo = hazed;
                warmTo = warm4;
                airFrontTo = airFront; flashFrontTo = flashFront; prevATo = prevA; prevFTo = prevF;
                flashedTo = flashed;
                throughTo = through;
                reachedTo = reached;
                countedTo = counted;
            }

            bool beyondIt = !passed && edge >= really;
            float settled = ends ? last : inside ? edge : outAt;
            float iceEnds = (exp2((floor(log2(1.0 + iceTo * stepGrow / stepNear) / longer + 1e-3) + 1.0) * longer) - 1.0) * stepNear / stepGrow;
            bool icy = iceTo < settled - 1.0 && (ends || inside || settled >= iceEnds) || beyondIt;
            if (ends && !icy)
            {
                if (second || beyond <= 0.0)
                    break;
                second = true;
                inside = false;
                last = until;
                edge = again;
                outAt = again;
                outBy = 0.0;
                hitAt = -1.0;
                iceTo = max(iceTo, again);
                continue;
            }

            float at = icy ? iceTo : edge, ordinary = stepNear + stepGrow * at;
#ifdef NEAR_RAYS
            // (From half the looks a line may have, its steps grow, to five times as long at the last: a line that came to its most gave up where it was and let everything behind it
            // through, and whole pieces of a deck seen along its top were holes with sky in them, loose ends 108.)
            // (Along a face that the line grazes, the steps in clear air are held to what fits the cloud, and there it must go on all the same: at least so far, up to twenty times a short step at the last.)
            float late = saturate(2.0 * looks / NearLooksMost - 1.0), hurry = late > 0.0 ? 0.3 * ordinary * exp2(6.0 * late) : 0.0;
            ordinary *= 1.0 + 4.0 * late;
#endif
            [branch] if (icy || (!inside && hitAt < 0.0))
            {
                // Clear air above, below and between clouds: to its end in one go (ClearOn). No step near the cloud goes further than a seventh of the way the line has to go through it.
                float within, size = icy ? iceSize : cloudSize, clear = ClearOn(dir, at, icy ? 1 : 0, size, within);
                bool may = icy ? MayHigh : MayLow;
                if (icy)
                    iceSize = size;
                else
                    cloudSize = size;
                [branch] if (!may)
                {
                    // (Never by more than it is clear for: a step that was made a little longer ended inside the cloud, and that place was taken for its surface.)
                    tally.w += 1.0;
                    clear = max(clear, 1.0);
                    if (icy)
                        iceTo += clear;
                    else
                    {
                        edge += clear;
                        outAt = edge;
                        outBy = 0.0;
                    }

                    continue;
                }

                ordinary = min(ordinary, max(within / 7.0, stepNear));
                if (!icy)
                    fits = ordinary;
            }

            float least = max(ordinary * 0.3, 6.0 * scaled3.x), stride = min(pace, max(last - edge, 1.0));
            // (In cloud a step is looked at where the light that is seen of it comes from: its middle, if it is short; not deeper in than half of what hides a thing, if it is long. A long step
            // from far off was looked at in its dark middle, a short one at its bright surface, and a level sheet seen from orbit had bright rings where the steps were short.)
            // Spend the extra samples only in an occupied nearby cloud.
            if (inside && !icy && edge < localWeather.x)
                stride = min(stride, lerp(28.0, 8.0, LocalWeight(edge)) + 0.18 * edge);
            float t = inside ? edge + min(stride, hides) * 0.5 : edge;
            float3 p = Stood(dir, t) * t, rel = p - planet.xyz;       // (where the place stands, put back up where the game lets the far world down; `t` is still how far off it is seen)
            float upward = 1.0;         // (of a stretch of the ice: 1 if it climbs, -1 if it goes down)
            [branch] if (icy)
            {
                // A stretch of the ice: what is left of it.
                float until2 = min(iceEnds, beyondIt ? min(really, last) : settled);
                until2 = max(until2, iceTo + 1.0);
                if (!passed)
                    until2 = min(until2, max(really, iceTo + 1.0));
                float3 first = Stood(dir, iceTo) * iceTo, other = Stood(dir, until2) * until2;
                float climbs = length(other - planet.xyz) - length(first - planet.xyz);
                t = 0.5 * (iceTo + until2);
                stride = until2 - iceTo;
                iceTo = until2;
                p = 0.5 * (first + other);
                rel = p - planet.xyz;
                upward = climbs < 0.0 ? -1.0 : 1.0;
                LookRise = abs(climbs);
                LookWay = (other - first) * upward;
            }

            float h, rainy, open;
            looks += 1.0;
            tally += inside || icy ? float4(0.0, 1.0, 0.0, 1.0) : float4(1.0, 0.0, 0.0, 1.0);
            // (The one place in the walk where the cloud itself is asked for: the compiler writes the whole of it out afresh wherever it is.)
            // (While the surface is still being looked for the finest edges are left out: they move it by next to nothing.)
            LookSeeks = !inside && !icy;
            AskLow = !icy;
            AskHigh = icy;
            IceView = icy;
            float d = Cloud(p, through > 0.25 && (inside || icy || hitAt >= 0.0), t, h, rainy, open), deep = CloudIn;
            IceView = false;
            LookSeeks = false;
            float3 looked = LookTint;
            LookRise = 0.0;
            [branch] if (icy)
            {
                // (Left out only where all of the stretch together could not be seen. Ice is thin and the stretches are long: by how thin it is alone, every fibre ended in a hard rim.)
                if (d * 0.008 * ground.w * stride <= 0.0005)
                    continue;
                // (Its light is asked for in the middle of what it has of the sheet, or, where the ice is so thick that it is not seen through, half as far in as hides a thing: by the
                // towers an anvil was dark from above. From orbit the middle of the stretch itself is kilometres over the sheet or under it, by turns: the sheet had bright rings round the point below the camera.)
                float halfIn = 0.5 * IceLong * stride, seenTo = 0.35 * max(IceLong, 0.01) / (0.008 * ground.w * d), off = clamp(IceOff * upward - max(halfIn - seenTo, 0.0) / stride, -0.5, 0.5);
                p += LookWay * (off * upward);
                rel += LookWay * (off * upward);
                t += stride * off;
            }
            else
            {
                if (d <= 0.002)
                {
                    // Clear here: on, by as far as it is to the nearest cloud.
                    inside = false;
                    outAt = t;
                    ordinary = min(ordinary, max(fits, stepNear));
                    outBy = clamp(-deep, 1.0, ordinary);
                    edge = t + max(clamp(-deep * 0.9, min(least, ordinary), ordinary), CloudFree);
#ifdef NEAR_RAYS
                    edge = max(edge, t + hurry);
#endif
                    // (There is cloud a little way on already: between here and there, then.)
                    if (hitAt > t)
                        edge = hitAt - t > 0.15 * pace ? lerp(t, hitAt, clamp(outBy / (outBy + hitBy), 0.1, 0.9)) : hitAt;
                    else
                        hitAt = -1.0;
                    // (Where an even share of cloud lies ahead, under here or over here, the next look is in the middle of it, or just before what the line ends at: in steps that fit all the cloud of these blocks a line went over
                    // a thin sheet in one place and met it in the next, and thin decks seen from far had straight gaps and rows of dots.)
                    float slope = dot(dir, rel) / length(rel), over = slope < 0.0 ? -ThinHas.x : -ThinHas.y;
                    if (ThinHas.z > 0.0 && over > 0.0)
                        edge = max(min(edge, min(t + (over + 0.5 * (ThinHas.x + ThinHas.y)) / max(abs(slope), 0.02), last - 1.0)), t + 1.0);
                    continue;
                }

                hides = CloudPace();
                // (An even share of cloud too small or too far to be drawn one by one has no surface. It is gone through from its top to its foot, or from its foot to its top, in three steps, or in as many as eight
                // where the line goes far along in it. In steps as long as hide a thing, each looked at in its middle, a thin layer counted for three times what it is or for nothing, by where the first of them fell.)
                bool veil = deep <= 0.0;
                float across = 1.0;
                [flatten] if (veil)
                {
                    across = 1.0 / max(abs(dot(dir, rel)) / length(rel), 0.02);
                    float all = (ThinHas.x + ThinHas.y) * across;
                    pace = max(max(min(all / 3.0, 4.0 * ThinHas.z), all / 8.0), 1.0);
                }

                if (!inside)
                {
                    pace = veil ? pace : max(hides, 0.12 * ordinary);
                    if (!veil && deep > 0.15 * pace && edge - outAt > 0.15 * pace)
                    {
                        // Cloud here, and none at the last place.
                        hitAt = edge;
                        hitBy = deep;
                        edge = lerp(outAt, hitAt, clamp(outBy / (outBy + hitBy), 0.1, 0.9));
                        continue;
                    }

                    inside = true;
                    lit = false;
                    hitAt = -1.0;
                    edge = max(edge - (veil ? (dot(dir, rel) < 0.0 ? ThinHas.x : ThinHas.y) * across : deep), outAt);
                    // (And if that is in front of what the game drew, the line has not passed that yet: nothing has been added since it seemed so.)
                    if (edge < really)
                        passed = false;
                    continue;
                }

                edge += stride;
                if (!veil)
                    pace = max(min(pace * 1.6, max(ordinary, pace)), 0.8 * deep);      // (it is at least so far to the cloud's surface, whichever way the line goes)
                iceTo = max(iceTo, edge);                                          // (in cloud of drops the ice is not asked for)
            }

            float before = passed ? 1.0 : icy ? 1.0 : saturate((really - (edge - stride)) / stride);
            float thickness = 0.008 * ground.w * (1.0 + 1.2 * rainy);

            // The light here: worked out until seven eighths of what is behind are hidden; what is further in has the light of the last place, dimmed or not it can hardly be seen.
            [branch] if (!lit || icy || through > 0.12)
            {
                lit = !icy;
                tally.z += 1.0;

                // Whether the sun gets here at all, past what is solid: the game's own shadow near by, the map of the ground further off (as for the old cloud).
                float gameShadow = 1.0;
                [branch] if (tuneC.w > 0.5 && t < 4000.0)
                    gameShadow = lerp(1.0, WeatherSun(p, t, dir, icy ? 0.0 : min(stride, hides)), saturate(2.0 - t / 2000.0));
#ifdef NEAR_RAYS
                if (gameShadow < 0.5)
                    NearShaded = 1.0;
#endif
                float3 stored = 0.0;
                bool inVolume = false;
                if (byVolume)
                {
                    float known;
                    stored = VolRead(rel, known).rgb;
                    inVolume = known > 0.5;
                }

                float ridged = 0.0;
                [branch] if (inVolume)
                    ridged = stored.b;
                else if (gameShadow != 0.0)
                    ridged = Ridge(p, 12);
                float sunShows = (1.0 - ridged) * gameShadow;

                // How much cloud is between here and the sun: three looks, each standing for a stretch more than twice as long as the last and asking how much of
                // it is in cloud, not whether one point is; and everything beyond the last of them from the light volume. (Without the volume, eight looks. In the high sheet one long one.)
                // Both uses of the sunward depth are scaled by sunShows. Keep the sky and ground lighting below.
                float between = 0.0;
                AskHigh = icy || !byVolume;
                [branch] if (sunShows != 0.0)
                {
                    float reach = (icy ? 290.0 : 60.0) * scaled3.x, gone = 0.0;
                    float climbs = dot(sun.xyz, rel) / length(rel);
                    int sunLooks = byVolume ? (icy ? 1 : 3) : 8;
                    [loop] for (int j = 0; j < sunLooks; j++)
                    {
                        float h2, r2, o2;
                        LookWide = reach;
                        LookRise = reach * abs(climbs);
                        LookWay = sun.xyz * (climbs < 0.0 ? -reach : reach);
                        LookPlain = j > 1;
                        between += Cloud(p + sun.xyz * (gone + reach * 0.5), false, t, h2, r2, o2) * reach * (1.0 + 1.2 * r2);
                        gone += reach;
                        reach *= 2.2;
                    }
                    between *= 0.008 * ground.w;
                    if (byVolume)
                        between += max(VolShade(p + sun.xyz * gone), 0.0);
                }

                LookWide = 0.0;
                LookRise = 0.0;
                LookPlain = false;

                // (Light straight from the sun, and light that has been thrown about once, twice, many times, each further in and fainter: the same sum as for the old cloud.)
                float soft = 0.9 + 0.1 * phase + 0.12 * max(-towards, 0.0);
                float thrown = 0.5 * exp(-0.35 * between) + 0.25 * exp(-0.12 * between) + 0.08 * exp(-0.04 * between);
                float sunlight = (exp(-between) * (phase + rim * (icy ? 1.25 : 1.0)) * 0.5 + thrown * soft * 1.4) / 1.66;
                [branch] if (ScatterSet())
                    sunlight = ScatterSun(between, phase, soft, rim * (icy ? 1.25 : 1.0));
                // (How much of the sun's thrown-about light an open crown has here, of what it has in full sun: 1 there, less the more cloud is in the sun's way,
                // 0 in a crease and behind the ground. Where it is wanting is where the sky's fill goes: CloudSkyFill.hlsl.)
                float sunKept = sunShows * open * thrown * (1.0 / 0.83);
                sunlight *= sunShows * (0.45 + 0.55 * open);

                // How much open sky there is over this place: from the volume, or two looks up and outwards.
                float over;
                [branch] if (inVolume)
                    over = stored.g * ground.w * 0.5;
                else
                {
                    float3 upWay = normalize(rel);
                    float lean = 6.2831853 * grainToo;
                    float3 across = FillSide(upWay), along = cross(upWay, across);
                    float3 skyWay = normalize(upWay + (across * cos(lean) + along * sin(lean)) * 0.8);
                    float share = 0.0;
                    [loop] for (int s = 0; s < 2; s++)
                    {
                        float h3, r3, o3;
                        share += Cloud(p + skyWay * (nestH.x * (s == 0 ? 0.05 : 0.22)), false, t, h3, r3, o3) * (s == 0 ? 0.1 : 0.26);
                    }

                    over = share * nestH.x * 0.008 * ground.w;
                }

                // (Straight up from the side of a tower there is nothing but tower. But its side looks out on half the sky, and is lit by that; only a little way in, and not at the cloud's foot, where what is below is the ground.)
                float skyOpen = 0.6 * exp(-over) + 0.4 * exp(-0.2 * over), side = 0.5 * exp(-0.0024 * ground.w * max(deep, 0.0)) * saturate(h * 8.0);
                skyOpen += (1.0 - skyOpen) * side;
                float evenly = (1.0 - 0.3 * rainy) * (0.3 + 0.7 * open) * tuneC.y;
                float fromOver = skyOpen * 2.2 * lerp(0.4, 1.0, h) * evenly;
                // (And the sunlight that has found its way down through all the cloud overhead, thrown about so often that it comes from everywhere: it fails with how much cloud that is, not with its square.
                // It is what there is to see by under a closed sky, and the reason that a fair heap has a light grey foot, a deck a darker one, and a storm the darkest. `over` is half of what light loses.
                // `open` too: there is more cloud over what hangs down from a deck, and without it a deck's underside was one even grey, whatever its shape.)
                sunlight += sunShows * saturate(dot(normalize(rel), sun.xyz) * 2.0) * 0.3 * (1.0 - exp(-0.3 * over)) / (1.0 + 0.22 * over) * (0.4 + 0.6 * open);
                [branch] if (ScatterSet())
                    sunlight += sunShows * saturate(dot(normalize(rel), sun.xyz) * 2.0) * 0.3 * (1.0 - exp(-0.3 * over)) * (ScatterMany() / (1.0 + 0.22 * ScatterIn(over)) - 1.0 / (1.0 + 0.22 * over)) * (0.4 + 0.6 * open);
                // Ice has softer body lighting. Compensate only the rim above.
                if (icy)
                    sunlight *= 0.8;
                float groundLit = 1.0;
                [branch] if (inVolume)
                    groundLit = lerp(0.33, 1.0, Passes(max(VolShade(planet.xyz + rel * (planet.w * scaled2.z / length(rel))), 0.0)));
                shade = float4(sunlight, fromOver, fromOver * 0.6 * sunShows, lerp(1.0, 0.3, h) * evenly * groundLit);
                [branch] if (recOn.x > 0.5)
                {
                    // (With the record of light: the sky's light gets to a place by how much cloud stands over it, and more of it the more cloud there is below,
                    // for it is the cloud below that throws it back; with nothing below it is lost downwards. The ground's is the same sum stood on its head.
                    // Fitted to light followed through cloud ray by ray, for sides and tops alike: 11-clouds-and-dusk.md.)
                    float above = 2.0 * over, below = 0.0;
                    [branch] if (inVolume)
                    {
                        float known2;
                        below = max(VolRead(rel * ((planet.w + 1.0) / length(rel)), known2).g * ground.w - above, 0.0);
                    }

                    float shape = (1.0 - 0.3 * rainy) * (0.3 + 0.7 * open);
                    // (The sky's light: by how much of the whole sky above the place sees through the cloud round it, not by the column straight over it alone; and as
                    // strong as set where the sun's light is kept off, hollows and creases filled in. CloudSkyFill.hlsl.)
                    float groundSeen = 1.0, belowFar = below;
                    shade.y = SkyFillShade(p, rel, t, icy, inVolume, shape, below, above, d, deep, exp(-between) * sunShows, sunKept, open, groundSeen, belowFar);
                    // (Deep under cloud the sky's light has been thrown about so often that it has no colour of its own left, only its brightness: kept apart for WalkTint.)
                    shade.z = shade.y * (recOn.w * recGrey.x * (1.0 - exp(-0.12 * above)));
                    shade.y -= shade.z;
                    shade.w = shape * 1.2 * FillFar(recCloud.w * belowFar, FillReturn(above)) * groundLit * groundSeen;
                }


                // Leave the directional glint, lightning and optical density alone.
                if (!icy)
                    shade.yzw *= InteriorFill(p, t, deep, d, over, exp(-between) * sunShows);

                // (Haze where the air is not walked, and what the air in front takes out of the light: as for the old cloud.)
                hazes = 0.0;
                if (tuneE.z > 0.0 && !ownAir)
                {
                    float kept = exp(-abs(airHere - AirOut(rel, dir)) * tuneF.x * 2.3e-5 * tuneE.z);
                    shade = shade * kept + float4(0.0, 0.5, 0.0, 0.5) * (1.0 - kept);
                    hazes = 1.0 - kept;
                }

                warms = 1.0;
                airLit = 0.0;
                airFlash = 0.0;
                [branch] if (gridAir)
                    AirTo(uv, airBegin, airSpan, t, airLit, warms, airFlash);
                else if (snowy.w > 0.001 && tuneC.z > 0.5)
                {
                    float passes = abs(airHere - AirOut(rel, dir)) * tuneF.x;
                    float3 left = exp(-airStops.rgb * (8000.0 / tuneF.x * tuneE.z) * min(passes, 400000.0 * scaled.x));
                    warms = lerp(1.0, Evened(clamp(left / max(dot(left, float3(0.3, 0.5, 0.2)), 1e-4), 0.25, 2.5)), snowy.w);
                }
            }

            float bright = dot(shade, float4(1.0, 0.6, 0.1, 0.4)) + 1e-4;
            float stops = 1.0 - exp(-d * thickness * stride);
            if (!passed && before < 1.0)
            {
                float part = 1.0 - exp(-d * thickness * stride * before);
                sumsTo = sums + through * part * shade;
                whereTo = where4 + through * part * float4(rel, 1.0);
                hazedTo = hazed + through * part * hazes;
                warmTo = warm4 + through * part * bright * float4(warms * looked, 1.0);
                airFrontTo = airFront; flashFrontTo = flashFront; prevATo = prevA; prevFTo = prevF;
                flashedTo = flashed;
                throughTo = through * (1.0 - part);
                reachedTo = reached + through * part * t;
                countedTo = counted + through * part;
                passed = true;
            }

            float adds = through * stops;
#ifdef NEAR_RAYS
            // (What this line keeps of the step: the near rays and the map share what is SEEN at each place, not the cloud itself. NearGives, CloudDrawNear.hlsl.)
            adds *= NearGives(t, through, stops, airLit, bright);
#endif
            sums += adds * shade;
            where4 += adds * float4(rel, 1.0);
            hazed += adds * hazes;
            warm4 += adds * bright * float4(warms * looked, 1.0);
            if (gridAir)
            {
                airFront += max(airLit - prevA, 0.0) * through;
                flashFront += max(airFlash - prevF, 0.0) * through;
                prevA = max(prevA, airLit);
                prevF = max(prevF, airFlash);
            }

            // (Lightning in the cloud: kept apart, since it is over in a few frames.)
            float flashes = adds * ((0.4 + 0.6 * open) * 3.0 * ground.y);
            reached += adds * t;
            began = began < 0.0 ? t : began;
            counted += adds;
            through *= 1.0 - stops;
            if (flashes > 0.0 && flashAt[0].w + flashAt[1].w > 0.0)
                flashed += flashes * FlashLit(p);
        }

        AskLow = true;
        AskHigh = true;
