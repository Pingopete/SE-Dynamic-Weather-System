// The new drawing of the cloud: the contract between its parts (near-far-plan.md, sections 2 and 5). Owner: the joiner (the whole).
// Read only for the map builder and the rays builder: a change is asked of the joiner by a line in docs-research/tools/night/mail/whole.txt.
// CloudDraw.Contract.cs has the same in C#, in doubles where the plan says so; tools/cloud-draw-check.ps1 holds the two together.
//
// It is put into the near rays' text (Sky.NearText, through the sky's //@ lines). Of the sky's text it uses only the sampler Smooth (CutAt).

#ifndef CLOUD_DRAW_CONTRACT
#define CLOUD_DRAW_CONTRACT

// The constants of every shader of the new drawing (b8, eight float4; CloudDraw.Contract.cs DrawConstants).
cbuffer DrawConstants : register(b8)
{
    float4 cutWent;     // xyz: Wv = Vrel x T, how far the cloud slides against the camera between two photographs (m); w: U = 3 m/s x T x rate, its growth (m)
    float4 cutBall;     // xyz: M - C, the planet's middle from the camera (m, from doubles); w: h, the camera's height over the ball Rb (m)
    float4 cutMore;     // x: Rb, the ball the map's photographs lie on (m); y: w, the angle of a pixel; z: drawSlide; w: drawFixed (m, 0: by itself)
    float4 cutUse;      // x, y: 0.15 and 0.22, where the ball gives way to directions (sin e); z: 1 = the map is on; w: drawShow
    float4 drawGrid;    // x, y: corners of Cut across and down; z: 16, pixels from one corner to the next; w: g, the governor's factor
    float4 drawWind;    // xyz: the wind used for Vrel (m/s); w: seconds since the last frame
    float4 drawLook;    // x: DrawLooksMost (160); y: the tolerance at g = 1 (8); z: the near rays' lid, in work; w: 1 after a jump
    float4 drawPace;    // x: T, the time between photographs (s); y: rate, the weather clock's speed; z: frames a second as taken; w: the map's places are walked so many times finer (4)
};

// One line to be walked (16 bytes; 5.2). Kind 0, a near ray: what = (spacing code << 23) | (j << 12) | i, code 0 = 16 px, 1 = 8, 2 = 4, 3 = 2,
// (i, j) the corner in the picture of that spacing + 16; from, to in metres. Kind 1, a place of the map's photograph: what = 0x80000000 |
// (slot << 13) | place, slot 0 to 39 in MapShots, place = i + 72 j; from = to = spare = 0 (MapLine works them out).
struct DrawEntry { uint what; float from; float to; uint spare; };
static const uint DrawListMost = 524288;
static const uint DrawPlaces = 5184;
static const uint DrawMapKind = 0x80000000u;

uint DrawNearWhat(uint code, uint2 corner) { return (code << 23) | ((corner.y + 16u) << 12) | (corner.x + 16u); }
uint DrawMapWhat(uint slot, uint place) { return DrawMapKind | (slot << 13) | place; }

// Who draws a piece of cloud (2.2): for the line d from the camera, 1/S3 and 1/S1, metres. Nearer than S3 the near rays alone, beyond S1 the
// map alone, between the two both, sharing the density by Over. (0, 0): the map is off, the near rays draw everything.
float2 Ends(float3 d)
{
    [branch] if (cutUse.z < 0.5)
        return 0.0;
    [branch] if (cutMore.w > 0.0)
        return float2(3.0 / cutMore.w, 1.0 / cutMore.w);
    // Where the line meets the ball Rb, seen from the camera (2.1): P, and how steeply (sin e).
    float h = cutBall.w, rb = cutMore.x, q = h * (2.0 * rb + h), b = dot(-cutBall.xyz, d), inside = b * b - q;
    bool meets = h > 0.0 && b < 0.0 && inside > 0.0;
    float root = sqrt(max(inside, 0.0)), p = meets ? q / (root - b) : 1e30;
    float o = meets ? smoothstep(cutUse.x, cutUse.y, root / rb) : 0.0;
    // How far the cloud slides square to the line between two photographs, with a floor of three tenths of the whole for what slides along it.
    float3 went = cutWent.xyz - d * dot(cutWent.xyz, d);
    float side = sqrt(dot(went, went) + 0.09 * dot(cutWent.xyz, cutWent.xyz));
    float k = (2.0 - o) * cutMore.z, w = cutMore.y, slid = side + cutWent.w;
    float s1 = slid / max(k * w + side * o / p, 1e-12), s3 = slid / max(3.0 * k * w + side * o / p, 1e-12);
    s1 = lerp(s1, min(s1, p), o);
    s3 = lerp(s3, min(s3, p), o);
    // (Never nearer than 50 m: a camera at rest in still air would give nought, and the map would have to draw the cloud it stands in.)
    return float2(1.0 / max(s3, 50.0), 1.0 / max(s1, 50.0));
}

