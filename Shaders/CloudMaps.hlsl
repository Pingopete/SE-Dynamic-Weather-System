// How the maps of the cloud's shape are drawn, each frame, from the domes that the cells are made of (CloudMaps.cs).
#include "Conditions.hlsl"
#include "CloudShape.hlsl"
#include "CloudVeil.hlsl"

struct Dome
{
    float3 at; float radius;
    float3 moves; float radiusGrows;
    float3 leans; float height;
    float heightGrows, ball, waist, turn;
    float vigour, ragged, rain, reach;
};

// One swell of the even sheet, or one place where the base hangs lower, or one anvil: 96 bytes.
struct Swell
{
    float3 at; float radius;
    float3 moves; float radiusGrows;
    float3 along; float core;                   // an anvil: the way the wind up there blows it, one long; half the width of its tower, metres
    float more, moreGrows, top, stretch;        // a swell (stretch 1): how much thicker (1) or thinner (-1) the sheet is here and how fast that changes. stretch 0: the base hangs top metres lower. an anvil: how much there is of it; top: its top over the low ground, metres; stretch: so many times as long along the shear as across
    float topGrows, coreGrows, old, oldGrows;   // an anvil (0 for the rest): how fast its top rises, m/s; how fast the tower under it widens, m/s; 0 to 1 how far it has gone thin and ragged, and how fast that changes
    float3 alongGrows; float stretchGrows;
};

StructuredBuffer<Dome> Domes : register(t46);
StructuredBuffer<Swell> Swells : register(t58);
Texture2D<float4> Ground : register(t9);        // r: the height of the ground over the low ground, a share of passS.w
Texture2D<float4> MapEven : register(t64);      // for the small and the medium cells: how much of the sky they fill (adds up to -ln(1 - Low)), and how high they stand, metres
Texture2DArray<float4> SwellSum : register(t62);
Texture2DArray<float4> HighSum : register(t60);     // what the high sheet's map is made of, added up: 0 amount of all, the anvils' amount x base and x depth (kilometres), how far cirrus makes way for an anvil; 1 of that the anvils': amount x the way their ice blows, along the maps' axes (xy), amount, amount x how near the tower

cbuffer CloudPass : register(b6)
{
    float4 passX;       // x: seconds of the weather's clock since the interval began; y: half this square's width, metres; z: how far outside a dome the maps know of it, metres; w: texels a side of what is drawn into
    float4 passY;       // x: which square; y: how wide a spot of the maps is, metres; z: the first of the seven layers of slices that are drawn now (0, or 7 in a square with 43 heights); w: how high the camera is over the lowest clouds, metres
    float4 passS;       // xy: the shear at the middle, along the maps' axes, one long; z: how far what falls is left behind, metres for each metre it falls and each m/s of wind, as rain; w: the ground's height where the map of it reads 1, metres
    float4 passE;       // how far out the small and the medium cells are drawn one by one, metres (xy), and how wide they usually are (zw)
    float4 passEye;     // xyz: spectator or player camera relative to the planet centre, metres. w: flat far cloud disabled.
    float4 passN;       // x: how far outside a dome this drawing has it, metres: passX.z, or less where the wide rim has been laid under it from a coarse drawing (PSSpread); yz: how many spots a side that drawing has, and how many its texture
};

#define passE1 nestE[(uint)passY.x]
#define passN1 nestN[(uint)passY.x]
#define passC1 nestC[(uint)passY.x]

// How far off the cloud is whose place is so far from the point below the camera, metres. (The ground falls away under a line of sight: the more the higher up it begins.)
float Away(float far) { return sqrt(far * far * (1.0 + passY.w / nestG.x) + passY.w * passY.w); }
// How wide the spots of the maps are as far out on this square as a place is, metres, were they to get wider evenly from square to square: half of this square's own where the finer one ends, and its own at its edge. (What is drawn cell by
// cell and what is laid out evenly change over by this: by the square's own width alone the change came all at once, at the square's edge, and showed as a straight line.) `out1`: its distance from the middle, as a share of the half width.
// The floor target is half as wide as the slice target. Both decisions must use the slice footprint.
float SpotHere(float out1) { return passY.y * clamp(out1 / NestEnds, 0.5, 1.0); }
// How fine a thing a place on this square may show, metres: its own spots in the middle, and toward its rim little by little no finer than the next square can hold, whose spots are twice as wide. (What stands out of a cloud by
// its size alone, the heads, the small balls, the lumps of the outlines, was drawn by the square's own spots right up to its edge: there a third of it was gone from one spot to the next, the cloud beyond was darker and
// fuller of holes, and from high up that line was a great square round the player.) `passY.y`: the width of a spot of the slices.
float SpotHolds(float out1) { return passY.y * (passY.x < nestG.z ? 1.0 + smoothstep(0.5, NestEnds, out1) : 1.0); }
// So far from the middle of this square a way is, as a share of the half width.
float OutOn(float3 way) { return length(float2(dot(way, passE1.xyz), dot(way, passN1.xyz))) * nestG.x / passX.y; }

// Spacing, size, offset and core narrowing as shares of the dome's half width.
static const float HeadsApart = 0.72, HeadSize = 0.34, HeadsOut = 0.74, HeadsBare = 0.14;
static const uint DomeGroups = 6;

// The heights and profile widths are constant over a dome's entire quad.
float4 SliceFraction(uint n, float count)
{
    float4 slices = min(float4(0, 1, 2, 3) + n * 4.0, 21.0) + passY.z * 3.0;
    return slices / count;
}
float4 SliceHeight(float4 x)
{
    return passE1.w * x * (SliceA + (1.0 - SliceA) * x);
}
float4 ProfileWidth(float4 z, float radius, float height, float waist, float turn)
{
    float4 up = saturate(z / height);
    float4 below = 1.0 - saturate(z / min(0.4 * height, 0.9 * radius));
    return radius * sqrt(1.0 - 0.3 * below * below) * (1.0 - 0.3 * up * up) * (1.0 + waist * sin(6.2831853 * z / (1.9 * radius) + turn) * saturate(z / (0.6 * radius)));
}
struct Drawn
{
    nointerpolation float4 coreWidth[DomeGroups] : WIDTH;
    nointerpolation float4 rainWidth[DomeGroups] : RAINWIDTH;
    float4 at : SV_Position;
    nointerpolation float4 a : A;       // where it is now (direction), radius now
    nointerpolation float4 b : B;       // lean, height now
    nointerpolation float4 c : C;       // a ball or not, waist, turn, how far outside it counts (metres)
    nointerpolation float4 d : D;       // vigour, ragged, rain, how far outside it is drawn now (metres: c.w or less)
};

// The outline noise of the coarser maps takes in at most so much more ground than the dome itself: the bound of 1 / (1 - warp) in PSDomes.
float WarpRoom(float reach, float radius, float plain)
{
    float room = 1.0 + max(reach - nestT.w, 0.0) / max(radius, 1.0);
    return plain > 0.01 ? sqrt(1.0 + min(min(0.75, room * room - 1.0), 3.9 * plain)) : 1.0;
}

