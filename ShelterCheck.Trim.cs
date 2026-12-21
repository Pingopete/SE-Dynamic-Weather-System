using System;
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
        private static Vector4[] AskTrim(Device device, string text, Vector4[] places, Action<DeviceContext> bind = null)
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
            using (ShaderBin.Built code = ShaderBin.Compile(text, "CSTrimCheck", "cs_5_0"))
            using (var shader = new ComputeShader(device, code.Bytecode))
            {
                context.ComputeShader.Set(shader);
                bind?.Invoke(context);
                context.ComputeShader.SetShaderResource(70, askView);
                context.ComputeShader.SetUnorderedAccessView(0, saysView);
                context.Dispatch((count + 63) / 64, 1, 1);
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
            Judge(used && others == 0 && flat < count / 100 && after * 2 < before, "the edge of the wet is moved by the same noise with shared corners: of " + count + " places " + others
                + " get another number (furthest apart " + N(worst, "G3") + "), in " + after + " instructions where it was " + before + (used ? "" : "; but the overlay does not ask it so"));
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
    }
}
