// The new drawing of the cloud: laying the two halves together (near-far-plan.md 2.3, 2.4 and pass 14). Owner: the joiner (the whole).
// Put into the near rays' text (Sky.NearText) after Shaders/CloudDraw.hlsl and before Shaders/CloudDrawNear.hlsl, through the sky's //@ lines.
//
//   PSCutFill   the cut's lattice made whole: what the map's leaves added up into DrawCutSum, divided by its weight; where they lack weight,
//               a cut that gives everything to the near rays (ripe 0); ripe comes in over two corners from where it lacks
//   LayFar      at one pixel: the map's far picture laid behind the near rays' cloud, as part 3 3.1 has it; called by OneTake (CloudDrawNear.hlsl)
//
// (In this first whole there is no PSLayNew of its own: the near rays' PSDraw, with OneTake calling LayFar, is the pass over the world.
// It ends in PSDraw's own tail, so the rain, the air and the drops are laid as they always were.)

Texture2D<float4> FarLight : register(t68);         // the map's far picture: light (amounts already through WalkTint) and hides, both times hides; added up by leaf weight
Texture2D<float4> FarDistance : register(t69);      // hides x first, hides x middle, km from the camera now; what share its own photograph has of what the near rays have twice (MapTwice) x weight, weight
Texture2D<float4> DrawCutSum : register(t79);       // (PSCutFill alone) the leaves as the map added them up into the lattice
Texture2D<float4> DrawCutMost : register(t80);      // (PSCutFill alone) the nearest beginning of them, 1000/S3 and 1000/S1, and the furthest, less than nothing

float OneUpTo(float begins, float middle, float hides, float z);        // (CloudDrawNear.hlsl)

// ---- the cut, made whole ----

float4 DrawCutOne(int2 at)
{
    // (The last corner of each row and column lies at or past the window's edge, where the map's Cut pass lays no leaf: its pixel's middle is
    // outside the viewport. It takes the cut of the corner inside it. Read as it was, it gave no weight, so everything to the near rays, and
    // the least of 3 x 3 spread that a corner further in: a frame 16 to 32 pixels wide round the right and bottom edges, the joiner's, 16 December.)
    at = clamp(at, int2(0, 0), int2(drawGrid.xy) - 2);
    float4 s = DrawCutSum.Load(int3(at, 0));
    float lack = saturate(1.0 - s.w);
    // (Weight a little over one where two leaves overlap at a border: taken as it is. What lacks is given to the near rays.)
    float w = max(s.w, 1.0);
    // (Ripe only where leaves that have something to show cover all of it: near the rim of the ball two kinds of leaf share a pixel, and one of them alone is half a cloud.)
    return float4((s.xy + lack * 2.2) / w, lack > 0.01 ? 0.0 : saturate(s.z / w), 1.0);
}

struct CutFilled { float4 cut : SV_Target0; float2 nearest : SV_Target1; };

CutFilled PSCutFill(VOut i)
{
    int2 at = int2(i.pos.xy);
    float4 c = DrawCutOne(at);
    // Ripe is nought at a corner that has one not ripe right beside it, half with one two corners off, and whole further in: so wherever the near rays begin to
    // leave anything to the map, between two corners too, the map has a photograph laid and a cut of its own, and the change goes over 32 pixels.
    float ripe = 1.0;
    // Two photographs side by side may have been taken at different speeds, and so begin at different distances; and one that comes in over another may, too. The line between
    // them is as sharp as a pixel and the cut is not, and the near rays can stop at one distance only. So round such a border they go as far as the furthest of them, and tell how much of that
    // a photograph with the nearest beginning has as well (NearGives): as much is taken back from the map at each pixel by where its own photograph begins (LayFar).
    // (Until the night of 16 December it was only seen to that both together hid no more than everything: right for thick cloud, but thin cloud was there twice, and after every change of the
    // camera's speed the sky stood full of outlined blocks, the owner's `blocks or cubes loading in and out`.)
    float4 most = float4(0.0, 0.0, -2000.0, -2000.0);
    [unroll] for (int n = 0; n < 25; n++)
    {
        int2 off = int2(n % 5, n / 5) - 2;
        float far = max(abs(off.x), abs(off.y));
        float4 other = DrawCutOne(at + off);
        ripe = min(ripe, max(other.z, saturate(0.5 * far - 0.5)));
        [flatten] if (far < 1.5)
            most = max(most, DrawCutMost.Load(int3(clamp(at + off, int2(0, 0), int2(drawGrid.xy) - 2), 0)));
    }
    CutFilled o;
    bool some = most.x > 0.0;
    float2 nearest = some ? most.xy : c.xy, furthest = some ? -most.zw : c.xy;
    // (Not where it only changes as it does from one line to the next: from a twentieth apart, whole at a seventh.)
    float apart = saturate((nearest.x / max(furthest.x, 1e-6) - 1.05) / 0.1);
    o.cut = float4(lerp(c.xy, furthest, apart), smoothstep(0.0, 1.0, ripe), 1.0);
    o.nearest = lerp(c.xy, nearest, apart);
    return o;
}

// ---- the far picture behind the near one ----