// The map's share of the density at distance t (metres) on a line whose ends are `ends` (as Ends gives them): 0 nearer than S3, 1 beyond S1.
float Over(float t, float2 ends)
{
    [branch] if (ends.x <= 0.0)
        return 0.0;
    float span = ends.x - ends.y;
    float u = span > 1e-12 ? saturate((ends.x - 1.0 / max(t, 1e-3)) / span) : (t * ends.x >= 1.0 ? 1.0 : 0.0);
    return u * u * (3.0 - 2.0 * u);
}

// The cut on its lattice (2.4), a corner every 16 pixels: 1000/S3, 1000/S1, ripe (the share of the map's photographs that is there to draw with), 1.
Texture2D<float4> DrawCut : register(t67);

// At a pixel of the window (pixels from its top left): 1/S3 and 1/S1 in metres, ripe, and 1. Before the map is on: (0, 0, 0, 1).
float4 CutAt(float2 px)
{
    [branch] if (cutUse.z < 0.5)
        return float4(0.0, 0.0, 0.0, 1.0);
    float2 at = (px / drawGrid.z + 0.5) / drawGrid.xy;
    float4 c = DrawCut.SampleLevel(Smooth, at, 0);
    return float4(c.xy * 0.001, saturate(c.z), 1.0);
}

// The nearest 1000/S3, 1000/S1 of the photographs round about a corner (DrawCut has the furthest): the same where they all begin alike.
Texture2D<float2> DrawCutNearest : register(t98);

float2 CutNearest(float2 px)
{
    [branch] if (cutUse.z < 0.5)
        return 0.0;
    return DrawCutNearest.SampleLevel(Smooth, (px / drawGrid.z + 0.5) / drawGrid.xy, 0) * 0.001;
}

// The map's answer at a place (5.4), packed as CSNear writes it into ShotOut and PSShot reads it.
//   x = f16(sums.x + 0.14 sums.z saturate(4 noon)) | f16(sums.y) << 16;   y = f16(sums.w) | f16(hides) << 16
//   z = f16(hides x middle km) | f16(hides x first km) << 16;              w = 1 written and finite, 2 capped at DrawLooksMost, 0 empty
// (Changed by the joiner, 2026-12-16: the light is packed in colour, as the walk's own WalkTint and warmth make it at the line's end, and not as
// the walk's three sums. The sums alone lost the warmth of low sunlight through the air, which the near cloud has (OneBody): far cloud at dusk
// came out white beside warm near cloud. The colour belongs to the place on the planet, so it stays right while the photograph is kept.)
uint4 PackShot(float3 colour, float hides, float middleKm, float firstKm, uint how)
{
    return uint4(f32tof16(colour.r) | f32tof16(colour.g) << 16, f32tof16(colour.b) | f32tof16(hides) << 16,
        f32tof16(hides * middleKm) | f32tof16(hides * firstKm) << 16, how);
}

// light = (colour as the walk lit it, hides); dist = (hides x middle, hides x first), km. Nothing where w = 0 or not finite.
void UnpackShot(uint4 s, out float4 light, out float2 dist)
{
    light = 0.0;
    dist = 0.0;
    [branch] if (s.w != 0u)
    {
        light = float4(f16tof32(s.x), f16tof32(s.x >> 16), f16tof32(s.y), f16tof32(s.y >> 16));
        dist = float2(f16tof32(s.z), f16tof32(s.z >> 16));
        if (any(!isfinite(light)) || any(!isfinite(dist)))
        {
            light = 0.0;
            dist = 0.0;
        }
    }
}

#endif
