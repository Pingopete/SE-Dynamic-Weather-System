// The rings rain makes in puddles (the setting "Puddle ripples", Ripples.cs). Nothing is simulated and no picture is read: the water is laid out in squares, each with one drop
// at a time that lands by chance, sends its ring out and is gone; three such layouts of different size, turned against each other, are added up. What comes of it is
// only how the water's face leans, so all that is mirrored in it, and the glint of every lamp, breaks up as it does in a real puddle.
//
// As many squares have a drop as it rains hard on that very piece of water: none under a roof. A ring finer than the picture can show is left out before it can shimmer; the
// lighting makes up for it by drawing the mirrored picture out a little instead (SurfaceSky.hlsli, WS_ShownSpread), for which the gloss carries the word.

#define WS_RIP_LAYERS 3
#define WS_RIP_GLOSS 0.0076     // what is taken off a puddle's gloss (0.96) in the rain. Two steps of the eight bits it is kept in; nothing else about the puddle hangs on them.

// Each look: three layouts. x: how wide a square is, metres; y: how long a ring lives, seconds; z: from crest to crest, metres; w: how steep it is at first.
static const float4 WS_RipLayers[9] =
{
    float4(0.095, 0.33, 0.016, 0.24), float4(0.131, 0.41, 0.018, 0.24), float4(0.170, 0.48, 0.021, 0.23),       // fine and even
    float4(0.400, 0.80, 0.035, 0.34), float4(0.245, 0.56, 0.027, 0.31), float4(0.165, 0.44, 0.022, 0.29),       // rings one can tell apart, with the splash each begins with
    float4(0.200, 0.44, 0.027, 0.38), float4(0.144, 0.37, 0.022, 0.36), float4(0.290, 0.56, 0.035, 0.40),       // strong, broken up
};
static const float4 WS_RipLooks[3] =        // x: how many crests a ring has; y: how strong the splash in its middle is; z: how much the water chops besides, in the heaviest rain; w: how many of the squares have a drop then
{
    float4(1.3, 0.0, 0.012, 1.0), float4(2.4, 1.0, 0.014, 0.95), float4(1.7, 0.5, 0.075, 1.0),
};

static const float2 WS_RipTurns[3] = { float2(0.8776, 0.4794), float2(-0.9709, 0.2394), float2(0.5542, -0.8324) };

uint WS_RipHash(int2 c, uint more)
{
    uint h = ((uint)c.x * 374761393u) ^ (((uint)c.y + more * 977u) * 668265263u);
    h = (h ^ (h >> 15)) * 1274126177u;
    return h ^ (h >> 16);
}

// Small waves that cross each other, five to twelve centimetres long, in water that is itself pushed about a little, so that no order is to be made out in them: which way it leans.
float2 WS_RipChop(float2 q, float clock)
{
    float2 slow = sin(q.yx * float2(14.3, 11.1) + clock * float2(2.3, -1.9)), quick = sin((q.yx + 0.03 * slow) * float2(-37.0, 43.0) + clock * float2(-3.1, 3.7));
    q += 0.040 * slow + 0.012 * quick;
    const float4 kx = float4(47.0, -52.0, 23.0, 96.0), ky = float4(31.0, 61.0, -88.0, 62.0);
    float4 up = cos(q.x * kx + q.y * ky + clock * float4(7.1, 8.3, 9.4, -10.9));
    return float2(dot(up, kx), dot(up, ky)) * (0.0085 + 0.0035 * (slow.x * quick.y + slow.y * quick.x));
}