Drawn VSDomes(uint corner : SV_VertexID, uint which : SV_InstanceID)
{
    Dome one = Domes[which];
    Drawn o = (Drawn)0;
    float since = passX.x, R = nestG.x, texel = passY.y;
    float3 way = one.at + one.moves * since, lean = one.leans;
    float radius = max(one.radius + one.radiusGrows * since, 0.0), height = max(one.height + one.heightGrows * since, 0.0), reach = passX.z;
    bool ball = one.ball > 0.5, small = (ball && radius < texel) || FarAll(Away(length(way - passC1.xyz) * R)) > 0.999;
    // (A column that the spots can hardly hold goes the same way: as much of it as is taken from it here is laid out evenly in PSFloor, and no more. Both at once, the far cloud was twice as bright as the near.)
    if (!ball)
        radius *= 1.0 - smoothstep(0.6, 1.0, SpotHere(OutOn(way)) / max(radius, 1.0));
    if (ball)
    {
        // (A ball is carried out by its cell's lean as one piece. One that is hardly wider than a spot of the map comes in little by little.)
        float middle = height - radius;
        way += lean * middle / R;
        lean = 0.0;
        radius *= smoothstep(0.9, 1.6, radius / SpotHolds(OutOn(way)));
        height = middle + radius;
        reach = min(one.reach + 3.0 * texel, reach);
    }

    way = normalize(way);
    float drawn = passN.x > 0.0 ? min(reach, passN.x) : reach;       // (tools\dome-compare.ps1 gives none)
    o.a = float4(way, radius);
    o.b = float4(lean, height);
    o.c = float4(one.ball, one.waist, one.turn, reach);
    float rain = ball ? 0.0 : saturate(one.rain + one.reach * since);       // (a column's reach: how fast its rain changes)
    o.d = float4(one.vigour, one.ragged, rain, drawn);
    float2 middle1 = float2(dot(way, passE1.xyz), dot(way, passN1.xyz)) * R, over = float2(dot(lean, passE1.xyz), dot(lean, passN1.xyz)) * height;
    float out1 = radius * (1.0 + one.waist) + reach;
    // (Drawn with a narrow rim, the outline noise can still push the dome out: by no more than the wide one has room for.)
    // (Its heads stick out of it as well, by up to a third of its width: nearly always by far less. What is lost for it is some of the outermost of the rim beside a few of them: falls-check -Parts rims.)
    if (drawn < reach)
        out1 = min(out1, (radius * (1.0 + one.waist) + drawn + 0.05 * min(height, radius)) * WarpRoom(reach, radius, 1.0 - smoothstep(0.8, 1.9, HeadSize * max(min(height, radius), 1.0) / SpotHolds(OutOn(way)))));
    float2 low = middle1 + min(over, 0.0) - out1, high = middle1 + max(over, 0.0) + out1;
    float2 spot = float2(corner & 1 ? high.x : low.x, corner & 2 ? high.y : low.y) / passX.y;
    // Test the radius after both fades. A sub-texel remnant could leave a tall sliver,
    // or even reach InsideAt with zero width while its margin still covered pixels.
    bool gone = small || radius < 0.5 * texel || height < 5.0 || dot(way, passC1.xyz) < 0.02 || any(low > passX.y) || any(high < -passX.y);
    // The fine levels draw the same quad twice, once per half of the height range.
    // Reject only halves whose every sample would be discarded by PSDomes. Keep the
    // shared middle sample in both passes and a metre of slack for rounding.
    if (passY.x < nestF.y)
    {
        float split = passE1.w * 0.5 * (SliceA + (1.0 - SliceA) * 0.5);
        if (ball)
        {
            // A head can extend at most (0.74 + (0.2 + 1.26) * 0.34) radii
            // from the centre vertically. Negative distances are doubled, so
            // the -2 * reach discard threshold allows one reach beyond it.
            float extent = 1.30 * radius + drawn + 1.0;
            float delta = height - radius - split;
            gone = gone || (passY.z > 0.0 ? delta < -extent : delta > extent);
        }
        else if (passY.z > 0.0 && radius >= 1.0 && abs(one.waist) <= 0.3)
        {
            // Above the top, InsideAt's width is at least 0.49 times its
            // vertical radius (even with the bare factor). Three margins
            // therefore cover both the distance field and the rain test.
            // HeadsOfColumn also rejects rings beyond 1.6 * 0.34 * rv + reach.
            float rv = min(height, radius);
            float rim = min(0.25 * radius, 60.0 * nestH.z) + 1.0;
            gone = gone || split > height + 0.60 * rv + 3.0 * max(drawn, rim) + 1.0;
        }
    }
    o.at = gone ? float4(2, 2, 2, 1) : float4(spot.x, -spot.y, 0.5, 1.0);
    [branch] if (!gone && !ball)
    {
        float rv = max(min(height, radius), 1.0);
        float holds = SpotHolds(OutOn(way)), heads = smoothstep(0.8, 1.9, HeadSize * rv / holds), bare = 1.0 - HeadsBare * heads;
        [unroll] for (uint n = 0; n < DomeGroups; n++)
        {
            float4 z = SliceHeight(SliceFraction(n, 3.0 * SliceLayers(passY.x)));
            o.coreWidth[n] = ProfileWidth(z, radius * bare, height - (1.0 - bare) * rv, one.waist, one.turn);
            if (rain > 0.0)
                o.rainWidth[n] = ProfileWidth(z, radius, height, one.waist, one.turn);
        }
    }
    return o;
}

struct Targets { float4 s0 : SV_Target0; float4 s1 : SV_Target1; float4 s2 : SV_Target2; float4 s3 : SV_Target3; float4 s4 : SV_Target4; float4 s5 : SV_Target5; float4 s6 : SV_Target6; float4 what : SV_Target7; };

float3 WayOf(float2 at, out float2 m)
{
    m = (at / passX.w * 2.0 - 1.0) * passX.y / nestG.x;
    return passE1.xyz * m.x + passN1.xyz * m.y + passC1.xyz * sqrt(saturate(1.0 - dot(m, m)));
}

// Roughen the distance from the leaning axis. Scaling the entire offset
// from the foot can move the centre of a tall column by several radii.
float3 RoughOffset(float3 off, float3 lean, float offLean, float lean2, float height, float warp)
{
    float alongAxis = clamp(offLean / max(lean2, 1e-8), 0.0, height);
    return off - (off - lean * alongAxis) * warp;
}

// How far inside a column of cloud four heights are, metres (less than nothing outside): it stands on the base, a little tucked in at its foot,
// gets narrower upward, is pinched in and out by `waist`, and has a round top.
float4 InsideAt(float4 z, float off2, float offLean, float lean2, float4 wide, float height, float rv)
{
    float4 d = sqrt(max(off2 - 2.0 * z * offLean + z * z * lean2, 0.0));
    float4 dn = d / wide, zc = max(z - (height - rv), 0.0) / rv;
    float4 k0 = sqrt(dn * dn + zc * zc) + 1e-5, k1 = sqrt(dn * dn / (wide * wide) + zc * zc / (rv * rv)) + 1e-7;
    return k0 * (1.0 - k0) / k1;
}

