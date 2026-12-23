// The far picture of the leaves whose cloud has slid far (MapPlan.Slides), while "Far cloud refresh" is under full rate (PerfPage.CloudRefresh): put after CloudDrawMap.hlsl, in a text of its own, so that the picture at full rate is drawn by the shader it always was.
//
// PSFar looks a photograph up by the distance of the cloud it holds near the pixel's own place in it, and only inside its own tile, which has four places of edge. That is right as long as cloud has slid less than about
// four places since the photograph was taken. A photograph kept two or four times as long has slid further: cloud that has come over the border from the leaf beside, or over more sky than the search saw, was then cut off
// in steps of the search's four places, with only the near rays' share of it left standing beyond. Here the line of the pixel is followed through the photograph, from the nearest cloud there may be in it to the furthest,
// to where it meets the cloud the photograph holds; and where the line leaves the tile it is followed in the photograph of the leaf beside (MapRound).

StructuredBuffer<uint> MapRound : register(t83);        // eight for each leaf in view: the leaf drawn beside it (its number + 1; 0: none), from (-1, -1) by rows, itself left out

// The tile's place of a point, as MapHere, and how far beyond the photograph's own cloud a point of it stands (dirs: how far off it is; else how far before the ball, less than nothing), metres.
float2 LateHere(MapLeaf l, float3 x, out float off)
{
    float3 o = l.from + x;
    float len = length(o);
    float3 k = o / len;
    off = len;
    [branch] if (MapDirs(l))
        return MapPlace(l, k) - float2(l.layX, l.layY) + 4.0;
    float3 mid = planet.xyz + l.from;
    float along = dot(mid, k), inside = along * along - dot(mid, mid) + l.rp * l.rp;
    float t = inside > 0.0 ? along - sqrt(inside) : along;
    off = len - t;
    return MapPlace(l, k * t - l.from) - float2(l.layX, l.layY) + 4.0;
}

// The second of the two alone.
float LateOff(MapLeaf l, float3 x)
{
    float3 o = l.from + x;
    float len = length(o);
    [branch] if (MapDirs(l))
        return len;
    float3 mid = planet.xyz + l.from;
    float along = dot(mid, o) / len, inside = along * along - dot(mid, mid) + l.rp * l.rp;
    return len - (inside > 0.0 ? along - sqrt(inside) : along);
}

// Where the point x is looked up: in the leaf's own photograph, or, off its tile, in the one of the leaf beside.
void LateLook(uint n, MapLeaf own, float3 x, out MapLeaf l, out float2 place, out float off)
{
    l = own;
    place = LateHere(l, x - l.blown, off);
    int2 step = place < 0.5 ? -1 : (place > 71.5 ? 1 : 0);
    [branch] if (any(step != 0))
    {
        uint k = uint((step.y + 1) * 3 + step.x + 1), other = MapRound[n * 8u + (k > 4u ? k - 1u : k)];
        [branch] if (other != 0u)
        {
            MapLeaf beside = MapLeaves[other - 1u];
            float further;
            float2 there = LateHere(beside, x - beside.blown, further);
            [branch] if (all(there >= 0.0) && all(there <= 72.0))
            {
                l = beside;
                place = there;
                off = further;
            }
        }
    }
}

// The photograph `l` read at the tile's place `here`: PSFar's end. `t`: how far off the cloud stands if the place holds none.
MapFarOut LateGive(MapLeaf l, float2 here, float2 px, float begins, bool dirs, float tb, float c, float t, float w)
{
    MapFarOut o;
    float v = dirs ? l.g / MapWindow.z : l.g * sqrt(max(c, 0.1)) / (MapWindow.z * tb), f = l.fine;
    float copy = v >= f * 0.5 ? saturate((0.6 * f - v) / (0.1 * f)) : 1.0 + log2(f / (2.0 * v));
    float2 uv = MapTileUv(l.tile, here, copy);
    float4 A = StoreLight.SampleLevel(Smooth, uv, copy);
    float2 B = StoreDistance.SampleLevel(Smooth, uv, copy) * 1000.0;
    o.light = float4(A.a > 1e-4 ? A.rgb : 0.0, A.a) * w;
    float2 fromNow = dirs ? B.yx : tb * A.a - B.yx;
    float stood = A.a > 1e-3 ? fromNow.y / A.a : t;
    o.dist = float4(fromNow * w * 0.001, MapTwice(px, begins, stood) * w, w);
    return o;
}

