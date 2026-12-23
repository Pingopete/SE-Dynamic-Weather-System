// Lightning on the cloud at one pixel, in the drawing's shader for frames with a flash in them (StruckText, CloudDrawFlash.cs: the same PSDraw, with what stands between #ifdef NEAR_STRUCK and #endif).
//
// The cloud of a line is drawn by two: near cloud by the near rays, far cloud by the planet's map, whose photographs are kept for seconds and so can have no flash in them. The near rays used to work the
// flash out for their own share, and the map's cloud had none: a storm was lit where the near rays had it, in squares as wide as the map's leaves, and dark beside it; and what the rays did light was
// cut into squares as wide as the cloud, dark at night, had asked for. So neither has any now. The flash is put on here, on the finished cloud of the pixel, by where each part of it stands and
// how much of it is seen, whoever drew it.
//
// At every pixel by itself that cost 0.7 ms at 4K. The light goes softly from place to place and only the cloud's outlines are sharp, so it is worked out for 480 x 270 places of the picture (CSStruckFind and
// CSStruck), in each for three distances at which there is cloud round about, and a pixel only looks up how far off its own cloud is among them.
#include "CloudDrawFlashBox.hlsl"
#include "CloudDrawFlashMean.hlsl"

Texture3D<float> FlashBox : register(t106);
Texture3D<float2> FlashMean : register(t107);
Texture2D<float4> FlashNear : register(t108);       // the light of the flash on the nearest cloud round about; and how far off that is, km
Texture2D<float4> FlashMid : register(t109);        // the same for the cloud that is nearest to the flash
Texture2D<float4> FlashFar : register(t110);        // and for the furthest
Texture2D<float4> FlashGlow : register(t111);       // how bright the air before each of the three glows (all three colours added up); w: over 0, not all the cloud there is as far off, and so many square kilometres are what FlashReach's falling off is reckoned from round the middle one
Texture2D<float4> FlashFound : register(t112);      // for CSStruck: how far off the cloud in each place is, the nearest, the furthest and the one nearest to the flash, km (0: none); w: how level those last two are (StruckLevel). For the pixels, afterwards: x = 1, the four places from here on have not the same clouds (CSStruckAlike)
static const float2 FlashLitMany = float2(480.0, 270.0);

// The light of the flashes on cloud at p (from the camera): FlashLit (Sky.cs) with the cloud in the way read from the box.
float3 StruckLit(float3 p)
{
    float3 sum = 0.0;
    [unroll] for (int f = 0; f < 2; f++)
    {
        [branch] if (flashAt[f].w > 0.0)
        {
            float3 d = p - FlashNearest(f, p);
            float far2 = dot(d, d), reach = FlashReach(far2);
            [branch] if (reach > 0.0)
            {
                float3 east, north, upward, m = p - flashAt[f].xyz;
                FlashBoxWays(f, east, north, upward);
                float3 at = saturate(FlashBoxPlace(float3(dot(m, east), dot(m, north), dot(m, upward))) * 0.5 + 0.5);
                at.z = (clamp(at.z * FlashBoxMany.z, 0.5, FlashBoxMany.z - 0.5) + f * FlashBoxMany.z) / (2.0 * FlashBoxMany.z);
                float thick = FlashBox.SampleLevel(Smooth, at, 0) * 0.001 * sqrt(far2);
                // (Cloud throws light about and takes next to none of it: all of it comes out of the storm at last, most of it where the way is short. So it falls off fast at first and slowly after that: three fifths after
                // three hundred metres of thick cloud, two fifths after a kilometre, a fifth after four. By FlashLit's three exponentials a storm stayed dark round a flash in its middle.)
                sum += flashHue[f].rgb * (flashAt[f].w * reach * rsqrt(1.0 + 0.25 * thick));
            }
        }
    }

    // (2.4: the walk's 3 times the 0.8 that a place in open cloud came to between the hollows and the crowns.)
    return sum * (2.4 * ground.y * max(sunGives.r, max(sunGives.g, sunGives.b)));
}

// Whether the line comes so near to a flash that anything on it can be lit.
bool StruckComesBy(float3 dir)
{
    bool by = false;
    [unroll] for (int f = 0; f < 2; f++)
    {
        float3 a = flashAt[f].xyz, off = a - dir * max(dot(a, dir), 0.0);
        by = by || flashAt[f].w > 0.0 && length(off) < 12800.0 + (flashTo[f].w >= 0.0 ? length(flashTo[f].xyz - a) : 0.0);
    }
    return by;
}

