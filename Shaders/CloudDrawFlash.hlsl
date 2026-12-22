// Lightning on the cloud at one pixel, in the drawing's shader for frames with a flash in them (StruckText, CloudDrawFlash.cs: the same PSDraw, with what stands between #ifdef NEAR_STRUCK and #endif).
//
// The cloud of a line is drawn by two: near cloud by the near rays, far cloud by the planet's map, whose photographs are kept for seconds and so can have no flash in them. The near rays used to work the
// flash out for their own share, and the map's cloud had none: a storm was lit where the near rays had it, in squares as wide as the map's leaves, and dark beside it; and what the rays did light was
// cut into squares as wide as the cloud, dark at night, had asked for. So neither has any now. The flash is put on here, on the finished cloud of the pixel, by where each part of it stands and
// how much of it is seen, whoever drew it.
#include "CloudDrawFlashBox.hlsl"

Texture3D<float> FlashBox : register(t106);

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

float3 StruckAt(float3 dir, float2 uv, float t) { return StruckLit(Stood(dir, t) * t) * AirShowsTo(dir, uv, t); }

// The near rays' cloud. `parts`: how much its first body and the rest hide here. Where the rays round a pixel found cloud at quite different distances, the outline of a near cloud before a far one, the light
// is asked for at each of those places and then put together. (By their mean the outline stood in the clear air between the two, by the flash itself, and every cloud before a lit one had a bright line round it.)
float3 StruckNear(float3 dir, float2 uv, float2 at, float2 parts, float2 middle)
{
    float4 first = OneC.GatherAlpha(Exact, at), rest = max(OneA.GatherAlpha(Exact, at) - first, 0.0);
    float4 firstAt = OneB.GatherGreen(Exact, at) / max(first, 1e-5), restAt = OneB.GatherAlpha(Exact, at) / max(rest, 1e-5);
    float2 f = frac(at * oneLast.xy - 0.5);
    float4 share = float4((1.0 - f.x) * f.y, f.x * f.y, f.x * (1.0 - f.y), (1.0 - f.x) * (1.0 - f.y));
    float3 on = 0.0;
    [unroll] for (int b = 0; b < 2; b++)
    {
        [branch] if (parts[b] > 0.0005)
        {
            float4 counts = (b == 0 ? first : rest) * share, ats = b == 0 ? firstAt : restAt;
            float4 there = counts > 0.001;
            float nearest = OneLeast(lerp(1e9, ats, there)), furthest = OneMost(ats * there);
            [branch] if (furthest < nearest * 1.08 + 100.0 || dot(counts, 1.0) < 0.001)
                on += parts[b] * StruckAt(dir, uv, middle[b]);
            else
            {
                float3 sum = 0.0;
                [loop] for (int n = 0; n < 4; n++)
                    [branch] if (counts[n] > 0.001)
                        sum += counts[n] * StruckAt(dir, uv, ats[n]);
                on += parts[b] * sum / dot(counts, 1.0);
            }
        }
    }
    return on;
}

