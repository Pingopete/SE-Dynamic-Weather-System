// Light in lying snow: put into the game's lighting by LightFew.LightingText, only into the shaders that are used while one of its settings is above 0.
//
// Snow is no white paint. Light sinks a few centimetres into it, is thrown about between the crystals and comes out again somewhere else, the red of it sooner lost than the blue. What
// of that is big enough to be seen here:
//   small shapes   within some centimetres the light evens out: the shaded side of a footprint's rim or of a ripple is not black against the lit one, and the edge of a shadow is soft,
//                  bluer on the dark side (WS_SnowSunk). It takes the sun that falls on the snow close by, from the same pictures the lighting is worked out from, and only from snow: no
//                  light comes through rock or a wall, and what lies in a building's shadow a metre in is as dark as it was.
//   towards a sun  snow throws light on more than back: a field between the eye and a low sun is up to half as bright again, one with the sun behind the eye a little darker (WS_SnowOn).
//   hollows        what a hollow loses of the sky it gets back from its own white walls, most of the blue and less of the red.
//   sparkle        single crystals that mirror the sun into the eye (WS_SnowGlints).
// How deep the snow is the lighting cannot know. So nothing here lets light through a crest or an edge from behind.
//
// What is snow each surface says itself (WS_MarkSnow, Overlay.hlsli).
#ifndef WS_SNOWLIGHT
#define WS_SNOWLIGHT

// (The plugin's own numbers, of which the lighting reads these: how many things there are that have a box of their own, those boxes, and what is asked for.)
cbuffer WS_SnowNumbers : register(b12)
{
    float4 wsSnowTune : packoffset(c0);
    float4 wsSnowThings[48] : packoffset(c7);
    float4 wsSnowAsk : packoffset(WS_SNOW_NUMBERS);     // x = light in the snow we lay, y = in the planet's own, z = sparkle
};

uint WS_SnowMark(int2 at)
{
    return (uint)(Gbuffer2[at].a * 255.0 + 0.5);
}

// Pixels to a metre, one metre off.
float WS_SnowFocal()
{
    return 0.5 * frame_.Screen.resolution.y * frame_.Environment.projection_matrix._22;
}

float WS_SnowShadow(int2 at, bool night)
{
    [branch] if (night)
    {
        uint w, h;
        WS_MoonShade.GetDimensions(w, h);
        return w == 0 ? 1.0 : WS_MoonShade.Load(int3(at * float2(w, h) / frame_.Screen.resolution, 0));
    }
    return 1.0 - (1.0 - ShadowsMainView[at]) * (1.0 - frame_.Light.shadowFadeout);
}

// The light of the sun (or by `night` of the moon) that reaches this place through the snow round about, over that which falls on it: each as part of what a face turned to the sun would get.
float3 WS_SnowSunk(int2 at, float3 place, float3 facing, float3 sun, float here, float wider, float pixels, bool night)
{
    // (How far it gets, metres, red to blue: this and three times this, in equal parts, which is how light spreads in a thick white stuff.)
    float3 far = float3(0.0075, 0.0105, 0.0155) * wider;
    float reach = 5.0 * far.g;
    float3 across = normalize(cross(facing, abs(facing.z) < 0.7 ? float3(0, 0, 1) : float3(1, 0, 0))), down = cross(facing, across);
    float3 sum = here, every = 1.0;
    float2 mid = place.xy / -place.z;
    // (Close by it reaches over more pixels, and is asked for in more places.)
    int taps = (int)clamp(reach * pixels / -place.z / 5.0, 6.0, 16.0);
    [loop] for (int k = 0; k < taps; k++)
    {
        // (Evenly outwards, turned each time by the golden angle. The same for every pixel: turned otherwise from one to the next it is smoother in a still, and swims as the camera goes along.)
        float r = (k + 0.5) / taps * reach, c, s;
        sincos((k + 0.5) * 2.3999632, s, c);
        float3 to = place + (across * c + down * s) * r;
        int2 there = at + (int2)round((to.xy / -to.z - mid) * float2(pixels, -pixels));
        uint mark = WS_SnowMark(there);
        [branch] if (mark > 1u && all(there >= 0))
        {
            float3 found = compute_screen_ray(screen_to_uv(there)) * compute_depth(DepthBuffer[there]);
            float3 parts = -max(length(found - place), r) / far, weigh = exp(parts) + exp(parts / 3.0);
            sum += weigh * (saturate(dot(unpack_normals2(Gbuffer1[there].xy), sun)) * WS_SnowShadow(there, night));
            every += weigh;
        }
    }
    return sum / every - here;
}