// The shape of the cloud under the flash, about 1: a hollow has less light than what is round about it, whatever the light is. The walk knows how open each place of the cloud is and its own light
// has that in it; here it is had back from that light, held against the light of the cloud round about that is as far off (CloudDrawFlashShape.hlsl). (Held against four places a few pixels off it drew
// a dark line beside every outline.)
float StruckShape(float2 uv, float3 own, float hides, float t)
{
    float2 round = FlashMean.SampleLevel(Smooth, float3(uv, FlashMeanDeep(t) / FlashMeanMany.z), 0);
    // (Its own light counts besides, so that where little round about is as far off there is little shape to be had, and no step where the last of it ends.)
    float here = dot(own, OneWeigh) / max(hides, 1e-4), there = (round.x + 0.1 * here) / (round.y + 0.1);
    return there > 0.0 && isfinite(here) ? clamp(here / there, 0.4, 1.5) : 1.0;
}

// The flash's light on cloud so far off along a line, through the air before it; and that air's own glow.
float3 StruckAt(float3 dir, float2 uv, float t, out float glows)
{
    float2 airs = Meets(dir, AirTop());
    float3 light, shows = 1.0, glow = 0.0;
    [branch] if (airs.y >= airs.x && airs.y > 0.0)
        AirTo(uv, max(airs.x, 0.0), airs.y - max(airs.x, 0.0), min(t, airs.y), light, shows, glow);
    glows = dot(glow, 1.0);
    return StruckLit(Stood(dir, t) * t) * shows;
}

// How far off a line comes nearest to a flash (to the one it comes nearest to, if there are two), and how near it comes to it (`best`).
float StruckNearest(float3 dir, out float best)
{
    float at = 0.0;
    best = 1e9;
    [unroll] for (int f = 0; f < 2; f++)
    {
        float t = max(dot(FlashNearest(f, dir * max(dot(flashAt[f].xyz, dir), 0.0)), dir), 0.0), off = length(FlashNearest(f, dir * t) - dir * t);
        [flatten] if (flashAt[f].w > 0.0 && off < best)
        {
            best = off;
            at = t;
        }
    }
    return at;
}

// Where there is cloud in each place's own piece of the picture: each of the near rays' two bodies and the map's. Real cloud alone counts, never the mean of two: that stands in the clear air between them,
// by the flash itself, and drew a bright line round every cloud before a lit one.
//
// A line has one distance for all the cloud on it. Through the soft edge of a near cloud with a far one behind it that is the mean of the two: at an outline it goes from 1.8 km to 25 within some ninety pixels at
// 4K, and what stands at the 4 km in between, close by the flash, is clear air. It cannot be told from the distance itself, but from how steeply it goes: cloud that is really there is nearly as far off some
// pixels further on. So each place tells besides how level the cloud nearest to the flash is there (sixteenths, before the point) and how level the furthest is (behind it).
float StruckLevel(float slope, float none, float all) { return saturate((none - slope) / (none - all)); }

