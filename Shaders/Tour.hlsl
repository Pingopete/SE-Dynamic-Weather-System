// Asks the maps of the new cloud's shape what they hold, outside the game (Tour.cs): along one line of sight, and over a whole
// view, where the map of what can be passed over says clear and the shape itself says cloud. A hole in a cloud with straight
// edges is that map's fault, and this finds it without a picture.
#include "Conditions.hlsl"
#include "CloudShape.hlsl"

cbuffer TourPass : register(b7)
{
    float4 tourFrom;        // xyz: the camera from the planet's middle, metres; w: pixels across
    float4 tourForward;     // w: pixels down
    float4 tourRight;       // long as half the view is wide, one metre in front; w: metres a step
    float4 tourUp;          // the same upwards; w: how far to look, metres
};

float4 VSTour(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? -3 : 1, 0.5, 1); }

struct Line { float4 a : SV_Target0; float4 b : SV_Target1; float4 c : SV_Target2; float4 d : SV_Target3; float4 e : SV_Target4; float4 f : SV_Target5; };

// One row: the middle line of the view, a step to each pixel.
Line PSLine(float4 at : SV_Position)
{
    float t = tourRight.w * at.x;
    float3 dir = normalize(tourForward.xyz), p = tourFrom.xyz + dir * t;
    Spot s = SpotOf(p);
    Line o = (Line)0;
    if (!s.on)
        return o;
    Place a = PlaceAt(s, true);
    float2 uv = 0.5 + 0.5 * s.m / s.half;
    // (The cells alone, without the even sheet.)
    float k = SliceOf(a.z, nestE[(uint)s.level].w, s.level), layer = min(floor(k / 3.0), SliceLayers(s.level) - 1.0), f = k - layer * 3.0;
    float4 four = CloudSlices.SampleLevel(Smooth, float3(uv, SliceFirst(s.level) + layer), 0);
    float3 g = f - float3(1, 2, 3);
    float cells = dot(four, float4(-g.x * g.y * g.z / 6.0, f * g.y * g.z * 0.5, -f * g.x * g.z * 0.5, f * g.x * g.y / 6.0));
    o.a = float4(t, s.height, a.z, a.inside);
    o.b = a.floor0;
    o.c = a.what;
    o.d = CloudSpan.SampleLevel(Exact, float3(uv, s.level), 0) + nestH.y;
    o.e = float4(s.level + s.blend, cells, nestE[(uint)s.level].w, dot(dir, s.w));
    o.f = CloudSpan.SampleLevel(Exact, float3(uv, s.level), 2) + nestH.y;
    return o;
}

// The whole view: x how far off the first cloud is by looking everywhere, metres (1e9: none); y the first place that the map of what can be passed over says is clear and that is in cloud (1e9: none); z how deep in cloud the deepest such place
// is, metres; w which square and which copy of that map said so (the square, a tenth of the copy that is read next, a hundredth of the copy that was asked for).
float4 PSHoles(float4 at : SV_Position) : SV_Target
{
    float2 m = float2(at.x / tourFrom.w * 2.0 - 1.0, 1.0 - at.y / tourForward.w * 2.0);
    float3 dir = normalize(tourForward.xyz + tourRight.xyz * m.x + tourUp.xyz * m.y);
    float t = 0.0, first = 1e9, hole = 1e9, deepest = 0.0, size = 2.0, clearTo = 0.0, by = -1.0, last = -1.0, step1 = tourRight.w;
    [loop] for (int k = 0; k < 4096 && t < tourUp.w; k++)
    {
        float3 p = tourFrom.xyz + dir * t;
        float within;
        if (t >= clearTo)
        {
            float was = size, clear = ClearAhead(p, dir, 0, size, within);
            if (!MayLow && clear > 1.0)
            {
                clearTo = t + clear;
                last = SpotOf(p).level + 0.1 * size + 0.01 * was;
            }
        }

        Spot s = SpotOf(p);
        if (s.on)
        {
            Place a = PlaceAt(s, false);
            float d = min(a.inside, a.z);
            if (d > 0.0)
            {
                first = min(first, t);
                if (t < clearTo - 1.0)
                {
                    if (hole > 1e8)
                        by = last;
                    if (d > deepest)
                        deepest = d;
                    hole = min(hole, t);
                }
            }

            // (Far from any cloud the maps know of, on faster.)
            t += a.inside < -0.9 * MarginOf(s.half) && d < 0.0 ? 2.0 * step1 : step1;
        }
        else
            t += 10.0 * step1;
    }

    return float4(first, hole, deepest, by);
}
