// How the maps of the cloud's shape are drawn, each frame, from the domes that the cells are made of (CloudMaps.cs).
#include "Conditions.hlsl"
#include "CloudShape.hlsl"
#include "CloudVeil.hlsl"

struct Dome
{
    float3 at; float radius;
    float3 moves; float radiusGrows;
    float3 leans; float height;
    float heightGrows, ball, waist, turn;
    float vigour, ragged, rain, reach;
};

// One swell of the even sheet, or one place where the base hangs lower, or one anvil: 64 bytes.
struct Swell
{
    float3 at; float radius;
    float3 moves; float radiusGrows;
    float3 along; float core;                   // an anvil: the way the wind up there blows it, one long; half the width of its tower, metres
    float more, moreGrows, top, stretch;        // a swell (stretch 1): how much thicker (1) or thinner (-1) the sheet is here and how fast that changes. stretch 0: the base hangs top metres lower. an anvil: how much there is of it; top: its top over the low ground, metres; stretch: so many times as long along the shear as across
};

StructuredBuffer<Dome> Domes : register(t46);
StructuredBuffer<Swell> Swells : register(t58);
Texture2D<float4> Ground : register(t9);        // r: the height of the ground over the low ground, a share of passS.w
Texture2D<float4> MapEven : register(t64);      // for the small and the medium cells: how much of the sky they fill (adds up to -ln(1 - Low)), and how high they stand, metres
Texture2DArray<float4> SwellSum : register(t62);
Texture2DArray<float4> HighSum : register(t60);     // what the high sheet's map is made of, added up: 0 amount, amount x base, amount x depth (kilometres), free; 1 of that the anvils': amount x the way their ice blows, along the maps' axes (xy), amount, amount x how near the tower

cbuffer CloudPass : register(b6)
{
    float4 passX;       // x: seconds of the weather's clock since the interval began; y: half this square's width, metres; z: how far outside a dome the maps know of it, metres; w: texels a side of what is drawn into
    float4 passY;       // x: which square; y: how wide a spot of the maps is, metres; z: the first of the seven layers of slices that are drawn now (0, or 7 in a square with 43 heights); w free
    float4 passS;       // xy: the shear at the middle, along the maps' axes, one long; z: how far what falls is left behind, metres for each metre it falls and each m/s of wind, as rain; w: the ground's height where the map of it reads 1, metres
    float4 passE;       // how far out the small and the medium cells are drawn one by one, metres (xy), and how wide they usually are (zw)
};

#define passE1 nestE[(uint)passY.x]
#define passN1 nestN[(uint)passY.x]
#define passC1 nestC[(uint)passY.x]

struct Drawn
{
    float4 at : SV_Position;
    nointerpolation float4 a : A;       // where it is now (direction), radius now
    nointerpolation float4 b : B;       // lean, height now
    nointerpolation float4 c : C;       // a ball or not, waist, turn, how far outside it counts (metres)
    nointerpolation float4 d : D;       // vigour, ragged, rain
};

Drawn VSDomes(uint corner : SV_VertexID, uint which : SV_InstanceID)
{
    Dome one = Domes[which];
    Drawn o;
    float since = passX.x, R = nestG.x, texel = passY.y;
    float3 way = one.at + one.moves * since, lean = one.leans;
    float radius = max(one.radius + one.radiusGrows * since, 0.0), height = max(one.height + one.heightGrows * since, 0.0), reach = passX.z;
    bool ball = one.ball > 0.5, small = radius < (ball ? 1.0 : 0.5) * texel;
    if (ball)
    {
        // (A ball is carried out by its cell's lean as one piece. One that is hardly wider than a spot of the map comes in little by little.)
        float middle = height - radius;
        way += lean * middle / R;
        lean = 0.0;
        radius *= smoothstep(0.9, 1.6, radius / texel);
        height = middle + radius;
        reach = min(one.reach + 3.0 * texel, reach);
    }

    way = normalize(way);
    o.a = float4(way, radius);
    o.b = float4(lean, height);
    o.c = float4(one.ball, one.waist, one.turn, reach);
    o.d = float4(one.vigour, one.ragged, one.rain, 0.0);
    float2 middle1 = float2(dot(way, passE1.xyz), dot(way, passN1.xyz)) * R, over = float2(dot(lean, passE1.xyz), dot(lean, passN1.xyz)) * height;
    float out1 = radius * (1.0 + one.waist) + reach;
    float2 low = middle1 + min(over, 0.0) - out1, high = middle1 + max(over, 0.0) + out1;
    float2 spot = float2(corner & 1 ? high.x : low.x, corner & 2 ? high.y : low.y) / passX.y;
    bool gone = small || height < 5.0 || dot(way, passC1.xyz) < 0.02 || any(low > passX.y) || any(high < -passX.y);
    o.at = gone ? float4(2, 2, 2, 1) : float4(spot.x, -spot.y, 0.5, 1.0);
    return o;
}