[numthreads(8, 8, 1)]
void CSStruckFind(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= (uint2)FlashLitMany))
        return;
    float2 uv = (float2(id.xy) + 0.5) / FlashLitMany;
    float stretch;
    float3 dir = Line(uv, stretch);
    float nearest = 1e9, furthest = 0.0, mid = 0.0, miss = 1e9, even = 0.0, evenFar = 0.0;
    [branch] if (StruckComesBy(dir))
    {
        float passes, by = StruckNearest(dir, passes);
        float4 ats[6];
        // (Two of its four quarters, those from corner to corner: the places beside it look into the other two.)
        [unroll] for (int n = 0; n < 2; n++)
        {
            float2 to = uv + (float2(n, (n + id.x + id.y) & 1) - 0.5) * 0.5 / FlashLitMany, at = ((to * oneSize.xy + oneGrid.xy) / oneLast.z + 0.5) / oneLast.xy;
            float4 whole = OneA.GatherAlpha(Exact, at), first = min(OneC.GatherAlpha(Exact, at), whole), rest = whole - first;
            ats[n] = first > 0.002 ? OneB.GatherGreen(Exact, at) / max(first, 1e-4) : 0.0;
            ats[n + 2] = rest > 0.002 ? OneB.GatherAlpha(Exact, at) / max(rest, 1e-4) : 0.0;
            ats[n + 4] = 0.0;
            [branch] if (cutUse.z > 0.5)
            {
                // (Only what the near cloud lets be seen of it: the map has cloud behind a tower too, and where that was the nearest to the flash the dark tower had some of its light, in its shape.)
                float4 far = FarLight.GatherAlpha(Exact, to) * (1.0 - OneLeast(whole));
                ats[n + 4] = far > 0.004 ? FarDistance.GatherGreen(Exact, to) * 1000.0 * (1.0 - OneLeast(whole)) / max(far, 1e-4) : 0.0;
            }
        }

        [unroll] for (int k = 0; k < 3; k++)
        {
            float4 p = ats[2 * k], q = ats[2 * k + 1];
            float least = min(OneLeast(p > 0.0 ? p : 1e9), OneLeast(q > 0.0 ? q : 1e9)), most = max(OneMost(p), OneMost(q));
            [branch] if (most > 0.0)
            {
                // (Over some six pixels at 4K.)
                float slope = most / least - 1.0, level = StruckLevel(slope, 0.03, 0.01), at = clamp(by, least, most), off = abs(at - by) + (1.0 - level) * 1e6;
                nearest = min(nearest, least);
                evenFar = most > furthest ? StruckLevel(slope, 0.08, 0.03) : evenFar;
                furthest = max(furthest, most);
                [flatten] if (level > 0.0 && off < miss)
                {
                    miss = off;
                    mid = at;
                    even = level;
                }
            }
        }
    }

    OneToA[id.xy] = furthest > 0.0 ? float4(float3(nearest, furthest, mid) * 0.001, round(even * 15.0) + 0.9 * evenFar) : 0.0;
}

// From a place where the cloud goes steeply from near to far, on over the picture to where it goes no further: how far off the near cloud is, or the far one, of which that is the mean. `sure`: how level it is there.
float StruckEnd(int2 at, bool far, out float sure)
{
    float here = far ? 0.0 : 1e9;
    sure = 0.0;
    [loop] for (int s = 0; s < 9; s++)
    {
        float best = here, level = 0.0;
        int2 to = at;
        [loop] for (int n = 0; n < 9; n++)
        {
            int2 c = clamp(at + int2(n % 3, n / 3) - 1, 0, int2(FlashLitMany) - 1);
            float4 found = FlashFound.Load(int3(c, 0));
            [branch] if (found.y > 0.0)
            {
                float its = far ? found.y : found.x;
                level = its > 0.9 * here ? max(level, frac(found.w) / 0.9) : level;
                [flatten] if (far ? its > best : its < best)
                {
                    best = its;
                    to = c;
                }
            }
        }

        sure = level;
        if (s > 0 && (far ? best < here * 1.06 : best > here * 0.94))
            break;
        here = best;
        at = to;
    }

    return here;
}

// The light `on` cloud `t` km off, where that may be the mean of a near cloud and a far one (at: how far off those two are; ends: their light): then it has no more than its shares of the light of the two.
// Never more than by its own distance: what goes steeply from near to far may be real all the same, a deck seen along its length. `even`: how sure it is to be there.
float3 StruckMeant(float3 on, float t, float2 at, float3 ends[2], float even)
{
    return lerp(min(on, lerp(ends[0], ends[1], saturate((t - at.x) / max(at.y - at.x, 1e-3)))), on, even);
}