// How much more (or less) than evenly a deep snowfield throws the light of `sun` towards the eye. After Kokhanovsky and Zege 2004, the reflection of a thick layer of irregular
// ice grains that takes in no light.
float WS_SnowOn(float up, float eye, float turn)
{
    up = max(up, 0.05);
    eye = max(eye, 0.1);
    float angle = degrees(acos(clamp(turn, -1.0, 1.0)));
    float grain = 11.1 * exp(-0.087 * angle) + 1.1 * exp(-0.014 * angle);
    return clamp((1.247 + 1.186 * (up + eye) + 5.157 * up * eye + grain) / (4.0 * (up + eye)), 0.85, 1.6);
}

uint3 WS_SnowDice(uint3 v)
{
    // (PCG3D, Jarzynski and Olano 2020.)
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}

// One size of cells: at most one glint in each. `at`: the place on the surface, metres; `half`: which way a crystal has to face to mirror the light; `u`, `v`: how many pixels a metre
// along the surface is, either way.
float3 WS_SnowCell(float2 at, float2 facing, uint side, float size, float2 u, float2 v, float many)
{
    float2 in_ = at / size, corner = floor(in_);
    // (The place is given in turns of 256 m, and jumps by one whole turn as the camera goes along: so do the numbers of the cells, or all glints would be others from one picture to the next.)
    uint2 cell = (uint2)(int2)corner & ((uint)(256.0 / size + 0.5) - 1u);
    uint3 dice = WS_SnowDice(uint3(cell, side));
    float3 roll = (dice & 0xFFFFu) / 65535.0, more = (dice >> 16u) / 65535.0;

    // Where the crystal lies in it, never at its edge, and how far off that is on the screen: a round point of about one pixel wherever it is, so it slides and does not jump.
    float2 off = (0.5 + (roll.xy - 0.5) * 0.6 - (in_ - corner)) * size;
    float2 pixels = off.x * u + off.y * v;
    float point_ = exp(-dot(pixels, pixels) * 1.6);

    // It has many small faces, and mirrors into the eye for some directions and not for others: a chance for every five degrees or so, and it swells and fades in between.
    float2 turned = facing * 12.0 + more.xy * 64.0, step_ = floor(turned), part = turned - step_;
    uint3 chance = WS_SnowDice(uint3((uint2)(int2)step_ + 977u, dice.x));
    float2 swell = 4.0 * part * (1.0 - part);
    float lit = (chance.x & 0xFFFFu) < (uint)(many * 65535.0) ? swell.x * swell.y : 0.0;

    // Most are faint and a few are bright; and a crystal parts the light a little.
    float bright = 0.12 + 0.88 * more.z * more.z * more.z;
    float3 hue = 1.0 + 0.22 * (float3(roll.z, more.x, chance.y / 4294967295.0) - 0.5);
    return hue * (point_ * lit * bright);
}