// Heads on a head. Rising air rolls out into lumps, those into smaller ones, and no dome of any size is smooth: so every one carries heads a third as wide as it is itself, in rings round it from
// its top down, and the widest of those carry smaller ones again, as far as the spots of this square can hold them. They belong to their dome: they are laid out by its own draw and in its own axes,
// the same ones in every square, and grow, rise and go with it. (The heads that they make are the cloud's own shape: they are there with every edge switched off.)

uint HeadMix(uint h) { h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; return h ^ (h >> 15); }
float4 HeadDraw(uint h) { return float4(h & 255, (h >> 8) & 255, (h >> 16) & 255, h >> 24) / 255.0; }

// How far a ring has been turned, and the first of the two heads of it that are nearest to a way round it.
float HeadTurn(uint own, uint ring) { return (HeadMix(own + ring * 0x9E3779B9u + 0x7A87448Bu) & 255) / 255.0; }
float HeadFirst(float2 at, float turn, float many) { return floor(frac(atan2(at.y, at.x + 1e-5) / 6.2831853 + turn + 1.0) * many - 0.5); }

// The seven render targets overlap by one height. Six groups of four
// hold the 22 distinct heights, with the last height repeated for padding.


void HeadOn(float d2, float z1, float r1, float4 zs[DomeGroups], inout float4 got[DomeGroups])
{
    [unroll] for (uint q = 0; q < DomeGroups; q++)
        got[q] = max(got[q], r1 - sqrt(d2 + (zs[q] - z1) * (zs[q] - z1)));
}

// The heads of a round one whose middle is so far to the side of here and so high.
void HeadsOfBall(float2 at, float middle, float radius, float heads, float margin, uint own, float4 zs[DomeGroups], inout float4 got[DomeGroups])
{
    float size = HeadSize * radius * heads;
    // A head's centre differs from the nominal ring radius by at most 0.06 * radius.
    // Its own radius is at most 1.26 * size. Keep the original half-margin and
    // round outwards before rejecting a whole ring, regardless of the head angles.
    float radial = length(at);
    float band = 0.06 * radius + 1.26 * size - 0.5 * margin + 0.001 * (radius + abs(margin) + 1.0);
    [loop] for (uint ring = 0; ring < 4; ring++)
    {
        float t = (ring + 0.5) * HeadsApart, wide = radius * sin(t), z = middle + HeadsOut * radius * cos(t);
        if (abs(radial - HeadsOut * wide) > band)
            continue;
        float many = max(round(6.2831853 * wide / (HeadsApart * 1.04 * radius)), 3.0), turn = HeadTurn(own, ring), first = HeadFirst(at, turn, many);
        [loop] for (uint one = 0; one < (many < 5.0 ? 3u : 2u); one++)
        {
            float which = first + one;
            float4 draw = HeadDraw(HeadMix(own + ring * 0x9E3779B9u + ((uint)(which + many) % (uint)many) * 0x632BE59Bu));
            float angle = ((which + 0.5 + 0.44 * (draw.x - 0.5)) / many - turn) * 6.2831853, r1 = size * (0.74 + 0.52 * draw.y), out1 = HeadsOut * wide + (draw.w - 0.5) * 0.12 * radius;
            float2 d = at - out1 * float2(cos(angle), sin(angle));
            float d2 = dot(d, d);
            [branch] if (r1 - sqrt(d2) > 0.5 * margin)
                HeadOn(d2, z + (draw.z - 0.5) * 0.4 * size, r1, zs, got);
        }
    }
}

// The heads of a column, the same from its crown down its side: on their own axis where it leans.
void HeadsOfColumn(float2 at, float2 lean, float radius, float height, float rv, float heads, float texel, float margin, uint own, float4 zs[DomeGroups], inout float4 got[DomeGroups])
{
    float side = height - rv, apart = HeadsApart * rv / sqrt(0.5 * (radius * radius + rv * rv)), size = HeadSize * rv * heads;
    uint rings = min((uint)(1.5707963 / apart + max(side, 0.0) / (HeadsApart * rv)) + 1, 20);
    // Same bound in the leaning ring's own plane. Its jitter uses rv and
    // the per-head test allows 1.1 * r1, including the smaller heads.
    float band = 0.06 * rv + (1.1 * 1.26) * size - 0.5 * margin + 0.001 * (radius + abs(margin) + 1.0);
    // Every eligible ring centre lies on this segment. Reject the whole
    // set before the loop if even a full-radius ring cannot reach us.
    float axisZ = clamp(dot(at,lean) / max(dot(lean,lean),1e-16), 0.0, height);
    float2 gap = at - lean * axisZ;
    float limit = HeadsOut * radius + band + 0.001 * (height + 1.0);
    [branch] if (dot(gap,gap) > limit * limit) return;
    [loop] for (uint ring = 0; ring < rings; ring++)
    {
        float t = (ring + 0.5) * apart, down = max(t - 1.5707963, 0.0) * rv, round1 = min(t, 1.5707963), up = saturate((side - down) / height);
        float wide = radius * sin(round1) * (1.0 - 0.3 * up * up), z = side + HeadsOut * rv * cos(round1) - down;
        // (None hangs out at the foot, which is level. And none that is out of reach of the heights drawn now.)
        if (z < 0.3 * size || z - 1.6 * size + margin > zs[DomeGroups - 1].y || z + 1.6 * size - margin < zs[0].x)
            continue;
        float2 v = at - lean * z;
        if (abs(length(v) - HeadsOut * wide) > band)
            continue;
        float many = max(round(6.2831853 * wide / (HeadsApart * 1.04 * rv)), 3.0), turn = HeadTurn(own, ring), first = HeadFirst(v, turn, many);
        [loop] for (uint one = 0; one < (many < 5.0 ? 3u : 2u); one++)
        {
            float which = first + one;
            uint h = HeadMix(own + ring * 0x9E3779B9u + ((uint)(which + many) % (uint)many) * 0x632BE59Bu);
            float4 draw = HeadDraw(h);
            float angle = ((which + 0.5 + 0.44 * (draw.x - 0.5)) / many - turn) * 6.2831853, r1 = size * (0.74 + 0.52 * draw.y), out1 = HeadsOut * wide + (draw.w - 0.5) * 0.12 * rv, z1 = z + (draw.z - 0.5) * 0.4 * size;
            float2 d = v - out1 * float2(cos(angle), sin(angle));
            float d2 = dot(d, d);
            [branch] if (1.1 * r1 - sqrt(d2) > 0.5 * margin)
            {
                float again = smoothstep(0.8, 1.9, HeadSize * r1 / texel);
                HeadOn(d2, z1, r1 * (1.0 - HeadsBare * again), zs, got);
                [branch] if (again > 0.0)
                    HeadsOfBall(d, z1, r1, again, margin, h, zs, got);
            }
        }
    }
}

