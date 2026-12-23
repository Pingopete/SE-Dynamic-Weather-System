// Filling the air grid (SkyAir.cs; what it is stands in the sky's text, "The air, worked out once"): put after the sky's text.
//
// One go for each place across the picture, from the camera outwards through all the sheets. Each sheet holds all the air between the camera and its far side: the sheet in
// front of it and the stretch between the two. The air that a line of sight has gone through is carried along the go, so nothing written is read again.
// (Until 22 December 2026 it was a draw for each sheet, 128 of them, each reading what the one before had written: 1.56 to 1.61 ms on the owner's card where this takes a quarter.
// What it did for every place in every sheet anew is done once for a line here, or handed on from one stretch to the next.)
// (A line shared out among eight threads, with the parts put together from memory they share, was tried: 1.45 ms. The card then has room for a few lines at a time only.
// As it is, all lines are under way at once and the time is that of one line: it goes with the sheets, and hardly with how many lines there are.)
RWTexture3D<float4> AirLightInto : register(u0);
RWTexture3D<float> AirShowsInto : register(u1);
#ifdef AIR_STRUCK
RWTexture3D<float3> AirFlashInto : register(u2);
#endif

// What a picture of half numbers makes of a number: what does not fit is cut off, not rounded. The sums went through such pictures once for every sheet, and that takes up to
// four hundredths off the light and the haze of the furthest: small, but it is what every setting was judged by, so it is kept.
float3 AirCut(float3 x) { return asfloat(asuint(x) & 0xffffe000); }

float AirHeight(float3 dir, float t) { return max(length(Stood(dir, t) * t - planet.xyz) - tuneF.y, 0.0); }

// Layer, with what is left of the layer at the two heights known already.
float AirLayer(float low0, float low1, float left0, float left1, float over)
{
    float fall = (low1 - low0) / over;
    return abs(fall) < 1e-3 ? left0 : (left0 - left1) / fall;
}

float AirMistLeft(float low, float sharp) { return abs(sharp - 1.0) > 0.02 ? exp(-pow(low / airy.y, sharp)) : exp(-low / airy.y); }

// The sun's light and the light from all round at a place so far along the line. Neither has an edge in it, so they are asked at every second stretch's end and drawn out between.
void AirLights(float3 dir, float t, out float3 sunThere, out float3 even)
{
    float3 rel = Stood(dir, t) * t - planet.xyz;
    sunThere = Sunlight(rel);
    even = AirLitEvenly(rel, sunThere, 0.0);
}

// How far along a line anybody asks: to the ground, where this line and those round about it all come down to it (half a kilometre under the low ground, and as far as the
// game lets far ground down, to be well past whatever is drawn). What is beyond that is given what the last stretch had.
float AirAsked(float2 uv, float2 cell)
{
    float most = 0.0;
    [unroll] for (int n = 0; n < 4; n++)
    {
        float stretch;
        float2 ball = Meets(Line(uv + float2((n & 1) * 2 - 1, (n >> 1) * 2 - 1) * 1.6 * cell, stretch), ground.x - 500.0 - farOff.z);
        most = max(most, ball.y >= ball.x && ball.x > 0.0 ? ball.x : 1e9);
    }

    return most;
}

// How far off what is solid on this line is. (The picture's depths are for the camera as it is; the grid may be made for one a little turned: AirWork. AirPlace then has where the line comes in the picture.)
float AirSolid(float2 uv, float3 dir, float stretch)
{
    float2 at = AirPlace(uv, 1000.0);
    float depth = all(at == saturate(at)) ? Depth.SampleLevel(Exact, at, 0) : 0.0, ahead = airGrid.y < 1.5 ? 1.0 / stretch : dot(dir, -airBack.xyz);
    return depth > 0.0 && ahead > 0.1 ? abs(lens.w / (depth + lens.z)) / ahead : 1e9;
}

