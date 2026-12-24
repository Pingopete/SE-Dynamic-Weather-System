// The cloud's shape: how far inside it a place is, what its edges look like there, and how thick it is.
//
// The shape comes from the cells of rising air (CloudCells.cs), drawn as domes into a nest of square maps about the
// camera's foot point (CloudMaps.hlsl). Each square is twice as wide as the one inside it. A place on a map is two dot
// products: the place's direction against the maps' east and north.
//
// Read by the sky's shaders (Sky.cs puts it into their text: CLOUD_IN_SKY is defined there, and the samplers and the noise
// are theirs) and by the shaders that draw the maps (CloudMaps.hlsl).

#ifndef CLOUD_IN_SKY
SamplerState Round : register(s0);
SamplerState Exact : register(s1);
SamplerState Tile : register(s2);
SamplerState Smooth : register(s3);
Texture3D<float4> Puff : register(t2);
#endif

Texture2DArray<float4> CloudSlices : register(t47);     // 8 to a level: 0 to 6 how far inside the nearest cloud a place is, metres, at 22 heights (four to a layer, neighbours share one); 7: top, vigour, ragged, rain
Texture2DArray<float4> CloudFloor  : register(t48);     // 4 to a level: 0 base (less nestH.y), height of the even sheet over it, how far the sheet is closed (metres), how even the cloud is; 1 wind along the maps' axes (m/s), height of freezing over the base, the sheet's swells (-1 to 1); 2 the even share: how thick, how high; steady rain, drizzle; 3 how dry the air is, how much of what falls is snow, height of the ground (over the low ground, metres), dust
Texture2DArray<float4> CloudHigh   : register(t49);     // 1 to a level: the high sheet and the anvils as they are drawn (CloudVeil.hlsl): how thick, fibres and all (1: a full sheet; more by a tower); base over the low ground and depth, metres; thickness contributed by anvils
Texture2DArray<float4> CloudSpan   : register(t56);     // 1 to a level, with smaller copies: the greatest height that low cloud reaches in a block and all round it, and the least that it begins at; the same two for the high sheet

#define EdgeLooks 5
#define NestMost 6
cbuffer CloudNest : register(b5)
{
    float4 nestG;       // x: the low ground's radius, metres; y: half the width of the innermost square, metres; z: the number of the last square; w: texels a side
    float4 nestH;       // x: the weather's depth, metres; y: the height that bases are kept less; z: the depth over the stock planet's; w: 1 with edges, 0 bare
    float4 nestT;       // x, y: seconds since each copy of the edge noise was in its place; z: how much of the second; w: how far edges can stand out of the bare shape at the most, metres
    float4 nestX;       // x: light takes so much a metre; y: ice's share of that; z: 1 to colour the cloud by its look; w: seconds of the weather's clock since the last frame
    float4 nestE[NestMost];         // for each square: east at its middle; w: the height of its last slice over the base, metres
    float4 nestN[NestMost];         // north; w: how far the air has gone east since it was drawn, metres
    float4 nestC[NestMost];         // its middle, a direction; w: how far north
    float4 edgeOne[EdgeLooks];      // sheet, heap, tower, crown, ragged: size (metres to a block of noise), strength, reach (in lumps: a fifth of the size), kind
    float4 edgeTwo[EdgeLooks];
    float4 edgeAll[EdgeLooks];      // x: how hard (metres from nothing to solid); y: how fast its noise goes up, m/s; z: what each look has of its own (sheet: how much of its swells its underside has, 0 with a noise of its own there; ragged: so many times as wide as high); w: opacity
    float4 nestF;                   // x: the first square on which cloud that is too small or too far to be drawn one by one is laid out as an even share; y: how many of the squares have 43 heights; z: reserved; w: how wide a cell of the picture is a metre away, metres
    float4 nestU[NestMost];         // xy per square: how much further the high sheet has gone than the low cloud, metres east and north; [0].zw: start and end of the far cloud fade, metres
    float4 nestV;                   // for the high sheet's fibres: x, y: seconds since each copy of their noise was in its place; z: how much of the second; w: reserved
    float4 cirrusLook, anvilLook;  // large and fine scales in metres, strength, length in metres
    float4 highSoft;               // softness of cirrus, anvils, then corresponding widths in metres
    float4 edgeUnder[EdgeLooks];    // a noise of the underside's own: size (metres to a block of noise; 0: none, it moves with the edges), strength, reach (in lumps), kind
    float4 edgeShare;               // how much more than a quarter of the edges' movement the undersides of heap, tower, crown and ragged cloud take
    float4 highKinds;               // x: how far an underside can hang down from the bare one at the most, metres; y, z: the kind of noise of cirrus and of anvils; w: reserved
};

// The heights of a square's slices: close together near the base and further apart higher up.
static const float SliceA = 0.45;
// The nearest squares (nestF.y of them) have 43 heights in fourteen layers, the others 22 in seven, so that what stands out of a tall cloud's side near by is not smoothed away from slice to slice.
// After them comes the layer with the top, the vigour, the decay and the rain.
float SliceLayers(float level) { return level < nestF.y ? 14.0 : 7.0; }
float SliceFirst(float level) { return level < nestF.y ? level * 15.0 : nestF.y * 7.0 + level * 8.0; }
float SliceOf(float z, float last, float level) { float y = saturate(z / last); return 3.0 * SliceLayers(level) * (sqrt(SliceA * SliceA + 4.0 * (1.0 - SliceA) * y) - SliceA) / (2.0 * (1.0 - SliceA)); }