// The share of the air on this line that lies in front of distance t (from the air grid; 0.5 where there is none).
float DrawAirShare(float2 uv, float3 dir, float t)
{
    [branch] if (airGrid.y < 0.5)
        return 0.5;
    float2 airs = Meets(dir, AirTop());
    [branch] if (!(airs.y >= airs.x && airs.y > 0.0))
        return 0.5;
    float begin = max(airs.x, 0.0), span = max(airs.y - begin, 1.0);
    float2 ball = Meets(dir, ground.x);
    float end = min(ball.y >= ball.x && ball.x > 0.0 ? ball.x : 1e9, airs.y);
    float3 upTo = AirLight.SampleLevel(Smooth, float3(AirPlace(uv, t), (max(sqrt(saturate((t - begin) / span)) * airGrid.z, 1.0) - 0.5) / airGrid.z), 0).rgb;
    float3 whole = AirLight.SampleLevel(Smooth, float3(AirPlace(uv, end), (max(sqrt(saturate((end - begin) / span)) * airGrid.z, 1.0) - 0.5) / airGrid.z), 0).rgb;
    float3 weigh = float3(0.3, 0.5, 0.2);
    return saturate(dot(upTo, weigh) / max(dot(whole, weigh), 1e-9));
}

// The glare and the visible sky must agree on the far cloud left
// after the two surveys overlap, including during a handover.
float FarOpacity(float opacity, float4 past, float nearer)
{
    float share = saturate(lerp(past.x, past.y, nearer));
    return max(min(opacity, 1.0) * share - past.z * nearer, 0.0);
}

// `cloud`: the near rays' cloud at this pixel, in front of what is solid there (light, hides); `share`: the share of the air in front of it;
// `cloudAt`: how far off its middle is (m); `past`: how much of the far cloud shows here, as the near rays round about found it (what their near
// cloud leaves to see where the map begins, times ripe: x where the furthest of the photographs round about begins, y where the nearest does; z what the
// near rays kept between those two, and w how bright that is: picture E). The far cloud is ADDED to the near one by that much, not laid under it: the two
// are shares of one cloud (NearGives, CloudDrawNear.hlsl). What is solid in front of it cuts it.
// (Until the evening of 16 December it was laid under with 1 - pow(1 - far.a, ripe): where the far cloud hid everything and ripe was nought, pow(0, 0) is no
// number, and the pixel had no cloud at all: the holes along the belt and the dashed lines round every leaf that was not ripe, loose ends 108 and 109.)
void LayFar(float2 pos, float2 uv, float3 dir, float solid, float4 past, inout float4 cloud, inout float share, inout float cloudAt)
{
    [branch] if (cutUse.z < 0.5)
        return;
    int3 px = int3(pos, 0);
    float4 far = FarLight.Load(px);
    // (DEBUG, the joiner: drawShow 2 says why: red, no far cloud here; green, all of it behind something solid; blue, laid; white, not finite.)
    [branch] if (cutUse.w > 1.5 && cutUse.w < 2.5)
    {
        // (Changed the night of 16 December: red, what share of what the near rays have twice this pixel's photograph has; green, how much they have twice; blue, how much of the far cloud shows.)
        float4 tells = FarDistance.Load(px);
        cloud = float4(tells.z / max(tells.w, 1e-4), past.z, past.y, 1.0);
        return;
    }
    // (DEBUG, the joiner: drawShow 3, the far cloud's own colour, as if it hid everything, and red where there is none.)
    [branch] if (cutUse.w > 2.5 && cutUse.w < 3.5)
    {
        cloud = far.a <= 0.002 ? float4(0.05, 0, 0, 1) : float4(far.rgb / far.a, 1.0);
        return;
    }
    [branch] if (far.a <= 0.002 || any(!isfinite(far)) || !(max(past.x, past.y) > 0.0005))
        return;
    float4 told = FarDistance.Load(px);
    float2 at = told.xy * 1000.0 / far.a;      // first, middle (m)
    // Near a border of photographs that begin at different distances the near rays have some of what this pixel's has: so much is taken back.
    float nearer = saturate(told.z / max(told.w, 1e-4));
    float4 f = float4(far.rgb * (min(far.a, 1.0) / far.a), min(far.a, 1.0)) * saturate(lerp(past.x, past.y, nearer));
    // (Its own light, and not a share of this pixel's: where bright ice stands before a dark deck it is the ice that both have, and taken back in the colour of the two together it left bright strips.)
    float wasLit = dot(f.rgb, float3(0.3, 0.5, 0.2)), leaves = FarOpacity(far.a, past, nearer), colourOf = wasLit / max(f.a, 1e-4);
    f = float4(f.rgb * (clamp(wasLit - past.w * nearer, 0.3 * colourOf * leaves, 2.0 * colourOf * leaves) / max(wasLit, 1e-6)), leaves);
    [branch] if (solid < 1e8)
        f *= at.x < solid ? OneUpTo(at.x, max(at.y, at.x), min(far.a, 1.0), solid) : 0.0;
    // (The two shares never add up to more than one cloud.)
    f *= saturate((1.0 - cloud.a) / max(f.a, 1e-4));
    [branch] if (f.a <= 0.0005)
        return;
    float nearW = cloud.a, farW = f.a;
    share = (share * nearW + DrawAirShare(uv, dir, at.y) * farW) / max(nearW + farW, 1e-6);
    cloudAt = (cloudAt * nearW + at.y * farW) / max(nearW + farW, 1e-6);
    // (drawShow 1: the near rays' part blue and the map's orange, each as bright as it is.)
    [branch] if (cutUse.w > 0.5 && cutUse.w < 1.5)
    {
        float nearLit = dot(cloud.rgb, float3(0.3, 0.5, 0.2)), farLit = dot(f.rgb, float3(0.3, 0.5, 0.2));
        cloud.rgb = nearLit * float3(0.25, 0.45, 1.0);
        f.rgb = farLit * float3(1.0, 0.55, 0.15);
    }
    cloud = float4(cloud.rgb + f.rgb, min(cloud.a + f.a, 1.0));
}
