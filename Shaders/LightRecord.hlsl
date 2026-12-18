// The record of light, as everything of the sky's reads it: air, haze, rain, dust, cloud, and the light handed to the game's own ground and ships.
//
// One table (LightTable.hlsl makes it, LightRecord.cs keeps it) says how much of the sun's light gets to a place and how much light there is from all round,
// by how high the place is and how high the sun stands over it. Every place asks with its own sun: so night falls across the planet, and up through the air,
// where the sun leaves each place, and air, cloud and ground at one place always agree.
//
// And one small picture says what the cloud lets down: at each place under the weather, taken wide, how much of the sky's light and how much of the sun's comes
// out of the cloud's underside thrown about, all colours alike. That light is grey, and it is what lights the haze, the rain and the snow under a closed sky;
// today's sums had it blue, the light of a clear sky made less.
//
// Where the record is off, not made yet, or has stopped, recOn.x is 0 and everything goes by the sums as they were.
cbuffer LightRecordNow : register(b12)
{
    float4 recOn;       // x: 1 the record is in use, y: how much of the raise for each place's own sun there is (it fades as the eye leaves the air), z: the raise for the eye's place, a power of two, w: 1 what the cloud lets down is known
    float4 recTab;      // x, y: the table's size, z: how many depths of air it reaches up, w: how wide the world is taken to be in the table, in depths of air
    float4 recCloud;    // on cloud: x the strength of the sky's light, y of its colour, z the strength of the ground's light, w how fast that fails with cloud under the place
    float4 recGrey;     // under cloud: x how white the light is, y how bright, z how wide it is taken, against the height of the cloud base; w how many times as long the dusk is as in life
    // The night (MoonLight.cs), against the sun's light square on as 1:
    float4 recStar;         // rgb the light of the stars on level ground; w: 0 none of this is in use, 1 it is, and 1 more for each body that follows
    float4 recMoonAt[3];    // planets and moons in the sky: xyz the way to each, w the sine of half its width
    float4 recMoonLit[3];   // rgb the light of each on what faces it, before the air; w how much of that there is by day
    // The sky's fill on cloud (CloudSkyFill.hlsl): x how strong it is where the sun does not reach (1 as in life), y 1 = how much sky each place sees is looked for, 2 = from how deep it is under the face (cheaper), 0 = the light volume's column alone.
    float4 recFill;
};
Texture2DArray<float4> RecTable : register(t100);   // 0 the sun, white from overhead; 1 twice the mean of the light from all round; 2 on a sheet that looks up; 3 on one that looks down. rgb 4096 times as large as it is; a: by how much it is raised, a power of two
Texture2D<float4> RecLets : register(t101);         // what the cloud lets down, laid out as the light volume is: r the share of the sky's light, g of the sun's thrown about, b of the sun's straight through, a how much of the sky over the place is cloud

static const float3 RecSeen = float3(0.2126, 0.7152, 0.0722);

// How high a place is, in depths of air, and how high the sun stands over it (a sine).
float2 RecAt(float3 rel)
{
    float r = length(rel);
    return float2(clamp((r - tuneF.y) / tuneF.x, 0.0, recTab.z), dot(rel, sun.xyz) / r);
}

float3 RecRead(float2 at, int which)
{
    float a = asin(clamp(at.y, -1.0, 1.0)) * 0.63661977;
    float2 uv = (float2(0.5 + 0.5 * sign(a) * sqrt(abs(a)), sqrt(at.x / recTab.z)) * (recTab.xy - 1.0) + 0.5) / recTab.xy;
    float4 kept = RecTable.SampleLevel(Smooth, float3(uv, which), 0);
    return kept.rgb * (exp2(kept.a * recOn.y + recOn.z) / 4096.0);
}

// The sun's light as it gets to a place: white from overhead, yellow, orange and red as it comes lower through more air, and then nothing.
//
// The table takes the world to be as wide as the Earth is for its air, whatever size the planet has (see SunAir): that is what gives the edge of night its
// colours, and near the ground it is right. But a moon would stand in the planet's shadow a good part of its way round by it, or in the sun where it is in
// the shadow. So from three depths of air up the sun is asked for by how low its light has really passed over this planet (as SunlightOut did, and RatioOut in
// SkyBare.cs). The dusk is made longer inside the table, so the angle is made as much larger here. In the air itself the longer of the two dusks is taken; at
// the air's top, and out in space, the true shadow.
float3 RecSun(float3 rel)
{
    float r = length(rel), top = tuneF.y + recTab.z * tuneF.x;
    [branch] if (r > top)
    {
        // (Over the table's top: the light as it is where its line comes into the air, if it does.)
        float b = dot(rel, sun.xyz), k = b * b - r * r + top * top;
        if (b >= 0.0 || k <= 0.0)
            return exp2(recOn.z);
        rel += sun.xyz * (-b - sqrt(k));
        r = top;
    }

    float2 at = RecAt(rel);
    [branch] if (at.x > 3.0 && at.y < 0.0)
    {
        float lowest = (r * sqrt(saturate(1.0 - at.y * at.y)) - tuneF.y) / tuneF.x;
        float own = -sin(min(acos(saturate((recTab.w + lowest) / (recTab.w + at.x))) * max(recGrey.w, 1.0), 1.5707963));
        own = lerp(max(own, at.y), own, smoothstep(8.0, 12.0, at.x));
        at.y = lerp(at.y, own, smoothstep(3.0, 4.6, at.x));
    }

    return RecRead(at, 0);
}