struct Spot
{
    float3 w;           // its direction from the planet's middle
    float2 m;           // metres east and north on its square of the maps
    float level, half, blend;       // which square, half its width, how much of the next
    float evenly;       // half the width of a square were they to widen evenly from one to the next: the inner one's where that ends, its own at its rim. (For what goes by how wide the spots are, and must not change all at once at the line between two.)
    float height;       // over the low ground
    bool on;
};

float2 OnMap(float3 w, float level)
{
    uint n = (uint)level;
    return float2(dot(w, nestE[n].xyz), dot(w, nestN[n].xyz)) * nestG.x - float2(nestN[n].w, nestC[n].w);
}

// Where one square of the maps ends and the next takes over, as shares of its half width, measured from the middle the same every way: so the line between two of them is a circle and no square. (What they hold is
// drawn to be alike there: CloudMaps.hlsl, SpotHere and SpotHolds.) A place further out than the second is read from the next square alone.
static const float NestEases = 0.74, NestEnds = 0.94;

Spot SpotOf(float3 p)
{
    Spot s;
    float r = length(p);
    s.w = p / r;
    s.height = r - nestG.x;
    float2 m = OnMap(s.w, 0.0);
    float far = length(m);
    s.level = clamp(ceil(log2(max(far, 1.0) / (nestG.y * NestEnds))), 0.0, nestG.z);
    s.half = nestG.y * exp2(s.level);
    s.blend = s.level < nestG.z ? smoothstep(NestEases, NestEnds, far / s.half) : 0.0;
    s.evenly = s.half * clamp(far / (s.half * NestEnds), 0.5, 1.0);
    s.m = OnMap(s.w, s.level);
    s.on = dot(s.w, nestC[0].xyz) > 0.02 && max(abs(s.m.x), abs(s.m.y)) < s.half;
    return s;
}

// The wind at a place as one way in the world, from what a square's map holds of it: how much of it goes along the square's own east and north. It is level at the place, not at the
// square's middle, and what it has of the middle's way up follows from that. (Left out, it was wrong the more the further from the middle, and the edges it carries did not meet where two squares do.)
float3 WindOf(float3 w, uint n, float2 along)
{
    float3 wind = nestE[n].xyz * along.x + nestN[n].xyz * along.y;
    return wind - nestC[n].xyz * (dot(w, wind) / max(dot(w, nestC[n].xyz), 0.05));
}

// One of the four things the floor of the maps holds (CloudFloor's layers), at a place: where one square goes over into the next, from both. (What falls was read from the one square alone, and at the line between two of them
// the rain, its wind and the height it begins at all changed from one step to the next: a straight edge in the curtains, in the shape of a square.) Not for the wind: WindAt.
float4 FloorIn(Spot s, float which)
{
    float4 a = CloudFloor.SampleLevel(Smooth, float3(0.5 + 0.5 * s.m / s.half, s.level * 4.0 + which), 0);
    [branch] if (s.blend > 0.0)
        a = lerp(a, CloudFloor.SampleLevel(Smooth, float3(0.5 + 0.25 * OnMap(s.w, s.level + 1.0) / s.half, s.level * 4.0 + 4.0 + which), 0), s.blend);
    return a;
}

// The wind that the cloud at a place goes with, as a way in the world, m/s. (Each square has axes of its own, so the two are mixed as ways and not number by number.)
float3 WindAt(Spot s)
{
    float3 wind = WindOf(s.w, (uint)s.level, CloudFloor.SampleLevel(Smooth, float3(0.5 + 0.5 * s.m / s.half, s.level * 4.0 + 1.0), 0).xy);
    [branch] if (s.blend > 0.0)
        wind = lerp(wind, WindOf(s.w, (uint)s.level + 1, CloudFloor.SampleLevel(Smooth, float3(0.5 + 0.25 * OnMap(s.w, s.level + 1.0) / s.half, s.level * 4.0 + 5.0), 0).xy), s.blend);
    return wind;
}

struct Place
{
    float inside;       // metres inside the bare shape (less than nothing: so far outside at the least)
    float z;            // height over the base
    float4 floor0, floor1;
    float3 wind;        // m/s, in the world
    float2 even;        // what is too small or too far to be drawn one by one: how thick, 0 to 1, and how high, metres
    float4 what;        // top, vigour, decay (0 for clear air and healthy cells), rain
};

// How far outside a dome the maps still know of it: further than its edges can stand out, and four spots of the map.
float MarginOf(float half1) { return max(8.0 * half1 / nestG.w, 1.15 * nestT.w) + 10.0; }

