// The rings rain makes in puddles (the setting "Puddle ripples", Ripples.cs). Nothing is simulated and no picture is read: the water is laid out in squares, each with one drop
// at a time that lands by chance, sends its ring out and is gone; three or four such layouts of different size, turned against each other, are added up. What comes of it is
// only how the water's face leans, so all that is mirrored in it, and the glint of every lamp, breaks up as it does in a real puddle.
//
// As many squares have a drop as it rains hard on that very piece of water: none under a roof. A ring finer than the picture can show is left out before it can shimmer; the
// lighting makes up for it by drawing the mirrored picture out a little instead (SurfaceSky.hlsli, WS_ShownSpread), for which the gloss carries the word.

#define WS_RIP_LAYERS 4
#define WS_RIP_GLOSS 0.0076     // what is taken off a puddle's gloss (0.96) in the rain. Two steps of the eight bits it is kept in; nothing else about the puddle hangs on them.

// Each look: four layouts. x: how wide a square is, metres; y: how long a ring lives, seconds; z: from crest to crest, metres; w: how steep it is at first.
static const float4 WS_RipLayers[12] =
{
    float4(0.110, 0.36, 0.016, 0.24), float4(0.147, 0.43, 0.018, 0.24), float4(0.190, 0.50, 0.021, 0.22), float4(0.083, 0.30, 0.014, 0.22),       // fine and even
    float4(0.430, 0.80, 0.034, 0.34), float4(0.250, 0.56, 0.026, 0.30), float4(0.560, 0.98, 0.040, 0.34), float4(0.170, 0.44, 0.022, 0.28),       // rings one can tell apart, with the splash each begins with
    float4(0.230, 0.46, 0.028, 0.38), float4(0.160, 0.38, 0.023, 0.36), float4(0.330, 0.58, 0.036, 0.40), float4(0.120, 0.33, 0.019, 0.32),       // strong, broken up
};
static const float4 WS_RipLooks[3] =        // x: how many crests a ring has; y: how strong the splash in its middle is; z: how much the water chops besides, in the heaviest rain; w: how many of the squares have a drop then
{
    float4(1.3, 0.0, 0.025, 1.0), float4(2.4, 1.0, 0.030, 0.95), float4(1.7, 0.5, 0.085, 1.0),
};

static const float2 WS_RipTurns[4] = { float2(0.8776, 0.4794), float2(-0.9709, 0.2394), float2(0.5542, -0.8324), float2(0.1536, 0.9881) };

uint WS_RipHash(int2 c, uint more)
{
    uint h = (uint)c.x * 374761393u + (uint)c.y * 668265263u + more * 2246822519u;
    h = (h ^ (h >> 13)) * 1274126177u;
    h ^= h >> 16;
    h *= 2654435769u;
    return h ^ (h >> 15);
}

float3 WS_RipThree(uint h) { return float3(h & 1023u, (h >> 10) & 1023u, h >> 21 & 1023u) * (1.0 / 1023.0); }

// Small waves with no order in them: which way the water leans by a pattern of chance that shifts through itself. (Its own slope, worked out with it.)
float2 WS_RipChop(float2 p, uint salt)
{
    float2 i = floor(p), f = p - i, u = f * f * (3.0 - 2.0 * f), du = 6.0 * f * (1.0 - f);
    int2 c = (int2)i;
    const float to = 1.0 / 65535.0;
    float a = (WS_RipHash(c, salt) & 65535u) * to, b = (WS_RipHash(c + int2(1, 0), salt) & 65535u) * to, d = (WS_RipHash(c + int2(0, 1), salt) & 65535u) * to, e = (WS_RipHash(c + int2(1, 1), salt) & 65535u) * to;
    return float2(lerp(b - a, e - d, u.y) * du.x, lerp(d - a, e - b, u.x) * du.y);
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
        p.x += (WS_RipHash(int2((int)row, 17), n) & 1023u) * (1.0 / 1023.0);
        int2 square = int2((int)floor(p.x), (int)row);
        float2 f = p - floor(p) - 0.5;
        float at = clock / l.y + (WS_RipHash(square, n + 32u) & 1023u) * (1.0 / 1023.0), goes = floor(at), age = at - goes;
        float3 any = WS_RipThree(WS_RipHash(square, n + 64u + 8u * (uint)goes));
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
        const float wide = 0.055;
        float shows = saturate(1.5 - (across + length(seen)) / (0.9 * wide));
        [branch] if (shows > 0.0)
            lean += (WS_RipChop(q / wide + float2(clock * 1.9, clock * 1.1), 5u) + WS_RipChop(q.yx / wide * 1.27 - float2(clock * 1.5, clock * -2.1), 9u).yx) * (how.z * rain * shows);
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
    float2 q = float2(dot(at, float3(dot(s, ax), dot(s, ay), dot(s, az))), dot(at, float3(dot(t, ax), dot(t, ay), dot(t, az))));
    float2 seen = float2(dot(camRel, s), dot(camRel, t)) / max(abs(dot(camRel, up)), 0.02 * far);
    float2 lean = WS_RippleLean(q, ws_ripples.z, rain, min((uint)(ws_ripples.w + 0.5), 2u), seen * across, across);
    normal = normalize(normal - (s * lean.x + t * lean.y) * (ws_ripples.x * puddle));
}
#endif
