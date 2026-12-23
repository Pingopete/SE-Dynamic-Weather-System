// 3D snow, what feet, wheels and landing gear have pressed: read by the drawing part where it makes the finished heights (Snow3dSheet.hlsl, CSSnowTop). Owner: prints and drifts.
//
// How much higher (a rim) or lower (a print) the snow stands at a place than it would, metres. `t`: how wide the cells are that it is asked for (what is finer than a cell is to be left out, or it flickers);
// `lies`: how much snow lies there without it. Never lower than the ground: the least it may give back is -lies.
float SnowPressed(float2 p, float t, float lies)
{
    if (s_have.w < 0.5 || t > 0.05 || lies < 0.004 || SnowOut(p, SNOW_BINS, SNOW_BIN) >= 1.0) return 0.0;
    uint bin = SnowBinsAt.Load(int3((int2)floor(p / SNOW_BIN) & (SNOW_BINS - 1), 0)), first = bin >> 8, many = min(bin & 255u, 24u);
    float down = 0.0, rim = 0.0, deepest = 0.0;
    [loop] for (uint n = 0; n < many; n++)
    {
        SnowPrint one = SnowPrintList[first + n];
        float long_ = max(length(one.where_.zw), 0.01), sink = min(0.68 * lies, one.how.y);
        float2 way = one.where_.zw / long_, d = p - one.where_.xy, q = float2(dot(d, float2(way.y, -way.x)) / one.how.x, dot(d, way) / long_);
        float far = pow(pow(abs(q.x), 2.6) + pow(abs(q.y), 2.6), 1.0 / 2.6), soft = 1.0 + 2.2 * sink, wide = t / one.how.x;
        float in_ = smoothstep(1.3 * soft + wide, 0.62, far) * one.how.w;
        rim = max(rim, smoothstep(1.95 * soft + wide, 1.36 * soft, far) * smoothstep(soft, 1.3 * soft, far) * one.how.w);
        if (in_ * sink > down * deepest) { down = in_; deepest = sink; }
    }
    return min(deepest, 0.1) * 0.2 * rim * (1.0 - down) - deepest * down * down * (3.0 - 2.0 * down);
}