// One square's answer. Two looks; with `all` two more.
Place PlaceIn(float3 w, float2 m, float height, float level, float half1, bool all)
{
    Place a;
    float2 uv = 0.5 + 0.5 * m / half1;
    a.floor0 = CloudFloor.SampleLevel(Smooth, float3(uv, level * 4.0), 0);
    a.z = height - a.floor0.x - nestH.y;
    float k = SliceOf(a.z, nestE[(uint)level].w, level), layer = min(floor(k / 3.0), SliceLayers(level) - 1.0), f = k - layer * 3.0;
    float4 s = CloudSlices.SampleLevel(Smooth, float3(uv, SliceFirst(level) + layer), 0);
    // (A curve from slice to slice, so that a round side comes out round and not as a row of flat pieces. Its slope at each slice is between what it is on either side, and none where the one climbs and the other falls:
    // so it never leaves the two heights it runs between. The plain curve through all four swung out beyond the corner where a small cloud's side ends and its top begins: between those two slices a plate of cloud
    // stood round each of them, as wide as the slices are far apart, and seen from high up the gaps between small clouds were full.)
    float3 d = s.yzw - s.xyz;
    float2 both = d.xy * d.yz, turns = both > 0.0 ? 2.0 * both / (d.xy + d.yz) : 0.0;
    float part = min(floor(f), 2.0), t = f - part, u = 1.0 - t;
    float2 ends = part < 0.5 ? s.xy : part < 1.5 ? s.yz : s.zw, slopes = part < 0.5 ? float2(d.x, turns.x) : part < 1.5 ? turns : float2(turns.y, d.z);
    a.inside = ends.x * (1.0 + 2.0 * t) * u * u + ends.y * t * t * (3.0 - 2.0 * t) + t * u * (slopes.x * u - slopes.y * t);
    // (Where the sky is quite full the sides of the cloud are pushed outwards until no hole is left, below the height of the even sheet. Its shoulder is round, over half of its height:
    // where the sheet ends, its side was a cliff.)
    [branch] if (a.floor0.z > 0.0)
    {
        float round1 = 0.5 * max(a.floor0.y, 1.0);
        float2 in2 = float2(max(a.inside, -MarginOf(half1)) + a.floor0.z, a.floor0.y - a.z), off = max(round1 - in2, 0.0);
        a.inside = max(a.inside, max(min(in2.x, in2.y), round1) - (min(in2.x, in2.y) < round1 ? length(off) : 0.0));
    }

    a.floor1 = a.what = 0.0;
    a.wind = 0.0;
    a.even = 0.0;
    [branch] if (level >= nestF.x)
        a.even = CloudFloor.SampleLevel(Smooth, float3(uv, level * 4.0 + 2.0), 0).xy;
    if (all)
    {
        a.floor1 = CloudFloor.SampleLevel(Smooth, float3(uv, level * 4.0 + 1.0), 0);
        a.wind = WindOf(w, (uint)level, a.floor1.xy);
        a.what = CloudSlices.SampleLevel(Smooth, float3(uv, SliceFirst(level) + SliceLayers(level)), 0);
    }

    return a;
}

Place PlaceAt(Spot s, bool all)
{
    Place a = PlaceIn(s.w, s.m, s.height, s.level, s.half, all);
    [branch] if (s.blend > 0.0)
    {
        Place b = PlaceIn(s.w, OnMap(s.w, s.level + 1.0), s.height, s.level + 1.0, s.half * 2.0, all);
        a.inside = lerp(a.inside, b.inside, s.blend);
        a.z = lerp(a.z, b.z, s.blend);
        a.floor0 = lerp(a.floor0, b.floor0, s.blend);
        a.floor1 = lerp(a.floor1, b.floor1, s.blend);
        a.wind = lerp(a.wind, b.wind, s.blend);
        a.what = lerp(a.what, b.what, s.blend);
        a.even = lerp(a.even, b.even, s.blend);
    }

    return a;
}

// The rest of what is known about a place, when the first is there already: two looks.
void MoreOf(Spot s, inout Place a)
{
    float2 uv = 0.5 + 0.5 * s.m / s.half;
    a.floor1 = CloudFloor.SampleLevel(Smooth, float3(uv, s.level * 4.0 + 1.0), 0);
    a.wind = WindOf(s.w, (uint)s.level, a.floor1.xy);
    a.what = CloudSlices.SampleLevel(Smooth, float3(uv, SliceFirst(s.level) + SliceLayers(s.level)), 0);
    [branch] if (s.blend > 0.0)
    {
        // (The two squares have axes of their own: their winds are mixed as ways in the world, not number by number.)
        uv = 0.5 + 0.25 * OnMap(s.w, s.level + 1.0) / s.half;
        float4 other = CloudFloor.SampleLevel(Smooth, float3(uv, s.level * 4.0 + 5.0), 0);
        a.floor1 = lerp(a.floor1, other, s.blend);
        a.wind = lerp(a.wind, WindOf(s.w, (uint)s.level + 1, other.xy), s.blend);
        a.what = lerp(a.what, CloudSlices.SampleLevel(Smooth, float3(uv, SliceFirst(s.level + 1.0) + SliceLayers(s.level + 1.0)), 0), s.blend);
    }
}

// ---- edges ----------------------------------------------------------------------------------------------------------

// What bites: 0 to 1, about 0.38 in the middle. 0 rounded heads packed together, 1 broad rounded lobes, 2 soft swells, 3 streaks, 4 sharp ridges, 5 round pits, 6 lobes with heads on them.
// (The menu names them: CloudLooks.Types.)
float EdgeBite(float4 s, float kind)
{
    if (kind < 0.5) return s.b;
    if (kind < 1.5) return saturate(1.15 - s.g * 1.25);
    if (kind < 2.5) return saturate((s.r - 0.5) * 2.6 + 0.5);
    if (kind < 3.5) return saturate(1.0 - abs(s.r - s.a) * 5.0);
    if (kind < 4.5) return saturate(abs(s.r - 0.5) * 5.0);
    if (kind < 5.5) return 1.0 - s.b;
    return saturate((0.5 * (s.b + saturate(1.15 - s.g * 1.25)) - 0.38) * 1.4 + 0.38);
}

static const float4 EdgeMean = float4(0.375, 0.384, 0.512, 0.413);      // (measured over the whole block; CloudLooks.Mean is the same)
static const float3 EdgeMean4 = float3(0.431, 0.625, 0.380);

// How wide a cell of the picture is where the edges are asked about, metres. The noise is read as blurred as that (its smaller copies: Halvings in Sky.cs): heads smaller than a cell
// are seen by chance, another way in each frame, and far cloud drawn in coarse cells was covered in glittering grains.
static float EdgeCell = 0.0;

