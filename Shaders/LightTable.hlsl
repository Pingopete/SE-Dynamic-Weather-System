// The record of light: the one table that says, for every height over the low ground and every height of the sun, how much of the sun's light and how much of
// the light from all round there is (LightRecord.cs draws it, Shaders/LightRecord.hlsl reads it).
//
// Light in the air is thrown about many times: what the eye sees of a dusk is nearly all light that has been thrown on twice and more, for there is no sun left
// to throw it once. So it is worked out round after round: in each, every place asks every way round it what the round before had there, and each round adds
// one more throw. After eight of them next to nothing is added. The table goes by two things only, how high the place is and how high the sun stands over it,
// since on a round planet with the same air everywhere nothing else matters. That is why it can be made once and kept: it changes with the planet's air and
// with the settings of the dusk, and not with the time of day.
//
// All lengths are in depths of air (the height over which the planet's clean air thins to a third). Nothing here goes by the planet's size in metres.
//
//   CSColumns   how much of each stuff in the air a line goes through from a place out to space
//   CSSun       how much of the sun's light gets to a place, the sun's disc and the planet's shadow in it
//   CSRound     one round of light thrown on: its mean over all ways, and what falls on a sheet that looks up and on one that looks down
//   CSBake      the finished table as the sky's shaders read it: how long the dusk is, its colour, and by how much its light is raised are in it
cbuffer Made : register(b0)
{
    float4 world;       // x: the planet's radius, y: how high the table reaches, zw: the table's size, across and down
    float4 hazeIn;      // x: the height the haze near the ground thins over, y: how much it stops straight up, z: how tightly it sends light forward, w: how white the ground is
    float4 ozoneIn;     // rgb: how much the ozone stops a depth of air where it is thickest; w: its middle height
    float4 highIn;      // x: how much the thin high layer of haze stops in all (the purple of the dusk), y: its middle height, z: half its depth, w: half the ozone's depth
    float4 cleanIn;     // rgb: how much the clean air stops a depth of air at the low ground; w: lines of sight asked at each place
    float4 sendsIn;     // rgb: how much of that it sends on, 1 at the most; w: steps along each line
    float4 duskIn;      // x: how many times longer the dusk is than in life, y: over how many degrees that comes in about the level, z: strength of colour at dusk, w: how many times the light may be raised at the most
    float4 raiseIn;     // x: how far it is raised where the sun is low (a power), y: the same for the eye's own place, z: how far over 1 the clean air sends more than it stops (a planet whose author has it so)
    float4 moreIn;      // rgb: how many times more the clean air sends on than is in the rounds (1 on the Earth-like planet)
};
SamplerState Clamped : register(s0);
Texture2D<float4> Columns : register(t0);
Texture2D<float4> SunIs : register(t1);
Texture2DArray<float4> Round : register(t2);        // the round before: 0 the mean over all ways, 1 on a sheet that looks up, 2 on one that looks down
RWTexture2D<float4> One : register(u0);
RWTexture2DArray<float4> Into : register(u0);

static const float PI = 3.14159265;
static const float3 Seen = float3(0.2126, 0.7152, 0.0722);

// How dense each stuff is so high up, against where it is densest: x the clean air, y the haze near the ground, z the ozone, w the thin high haze.
float4 Dense(float h)
{
    h = max(h, 0.0);
    return float4(exp(-h), exp(-h / hazeIn.x), max(1.0 - abs(h - ozoneIn.w) / highIn.w, 0.0), max(1.0 - abs(h - highIn.y) / highIn.z, 0.0));
}

float HazeStops() { return hazeIn.y / hazeIn.x; }
float HighStops() { return highIn.x / highIn.z; }
float3 Stops(float4 much) { return much.x * cleanIn.rgb + much.y * HazeStops() * 1.11 + much.z * ozoneIn.rgb + much.w * HighStops() * 1.02; }

// Where a line from `p` goes into a ball round the planet's middle and out of it.
float2 Ball(float3 p, float3 d, float r)
{
    float b = dot(p, d);
    float3 q = p - b * d;
    float k = r * r - dot(q, q);
    if (k < 0.0)
        return float2(1e9, -1e9);
    k = sqrt(k);
    return float2(-b - k, -b + k);
}

// The columns' picture is laid out by how far the line goes to the top of the air and by how far the level is from the place: it is finest about the level line.
float4 ColumnAt(float h, float c)
{
    float2 size;
    Columns.GetDimensions(size.x, size.y);
    h = clamp(h, 0.0, world.y);
    float r = world.x + h, top = world.x + world.y, level = sqrt((top - world.x) * (top + world.x)), here = sqrt(h * (r + world.x));
    float d = max(-r * c + sqrt(max(r * r * (c * c - 1.0) + top * top, 0.0)), 0.0), least = top - r, most = here + level;
    float2 u = saturate(float2((d - least) / max(most - least, 1e-6), here / level));
    return Columns.SampleLevel(Clamped, (u * (size - 1.0) + 0.5) / size, 0);
}