Targets PSDomes(Drawn i)
{
    float2 m;
    float3 off = (WayOf(i.at.xy, m) - i.a.xyz) * nestG.x;
    bool ball = i.c.x > 0.5;
    float radius = i.a.w, height = i.b.w, rv = max(min(height, radius), 1.0), margin = ball ? -2.0 * i.c.w : -i.c.w, last = passE1.w;
    // (`margin`: as far as the maps know of it. `drawn`: as far as it is drawn here; what is further out has been laid under it already: PSSpread.)
    float drawn = ball ? -2.0 * i.d.w : -i.d.w;
    float off2 = dot(off, off), offLean = dot(off, i.b.xyz), lean2 = dot(i.b.xyz, i.b.xyz);
    // (The corners of its square, out of its reach at every height.)
    float far = radius * (1.0 + i.c.y) - margin + height * sqrt(lean2);
    if (off2 > far * far)
        discard;
    // (Heads that the spots of this square cannot hold are not there, and those that they hardly can come out little by little.)
    float holds = SpotHolds(OutOn(i.a.xyz)), heads = smoothstep(0.8, 1.9, HeadSize * rv / holds), bare = 1.0 - HeadsBare * heads;
    float4 fractions[DomeGroups], zs[DomeGroups], got[DomeGroups];
    float count = 3.0 * SliceLayers(passY.x);
    [unroll] for (uint n = 0; n < DomeGroups; n++)
    {
        fractions[n] = SliceFraction(n, count);
        zs[n] = SliceHeight(fractions[n]);
    }
    // (A shower comes out of the plain column, as the processor has it (CloudFalls.Inside): not out of its heads or the lumps of its outline, which go by how fine the spots of this square are, and so
    // by where the camera is. Its rim is sharp: so many metres from all of it to none, CloudFalls.ShowerRim. Worked out before the lumps below move the place.)
    float rainMost = -1e6, rim = min(0.25 * radius, 60.0 * nestH.z) + 1.0;
    // Outside the plain column, -InsideAt is at least (d / wide - 1)
    // times min(wide,rv), up to its rounding epsilon. Test the closest
    // point on the entire sampled axis before doing 22 rain distances.
    float widthMax = radius * (1.0 + abs(i.c.y));
    float lastZ = zs[DomeGroups - 1].y;
    float nearest = clamp(offLean / max(lean2,1e-16), 0.0, lastZ);
    float3 toAxis = off - nearest * i.b.xyz;
    float rainReach = widthMax + (rim + 1.0) * max(1.0, widthMax / rv)
        + 0.002 * (lastZ * sqrt(lean2) + widthMax + 1.0);
    [branch] if (i.d.z > 0.0 && !ball && dot(toAxis,toAxis) <= rainReach * rainReach)
    {
        [unroll] for (uint r = 0; r < DomeGroups; r++)
        {
            float4 inRain = InsideAt(zs[r], off2, offLean, lean2, i.rainWidth[r], height, rv);
            rainMost = max(rainMost, max(max(inRain.x, inRain.y), max(inRain.z, inRain.w)));
        }
    }

    // Keep the physical foot used by CloudOver independent of the view-dependent
    // heads and outline noise. At the base InsideAt narrows the column by sqrt(0.7).
    // A ball has already moved with the lean of its centre in VSDomes.
    float centre = ball ? height - radius : 0.0;
    float foot = radius * (ball ? 1.0 : sqrt(0.7)) - sqrt(off2 + centre * centre);

    // Coarser maps use outline noise where they cannot resolve the individual heads.
    // (It moves the ground that the outline takes in, as much out as in, and not its width: as much again added to the width as was taken from it, and a little more, every heap was a sixth larger where its
    // heads could not be held than from near, and from orbit the gaps between heaps closed.)
    float plain = 1.0 - heads;
    [branch] if (plain > 0.01)
    {
        float3 own = frac(i.c.z * float3(1.0, 3.7, 7.3));
        float lump = VeilNoise.SampleLevel(Tile, off / (2.6 * radius) + own, max(log2(holds * 128.0 / (2.6 * radius)), 0.0)).y - 0.5;
        lump += 0.5 * (VeilNoise.SampleLevel(Tile, off / (1.1 * radius) + own.zxy, max(log2(holds * 128.0 / (1.1 * radius)), 0.0)).y - 0.5);
        float room = 1.0 + max(i.c.w - nestT.w, 0.0) / radius, most = min(0.75, room * room - 1.0);
        float warp = 1.0 - rsqrt(1.0 + clamp(5.2 * plain * lump, -most, most));
        off = RoughOffset(off, i.b.xyz, offLean, lean2, height, warp);
        off2 = dot(off, off);
        offLean = dot(off, i.b.xyz);
    }

    float2 at = 0.0, lean = 0.0;
    [branch] if (heads > 0.0)
    {
        float3 way = i.a.xyz, east = normalize(float3(-way.z, 0.0, way.x + 1e-6)), north = cross(east, way);
        at = float2(dot(off, east), dot(off, north));
        lean = float2(dot(i.b.xyz, east), dot(i.b.xyz, north));
    }

    [branch] if (ball)
    {
        // Test the closest height in this pass before evaluating the slices and rings.
        // Negative ball distances double, so only one reach beyond the shape counts.
        // The core uses the full offset, heads its tangent projection, and the foot
        // keeps its original distance from before the outline noise.
        float dz = max(max(zs[0].x - centre, centre - zs[DomeGroups - 1].y), 0.0);
        // Pad outwards for rounding, including the subtraction of tall slice heights.
        float reach = i.d.w + 0.001 * (last + height + radius + i.d.w + 1.0);
        float core = radius * bare + reach;
        // Ring centres are HeadsOut radii from the centre before radial and
        // vertical jitter. Add both jitter bounds and the largest head radius.
        float outer = (HeadsOut + 0.06) * radius + (0.2 + 1.26) * HeadSize * radius * heads + reach;
        if (off2 + dz * dz > core * core && (heads <= 0.0 || dot(at, at) + dz * dz > outer * outer)
            && (passY.z > 0.0 || foot < -reach) && rainMost <= -rim)
            discard;

        [unroll] for (uint n = 0; n < DomeGroups; n++)
        {
            float4 z = zs[n];
            got[n] = radius * bare - sqrt(off2 + (z - height + radius) * (z - height + radius));
        }
        [branch] if (heads > 0.0)
            HeadsOfBall(at, centre, radius, heads, drawn, asuint(i.c.z), zs, got);
    }
    else
    {
        [unroll] for (uint n = 0; n < DomeGroups; n++)
            got[n] = InsideAt(zs[n], off2, offLean, lean2, i.coreWidth[n], height - (1.0 - bare) * rv, rv * bare);
        [branch] if (heads > 0.0)
            HeadsOfColumn(at, lean, radius, height, rv, heads, holds, max(margin, 2.0 * drawn), asuint(i.c.z), zs, got);     // (heads over half of that away are left out: none that is within what is drawn)
    }

    Targets o;
    float most = -1e6, top = 0.0;
    // Only the lower pass contains the base. Keep the shared middle slice intact.
    if (passY.z == 0.0)
        got[0].x = foot;

    [unroll] for (uint e = 0; e < DomeGroups; e++)
    {
        float4 inside = got[e], x = fractions[e];
        // (Outside a ball the distance is made to grow twice as fast, so that what it stands on has taken over again before its own square ends: it needs no wide one.)
        if (ball)
            inside *= inside < 0.0 ? 2.0 : 1.0;
        got[e] = max(inside, -4000.0 * nestH.z);       // (as far outside as it really is: the maps are cleared to this too)
        float4 heights = inside > margin ? zs[e] + last * (SliceA + 2.0 * (1.0 - SliceA) * x) / count : 0.0;
        most = max(most, max(max(inside.x, inside.y), max(inside.z, inside.w)));
        top = max(top, max(max(heights.x, heights.y), max(heights.z, heights.w)));
    }

    if (most <= drawn && rainMost <= -rim)
        discard;
    // Restore the shared endpoints expected by the map readers.
    o.s0 = got[0];
    o.s1 = float4(got[0].w, got[1].xyz);
    o.s2 = float4(got[1].zw, got[2].xy);
    o.s3 = float4(got[2].yzw, got[3].x);
    o.s4 = got[3];
    o.s5 = float4(got[3].w, got[4].xyz);
    o.s6 = float4(got[4].zw, got[5].xy);
    // (What a cell is like goes on as far outside it as its edges can stand out, or the edge would end in a wall there. The rain is only under the cell itself. Vigour and decay: the greatest of the cells there.)
    float there = saturate((most - margin) / (0.3 * -margin)), under = saturate(1.0 + rainMost / rim);
    o.what = float4(min(top, height + passX.z), i.d.x * there, i.d.y * there, i.d.z * under);
    return o;
}