// How far one size of noise moves the surface at a place: more than nothing outwards, less inwards, metres. Nothing on the whole, so edges take no cloud away and add none.
float EdgeMoves(float3 rel, float3 wind, float3 up, float4 edge, float rise, float seen, float3 off)
{
    float mean = edge.w < 0.5 ? EdgeMean.x : edge.w < 1.5 ? EdgeMean.y : edge.w < 2.5 ? EdgeMean.z : edge.w < 3.5 ? EdgeMean.w : edge.w < 4.5 ? EdgeMean4.x : edge.w < 5.5 ? EdgeMean4.y : EdgeMean4.z;
    float3 carried = wind + up * rise;
    float one = 0.0, two = 0.0, t = nestT.z, blur = log2(max(EdgeCell * 128.0 / edge.x, 1.0));
    // (Streaks are where two noises are alike, and blurred ones are alike everywhere: they go as they blur. So do ridges, where one is at its middle.)
    if (edge.w > 2.5 && edge.w < 4.5)
        seen *= saturate(1.5 - 0.5 * blur);
    // Once this layer has faded away, neither of its noise samples can move the edge.
    [branch] if (seen == 0.0 || edge.y == 0.0 || edge.z == 0.0)
        return 0.0;
    [branch] if (t < 0.999)
        one = EdgeBite(Puff.SampleLevel(Tile, (rel - carried * nestT.x) / edge.x + off, blur), edge.w) - mean;
    [branch] if (t > 0.001)
        two = EdgeBite(Puff.SampleLevel(Tile, (rel - carried * nestT.y) / edge.x + off.yzx + 0.37, blur), edge.w) - mean;
    float bite = (one * (1.0 - t) + two * t) / sqrt(max((1.0 - t) * (1.0 - t) + t * t, 0.25));
    return -clamp(bite * edge.y, -1.0, 1.0) * edge.z * 0.2 * edge.x * seen;
}

// How strong a look's edges are, by the stronger of its two noises: next to nothing is bare cloud. (0.83: as built the large noise is the stronger one for every look.)
float EdgeStrong(int look) { return max(edgeOne[look].y, 0.83 * min(edgeTwo[look].y, 8.0 * edgeTwo[look].z)); }

float EdgeSeen(float away, float width) { return saturate(2.0 - away / (width * 40.0)); }

// How much of each look there is at a place: sheet, heap, tower, ice, ragged. They come to 1.
void LooksAt(Place a, out float looks[EdgeLooks])
{
    float ice = smoothstep(0.10, 0.30, (a.z - a.floor1.z) / nestH.x), left = 1.0 - ice;
    // (The even sheet is a floor: what stands on it is a heap or a tower like any other, and has their edges.)
    float stands = smoothstep(1.05, 1.6, a.z / max(a.floor0.y, 0.02 * nestH.x));
    float even = left * saturate(a.floor0.w * (1.0 - smoothstep(0.2, 0.5, a.what.y)) * (1.0 - stands));
    left -= even;
    // (Never all of a look: a cloud that falls to scraps stands beside one that does not, and they are of one stuff.)
    // Only an ageing cell supplies decay. An empty texel at a live cloud's edge
    // used to look like a fully disintegrated cloud after filtering.
    float ragged = 0.78 * left * smoothstep(0.30, 0.86, a.what.z) * (1.0 - smoothstep(0.12, 0.48, a.what.y));
    left -= ragged;
    // (A tower is what is as tall as one, as well as vigorous: a small heap that happens to be vigorous had a tower's broad smooth lobes, and stood like glass beside its neighbours.)
    float tower = left * smoothstep(0.35, 0.75, a.what.y) * smoothstep(0.22, 0.45, a.what.x / nestH.x);
    looks[0] = even; looks[1] = left - tower; looks[2] = tower; looks[3] = ice; looks[4] = ragged;
}

// The colours of the looks, for the view that shows which is where. (The menu names them: yellow, green, red, orange, violet.)
float3 TintOf(float looks[EdgeLooks])
{
    return looks[0] * float3(1.0, 0.82, 0.15) + looks[1] * float3(0.25, 1.0, 0.3) + looks[2] * float3(1.0, 0.25, 0.15) + looks[3] * float3(1.0, 0.52, 0.04) + looks[4] * float3(0.85, 0.0, 1.0);
}

// ---- the density ------------------------------------------------------------------------------------------------------

static float3 LookTint = 1.0;       // (for the view that colours the cloud by its look: what the last place asked about was)

// What else the last place asked about was, for the walk (CloudWalk.hlsl): how far inside the surface it is, edges and all, metres (less than nothing: so far outside, or nearly);
// how far it certainly is to any cloud; how many metres it is from nothing to solid there, and how thick its solid cloud is.
static float CloudIn = -1e4, CloudFree = 0.0, CloudHard = 30.0, CloudFull = 1.0;

// The asker is looking for cloud and not at it: edges that stand out of the bare shape further than they hardly ever do are passed over.
static bool LookSeeks = false;

// How long a stretch of a line the asker's look stands for, metres. 0: the place alone. Else the answer is how much of such a stretch is in cloud, if it goes straight through the
// surface: light that is looked for at a few places only would else be all there at one place and all gone at the next.
static float LookWide = 0.0;

// How many metres up or down that stretch goes. The high sheet is thin for its width, and what a stretch meets of it is worked out from its top to its bottom, not from one place in it:
// so it does not matter where the looks fall, and a few long ones are enough.
static float LookRise = 0.0;
static float3 LookWay = 0.0;            // and the whole of the stretch, from its lower end to its upper

// What the asker wants to know of: the low cloud, the high sheet with the anvils; and which of them the last ClearAhead found can be where it was asked.
static bool AskLow = true, AskHigh = true, MayLow = true, MayHigh = true;

// Without the edges: for a look that stands for a stretch which edges do not change much.
static bool LookPlain = false;

