// 3D snow, what feet, wheels and landing gear have pressed: read by the drawing part where it makes the finished heights (Snow3dSheet.hlsl, CSSnowTop). Owner: prints and drifts.
//
#include "SnowCarved.hlsli"
// How much higher (a rim) or lower (a print) the snow stands at a place than it would, metres. `t`: how wide the cells are that it is asked for (what is finer than a cell is left out, or it flickers);
// `lies`: how much snow lies there without it. Never lower than the ground: the least it may give back is -lies.
// `wades`: how far the shape of a body stands in for its boots there (SnowWades).
float SnowPrints(float2 p, float t, float lies, float wades)
{
    if (s_have.w < 0.5 || t > 0.17 || lies < 0.004 || SnowOut(p, SNOW_BINS, SNOW_BIN) >= 1.0) return 0.0;
    uint bin = SnowBinsAt.Load(int3((int2)floor(p / SNOW_BIN) & (SNOW_BINS - 1), 0)), first = bin >> 8, many = min(bin & 255u, 24u);
    if (many == 0u) return 0.0;
    // Powder gives way further than snow that has settled.
    float fresh = SnowLies(p).y, down = 0.0, rim = 0.0, deepest = 0.0, floor_ = 0.0;
    // (By the place as the patterns go: s_spare[1] in Snow3dSheet.hlsl. The crumbs lie as they lay when the frame of measure is laid anew.)
    float2 lie = p + s_spare[1].yz;
    // (It crumbles at the edge: no outline is a clean line. In centimetres.)
    float crumbs = t < 0.03 ? 0.9 * SnowLumps(lie / 0.05) + 0.6 * SnowLumps(lie / 0.022 + 5.0) * saturate(0.016 / t - 1.0) : 0.0;
    [loop] for (uint n = 0; n < many; n++)
    {
        SnowPrint one = SnowPrintList[first + n];
        if (t > one.how.x * 1.2) continue;
        bool foot = one.how.z < 0.5, wheel = !foot && one.how.z < 1.5;
        float long_ = max(length(one.where_.zw), 0.01), gives = foot ? lerp(0.48, 0.72, fresh) : wheel ? lerp(0.62, 0.86, fresh) : 0.92;
        float sink = min(min(gives * s_dials.x, 0.94) * lies, one.how.y);
        if (foot) { if (wades > 0.99) continue; sink *= 1.0 - wades; }
        float2 way = one.where_.zw / long_, d = p - one.where_.xy, q = float2(dot(d, float2(way.y, -way.x)), dot(d, way)), half_ = float2(one.how.x, long_);
        float round_ = foot ? half_.x * 0.92 : min(half_.x * 0.3, 0.06);
        if (foot)
        {
            // (A sole: broad at the ball, narrow before the heel.)
            float u = q.y / long_;
            half_.x *= lerp(0.86, 1.0, smoothstep(-0.7, 0.35, u)) * (1.0 - 0.15 * exp(-(u + 0.22) * (u + 0.22) / 0.06));
            round_ = min(round_, half_.x);
        }
        float2 e = abs(q) - half_ + round_;
        float out_ = length(max(e, 0.0)) + min(max(e.x, e.y), 0.0) - round_ + 0.01 * crumbs;      // metres outside its outline
        // Its walls lean, the more the deeper it is and the longer ago it was.
        float old = 1.0 - one.how.w, from = -0.018 - 0.03 * old, to = 0.010 + 0.24 * sink + 0.05 * old + 0.7 * t, broad = 0.035 + 0.30 * sink + t;
        if (out_ > to + broad) continue;
        float in_ = smoothstep(to, from, out_);
        rim = max(rim, smoothstep(to + broad, to, out_) * smoothstep(from, to, out_) * one.how.w * saturate(sink / 0.03));
        [flatten] if (in_ * sink > down * deepest)
        {
            down = in_; deepest = sink;
            // (The tread of the sole and of the tyre, and nothing of it once snow has blown in.)
            floor_ = t < 0.012 && !(one.how.z > 1.5) ? (abs(frac(q.y / (foot ? 0.045 : 0.11) + (foot ? 0.0 : 0.5 * abs(q.x) / half_.x)) - 0.5) * 4.0 - 1.0) * min(0.1 * sink, foot ? 0.004 : 0.010) * one.how.w * one.how.w : 0.0;
        }
    }
    // What was pressed away stands round about as a crumbly rim, here more and there less.
    float heap = saturate(0.6 + 0.9 * SnowLumps(lie / 0.16 + 9.0)) * (t < 0.03 ? 1.0 + 0.6 * SnowLumps(lie / 0.05 + 3.0) + 0.45 * SnowLumps(lie / 0.022) * saturate(0.016 / t - 1.0) : 1.0);
    return min(deepest, 0.12) * 0.24 * max(rim * heap, 0.0) * (1.0 - down) - max(deepest * down * down * (3.0 - 2.0 * down) - floor_ * down * down, 0.0);
}

// All that has been pressed: what has gone through the snow by its own shape, and the prints in what is left of it. (The one the drawing calls.)
float SnowPressed(float2 p, float t, float lies)
{
    float carved = SnowCarved(p, t, lies);
    return carved + SnowPrints(p, t, lies + carved, SnowWades(lies));
}
