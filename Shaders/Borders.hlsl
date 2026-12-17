// Where one way of drawing ends and the next begins, each in a colour of its own over the finished picture (Borders.cs; the menu's row
// Show where things end). For finding which of them is to blame when something odd is seen in a square or a ring round the camera.
// It stands after the sky's text and uses its line of sight, its planet and the cloud maps' places.

cbuffer BordersData : register(b9)
{
    float4 bordersWhat;     // x: which are shown (1 all, 2 to 7 one kind each: Borders.Names); y: radius of the shell the cloud's borders are drawn on, metres (the cloud base here); z, w: how far out small and medium cells are drawn one by one, metres
    float4 bordersNear;     // where the camera is in the ground record's cells (columns, rows); z: half the width of the square that keeps drops from falling through blocks and ground, metres; w: how many finer squares the record has
    float4 bordersMore;     // x: the light on a white thing, near enough, so that the colours are seen by day and by night; yzw free
};

static float3 bordersColour = 0.0;
static float bordersAlpha = 0.0;

void BordersPut(float3 colour, float alpha)
{
    bordersColour = lerp(bordersColour, colour, alpha);
    bordersAlpha = 1.0 - (1.0 - bordersAlpha) * (1.0 - alpha);
}

// A line where `v` comes to `at`, three pixels wide. `slope`: how much v changes over a pixel.
void BordersLine(float3 colour, float v, float at, float slope, float strong)
{
    BordersPut(colour, strong * saturate(2.0 - abs(v - at) / max(slope, 1e-9)));
}

// And a belt between two values, faint: where the one is going over into the other.
void BordersBelt(float3 colour, float v, float from, float to, float strong)
{
    if (v > from && v < to)
        BordersPut(colour, 0.22 * strong);
}

bool BordersShow(float kind) { return bordersWhat.x < 1.5 || abs(bordersWhat.x - kind) < 0.5; }

// How far two ways are apart along the ground, metres: the same near by and far off.
float BordersApart(float3 a, float3 b) { return 2.0 * asin(min(0.5 * length(a - b), 1.0)) * nestG.x; }