[numthreads(8, 8, 1)]
void CSStruck(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= (uint2)FlashLitMany))
        return;
    // (What the places round about have counts for each, so that what a pixel reads between four places has its own cloud in all of them.)
    float nearest = 1e9, furthest = 0.0;
    float4 mids[9];
    [unroll] for (int n = 0; n < 9; n++)
    {
        float4 found = FlashFound.Load(int3(clamp(int2(id.xy) + int2(n % 3, n / 3) - 1, 0, int2(FlashLitMany) - 1), 0));
        nearest = found.y > 0.0 ? min(nearest, found.x) : nearest;
        furthest = max(furthest, found.y);
        mids[n] = found;
    }

    float4 a = 0.0, m = 0.0, b = 0.0;
    float3 glows = 0.0;
    float apart = 0.0;
    [branch] if (furthest > 0.0)
    {
        float2 uv = (float2(id.xy) + 0.5) / FlashLitMany;
        float stretch;
        float3 dir = Line(uv, stretch);
        float2 at = float2(nearest, furthest);
        float3 ends[2];
        [branch] if (furthest > nearest * 1.06)
        {
            float sure, none, its;
            at = float2(StruckEnd(int2(id.xy), false, none), StruckEnd(int2(id.xy), true, sure));
            ends[0] = StruckAt(dir, uv, at.x * 1000.0, its);
            ends[1] = StruckAt(dir, uv, at.y * 1000.0, its);
            // (A furthest cloud that is nowhere level is a mean itself, cut off by something nearer: it has no more light than the near one.)
            ends[1] = lerp(min(ends[0], ends[1]), ends[1], sure);
        }
        else
            ends[0] = ends[1] = 1e9;

        b = float4(StruckMeant(StruckAt(dir, uv, furthest * 1000.0, glows.z), furthest, at, ends, 0.0), furthest);
        a = m = b;
        glows = glows.z;
        [branch] if (nearest < furthest * 0.99)
        {
            a = float4(StruckMeant(StruckAt(dir, uv, nearest * 1000.0, glows.x), nearest, at, ends, 0.0), nearest);
            float passes, by = StruckNearest(dir, passes) * 0.001, mid = 0.0, miss = 1e9, even = 0.0;
            [unroll] for (int k = 0; k < 9; k++)
            {
                float level = floor(mids[k].w) / 15.0, off = abs(mids[k].z - by) + (1.0 - level) * 1e3;
                [flatten] if (mids[k].z > 0.0 && off < miss)
                {
                    miss = off;
                    mid = mids[k].z;
                    even = level;
                }
            }

            m = mid <= nearest ? a : b;
            glows.y = mid <= nearest ? glows.x : glows.z;
            [branch] if (mid > nearest && mid < furthest)
                m = float4(StruckMeant(StruckAt(dir, uv, mid * 1000.0, glows.y), mid, at, ends, even), mid);
            // (By how much the light has gone down a way before or behind the middle one: FlashReach, whose 700 metres this has, with how far that one is from the flash.)
            apart = 0.49 + passes * passes * 1e-6 + (m.w - by) * (m.w - by);
        }
    }

    OneToA[id.xy] = a;
    OneToB[id.xy] = m;
    OneToC[id.xy] = b;
    OneToD[id.xy] = float4(glows, apart);
}

// Whether four places that lie together have the same clouds, each as far off to about a seventh (Struck). Asked once for all the pixels between them: by every pixel it was three pictures read, 0.05 ms at 4K.
[numthreads(8, 8, 1)]
void CSStruckAlike(uint3 id : SV_DispatchThreadID)
{
    float3 least = 1e9, most = 0.0;
    bool same = true;
    [unroll] for (int q = 0; q < 4; q++)
    {
        int3 c = int3(min(int2(id.xy) + int2(q & 1, q >> 1), int2(FlashLitMany) - 1), 0);
        float4 n = FlashNear.Load(c), m = FlashMid.Load(c), b = FlashFar.Load(c), g = FlashGlow.Load(c);
        float3 its = float3(n.w, m.w, b.w), high = max(max(n.rgb, m.rgb), b.rgb), low = min(min(n.rgb, m.rgb), b.rgb);
        float bright = max(max(g.x, g.y), g.z), dim = min(min(g.x, g.y), g.z);
        same = same && all(high - low <= max(high * 0.02, 5e-5)) && bright - dim <= max(bright * 0.02, 5e-5);
        least = min(least, its);
        most = max(most, its);
    }

    OneToA[id.xy] = any(most > 1.15 * least) ? 1.0 : same ? -1.0 : 0.0;
}

// How much each of the line's clouds has of the light of the nearest cloud round about, and how much of that of the furthest; the rest is that of the middle one. (n, m, b: how far off those are.)
void StruckShares(float n, float m, float b, float apart, out float3 before, out float3 beyond)
{
    // (What is nearly as far off as one of them is that one: or the dark cloud round a bright one had a little of its light, as far as the places of the three pictures reach.)
    before = saturate((struckAt - m) / min(n - m, -1e-3) * 1.3 - 0.15);
    beyond = saturate((struckAt - m) / max(b - m, 1e-3) * 1.3 - 0.15);
    // (And what stands between two of them has no more of the middle one's light than comes so far. Evenly from the one to the other, the outline of every dark cloud behind a lit wisp was a bright line:
    // there a third cloud, further back, is the furthest, and the dark one stood half way to it.)
    float3 off = struckAt - m, least = 1.0 - apart / max(apart + off * off, 1e-6);
    before = off < 0.0 ? max(before, least) : 0.0;
    beyond = off < 0.0 ? 0.0 : max(beyond, least);
}

