// The planet's map of far cloud (near-far-plan.md; near-far-1-map.md sections 2.3, 3, 4.1, 6, 7). Owner: the map builder (copy far).
// It is put into the sky's shader text where the contract (CloudDraw.hlsl) has been, and uses what that text has: the camera
// (planet, right, up, back, lens), Line, MeetsDrawn, WalkTint. Nothing here is drawn unless CloudDrawMap is Ready.
//
//   VSLeaf    a net of 4 x 4 quads over each leaf in view (96 vertices, instanced over MapLeaves), no vertex buffer
//   PSCut     the leaves into Cut (a corner every 16 px), adding up weight x (1000/S3, 1000/S1, ripe, 1)
//   PSShot    one quad a photographed leaf: ShotOut into mip 0 of its tile (StoreLight, StoreDistance)
//   PSCopy    one quad a photographed leaf and copy: the plain mean of 2 x 2 of the copy above
//   PSFar     the far picture: each pixel looks its leaf's photograph up by the cloud's own place, adding up by weight
//   PSCount   (checks only) how many leaves claim a pixel, by weight
//   CSMapFake (checks only) ShotOut from a known shell of spheres, without the walk
//
// Every pixel belongs to exactly one leaf: which one is decided by ONE sum that is the same for every leaf (Mine), so leaves
// are added into the picture without seams, holes or doubled pixels.

// A leaf in view, as MapPlan.MapLeaf (160 bytes): which pixels are its (face, level, x, y), and the photograph it is drawn with.
struct MapLeaf
{
    float3 p0; uint what;               // photograph's middle on the ball from the camera (directions: the direction); face | level << 4 | 1024 for directions (the leaf's)
    float a0, b0, scale, g;             // photograph's tangents, 64 x 2^L x 2/pi, width of a place (m; directions: radians)
    uint x, y; float layX, layY;        // the leaf's x and y; the photograph's lay
    float3 from; float weight;          // the camera now less the photograph's camera (m); weight while coming in
    float3 blown; uint tile;            // wind since the photograph (m); its tile
    uint shotLevel; float age; uint cut01, cut23;   // photograph's level and age (s); 1000/S3, 1000/S1 at its corners, halves
    uint cut45, cut67; float ripe, kind;
    float3 leafP0; float leafScale;     // the leaf's own middle and scale (the net of quads)
    float leafA0, leafB0, rp, fine;     // the leaf's own tangents; the ball's radius; width of a place wanted, pixels
    float3 wind; float spare;
};

// The map's own small constants (only its own passes read them).
cbuffer MapPass : register(b9)
{
    float4 MapWindow;                   // the window's width and height in pixels, w (the angle of a pixel), 0
    float4 MapCopy;                     // x = which copy of the store is drawn into (VSTile)
};

#ifndef MAP_SLOTS
#define MAP_SLOTS
StructuredBuffer<MapLeaf> MapLeaves : register(t72);    // the leaves in view
StructuredBuffer<MapLeaf> MapShotLeaves : register(t66); // the photographs of this frame, in the order of their slots
Texture2D<float4> StoreLight : register(t70);           // 4,608 x 2,304, 4 copies: amounts (sun, sky, ground) and hides, all times hides
Texture2D<float2> StoreDistance : register(t71);        // hides x middle, hides x first; km
StructuredBuffer<uint4> ShotIn : register(t78);         // ShotOut as CSNear wrote it, read by PSShot
#endif

// What the host may say instead (the sky's text, once the cut and the game's depth are joined): how far off the solid thing
// of the game's picture is at a pixel (0: none), and where the map begins there (S3, metres).
#ifndef MapSolid
#define MapSolid(px) 0.0
#endif
#ifndef MapBegins
#define MapBegins(px) 0.0
#endif

// ShotOut as near-far-plan.md 5.4 packs it (the contract's UnpackShot is the same; this stands until it is joined).
void UnpackMapShot(uint4 s, out float4 light, out float2 dist)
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

static const float3 MapFX[6] = { float3(0,1,0), float3(0,0,1), float3(0,0,1), float3(1,0,0), float3(1,0,0), float3(0,1,0) };
static const float3 MapFY[6] = { float3(0,0,1), float3(0,1,0), float3(1,0,0), float3(0,0,1), float3(0,1,0), float3(1,0,0) };
static const float3 MapFZ[6] = { float3(1,0,0), float3(-1,0,0), float3(0,1,0), float3(0,-1,0), float3(0,0,1), float3(0,0,-1) };

bool MapDirs(MapLeaf l) { return (l.what & 1024u) != 0; }