struct Targets { float4 s0 : SV_Target0; float4 s1 : SV_Target1; float4 s2 : SV_Target2; float4 s3 : SV_Target3; float4 s4 : SV_Target4; float4 s5 : SV_Target5; float4 s6 : SV_Target6; float4 what : SV_Target7; };

float3 WayOf(float2 at, out float2 m)
{
    m = (at / passX.w * 2.0 - 1.0) * passX.y / nestG.x;
    return passE1.xyz * m.x + passN1.xyz * m.y + passC1.xyz * sqrt(saturate(1.0 - dot(m, m)));
}

// How far inside a column of cloud four heights are, metres (less than nothing outside): it stands on the base, a little tucked in at its foot,
// gets narrower upward, is pinched in and out by `waist`, and has a round top.
float4 InsideAt(float4 z, float off2, float offLean, float lean2, float radius, float height, float rv, float waist, float turn)
{
    float4 d = sqrt(max(off2 - 2.0 * z * offLean + z * z * lean2, 0.0)), up = saturate(z / height);
    float4 below = 1.0 - saturate(z / min(0.4 * height, 0.9 * radius));
    float4 wide = radius * sqrt(1.0 - 0.3 * below * below) * (1.0 - 0.3 * up * up) * (1.0 + waist * sin(6.2831853 * z / (1.9 * radius) + turn) * saturate(z / (0.6 * radius)));
    float4 dn = d / wide, zc = max(z - (height - rv), 0.0) / rv;
    float4 k0 = sqrt(dn * dn + zc * zc) + 1e-5, k1 = sqrt(dn * dn / (wide * wide) + zc * zc / (rv * rv)) + 1e-7;
    return k0 * (1.0 - k0) / k1;
}

Targets PSDomes(Drawn i)
{
    float2 m;
    float3 off = (WayOf(i.at.xy, m) - i.a.xyz) * nestG.x;
    bool ball = i.c.x > 0.5;
    float radius = i.a.w, height = i.b.w, rv = max(min(height, radius), 1.0), margin = ball ? -2.0 * i.c.w : -i.c.w, last = passE1.w;
    float off2 = dot(off, off), offLean = dot(off, i.b.xyz), lean2 = dot(i.b.xyz, i.b.xyz);
    Targets o;
    float4 k = float4(0, 1, 2, 3), got[7];
    float most = -1e6, top = 0.0, count = 3.0 * SliceLayers(passY.x);
    [unroll] for (uint n = 0; n < 7; n++)
    {
        float4 x = (k + (n + passY.z) * 3.0) / count, z = last * x * (SliceA + (1.0 - SliceA) * x), inside;
        if (ball)
        {
            // (Outside a ball the distance is made to grow twice as fast, so that what it stands on has taken over again before its own square ends: it needs no wide one.)
            inside = radius - sqrt(off2 + (z - height + radius) * (z - height + radius));
            inside *= inside < 0.0 ? 2.0 : 1.0;
        }
        else
            inside = InsideAt(z, off2, offLean, lean2, radius, height, rv, i.c.y, i.c.z);
        got[n] = max(inside, -4000.0 * nestH.z);       // (as far outside as it really is: the maps are cleared to this too)
        float4 heights = inside > margin ? z + last * (SliceA + 1.6 * x) / count : 0.0;
        most = max(most, max(max(inside.x, inside.y), max(inside.z, inside.w)));
        top = max(top, max(max(heights.x, heights.y), max(heights.z, heights.w)));
    }

    if (most <= margin)
        discard;
    o.s0 = got[0]; o.s1 = got[1]; o.s2 = got[2]; o.s3 = got[3]; o.s4 = got[4]; o.s5 = got[5]; o.s6 = got[6];
    // (What a cell is like goes on as far outside it as its edges can stand out, or the edge would end in a wall there. The rain is only under the cell itself. Vigour and firmness: the greatest of the cells there.)
    float there = saturate((most - margin) / (0.3 * -margin)), under = saturate(1.0 + most / (0.25 * radius + 1.0));
    o.what = float4(min(top, height + passX.z), i.d.x * there, (1.0 - i.d.y) * there, i.d.z * under);
    return o;
}