// `own`: the cloud's own light here. `lit`: the flash's light in all the air of the line as far as what is solid. Handed back: that light as far as it is seen past the cloud, and the light on the cloud, `showCloud` of which is seen past the rain.
float3 Struck(float2 pos, float2 uv, float cloudAt, float hidden, float3 own, float showCloud, float3 lit)
{
    [branch] if (hidden <= 0.0005)
        return lit;
    float4 m = FlashMid.SampleLevel(Smooth, uv, 0), glows = FlashGlow.SampleLevel(Smooth, uv, 0), on = float4(m.rgb, glows.y);
    float2 corner = floor(uv * FlashLitMany - 0.5);
    float places = FlashFound.Load(int3(max(corner, 0.0), 0)).x;
    [branch] if (glows.w > 0.0 && places > -0.5)
    {
        // (Not all the cloud here is as far off. Then each of the up to three clouds of this line has the light of where it stands, and not all of them that of the mean of the three: that stands in the clear
        // air between them, and where a lit cloud not far beside this line stood as far off, the dark ones here shone like it. With the camera moving that was in bright squares, as wide as the near rays stand apart.)
        float2 f = uv * FlashLitMany - 0.5 - corner;
        float all = max(dot(struckHides, 1.0), 1e-6);
        float3 before, beyond;
        [branch] if (places > 0.5)
        {
            // (The four places round about have not the same clouds. Read evenly between them, a small cloud's light went to the dark one beside it in steps as wide as the places: their distances were evened out as
            // well as their light, and the dark cloud stood nearer to the mean of the lit one and what lies behind it. So each of the four says by itself what light there is so far off, and those that have
            // no cloud there say next to nothing.)
            // (First how much each of the four counts for each of the line's clouds, then their light, once.)
            float4 ns = FlashNear.GatherAlpha(Exact, (corner + 1.0) / FlashLitMany).wzxy, bs = FlashFar.GatherAlpha(Exact, (corner + 1.0) / FlashLitMany).wzxy;
            float4 even = float4(1.0 - f.x, f.x, 1.0 - f.x, f.x) * float4(1.0 - f.yy, f.yy), counts[3];
            [unroll] for (int k = 0; k < 3; k++)
            {
                float4 out4 = max(max(ns * 0.97 - struckAt[k], struckAt[k] - bs * 1.03), 0.0) / max(struckAt[k], 0.1) * 33.0;
                counts[k] = bs > 0.0 ? (even + 0.001) / (1.0 + out4 * out4) : 1e-6;
                counts[k] *= struckHides[k] / (max(dot(counts[k], 1.0), 1e-9) * all);
            }

            on = 0.0;
            [unroll] for (int q = 0; q < 4; q++)
            {
                float3 its = float3(counts[0][q], counts[1][q], counts[2][q]);
                [branch] if (dot(its, 1.0) > 0.004)
                {
                    int3 c = int3(clamp(corner + float2(q & 1, q >> 1), 0.0, FlashLitMany - 1.0), 0);
                    float4 n = FlashNear.Load(c), mm = FlashMid.Load(c), b = FlashFar.Load(c), g = FlashGlow.Load(c);
                    StruckShares(n.w, mm.w, b.w, g.w, before, beyond);
                    float toNear = dot(before, its), toFar = dot(beyond, its);
                    on += float4(mm.rgb, g.y) * (dot(its, 1.0) - toNear - toFar) + float4(n.rgb, g.x) * toNear + float4(b.rgb, g.z) * toFar;
                }
            }
        }
        else
        {
            float4 n = FlashNear.SampleLevel(Smooth, uv, 0), b = FlashFar.SampleLevel(Smooth, uv, 0);
            StruckShares(n.w, m.w, b.w, glows.w, before, beyond);
            float toNear = dot(before, struckHides) / all, toFar = dot(beyond, struckHides) / all;
            on = on * (1.0 - toNear - toFar) + float4(n.rgb, glows.x) * toNear + float4(b.rgb, glows.z) * toFar;
        }
    }
    [branch] if (dot(on.rgb, 1.0) > 0.0)
        on.rgb *= StruckShape(uv, own, hidden, cloudAt);
    // (The last breath of a cloud, too thin to be found for the pictures, has no light in them: it goes out softly, or it ended in steps as wide as their places.)
    hidden *= saturate(hidden * 40.0 - 0.2);
    // The air's own glow: what is in front of the cloud, and what is beyond it as far as it is seen past the cloud.
    return lit * lerp(1.0, saturate(on.a / max(dot(lit, 1.0), 1e-9)), hidden) + on.rgb * (hidden * showCloud);
}