// Place to point (2.3): q from the camera, for a place of the leaf's PHOTOGRAPH (p0, a0, b0, scale are the photograph's).
float3 MapPointOf(uint face, float a0, float b0, float scale, float3 p0, float r, float2 place)
{
    float3 X = MapFX[face], Y = MapFY[face], Z = MapFZ[face];
    float2 t = tan((place - 32.0) / scale);
    t = t * (1.0 + float2(a0, b0) * float2(a0, b0)) / (1.0 - float2(a0, b0) * t);
    float3 D = t.x * X + t.y * Y, m = a0 * X + b0 * Y + Z;
    float lm2 = dot(m, m), lm = sqrt(lm2), k = 2.0 * dot(m, D) + dot(D, D), ls = sqrt(lm2 + k);
    return p0 + r * (D / ls - m * (k / (lm * ls * (ls + lm))));
}

// And back: the place of a point q (from the camera).
float2 MapPlaceOf(uint face, float a0, float b0, float scale, float3 p0, float r, float3 q)
{
    float3 X = MapFX[face], Y = MapFY[face], Z = MapFZ[face];
    float3 e = (q - p0) / r;
    float ex = dot(e, X), ey = dot(e, Y), ez = dot(e, Z), z0 = rsqrt(1.0 + a0 * a0 + b0 * b0), x0 = a0 * z0, y0 = b0 * z0;
    return 32.0 + scale * float2(atan2(ex * z0 - x0 * ez, z0 * (z0 + ez) + x0 * (x0 + ex)), atan2(ey * z0 - y0 * ez, z0 * (z0 + ez) + y0 * (y0 + ey)));
}

float2 MapPlace(MapLeaf l, float3 q) { return MapPlaceOf(l.what & 15u, l.a0, l.b0, l.scale, l.p0, MapDirs(l) ? 1.0 : l.rp, q); }

// The one sum that is the same for all leaves: is the direction n (from the planet's middle; for directions the line itself) in this leaf?
bool MapMine(MapLeaf l, float3 n)
{
    float3 a = abs(n);
    uint f = a.x >= a.y && a.x >= a.z ? (n.x >= 0 ? 0u : 1u) : a.y >= a.z ? (n.y >= 0 ? 2u : 3u) : (n.z >= 0 ? 4u : 5u);
    float z = dot(n, MapFZ[f]);
    float2 ab = atan(float2(dot(n, MapFX[f]), dot(n, MapFY[f])) / z) * 1.2732395;
    float side = float(1u << ((l.what >> 4) & 63u));
    uint2 at = min(uint2(saturate(ab * 0.5 + 0.5) * side), uint(side) - 1u);
    return f == (l.what & 15u) && all(at == uint2(l.x, l.y));
}

// Where a tile's place lies in the store (copy 0's coordinates, 0 to 1), held inside the tile.
float2 MapTileUv(uint tile, float2 place)
{
    return (float2(tile % 64u, tile / 64u) * 72.0 + clamp(place, 0.5, 71.5)) / float2(4608.0, 2304.0);
}

// The tile's place of a point: the photograph's place plus the edge, less the lay.
float2 MapHere(MapLeaf l, float3 x)
{
    float3 o = l.from + x;                      // the cloud's place from the photograph's camera
    [branch] if (MapDirs(l))
        return MapPlace(l, normalize(o)) - float2(l.layX, l.layY) + 4.0;
    // Where the line from the photograph's camera through it meets the ball (the camera now is at the origin).
    float len = length(o);
    float3 k = o / len, mid = planet.xyz + l.from;  // the planet's middle from the photograph's camera
    float along = dot(mid, k), inside = along * along - dot(mid, mid) + l.rp * l.rp;
    float t = inside > 0.0 ? along - sqrt(inside) : along;
    return MapPlace(l, k * t - l.from) - float2(l.layX, l.layY) + 4.0;
}

float MapMiddle(MapLeaf l, float2 place, float copy, out bool any)
{
    float2 uv = MapTileUv(l.tile, place);
    float hides = StoreLight.SampleLevel(Smooth, uv, copy).a, d = StoreDistance.SampleLevel(Smooth, uv, copy).r;
    any = hides > 0.004;
    return 1000.0 * d / max(hides, 0.004);
}

// ---------------------------------------------------------------- the net of quads over a leaf

struct MapV { float4 at : SV_Position; nointerpolation uint n : MAPLEAF; };

