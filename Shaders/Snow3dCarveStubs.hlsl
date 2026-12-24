// 3D snow, outside the game only (SnowDeepCarveStubs.cs): a made-up carved map in the shape SnowCarved.hlsli has it, so that the drawing can be looked at without the carving.
//   along y at x = 2.4 and 4.2   the ruts of a rover with a belly 35 cm over the ground, banks beside them; from y = -6 on
//   x = -6 to -3, y = -2 to 14   where a dozer has gone: 5 cm left, a high bank to each side and a heap in front
//   round (0, 3) to (0, 12)      somebody has waded: a trench as wide as a body, uneven at its bottom
#include "SnowDeep.hlsli"
#include "SnowCarved.hlsli"
cbuffer Stub : register(b1) { int4 u_part; };                       // xy = first cell, z = slice
RWTexture2DArray<uint> CarvedTo : register(u0);

// The walls: up from what is left at the edge, 82 degrees, `out_` metres beside it.
float Wall(float left, float out_) { return out_ < 0.35 ? left + max(out_, 0.0) * 7.1 : SNOW_CARVED_NONE; }
float Bank(float high, float out_, float wide) { return high * saturate(out_ / 0.05) * exp(-max(out_, 0.0) / wide); }

[numthreads(8, 8, 1)] void CSStubCarved(uint3 id : SV_DispatchThreadID)
{
    int2 cell = u_part.xy + (int2)id.xy;
    float2 p = ((float2)cell + 0.5) * SNOW_CARVED_CELL(u_part.z);
    float x = SNOW_CARVED_NONE, y = 0.0;
    float end = max(-6.0 - p.y, 0.0), rut = max(min(abs(p.x - 2.4), abs(p.x - 4.2)) - 0.2, end), belly = max(abs(p.x - 3.3) - 1.0, end);
    x = min(x, min(Wall(0.0, rut), Wall(0.35, belly)));
    y = max(y, Bank(0.06, min(rut, 3.0), 0.12) * (abs(p.x - 3.3) > 0.9 ? 1.0 : 0.3));
    float blade = max(abs(p.x + 4.5) - 1.5, max(-2.0 - p.y, p.y - 14.0));
    x = min(x, Wall(0.05, blade));
    y = max(y, Bank(p.y > 14.0 ? 0.45 : 0.25, blade, 0.35));
    float wade = length(p - float2(0.0, clamp(p.y, 3.0, 12.0))) - 0.24 - 0.04 * SnowLumps(p / 0.4);
    x = min(x, Wall(0.05 + 0.04 * SnowLumps(p / 0.35), wade));
    y = max(y, Bank(0.05, wade, 0.10));
    CarvedTo[int3(cell & (SNOW_CARVED_CELLS - 1), u_part.z)] = f32tof16(max(x, 0.0)) | f32tof16(y) << 16;
}
