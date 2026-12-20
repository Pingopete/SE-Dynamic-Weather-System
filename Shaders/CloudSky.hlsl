// The new weather's answers to what the sky's shaders ask about cloud and rain: how thick the cloud is at a place (Cloud),
// and how hard it rains out of it (Rains).
// Sky.cs puts this into its shaders' text in place of the old ones where the new weather is on (NEW_WEATHER).
#include "CloudShape.hlsl"
#include "Conditions.hlsl"

// How thick the cloud is at a place, 0 to 1. p: from the camera. wisps: with the finest of its edges. away: how far off the looker is.
// h: how far up the cloud, 0 at its base, 1 from just under half of the weather's depth up. rainy: 0 to 1, how much rain hangs in it.
// open: 1 on the crowns, towards 0 down in the creases between them.
float Cloud(float3 p, bool wisps, float away, out float h, out float rainy, out float open)
{
    float3 rel = p - planet.xyz;
    h = 0.0;
    rainy = 0.0;
    open = 1.0;
    LookTint = 1.0;
    CloudIn = -1e4;
    CloudFree = 0.0;
    // (A stretch is looked at if any of it is in the weather: the long ones that the high sheet is walked in from orbit can have their middle over it or under it.)
    float r = length(rel), slack = 0.5 * LookRise;
    [branch] if (r <= planet.w - slack || r >= planet.w + more.x + sunGives.w + slack)
        return 0.0;

    Place a = (Place)0;
    float free = 0.0, crease = 0.0, d = 0.0, ice = 0.0;
    [branch] if (AskLow)
        d = CloudAt(rel, wisps, away, a, free, crease);
    if (d > 0.0)
    {
        h = saturate(a.z / (0.45 * nestH.x));
        open = 1.0 - crease;
        // (The lower part of a cloud that rains is full of drops, and dark. `what` is read only where there are edges to work out: bare cloud has none of it.)
        rainy = a.what.w * saturate(1.0 - a.z / (0.3 * nestH.x));
    }

    // The high sheet and the anvils: ice, thinner to look through.
    [branch] if (AskHigh)
        ice = HighAt(rel) * nestX.y;
    [branch] if (ice > d)
    {
        h = 1.0;
        open = 1.0;
        // (Ice has no surface to look for: it thins out to nothing over hundreds of metres.)
        CloudIn = 0.0;
        CloudHard = max(lerp(highSoft.z, highSoft.w, IceAnvil), 1.0);
        CloudFull = max(ice, 0.05);
        if (nestX.z > 0.5)
            LookTint = lerp(float3(0.25, 0.85, 1.0), float3(1.0, 0.12, 0.55), IceAnvil);
    }

    return d + ice * (1.0 - d);
}

// How much cloud there is over a place for steady rain or drizzle to come out of, 0 under open sky to 1, with a soft edge (CloudFalls.Under is the same on the processor). Three things say so:
// how far inside the foot of the nearest cloud it is; whether the even sheet closes the sky there (PSFloor: floor0.z); and the share of the sky that is hidden by cloud too small or too far off
// to be drawn one by one. `even`: that share, how thick and how high. Nothing further outside a cloud than the maps know of can count: MarginOf.
float CloudOver(float2 uv, float level, float half1, float2 even)
{
    float foot = CloudSlices.SampleLevel(Smooth, float3(uv, SliceFirst(level)), 0).x;
    float2 sheet = CloudFloor.SampleLevel(Smooth, float3(uv, level * 4.0), 0).yz;       // how high it stands, and how far it is closed: PSFloor, where that is so many metres
    float over = max(saturate(0.6 + foot / (150.0 * nestH.z)), saturate(2.5 * sheet.y / (MarginOf(half1) + nestT.w + 400.0 * nestH.z + 0.6 * sheet.x)));
    [branch] if (level >= nestF.x)
        over = 1.0 - (1.0 - over) * exp(-even.x * even.y * nestX.x);
    return over;
}