MapV VSLeaf(uint id : SV_VertexID, uint n : SV_InstanceID)
{
    MapLeaf l = MapLeaves[n];
    uint cell = id / 6u, c = id % 6u;
    float2 corner = float2(c == 1u || c == 2u || c == 4u, c == 2u || c == 4u || c == 5u);
    // Seen from outside, a leaf of the ball turns one way on the screen, and a leaf of directions, seen from inside, the other:
    // its corners are taken the other way round so that both turn alike. The draw then leaves out what turns away, so that a
    // leaf folded over the rim of the ball (its far side behind its near side) is laid once and not twice.
    if (MapDirs(MapLeaves[n]))
        corner = corner.yx;
    float2 place = (float2(cell % 4u, cell / 4u) + corner) * 16.0;
    // A little over the leaf, and a place more at levels 0 and 1, where the net bulges less than the ball.
    float over = ((l.what >> 4) & 63u) <= 1u ? 2.5 : 1.5;
    place = place <= 0.0 ? -over : (place >= 64.0 ? 64.0 + over : place);
    bool dirs = MapDirs(l);
    float3 q = MapPointOf(l.what & 15u, l.leafA0, l.leafB0, l.leafScale, l.leafP0, dirs ? 1.0 : l.rp, place);
    if (dirs)
        q *= 1e7;
    else
        q = AsDrawn(q);
    // Into the window: x right, y up, w ahead (the camera looks along -back).
    float ahead = -dot(q, back.xyz);
    MapV o;
    o.at = float4(dot(q, right.xyz) / lens.x, dot(q, up.xyz) / lens.y, 0.5 * ahead, ahead);
    o.n = n;
    return o;
}

// The pixel's line, its ball and its weight. False: not this leaf's.
bool MapPixel(MapLeaf l, float4 at, float2 size, out float3 d, out float tb, out float c, out float w)
{
    float2 uv = at.xy / size, ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    d = normalize(-back.xyz + right.xyz * (ndc.x * lens.x) + up.xyz * (ndc.y * lens.y));
    float2 met = MeetsDrawn(d, l.rp);
    bool hit = met.y >= met.x && met.x > 0.0 && dot(planet.xyz, planet.xyz) > l.rp * l.rp;
    tb = hit ? met.x : 0.0;
    c = hit ? saturate(-dot(d, normalize(d * tb - planet.xyz))) : 0.0;
    // Both kinds between sin e = 0.15 and 0.22 (part 3, 2.2), adding up to one; under the ball all is directions.
    float ball = hit ? smoothstep(0.15, 0.22, c) : 0.0;
    bool dirs = MapDirs(l);
    w = l.weight * (dirs ? 1.0 - ball : ball);
    if (w <= 0.0)
        return false;
    return MapMine(l, dirs ? d : normalize(d * tb - planet.xyz));
}

// ---------------------------------------------------------------- the far picture

struct MapFarOut { float4 light : SV_Target0; float2 dist : SV_Target1; };

MapFarOut PSFar(MapV i)
{
    MapFarOut o = (MapFarOut)0;
    MapLeaf l = MapLeaves[i.n];
    float3 d;
    float tb, c, w;
    if (l.ripe <= 0.0 || !MapPixel(l, i.at, MapWindow.xy, d, tb, c, w))
        discard;
    bool dirs = MapDirs(l);
    // Where the solid thing of the game's picture is nearer than the map's beginning there, the near rays have it.
    float solid = MapSolid(i.at.xy);
    if (solid > 0.0 && solid < MapBegins(i.at.xy))
        discard;
    // Looked up by the cloud's own place (4.1): its middle distance where the line meets the ball, then the photograph
    // at the place that cloud stood when it was taken, carried by the wind since. One round is enough.
    bool any;
    float2 here = dirs ? MapPlace(l, d) - float2(l.layX, l.layY) + 4.0 : MapPlace(l, d * tb) - float2(l.layX, l.layY) + 4.0;
    float s = MapMiddle(l, here, 0.0, any);
    // Where the line meets no cloud at the ball, an outline may still slide over it: the distance of the cloud round about
    // (the second smaller copy, 4 x 4 places) says how far that outline has slid.
    [branch] if (!any)
        s = MapMiddle(l, here, 2.0, any);
    [branch] if (any)
        here = MapHere(l, d * (dirs ? s : tb - s) - l.blown);
    // Which copy: both sides of a border of levels as wide as the coarse side's rays stood apart, never wider (2.4).
    float v = dirs ? l.g / MapWindow.z : l.g * sqrt(max(c, 0.1)) / (MapWindow.z * tb), f = l.fine;
    float copy = v >= f * 0.5 ? saturate((0.6 * f - v) / (0.1 * f)) : 1.0 + log2(f / (2.0 * v));
    // (Held inside the tile by half a texel of the copy read, so that no copy reads its neighbour's tile.)
    float edge = 0.5 * exp2(ceil(copy));
    float2 uv = (float2(l.tile % 64u, l.tile / 64u) * 72.0 + clamp(here, edge, 72.0 - edge)) / float2(4608.0, 2304.0);
    float4 A = StoreLight.SampleLevel(Smooth, uv, copy);
    float2 B = StoreDistance.SampleLevel(Smooth, uv, copy) * 1000.0;     // hides x middle, hides x first, metres
    float3 at = d * (dirs ? s : tb - s) - planet.xyz;                        // the cloud's place from the planet's middle
    float3 colour = A.a > 1e-4 ? WalkTint(float4(A.r, A.g, 0.0, A.b), 0.0, float4(at, 1.0)) : 0.0;
    o.light = float4(colour, A.a) * w;
    // Kilometres from the camera now: ball distances are in front of the ball along the line, directions from the camera.
    float2 fromNow = dirs ? B.yx : tb * A.a - B.yx;
    o.dist = fromNow * w * 0.001;
    return o;
}

