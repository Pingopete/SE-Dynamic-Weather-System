#include "FallShadow.hlsl"
#define FALL_BY_MAPS
#include "RainDirections.hlsl"
#include "FallLeft.hlsl"

// How much of the rain of the last minutes has landed at each place of the air about the blocks of one grid (WetField.cs, which says what it is for). A number of a byte to a
// place, four places to a word: nought where the place is taken up by a block, or else one and up to 254 more for the share. A place is a quarter of a large block wide, and lies as
// the parts of the blocks do (FallShadow.hlsl), with one cell of air more round the grid's box.
//
// Each place is asked of the maps of the fall along fifteen ways, one after another, which lie round the slow mean of the fall as gusts and drops of all sizes have it. How many of the
// fifteen got there is what the number goes towards, a little in every round: quicker to wet than to dry. A second byte to a place has the count: in its upper half that of the last
// whole time through, which is what is gone by, and in the lower that of the one under way. The same weather gives the same count each time: then nothing changes any more, not by the least.
//
// The maps are the very ones of RainDirections.hlsl in shape, one to a grid, drawn along this field's own ways (FallProjection and FallHeights are bound to them here). All places lie at
// the middle of a part. So the text by a texel's middle says exactly which part comes first: a floor or a wall never stands in the way of the air over it, however flat the rain
// comes along it, and no step along the face is needed (as it is where a surface asks: FallProjectedExposure).

#define FIELD_WAYS 15u

RWBuffer<uint> FieldKept : register(u0);

cbuffer FieldJob : register(b0)
{
    float4 fieldTo[18];     // from a cell of this grid to the cells of each grid of the frame, three rows each
    float4 fieldPlace[3];   // and to a place counted from the camera, as the maps of the ground take it
    uint4 fieldIs;          // x: which grid of the frame this is; y: places to a cell, each way; z: where its first byte is; w: how many grids there are
    uint4 fieldLies;        // x: bytes to a row; y: bytes to a layer; z: the first layer to do; w: a number that is another in every round
    float4 fieldGoes;       // how far a number goes in this round towards what is wetter (x) and drier (y)
    uint4 fieldCounts;      // x: how many bytes after the numbers the counts are; y: how many of the ways this time through has had; z: which way this is; w: 1: it is the first time through, and the number is what has been counted so far
};

// `at`: in the cells of this grid.
float FieldLands(float3 at)
{
    float through = 1.0;
    // (Of another grid, which lies askew to these places, each way asks from another spot of the place: so what stands close over it has an edge as straight as it is, and not one
    // that goes in and out from place to place. Of its own the parts lie as the places do.)
    float3 spot = (frac(((float)fieldCounts.z + 1.0) * float3(0.8191725, 0.6710436, 0.5497005)) - 0.5) / (float)fieldIs.y;
    [loop] for (uint g = 0; g < fieldIs.w && through > 0.0; g++)
    {
        float4 tile = FallProjection[g * 6], wind = FallProjection[g * 6 + 1];
        [branch] if (tile.x != 0.0)
        {
            float3 cell = at;
            [flatten] if (g != fieldIs.x)
            {
                float4 from = float4(at + spot, 1.0);
                cell = float3(dot(fieldTo[g * 3], from), dot(fieldTo[g * 3 + 1], from), dot(fieldTo[g * 3 + 2], from));
            }
            float3 q = FallAxes(cell * tile.y, tile.x);
            q.z = tile.x < 0.0 ? wind.z - q.z : q.z;
            float2 uv = FallProjectUV(q, wind);
            // (What lies as deep as the place itself is beside it, not over it. A place is at the middle of its part, and a map holds the far side of each. In a map with a cell to a texel: its own cell.)
            float over = tile.y > 1.5 ? q.z + 0.6 : floor(q.z) + 1.1;
            [branch] if (over < wind.z && all(uv >= 0.0) && all(uv < float2(tile.w, wind.w)))
            {
                uint2 roof = FallHeights[(uint)tile.z + (uint)uv.x + (uint)uv.y * (uint)tile.w];
                if ((float)roof.x > over)
                    through = 0.0;
                else if ((float)(roof.y >> 2) > over)
                    through *= (roof.y & 3u) == 1u ? 0.75 : 0.4;
            }
        }
    }

    [branch] if (through > 0.0)
    {
        float4 cell = float4(at, 1.0);
        float3 place = float3(dot(fieldPlace[0], cell), dot(fieldPlace[1], cell), dot(fieldPlace[2], cell));
        through *= FallLeftGround(place, -normalize(fallGoes[FALL_STRAIGHT].xyz), FALL_LASTING);
    }
    return through;
}