Texture2DArray<float4> SpanFrom : register(t63);        // (for the blocks that can be passed over, below; and here for the wide rim)

// The wide rim of the domes, out of a coarse drawing of it, for one height pass of a square: laid down before the domes themselves are drawn over it with their narrow one. Far from a cloud the maps hold only a smooth
// distance, and that is as good from few spots; but drawn into all of them it was nearly all that the maps cost (23 December 2026). It is held to no nearer than the narrow rim ends, so nothing
// within that is changed by it. The rain has no wide rim: only the drawing over it has any.
float4 RimAt(float2 uv, float layer)
{
    float4 far = SpanFrom.SampleLevel(Smooth, float3(uv, layer), 0);
    return far > -0.985 * passX.z ? min(far, -passN.x) : -4000.0 * nestH.z;        // (nothing: as the maps are cleared to)
}

Targets PSSpread(float4 at : SV_Position)
{
    float2 uv = clamp(at.xy / passX.w * passN.y, 0.5, passN.y - 0.5) / passN.z;
    Targets o;
    o.s0 = RimAt(uv, 0.0);
    o.s1 = RimAt(uv, 1.0);
    o.s2 = RimAt(uv, 2.0);
    o.s3 = RimAt(uv, 3.0);
    o.s4 = RimAt(uv, 4.0);
    o.s5 = RimAt(uv, 5.0);
    o.s6 = RimAt(uv, 6.0);
    o.what = float4(SpanFrom.SampleLevel(Smooth, float3(uv, 7.0), 0).xyz, 0.0);
    return o;
}

// ---- the even sheet's swells, and the anvils: added up -----------------------------------------------------------------

// How far round an anvil the cirrus thins out, in the anvil's own widths. (The map has one height for all the ice over a place. By the mean of the two an anvil under cirrus was drawn
// up to half a kilometre higher in its middle, and more at its rim, than its tower reaches. The air that rose in the storm sinks round it, so there the sky does clear. When the tower
// is gone the cirrus closes over what is left: a leftover anvil in a hole of its own looked more than ever like a cloud by itself.)
#define AnvilRing 1.12

struct DrawnSwell
{
    float4 at : SV_Position;
    nointerpolation float4 a : A;
    nointerpolation float4 b : B;
    nointerpolation float4 c : C;
    nointerpolation float4 d : D;
};

DrawnSwell VSSwells(uint corner : SV_VertexID, uint which : SV_InstanceID)
{
    Swell one = Swells[which];
    DrawnSwell o;
    float since = passX.x;
    float3 way = normalize(one.at + one.moves * since);
    // Wind changes continuously across a handover, including the direction
    // and length of a cap. Ordinary swells have zero direction and rate.
    float stretch = max(one.stretch + one.stretchGrows * since, 0.0);
    float3 along = one.along + one.alongGrows * since;
    float radius = max(one.radius + one.radiusGrows * since, 0.0), reach = radius * max(stretch, 1.0) * (dot(one.along, one.along) > 1e-6 ? AnvilRing : 1.0);
    o.a = float4(way, radius);
    o.b = float4(one.more + one.moreGrows * since, one.top + one.topGrows * since, stretch, 0);
    o.c = float4(dot(along, along) > 1e-6 ? normalize(along) : one.along, max(one.core + one.coreGrows * since, 0.0));
    o.d = float4(saturate(one.old + one.oldGrows * since), 0, 0, 0);
    float2 middle = float2(dot(way, passE1.xyz), dot(way, passN1.xyz)) * nestG.x;
    float2 spot = (middle + float2(corner & 1 ? reach : -reach, corner & 2 ? reach : -reach)) / passX.y;
    bool gone = radius < 3.0 || dot(way, passC1.xyz) < 0.02 || any(middle - reach > passX.y) || any(middle + reach < -passX.y);
    o.at = gone ? float4(2, 2, 2, 1) : float4(spot.x, -spot.y, 0.5, 1.0);
    return o;
}

float4 PSSwells(DrawnSwell i) : SV_Target
{
    float2 m;
    float3 off = (WayOf(i.at.xy, m) - i.a.xyz) * nestG.x;
    float in1 = saturate(1.0 - dot(off, off) / (i.a.w * i.a.w));
    in1 *= in1;
    return i.b.z > 0.5 ? float4(in1 * i.b.x, in1, 0.0, 0.0) : float4(0.0, 0.0, saturate(in1 * 1.8) * i.b.y, 0.0);
}

struct AnvilSums { float4 sum : SV_Target0; float4 flow : SV_Target1; };

