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
    // The sky's fill on cloud (CloudSkyFill.hlsl): x how strong it is where the sun's light is kept off (1 as in life; what is over 1 fills hollows and creases in), y 1 = how much sky each place sees is looked for, 2 = from how deep it is under the face (cheaper), 0 = the light volume's column alone.
    // z: how much of recCloud.x the sky's light on cloud takes where no sunlight gets to the cloud, after sunset and at night; w: how many times the sky's light
    // the sun's must be at the cloud for all of recCloud.x (CloudSkyStrength).
    float4 recFill;
};
Texture2DArray<float4> RecTable : register(t100);   // 0 the sun, white from overhead; 1 twice the mean of the light from all round; 2 on a sheet that looks up; 3 on one that looks down. rgb 4096 times as large as it is; a: by how much it is raised, a power of two
Texture2D<float4> RecLets : register(t101);         // r sky transmission, g scattered sun, b direct sun, a local cloud base in metres above the volume floor

static const float3 RecSeen = float3(0.2126, 0.7152, 0.0722);

// How high a place is, in depths of air, and how high the sun stands over it (a sine).
#include "WorldSun.hlsli"

float2 RecAt(float3 rel) { return WS_RecordAtSun(rel, sun.xyz, tuneF.xy, recTab); }
float3 RecRead(float2 at, int which) { return WS_RecordRead(at, which, recTab, recOn.yz, RecTable, Smooth); }
float3 RecSun(float3 rel) { return WS_RecordSun(rel, sun.xyz, tuneF.xy, recTab, recOn.yz, recGrey.w, RecTable, Smooth); }

// Moonlight passes through the same air as the sun, without the exposure adjustment for the eye.
float3 RecMoonThrough(float height, float up)
{
    return WS_RecordRead(float2(height, saturate(up)), 0, recTab, float2(0.0, 0.0), RecTable, Smooth);
}

// Sky light, ground light and twice the mean over all directions share the same path through the air.
// Evaluate each moon once. The compiler drops any unused outputs and their table reads.
// Return the daylight fraction so snow can soften daytime blue without greying moonlight or stars.
float RecAmbient(float3 rel, float2 at, out float3 down, out float3 up, out float3 mean)
{
    down = RecRead(at, 2);
    up = RecRead(at, 3);
    mean = RecRead(at, 1);
    [branch] if (recStar.w < 0.5)
        return 1.0;

    float3 sky = recStar.rgb, groundLight = recStar.rgb * 0.18, allRound = recStar.rgb * 1.18;
    float r = max(length(rel), 1e-4);
    [loop] for (int n = 0; n < (int)(recStar.w - 0.5); n++)
    {
        float high = dot(rel, recMoonAt[n].xyz) / r, there = smoothstep(0.0, 1.0, 0.5 + 0.5 * high / max(recMoonAt[n].w, 0.01));
        if (there <= 0.0)
            continue;
        float3 lit = recMoonLit[n].rgb * RecMoonThrough(at.x, high) * there;
        sky += lit * (0.25 + 0.75 * saturate(high));
        groundLight += lit * (0.18 * saturate(high));
        allRound += lit * 0.5;
    }

    // Smoothly hand over from daylight to starlight without an extra contribution in full sun.
    float day = dot(down, down);
    float night = dot(sky, sky);
    down = sqrt(down * down + sky * sky);
    up = sqrt(up * up + groundLight * groundLight);
    mean = sqrt(mean * mean + allRound * allRound);
    return day / max(day + night, 1e-18);
}

float3 Sunlight(float3 rel);    // (further on in the sky's text)

// How strong the sky's light is on cloud ("Sky light on cloud"): as set while the sun's light gets to where the cloud is, and recFill.z of that
// where none does, after sunset and at night. Most of that strength stands for sunlight that other cloud throws about into the shade (the sky's
// light in shade is raised some four times for it, CloudSkyFill.hlsl), and where the sun's light is gone there is none to throw about: cloud lit
// by the sky alone was twice as bright as that sky all through the dusk, and at midnight nine times as bright as a white sheet under the same
// stars. One strength for all made the cloud's shade by day a twelfth of what it is, or the night's cloud twelve times too bright.
// `sunHere` is the sun's light where the cloud is (Sunlight, clear of cloud), `skyDown` the sky's on a sheet that looks up there (RecAmbient, the
// stars and moons in it). The strength is all there while the sun's is recFill.w times the sky's or more, which it is by day and until the sun
// is nearly down, and falls smoothly to the night's as the sun's light fails.
float CloudSkyStrength(float3 sunHere, float3 skyDown)
{
    float t = saturate(dot(sunHere, RecSeen) / max(recFill.w * dot(skyDown, RecSeen), 1e-12));
    return recCloud.x * lerp(recFill.z, 1.0, t * (2.0 - t));
}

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