float3 WS_SnowGlints(int2 at, float3 place, float3 camRel, float3 view, float3 light, float kind)
{
    // Which way the surface lies, from the depths beside it: the normal has the small detail of the snow in it, by which cells would be cut up.
    float3 steps[2];
    [unroll] for (int k = 0; k < 2; k++)
    {
        int2 side = k == 0 ? int2(1, 0) : int2(0, 1);
        float3 after = compute_screen_ray(screen_to_uv(at + side)) * compute_depth(DepthBuffer[at + side]) - place;
        float3 before = place - compute_screen_ray(screen_to_uv(at - side)) * compute_depth(DepthBuffer[max(at - side, 0)]);
        steps[k] = abs(after.z) < abs(before.z) ? after : before;
    }
    float3 flat_ = normalize(cross(steps[1], steps[0]));

    // Glints lie still on what the snow lies on: the ground, or a grid, in that one's own metres. (The camera's own place is given in whole turns of 256 m, and so are the cells.)
    float3 where = camRel + float3(frame_.Screen.__pad0, frame_.Screen.__pad1, frame_.Screen.__pad2);
    float3 ax = float3(1, 0, 0), ay = float3(0, 1, 0), az = float3(0, 0, 1);
    uint thing = 0u;
    [branch] if (kind < 0.5)
    {
        bool found = false;
        int count = min((int)(wsSnowTune.z + 0.5), 8);
        [loop] for (int e = 0; e < count && !found; e++)
        {
            float4 rx = wsSnowThings[e * 6], ry = wsSnowThings[e * 6 + 1], rz = wsSnowThings[e * 6 + 2], box = wsSnowThings[e * 6 + 3];
            float3 cell = float3(dot(rx.xyz, camRel) + rx.w, dot(ry.xyz, camRel) + ry.w, dot(rz.xyz, camRel) + rz.w);
            [branch] if (box.w > -1.5 && all(cell > -1.0) && all(cell < box.xyz + 1.0))
            {
                float metres = 1.0 / max(length(rx.xyz), 1e-6);
                where = cell * metres;
                ax = rx.xyz * metres;
                ay = ry.xyz * metres;
                az = rz.xyz * metres;
                thing = 16u + e;
                found = true;
            }
        }
        [branch] if (!found)
            return 0.0;
    }

    // Laid out on the side of a cube the surface is most nearly parallel to.
    float3 world = view_to_world(flat_), n = float3(dot(world, ax), dot(world, ay), dot(world, az)), a = abs(n);
    float3 mirrors = normalize(view + light), h = float3(dot(mirrors, ax), dot(mirrors, ay), dot(mirrors, az));
    float2 on, slope, faces;
    float3 du, dv, dw;
    [flatten] if (a.y >= a.x && a.y >= a.z) { on = where.xz; faces = h.xz; slope = n.xz / n.y; du = ax; dv = az; dw = ay; thing += 1u; }
    else if (a.x >= a.z) { on = where.yz; faces = h.yz; slope = n.yz / n.x; du = ay; dv = az; dw = ax; thing += 2u; }
    else { on = where.xy; faces = h.xy; slope = n.xy / n.z; du = ax; dv = ay; dw = az; thing += 3u; }

    float far = -place.z, scale = WS_SnowFocal() / far;
    float2 ray = place.xy / far;
    du = world_to_view(du - dw * slope.x);
    dv = world_to_view(dv - dw * slope.y);
    float2 u = (du.xy + ray * du.z) * scale, v = (dv.xy + ray * dv.z) * scale;

    // Cells of four to eight pixels the short way, in sizes that double, the one size fading into the next: so there are as many glints to the picture at any distance.
    float uu = dot(u, u), vv = dot(v, v), uv = dot(u, v), half_ = 0.5 * (uu + vv);
    float area = abs(u.x * v.y - u.y * v.x), least = sqrt(max(half_ - sqrt(max(half_ * half_ - area * area, 0.0)), area * area / max(2.0 * half_, 1e-6) * 0.5));
    float level = clamp(log2(4.0 / max(least, 1e-3)), -10.0, 4.0), whole = floor(level), part = level - whole;
    float size = exp2(whole + 1.0);
    // (The chance of a glint in a cell, so that there is one in some eleven hundred pixels.)
    // (They are not spread as stars are: here a patch of fresh hoar, there none. The waves are whole numbers of turns to the 256 m the place is counted in, or the patches would jump there.)
    const float turn = 6.2831853 / 256.0;
    float many = area * size * size * 0.0045 * (1.0 + 0.8 * sin(on.x * (297.0 * turn) + 2.0 * sin(on.y * (208.0 * turn))) * sin(on.y * (363.0 * turn) + 2.0 * sin(on.x * (175.0 * turn))));
    // (Cells that are all but edge on hold more than one crystal, of which one is drawn, and so stay under one in three.)
    float3 sum = WS_SnowCell(on, faces, thing, size, u, v, min(many, 0.33)) * (1.0 - part);
    [branch] if (part > 0.02)
        sum += WS_SnowCell(on, faces, thing + 64u, size * 2.0, u, v, min(many * 4.0, 0.33)) * part;
    return sum;
}

