// The rain in the air for some of its cells each frame, and the rest carried on from the frame before: the PERFORMANCE page's "Rain in the air"
// below its top (CloudDrawNear.cs, RainShare). It stands behind the near rays' text for these two shaders alone (Sky.RainPartText), so that
// no other shader has a letter of it.

cbuffer RainPart : register(b2)
{
    float4 oneShare;      // x: one cell in so many along a row; y: which of them this frame; z: how many places the next row's stand aside; w: -
    float4 oneBlown;      // xyz: how far the wind has carried what falls since the frame before, metres
};

// ---- the rain for some of its cells each frame, and the rest carried on from the frame before ----
//
// The cells worked out stand side by side in a picture of their own, so many times narrower: the card gives its lanes to cells next to each
// other, and a cell passed over inside the whole picture would have cost as much as one worked out. Which cells: every second, third or
// fourth of a row, each row's a little aside of the last's. (Where a step of the walk begins goes by the place in a square of 4 x 4 cells,
// its coarsest digit by whether x and y are both even or both odd: a chessboard would have had the near halves of the steps in one
// frame and the far halves in the next, and flickered.)
Texture2D<float4> WasFall : register(t104);         // the rain of a frame ago, as walked and carried, before it is made soft (as OneFall, OneFallAt)
Texture2D<float4> WasFallAt : register(t105);

int FallFirst(int row) { uint every = (uint)oneShare.x; return (int)(((uint)oneShare.y + every - (uint)oneShare.z * (uint)row % every) % every); }

OneRained PSOneRainPart(VOut i)
{
    int2 at = int2(i.pos.xy);
    i.pos.xy = float2(at.x * (int)oneShare.x + FallFirst(at.y), at.y) + 0.5;
    return PSOneRain(i);
}

// What this pass writes is read by itself in the next frame. One place that is not a number would be there for good and take in its neighbours, one place further in every frame:
// a number times nought is nought, but no number times nought is no number, so not even a weight of nothing keeps it out. So none is ever written: there is no rain there for a frame instead.
OneRained FallKept(OneRained o, float solid)
{
    [flatten] if (!all(isfinite(o.rain)) || !all(isfinite(o.at.xyz)))
    {
        o.rain = 0.0;
        o.at = float4(0.0, 0.0, 0.0, solid);
        o.flash = 0.0;
    }
    return o;
}

