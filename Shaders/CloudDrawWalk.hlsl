// The walk of the near rays: one thread for each line of the list (CloudDrawNear.cs gives it out with DispatchIndirect). Each line is today's walk
// (WalkLine in Sky.cs, which reads CloudWalk.hlsl), from and to where the list says, and writes its answers at its corner of the pictures of
// CloudDrawNear.hlsl. Sky.cs puts this file after WalkLine where NEAR_RAYS is defined.

// ---- the walk, along the lines of the list ----

struct OneAnswers { float4 a : SV_Target0; float4 b : SV_Target1; float4 c : SV_Target2; float4 d : SV_Target3; float4 e : SV_Target4; float4 f : SV_Target5; };

OneAnswers OneAsked(uint2 ask, uint2 corner)
{
    OneAnswers r;
    VOut i;
    // (The walk's chance numbers go by the place on the screen. Nothing is built up here that would even them out, so every line has the same.)
    i.pos = float4(32.5, 32.5, 0.0, 1.0);
    i.uv = (corner * oneGrid.z - oneGrid.xy) * oneSize.zw;
    OneFrom = f16tof32(ask.y & 65535) * 8.0;
    OneTo = f16tof32(ask.y >> 16) * 8.0;
    OneReach = oneGrid.z * oneRule.w;
    Walked o = WalkLine(i);
    bool some = o.far.a > 2.25;
    float4 whole = some ? o.colour : 0.0;
    float share = some ? o.air.a : 0.5, counts = some ? o.behind.a : 0.0;
    OneBody.a = some ? min(OneBody.a, whole.a) : 0.0;
    float rest = whole.a - OneBody.a;

    // How bright it is on the screen, with its own air before it: in front of nothing, and in front of something bright. (What the world is like there is not known here; what differs before neither of the two differs before no world.)
    float stretch;
    float3 dir = Line(i.uv, stretch), light = 0.0, shows = 1.0, struck = 0.0;
    float2 airs = Meets(dir, AirTop()), ball = Meets(dir, ground.x);
    if (airs.y >= airs.x && airs.y > 0.0)
        AirTo(i.uv, max(airs.x, 0.0), airs.y - max(airs.x, 0.0), ball.y >= ball.x && ball.x > 0.0 ? min(ball.x, airs.y) : airs.y, light, shows, struck);
    float through = 1.0 - whole.a, lit = dot(whole.rgb + light * (share + (1.0 - share) * through), OneWeigh) * oneLight.x;
    float2 shown = float2(OneShown(lit), OneShown(lit + through * oneLight.y));
    float off = 1000.0;
    [branch] if (oneGrid.w > 0.5)
    {
        float2 told = OneD.SampleLevel(Smooth, (corner * (oneGrid.z / oneGrid.w) + 0.5) / oneMany.zw, 0).ba;
        off = max(abs(told.x - shown.x), abs(told.y - shown.y));
    }

    r.a = whole;
    r.b = float4(float2(OneFirstAt, OneMid) * OneBody.a, float2(OneSecondAt, OneRest) * rest);
    r.c = OneBody.a > 0.0 ? OneBody : 0.0;
    r.d = float4(share * counts, counts, shown);
    r.e = float4(o.flash.rgb, (whole.a > 0.99 ? -1000.0 : 1000.0) / max(OneNearTo, 1.0));
    r.f = float4(OneFaceAt > 0.0 ? 1000.0 / OneFaceAt : 0.0, min(OneNearBy / oneRule.w, 1000.0), OneNearFrom > 0.0 ? 1000.0 / max(OneNearFrom, 1.0) : 0.0, off);
    return r;
}

[numthreads(64, 1, 1)]
void CSNear(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= OneArgs.Load(12))
        return;
    uint2 ask = OneList[id.x], corner = uint2(ask.x & 65535, ask.x >> 16);
    OneAnswers r = OneAsked(ask, corner);
    OneToA[corner] = r.a;
    OneToB[corner] = r.b;
    OneToC[corner] = r.c;
    OneToD[corner] = r.d;
    OneToE[corner] = r.e;
    OneToF[corner] = r.f;
}