// An anvil: what a tower that has come up against the top of the weather spreads out into. Its top is level, where the tower's got to at its highest. Its underside comes down round the tower like
// a funnel, so that it grows out of it, and rises to the rim, where it is a thin veil. Against the wind up there it does not get far; down the wind it is drawn out several times as long.
// The flare is there only as long as the live central column is. Detached ice keeps the sheet and tail alone.
AnvilSums PSAnvils(DrawnSwell i)
{
    float2 m;
    float3 off = (WayOf(i.at.xy, m) - i.a.xyz) * nestG.x;
    float along = dot(off, i.c.xyz), across = sqrt(max(dot(off, off) - along * along, 0.0)), far = length(off), core = max(i.c.w, 1.0), old = i.d.x;
    // (It gets wider the further down the wind it has gone.)
    float down = saturate(along / (i.a.w * i.b.z)), out1 = length(float2(along / (along > 0.0 ? i.b.z : 0.7), across / (1.0 + 0.5 * down)) / i.a.w), in1 = saturate(1.0 - out1);
    // InsideAt narrows the upper column to about 70% of its base radius.
    float standing = saturate(5.35 * i.c.w / max(i.a.w, 1.0));
    float stem = standing * (1.0 - smoothstep(0.0, 1.4 * core, far));
    // (A sheet of nearly one depth, thicker toward its middle, and round the tower a flare like a trumpet's: steep on the tower's side and flat further out. With an underside as round as a lens it lay on the tower
    // like a cloud of its own.)
    float sheet = nestH.x * (0.025 + (1.0 - 0.6 * old) * (0.055 * smoothstep(0.0, 0.4, in1) + 0.075 * in1 * in1 * in1)), out2 = saturate(1.0 - far / (2.4 * core));
    // (The flare and the clear sky round it go together as its tower lets go of it: a flare that the cirrus had closed over hung from it as a wedge of haze.)
    float fed = 1.0 - smoothstep(0.3, 0.8, old), deep = sheet + min(0.2 * nestH.x, core) * standing * fed * out2 * out2;
    float amount = i.b.x * (3.2 * (1.0 - 0.8 * old) * in1 * sqrt(in1) + 0.8 * stem) * smoothstep(0.0, 0.12, in1), clears = saturate(4.0 * i.b.x) * fed * (1.0 - smoothstep(1.0, AnvilRing, out1));
    // (Its ice streams out from the tower while that stands, and goes down the wind when it is gone: streaming out from nothing it looked like iron filings round a magnet.)
    float3 blows = normalize(off / (far + 0.5 * core) * standing + 0.9 * i.c.xyz);
    AnvilSums o;
    o.sum = float4(amount, amount * (i.b.y - deep) * 0.001, amount * deep * 0.001, clears);
    // (How near the tower, for the veil: by it the ice is solid. An old anvil is fibres and gaps all over.)
    o.flow = float4(amount * dot(blows, passE1.xyz), amount * dot(blows, passN1.xyz), amount, amount * saturate(stem + 0.5 * (1.0 - 0.8 * old) * in1));
    return o;
}

// ---- the floor of a level: what comes from the conditions -----------------------------------------------------------------

float4 VSFull(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? -3 : 1, 0.5, 1); }

// The curve through nine cells that the conditions are read by, for a map of their size.
float4 Curve(Texture2D<float4> map, float2 place)
{
    float2 cells = float2(512, 256), at = place * cells - 0.5, middle = floor(at + 0.5), t = at - middle;
    float2 before = 0.5 * (1.0 - t), after = 0.5 * (1.0 + t);
    float2 a = (middle + 0.5 - (0.5 - t) * (0.5 - t) / (1.0 - t)) / cells, b = (middle + 0.5 + (0.5 + t) * (0.5 + t) / (1.0 + t)) / cells;
    return (map.SampleLevel(Round, float2(a.x, a.y), 0) * before.x + map.SampleLevel(Round, float2(b.x, a.y), 0) * after.x) * before.y
         + (map.SampleLevel(Round, float2(a.x, b.y), 0) * before.x + map.SampleLevel(Round, float2(b.x, b.y), 0) * after.x) * after.y;
}

// Elevation of the eye above a layer's *local* tangent plane, expressed as a sine.
// Using the tangent at the cloud, rather than at the camera, also catches the limb from orbit.
float LayerSlope(float3 way, float altitude)
{
    float3 toEye = passEye.xyz - way * (nestG.x + altitude);
    return dot(toEye, way) * rsqrt(max(dot(toEye, toEye), 1.0));
}

struct Floors { float4 a : SV_Target0; float4 b : SV_Target1; float4 c : SV_Target2; float4 d : SV_Target3; float4 high : SV_Target4; float4 flow : SV_Target5; };