// How long the first step into the cloud should be, from its surface: half of what hides a thing, with the surface as soft as it is there. (0.008 of ground.w is what cloud takes from light in a metre: see the walk.)
#ifdef CLOUD_IN_SKY
float CloudPace() { float takes = 0.008 * max(ground.w, 0.01) * CloudFull; return max(sqrt(CloudHard / takes), 0.5 / takes); }
#endif

// How much of the cloud that is so far off is an even share and not whole cells any more, 0 to 1: from high over the planet the largest cells are lumps of a few pixels, and ran together to plates with hard rims.
// VSDomes, PSFloor and the walk all fade over the same share of the planet's radius (CloudMaps.FarFade).
float FarAll(float away) { return smoothstep(nestU[0].z, nestU[0].w, away); }

// Cloud too small or too far to be drawn one by one: an even share of it from the base to as high as it stands as a rule, less at both ends.
// Straight through, it hides as much of what is behind it as the cells would.
float EvenAt(Place a)
{
    float y = a.z / max(a.even.y, 1.0);
    return saturate(1.25 * a.even.x * saturate(y * 10.0) * saturate((1.0 - y) / 0.3));
}

// Of that share, at the last place that was asked about: how far it is up to its top and down to its foot, and how wide a spot of the map is there, metres (0: there is none here). (The walk goes through it from end to end.)
static float3 ThinHas = 0.0;

// The cloud at a place together with that share. Where the share is the thicker of the two the walk is told that there is no surface to look for; and nobody may go over it because the nearest whole cloud is far off.
// (Nor over what the next spot of the map may have of it, where this one has none: by the nearest whole cloud alone a line that came to a gap went on for several kilometres, through the thin layer and out below
// it, and every gap in far cloud had the straight sides of the block in which it was first looked at.)
float WithThin(float cloud, float thin, Place a, Spot s)
{
    if (s.level + (s.blend > 0.0 ? 1.0 : 0.0) >= nestF.x)
    {
        float spot = 2.0 * s.half / nestG.w;
        CloudFree = min(CloudFree, a.even.x > 0.00005 ? max(max(a.z - a.even.y, -a.z), 0.0) : spot);
        ThinHas = float3(a.even.y - a.z, a.z, a.even.x > 0.00005 ? spot : 0.0);
    }

    [branch] if (thin > 0.00002 && thin > cloud)
    {
        CloudIn = 0.0;
        CloudHard = max(0.3 * a.even.y, 1.0);
        CloudFull = max(thin, 0.05);
    }

    return max(cloud, thin);
}