// The table: down the page the height, closer together near the ground (a square root); across how high the sun stands, closest together about level.
void PlaceOf(uint2 id, out float h, out float up)
{
    float2 u = id / (world.zw - 1.0);
    float s = u.x * 2.0 - 1.0;
    h = u.y * u.y * world.y;
    up = sign(s) * s * s * PI * 0.5;      // (how high the sun stands, in radians)
}

float2 TableUv(float h, float up)
{
    float a = up * 2.0 / PI;
    return (float2(0.5 + 0.5 * sign(a) * sqrt(abs(a)), sqrt(saturate(h / world.y))) * (world.zw - 1.0) + 0.5) / world.zw;
}

float3 SunAt(float h, float up) { return SunIs.SampleLevel(Clamped, TableUv(h, up), 0).rgb; }
float3 RoundAt(float h, float up, int which) { return Round.SampleLevel(Clamped, float3(TableUv(h, up), which), 0).rgb; }

[numthreads(8, 8, 1)]
void CSColumns(uint3 id : SV_DispatchThreadID)
{
    float2 size;
    One.GetDimensions(size.x, size.y);
    float2 u = id.xy / (size - 1.0);
    float top = world.x + world.y, level = sqrt((top - world.x) * (top + world.x)), here = level * u.y, r = sqrt(here * here + world.x * world.x), h = here * here / (r + world.x);
    float least = top - r, most = here + level, d = least + u.x * (most - least);
    float c = d < 1e-5 ? 1.0 : clamp((level * level - here * here - d * d) / (2.0 * r * d), -1.0, 1.0);
    float4 sum = 0.0;
    const int Looks = 400;
    [loop] for (int n = 0; n < Looks; n++)
    {
        // (The height of each place on the line is taken from the difference of the squares: the radii themselves are hundreds of times as large as it.)
        float t = d * (n + 0.5) / Looks, q = sqrt(r * r + 2.0 * r * c * t + t * t);
        sum += Dense(h + (2.0 * r * c * t + t * t) / (q + r));
    }

    One[id.xy] = sum * d / Looks;
}

[numthreads(8, 8, 1)]
void CSSun(uint3 id : SV_DispatchThreadID)
{
    float h, up;
    PlaceOf(id.xy, h, up);
    float r = world.x + h, all = 0.0;
    float3 sum = 0.0;
    [loop] for (int n = 0; n < 9; n++)
    {
        // (The disc in nine slices, each as wide as the disc is there: the edge of the planet's shadow is as soft as it is in life.)
        float x = (n - 4) / 4.5, w = sqrt(1.0 - x * x), c = sin(up + x * 0.00466);
        if (c >= 0.0 || r * r * (1.0 - c * c) >= world.x * world.x)
            sum += w * exp(-Stops(ColumnAt(h, c)));
        all += w;
    }

    One[id.xy] = float4(sum / all, 1.0);
}

