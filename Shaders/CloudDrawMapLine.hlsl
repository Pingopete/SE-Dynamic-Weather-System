// The planet's map: what the walk needs of it (near-far-plan.md 5.3). Owner: the map builder (copy far).
// Included by CloudDrawMap.hlsl and by the text of the near rays' walk (CSNear calls MapLine for an entry of kind 1).
// Uses the sky's text: the camera (planet, right, up, back, lens), AsDrawn and Slab.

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

StructuredBuffer<MapLeaf> MapShots : register(t66);     // this frame's photographs, by slot (the same layout as a leaf in view)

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

// 1000/S3 and 1000/S1 of a photograph at a place of it (0 to 64 inside the leaf), between its four corners.
float2 MapEnds(MapLeaf l, float2 place)
{
    float2 at = saturate(place / 64.0);
    float2 c0 = f16tof32(uint2(l.cut01, l.cut01 >> 16)), c1 = f16tof32(uint2(l.cut23, l.cut23 >> 16));
    float2 c2 = f16tof32(uint2(l.cut45, l.cut45 >> 16)), c3 = f16tof32(uint2(l.cut67, l.cut67 >> 16));
    return lerp(lerp(c0, c1, at.x), lerp(c2, c3, at.x), at.y);
}

// The line of a place of a photograph (an entry of kind 1: what = 0x80000000 | slot << 13 | place, place = i + 72 j of
// its tile). From the camera now, which is where the photograph is taken from. `from`: S3 at the place but not before
// the weather; `to`: where the line leaves the weather for good (the gap under the base is jumped by the walk as today).
// `uv` may lie outside 0..1. `seed` is the place's own, fixed for the leaf, so one photograph has one even grain and the
// next one the same. False: nothing to walk (an empty answer is written).
static float2 MapLineEnds = 0.0;        // (set by MapLine) the photograph's 1/S3 and 1/S1 at the place, per metre: the walk shares the density by them (Over)
static float MapLineBall = 0.0;         // (set by MapLine) a place on the ball: how far off along its line the ball is, m (its distances are kept as in front of it, 5.4); 0: directions

bool MapLine(uint what, out float3 origin, out float3 dir, out float from, out float to, out float2 uv, out uint seed)
{
    uint slot = (what >> 13) & 63u, place = what & 8191u;
    MapLeaf l = MapShots[slot];
    uint i = place % 72u, j = place / 72u;
    float2 at = float2(i, j) + 0.5 - 4.0 + float2(l.layX, l.layY);
    bool dirs = MapDirs(l);
    float3 q = MapPointOf(l.what & 15u, l.a0, l.b0, l.scale, l.p0, dirs ? 1.0 : l.rp, at);
    origin = 0.0;
    float3 drawnQ = dirs ? q : AsDrawn(q);
    dir = normalize(drawnQ);
    MapLineBall = dirs ? 0.0 : length(drawnQ);
    float ahead = -dot(dir, back.xyz);
    uv = ahead > 1e-4 ? float2(0.5 + 0.5 * dot(dir, right.xyz) / (ahead * lens.x), 0.5 - 0.5 * dot(dir, up.xyz) / (ahead * lens.y)) : float2(-1.0, -1.0);
    seed = (l.what * 73856093u) ^ (l.x * 19349663u) ^ (l.y * 83492791u) ^ (place * 2654435761u);
    float again, until;
    from = 0.0;
    to = 0.0;
    if (l.ripe <= 0.0 || !Slab(dir, from, to, again, until))
        return false;
    if (until > 0.0)
        to = until;
    float2 ends = MapEnds(l, at);
    MapLineEnds = ends * 0.001;
    if (ends.x > 0.0)
        from = max(from, 1000.0 / ends.x);
    return to > from;
}