// How thick the cloud is at a place, 0 to 1. `fine`: with the finer of the two edges. `wide`: how wide a look the asker has at this distance, metres (nothing narrower is drawn hard).
// free: how far it is to the nearest cloud at the least, when there is none here.
float CloudAt(float3 p, bool fine, float away, out Place a, out float free, out float crease)
{
    Spot s = SpotOf(p);
    a = (Place)0;
    free = 1e9;
    crease = 0.0;
    ThinHas = 0.0;
    [branch] if (!s.on)
        return 0.0;

    a = PlaceAt(s, false);
    // (While the one takes over from the other the cells thin out, each as far as keeps the sky as full as it was: solid ones hide as much as they ever did until there is next to nothing of them left.)
    float thin = EvenAt(a), gone = FarAll(away), whole = gone > 0.0 ? saturate(-log(max(gone, 1e-4)) / 8.0) : 1.0;
    float most = nestH.w > 0.5 ? nestT.w : 0.0, hangs = nestH.w > 0.5 ? highKinds.x : 0.0;
    free = min(-a.inside, MarginOf(s.half)) - most;
    // (No wider than the maps can tell: they know how far a surface is only so far outside it.)
    // (How soft that lets a surface be goes by the evenly widening spots: by the square's own a deck beyond the line had deeper hollows and was darker, and the line could be seen.)
    float margin = MarginOf(s.half), wide = min(LookWide, 2.0 * (MarginOf(s.evenly) - most));
    [branch] if (free > 0.5 * wide || a.z < -hangs - 0.5 * wide || LookSeeks && -a.inside > 0.6 * most)
    {
        // (Further outside than the margin the maps know of no cloud, and not how far it is.)
        free = max(free, -a.z - hangs);
        CloudIn = -a.inside > 0.98 * margin ? -1e4 : min(a.inside, a.z) + 0.3 * most;
        CloudFree = max(free, 0.0);
        return WithThin(0.0, thin, a, s);
    }

    free = 0.0;
    CloudFree = 0.0;
    float hard = 30.0 * nestH.z;
    CloudHard = hard;
    CloudFull = 1.0;
    EdgeCell = away * nestF.w;
    [branch] if (nestH.w < 0.5 || LookPlain)
    {
        // Bare.
        hard *= 0.5;
        CloudHard = hard;
        CloudIn = min(a.inside, a.z);
        [branch] if (nestX.z > 0.5 && !LookPlain)
        {
            // (The colours show where each look would be. The place itself is left as it was: the rest of the drawing takes it that bare cloud knows nothing of rain.)
            Place b = a;
            MoreOf(s, b);
            float would[EdgeLooks];
            LooksAt(b, would);
            LookTint = TintOf(would);
        }

        CloudFull = max(whole, 0.15);
        return WithThin(saturate((CloudIn + 0.5 * wide) / (hard + wide)) * whole, thin, a, s);
    }

    // (Deep inside nothing at the edge is felt.)
    CloudIn = min(a.inside, a.z) - most;
    // (Where cells are going over into the even share the walk's steps are no longer than through cloud a seventh as thick as it is: by what is left of it they were longer than the cell is deep.)
    CloudFull = max(whole, 0.15);
    float core = CloudIn - 0.5 * wide;
    [branch] if (core > 4.0 * hard)
        return WithThin(whole, thin, a, s);

    MoreOf(s, a);
    float looks[EdgeLooks];
    LooksAt(a, looks);
    int first = 0, second = 1;
    [unroll] for (int n = 1; n < EdgeLooks; n++)
        if (looks[n] > looks[first]) first = n;
    second = first == 0 ? 1 : 0;
    [unroll] for (int q = 0; q < EdgeLooks; q++)
        if (q != first && looks[q] > looks[second]) second = q;
    // (Two of them are drawn. Both count by how much more there is of them than of the third: so when one takes the place of another there is none of either left, and no line shows where that is.)
    float third = 0.0;
    [unroll] for (int t = 0; t < EdgeLooks; t++)
        if (t != first && t != second) third = max(third, looks[t]);
    float share = (looks[second] - third) / max(looks[first] + looks[second] - 2.0 * third, 1e-4);
    share = share > 0.01 ? share : 0.0;

    float3 up = s.w, wind = a.wind;
    float3 rel = p;
    float moves = 0.0, under = 0.0, solid = 0.0, opacity = 0.0;
    [unroll] for (int k = 0; k < 2; k++)
    {
        int look = k == 0 ? first : second;
        float part = k == 0 ? 1.0 - share : share;
        [branch] if (part > 0.0)
        {
            float4 one = edgeOne[look], two = edgeTwo[look], all = edgeAll[look];
            float3 at = rel;
            // (A wide even sheet would show that the block of noise comes again and again: the sheet's own swells push it about.)
            if (look == 0)
                at += (nestE[0].xyz - 0.6 * nestN[0].xyz) * (a.floor1.w * 0.45 * one.x);
            // (What is torn off lies flat. It is drawn out by height, which every place has of its own: along the wind there is nothing fixed to measure from, and the shreds would swim as the camera goes.)
            if (look == 4)
                at += up * (a.z * (all.z - 1.0));

            // (What is folded in is darker, the more the deeper. On the underside of an even sheet it is the other way about: what hangs down is thicker, and light comes in where the sheet is thin.)
            float m = EdgeMoves(at, wind, up, one, all.y, EdgeSeen(away, one.x), float3(0.13, 0.71, 0.47));
            // (And more so: there is no sun down there to show a shape by.)
            float turned = look == 0 ? 1.8 - 2.8 * smoothstep(0.25, 0.65, a.z / max(a.floor0.y, 1.0)) : -1.0;
            // (An underside with a noise of its own does not move with the edges, and is not darkened by them.)
            float4 own = edgeUnder[look];
            if (look == 0 && own.x > 0.0)
                turned = min(turned, 0.0);
            crease += part * 0.7 * saturate(turned * m / max(one.z * 0.2 * one.x, 1.0));
            [branch] if (fine)
            {
                float n2 = EdgeMoves(at, wind, up, two, all.y, EdgeSeen(away, two.x), float3(0.83, 0.29, 0.61));
                crease += part * (look == 0 ? 0.5 : 0.35) * saturate(turned * n2 / max(two.z * 0.2 * two.x, 1.0));
                m += n2;
                // (From near the small heads have smaller ones on them: the same again, four times as small. Gone two kilometres away, where it would be no more than a shimmer.)
                float near = look == 0 || look == 3 ? 0.0 : saturate(2.0 - away / (2.4 * two.x));
                [branch] if (near > 0.0)
                {
                    float n3 = EdgeMoves(at, wind, up, float4(0.24 * two.x, two.y, 1.4 * two.z, two.w), all.y, near, float3(0.37, 0.59, 0.19));
                    crease += part * 0.25 * saturate(-n3 / max(1.4 * two.z * 0.2 * 0.24 * two.x, 1.0));
                    m += n3;
                }
            }

            // (The even sheet can be thin, and fog is: its edges go no deeper than a third of it.)
            if (look == 0)
                m *= min(1.0, 0.3 * a.floor0.y / (0.2 * (one.x * one.z + two.x * two.z)));
            // Dissolve the parent silhouette inward. Large noise scales should
            // change the pattern without pushing detached slabs out into the air.
            if (look == 4)
                m = min(m, 0.0) + 0.12 * max(m, 0.0);
            moves += part * m;
            // The underside's own noise, near the base only: higher up than it reaches it would not be felt.
            [branch] if (own.x > 0.0)
            {
                float deep = max(own.z * 0.2 * own.x, 1.0), low = saturate(2.0 + (all.x + 60.0 * nestH.z + 0.5 * wide - a.z) / deep);
                [branch] if (low > 0.0)
                {
                    // (As above: the sheet's is pushed about, a sheet's goes no deeper than a third of it, and what dissolves hardly stands out. What hangs down is darker.)
                    float3 from = look == 0 ? rel + (nestE[0].xyz - 0.6 * nestN[0].xyz) * (a.floor1.w * 0.45 * own.x) : at;
                    float u = low * EdgeMoves(from, wind, up, own, 0.0, EdgeSeen(away, own.x), float3(0.59, 0.07, 0.41));
                    if (look == 0)
                        u *= min(1.0, 0.3 * a.floor0.y / deep);
                    if (look == 4)
                        u = min(u, 0.0) + 0.12 * max(u, 0.0);
                    under += part * u;
                    crease += part * 0.7 * saturate(1.8 * u / deep);
                }
            }

            solid += part * log(all.x);
            opacity += part * all.w;
        }
    }

    // (Drawn in coarse cells its face is as soft as a cell is wide, up to a point, and no thicker than that of bare cloud: a hard outline that goes through a cell is there in one frame and gone in the next.)
    float coarse = saturate(EdgeStrong(first) * 4.0);
    hard = max(exp(solid), coarse * min(1.5 * EdgeCell, 60.0 * nestH.z));
    opacity = opacity > 1.0 ? lerp(opacity, 1.0, saturate(EdgeCell / 8.0)) : opacity;
    // (Fog, and the thinnest of sheets, can be seen into: a third as thick as cloud where the sheet is only a fiftieth of the weather's depth high.)
    // (With the strength of its look at 0 a sheet is bare cloud, and no thinner than that.)
    opacity *= lerp(1.0, lerp(0.33, 1.0, saturate((a.floor0.y / nestH.x - 0.02) / 0.05)), looks[0] * saturate(EdgeStrong(0) * 4.0));
    crease = min(crease, 1.0);
    [branch] if (nestX.z > 0.5)
        LookTint = TintOf(looks);
    opacity *= whole;
    // (The underside is level: edges move it by a quarter of what they move the rest, or by as much as its look says. Never further down than cloud is looked for.)
    moves = min(moves, most);
    float inside = min(a.inside + moves, a.z + min((lerp(0.25, edgeAll[0].z, looks[0]) + dot(edgeShare, float4(looks[1], looks[2], looks[3], looks[4]))) * moves + under, hangs));
    // The whole sample now lies beyond the furthest edge. Bring the detailed
    // look to the same density, shading and step size as the deep shortcut.
    // Otherwise crossing its boundary instantly loses all rain and creases.
    [branch] if (core > 0.0)
    {
        float blend = core / (4.0 * CloudHard);
        crease *= 1.0 - blend;
        a.what.w *= 1.0 - blend;
        opacity = lerp(opacity, whole, blend);
        inside = lerp(inside, CloudIn, blend);
        hard = lerp(hard, CloudHard, blend);
    }
    CloudIn = inside;
    CloudHard = hard;
    CloudFull = max(opacity, 0.15);
    return WithThin(saturate((inside + 0.5 * wide) / (hard + wide)) * opacity, thin, a, s);
}