// ---------------------------------------------------------------- the cut on its lattice

float4 PSCut(MapV i) : SV_Target0
{
    MapLeaf l = MapLeaves[i.n];
    float3 d;
    float tb, c, w;
    // (Cut's pixel (i, j) is the window's corner (16 i, 16 j): the viewport is set so; MapWindow is the window's own size.)
    float4 at = float4((i.at.xy - 0.5) * 16.0, i.at.zw);
    if (!MapPixel(l, at, MapWindow.xy, d, tb, c, w))
        discard;
    // 1/S3 and 1/S1 at the photograph's four corners, between them by the place (M4 fills them; 0 until then).
    float2 place = saturate((MapPlace(l, MapDirs(l) ? d : d * tb) - float2(l.layX, l.layY)) / 64.0);
    float2 c0 = f16tof32(uint2(l.cut01, l.cut01 >> 16)), c1 = f16tof32(uint2(l.cut23, l.cut23 >> 16));
    float2 c2 = f16tof32(uint2(l.cut45, l.cut45 >> 16)), c3 = f16tof32(uint2(l.cut67, l.cut67 >> 16));
    float2 ends = lerp(lerp(c0, c1, place.x), lerp(c2, c3, place.x), place.y);
    return w * float4(ends, l.ripe, 1.0);
}

// ---------------------------------------------------------------- putting photographs down

struct MapStoreV { float4 at : SV_Position; nointerpolation uint slot : MAPSLOT; };