[numthreads(8, 8, 1)]
void CSRound(uint3 id : SV_DispatchThreadID)
{
    float h, up;
    PlaceOf(id.xy, h, up);
    h = max(h, 1e-3);
    float3 p = float3(0.0, world.x + h, 0.0), sunWay = float3(cos(up), sin(up), 0.0);
    float3 mean = 0.0, down = 0.0, rise = 0.0;
    float all = 0.0, allDown = 0.0, allRise = 0.0;
    const int Round8 = 8;
    int rows = (int)(cleanIn.w / Round8), steps = (int)sendsIn.w;
    [loop] for (int i = 0; i < rows; i++)
    [loop] for (int j = 0; j < Round8; j++)
    {
        // (The lines are closer together about level, where the light of a low sun is.)
        float x = (i + 0.5) / rows * 2.0 - 1.0, c = x * (0.35 + 0.65 * x * x), w = 0.35 + 1.95 * x * x;
        float turn = (j + 0.5) / Round8 * PI, s = sqrt(1.0 - c * c);
        float3 d = float3(s * cos(turn), c, s * sin(turn));
        float end = Ball(p, d, world.x + world.y).y;
        float2 land = Ball(p, d, world.x);
        bool ground = land.x > 1e-4 && land.x < end;
        if (ground)
            end = land.x;
        float towards = dot(d, sunWay), cleanWay = 0.1875 * (1.0 + towards * towards), g = hazeIn.z;
        float k = max(1.0 + g * g - 2.0 * g * towards, 1e-4), hazeWay = 0.25 * (1.0 - g * g) / (k * sqrt(k));
        float k2 = max(1.49 - 1.4 * towards, 1e-4), highWay = 0.25 * 0.51 / (k2 * sqrt(k2));
        float3 got = 0.0, left = 1.0;
        [loop] for (int n = 0; n < steps; n++)
        {
            float f0 = n / (float)steps, f1 = (n + 1.0) / steps, t = end * 0.5 * (f0 * f0 + f1 * f1), pace = end * (f1 * f1 - f0 * f0);
            float3 q = p + d * t;
            float r = length(q), high = max(r - world.x, 0.0), sunUp = asin(clamp(dot(q, sunWay) / r, -1.0, 1.0));
            float4 dense = Dense(high);
            float3 clean = cleanIn.rgb * sendsIn.rgb * dense.x, stops = Stops(dense), passes = exp(-stops * pace);
            float haze = HazeStops() * dense.y, thin = HighStops() * dense.w;
            float3 gives = SunAt(high, sunUp) * (clean * cleanWay + haze * hazeWay + thin * highWay) + RoundAt(high, sunUp, 0) * (clean + haze + thin);
            got += left * gives * (1.0 - passes) / max(stops, 1e-9);
            left *= passes;
        }

        if (ground)
        {
            float3 q = p + d * end;
            float sunUp = asin(clamp(dot(q, sunWay) / length(q), -1.0, 1.0));
            got += left * hazeIn.w * (SunAt(0.0, sunUp) * max(sin(sunUp), 0.0) + RoundAt(0.0, sunUp, 1));
        }

        mean += got * w; all += w;
        down += got * (w * max(c, 0.0)); allDown += w * max(c, 0.0);
        rise += got * (w * max(-c, 0.0)); allRise += w * max(-c, 0.0);
    }

    Into[uint3(id.xy, 0)] = float4(mean / all, 1.0);
    Into[uint3(id.xy, 1)] = float4(down / allDown, 1.0);
    Into[uint3(id.xy, 2)] = float4(rise / allRise, 1.0);
}

// How high the sun is taken to stand for the light at a place: under the level as many times less as the dusk is to be longer. The change from the one slope
// to the other is spread over some degrees either side of the level: with a corner in it there was a soft upright crease down the sky where the sun stands level.
float Sunken(float up)
{
    float w = duskIn.y, less = 1.0 - 1.0 / duskIn.x;
    float k = clamp(up + w, 0.0, 2.0 * w);
    return up > w ? up : up / duskIn.x + less * k * k / (4.0 * w);
}

// How much light there is over level ground with the sun so high; and by how much light is raised there: as an eye opens wider than the game's does.
float OnGround(float up) { return dot(RoundAt(0.0, up, 1) + SunAt(0.0, up) * max(sin(up), 0.0), Seen); }
float Raised(float up, float by) { return by > 0.0 ? clamp(pow(dot(RoundAt(0.0, 0.1, 1), Seen) / max(OnGround(up), 1e-9), by), 1.0, duskIn.w) : 1.0; }
float3 Coloured(float3 c, float by)
{
    float g = dot(c, Seen);
    return max(g + (c - g) * by, 0.0);
}

// The numbers are kept 4096 times as large as they are, so that half-size ones hold the dark end of the dusk as finely as the day. rgb = the light, a = by how
// much it is raised for its own place, as a power of two. Slices: 0 the sun, white from overhead; 1 twice the mean of the light from all round; 2 on a sheet that
// looks up; 3 on one that looks down; 4 (its first row): a = by how much the light is raised for an eye with the sun so high, b = the light on level ground there.
static const float Kept = 4096.0;
[numthreads(8, 8, 1)]
void CSBake(uint3 id : SV_DispatchThreadID)
{
    float h, up;
    PlaceOf(id.xy, h, up);
    float low = Sunken(up);
    float colour = lerp(duskIn.z, 1.0, smoothstep(0.10, 0.45, sin(up))), raise = log2(Raised(low, raiseIn.x));
    float3 white = 1.0 / max(SunAt(0.0, PI * 0.5), 1e-4);
    Into[uint3(id.xy, 0)] = float4(Coloured(SunAt(h, low) / max(SunAt(h, PI * 0.5), 1e-4), colour) * Kept, raise);
    Into[uint3(id.xy, 1)] = float4(Coloured(RoundAt(h, low, 0) * 2.0 * white * moreIn.rgb, colour) * Kept, raise);
    Into[uint3(id.xy, 2)] = float4(Coloured(RoundAt(h, low, 1) * white * moreIn.rgb, colour) * Kept, raise);
    Into[uint3(id.xy, 3)] = float4(Coloured(RoundAt(h, low, 2) * white * moreIn.rgb, colour) * Kept, raise);
    Into[uint3(id.xy, 4)] = float4(0.0, 0.0, OnGround(low) * Kept, log2(Raised(low, raiseIn.y)));
}