// ---- the even sheet's swells, and the anvils: added up -----------------------------------------------------------------

struct DrawnSwell
{
    float4 at : SV_Position;
    nointerpolation float4 a : A;
    nointerpolation float4 b : B;
    nointerpolation float4 c : C;
};

DrawnSwell VSSwells(uint corner : SV_VertexID, uint which : SV_InstanceID)
{
    Swell one = Swells[which];
    DrawnSwell o;
    float since = passX.x;
    float3 way = normalize(one.at + one.moves * since);
    float radius = max(one.radius + one.radiusGrows * since, 0.0), reach = radius * max(one.stretch, 1.0);
    o.a = float4(way, radius);
    o.b = float4(one.more + one.moreGrows * since, one.top, one.stretch, 0);
    o.c = float4(one.along, one.core);
    float2 middle = float2(dot(way, passE1.xyz), dot(way, passN1.xyz)) * nestG.x;
    float2 spot = (middle + float2(corner & 1 ? reach : -reach, corner & 2 ? reach : -reach)) / passX.y;
    bool gone = radius < 3.0 || dot(way, passC1.xyz) < 0.02 || any(middle - reach > passX.y) || any(middle + reach < -passX.y);
    o.at = gone ? float4(2, 2, 2, 1) : float4(spot.x, -spot.y, 0.5, 1.0);
    return o;
}

float4 PSSwells(DrawnSwell i) : SV_Target
{
    float2 m;
    float3 off = (WayOf(i.at.xy, m) - i.a.xyz) * nestG.x;
    float in1 = saturate(1.0 - dot(off, off) / (i.a.w * i.a.w));
    in1 *= in1;
    return i.b.z > 0.5 ? float4(in1 * i.b.x, in1, 0.0, 0.0) : float4(0.0, 0.0, saturate(in1 * 1.8) * i.b.y, 0.0);
}

struct AnvilSums { float4 sum : SV_Target0; float4 flow : SV_Target1; };

// An anvil: what a tower that has come up against the top of the weather spreads out into. Its top is level, where the tower's is. Its underside comes down round the tower like a funnel,
// so that it grows out of it, and rises to the rim, where it is a thin veil. Against the wind up there it does not get far; down the wind it is drawn out several times as long.
AnvilSums PSAnvils(DrawnSwell i)
{
    float2 m;
    float3 off = (WayOf(i.at.xy, m) - i.a.xyz) * nestG.x;
    float along = dot(off, i.c.xyz), across = sqrt(max(dot(off, off) - along * along, 0.0)), far = length(off), core = max(i.c.w, 1.0);
    // (It gets wider the further down the wind it has gone.)
    float down = saturate(along / (i.a.w * i.b.z)), in1 = saturate(1.0 - length(float2(along / (along > 0.0 ? i.b.z : 0.7), across / (1.0 + 0.5 * down)) / i.a.w));
    float round1 = far / (1.25 * core), stem = 1.0 / (1.0 + round1 * round1 * round1 * round1);
    float deep = nestH.x * (0.025 + 0.13 * in1 * smoothstep(0.0, 0.5, in1) + 0.26 * stem), amount = i.b.x * (3.2 * in1 * sqrt(in1) + 1.5 * stem) * smoothstep(0.0, 0.12, in1);
    float3 blows = normalize(off / (far + 0.5 * core) + 0.9 * i.c.xyz);
    AnvilSums o;
    o.sum = float4(amount, amount * (i.b.y - deep) * 0.001, amount * deep * 0.001, 0.0);
    o.flow = float4(amount * dot(blows, passE1.xyz), amount * dot(blows, passN1.xyz), amount, amount * saturate(stem + 0.5 * in1));
    return o;
}

// ---- the floor of a level: what comes from the conditions -----------------------------------------------------------------

float4 VSFull(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? -3 : 1, 0.5, 1); }

