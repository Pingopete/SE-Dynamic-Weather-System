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
    }
}