// How hard it rains out of the cloud over a place (from the planet's middle), 0 to 1, by one rule for the three kinds:
// steady rain out of a deep sheet, drizzle out of a low one, and a shower out of one strong cell, which comes down the hardest; none of them out of open sky. A tower that leans
// rains out of its base, not out of what hangs over beside it: the curtain begins at the height of the base, and there it would hang in clear air.
// The same is worked out on the processor by CloudAsk.Over with CloudFalls, and Sky.NewRains: the two must be kept alike.
// This is what one square of the maps says: how hard, before the cores and the gaps.
float RainsIn(float2 m, float level, float half1)
{
    float2 uv = 0.5 + 0.5 * m / half1;
    float4 falls = CloudFloor.SampleLevel(Smooth, float3(uv, level * 4.0 + 2.0), 0);
    float shower = CloudSlices.SampleLevel(Smooth, float3(uv, SliceFirst(level) + SliceLayers(level)), 0).w;
    falls.z *= 0.6;     // (CloudFalls.SteadyMost)
    [branch] if (max(max(falls.z, shower), 0.2 * falls.w) > 0.002)
    {
        float over = CloudOver(uv, level, half1, falls.xy);
        falls.zw *= over;
        shower *= over;
    }

    return max(max(falls.z, shower), 0.2 * falls.w);
}

float Rains(float3 at, float snow)
{
    Spot s = SpotOf(at);
    [branch] if (!s.on)
        return 0.0;
    float rate = RainsIn(s.m, s.level, s.half);
    [branch] if (s.blend > 0.0)
        rate = lerp(rate, RainsIn(OnMap(s.w, s.level + 1.0), s.level + 1.0, 2.0 * s.half), s.blend);
    [branch] if (rate <= 0.002)
        return 0.0;

    // The cores and the gaps, carried along with the wind as the cloud's edges are. (Not in drizzle, which is even.)
    float sharpNow = lerp(lasts.y, snowy.x, snow), coresNow = lerp(lasts.w, snowy.y, snow) * saturate((rate - 0.1) * 10.0);
    [branch] if (coresNow > 0.001)
    {
        float3 wind = WindAt(s), on = s.w * nestG.x;
        float3 one = on - wind * nestT.x, two = on - wind * nestT.y;
        float size = scaled3.x;      // (the cores go with the weather's depth)
        float cores = lerp(Puff.SampleLevel(Tile, one / (3200.0 * size) + float3(0.15, 0.55, 0.35), 0).g, Puff.SampleLevel(Tile, two / (3200.0 * size) + float3(0.75, 0.05, 0.65), 0).g, nestT.z);
        float bands = lerp(Puff.SampleLevel(Tile, one / (800.0 * size) + float3(0.31, 0.83, 0.09), 0).r, Puff.SampleLevel(Tile, two / (800.0 * size) + float3(0.59, 0.27, 0.71), 0).r, nestT.z);
        rate = saturate(rate * lerp(1.0, saturate((0.65 * cores + 0.35 * bands - 0.38) * 3.2) * 1.8, coresNow));
    }

    // (Rain has an edge: see the old Rains.)
    float edge = saturate(rate * 4.0 * sharpNow);
    return edge * max(rate, 0.25 * edge);
}

// Whether any rain can be met near a place, between the cloud and the ground: from the map of what can be passed over.
bool CloudWet(float3 rel)
{
    Spot s = SpotOf(rel);
    [branch] if (!s.on)
        return false;
    float low = CloudSpan.SampleLevel(Exact, float3(0.5 + 0.5 * s.m / s.half, s.level), 1.0).y;
    [branch] if (s.blend > 0.0)
        low = min(low, CloudSpan.SampleLevel(Exact, float3(0.5 + 0.25 * OnMap(s.w, s.level + 1.0) / s.half, s.level + 1.0), 1.0).y);
    return low < -nestH.y - 100.0 * nestH.z;
}

// What the floor of the maps says at a place: 0 to 3, see CloudFloor.
float4 FloorAt(float3 rel, float which)
{
    Spot s = SpotOf(rel);
    s.m = clamp(s.m, -s.half, s.half);
    return FloorIn(s, which);
}

// How much of the sky over a place is filled, and how damp its air is (for the haze), 0 to 1: one look each, taken wide.
float SkyFilled(float3 way) { return CondLow.SampleLevel(CondRound, ConditionPlace(way), 1.0).x; }
float AirDamp(float3 way)
{
    float2 at = ConditionPlace(way);
    // Made-up weather has only the scene's dryness. The model has actual humidity at the ground,
    // independent of dry air aloft, on the map that Sky.SlideMap blends between weather steps.
    [branch] if (hazy.y > 0.5)
        return 1.0 - CondRising.SampleLevel(CondRound, at, 1.0).w;
    return Lift.SampleLevel(Round, at, 1.0).a;
}

// (Which of the smaller copies of the map of what can be passed over was read last: see ClearAhead, and the walk, CloudWalk.hlsl.)
static float cloudSize = 2.0;