OneRained RainCarried(VOut i, out float solid)
{
    int2 cell = int2(i.pos.xy), most = int2(oneRain.xy) - 1;
    int every = (int)oneShare.x;
    OneRained o;
    int aside = cell.x - FallFirst(cell.y);
    [branch] if (aside >= 0 && (uint)aside % (uint)every == 0u)
    {
        int3 own = int3((uint)aside / (uint)every, cell.y, 0);
        o.rain = OneFall.Load(own);
        o.at = OneFallAt.Load(own);
        o.flash = OneFallLit.Load(own);
        solid = o.at.w;
        return o;
    }

    // How far off what stands on this cell's line is now.
    float2 uv = (cell + 0.5) * oneRain.z * oneSize.zw;
    float stretch;
    float3 dir = Line(uv, stretch);
    solid = Solid(dir, uv, stretch);

    // The cells worked out just now round about that end at the same thing: their mean, their least and most.
    float4 sum = 0.0, sumAt = 0.0, least = 1e9, more4 = 0.0, flash = 0.0;
    float weight = 0.0, best = 0.0;
    [unroll] for (int y = -1; y <= 1; y++)
    {
        int row = clamp(cell.y + y, 0, most.y), first = FallFirst(row);
        // (The two of that row on either side.)
        int before = (int)floor((cell.x - first) / (float)every);
        [unroll] for (int n = 0; n < 2; n++)
        {
            int along = clamp(before + n, 0, (most.x - first) / every), x = along * every + first;
            int3 p = int3(along, row, 0);
            float4 a = OneFallAt.Load(p);
            float w = FallMatch(solid, a.w) / (1.0 + (x - cell.x) * (x - cell.x) + y * y);
            float4 r = OneFall.Load(p);
            sum += r * w;
            sumAt += float4(a.xyz, 0.0) * w;
            flash += OneFallLit.Load(p) * w;
            weight += w;
            best = max(best, w);
            [flatten] if (w > 0.02) { least = min(least, r); more4 = max(more4, r); }
        }
    }

    // (One of them has to do by itself, or there is no least and most to hold the carried rain to. Until the evening of 22 December the six weights together were enough: where each was next to
    // nothing, among leaves and grass, the carried rain was held between a thousand million and nought, and where it lies was multiplied by as much below nought. Three such frames in a row gave
    // infinity, and from there it grew over the whole sky: a light blob without the rain in front of it, the owner's.)
    bool found = best > 0.02;
    float4 rain = sum / max(weight, 1e-5), at = sumAt / max(weight, 1e-5);
    o.flash = flash / max(weight, 1e-5);

    // The same rain a frame ago: where the middle of it was on the screen then, by how the camera has gone and turned and the wind blown.
    {
        float far = found && rain.a > 0.002 ? at.y / rain.a : 0.0;
        [branch] if (far <= 0.0)
        {
            float4 r = WasFall.Load(int3(cell, 0));
            far = r.a > 0.002 ? WasFallAt.Load(int3(cell, 0)).y / r.a : 1000.0;
        }

        float3 then = dir * min(far, solid) - oneBlown.xyz - oneWasAt.xyz;
        float3 was = float3(dot(then, oneWasRight.xyz), dot(then, oneWasUp.xyz), -dot(then, oneWasBack.xyz));
        [branch] if (was.z > 0.1)
        {
            float ended = min(length(dir * min(solid, 1e6) - oneWasAt.xyz), 1e9);
            ended = solid > 1e6 ? solid : ended;
            float2 grid = (float2(was.x, -was.y) / was.z / lens.xy * oneFirm.w * 0.5 + 0.5) * oneSize.xy / oneRain.z - 0.5;
            float2 part = frac(grid);
            int2 base = int2(floor(grid));
            float4 old = 0.0, oldAt = 0.0;
            float kept = 0.0;
            [unroll] for (int m = 0; m < 4; m++)
            {
                int2 d = int2(m & 1, m >> 1), q = base + d;
                [flatten] if (all(q >= 0) && all(q <= most))
                {
                    float4 a = WasFallAt.Load(int3(q, 0));
                    float2 k = lerp(1.0 - part, part, d);
                    float w = k.x * k.y * FallMatch(ended, a.w);
                    old += WasFall.Load(int3(q, 0)) * w;
                    oldAt += float4(a.xyz, 0.0) * w;
                    kept += w;
                }
            }

            [branch] if (kept > 0.02)
            {
                old /= kept;
                oldAt /= kept;
                // (No brighter, darker, thicker or thinner than what has just been worked out beside it says, give or take half of what that
                // differs by: so a change of the light or an edge of rain is taken up at once and nothing is left hanging.)
                [branch] if (found)
                {
                    float4 room = 0.5 * (more4 - least) + 0.02 * more4 + float4(0.0, 0.0, 0.0, 0.004);
                    float4 held = clamp(old, least - room, more4 + room);
                    held = max(held, 0.0);
                    // (Where it lies goes with how much it hides.)
                    oldAt.xyz = (old.a > 0.002 ? oldAt.xyz / old.a : at.xyz / max(rain.a, 0.002)) * held.a;
                    old = held;
                }

                float sure = saturate(kept * 4.0);
                o.rain = lerp(rain, old, found ? sure : 1.0);
                o.at = float4(lerp(at.xyz, oldAt.xyz, found ? sure : 1.0), solid);
                return o;
            }
        }
    }

    // Nothing to carry: what stands round about; or, where all of that ends at other things (a thin bar, a gap in a railing or at the window's edge that has just come into view), this cell
    // worked out now, out of its turn. (It used to take as much of the others' rain as lies in front of its own end: too little of it by far where they end at a railing and this in the sky.)
    [branch] if (!found)
        return PSOneRain(i);
    o.rain = rain;
    o.at = float4(at.xyz, solid);
    return o;
}

OneRained PSOneRainCarry(VOut i)
{
    float solid;
    OneRained o = RainCarried(i, solid);
    return FallKept(o, solid);
}
