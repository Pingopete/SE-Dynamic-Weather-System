using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Work taken out of what a surface asks about the rain, where the answer had to stay the very same (docs-research/refactor/perf-fixes): each held here
    // against the text it replaced, number by number, and counted.
    internal static unsafe partial class ShelterCheck
    {
        private static void Trim(bool hardware)
        {
            Say("Work taken out of the surface's rain query, against what it replaced:");
            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
            {
                EdgeNoise(device);
                GroundGathers(device);
                SeenRows(device);
                NoLines(device);
                KeptMaps(device);
            }
        }

        // A text of the plugin's own, as it is kept in it.
        private static string Kept(string name)
        {
            using (Stream stream = typeof(ShaderText).Assembly.GetManifestResourceStream(name))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        // What lies in a text from where one line begins to where another does.
        private static string Between(string text, string from, string to)
        {
            int first = text.IndexOf(from, StringComparison.Ordinal), last = first < 0 ? -1 : text.IndexOf(to, first, StringComparison.Ordinal);
            return last < 0 ? null : text.Substring(first, last - first);
        }

        private static int Instructions(string text, string entry, string profile)
        {
            using (ShaderBin.Built code = ShaderBin.Compile(text, entry, profile))
            using (var read = new ShaderReflection(code.Bytecode))
                return read.Description.InstructionCount;
        }

        // Puts places (a vector each) to a compute shader CSTrimCheck that reads them from TrimAsk and writes a vector for each to TrimSays.
        private static double _trimMs;      // how long the last asking took on the device it was put to: one going over all the places, the least of five times sixteen, milliseconds

        private static Vector4[] AskTrim(Device device, string text, Vector4[] places, Action<DeviceContext> bind = null, string entry = "CSTrimCheck")
        {
            DeviceContext context = device.ImmediateContext;
            int count = places.Length;
            var said = new Vector4[count];
            Buffer ask;
            fixed (Vector4* from = places)
                ask = new Buffer(device, (IntPtr)from, new BufferDescription(count * 16, ResourceUsage.Immutable, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16));
            using (ask)
            using (var says = new Buffer(device, new BufferDescription(count * 16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16)))
            using (var back = new Buffer(device, new BufferDescription(count * 16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            using (var askView = new ShaderResourceView(device, ask))
            using (var saysView = new UnorderedAccessView(device, says))
            using (ShaderBin.Built code = ShaderBin.Compile(text, entry, "cs_5_0"))
            using (var shader = new ComputeShader(device, code.Bytecode))
            {
                context.ComputeShader.Set(shader);
                bind?.Invoke(context);
                context.ComputeShader.SetShaderResource(70, askView);
                context.ComputeShader.SetUnorderedAccessView(0, saysView);
                _trimMs = double.MaxValue;
                for (int go = 0; go < 5; go++)
                {
                    const int Over = 16;
                    long began = System.Diagnostics.Stopwatch.GetTimestamp();
                    for (int n = 0; n < Over; n++)
                        context.Dispatch((count + 63) / 64, 1, 1);
                    context.CopyResource(says, back);
                    context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    context.UnmapSubresource(back, 0);
                    _trimMs = Math.Min(_trimMs, (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Over);
                }

                context.ComputeShader.SetUnorderedAccessView(0, null);
                context.ComputeShader.SetShaderResource(70, null);
                context.ComputeShader.Set(null);
                context.CopyResource(says, back);
                SharpDX.DataBox box = context.MapSubresource(back, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                fixed (Vector4* to = said)
                    System.Buffer.MemoryCopy((void*)box.DataPointer, to, count * 16, count * 16);
                context.UnmapSubresource(back, 0);
            }

            return said;
        }

        private const string TrimAsks = @"
StructuredBuffer<float4> TrimAsk : register(t70);
RWStructuredBuffer<float4> TrimSays : register(u0);
";

        // The three noises that move the edge of what has been rained on: the overlay's own text of them, with shared corners, against the noise they were.
        private static void EdgeNoise(Device device)
        {
            string noise = Between(Kept("Overlay.hlsli"), "float WS_Hash(float3 cell, float period)", "// Build-up for a surface facing");
            if (noise == null || !noise.Contains("float WS_Noise512(float3 p)"))
            {
                Judge(false, "the edge of the wet is moved by noise with shared corners: the overlay has no WS_Noise512");
                return;
            }

            const string was = "float3(WS_Noise(p * 2.0, 512.0), WS_Noise(p.yzx * 2.0 + 61.0, 512.0), WS_Noise(p.zxy * 2.0 + 23.0, 512.0))";
            const string now = "float3(WS_Noise512(p * 2.0), WS_Noise512(p.yzx * 2.0 + 61.0), WS_Noise512(p.zxy * 2.0 + 23.0))";
            string overlay = Kept("Overlay.hlsli");
            bool used = overlay.Contains("stray = (" + now + " - 0.5)") && !overlay.Contains("stray = (" + was);
            string text = noise + TrimAsks + @"
[numthreads(64, 1, 1)]
void CSTrimCheck(uint3 id : SV_DispatchThreadID)
{
    float3 p = TrimAsk[id.x].xyz;
    float3 was = " + was + @", now = " + now + @";
    float3 apart = abs(was - now);
    TrimSays[id.x] = float4(max(apart.x, max(apart.y, apart.z)), any(was != now) ? 1.0 : 0.0, now.x, was.x);
}
[numthreads(64, 1, 1)]
void CSWas(uint3 id : SV_DispatchThreadID) { float3 p = TrimAsk[id.x].xyz; TrimSays[id.x] = float4(" + was + @", 0.0); }
[numthreads(64, 1, 1)]
void CSNow(uint3 id : SV_DispatchThreadID) { float3 p = TrimAsk[id.x].xyz; TrimSays[id.x] = float4(" + now + @", 0.0); }
float4 PSWas(float4 q : Q) : SV_Target { float3 p = q.xyz; return float4((" + was + @" - 0.5) * q.w, 1.0); }
float4 PSNow(float4 q : Q) : SV_Target { float3 p = q.xyz; return float4((" + now + @" - 0.5) * q.w, 1.0); }
";
            // Places as the overlay has them: within 80 m of the camera, counted from a corner that is at most 256 m off; and on the lines of the lattice themselves,
            // where a corner is gone over, on both sides of nought.
            const int count = 1 << 18;
            var places = new Vector4[count];
            var random = new Random(51277);
            for (int n = 0; n < count; n++)
            {
                var p = new Vector3((float)(random.NextDouble() * 680.0 - 340.0), (float)(random.NextDouble() * 680.0 - 340.0), (float)(random.NextDouble() * 680.0 - 340.0));
                if (n % 4 == 1)
                    p = new Vector3((float)Math.Round(p.X * 2f) * 0.5f, (float)Math.Round(p.Y * 2f) * 0.5f, (float)Math.Round(p.Z * 2f) * 0.5f);
                else if (n % 4 == 2)
                    p.SetDim(n / 4 % 3, (float)Math.Round(p.GetDim(n / 4 % 3) * 2f) * 0.5f - (n / 12 % 2 == 0 ? 0f : 1e-5f));
                places[n] = new Vector4(p, 0f);
            }

            Vector4[] says = AskTrim(device, text, places);
            int others = 0, flat = 0;
            double worst = 0.0, first = says[0].Z;
            foreach (Vector4 one in says)
            {
                others += one.Y != 0f ? 1 : 0;
                worst = Math.Max(worst, one.X);
                flat += one.Z == first ? 1 : 0;
            }

            int before = Instructions(text, "PSWas", "ps_5_0"), after = Instructions(text, "PSNow", "ps_5_0");
            AskTrim(device, text, places, null, "CSWas");
            double msWas = _trimMs;
            AskTrim(device, text, places, null, "CSNow");
            double msNow = _trimMs;
            Judge(used && others == 0 && flat < count / 100 && after * 2 < before, "the edge of the wet is moved by the same noise with shared corners: of " + count + " places " + others
                + " get another number (furthest apart " + N(worst, "G3") + "), in " + after + " instructions where it was " + before + "; on this device " + N(msNow * 1e6 / count, "0.0") + " ms a million places where it was "
                + N(msWas * 1e6 / count, "0.0") + (used ? "" : "; but the overlay does not ask it so"));
        }

        // FallLeftGround as it was, with nine Loads: what the one with four Gathers is held against.
        private const string GroundLoads = @"
float FallLeftGroundLoads(float3 place, float3 normal, uint way)
{
    float said = 0.0, rest = 1.0;
    [loop] for (uint map = way * 2; map < way * 2 + 2 && rest > 0.0; map++)
    {
        [branch] if (fallLies[map].x > 0.5)
        {
            float4 from = float4(place + normal * fallLies[map].y, 1.0);
            float3 at = float3(dot(fallMap[map * 3], from), dot(fallMap[map * 3 + 1], from), dot(fallMap[map * 3 + 2], from));
            float2 in_ = min(at.xy, FALL_PLACES - at.xy);
            float trust = saturate((min(in_.x, in_.y) - 1.0) * 0.1) * rest;
            [branch] if (trust > 0.0)
            {
                int2 middle = (int2)at.xy;
                float2 off = at.xy - middle - 0.5;
                float3 x = float3(0.5 * (0.5 - off.x) * (0.5 - off.x), 0.75 - off.x * off.x, 0.5 * (0.5 + off.x) * (0.5 + off.x));
                float3 y = float3(0.5 * (0.5 - off.y) * (0.5 - off.y), 0.75 - off.y * off.y, 0.5 * (0.5 + off.y) * (0.5 + off.y));
                float got = 0.0;
                [unroll] for (int n = 0; n < 3; n++)
                {
                    float3 tops = float3(FallGround.Load(int4(middle + int2(-1, n - 1), map, 0)), FallGround.Load(int4(middle + int2(0, n - 1), map, 0)), FallGround.Load(int4(middle + int2(1, n - 1), map, 0)));
                    got += dot(tops > at.z ? 0.0 : x, 1.0) * (n == 0 ? y.x : n == 1 ? y.y : y.z);
                }

                said += trust * got;
                rest -= trust;
            }
        }
    }

    return said + max(rest, 0.0);
}
";

        private static int Times(string text, string word)
        {
            int times = 0;
            for (int at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + word.Length, StringComparison.Ordinal))
                times++;
            return times;
        }

        // The maps of the ground, read by four Gathers: on maps of rough ground with holes in it, a fine and a coarse one for the mean way and for straight down,
        // at places all over them and past their ends, the same share as nine Loads give.
        private static void GroundGathers(Device device)
        {
            Vector3D camera = BlocksCamera;
            Vector3 up = Vector3.Normalize(new Vector3(0.2f, 0.9f, -0.3f)), east = Vector3.Normalize(Vector3.Cross(up, new Vector3(0.1f, 0.3f, 0.9f))), north = Vector3.Cross(up, east);
            var state = new FallShadow.State { Camera = camera, CameraThen = camera, Keeps = 1f };
            var random = new Random(9041);
            for (int way = 0; way < FallShadow.Ways; way++)
            {
                Vector2 lean = way == FallShadow.Straight ? Vector2.Zero : new Vector2(0.6f, -0.25f);
                state.Goes[way] = (east * lean.X + north * lean.Y - up) * 8f;
                for (int m = 0; m < 2 && way != FallShadow.Falling; m++)
                {
                    var high = new float[RainTops.Side * RainTops.Side];
                    for (int n = 0; n < high.Length; n++)
                        high[n] = random.Next(4) == 0 ? RainTops.None : (float)(random.NextDouble() * 12.0 - 6.0);
                    state.Grounds[way * 2 + m] = new FallShadow.Ground { High = high, Place = m == 0 ? 1f : 4f, At = camera + (Vector3D)(east * 3.3f + up * 0.7f), East = east, North = north, Up = up, Lean = lean, FirstX = -RainTops.Side / 2, FirstY = -RainTops.Side / 2 };
                }
            }

            string both = Sky.NewText + ShaderText.Get("FallLeft.hlsl") + GroundLoads;
            string text = both + TrimAsks + @"
[numthreads(64, 1, 1)]
void CSTrimCheck(uint3 id : SV_DispatchThreadID)
{
    float3 place = TrimAsk[id.x * 2].xyz, normal = TrimAsk[id.x * 2 + 1].xyz;
    float2 now = float2(FallLeftGround(place, normal, FALL_LASTING), FallLeftGround(place, normal, FALL_STRAIGHT));
    float2 was = float2(FallLeftGroundLoads(place, normal, FALL_LASTING), FallLeftGroundLoads(place, normal, FALL_STRAIGHT));
    TrimSays[id.x * 2] = float4(now, was);
    bool knows;
    TrimSays[id.x * 2 + 1] = float4(FallLeft(place, normal, true, knows), 0.0, 0.0, 0.0);
}
";
            const int count = 1 << 17;
            var places = new Vector4[2 * count];
            for (int n = 0; n < count; n++)
            {
                // (Out to 300 m: past the end of the fine map, 64 m, and of the coarse one, 256 m. Every fourth close by, where the fine one is.)
                double reach = n % 4 == 0 ? 75.0 : 300.0;
                Vector3 at = east * (float)((random.NextDouble() * 2.0 - 1.0) * reach) + north * (float)((random.NextDouble() * 2.0 - 1.0) * reach) + up * (float)(random.NextDouble() * 16.0 - 8.0);
                Vector3 normal = Vector3.Normalize(up + east * (float)(random.NextDouble() - 0.5) + north * (float)(random.NextDouble() - 0.5));
                places[2 * n] = new Vector4(at, 0f);
                places[2 * n + 1] = new Vector4(normal, 0f);
            }

            FallShadow.Release();
            FallShadow.Send(device, device.ImmediateContext, state);
            Vector4[] says;
            try
            {
                says = AskTrim(device, text, places, context => FallShadow.Bind(context.ComputeShader));
            }
            finally
            {
                FallShadow.Unbind(device.ImmediateContext.ComputeShader);
                FallShadow.Release();
            }

            int others = 0, part = 0, none = 0, all = 0;
            double worst = 0.0, sum = 0.0;
            for (int n = 0; n < count; n++)
            {
                Vector4 one = says[2 * n];
                others += one.X != one.Z || one.Y != one.W ? 1 : 0;
                worst = Math.Max(worst, Math.Max(Math.Abs(one.X - one.Z), Math.Abs(one.Y - one.W)));
                part += one.X > 0.001f && one.X < 0.999f ? 1 : 0;
                none += one.X <= 0.001f ? 1 : 0;
                all += one.X >= 0.999f ? 1 : 0;
                sum += says[2 * n + 1].X;
            }

            string alone = both + "\nfloat4 PSNow(float4 q : Q) : SV_Target { return FallLeftGround(q.xyz, float3(0.0, 1.0, 0.0), (uint)q.w); }\nfloat4 PSWas(float4 q : Q) : SV_Target { return FallLeftGroundLoads(q.xyz, float3(0.0, 1.0, 0.0), (uint)q.w); }\n";
            int before = Instructions(alone, "PSWas", "ps_5_0"), after = Instructions(alone, "PSNow", "ps_5_0"), gathers, loads;
            using (ShaderBin.Built code = ShaderBin.Compile(alone, "PSNow", "ps_5_0"))
            {
                string listing = code.Bytecode.Disassemble();
                gathers = Times(listing, "gather4");
                loads = Times(listing, "ld_indexable");
            }

            Judge(others == 0 && gathers == 4 && loads == 0 && part > count / 10 && none > 100 && all > count / 100, "the maps of the ground are read by " + gathers + " Gathers and " + loads + " Loads where it was nine Loads: of " + count
                + " places, " + part + " of them at an edge, " + none + " dry and " + all + " open, " + others + " get another share (furthest apart " + N(worst, "G3") + "); " + after + " instructions where it was " + before
                + " (the whole answer on the mean " + N(sum / count, "0.000") + ")");
        }

        // FallProjectedExposure as it was, by the table every time: the cell of every grid, three rows of the table read for each, and the depth only looked
        // up after. What the one that goes by the surface's own rows is held against. (FallNewCover and FallDepthOpen are still there, for the drops.)
        private const string ExposureByTable = @"
float FallProjectedExposureWas(float3 place, float3 normal, int own, int count)
{
    float through = 1.0;
    float stands = own < 0 ? 1.0 : fallStands[max(0,own)].w;
    [loop] for (int e = 0; e < count && through > 0.0; e++)
    {
        float3 cell = FallInCells(e, place);
        [branch] if (own >= 0 && e == max(own, 0))
        {
            float3 n = FallTurned(e, normal) / fallSpeed[e].w;
            cell += n * 0.03125;
            [loop] for (int i = 0; i < 3 && FallLevelAt(e, cell) > 0; ++i)
                cell += n * 0.125;
        }
        float weight = e == own ? 1.0 : min(stands, fallStands[e].w);
        if (FallNewCover(e, cell, FallUp(e, fallGoes[FALL_LASTING].xyz))) return 0.0;
        [branch] if (weight > 0.01)
            through *= lerp(1.0, FallDepthOpen(e, cell, 0, 0.0), weight);
    }
    return through;
}

// (Whose surface it is, as FallLeftBlocks finds it.)
int TrimOwner(float3 place, float3 normal, bool lands)
{
    int count = (int)(fallHead.x + 0.5), own = -1;
    bool held = false;
    [loop] for (int g = 0; g < count && !lands && !held; g++)
    {
        float3 cell = FallInCells(g, place);
        [branch] if (all(cell > -0.4) && all(cell < fallBox[g].xyz + 0.4))
        {
            held = FallLevelAt(g, cell - normalize(FallTurned(g, normal)) * 0.0625) > 0;
            own = own < 0 || held ? g : own;
        }
    }
    return own;
}
";

        private static int[] OccupiedOf(Made grid)
        {
            var cells = new List<int>();
            for (int n = 0; n < grid.Cells.Length / 2; n++)
                if ((grid.Cells[2 * n] | grid.Cells[2 * n + 1]) != 0)
                    cells.Add(n);
            return cells.ToArray();
        }

        private static Vector3 OfCell(Made grid, Vector3D cell, Vector3D camera)
        {
            return (Vector3)(Vector3D.Transform((cell - 0.5 + (Vector3D)grid.Min) * grid.Size, grid.World) - camera);
        }

        // The surface's own rows for the lasting maps, on six grids at once: a hall, a bridge, a small ship, a large one under way, and two roofs, one of which has
        // blocks not yet surveyed that lie outside its old box. Every answer against the one the table gave; then the camera and the ship move on, and nothing may
        // be drawn again for that.
        private static void SeenRows(Device device)
        {
            DeviceContext context = device.ImmediateContext;
            Made[] grids = MadeGrids(out FallShadow.Blocks packed);
            FallShadow.State state = StateOf(grids, packed, BlocksCamera, BlocksFalls);
            for (int n = 0; n < grids.Length; n++)
                state.Grids[n].Occupied = OccupiedOf(grids[n]);
            const int Ship = 3, Roof = 4, Bridge = 1;
            state.Grids[Ship].Mobile = true;
            state.Grids[Bridge].Stands = 0.4f;

            // (Both without what keeps a face from standing in its own way, which came after: ShelterCheck.Ribs.cs has that.)
            string both = WithBars(ShaderText.Get("RainDirections.hlsl")) + ShaderText.Get("FallLeft.hlsl", "#define FALL_BY_MAPS\n#define WS_SHELTER_TEST 16") + ExposureByTable;
            string text = Sky.NewText + both + TrimAsks + @"
[numthreads(64, 1, 1)]
void CSTrimCheck(uint3 id : SV_DispatchThreadID)
{
    float4 place = TrimAsk[id.x * 2];
    float3 normal = TrimAsk[id.x * 2 + 1].xyz;
    bool lands = place.w > 0.5, knows;
    int own = TrimOwner(place.xyz, normal, lands), count = (int)(fallHead.x + 0.5);
    TrimSays[id.x * 2] = float4(FallProjectedExposure(place.xyz, normal, own, count), FallProjectedExposureWas(place.xyz, normal, own, count), own, FallLeft(place.xyz, normal, lands, knows));
    TrimSays[id.x * 2 + 1] = 0.0;
}
[numthreads(64, 1, 1)]
void CSNow(uint3 id : SV_DispatchThreadID)
{
    float4 place = TrimAsk[id.x * 2];
    TrimSays[id.x * 2] = FallProjectedExposure(place.xyz, TrimAsk[id.x * 2 + 1].xyz, (int)TrimAsk[id.x * 2 + 1].w, (int)(fallHead.x + 0.5));
}
[numthreads(64, 1, 1)]
void CSWas(uint3 id : SV_DispatchThreadID)
{
    float4 place = TrimAsk[id.x * 2];
    TrimSays[id.x * 2] = FallProjectedExposureWas(place.xyz, TrimAsk[id.x * 2 + 1].xyz, (int)TrimAsk[id.x * 2 + 1].w, (int)(fallHead.x + 0.5));
}
";
            // Places on the faces of every grid, in the air and on the ground all round, and under the blocks that are not yet surveyed.
            const int count = 1 << 17, under = 4096;
            var places = new Vector4[2 * count];
            var random = new Random(40117);
            Vector3 up = Vector3.Normalize(-BlocksFalls);
            for (int n = 0; n < count; n++)
            {
                if (n < under)
                {
                    // (Under the new cover, up to three cells below it, moved to where the rain that the cover stops would have come down.)
                    double below = 0.5 + random.NextDouble() * 3.0;
                    var cell = new Vector3D(9.0 + random.NextDouble() * 2.0, 1.0 - below, 2.0 + random.NextDouble() * 4.0);
                    Vector3 at = OfCell(grids[Roof], cell, BlocksCamera);
                    Vector3 local = (Vector3)Vector3D.TransformNormal((Vector3D)up, MatrixD.Invert(grids[Roof].World));
                    at -= (Vector3)Vector3D.TransformNormal((Vector3D)(new Vector3(local.X / local.Y, 0f, local.Z / local.Y) * (float)(below * 2.5)), grids[Roof].World);
                    places[2 * n] = new Vector4(at, 1f);
                    places[2 * n + 1] = new Vector4(Vector3.Up, 0f);
                }
                else if (n % 2 == 0)
                {
                    Made grid = grids[n / 2 % grids.Length];
                    var p = new Vector3D(random.NextDouble() * (grid.Dims.X + 2) - 1, random.NextDouble() * (grid.Dims.Y + 2) - 1, random.NextDouble() * (grid.Dims.Z + 2) - 1);
                    int axis = n / 12 % 6;
                    Vector3 face = (axis % 3 == 0 ? Vector3.Right : axis % 3 == 1 ? Vector3.Up : Vector3.Forward) * (axis < 3 ? 1f : -1f);
                    // (Every third on a face of a cell itself, where a block's own face is.)
                    if (n % 3 == 0)
                        p.SetDim(axis % 3, Math.Round(p.GetDim(axis % 3)));
                    places[2 * n] = new Vector4(OfCell(grid, p, BlocksCamera), n % 14 == 0 ? 1f : 0f);
                    places[2 * n + 1] = new Vector4((Vector3)Vector3D.TransformNormal((Vector3D)face, grid.World), 0f);
                }
                else
                {
                    places[2 * n] = new Vector4((float)(random.NextDouble() * 140.0 - 70.0), (float)(random.NextDouble() * 80.0 - 12.0), (float)(random.NextDouble() * 140.0 - 70.0), 1f);
                    places[2 * n + 1] = new Vector4(Vector3.Up, 0f);
                }
            }

            Action<DeviceContext> bind = c =>
            {
                FallShadow.Bind(c.ComputeShader);
                RainDirections.BindMaps(c.ComputeShader);
                RainDirections.BindSeen(c.ComputeShader);
            };
            try
            {
                // First with no new blocks: most of the places that will lie under them are in the rain.
                FallShadow.Release();
                FallShadow.Send(device, context, state);
                RainDirections.Bake(device, state, state.Count);
                Vector4[] says = AskTrim(device, text, places, bind);
                int open = 0;
                for (int n = 0; n < under; n++)
                    open += says[2 * n].X > 0.5f && says[2 * n].Y > 0.5f ? 1 : 0;

                // (Four cells more along the roof's own x, past the end of its box of eight, not yet in its map.)
                state.Grids[Roof].Guard = true;
                state.Grids[Roof].CoverMin = new Vector3(8, 1, 0);
                state.Grids[Roof].CoverMax = new Vector3(12, 2, 8);
                FallShadow.Release();
                FallShadow.Send(device, context, state);
                int first = RainDirections.Bake(device, state, state.Count), again = RainDirections.Bake(device, state, state.Count);
                says = AskTrim(device, text, places, bind);
                string stood = Apart(says, count, under, out bool same, out int coverWet);
                // (How long each takes on this device, with whose surface each place is handed to it: every third on the hall's, the rest on nothing's.)
                var timed = (Vector4[])places.Clone();
                for (int n = 0; n < count; n++)
                    timed[2 * n + 1].W = says[2 * n].Z;
                AskTrim(device, text, timed, bind, "CSWas");
                double msWas = _trimMs;
                AskTrim(device, text, timed, bind, "CSNow");
                double msNow = _trimMs;

                // With the roof that has the new blocks counting for nothing yet (it has only just come to rest): they keep the rain off all the same.
                state.Grids[Roof].Stands = 0f;
                FallShadow.Send(device, context, state);
                int lighter = RainDirections.Bake(device, state, state.Count);
                says = AskTrim(device, text, places, bind);
                Apart(says, count, under, out bool sameLight, out int coverWetLight);
                state.Grids[Roof].Stands = 1f;

                // The camera goes on, and the ship: the same places of the world, and of the ship, are asked again from where the camera is now.
                var by = new Vector3D(5.5, 1.25, -3.75);
                var shipBy = new Vector3D(7.0, 0.0, 2.5);
                state.Camera = state.CameraThen = BlocksCamera + by;
                grids[Ship].World.Translation += shipBy;
                state.Grids[Ship].WorldInv = MatrixD.Invert(grids[Ship].World);
                FallShadow.Send(device, context, state);
                int moved = RainDirections.Bake(device, state, state.Count);
                for (int n = 0; n < count; n++)
                    places[2 * n] -= new Vector4((Vector3)by, 0f);
                says = AskTrim(device, text, places, bind);
                string went = Apart(says, count, under, out bool sameMoved, out int coverWetMoved);

                Judge(same && sameLight && coverWet + coverWetLight + coverWetMoved == 0 && open > under / 2 && first >= state.Count && again == 0,
                    "six grids by the surface's own rows, one under way and one with new blocks outside its old box: " + stood + "; rain gets past the new blocks at " + coverWet
                    + " of " + under + " places under them (" + open + " of which were in the rain before there were any), and at " + coverWetLight + " while their grid counts for nothing yet (" + first + " maps drawn, then " + again
                    + "); on this device " + N(msNow * 1e6 / count, "0.000") + " ms a million places where it was " + N(msWas * 1e6 / count, "0.000"));
                Judge(sameMoved && moved == 0 && lighter == 0, "the camera and the ship move on: " + went + "; maps drawn again for that " + moved + ", and for a grid's standing " + lighter);
            }
            finally
            {
                context.ComputeShader.SetConstantBuffer(RainDirections.SeenSlot, null);
                RainDirections.Unbind(context.ComputeShader);
                FallShadow.Unbind(context.ComputeShader);
                FallShadow.Release();
            }

            // What the shader is: nothing of the table read for a surface, and how much shorter.
            string alone = Sky.NewText + both + "\nfloat4 PSNow(float4 q : Q) : SV_Target { return FallProjectedExposure(q.xyz, float3(0.0, 1.0, 0.0), (int)q.w, (int)(fallHead.x + 0.5)); }\n"
                + "float4 PSWas(float4 q : Q) : SV_Target { return FallProjectedExposureWas(q.xyz, float3(0.0, 1.0, 0.0), (int)q.w, (int)(fallHead.x + 0.5)); }\n";
            int before = Instructions(alone, "PSWas", "ps_5_0"), after = Instructions(alone, "PSNow", "ps_5_0"), table, tableWas;
            using (ShaderBin.Built code = ShaderBin.Compile(alone, "PSNow", "ps_5_0"))
                table = Times(code.Bytecode.Disassemble(), ", t122.");
            using (ShaderBin.Built code = ShaderBin.Compile(alone, "PSWas", "ps_5_0"))
                tableWas = Times(code.Bytecode.Disassemble(), ", t122.");
            Judge(table == 0 && tableWas > 0, "a surface reads the table of the maps " + table + " times for each grid where it was " + tableWas + " (" + after + " instructions, " + before + " before)");
        }

        // How far the two answers are apart over all the places, in words; whether that is near enough to the same; and at how many of the places under the new cover any rain is let by.
        private static string Apart(Vector4[] says, int count, int under, out bool same, out int coverWet)
        {
            int others = 0, far = 0, dry = 0, part = 0, owned = 0;
            double worst = 0.0;
            coverWet = 0;
            for (int n = 0; n < count; n++)
            {
                Vector4 one = says[2 * n];
                double apart = Math.Abs(one.X - one.Y);
                others += one.X != one.Y ? 1 : 0;
                far += apart > 0.01 ? 1 : 0;
                worst = Math.Max(worst, apart);
                dry += one.Y <= 0f ? 1 : 0;
                part += one.Y > 0f && one.Y < 1f ? 1 : 0;
                owned += one.Z >= 0f ? 1 : 0;
                if (n < under && (one.X != 0f || one.Y != 0f))
                    coverWet++;
            }

            // (A place that lies on the very line between two texels of a map, or two steps of its depth, may fall to the other side by the last bit of its number.)
            same = far <= count / 2000 && dry > count / 50 && part > count / 200 && owned > count / 50;
            return "of " + count + " places (" + dry + " dry, " + part + " under something that lets some by, " + owned + " on a grid of their own) " + others + " get another share, " + far + " of them by more than a hundredth (most " + N(worst, "G3") + ")";
        }

        // Places for a surface to ask about: on the faces of every grid and a cell beyond them (every third on a face of a cell itself, some as the ground would ask),
        // and in the air and on the ground all round, a few of them high over everything.
        private static Vector4[] SurfacePlaces(Made[] grids, int seed, int count)
        {
            var places = new Vector4[2 * count];
            var random = new Random(seed);
            for (int n = 0; n < count; n++)
            {
                if (n % 2 == 0)
                {
                    Made grid = grids[n / 2 % grids.Length];
                    var p = new Vector3D(random.NextDouble() * (grid.Dims.X + 2) - 1, random.NextDouble() * (grid.Dims.Y + 2) - 1, random.NextDouble() * (grid.Dims.Z + 2) - 1);
                    int axis = n / 12 % 6;
                    Vector3 face = (axis % 3 == 0 ? Vector3.Right : axis % 3 == 1 ? Vector3.Up : Vector3.Forward) * (axis < 3 ? 1f : -1f);
                    if (n % 3 == 0)
                        p.SetDim(axis % 3, Math.Round(p.GetDim(axis % 3)));
                    places[2 * n] = new Vector4(OfCell(grid, p, BlocksCamera), n % 14 == 0 ? 1f : 0f);
                    places[2 * n + 1] = new Vector4((Vector3)Vector3D.TransformNormal((Vector3D)face, grid.World), 0f);
                }
                else
                {
                    places[2 * n] = new Vector4((float)(random.NextDouble() * 140.0 - 70.0), n % 16 == 1 ? (float)(90.0 + random.NextDouble() * 30.0) : (float)(random.NextDouble() * 80.0 - 12.0), (float)(random.NextDouble() * 140.0 - 70.0), n % 4 == 1 ? 0f : 1f);
                    places[2 * n + 1] = new Vector4(Vector3.Up, 0f);
                }
            }

            return places;
        }

        // (`game`: the text the game's own shaders have, which has no lines in it at all: Overlay.hlsli, FALL_BY_MAPS.)
        private static string BlocksText(int mode, bool game = false)
        {
            return Sky.NewText + ShaderText.Get("RainDirections.hlsl") + ShaderText.Get("FallLeft.hlsl", (game ? "#define FALL_BY_MAPS" : "#define WS_FACE_TEST") + "\n#define WS_SHELTER_TEST " + mode) + TrimAsks + @"
[numthreads(64, 1, 1)]
void CSTrimCheck(uint3 id : SV_DispatchThreadID)
{
    float4 place = TrimAsk[id.x * 2];
    bool knows;
    float left = FallLeftBlocks(place.xyz, TrimAsk[id.x * 2 + 1].xyz, place.w > 0.5, true, knows);
    TrimSays[id.x * 2] = float4(left, knows ? 1.0 : 0.0, 0.0, 0.0);
    TrimSays[id.x * 2 + 1] = 0.0;
}
float4 PSBlocks(float4 q : Q) : SV_Target { bool knows; return FallLeftBlocks(q.xyz, float3(0.0, 1.0, 0.0), q.w > 0.5, true, knows); }
";
        }

        // With the maps of the fall wanted and not to be had (RainDirections.Safe): no line is gone along through the blocks, and nowhere is wetter than the lines would have it.
        private static void NoLines(Device device)
        {
            DeviceContext context = device.ImmediateContext;
            Made[] grids = MadeGrids(out FallShadow.Blocks packed);
            FallShadow.State state = StateOf(grids, packed, BlocksCamera, BlocksFalls);
            state.Grids[1].Stands = 0.4f;
            const int count = 1 << 16;
            Vector4[] places = SurfacePlaces(grids, 77003, count);
            string lines = BlocksText(0), none = BlocksText(RainDirections.Safe, true), noneThen = BlocksText(RainDirections.Safe);
            Action<DeviceContext> bind = c => FallShadow.Bind(c.ComputeShader);
            try
            {
                string told = "";
                bool good = true;
                for (int round = 0; round < 2; round++)
                {
                    // (First with what is kept of each grid's ways ready, then before any of it is: then a grid's own box is all that is known.)
                    for (int n = 0; n < grids.Length; n++)
                    {
                        var paths = new RainPaths(grids[n].Dims);
                        paths.Step(packed, grids[n].AtX, long.MaxValue);
                        state.Grids[n].Paths = round == 0 ? paths.Ready : null;
                    }

                    FallShadow.Release();
                    FallShadow.Send(device, context, state);
                    Vector4[] traced = AskTrim(device, lines, places, bind);
                    double msLines = _trimMs;
                    Vector4[] safe = AskTrim(device, none, places, bind);
                    double msNone = _trimMs;
                    // (The same out of the text that has the lines in it as well, of which the game's is a shorter telling: not one answer may be another.)
                    Vector4[] then = AskTrim(device, noneThen, places, bind);
                    int apart = 0;
                    for (int n = 0; n < count; n++)
                        apart += safe[2 * n] != then[2 * n] ? 1 : 0;
                    int wetter = 0, known = 0, open = 0, openTraced = 0, high = 0, highOpen = 0, drier = 0;
                    for (int n = 0; n < count; n++)
                    {
                        float a = safe[2 * n].X, b = traced[2 * n].X;
                        wetter += a > b + 1e-5f ? 1 : 0;
                        drier += a < b - 0.5f ? 1 : 0;
                        known += safe[2 * n].Y != 0f ? 1 : 0;
                        open += a >= 1f ? 1 : 0;
                        openTraced += b >= 1f ? 1 : 0;
                        if (places[2 * n].Y > 85f)
                        {
                            high++;
                            highOpen += a >= 1f ? 1 : 0;
                        }
                    }

                    good &= apart == 0 && wetter == 0 && known == 0 && highOpen == high && high > 100 && (round == 1 || open > count / 8);
                    told += (round == 0 ? "" : "; before any of that is ready ") + wetter + " of " + count + " places are wetter than the lines have them, " + open + " are in the rain (" + openTraced + " by the lines), "
                        + drier + " dry that the lines have wet, " + highOpen + " of " + high + " high over everything are in the rain, " + known + " are said to be known, " + apart + " answers are not those of the text with the lines in it; on this device "
                        + N(msNone * 1e6 / count, "0.0") + " ms a million places (" + N(msLines * 1e6 / count, "0.0") + " by the lines)";
                }

                // And with no grid at all everything is in the rain.
                FallShadow.Release();
                FallShadow.Send(device, context, StateOf(new Made[0], packed, BlocksCamera, BlocksFalls));
                Vector4[] bare = AskTrim(device, none, places, bind);
                int shut = 0;
                for (int n = 0; n < count; n++)
                    shut += bare[2 * n].X != 1f ? 1 : 0;

                int loops, loopsLines, after, before;
                using (ShaderBin.Built code = ShaderBin.Compile(none, "PSBlocks", "ps_5_0"))
                using (var read = new ShaderReflection(code.Bytecode))
                {
                    loops = Times(code.Bytecode.Disassemble(), "endloop");
                    after = read.Description.InstructionCount;
                }

                using (ShaderBin.Built code = ShaderBin.Compile(lines, "PSBlocks", "ps_5_0"))
                using (var read = new ShaderReflection(code.Bytecode))
                {
                    loopsLines = Times(code.Bytecode.Disassemble(), "endloop");
                    before = read.Description.InstructionCount;
                }

                Judge(good && shut == 0 && loops <= 3 && loopsLines > loops, "with no maps of the fall and no lines: " + told + "; with no grid " + shut + " places are kept dry; built for that alone it has " + loops
                    + " loops (whose surface, each grid, off its own face) and " + after + " instructions, where the lines take " + loopsLines + " and " + before);
            }
            finally
            {
                FallShadow.Unbind(context.ComputeShader);
                FallShadow.Release();
            }
        }

        // A layout of the maps that does not fit: every grid keeps the map last drawn of it, by its own name and its own cells whatever slot it has come to, and a grid
        // that has changed since keeps the rain off everything under its box.
        private static void KeptMaps(Device device)
        {
            DeviceContext context = device.ImmediateContext;
            Made[] grids = MadeGrids(out FallShadow.Blocks packed);
            FallShadow.State state = StateOf(grids, packed, BlocksCamera, BlocksFalls);
            for (int n = 0; n < grids.Length; n++)
                state.Grids[n].Occupied = OccupiedOf(grids[n]);
            const int count = 1 << 16;
            Vector4[] places = SurfacePlaces(grids, 60421, count);
            string text = Sky.NewText + ShaderText.Get("RainDirections.hlsl") + ShaderText.Get("FallLeft.hlsl", "#define FALL_BY_MAPS\n#define WS_SHELTER_TEST 16") + TrimAsks + @"
[numthreads(64, 1, 1)]
void CSTrimCheck(uint3 id : SV_DispatchThreadID)
{
    float4 place = TrimAsk[id.x * 2];
    bool knows;
    float left = FallLeftBlocks(place.xyz, TrimAsk[id.x * 2 + 1].xyz, place.w > 0.5, true, knows);
    TrimSays[id.x * 2] = float4(left, knows ? 1.0 : 0.0, 0.0, 0.0);
    TrimSays[id.x * 2 + 1] = 0.0;
}
";
            Action<DeviceContext> bind = c =>
            {
                FallShadow.Bind(c.ComputeShader);
                RainDirections.BindMaps(c.ComputeShader);
                RainDirections.BindSeen(c.ComputeShader);
            };
            int limit = RainDirections.Limit;
            try
            {
                FallShadow.Release();
                FallShadow.Send(device, context, state);
                int first = RainDirections.Bake(device, state, state.Count);
                Vector4[] stood = AskTrim(device, text, places, bind);

                // The wind turns, and the layout it asks for does not fit: nothing is drawn, and every answer is as it was.
                RainDirections.Limit = 64;
                state.Goes[FallShadow.Lasting] = new Vector3(-6f, -7f, 2.5f);
                FallShadow.Send(device, context, state);
                int kept = RainDirections.Bake(device, state, state.Count);
                Vector4[] says = AskTrim(device, text, places, bind);
                int others = 0;
                for (int n = 0; n < count; n++)
                    others += says[2 * n].X != stood[2 * n].X ? 1 : 0;

                // Two grids change places in the list (the picture of the blocks stays as it is): each still has its own map.
                FallShadow.Grid moved = state.Grids[4];
                state.Grids[4] = state.Grids[5];
                state.Grids[5] = moved;
                FallShadow.Send(device, context, state);
                int swapped = RainDirections.Bake(device, state, state.Count);
                says = AskTrim(device, text, places, bind);
                int othersSwapped = 0;
                for (int n = 0; n < count; n++)
                    othersSwapped += says[2 * n].X != stood[2 * n].X ? 1 : 0;

                // The hall's blocks are no longer the ones its map was drawn of: its map is not gone by, and its whole box keeps the rain off. (With the wind as it was
                // at first, so that what its box keeps off can be held against what its map did: by another wind the box's shade lies elsewhere.)
                state.Goes[FallShadow.Lasting] = BlocksFalls;
                state.Grids[0].Occupied = (int[])state.Grids[0].Occupied.Clone();
                FallShadow.Send(device, context, state);
                int changed = RainDirections.Bake(device, state, state.Count);
                says = AskTrim(device, text, places, bind);
                int wetter = 0, drier = 0, underHall = 0, underHallWet = 0;
                MatrixD hall = MatrixD.Invert(grids[0].World);
                for (int n = 0; n < count; n++)
                {
                    wetter += says[2 * n].X > stood[2 * n].X ? 1 : 0;
                    drier += says[2 * n].X < stood[2 * n].X ? 1 : 0;
                    // (In the hall's box, off its rim.)
                    Vector3D cell = Vector3D.Transform(BlocksCamera + (Vector3D)new Vector3(places[2 * n].X, places[2 * n].Y, places[2 * n].Z), hall) / grids[0].Size + 0.5 - (Vector3D)grids[0].Min;
                    if (cell.X > 1 && cell.Y > 1 && cell.Z > 1 && cell.X < grids[0].Dims.X - 1 && cell.Y < grids[0].Dims.Y - 1 && cell.Z < grids[0].Dims.Z - 1)
                    {
                        underHall++;
                        underHallWet += says[2 * n].X != 0f ? 1 : 0;
                    }
                }

                // And what of the hall is not yet surveyed and lies outside its box keeps the rain off too, though the hall has no map to go by: places in the
                // very cells of four more along its roof, which were in the rain while there was nothing there.
                var beside = new Vector4[2 * 4096];
                var random = new Random(3319);
                for (int n = 0; n < beside.Length / 2; n++)
                {
                    var cell = new Vector3D(grids[0].Dims.X + 0.25 + random.NextDouble() * 3.5, grids[0].Dims.Y - 0.9 + random.NextDouble() * 0.8, 0.25 + random.NextDouble() * (grids[0].Dims.Z - 0.5));
                    beside[2 * n] = new Vector4(OfCell(grids[0], cell, BlocksCamera), 1f);
                    beside[2 * n + 1] = new Vector4(Vector3.Up, 0f);
                }

                Vector4[] bare = AskTrim(device, text, beside, bind);
                state.Grids[0].Guard = true;
                state.Grids[0].CoverMin = new Vector3(grids[0].Dims.X, grids[0].Dims.Y - 1, 0);
                state.Grids[0].CoverMax = new Vector3(grids[0].Dims.X + 4, grids[0].Dims.Y, grids[0].Dims.Z);
                FallShadow.Send(device, context, state);
                int pending = RainDirections.Bake(device, state, state.Count);
                Vector4[] covered = AskTrim(device, text, beside, bind);
                int besideOpen = 0, besideWet = 0;
                for (int n = 0; n < beside.Length / 2; n++)
                {
                    besideOpen += bare[2 * n].X > 0.5f ? 1 : 0;
                    besideWet += covered[2 * n].X != 0f ? 1 : 0;
                }

                state.Grids[0].Guard = false;
                Judge(pending == 0 && besideOpen > beside.Length / 16 && besideWet == 0, "and a grid that keeps no map keeps the rain off under its new blocks outside its box as well: of " + beside.Length / 2 + " places in them ("
                    + besideOpen + " in the rain before there were any) " + besideWet + " get any rain");

                // Room again: everything is drawn for the wind as it is now.
                RainDirections.Limit = limit;
                FallShadow.Send(device, context, state);
                int again = RainDirections.Bake(device, state, state.Count), settled = RainDirections.Bake(device, state, state.Count);
                Judge(first >= state.Count && kept == 0 && others == 0 && swapped == 0 && othersSwapped == 0 && changed == 0 && wetter == 0 && drier > 0 && underHall > 100 && underHallWet == 0 && again > 0 && settled == 0,
                    "a layout of the maps that does not fit keeps each grid's last map: " + others + " of " + count + " places answer otherwise after the wind has turned, " + othersSwapped + " after two grids have changed places in the list; with the hall's blocks changed "
                    + wetter + " are wetter and " + drier + " drier, and of " + underHall + " in its box " + underHallWet + " get any rain; maps drawn meanwhile " + (kept + swapped + changed) + ", and " + again + " once there is room again (then " + settled + ")");
            }
            finally
            {
                RainDirections.Limit = limit;
                context.ComputeShader.SetConstantBuffer(RainDirections.SeenSlot, null);
                RainDirections.Unbind(context.ComputeShader);
                FallShadow.Unbind(context.ComputeShader);
                FallShadow.Release();
            }
        }
    }
}