Floors PSFloor(float4 at : SV_Position)
{
    float2 m;
    float3 way = normalize(WayOf(at.xy, m));
    float flat = length(way.xz);
    float2 place = ConditionPlace(way);
    Condition air = ConditionAt(way);
    // (How high the even sheet stands over the base: CellRule.SheetTop works out the same.)
    float sheet = max(air.Deck, 0.017 * nestH.x);
    float4 sum = SwellSum.SampleLevel(Smooth, float3(at.xy / passX.w, passY.x), 0);
    // (The line where the sheet closes goes round the swells, out where it is thick and in where it is thin: by the filling of the sky alone it was a straight cliff.)
    float swell = sum.x / max(sum.y, 0.35), closing = smoothstep(0.93, 0.995, air.Low + 0.035 * swell * saturate(8.0 * (1.0 - air.Low)));
    Floors o;
    // (Where the sheet is thicker it also hangs lower: a fifth of what it stands higher.)
    float rise1 = swell * min(0.16 * sheet, 260.0 * nestH.z) * lerp(1.0, 0.6, air.Layered);
    // (And it rises from its rim inwards, so that the lumps of the cells there stand out of it and its edge is no wall.)
    sheet *= lerp(0.55, 1.0, closing);
    // (Far off, and from far above, no sheet is drawn whole or not at all: there its cover is laid out evenly with the cells', in every degree (below). 0.0018: what looks narrower than that is left out, as in CloudInterval.Join.)
    float far = length(way - passC1.xyz) * nestG.x, out2 = length(at.xy / passX.w * 2.0 - 1.0), texel = SpotHolds(out2), least = 0.0018 * Away(far), farOn = FarAll(Away(far));
    o.a = float4(air.Base - nestH.y - 0.2 * rise1 * closing - min(sum.z, 0.04 * nestH.x), sheet + 1.2 * rise1, closing * (farOn < 0.999 ? 1.0 : 0.0) * (passX.z + nestT.w + 400.0 * nestH.z + 0.6 * sheet), max(smoothstep(0.86, 0.99, air.Low), air.Layered * smoothstep(0.5, 0.9, air.Low)));
    // The wind along the maps' own axes.
    float3 east = flat > 1e-6 ? float3(-way.z, 0.0, way.x) / flat : float3(0, 0, 1), north = cross(east, way), wind = east * air.Wind.x + north * air.Wind.y;
    o.b = float4(dot(wind, passE1.xyz), dot(wind, passN1.xyz), air.Freeze - air.Base, swell);
    // What is too far off or too small to be drawn cell by cell: an even share of cloud that hides as much of the sky on the whole.
    float4 even = Curve(MapEven, place);
    float2 drawn = 1.0 - smoothstep(passE.xy * 0.6, passE.xy, far), left = 1.0 - drawn * drawn;     // (they get narrower toward the end of their reach: CellRule.Shape)
    left = max(left, smoothstep(0.5, 1.1, SpotHere(out2) / max(passE.zw, 1.0)));
    // (And what looks too small from here is left out, CloudInterval.Join and CellRule.Domes: a cell's ring and its outer columns, one after the other as `least` grows past their width. (Where that begins is measured:
    // any sooner, and the sky from 2.2 radii was fuller than the weather says.)
    // Its middle column always stays, and with it half of the ground that a small cell covers, and four tenths of a medium one's: so only the rest is laid out evenly, never the whole cell. Laid out whole beside
    // the middle columns, the cloud was there twice over, and from orbit the gaps between small heaps were grey.)
    left = max(left, float2(0.48, 0.61) * smoothstep(1.2, 2.4, 2.0 * least / max(passE.zw, 1.0)));
    // Even without the distance fade, unresolved small cells used to make a continuous
    // slab. In Off mode keep their aggregate coverage only when looking down from above
    // the weather. Apply the weight after the nonlinear noise and opacity calculation.
    float retain = 1.0;
    if (passEye.w > 0.5)
    {
        float overhead = smoothstep(0.25, 0.65, LayerSlope(way, air.Base + 0.5 * sheet));
        retain = overhead * smoothstep(0.75, 1.75, passY.w / nestH.x);
    }
    float fill = dot(even.xz, left), high = dot(even.xz * even.yw, left) / max(fill, 1e-4), cells = max(1.0 - exp(-fill), farOn * air.Low), deck = farOn * smoothstep(0.6, 0.97, air.Low) * min(air.Low, 0.985);
    [branch] if (retain > 0.0 && max(cells, deck) > 0.002)
    {
        high = max(lerp(high, sheet, saturate(deck / max(cells, 0.01))), 0.04 * nestH.x);      // (no thinner than that: where there is hardly any cloud its height is next to nothing, and between two spots a thick share and a great height came together)
        // (What fills half the sky is not half as thick everywhere, it is lumps of the size of its cells with gaps between, and a deck has thin places: the noise here is as fine as those, stands on the planet and
        // goes with the wind. It is as strong as cover that comes in lumps is uneven, and takes no cloud away on the whole.)
        float3 on = way * nestG.x;
        float uneven = 0.0, size = 6.5 * nestH.x, strong = 0.8;
        [unroll] for (uint k = 0; k < 4; k++)
        {
            // (Four sizes, each two and a half times as fine as the last: as large as a patch of the largest cells, down to a single small one. What the spots cannot hold, or could not be told apart from so far, fades by the smaller copies of the noise.)
            float copy = max(log2(max(1.4 * texel, 1.4 * least) * 128.0 / size), 0.0);
            uneven += strong * (lerp(VeilNoise.SampleLevel(Tile, (on - wind * nestV.x) / size + 0.31 * (k + 1), copy).y, VeilNoise.SampleLevel(Tile, (on - wind * nestV.y) / size + float3(0.83, 0.12, 0.57) * (k + 1), copy).y, nestV.z) - 0.5);
            size *= 0.4;
            strong *= k == 0 ? 1.5 : 0.8;
        }

        float cover = max(cells, deck);
        high *= exp(0.9 * uneven);
        cover = saturate(cover + 2.0 * uneven * sqrt(cover * (1.0 - cover)) + 0.1 * swell * deck);
        // (A deck is closed, but not equally thick: where its lumps are thin it lets some of the ground through. Where steady rain falls out of it it is thick everywhere.)
        cover *= 1.0 - 0.6 * deck * smoothstep(0.05, 0.9, -uneven) * (1.0 - 0.7 * air.Steady);
        // (And it is as white as it is deep: thin cloud lets what is under it show. Heaps have sides that lie in the shade, where an even share has none.)
        cover *= lerp(0.75, 1.0, deck / max(max(cells, deck), 1e-3)) * (1.0 - 0.6 * exp(-high * exp(2.4 * uneven) / (0.06 * nestH.x)) * (1.0 - 0.8 * air.Steady));
        fill = -log(1.0 - min(cover, 0.97));
    }

    // (Looked through from above it hides 1 - exp(-fill): so it is fill thick over its whole height, whatever that is.)
    fill *= retain;
    o.c = float4(fill / max(high * nestX.x, 1e-3) * step(1e-3, fill), high, air.Steady * saturate(1.0 + 0.9 * swell), air.Drizzle * saturate(1.0 + 0.5 * swell));
    o.d = float4(air.Dry, air.Snow, Ground.SampleLevel(Round, place, 0).r * passS.w, air.Dust);
    // The high sheet's own share. (Laid down as thickness, so that what is added to it adds up.)
    float amount = -log(1.0 - min(air.High, 0.95));
    // Cirrus belongs to the air column, even when the eye is level with it.
    // HighPart integrates the path through the sheet, including grazing rays.
    // (Its height is the condition's: PSVeil. Only the anvils add theirs up.)
    o.high = float4(amount, 0.0, 0.0, 0.0);
    // (Drawn, not cleared: a clear between these passes left out blocks of it, and there the anvils of the level before stood as square white cloud.)
    o.flow = 0.0;
    return o;
}

float FibreDensity(float3 rel, float3 carried, float3 along, float drawn, float3 way, float filled, float spot, float4 look, float softness, float kind)
{
    float a = 0.0, b = 0.0;
    [branch] if (nestV.z < 0.999)
        a = VeilAt(rel - carried * nestV.x, along, drawn, way, filled, spot, look.x, look.y, look.w, look.z, softness, kind, float3(0.13, 0.71, 0.47));
    [branch] if (nestV.z > 0.001)
        b = VeilAt(rel - carried * nestV.y, along, drawn, way, filled, spot, look.x, look.y, look.w, look.z, softness, kind, float3(0.83, 0.29, 0.61));
    return lerp(a, b, nestV.z);
}

// The high sheet and the anvils as they are drawn: heads, fibres and veils (CloudVeil.hlsl). After the sums of a square are there.
float4 PSVeil(float4 at : SV_Position) : SV_Target
{
    float2 m, uv = at.xy / passX.w;
    float3 way = normalize(WayOf(at.xy, m));
    float4 sum = HighSum.SampleLevel(Smooth, float3(uv, 0.0), 0), flow = HighSum.SampleLevel(Smooth, float3(uv, 1.0), 0);
    float2 place = ConditionPlace(way);
    // (Where there is none its height and depth are still the weather's, so that what is read between two spots is right.)
    float4 high = ConditionHigh(place, 0.0);
    // (Over an anvil and close round it there is no cirrus, so that the height here is its own. Only the last trace of an old one goes into the cirrus.)
    float ice = max(sum.x - flow.z, 0.0) * (1.0 - saturate(sum.w)), all1 = flow.z + ice;
    float share = 1.0 - exp(-all1), least = max(all1, 1e-4), own = flow.z / least, cap1 = max(flow.z, 1e-5);
    float4 o = float4(0.0, lerp(high.y, sum.y / cap1 * 1000.0, own), max(lerp(high.z, sum.z / cap1 * 1000.0, own), 1.0), 0.0);
    [branch] if (share < 0.004)
        return o;

    // How much of the ice there is an anvil's, and how near its tower: thicker there by far.
    float anvil = saturate(flow.z / least), near = flow.w / least;
    // The ratio alone stays near one as the last trace of a tower vanishes.
    // Only a substantial column can supply an opaque head and its extra thickness.
    near *= smoothstep(0.0, 0.65, flow.z);
    float thick = smoothstep(0.0, 1.0, share), head = anvil * thick;
    [branch] if (nestH.w > 0.5)
    {
        // (The fibres' way is the wind's as it goes over as much of the sheet as can be seen from one place, a third of the planet's radius: four looks at a smaller copy of the wind, round the place. The wind at each spot
        // turns about calm points and round storms, and fibres drawn along that looked like iron filings round a magnet. Where even the wide wind has no way, or hardly blows, there are none: small heads stand there by themselves.)
        float4 winds = ConditionWinds(place, 0.0);
        float3 wind = 0.0;
        float blown = 0.0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float3 round1 = normalize(way + (passE1.xyz * (k < 2 ? 1.0 : -1.0) + passN1.xyz * (k == 0 || k == 3 ? 1.0 : -1.0)) * 0.14);
            float4 there = ConditionWinds(ConditionPlace(round1), 4.0);
            float3 goes = ConditionAlong(round1, there.xy + there.zw);
            wind += goes * 0.25;
            blown += length(goes) * 0.25;
        }

        wind -= way * dot(wind, way);
        float drawn = lerp(smoothstep(0.4, 0.8, length(wind) / max(blown, 0.01)) * smoothstep(1.0, 4.0, length(wind)), 1.0, anvil);
        float3 blows = passE1.xyz * flow.x + passN1.xyz * flow.y;
        float3 along = normalize(wind * (1.0 - anvil) / max(length(wind), 0.1) + blows / max(length(blows), 1e-4) * anvil + passE1.xyz * 1e-3);
        along = normalize(along - way * dot(along, way));
        float3 rel = way * (nestG.x + o.y);
        // (Ice and nothing but ice is blown along by the wind up there; what an anvil is made of goes with its tower.)
        float3 carried = lerp(wind, ConditionAlong(way, winds.xy), anvil);
        float spot = passX.y * 2.0 / passX.w, filled = min(share, 0.985);
        // Mix contributions, never the noise coordinates. At equal settings the
        // map needs just one evaluation, even where both sources coexist.
        bool same = all(cirrusLook == anvilLook) && highSoft.x == highSoft.y && highKinds.y == highKinds.z;
        float veil = 0.0;
        [branch] if (anvil < 1.0 || same)
            veil = FibreDensity(rel, carried, along, drawn, way, filled, spot, cirrusLook, highSoft.x, highKinds.y);
        float cap = veil;
        [branch] if (anvil > 0.0 && !same)
            cap = FibreDensity(rel, carried, along, drawn, way, filled, spot, anvilLook, highSoft.y, highKinds.z);
        float core = saturate(near * near * 1.3);
        head = lerp(anvil * cap, 1.0, core);
        thick = head + (1.0 - core) * (1.0 - anvil) * veil;
    }

    o.xw = float2(thick, head) * (1.0 + 3.0 * near * near);
    return o;
}