MapFarOut PSFarLate(MapV i)
{
    MapLeaf l = MapLeaves[i.n];
    float3 d;
    float tb, c, w;
    if (l.ripe <= 0.0 || !MapPixel(l, i.at, MapWindow.xy, d, tb, c, w))
        discard;
    bool dirs = MapDirs(l);
    float solid = MapSolid(i.at.xy);
    if (solid > 0.0 && solid < MapBegins(i.at.xy))
        discard;
    float2 ray = MapPlace(l, dirs ? d : d * tb);
    float begins = MapEnds(l, ray).x;
    // Between which distances the line is in cloud at all: what the card told of the nearest and the furthest cloud of the photograph and those round it (`spare`: 1000/m, halves), else the weather's own two ends; and not before the map begins.
    float2 told = f16tof32(uint2(asuint(l.spare), asuint(l.spare) >> 16)) * 0.001;
    float most = told.x, least = told.y;
    [branch] if (told.x <= 0.0)
    {
        float from, to, again, until;
        if (!Slab(d, from, to, again, until))
            discard;
        most = 1.0 / max(from, 50.0);
        least = 1.0 / max(until > 0.0 ? until : to, 100.0);
    }
    if (begins > 0.0)
        most = min(most, begins * 0.001);
    least = min(max(least, 1e-6), most);

    MapLeaf at;
    float2 here;
    float off;
    float2 last = MapHere(l, d / least - l.blown), first = MapHere(l, d / most - l.blown);
    float slid = max(abs(last.x - first.x), abs(last.y - first.y));
    // Open sky, which is most of what is asked: nothing within four places of the middle of the way (the smallest copy, 8 x 8 places), and the way no longer than that and well inside the tile.
    float2 mid = 0.5 * (first + last);
    [branch] if (slid <= 7.0 && all(mid > 8.0) && all(mid < 64.0) && StoreLight.SampleLevel(Smooth, MapTileUv(l.tile, mid, 3.0), 3.0).a <= 0.0)
    {
        MapFarOut nothing;
        nothing.light = 0.0;
        nothing.dist = float4(0.0, 0.0, MapTwice(i.at.xy, begins, 1.0 / least) * w, w);
        return nothing;
    }
    uint steps = (uint)clamp(ceil(slid * 0.5), 1.0, 12.0);
    float t = 1.0 / least, was = 0.0, wasT = 1.0 / most;
    bool had = false, behind = false;
    [loop] for (uint k = 0u; k <= steps; k++)
    {
        float now = 1.0 / lerp(most, least, k / (float)steps);
        // (Between the two ends the place goes in a straight line, evenly by one over the distance, to a small part of a place: worked out in full only off the tile.)
        uint tile = l.tile;
        here = lerp(first, last, k / (float)steps);
        off = LateOff(l, d * now - l.blown);
        [branch] if (any(here < 0.5) || any(here > 71.5))
        {
            LateLook(i.n, l, d * now, at, here, off);
            tile = at.tile;
        }
        float2 uv = MapTileUv(tile, here, 1.0);
        float hides = StoreLight.SampleLevel(Smooth, uv, 1.0).a;
        [branch] if (hides > 0.01)
        {
            float stands = 1000.0 * StoreDistance.SampleLevel(Smooth, uv, 1.0).r / hides;
            float beyond = dirs ? off - stands : off + stands;           // over 0: the line is behind this cloud here
            // In the photograph beside: cloud that stands well before where the line was at the last look, and was not on it there, is come upon from behind. (Most of all at the first look: the photograph beside may begin
            // nearer than the line does, and what it holds before that the near rays have. Taken for a hit it stood in lone white specks over clear ground.)
            behind = beyond >= 0.0 && !had && tile != l.tile && (behind || now - beyond < 0.95 * wasT);
            [branch] if (beyond >= 0.0 && !behind)
            {
                // Between the last look, which was before the cloud, and this one; with nothing at the last one, at the cloud's own distance.
                t = had ? lerp(wasT, now, saturate(was / min(was - beyond, -1e-3))) : max(wasT, now - beyond);
                break;
            }
            [branch] if (!behind)
            {
                was = beyond;
                had = true;
                t = now - beyond;
            }
        }
        else
        {
            had = behind = false;
        }
        wasT = now;
    }
    [branch] if (behind)
    {
        MapFarOut none;
        none.light = 0.0;
        none.dist = float4(0.0, 0.0, MapTwice(i.at.xy, begins, 1.0 / least) * w, w);
        return none;
    }
    LateLook(i.n, l, d * clamp(t, 1.0 / most, 1.0 / least), at, here, off);

    // (What the near rays have twice goes by where the photograph that is read begins, at the place that is read: the one beside may have been taken when the map began elsewhere.)
    begins = MapEnds(at, here + float2(at.layX, at.layY) - 4.0).x;
    return LateGive(at, here, i.at.xy, begins, dirs, tb, c, t, w);
}