// The curve through nine cells that the conditions are read by, for a map of their size.
float4 Curve(Texture2D<float4> map, float2 place)
{
    float2 cells = float2(512, 256), at = place * cells - 0.5, middle = floor(at + 0.5), t = at - middle;
    float2 before = 0.5 * (1.0 - t), after = 0.5 * (1.0 + t);
    float2 a = (middle + 0.5 - (0.5 - t) * (0.5 - t) / (1.0 - t)) / cells, b = (middle + 0.5 + (0.5 + t) * (0.5 + t) / (1.0 + t)) / cells;
    return (map.SampleLevel(Round, float2(a.x, a.y), 0) * before.x + map.SampleLevel(Round, float2(b.x, a.y), 0) * after.x) * before.y
         + (map.SampleLevel(Round, float2(a.x, b.y), 0) * before.x + map.SampleLevel(Round, float2(b.x, b.y), 0) * after.x) * after.y;
}

struct Floors { float4 a : SV_Target0; float4 b : SV_Target1; float4 c : SV_Target2; float4 d : SV_Target3; float4 high : SV_Target4; };

Floors PSFloor(float4 at : SV_Position)
{
    float2 m;
    float3 way = normalize(WayOf(at.xy, m));
    float flat = length(way.xz);
    float2 place = ConditionPlace(way);
    Condition air = ConditionAt(way);
    // (How high the even sheet stands over the base: CellRule.SheetTop works out the same.)
    float lid = max(air.Lid - air.Base, 0.02 * nestH.x) * 0.86, sheet = lerp(lid, max(lid, air.Deck * 0.88), air.Layered);
    float4 sum = SwellSum.SampleLevel(Smooth, float3(at.xy / passX.w, passY.x), 0);
    // (The line where the sheet closes goes round the swells, out where it is thick and in where it is thin: by the filling of the sky alone it was a straight cliff.)
    float swell = sum.x / max(sum.y, 0.35), closing = smoothstep(0.93, 0.995, air.Low + 0.035 * swell * saturate(8.0 * (1.0 - air.Low)));
    Floors o;
    // (Where the sheet is thicker it also hangs lower: a fifth of what it stands higher.)
    float rise1 = swell * min(0.16 * sheet, 260.0 * nestH.z) * lerp(1.0, 0.6, air.Layered);
    // (And it rises from its rim inwards, so that the lumps of the cells there stand out of it and its edge is no wall.)
    sheet *= lerp(0.55, 1.0, closing);
    o.a = float4(air.Base - nestH.y - 0.2 * rise1 * closing - min(sum.z, 0.04 * nestH.x), sheet + 1.2 * rise1, closing * (passX.z + nestT.w + 400.0 * nestH.z + 0.6 * sheet), max(smoothstep(0.86, 0.99, air.Low), air.Layered * smoothstep(0.5, 0.9, air.Low)));
    // The wind along the maps' own axes.
    float3 east = flat > 1e-6 ? float3(-way.z, 0.0, way.x) / flat : float3(0, 0, 1), north = cross(east, way), wind = east * air.Wind.x + north * air.Wind.y;
    o.b = float4(dot(wind, passE1.xyz), dot(wind, passN1.xyz), air.Freeze - air.Base, swell);
    // What is too far off or too small to be drawn cell by cell: an even share of cloud that hides as much of the sky on the whole.
    float4 even = Curve(MapEven, place);
    float far = length(way - passC1.xyz) * nestG.x, texel = passX.y * 2.0 / nestG.w;
    float2 drawn = 1.0 - smoothstep(passE.xy * 0.6, passE.xy, far), left = 1.0 - drawn * drawn;     // (they get narrower toward the end of their reach: CellRule.Shape)
    left = max(left, smoothstep(0.35, 0.8, texel / max(passE.zw, 1.0)));
    float fill = dot(even.xz, left), high = dot(even.xz * even.yw, left) / max(fill, 1e-4);
    // (Looked through from above it hides 1 - exp(-fill): so it is fill thick over its whole height, whatever that is.)
    o.c = float4(fill / max(high * nestX.x, 1e-3) * step(1e-3, fill), high, air.Steady * saturate(1.0 + 0.9 * swell), air.Drizzle * saturate(1.0 + 0.5 * swell));
    o.d = float4(air.Dry, air.Snow, Ground.SampleLevel(Round, place, 0).r * passS.w, air.Dust);
    // The high sheet's own share. (Laid down as thickness, so that what is added to it adds up.)
    float amount = -log(1.0 - min(air.High, 0.95));
    o.high = float4(amount, amount * air.HighBase * 0.001, amount * air.HighDeep * 0.001, 0.0);
    return o;
}