// How far until a line that climbs so much a metre comes to a layer between two heights (x top, y base): 0 inside it. (The planet falls away under a line, so it comes down to a top later than it would over flat ground, and up to a base sooner.)
float Gap(float height, float climb, float2 layer)
{
    if (height > layer.x)
        return climb < 0.0 ? (height - layer.x) / -climb : 1e6;
    if (height < layer.y)
        return nestG.x * (sqrt(climb * climb + 2.0 * (layer.y - height) / nestG.x) - climb);
    return 0.0;
}

// How far a line of sight can go from a place without meeting cloud, metres: 0 if that cannot be told here.
// size: which of the smaller copies was read last; the walk keeps it from one step to the next, so that in the clear one look is enough.
// within: how far the line has to go to cross the whole depth of the cloud that it is in or will come to in this block. No step may be longer than a share of it, or a step from far off goes over the cloud, or lands in its dark middle.
// which: 0 low cloud alone, 1 the high sheet and the anvils alone, 2 either.
float ClearAhead(float3 p, float3 dir, int which, inout float size, out float within)
{
    within = 1e9;
    MayLow = true;
    MayHigh = true;
    Spot s = SpotOf(p);
    [branch] if (!s.on)
        return 0.0;
    float climb = dot(dir, s.w), flat = sqrt(saturate(1.0 - climb * climb)), got = 0.0;
    float2 uv = 0.5 + 0.5 * s.m / s.half;
    float block = 8.0 * 2.0 * s.half / nestG.w;
    // (A square's blocks know nothing of what stands past its edge, so no further at a time than to there; only past the outermost is there nothing more. A whole block further than the edge the line went over the next hill of cloud, and what was behind showed as a dark hole with straight sides.)
    float2 goes = float2(dot(dir, nestE[(uint)s.level].xyz), dot(dir, nestN[(uint)s.level].xyz)), rest = (s.half - s.m * (goes < 0.0 ? -1.0 : 1.0)) / max(abs(goes), 1e-4);
    float edge = s.level < nestG.z ? min(rest.x, rest.y) : 1e9;
    [loop] for (uint n = 0; n < 2; n++)
    {
        // Match the wind offset in HighMap. The low map travels at a different speed.
        float2 iceUV = uv - 0.5 * nestU[(uint)s.level].xy / s.half;
        float4 span = CloudSpan.SampleLevel(Exact, float3(which == 1 ? iceUV : uv, s.level), size) + nestH.y;
        if (which == 2)
            span.zw = CloudSpan.SampleLevel(Exact, float3(iceUV, s.level), size).zw + nestH.y;
        // Near a handover HighMap blends two squares. Either can contain a thin sheet.
        [branch] if (which != 0 && s.level < nestG.z && length(s.m) + block * exp2(size) >= NestEases * s.half)
        {
            float2 parent = OnMap(s.w, s.level + 1.0) - nestU[(uint)s.level + 1].xy;
            float2 other = CloudSpan.SampleLevel(Exact, float3(0.5 + 0.25 * parent / s.half, s.level + 1.0), size).zw + nestH.y;
            span.zw = float2(max(span.z, other.x), min(span.w, other.y));
        }
        // (How far the line stays within the blocks that were taken together; straight up or down for ever.)
        float wide = block * exp2(size), reach = min(wide / max(flat, wide / 30000.0), edge);
        float low = Gap(s.height, climb, span.xy), high = Gap(s.height, climb, span.zw), gap = which == 0 ? low : which == 1 ? high : min(low, high);
        got = min(gap, reach);
        MayLow = low <= 0.0;
        MayHigh = high <= 0.0;
        within = 1e9;
        if (low < reach && which != 1)
            within = (span.x - span.y) / max(abs(climb), 0.05);
        if (high < reach && which != 0)
            within = min(within, (span.z - span.w) / max(abs(climb), 0.05));
        if (gap >= reach)
        {
            size = min(size + 1.0, 4.0);
            return got;
        }

        if (gap > 0.5 * reach || size < 0.5)
            return got;
        size = max(size - 2.0, 0.0);
    }

    return got;
}