// A quad over a photographed leaf's tile in copy `MapCopy.x` (0 to 3) of the store.
MapStoreV VSTile(uint id : SV_VertexID, uint slot : SV_InstanceID)
{
    MapLeaf l = MapShotLeaves[slot];
    uint k = (uint)MapCopy.x, size = 72u >> k;
    float2 corner = float2((id == 1u || id == 2u || id == 4u) ? 1.0 : 0.0, (id == 2u || id == 4u || id == 5u) ? 1.0 : 0.0);
    float2 px = float2(l.tile % 64u, l.tile / 64u) * size + corner * size, whole = float2(4608u >> k, 2304u >> k);
    MapStoreV o;
    o.at = float4(px / whole * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    o.slot = slot;
    return o;
}

struct MapStoreOut { float4 light : SV_Target0; float2 dist : SV_Target1; };

MapStoreOut PSShot(MapStoreV i)
{
    MapStoreOut o;
    MapLeaf l = MapShotLeaves[i.slot];
    uint2 p = uint2(i.at.xy) - uint2(l.tile % 64u, l.tile / 64u) * 72u;
    uint4 s = ShotIn[i.slot * 5184u + p.x + 72u * p.y];
    float4 light;
    float2 dist;
    UnpackMapShot(s, light, dist);
    o.light = light;
    o.dist = dist;
    return o;
}

MapStoreOut PSCopy(MapStoreV i)
{
    // (The copy above is bound at t70 and t71 alone, as views of that one copy: copy k reads k - 1 at 2 p .. 2 p + 1.)
    MapStoreOut o;
    int2 p = int2(i.at.xy) * 2;
    o.light = 0.25 * (StoreLight.Load(int3(p, 0)) + StoreLight.Load(int3(p + int2(1, 0), 0)) + StoreLight.Load(int3(p + int2(0, 1), 0)) + StoreLight.Load(int3(p + int2(1, 1), 0)));
    o.dist = 0.25 * (StoreDistance.Load(int3(p, 0)) + StoreDistance.Load(int3(p + int2(1, 0), 0)) + StoreDistance.Load(int3(p + int2(0, 1), 0)) + StoreDistance.Load(int3(p + int2(1, 1), 0)));
    return o;
}

// (Checks only.) How many leaves claim a pixel: x adds the weights of both kinds, y counts pixels claimed by a leaf's sum.
float4 PSCount(MapV i) : SV_Target0
{
    MapLeaf l = MapLeaves[i.n];
    float3 d;
    float tb, c, w;
    if (!MapPixel(l, i.at, MapWindow.xy, d, tb, c, w))
        discard;
    return float4(w, 1.0, 0.0, 1.0);
}

// ---------------------------------------------------------------- (checks only) a known cloud without the walk

#ifdef MAP_FAKE
RWStructuredBuffer<uint4> FakeShotOut : register(u6);

// A shell of spheres at known places: one in the middle of each leaf of level MapCopy.y of the cube, MapCopy.z metres over
// the ball, MapCopy.w metres across. The line from the camera (at the origin) is followed to the shell, the sphere of the
// cell it meets there is found by the same sum as a pixel's leaf, and the line is tried against that sphere.
float3 FakeCentre(float3 n, float rp, float2 step)
{
    float3 a = abs(n);
    uint f = a.x >= a.y && a.x >= a.z ? (n.x >= 0 ? 0u : 1u) : a.y >= a.z ? (n.y >= 0 ? 2u : 3u) : (n.z >= 0 ? 4u : 5u);
    float z = dot(n, MapFZ[f]), side = float(1u << (uint)MapCopy.y);
    float2 ab = atan(float2(dot(n, MapFX[f]), dot(n, MapFY[f])) / z) * 1.2732395;
    float2 at = (clamp(floor(saturate(ab * 0.5 + 0.5) * side) + step, 0.0, side - 1.0) + 0.5) / side * 2.0 - 1.0;
    float2 t = tan(at * 0.78539816);
    return normalize(MapFX[f] * t.x + MapFY[f] * t.y + MapFZ[f]) * (rp + MapCopy.z) + planet.xyz;     // from the camera
}

// hides, the first and the middle distance along the line (m): the spheres of the cell the line meets the shell in and its
// eight neighbours on the same face, the nearest that the line touches.
float3 FakeCloud(float3 dir, float rp)
{
    float2 shell = Meets(dir, rp + MapCopy.z + 0.5 * MapCopy.w);
    if (shell.y < shell.x || shell.y <= 0.0)
        return 0.0;
    float2 inner = Meets(dir, rp + MapCopy.z);
    float t0 = inner.y >= inner.x && inner.x > 0.0 ? inner.x : max(shell.x, 0.0) + 0.5 * (min(shell.y, 1e9) - max(shell.x, 0.0)) * 0.0;
    float3 n = normalize(dir * t0 - planet.xyz), best = 0.0;
    float radius = 0.5 * MapCopy.w;
    [unroll] for (int j = -1; j <= 1; j++)
        [unroll] for (int i = -1; i <= 1; i++)
        {
            float3 c = FakeCentre(n, rp, float2(i, j));
            float along = dot(c, dir), miss = length(c - dir * along);
            float hides = saturate((radius - miss) / (0.25 * radius));
            float inside = sqrt(max(radius * radius - miss * miss, 0.0));
            if (along > 0.0 && hides > 0.0 && (best.x <= 0.0 || along < best.z))
                best = float3(hides, along - inside, along);
        }
    return best;
}

[numthreads(64, 1, 1)]
void CSMapFake(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x / 5184u, place = id.x % 5184u;
    if (slot >= (uint)MapCopy.x)
        return;
    MapLeaf l = MapShotLeaves[slot];
    float2 at = float2(place % 72u, place / 72u) + 0.5 - 4.0 + float2(l.layX, l.layY);
    bool dirs = MapDirs(l);
    float3 q = MapPointOf(l.what & 15u, l.a0, l.b0, l.scale, l.p0, dirs ? 1.0 : l.rp, at);
    float3 dir = normalize(dirs ? q : AsDrawn(q));
    float3 got = FakeCloud(dir, l.rp);
    float h = got.x, ball = dirs ? 0.0 : length(q);
    float2 km = dirs ? got.zy * 0.001 : (ball - got.zy) * 0.001;
    uint4 o;
    o.x = f32tof16(0.9 * h) | f32tof16(0.4 * h) << 16;
    o.y = f32tof16(0.2 * h) | f32tof16(h) << 16;
    o.z = f32tof16(h * km.x) | f32tof16(h * km.y) << 16;
    o.w = 1u;
    FakeShotOut[slot * 5184u + place] = o;
}
#endif