[numthreads(8, 8, 1)]
void CSAirFill(uint3 id : SV_DispatchThreadID)
{
    uint3 many;
    AirLightInto.GetDimensions(many.x, many.y, many.z);
    if (any(id.xy >= many.xy))
        return;
    float2 uv = (id.xy + 0.5) / many.xy;
    float stretch;
    float3 dir = Line(uv, stretch);
    float2 air = Meets(dir, AirTop());
    float begin = max(air.x, 0.0), span = air.y - begin, count = many.z, asked = AirAsked(uv, 1.0 / many.xy);
    bool on = air.y >= air.x && air.y > 0.0 && span > 1.0;
    // (Each place of the grid looks a little way off the middle of its stretch, its own way and always the same: so the
    // edge of a shadow in the air does not come out as steps from one sheet to the next.)
    float at = 0.5 + (Blue.Load(int3(id.xy & 63, 0)) - 0.5) * 0.5;
    // (With fewer sheets the first of them reach far, 50 m and 210 m at 48: and what stands under the ground or in a wall is dark in the game's shadow maps. Whether a place's looks fell there
    // went by its own way of looking, and there were dark spots on whatever was in shade near by. So a stretch that something solid ends is looked at in the part before that, and one that begins close behind it at the solid thing itself (the line next to this may end there). At the finest the
    // stretches are 7 m and it does not show; that step is left as it always was.)
    float solid = 1e9;
    [branch] if (count < 120.0)
        solid = AirSolid(uv, dir, stretch);

    // The same for all of the line. (The sums are those of AirWalk.)
    float thin = 8000.0 / tuneF.x * tuneE.z;
    float3 blue = airStops.rgb * thin;
    float grey = airStops.w * thin, mist = airTakes.w * tuneG.y;
    float towards = dot(dir, sun.xyz), blueWay = 0.75 * (1.0 + towards * towards), rays = saturate(tuneE.y), greySent = HazeWay(towards) * max(tuneE.y, 1.0);
    float3 strength = tuneG.x * 0.25 * sunGives.rgb;
    float3 airSent, airEven, mistSent, mistEven;
    AirColours(towards, blueWay, greySent, thin, airSent, airEven, mistSent, mistEven);
    float3 thickSent = grey * greySent + airSent, dampSent = mist * greySent + mistSent, thickBlue = blue * blueWay, thickEven = blue + grey + airEven, dampEven = mist + mistEven;
    float sharp = eyes.z > 0.01 ? eyes.z : 1.0;

    float3 light = 0.0, shows = 1.0, flash = 0.0, sunWas = 0.0, evenWas = 0.0, sunNext = 0.0, evenNext = 0.0;
    float t0 = begin, low0 = AirHeight(dir, begin), thick0 = exp(-low0 / tuneF.x), damp0 = AirMistLeft(low0, sharp), wasAt = begin, nextAt = begin;
    [branch] if (on)
        AirLights(dir, begin, sunNext, evenNext);
    [loop] for (uint k = 0; k < many.z; k++)
    {
        on = on && t0 <= asked;
        [branch] if (on)
        {
            float t1 = begin + span * ((k + 1.0) / count) * ((k + 1.0) / count), pace = t1 - t0, t = lerp(t0, t0 < solid ? min(t1, solid) : t1, at);
            if (t0 >= solid && t0 < 1.3 * solid)
                t = solid;
            [branch] if ((k & 1) == 0)
            {
                sunWas = sunNext;
                evenWas = evenNext;
                wasAt = nextAt;
                nextAt = begin + span * ((k + 2.0) / count) * ((k + 2.0) / count);
                AirLights(dir, nextAt, sunNext, evenNext);
            }

            float way = max((t - wasAt) / (nextAt - wasAt), 0.0);
            float3 sunThere = lerp(sunWas, sunNext, way), even = lerp(evenWas, evenNext, way), sunBlue = recOn.x > 0.5 ? RecColoured(sunThere, 0.6) : sunThere;

            float low1 = AirHeight(dir, t1), thick1 = exp(-low1 / tuneF.x), damp1 = AirMistLeft(low1, sharp);
            float thick = AirLayer(low0, low1, thick0, thick1, tuneF.x);
            float damp = abs(sharp - 1.0) > 0.02 ? (damp0 + 4.0 * AirMistLeft((low0 + low1) * 0.5, sharp) + damp1) / 6.0 : AirLayer(low0, low1, damp0, damp1, airy.y);
            t0 = t1;
            low0 = low1;
            thick0 = thick1;
            damp0 = damp1;

            float3 p = Stood(dir, t) * t, rel = p - planet.xyz;
            float r = length(rel), level = 1.0 - abs(dot(dir, rel) / r), counts = lerp(1.0 / airy.x, 1.0, level * level);
            thick *= counts;
            damp = GroundMist(rel / r, damp * counts);

            // (Whether the sun reaches the place: past the cloud, from the light volume; past ships and hills near by, from the
            // game's own shadow maps; past far ridges, from the map of the ground.)
            float lit = (recOn.w > 0.5 ? SunBeam(p) : Passes(max(VolShade(p), 0.0))) * (1.0 - Ridge(p, 6));
            // (The game's shadow maps end there. They go out over the last of the way, or there was a step where the map of the ground has to go on by itself.)
            [branch] if (tuneC.w > 0.5 && t < 1500.0)
                lit *= lerp(1.0, WeatherSun(p, t, dir, 0.0), saturate((1500.0 - t) / 400.0));
            lit = 1.0 - (1.0 - lit) * rays;

            float dust = grey * thick + mist * damp;
            float3 stops = blue * thick + dust * 1.1;
            float3 glow = ((sunThere * (thickSent * thick + dampSent * damp) + sunBlue * (thickBlue * thick)) * lit + even * (thickEven * thick + dampEven * damp)) * strength;
            float3 passes = exp(-stops * pace), seen = shows * (1.0 - passes) / max(stops, 1e-9);
            light = AirCut(light + glow * seen);
#ifdef AIR_STRUCK
            flash += Flashes(p) * (dust * tuneG.x * 0.75) * seen;
#endif
            shows = AirCut(shows * passes);
            // (Where next to nothing shows through any more, what is beyond adds nothing either.)
            on = max(shows.r, max(shows.g, shows.b)) > 0.0005;
        }

        AirLightInto[uint3(id.xy, k)] = float4(light, max(shows.r, max(shows.g, shows.b)));
        AirShowsInto[uint3(id.xy, k)] = min(shows.r, min(shows.g, shows.b));
#ifdef AIR_STRUCK
        AirFlashInto[uint3(id.xy, k)] = flash * (1.0 + (Blue.Load(int3((id.xy + k * 11) & 63, 0)) - 0.5) / 32.0);     // (kept coarsely: a grain of its own hides the steps)
#endif
    }
}