// ---- the blocks that can be passed over ------------------------------------------------------------------------------------

// 64 a side, for each block of eight texels: the greatest height that low cloud gets to with its edges, and the least that it begins at; the same two for the high sheet and the anvils (over the low ground, less nestH.y). -1e5 and 1e5: none.
float4 PSSpan(float4 at : SV_Position) : SV_Target
{
    float2 uv = at.xy / passX.w, step = 1.0 / nestG.w;
    float4 span = float4(-1e5, 1e5, -1e5, 1e5);
    [unroll] for (int j = 0; j < 4; j++)
        [unroll] for (int i = 0; i < 4; i++)
        {
            float2 spot = uv + (float2(i, j) * 2.0 - 3.0) * step;
            float4 tops = CloudSlices.GatherRed(Smooth, float3(spot, SliceFirst(passY.x) + SliceLayers(passY.x)));
            float4 ground = CloudFloor.SampleLevel(Smooth, float3(spot, passY.x * 4.0), 0), even = CloudFloor.SampleLevel(Smooth, float3(spot, passY.x * 4.0 + 2.0), 0);
            float t = max(max(tops.x, tops.y), max(tops.z, tops.w));
            if (ground.z > 1.0)
                t = max(t, ground.y);
            if (even.x > 0.0)
                t = max(t, even.y);
            if (t > 0.0)
                span.xy = float2(max(span.x, ground.x + t + nestT.w), min(span.y, ground.x - highKinds.x));
            // One mean height can miss both sides of a sloping sheet. Bound all
            // four samples used by the linear filter, allowing for half precision.
            float3 iceSpot = float3(spot, passY.x);
            float4 cover = CloudHigh.GatherRed(Smooth, iceSpot);
            if (any(cover > 0.0))
            {
                float4 bases = CloudHigh.GatherGreen(Smooth, iceSpot) - nestH.y;
                float4 caps = bases + CloudHigh.GatherBlue(Smooth, iceSpot);
                span.z = max(span.z, max(max(caps.x, caps.y), max(caps.z, caps.w)) + 8.0);
                span.w = min(span.w, min(min(bases.x, bases.y), min(bases.z, bases.w)) - 8.0);
            }
        }

    // Rain: where any of it that comes down over this block can have set out from, there is something to see all the way to the ground.
    // (What falls is left behind by the wind: it set out from further along the wind than it is now, the further the longer it has
    // fallen. Looked for on a square four times as wide, whose spots are a quarter of a block: eight looks along the way.)
    float2 m;
    float3 way = normalize(WayOf(at.xy, m));
    float wider = min(passY.x + 2.0, nestG.z), half1 = nestG.y * exp2(wider), wet = 0.0;
    float4 here = CloudFloor.SampleLevel(Smooth, float3(uv, passY.x * 4.0), 0), air = CloudFloor.SampleLevel(Smooth, float3(uv, passY.x * 4.0 + 1.0), 0), dry = CloudFloor.SampleLevel(Smooth, float3(uv, passY.x * 4.0 + 3.0), 0);
    float2 behind = air.xy * (max(here.x + nestH.y - dry.z, 0.0) * passS.z * lerp(1.0, 6.0, dry.y)), from = OnMap(way, wider);
    [unroll] for (int k = 0; k < 8; k++)
    {
        float2 spot = 0.5 + 0.5 * (from + behind * (k / 7.0)) / half1;
        float4 falls = CloudFloor.SampleLevel(Smooth, float3(spot, wider * 4.0 + 2.0), 0);
        wet = max(wet, max(CloudSlices.SampleLevel(Smooth, float3(spot, SliceFirst(wider) + SliceLayers(wider)), 0).w, max(falls.z, falls.w)));
    }

    if (wet > 0.004)
        span.xy = float2(max(span.x, here.x), -nestH.y - 300.0 * nestH.z);
    return span;
}

// A copy half as wide. And round: each block takes in its eight neighbours, so that from anywhere in a block a whole block's width can be crossed any way.
float4 SpanBoth(float4 a, float4 b) { return float4(max(a.x, b.x), min(a.y, b.y), max(a.z, b.z), min(a.w, b.w)); }

float4 PSSpanHalf(float4 at : SV_Position) : SV_Target
{
    int2 from = int2(at.xy) * 2;
    return SpanBoth(SpanBoth(SpanFrom.Load(int4(from, 0, 0)), SpanFrom.Load(int4(from + int2(1, 0), 0, 0))), SpanBoth(SpanFrom.Load(int4(from + int2(0, 1), 0, 0)), SpanFrom.Load(int4(from + int2(1, 1), 0, 0))));
}

float4 PSSpanRound(float4 at : SV_Position) : SV_Target
{
    int2 from = int2(at.xy), last = int2(passX.w, passX.w) - 1;
    float4 all = float4(-1e5, 1e5, -1e5, 1e5);
    [unroll] for (int j = -1; j <= 1; j++)
        [unroll] for (int i = -1; i <= 1; i++)
            all = SpanBoth(all, SpanFrom.Load(int4(clamp(from + int2(i, j), 0, last), 0, 0)));
    return all;
}
