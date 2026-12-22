// The game's lighting with the light from all round asked for first of all (LightLean.cs puts this into SurfaceSky.hlsli in front of WS_AskSky, and a call of WS_LeanAsk at the head of
// the shader). Reading the lattices takes a card's registers by the dozen. Asked in the middle of the lighting, as the game's own shader has it, they come on top of all that is known
// of the surface by then; asked first they do not, and the same picture comes out sooner.
#include "LightLean.hlsli"

static LLLight wsLean = (LLLight)0;

// Where WS_AskSky has a surface ask: where it lies, but on terrain and plants whose sky is worked out for each place as the sum over the planet's middle, which is rounded to millimetres. (That sum
// also takes the game's flattening of ground more than thirty kilometres away back out. No lattice reaches there, and it is left out here.)
float3 WS_LeanPlace(float3 position, float kind)
{
    [branch] if (WS_SkyLight.Load(int3(0, 0, 0)).a > 0.5 && kind >= 0.15 && wsWeather.x > 0.0 && wsWeather.w >= 0.0 && wsWorldRaw.w > 0.0 && wsWorldCentre.w > 0.0 && wsWorldSun.w > 0.0)
    {
        uint wide, tall, layers;
        WS_SunTable.GetDimensions(wide, tall, layers);
        if (wide == (uint)wsWorldTab.x && tall == (uint)wsWorldTab.y && layers >= 4)
        {
            // (The compiler would strike the middle out of a bare sum. `precise` keeps it in, but then every sum the place comes from is rounded in another way than in the game's
            // shader, and the odd surface falls in the next part.)
            float3 rel = position - wsWorldCentre.xyz;
            rel *= dot(position, position) > 30000.0 * 30000.0 ? 1.0001 : 1.0;
            position = wsWorldCentre.xyz + rel;
        }
    }

    return position;
}

void WS_LeanAsk(uint2 pixel)
{
    float depth = DepthBuffer[pixel].r;
    [branch] if (IsDepthForeground(depth) && llHead.x > 0.5 && (WS_SkyLight.Load(int3(0, 0, 0)).a > 0.5 || llMore.w > 0.5))
    {
        SurfaceInterface input = read_gbuffer(pixel);
#if defined(WS_PLANET_TERRAIN)
        float kind = Gbuffer1[pixel].a;     // (WS_SURFACE_KIND)
#else
        float kind = 0.0;
#endif
        wsLean = LLAskLean(WS_LeanPlace(input.position, kind), input.N, reflect(-input.V, input.N));
    }
}
