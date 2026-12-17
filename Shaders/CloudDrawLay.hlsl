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
Texture2D<float2> FarDistance : register(t69);      // hides x first, hides x middle, km from the camera now
Texture2D<float4> DrawCutSum : register(t79);       // (PSCutFill alone) the leaves as the map added them up into the lattice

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

float4 PSCutFill(VOut i) : SV_Target0
{
    int2 at = int2(i.pos.xy);
    float4 c = DrawCutOne(at);
    // Ripe is nought at a corner that has one not ripe right beside it, half with one two corners off, and whole further in: so wherever the near rays begin to
    // leave anything to the map, between two corners too, the map has a photograph laid and a cut of its own, and the change goes over 32 pixels.
    float ripe = 1.0;
    // Two photographs side by side may have been taken at different speeds, and so begin at different distances. The line between them is as sharp as a pixel and the cut is
    // not: over the 16 pixels between two corners the near rays left out what the map did not have yet, and along the border stood a row of dark dashes (loose ends 109).
    // So round such a border the near rays go as far as the further of the two, and what the map brings besides is taken back where both have the same cloud (LayFar).
    float2 furthest = c.xy;
    [unroll] for (int n = 0; n < 25; n++)
    {
        int2 off = int2(n % 5, n / 5) - 2;
        float far = max(abs(off.x), abs(off.y));
        float4 other = DrawCutOne(at + off);
        ripe = min(ripe, max(other.z, saturate(0.5 * far - 0.5)));
        [flatten] if (far < 1.5)
            furthest = min(furthest, other.xy);
    }
    // (Not where it only changes as it does from one line to the next: from a tenth apart, whole at a quarter.)
    c.xy = lerp(c.xy, furthest, saturate((c.xy / max(furthest, 1e-6) - 1.1) / 0.15));
    return float4(c.xy, smoothstep(0.0, 1.0, ripe), 1.0);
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
    float3 upTo = AirLight.SampleLevel(Smooth, float3(uv, (max(sqrt(saturate((t - begin) / span)) * airGrid.z, 1.0) - 0.5) / airGrid.z), 0).rgb;
    float3 whole = AirLight.SampleLevel(Smooth, float3(uv, (max(sqrt(saturate((end - begin) / span)) * airGrid.z, 1.0) - 0.5) / airGrid.z), 0).rgb;
    float3 weigh = float3(0.3, 0.5, 0.2);
    return saturate(dot(upTo, weigh) / max(dot(whole, weigh), 1e-9));
}

// `cloud`: the near rays' cloud at this pixel, in front of what is solid there (light, hides); `share`: the share of the air in front of it;
// `cloudAt`: how far off its middle is (m); `past`: how much of the far cloud shows here, as the near rays round about found it (what their near
// cloud leaves to see where the map begins, times ripe: picture E). The far cloud is ADDED to the near one by that much, not laid under it: the two
// are shares of one cloud (NearGives, CloudDrawNear.hlsl). What is solid in front of it cuts it.
// (Until the evening of 16 December it was laid under with 1 - pow(1 - far.a, ripe): where the far cloud hid everything and ripe was nought, pow(0, 0) is no
// number, and the pixel had no cloud at all: the holes along the belt and the dashed lines round every leaf that was not ripe, loose ends 108 and 109.)
void LayFar(float2 pos, float2 uv, float3 dir, float solid, float past, inout float4 cloud, inout float share, inout float cloudAt)
{
    [branch] if (cutUse.z < 0.5)
        return;
    int3 px = int3(pos, 0);
    float4 far = FarLight.Load(px);
    // (DEBUG, the joiner: drawShow 2 says why: red, no far cloud here; green, all of it behind something solid; blue, laid; white, not finite.)
    [branch] if (cutUse.w > 1.5 && cutUse.w < 2.5)
    {
        // (R: ripe; G: the share in front of something solid (1: nothing solid); B: far.a. All 0 where not finite.)
        float2 dd = FarDistance.Load(px) * 1000.0 / max(far.a, 1e-6);
        float upTo = solid < 1e8 ? (dd.x < solid ? OneUpTo(dd.x, max(dd.y, dd.x), far.a, solid) : 0.0) : 1.0;
        cloud = any(!isfinite(far)) ? 0.0 : float4(saturate(dd.x / min(solid, 2e5)), saturate(dd.y / min(solid, 2e5)), upTo, 1.0);
        return;
    }
    // (DEBUG, the joiner: drawShow 3, the far cloud's own colour, as if it hid everything, and red where there is none.)
    [branch] if (cutUse.w > 2.5 && cutUse.w < 3.5)
    {
        cloud = far.a <= 0.002 ? float4(0.05, 0, 0, 1) : float4(far.rgb / far.a, 1.0);
        return;
    }
    [branch] if (far.a <= 0.002 || any(!isfinite(far)) || !(past > 0.0005))
        return;
    float2 at = FarDistance.Load(px) * 1000.0 / far.a;      // first, middle (m)
    float4 f = float4(far.rgb * (min(far.a, 1.0) / far.a), min(far.a, 1.0)) * saturate(past);
    [branch] if (solid < 1e8)
        f *= at.x < solid ? OneUpTo(at.x, max(at.y, at.x), min(far.a, 1.0), solid) : 0.0;
    // (The two shares never add up to more than one cloud: near a border of two photographs both may have the same piece, PSCutFill.)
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