// The light from all round at a place under a clear sky (`which`: 1 twice its mean, 2 on a sheet that looks up, 3 on one that looks down).
//
// The light of the night, of stars and of planets and moons in the sky, is in it. Whichever is the greater counts, day's or night's, with a smooth change from one to the other:
// so nothing is added by day, and as dusk goes out the night is there already, with no black between.
float3 NightWith(float3 day, float3 rel, int which)
{
    [branch] if (recStar.w < 0.5)
        return day;
    float3 night = recStar.rgb * (which == 1 ? 1.18 : which == 2 ? 1.0 : 0.18);
    [loop] for (int n = 0; n < (int)(recStar.w - 0.5); n++)
    {
        float r = length(rel), up = dot(rel, recMoonAt[n].xyz) / r, there = smoothstep(0.0, 1.0, 0.5 + 0.5 * up / max(recMoonAt[n].w, 0.01));
        if (there <= 0.0)
            continue;
        // (Through the air as the sun's light comes through it: the table's first slice, without the raise for the eye.)
        float a = asin(clamp(up, 0.0, 1.0)) * 0.63661977;
        float2 uv = (float2(0.5 + 0.5 * sqrt(a), sqrt(clamp((r - tuneF.y) / tuneF.x, 0.0, recTab.z) / recTab.z)) * (recTab.xy - 1.0) + 0.5) / recTab.xy;
        float3 lit = recMoonLit[n].rgb * RecTable.SampleLevel(Smooth, float3(uv, 0), 0).rgb * (there / 4096.0);
        night += lit * (which == 1 ? 0.5 : which == 2 ? 0.25 + 0.75 * saturate(up) : 0.18 * saturate(up));
    }

    return sqrt(day * day + night * night);
}

float3 RecLight(float3 rel, int which) { return NightWith(RecRead(RecAt(rel), which), rel, which); }

float3 Sunlight(float3 rel);    // (further on in the sky's text)

float3 RecColoured(float3 c, float by)
{
    float g = dot(c, RecSeen);
    return max(g + (c - g) * by, 0.0);
}

// The sunlight that clean air throws about (the rest, mist and dust, is lit by the sun's light as it is). The dusk's colours are made stronger than life by a
// slider; in a low sun's yellow light that took the blue out of the clean air before it had turned it red, and what was left was green: an olive patch in the sky
// opposite the sun. So for the clean air the colour is held back.
float3 SunOnBlue(float3 rel)
{
    float3 light = Sunlight(rel);
    return recOn.x > 0.5 ? RecColoured(light, 0.6) : light;
}

// ---- under cloud ----------------------------------------------------------------------------------------------------

// How much of the sun's light goes straight through so much cloud, and how much comes out of the bottom of it in all, straight through and thrown about, for
// a sun so high (a sine). `thick` is what Passes and the light volume go by. The rule was fitted to light followed through cloud ray by ray (the measured figures:
// docs-research/refactor/light/7-broken-cloud.md): a cloud throws most of what it stops on forwards, so twice as much gets straight through as its thickness
// says; and what comes out below fails slowly, one over one plus so much for each unit.
float CloudBeam(float thick) { return exp(-0.53 * thick); }
float CloudAll(float thick, float high)
{
    return min(((0.6667 + high) + (0.6667 - high) * CloudBeam(thick)) / (1.3333 + 0.115 * thick * high), 1.0);
}
float CloudSkyPart(float straightUp) { return 1.0 / (1.0 + 0.11 * straightUp); }

// What colour light has that has been thrown about in thick cloud, as bright as `down`, the light of the sky on it: white by day. Towards dusk it keeps some of
// the sky's blue, as an overcast evening does: the sun's light on the cloud is then orange and the sky's is blue, and the two together, by far the most of it
// the sky's, are a blue grey.
float3 GreyedTint(float3 down, float sunUp)
{
    return lerp(1.0, down / max(dot(down, RecSeen), 1e-9), 0.35 * (1.0 - smoothstep(0.0, 0.35, sunUp)));
}

float Passes(float thick);      // (further on in the sky's text)

// How much of the sun's light gets straight past cloud: today's sum, or with the record the beam alone, the rest being in the light from all round.
float SunPast(float thick)
{
    return recOn.w > 0.5 ? CloudBeam(max(thick, 0.0)) : Passes(thick);
}