float4 PSBorders(VOut i) : SV_Target
{
    float stretch;
    float3 dir = Line(i.uv, stretch);
    float solid = Solid(dir, i.uv, stretch);

    // The ground (or whatever is solid there), and the cloud's shell: where the line meets it first, if that is in front of what is solid.
    float3 low = Stood(dir, min(solid, 3e5)) * min(solid, 3e5) - planet.xyz;
    float2 meets = Meets(dir, bordersWhat.y);
    float at = meets.y >= meets.x ? (meets.x > 0.0 ? meets.x : meets.y) : -1.0;
    bool onShell = at > 0.0 && at < solid, onGround = solid < 1e8;
    float3 high = onShell ? dir * at - planet.xyz : low;
    float3 foot = normalize(nestC[0].xyz), w = normalize(high), g = normalize(low);
    float seen = onShell || onGround ? 1.0 : 0.0;

    // How much a pixel is there, metres along the ground. (From the distance and the slant, and not from the neighbours: beside an edge of something solid those are elsewhere.)
    float pixel = 2.0 * lens.y * abs(ddy(i.uv.y));
    float offHigh = onShell ? at : min(solid, 3e5), offLow = min(solid, 3e5);
    float perHigh = offHigh * pixel / max(abs(dot(dir, w)), 0.08), perLow = offLow * pixel / max(abs(dot(dir, g)), 0.08);

    // The cloud maps' squares: yellow, the lines where each has gone over into the next, the belt before it where it does, and faintly the squares themselves as they lie.
    [branch] if (BordersShow(2.0) && seen > 0.0)
    {
        float far = length(OnMap(w, 0.0));
        [unroll] for (int k = 0; k < 5; k++)
        {
            float half1 = nestG.y * exp2((float)k);
            if (k < (int)nestG.z)
            {
                BordersBelt(float3(1.0, 0.85, 0.1), far, NestEases * half1, NestEnds * half1, seen);
                BordersLine(float3(1.0, 0.85, 0.1), far, NestEnds * half1, perHigh, seen);
            }
            float2 m = OnMap(w, (float)k);
            if (k <= (int)nestG.z && dot(w, nestC[k].xyz) > 0.02)
                BordersLine(float3(0.75, 0.6, 0.1), max(abs(m.x), abs(m.y)), half1, 0.5 * perHigh, 0.6 * seen);
        }
    }

    // Where cells are no longer drawn one by one: green. Small ones get fewer over the belt and end at the line; the medium ones dark green; the first square with an even share, light green.
    [branch] if (BordersShow(3.0) && seen > 0.0)
    {
        float far = BordersApart(w, foot);
        BordersBelt(float3(0.1, 0.9, 0.2), far, 0.6 * bordersWhat.z, bordersWhat.z, seen);
        BordersLine(float3(0.1, 0.9, 0.2), far, bordersWhat.z, perHigh, seen);
        BordersLine(float3(0.0, 0.4, 0.1), far, bordersWhat.w, perHigh, seen);
        if (nestF.x > 0.5 && nestF.x <= nestG.z)
            BordersLine(float3(0.65, 1.0, 0.55), length(OnMap(w, 0.0)), nestG.y * exp2(nestF.x - 1.0) * NestEases, perHigh, seen);
    }

    // The light volume: red, its rim, and rings where its cells are 25, 100 and 400 m wide (they go out from its own middle, which stays behind the camera a little).
    [branch] if (BordersShow(4.0) && seen > 0.0 && volUp.w > 0.0)
    {
        float inside;
        float3 in0 = VolPlace(high, inside);
        float rho = length(in0.xy - 0.5) * 2.0, per = fwidth(rho);
        BordersLine(float3(1.0, 0.1, 0.05), BordersApart(w, normalize(volUp.xyz)), volUp.w, perHigh, seen);
        BordersLine(float3(1.0, 0.45, 0.35), rho, 0.25, per, 0.6 * seen);
        BordersLine(float3(1.0, 0.45, 0.35), rho, 0.5, per, 0.6 * seen);
        BordersLine(float3(1.0, 0.45, 0.35), rho, 0.75, per, 0.6 * seen);
    }

    // The pictures of the cloud's shadow on the ground: blue, the belt in which they take over from the light volume, and where each goes over into the next.
    [branch] if (BordersShow(5.0) && onGround && shadeK.z > 0.5)
    {
        float far = BordersApart(g, foot);
        BordersBelt(float3(0.2, 0.5, 1.0), far, shadeK.x, shadeK.y, 1.0);
        BordersLine(float3(0.2, 0.5, 1.0), far, shadeK.y, perLow, 1.0);
        [unroll] for (int k = 0; k < ShadeMaps; k++)
        {
            float2 m = float2(dot(g, shadeE[k].xyz), dot(g, shadeN[k].xyz)) * shadeD[k].z - shadeD[k].xy;
            if (k < ShadeMaps - 1 && shadeE[k].w > 0.0 && dot(g, shadeC[k].xyz) > 0.0)
            {
                BordersBelt(float3(0.1, 0.25, 1.0), length(m) / shadeE[k].w, ShadeEases, NestEnds, 1.0);
                BordersLine(float3(0.1, 0.25, 1.0), length(m), NestEnds * shadeE[k].w, perLow, 1.0);
            }
        }
    }

    // The rain round the camera: violet, the square map that says where it rains on you, and pink the one of what keeps drops off.
    [branch] if (BordersShow(6.0) && onGround)
    {
        float3 off = low + planet.xyz;
        float3 up1 = -normalize(planet.xyz), east = normalize(cross(up1, abs(up1.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), north = cross(up1, east);
        float2 m = float2(dot(off, east), dot(off, north));
        BordersLine(float3(0.7, 0.2, 1.0), length(m), RainReach(), perLow, 1.0);
        BordersLine(float3(1.0, 0.35, 0.75), length(m), bordersNear.z, perLow, 1.0);
    }

    // The ground record's finer squares: orange, where each has gone over into the coarser one round it.
    [branch] if (BordersShow(7.0) && onGround && bordersNear.w > 0.5)
    {
        float2 here = ConditionPlace(g) * float2(512.0, 256.0);
        float2 off = here - bordersNear.xy;
        off.x -= 512.0 * round(off.x / 512.0);
        float per = perLow / (nestG.x * 3.14159265 / 256.0);
        [unroll] for (int k = 1; k <= 2; k++)
            if (k <= (int)bordersNear.w)
            {
                float many = exp2(2.0 * k);
                BordersBelt(float3(1.0, 0.5, 0.05), length(off) * many, 44.0, 56.0, 1.0);
                BordersLine(float3(1.0, 0.5, 0.05), length(off) * many, 56.0, per * many, 1.0);
            }
    }

    return float4(bordersColour * bordersMore.x, bordersAlpha);
}