// The high sheet and the anvils as they are drawn: heads, fibres and veils (CloudVeil.hlsl). After the sums of a square are there.
float4 PSVeil(float4 at : SV_Position) : SV_Target
{
    float2 m, uv = at.xy / passX.w;
    float3 way = normalize(WayOf(at.xy, m));
    float4 sum = HighSum.SampleLevel(Smooth, float3(uv, 0.0), 0), flow = HighSum.SampleLevel(Smooth, float3(uv, 1.0), 0);
    float2 place = ConditionPlace(way);
    // (Where there is none its height and depth are still the weather's, so that what is read between two spots is right.)
    float4 high = ConditionHigh(place, 0.0);
    float known = saturate(sum.x * 100.0), share = 1.0 - exp(-sum.x), least = max(sum.x, 1e-4);
    float4 o = float4(0.0, lerp(high.y, sum.y / least * 1000.0, known), max(lerp(high.z, sum.z / least * 1000.0, known), 1.0), share);
    [branch] if (share < 0.004)
        return o;

    // How much of the ice there is an anvil's, and how near its tower: thicker there by far.
    float anvil = saturate(flow.z / least), near = flow.w / least;
    float thick = smoothstep(0.0, 1.0, share);
    [branch] if (nestH.w > 0.5)
    {
        // (The fibres' way is the wind's as it goes over as much of the sheet as can be seen from one place, a third of the planet's radius: four looks at a smaller copy of the wind, round the place. The wind at each spot
        // turns about calm points and round storms, and fibres drawn along that looked like iron filings round a magnet. Where even the wide wind has no way, or hardly blows, there are none: small heads stand there by themselves.)
        float4 winds = ConditionWinds(place, 0.0);
        float3 wind = 0.0;
        float blown = 0.0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float3 round1 = normalize(way + (passE1.xyz * (k < 2 ? 1.0 : -1.0) + passN1.xyz * (k == 0 || k == 3 ? 1.0 : -1.0)) * 0.14);
            float4 there = ConditionWinds(ConditionPlace(round1), 4.0);
            float3 goes = ConditionAlong(round1, there.xy + there.zw);
            wind += goes * 0.25;
            blown += length(goes) * 0.25;
        }

        wind -= way * dot(wind, way);
        float drawn = lerp(smoothstep(0.4, 0.8, length(wind) / max(blown, 0.01)) * smoothstep(1.0, 4.0, length(wind)), 1.0, anvil);
        float3 blows = passE1.xyz * flow.x + passN1.xyz * flow.y;
        float3 along = normalize(wind * (1.0 - anvil) / max(length(wind), 0.1) + blows / max(length(blows), 1e-4) * anvil + passE1.xyz * 1e-3);
        along = normalize(along - way * dot(along, way));
        float3 rel = way * (nestG.x + o.y);
        // (Ice and nothing but ice is blown along by the wind up there; what an anvil is made of goes with its tower.)
        float3 carried = lerp(wind, ConditionAlong(way, winds.xy), anvil);
        float one = edgeOne[3].x, two = edgeTwo[3].x, strong = edgeOne[3].y / 1.2, spot = passX.y * 2.0 / passX.w, filled = min(share, 0.985);
        float a = 0.0, b = 0.0;
        [branch] if (nestV.z < 0.999)
            a = VeilAt(rel - carried * nestV.x, along, drawn, way, filled, spot, one, two, nestF.z, strong, float3(0.13, 0.71, 0.47));
        [branch] if (nestV.z > 0.001)
            b = VeilAt(rel - carried * nestV.y, along, drawn, way, filled, spot, one, two, nestF.z, strong, float3(0.83, 0.29, 0.61));
        thick = lerp(a, b, nestV.z);
        // (By its tower an anvil is solid ice, with no gaps.)
        thick = lerp(thick, 1.0, saturate(near * near * 1.3));
    }

    o.x = thick * (1.0 + 3.0 * near * near);
    return o;
}

// ---- the blocks that can be passed over ------------------------------------------------------------------------------------

Texture2DArray<float4> SpanFrom : register(t63);