// How the water leans at a place on it, along the two axes the place is given in. `q`: the place, metres; `clock`: seconds; `rain`: how hard it rains here, 0 to 1; `look`: 0 to 2;
// `seen`: the way the eye looks along the water, times how much of it a pixel covers that way, metres; `across`: and how much across that.
float2 WS_RippleLean(float2 q, float clock, float rain, uint look, float2 seen, float across)
{
    float4 how = WS_RipLooks[look];
    float drops = saturate(rain * 1.1) * how.w;
    float2 lean = 0.0;
    [loop] for (uint n = 0; n < WS_RIP_LAYERS; n++)
    {
        float4 l = WS_RipLayers[look * WS_RIP_LAYERS + n];
        // (Finer than a pixel both ways: nothing of it is to be seen.)
        [branch] if (l.x <= 0.0 || across * 2.0 > l.z)
            continue;
        // (Turned by some 2.4 of a round from one layout to the next, and every row shifted by its own amount, so that the squares are not to be made out.)
        float2 turn = WS_RipTurns[n];
        float2 p = float2(dot(q, turn), dot(q, float2(-turn.y, turn.x))) / l.x;
        float row = floor(p.y);
        p.x += frac(row * 0.6180340);
        int2 square = int2((int)floor(p.x), (int)row);
        float2 f = p - floor(p) - 0.5;
        uint own = WS_RipHash(square, n);
        float at = clock / l.y + (own & 1023u) * (1.0 / 1023.0), goes = floor(at), age = at - goes;
        uint now = (own + (uint)goes * 2654435769u) * 1274126177u;
        now ^= now >> 15;
        float3 any = float3(now & 1023u, (now >> 10) & 1023u, now >> 22) * (1.0 / 1023.0);
        [branch] if (any.z >= drops)
            continue;
        // (The ring comes out to 0.36 of the square, so that with the place it begins at it stays inside.)
        float2 from = (f - (any.xy - 0.5) * 0.24) * l.x;
        float far = length(from), front = age * 0.36 * l.x, k = 6.2831853 / l.z;
        float2 out2 = from / max(far, 1e-4);
        // Behind the front come the crests, and die out inwards; and all of it sinks as it goes.
        float back = (front - far) / (how.x * l.z), wave = saturate(1.0 - abs(back * 2.0 - 0.9));
        float left = (1.0 - age) * (1.0 - 0.4 * age), steep = l.w * left * wave * wave * (3.0 - 2.0 * wave) * sin((front - far) * k + 0.8);
        // The splash itself: for the first tenth of its life a hump with a hollow round it.
        float hump = far / (0.75 * l.z), born = saturate(1.0 - age * 8.0);
        steep += how.y * 0.9 * born * hump * exp(-hump * hump);
        // What the picture cannot show of it: a wave that runs along the way one looks is squeezed together, one that runs across is not.
        float covers = across + abs(dot(out2, seen));
        steep *= saturate(1.6 - 2.4 * covers / l.z);
        lean += out2 * steep;
    }

    [branch] if (how.z > 0.0)
    {
        const float wide = 0.050;
        float shows = saturate(1.5 - (across + length(seen)) / (0.9 * wide));
        [branch] if (shows > 0.0)
            lean += WS_RipChop(q, clock) * (how.z * rain * shows);
    }

    return lean;
}

#ifdef WS_OVERLAY_HLSLI
// On a puddle's pixel (WS_Apply): leans the water's face, and takes from its gloss the word that it rains here. The rings are fixed to the grid the water stands on, or to the ground.
void WS_RainRings(float3 camRel, float3 up, bool terrain, float puddle, float open, inout float3 normal, inout float gloss)
{
    float rain = saturate(ws_ripples.y) * open;
    gloss -= WS_RIP_GLOSS * saturate(rain * 8.0) * smoothstep(0.5, 0.9, puddle);
    float far = length(camRel), across = far * 2.0 / (frame_.Environment.projection_matrix._22 * frame_.Screen.resolution.y);
    [branch] if (across > 0.02)
        return;
    float3 at, ax, ay, az;
    int which;
    WS_RainFrame(camRel, terrain, at, ax, ay, az, which);
    float3 s = normalize(cross(up, abs(dot(up, ax)) < 0.7 ? ax : az)), t = cross(up, s);
    // (On a deck that lies along the grid's own axes, by those: by "up", all rings slid over the deck whenever a ship hovering in the rain swayed, by as much as the place is high in the grid.)
    float3 along = abs(float3(dot(up, ax), dot(up, ay), dot(up, az)));
    [flatten] if (!terrain && max(along.x, max(along.y, along.z)) > 0.99)
    {
        s = along.x > 0.9 ? ay : ax;
        t = along.z > 0.9 ? ay : az;
    }
    float2 q = float2(dot(at, float3(dot(s, ax), dot(s, ay), dot(s, az))), dot(at, float3(dot(t, ax), dot(t, ay), dot(t, az))));
    float2 seen = float2(dot(camRel, s), dot(camRel, t)) / max(abs(dot(camRel, up)), 0.02 * far);
    float2 lean = WS_RippleLean(q, ws_ripples.z, rain, min((uint)(ws_ripples.w + 0.5), 2u), seen * across, across);
    normal = normalize(normal - (s * lean.x + t * lean.y) * (ws_ripples.x * puddle));
}
#endif