// `lit`: the light of the pixel as the lighting has worked it out.
float3 WS_SnowLit(float3 lit, SurfaceInterface input, float shadow, float lightAO, float indirectAO, int2 at, float kind)
{
    uint mark = WS_SnowMark(at);
    [branch] if (mark <= 1u)
        return lit;

    bool ground = kind > 0.5;
    float ours = max((float)(mark & 15u) - 1.0, 0.0) / 14.0, planets = ground ? (mark >> 4) / 15.0 : 0.0;
    float through = ours * wsSnowAsk.x + planets * wsSnowAsk.y, glints = (ours + planets) * wsSnowAsk.z;
    glints *= kind > 0.15 && !ground || !ground && (mark >> 4) == 15u ? 0.0 : 1.0;       // (leaves sway, and what is worn or walks bends: nothing to lie still on)
    glints *= saturate(1.6 - input.gloss * 2.0);        // (wet snow is glossy, and has no crystals to speak of)

    // The sun on a white face turned to it, as the lighting has it.
    float3 sunWay = -frame_.Light.directionalLightVec, place = world_to_view(input.position), white = input.albedo / M_PI;
    float boost = WS_SnowBoost(input.albedo), faced = saturate(dot(input.N, sunWay)), eye = saturate(dot(input.N, input.V));
    float3 sun = WS_Direct(white * WS_SurfaceSun(input.position, frame_.Light.directionalLightColor, ground) * (frame_.Light.directionalLightDiffuseFactor * boost), input.ao) * lightAO;

    // And the brightest thing in the night's sky, likewise.
    float3 moon = 0.0, moonWay = float3(0, 1, 0);
    uint wide, high;
    WS_SkyLight.GetDimensions(wide, high);
    [branch] if (wsSky.a > 0.5 && high >= 8 && WS_SkyLight.Load(int3(1, 7, 0)).w > 0.5)
    {
        float4 stands = WS_SkyLight.Load(int3(2, 7, 0)), gives = WS_SkyLight.Load(int3(3, 7, 0)), star = WS_SkyLight.Load(int3(0, 7, 0));
        float brightest = max(dot(gives.rgb, float3(0.2126, 0.7152, 0.0722)), 1e-9);
        moonWay = stands.xyz;
        float day = max(dot(wsSky.rgb, float3(0.2126, 0.7152, 0.0722)), 0.0);
        moon = white * M_PI * gives.rgb * WS_SkyLight.Load(int3(1, 7, 0)).rgb * (boost
            * (star.w >= 0.0 ? 1.0 : smoothstep(0.0, 1.0, 0.5 + 0.5 * dot(wsUp, moonWay) / max(stands.w, 0.01))) * max(gives.w, 1.0 / (1.0 + day / (8.0 * brightest))));
    }

    // Whichever is the brighter here: at dusk the one dies away before the other comes.
    float bySun = dot(sun, 1.0), byMoon = dot(moon, 1.0), moonFaced = saturate(dot(input.N, moonWay));
    bool night = byMoon > bySun;

    [branch] if (through > 0.005)
    {
        float some = min(through, 1.0), wider = max(through, 1.0), pixels = WS_SnowFocal(), only = saturate(2.0 * abs(bySun - byMoon) / max(bySun + byMoon, 1e-9));
        float3 falls = faced * shadow, moonFalls = moonFaced * wsMoon;
        float shows = saturate((0.052 * wider * pixels / input.depth - 1.5) / 3.0);        // (where all of it is but a pixel or two across, there is nothing to see of it)
        [branch] if (shows * only * max(bySun, byMoon) > 0.0)
        {
            float3 more = WS_SnowSunk(at, place, input.NView, world_to_view(night ? moonWay : sunWay), night ? moonFalls.x : falls.x, wider, pixels, night) * (some * shows * only);
            falls += night ? 0.0 : more;
            moonFalls += night ? more : 0.0;
        }
        falls = max(falls, 0.0) * (1.0 + (WS_SnowOn(faced, eye, -dot(sunWay, input.V)) - 1.0) * some * lerp(1.0, wider, 0.4));
        lit += sun * (falls - faced * shadow);
        moonFalls = max(moonFalls, 0.0) * (1.0 + (WS_SnowOn(moonFaced, eye, -dot(moonWay, input.V)) - 1.0) * some * lerp(1.0, wider, 0.4));
        lit += moon * (moonFalls - moonFaced * wsMoon);

        // What a hollow gets back from its own walls, over what the lighting has left it.
        float shut = 1.0 - saturate(input.ao);
        float3 back = min(1.0 / (1.0 - float3(0.76, 0.86, 0.95) * min(through, 1.0) * 0.88 * shut), 5.0);
        lit += wsRound * (frame_.Light.ambientDiffuseFactor * indirectAO) * (back - 1.0);
    }

    [branch] if (glints > 0.005 && input.depth < 60.0)
    {
        float shone = night ? wsMoon : shadow * shadow;
        float3 way = night ? moonWay : sunWay, light = (night ? moon : sun) * shone;
        float only = saturate(2.0 * abs(bySun - byMoon) / max(bySun + byMoon, 1e-9)), facing = saturate(dot(input.N, way) * 6.0);
        [branch] if (only * facing * shone * max(bySun, byMoon) > 0.0 && shone > 0.01)
        {
            // (Fainter with the square of the distance, as a crystal takes up less and less of a pixel; brighter the flatter the light is mirrored, as ice is.)
            float slant = 1.0 - saturate(dot(normalize(input.V + way), way)), ice = 1.0 + 24.0 * slant * slant * slant * slant * slant;
            float near = saturate((60.0 - input.depth) / 25.0) / (1.0 + input.depth * input.depth / 200.0);
            // (Never more than some ten times as bright as the snow, however strong it is asked for: a single pixel far over white makes a halo in the game's bloom, which flashes as it comes and goes.)
            float3 shines = WS_SnowGlints(at, place, input.position, input.V, way, kind) * (glints * only * facing * near * min(ice, 2.5) * 5.0);
            lit += light * shines / (1.0 + 0.1 * max(shines.r, max(shines.g, shines.b)));
        }
    }

    return max(lit, 0.0);
}

#endif