// 64 a side, for each block of eight texels: the greatest height that low cloud gets to with its edges, and the least that it begins at; the same two for the high sheet and the anvils (over the low ground, less nestH.y). -1e5 and 1e5: none.
float4 PSSpan(float4 at : SV_Position) : SV_Target
{
    float2 uv = at.xy / passX.w, step = 1.0 / nestG.w;
    float4 span = float4(-1e5, 1e5, -1e5, 1e5);
    [unroll] for (int j = 0; j < 4; j++)
        [unroll] for (int i = 0; i < 4; i++)
        {
            float2 spot = uv + (float2(i, j) * 2.0 - 3.0) * step;
            float4 tops = CloudSlices.GatherRed(Smooth, float3(spot, SliceFirst(passY.x) + SliceLayers(passY.x)));
            float4 ground = CloudFloor.SampleLevel(Smooth, float3(spot, passY.x * 4.0), 0), even = CloudFloor.SampleLevel(Smooth, float3(spot, passY.x * 4.0 + 2.0), 0);
            float t = max(max(tops.x, tops.y), max(tops.z, tops.w));
            if (ground.z > 1.0)
                t = max(t, ground.y);
            if (even.x > 0.0)
                t = max(t, even.y);
            if (t > 0.0)
                span.xy = float2(max(span.x, ground.x + t + nestT.w), min(span.y, ground.x - 0.25 * nestT.w));
            float4 high = CloudHigh.SampleLevel(Smooth, float3(spot, passY.x), 0);
            if (high.w > 0.004)
                span.zw = float2(max(span.z, high.y - nestH.y + high.z), min(span.w, high.y - nestH.y));
        }

    // Rain: where any of it that comes down over this block can have set out from, there is something to see all the way to the ground.
    // (What falls is left behind by the wind: it set out from further along the wind than it is now, the further the longer it has
    // fallen. Looked for on a square four times as wide, whose spots are a quarter of a block: eight looks along the way.)
    float2 m;
    float3 way = normalize(WayOf(at.xy, m));
    float wider = min(passY.x + 2.0, nestG.z), half1 = nestG.y * exp2(wider), wet = 0.0;
    float4 here = CloudFloor.SampleLevel(Smooth, float3(uv, passY.x * 4.0), 0), air = CloudFloor.SampleLevel(Smooth, float3(uv, passY.x * 4.0 + 1.0), 0), dry = CloudFloor.SampleLevel(Smooth, float3(uv, passY.x * 4.0 + 3.0), 0);
    float2 behind = air.xy * (max(here.x + nestH.y - dry.z, 0.0) * passS.z * lerp(1.0, 6.0, dry.y)), from = OnMap(way, wider);
    [unroll] for (int k = 0; k < 8; k++)
    {
        float2 spot = 0.5 + 0.5 * (from + behind * (k / 7.0)) / half1;
        float4 falls = CloudFloor.SampleLevel(Smooth, float3(spot, wider * 4.0 + 2.0), 0);
        wet = max(wet, max(CloudSlices.SampleLevel(Smooth, float3(spot, SliceFirst(wider) + SliceLayers(wider)), 0).w, max(falls.z, falls.w)));
    }

    if (wet > 0.004)
        span.xy = float2(max(span.x, here.x), -nestH.y - 300.0 * nestH.z);
    return span;
}

// A copy half as wide. And round: each block takes in its eight neighbours, so that from anywhere in a block a whole block's width can be crossed any way.
float4 SpanBoth(float4 a, float4 b) { return float4(max(a.x, b.x), min(a.y, b.y), max(a.z, b.z), min(a.w, b.w)); }

float4 PSSpanHalf(float4 at : SV_Position) : SV_Target
{
    int2 from = int2(at.xy) * 2;
    return SpanBoth(SpanBoth(SpanFrom.Load(int4(from, 0, 0)), SpanFrom.Load(int4(from + int2(1, 0), 0, 0))), SpanBoth(SpanFrom.Load(int4(from + int2(0, 1), 0, 0)), SpanFrom.Load(int4(from + int2(1, 1), 0, 0))));
}

float4 PSSpanRound(float4 at : SV_Position) : SV_Target
{
    int2 from = int2(at.xy), last = int2(passX.w, passX.w) - 1;
    float4 all = float4(-1e5, 1e5, -1e5, 1e5);
    [unroll] for (int j = -1; j <= 1; j++)
        [unroll] for (int i = -1; i <= 1; i++)
            all = SpanBoth(all, SpanFrom.Load(int4(clamp(from + int2(i, j), 0, last), 0, 0)));
    return all;
}