// The share that lands at one place now, or less than nought where there is no air.
float FieldAsks(int3 place)
{
    int s = (int)fieldIs.y;
    int3 cell = place / s - 1, dims = (int3)(fallBox[fieldIs.x].xyz + 0.5);
    uint4 full = 0u;
    [branch] if (all(cell >= 0) && all(cell < dims))
        full = FallBlocks.Load(int4(cell + int3((int)(fallBox[fieldIs.x].w + 0.5), 0, 0), 0));
    // (A whole cell to a place: where a cell is not solid through and through there is air in it.)
    [branch] if (s == 1)
        return all(full == 0xffffffffu) ? -1.0 : FieldLands(cell + 0.5);

    int each = 4 / s;
    int3 first = (place - (cell + 1) * s) * each;
    float sum = 0.0, least = 1.0, open = 0.0;
    [loop] for (int n = 0; n < each * each * each; n++)
    {
        int3 p = first + int3(n % each, n / each % each, n / (each * each));
        int part = p.x + p.y * 4 + p.z * 16;
        uint word = part < 32 ? (part < 16 ? full.x : full.y) : (part < 48 ? full.z : full.w);
        [branch] if (((word >> ((part & 15) * 2)) & 3u) < 3u)
        {
            float lands = FieldLands(cell + (p + 0.5) * 0.25);
            sum += lands;
            least = min(least, lands);
            open += 1.0;
        }
    }
    // (With something solid in it, the driest of what is left: the two may lie on either side of a wall.)
    return open == 0.0 ? -1.0 : open < each * each * each ? least : sum / open;
}

float FieldHash(uint3 place, uint more)
{
    uint h = (place.x * 73856093u) ^ (place.y * 19349663u) ^ (place.z * 83492791u) ^ (more * 2654435761u);
    h ^= h >> 13;
    h *= 0x5bd1e995u;
    h ^= h >> 15;
    return (h & 0xffffu) / 65536.0;
}

[numthreads(8, 8, 1)]
void CSWetField(uint3 id : SV_DispatchThreadID)
{
    uint3 dims = ((uint3)(fallBox[fieldIs.x].xyz + 0.5) + 2u) * fieldIs.y, place = uint3(id.x * 4u, id.y, id.z + fieldLies.z);
    if (place.x >= fieldLies.x || place.y >= dims.y || place.z >= dims.z)
        return;
    uint at = (fieldIs.z + place.z * fieldLies.y + place.y * fieldLies.x + place.x) / 4u, had = FieldKept[at], made = 0u;
    uint next = at + fieldCounts.x / 4u, counts = FieldKept[next], counted = 0u;
    [loop] for (uint n = 0; n < 4; n++)
    {
        uint3 one = uint3(place.x + n, place.yz);
        [branch] if (one.x < dims.x)
        {
            float lands = FieldAsks((int3)one);
            [branch] if (lands >= 0.0)
            {
                // (Where there was a block till now it begins dry, as it was under it.)
                uint was = (had >> (8u * n)) & 255u, both = (counts >> (8u * n)) & 255u, last = both >> 4u, now = fieldCounts.y == 0u ? 0u : both & 15u;
                float held = was > 0u ? (was - 1u) / 254.0 : 0.0;
                // (Of a part of the fall, as past a grating, it is one way that counts and another that does not, the same ones each time.)
                now = min(now + (lands + FieldHash(one, fieldCounts.z + 1u) >= 1.0 ? 1u : 0u), FIELD_WAYS);
                if (fieldCounts.y == FIELD_WAYS - 1u)
                    last = now;
                float goal = fieldCounts.w != 0u ? now / (fieldCounts.y + 1.0) : last / (float)FIELD_WAYS;
                held = fieldCounts.w != 0u ? goal : held + (goal - held) * (goal > held ? fieldGoes.x : fieldGoes.y);
                // (A step is often less than the least a byte can hold: so it is taken by chance, as often as it is large. One that is there stays there.)
                float whole = held * 254.0;
                was = (uint)(abs(whole - round(whole)) < 0.004 ? round(whole) : floor(whole + FieldHash(one, fieldLies.w)));
                made |= (1u + min(was, 254u)) << (8u * n);
                counted |= (last << 4u | now) << (8u * n);
            }
        }
    }
    FieldKept[at] = made;
    FieldKept[next] = counted;
}

// Hands a grid's numbers on to a place of their own that is laid out another way: a block has been put up past the old box, or the last one there taken away. What the old box did not have
// begins as air that nothing has landed in.
cbuffer FieldMove : register(b1)
{
    int4 moveFrom;      // x: the old first byte; y: bytes to a row; z: to a layer; w: the first layer to do
    int4 moveDims;      // xyz: how many places the old one had each way
    int4 moveBy;        // xyz: the place in the old one that is the first of the new
    int4 moveNew;       // xyz: how many places the new one has each way
};

[numthreads(8, 8, 1)]
void CSWetMove(uint3 id : SV_DispatchThreadID)
{
    int3 place = int3(id.x * 4u, id.y, id.z + moveFrom.w);
    if (place.x >= (int)fieldLies.x || place.y >= moveNew.y || place.z >= moveNew.z)
        return;
    uint made = 0u;
    [loop] for (int n = 0; n < 4; n++)
    {
        int3 from = place + int3(n, 0, 0) + moveBy.xyz;
        [branch] if (place.x + n < moveNew.x && all(from >= 0) && all(from < moveDims.xyz))
        {
            uint at = (uint)(moveFrom.x + from.z * moveFrom.z + from.y * moveFrom.y + from.x);
            made |= ((FieldKept[at >> 2] >> (8u * (at & 3u))) & 255u) << (8u * (uint)n);
        }
    }
    FieldKept[(fieldIs.z + place.z * fieldLies.y + place.y * fieldLies.x + place.x) / 4u] = made;
}
