// Planets and moons in the sky, as lights of their own.
//
// The game lights what its sun does not reach by a small picture of everything round the camera. Of a planet in the sky that picture has only the thin shell of
// its air (and of one planet, the nearest): its ground and its cloud are drawn nowhere in it. So on a moon under a great orange planet only a little of that light
// came back from rock and steel, and where the plugin hands the game a sky of its own, none. Here the planets and moons are put into that sky as they are
// seen: each a ball of its own colour, lit by the sun from where the sun is, so a full one lights the night and a new one does not; behind the ground that the
// camera stands on they are hidden. What it sends falls on every surface by the way it faces (PSGather), and shiny ones show it where they mirror it
// (WS_PlanetSeen in the game's lighting). Set by LightBodies.cs.
cbuffer LightBodiesNow : register(b13)
{
    float4 bodyAt[4];       // xyz: the body's middle from where the sky is looked at from (metres), w: its radius. Nearest first. A radius of nought: none
    float4 bodyHue[4];      // rgb: how much of each colour it throws back, w free
    float4 bodyGround;      // the ground that the camera stands on, where it is a body without air: its middle and its radius
    float4 bodyMore;        // x: how strong their light is, y: how much of the planet's own sky there is here (none on a body without air), z: 1 this is in use, w free
};

// The light from the bodies from one way: rgb, with a white sheet in the sun at sunGives, and nought where there is none.
float3 BodiesSeen(float3 dir)
{
    [branch] if (bodyGround.w > 0.0)
    {
        // (Below the edge of the ground that is stood on there is only ground.)
        float b = dot(dir, bodyGround.xyz), k = dot(bodyGround.xyz, bodyGround.xyz) - bodyGround.w * bodyGround.w;
        if (b > 0.0 && b * b > k)
            return 0.0;
    }

    // (How wide one point of the picture is, along a side: a body is smoothed over so much at its edge, and one smaller than that is as much dimmer as it fills less of it.)
    const float point_ = 6.2831853 / 128.0;
    [loop] for (int n = 0; n < 4; n++)
    {
        float far2 = dot(bodyAt[n].xyz, bodyAt[n].xyz), far1 = sqrt(far2), wide = bodyAt[n].w;
        if (wide <= 0.0)
            break;
        float3 way = bodyAt[n].xyz / far1;
        float half_ = asin(min(wide / far1, 0.9999)), taken = max(half_, point_ * 0.75);
        float off = acos(clamp(dot(dir, way), -1.0, 1.0)), there = saturate((taken - off) / point_ + 0.5);
        if (there <= 0.0)
            continue;
        there *= (half_ * half_) / (taken * taken);

        // Which way its ground faces where this look meets it.
        float s = min(sin(min(off * half_ / taken, 1.5)) * far1 / wide, 0.999);
        float3 side = dir - way * dot(dir, way);
        float3 out_ = normalize(side / max(length(side), 1e-6) * s - way * sqrt(1.0 - s * s));
        // (Ball's edge against the line of sight: near enough for a body seen from well outside it.)
        float lit = max(dot(out_, sun.xyz), 0.0);
        return bodyHue[n].rgb * sunGives.rgb * (lit * there * bodyMore.x);
    }

    return 0.0;
}