#ifdef CLOUD_IN_SKY
// The same for a line of sight, so far along it. It is seen where the game has let the far world down to, and the cloud is asked for where it stands (see Stood in Sky.cs): over the stretch
// in which the world comes down, between 30 and some 70 km off, the line goes through the standing world at another slope. No further at a time than to either end of that stretch.
float ClearOn(float3 dir, float at, int which, inout float size, out float within)
{
    float3 p = Stood(dir, at) * at, way = dir;
    float until = 1e9, longer = 1.0;
    [branch] if (farOff.z > 0.0)
    {
        float3 upward = normalize(p - planet.xyz);
        float room = 50000.0 - farOff.z * dot(dir, upward), ends = 30000.0 + 0.8 * room;
        if (at < 30000.0)
            until = 30000.0 - at;
        else if (at < ends)
        {
            until = ends - at;
            way += upward * (farOff.z / room);
            longer = length(way);
            way /= longer;
        }
    }

    float clear = ClearAhead(p - planet.xyz, way, which, size, within);
    within /= longer;
    return min(clear / longer, until);
}
#endif

// How much of the high sheet there is from its base to a share of its depth.
float HighUpTo(float y) { return y < 0.25 ? 2.0 * y * y : y < 0.5 ? y - 0.125 : 0.625 - (1.0 - y) * (1.0 - y); }

// What the map of the high sheet holds of a place (CloudHigh), where the wind up there has carried it since it was drawn.
float4 HighMap(float3 p)
{
    Spot s = SpotOf(p);
    [branch] if (!s.on)
        return 0.0;
    float4 h = CloudHigh.SampleLevel(Smooth, float3(0.5 + 0.5 * (s.m - nestU[(uint)s.level].xy) / s.half, s.level), 0);
    [branch] if (s.blend > 0.0)
        h = lerp(h, CloudHigh.SampleLevel(Smooth, float3(0.5 + 0.25 * (OnMap(s.w, s.level + 1.0) - nestU[(uint)s.level + 1].xy) / s.half, s.level + 1.0), 0), s.blend);
    return h;
}

// Where on the asker's stretch the sheet was found by the last HighAt: so much of LookWay on from its middle, -0.5 to 0.5; and how much of the stretch lies in it.
static float IceOff = 0.0, IceLong = 1.0, IceAnvil = 0.0;
static bool IceView = false;

// Even a level ray crosses the curved underside of an anvil. Integrate
// in sheet coordinates. Return mean density, position, fraction inside
// and density contributed by the anvil over this half of the step.
float4 HighPart(float4 a, float4 b, float ra, float rb)
{
    if (max(a.x, b.x) <= 0.0) return 0.0;
    // Keep a clear endpoint from pulling the rim towards an unrelated height.
    if (a.x <= 0.0) a.yz = b.yz;
    if (b.x <= 0.0) b.yz = a.yz;
    float u = (ra - a.y) / max(a.z, 1.0), v = (rb - b.y) / max(b.z, 1.0);
    float lo = saturate(min(u, v)), hi = saturate(max(u, v)), span = hi - lo;
    if (span <= 0.0 && (u <= 0.0 || u >= 1.0)) return 0.0;
    float mid = 0.5 * (lo + hi), dy = abs(v - u);
    float inside = dy > 1e-5 ? saturate(span / dy) : 1.0;
    float at = dy > 1e-5 ? saturate((mid - u) / (v - u)) : 0.5;
    float profile = span > 0.01 ? (HighUpTo(hi) - HighUpTo(lo)) / span
        : saturate(mid * 4.0) * saturate((1.0 - mid) * 2.0);
    float2 mass = lerp(a.xw, b.xw, at) * (inside * profile);
    return float4(mass.x, at, inside, mass.y);
}

float HighAt(float3 p)
{
    IceOff = 0.0;
    IceLong = 1.0;
    float4 h = HighMap(p);
    float high = length(p) - nestG.x;
    [branch] if (IceView)
    {
        // Sample the actual planet and sheet at both ends, even if the middle missed.
        float3 a = p - 0.5 * LookWay, b = p + 0.5 * LookWay;
        float4 left = HighPart(HighMap(a), h, length(a) - nestG.x, high);
        float4 right = HighPart(h, HighMap(b), high, length(b) - nestG.x);
        float total = left.x + right.x, safe = max(total, 1e-8);
        IceOff = 0.5 * (left.x * (left.y - 1.0) + right.x * right.y) / safe;
        IceLong = 0.5 * (left.z + right.z);
        IceAnvil = saturate((left.w + right.w) / safe);
        return 0.5 * total;
    }

    // Short light and probe samples keep the single map lookup.
    IceAnvil = saturate(h.w / max(h.x, 1e-8));
    float deep = max(h.z, 1.0), y = (high - h.y) / deep, rises = 0.5 * LookRise / deep;
    float from = saturate(y - rises), to = saturate(y + rises);
    if (h.x > 0.0)
        CloudFree = min(CloudFree, max(max(high - h.y - deep, h.y - high), 0.0));
    if (h.x <= 0.0001 || to <= 0.0 || from >= 1.0) return 0.0;
    return h.x * (rises > 0.01 ? (HighUpTo(to) - HighUpTo(from)) / (2.0 * rises) : saturate(y * 4.0) * saturate((1.0 - y) * 2.0));
}
