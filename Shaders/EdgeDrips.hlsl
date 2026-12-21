// Drops that fall from edges: the rim of a roof, the lip of a rock.
//
// (This text comes after that of the falling drops, RainDrops.hlsl, and goes by its light and its drawing: a drip is a drop of the same water, seen the same way.)
//
// There are few of them, some hundreds at the most, and where each of them is is worked out on the processor (EdgeDrips.cs), with how far it is seen drawn
// out, how wide, and how strongly. What is left for the card is its light, where it is, and the drawing.

struct DripFrom
{
    float3 at;              // from the camera, metres along the world's axes. (The first of them is none: there `wide` is how many come after it.)
    float wide;             // half as wide as it is drawn, metres
    float3 go;              // from its middle to its one end, as it is drawn out in one look, metres along the world's axes
    float shows;            // how strongly its middle shows
};

struct Drip
{
    float3 at;
    uint shows;             // as in Drop: how strongly its middle shows, and what is left of that at this distance; two halves. 0: not to be seen
    float3 go;
    float wide;
    uint light;             // red and green
    uint more;              // blue; and how much of what is straight behind it is seen through it
};

StructuredBuffer<DripFrom> DripsFrom : register(t75);
StructuredBuffer<Drip> DripsIn : register(t73);
RWStructuredBuffer<Drip> DripsOut : register(u5);

[numthreads(64, 1, 1)]
void CSDrips(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)(DripsFrom[0].wide + 0.5))
        return;
    DripFrom from = DripsFrom[id.x + 1];
    Drip drip = (Drip)0;
    drip.at = from.at;
    drip.go = from.go;
    drip.wide = from.wide;

    // Behind something? (Its middle and both its ends, as for any drop.)
    float3 at = from.at, v = DropInView(at), go = DropInView(from.go);
    float away = length(at);
    float2 uv = 0.5 + float2(0.5, -0.5) * v.xy / (max(v.z, 0.05) * lens.xy);
    bool hidden = false;
    [branch] if (v.z > 0.1 && DropSolid(saturate(uv)) < v.z - 0.1)
    {
        float3 a = v - go, b = v + go;
        float2 uvA = 0.5 + float2(0.5, -0.5) * a.xy / (max(a.z, 0.05) * lens.xy), uvB = 0.5 + float2(0.5, -0.5) * b.xy / (max(b.z, 0.05) * lens.xy);
        hidden = a.z > 0.1 && b.z > 0.1 && DropSolid(saturate(uvA)) < a.z - 0.1 && DropSolid(saturate(uvB)) < b.z - 0.1;
    }

    [branch] if (!hidden && away > 0.15)
    {
        float3 p = float3(dot(at, fallsSide.xyz), dot(at, fallsNorth.xyz), dot(at, fallsUp.xyz)), dir = at / away;
        DropShone on = DropLitAt(at, p, false);
        float gathers = 0.0;
        // (Each gathers its light along ways turned by an angle of its own, as any drop does: from how wide it is, which is its own.)
        // (And it carries four fifths of the light a drop really does, at any distance: one drop by itself is seen by that, or not at all. The rain is seen by there being thousands.)
        float3 light = DropWater(on, dir, frac(from.wide * 977.0), 2.0, Flashes(at) * ground.y, gathers);
        float driftShare = 0.0, unusedCount;
        float left = DropLeft(dir, saturate(uv), away, falls.z > 0.5 ? DropRain(p, driftShare, unusedCount) : 0.0);
        drip.shows = f32tof16(from.shows) | (f32tof16(left) << 16);
        drip.light = f32tof16(light.r) | (f32tof16(light.g) << 16);
        drip.more = f32tof16(light.b) | (f32tof16(gathers) << 16);
    }

    DripsOut[id.x] = drip;
}

// A strip on the picture for each, as VSDrop lays one for a falling drop; what is shown in it is PSDrop's.
DropSeen VSDrip(uint id : SV_VertexID)
{
    DropSeen o = (DropSeen)0;
    Drip drip = DripsIn[id / 6];
    uint corner = id % 6;
    corner = corner < 3 ? corner : corner == 3 ? 2 : corner == 4 ? 1 : 3;
    bool far = corner >= 2;
    const float nearest = 0.12;
    float3 v = DropInView(drip.at), go = DropInView(drip.go), a = v - go, b = v + go;
    if (drip.shows == 0 || max(a.z, b.z) < nearest)
        return o;       // (all its corners at one place: nothing is drawn)
    if (a.z < nearest)
        a = lerp(b, a, saturate((b.z - nearest) / max(b.z - a.z, 1e-5)));
    else if (b.z < nearest)
        b = lerp(a, b, saturate((a.z - nearest) / max(a.z - b.z, 1e-5)));
    a.z = max(a.z, nearest);
    b.z = max(b.z, nearest);

    float2 from = a.xy / a.z, to = b.xy / b.z, way = to - from;
    float reach = length(way), halfA = drip.wide / a.z, halfB = drip.wide / b.z;
    way = reach > 1e-6 ? way / reach : float2(0.0, 1.0);
    float2 side = float2(way.y, -way.x);
    float across = (corner & 1) ? 1.0 : -1.0, wide = far ? halfB : halfA, z = far ? b.z : a.z, lengthNow = reach / max(0.5 * (halfA + halfB), 1e-6);
    float2 spot = (far ? to + way * halfB : from - way * halfA) + side * (across * wide);

    o.pos = float4(spot / lens.xy * z, 0.5 * z, z);
    o.on = float3(across, far ? lengthNow + 1.0 : -1.0, z);
    o.light = float4(f16tof32(drip.light & 0xFFFF), f16tof32(drip.light >> 16), f16tof32(drip.more & 0xFFFF), f16tof32(drip.more >> 16));
    o.more = float4(f16tof32(drip.shows & 0xFFFF), f16tof32(drip.shows >> 16), lengthNow, 0.0);
    float bend = falls4.x * 0.03 / max(length(drip.at), 0.6);
    o.bends = float4(-0.6 * side.x * bend, 0.6 * side.y * bend, -bend, 0.0);
    return o;
}