// The map's cloud. At an outline its photograph has the mean distance of the two clouds that meet there, and the same is done from how far off they are a few pixels to either side: so much of the one
// and so much of the other as make that mean.
float3 StruckFar(int2 px, float3 dir, float2 uv, float t)
{
    float4 w, d;
    [unroll] for (int n = 0; n < 4; n++)
    {
        int3 by = int3(clamp(px + (n < 2 ? int2(n * 8 - 4, 0) : int2(0, n * 8 - 20)), 0, int2(oneSize.xy) - 1), 0);
        w[n] = FarLight.Load(by).a;
        d[n] = FarDistance.Load(by).y * 1000.0 / max(w[n], 1e-4);
    }
    float4 there = w > 0.02;
    float nearest = min(t, OneLeast(lerp(1e9, d, there))), furthest = max(t, OneMost(d * there));
    [branch] if (furthest < nearest * 1.08 + 100.0)
        return StruckAt(dir, uv, t);
    return lerp(StruckAt(dir, uv, nearest), StruckAt(dir, uv, furthest), (t - nearest) / (furthest - nearest));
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

// The cloud's own light at a pixel, near and far together, times how much it hides; as far as it is the same cloud as at `t` metres and not another behind it or before it.
float4 StruckShows(float2 pos, float t)
{
    float2 at = ((pos + oneGrid.xy) / oneLast.z + 0.5) / oneLast.xy;
    float4 near = OneA.SampleLevel(Smooth, at, 0), place = OneB.SampleLevel(Smooth, at, 0), far = 0.0;
    float reached = place.y + place.w;
    [branch] if (cutUse.z > 0.5)
    {
        int3 px = int3(clamp(pos, 0.0, oneSize.xy - 1.0), 0);
        float past = 1.0 - near.a;
        far = FarLight.Load(px) * past;
        reached += FarDistance.Load(px).y * 1000.0 * past;
    }
    float4 both = near + far;
    float same = saturate(2.0 - 10.0 * abs(reached / max(both.a, 1e-4) - t) / t);
    return all(isfinite(both)) && isfinite(reached) ? both * same : 0.0;
}

// The shape of the cloud under the flash, about 1: a hollow has less light than what is round about it, whatever the light is. The walk knows how open each place of the cloud is and its own light
// has that in it; here it is had back from that light, held against the light of the same cloud a little way off on all sides.
float StruckShape(float2 pos, float3 own, float hides, float t)
{
    float2 wide = oneSize.y * float2(0.012, 0.005);
    float4 round = StruckShows(pos + wide.xy, t) + StruckShows(pos - wide.xy, t) + StruckShows(pos + float2(wide.y, -wide.x), t) + StruckShows(pos + float2(-wide.y, wide.x), t);
    // (Its own light counts besides, so that where nothing round about is the same cloud there is no shape to be had, and no step where the last of it ends.)
    float here = dot(own, OneWeigh) / max(hides, 1e-4), there = (dot(round.rgb, OneWeigh) + 0.5 * here) / (round.a + 0.5);
    return there > 0.0 && isfinite(here) ? clamp(here / there, 0.4, 1.5) : 1.0;
}

// `own`: the cloud's own light here. `lit`: the flash's light in all the air of the line as far as what is solid. Handed back: that light as far as it is seen past the cloud, and the light on the cloud, `showCloud` of which is seen past the rain.
float3 Struck(float2 pos, float2 uv, float3 dir, float solid, float cloudAt, float hidden, float3 own, float showCloud, float3 lit)
{
    [branch] if (hidden <= 0.0005)
        return lit;
    float2 at = ((pos + oneGrid.xy) / oneLast.z + 0.5) / oneLast.xy;
    // The near rays' cloud: its first body and the rest, each as far as it is in front of what is solid (OneFront).
    float all = OneA.SampleLevel(Smooth, at, 0).a, first = min(OneC.SampleLevel(Smooth, at, 0).a, all), rest = all - first;
    float4 place = OneB.SampleLevel(Smooth, at, 0);
    float2 middle = float2(place.y / max(first, 1e-5), place.w / max(rest, 1e-5)), near = float2(first, rest);
    [branch] if (solid < 1e8)
        near *= float2(OneUpTo(place.x / max(first, 1e-5), middle.x, first, solid), OneUpTo(place.z / max(rest, 1e-5), middle.y, rest / max(1.0 - first, 0.002), solid));
    // The rest of what hides here is the map's.
    float far = max(hidden - near.x - near.y, 0.0), farAt = cloudAt;
    [branch] if (far > 0.0005 && cutUse.z > 0.5)
    {
        int3 px = int3(pos, 0);
        float whole = FarLight.Load(px).a;
        farAt = whole > 0.002 ? FarDistance.Load(px).y * 1000.0 / whole : cloudAt;
    }

    float3 on = 0.0;
    [branch] if (StruckComesBy(dir))
    {
        on = StruckNear(dir, uv, at, near, middle);
        [branch] if (far > 0.0005)
            on += far * StruckFar(int2(pos), dir, uv, farAt);
    }

    [branch] if (dot(on, 1.0) > 0.0)
        on *= StruckShape(pos, own, hidden, max(cloudAt, 1.0));

    // The air's own glow: what is in front of the cloud, and what is beyond it as far as it is seen past the cloud.
    float2 airs = Meets(dir, AirTop());
    float3 light, shows, before = 0.0;
    [branch] if (airs.y >= airs.x && airs.y > 0.0)
        AirTo(uv, max(airs.x, 0.0), airs.y - max(airs.x, 0.0), min(min(cloudAt, solid), airs.y), light, shows, before);
    before = min(before, lit);
    return before + (lit - before) * (1.0 - hidden) + on * showCloud;
}
