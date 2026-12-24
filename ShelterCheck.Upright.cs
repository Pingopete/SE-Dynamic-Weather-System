using System;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class ShelterCheck
    {
        // Rain that falls dead straight on a grid that stands exactly upright: the line from a place goes along the borders of the parts of its cells. Right on such a border it once found neither the
        // part on the one side nor that on the other, and a lone spot under a sound roof was in the rain (FallSolidOnLine, FallTrace, and FallShadow.Asker.OnLine on the processor).
        private const string UprightQuestion = @"
StructuredBuffer<float4> ShadowAsk : register(t70);
RWStructuredBuffer<float4> ShadowSays : register(u0);
[numthreads(64, 1, 1)]
void CSShadowCheck(uint3 id : SV_DispatchThreadID)
{
    float3 place = ShadowAsk[id.x * 2].xyz, normal = ShadowAsk[id.x * 2 + 1].xyz;
    ShadowSays[id.x] = float4(FallReaches(place, FALL_NOW), FallReachesOn(place, normal, FALL_NOW), 1.0 - FallTrace(0, FallInCells(0, place), FallUp(0, fallGoes[FALL_NOW].xyz), false), 0.0);
}
";
        // (For how much the line itself costs.)
        private const string UprightCost = @"
StructuredBuffer<float4> ShadowAsk : register(t70);
RWStructuredBuffer<float4> ShadowSays : register(u0);
[numthreads(64, 1, 1)]
void CSShadowCheck(uint3 id : SV_DispatchThreadID)
{
    ShadowSays[id.x] = FallSolidOnLine(0, ShadowAsk[id.x * 2].xyz, ShadowAsk[id.x * 2 + 1].xyz, 0.0, 1e5);
}
";

        private static void Upright(bool hardware)
        {
            Say("Rain that falls dead straight on a grid that stands upright, asked for right on the borders of its parts:");
            Vector3D camera = BlocksCamera;
            using (ShaderBin.Built code = ShaderBin.Compile(Sky.NewText + UprightCost, "CSShadowCheck", "cs_5_0"))
            using (var read = new ShaderReflection(code.Bytecode))
                Say("         one line through the blocks: " + read.Description.InstructionCount + " instructions, " + read.Description.TempRegisterCount + " registers");

            using (var device = new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None))
                foreach (double size in new[] { 2.5, 0.5 })
                {
                    Made hall = New("hall", camera + new Vector3D(0, -2, 0), Vector3.Zero, size, new Vector3I(48, 12, 48), Vector3.Zero);
                    hall.Fill(new Vector3I(8, 0, 8), new Vector3I(39, 0, 39));
                    hall.Fill(new Vector3I(8, 9, 8), new Vector3I(39, 9, 39), TopLayer());
                    var packed = new FallShadow.Blocks { Cells = hall.Cells, X = 48, Y = 12, Z = 48 };
                    var random = new Random(3);
                    const int count = 16384;
                    var ask = new Vector4[2 * count];
                    var under = new bool[count];
                    for (int n = 0; n < count; n++)
                    {
                        // On the border along one of the two ways or along both, but for what a float leaves of it.
                        double Off() => n % 4 == 0 ? 0.0 : (random.NextDouble() - 0.5) * (n % 4 == 1 ? 1e-6 : n % 4 == 2 ? 1e-5 : 1e-4);
                        under[n] = n % 8 != 7;
                        double x = (under[n] ? random.Next(33, 160) : random.Next(2) == 0 ? random.Next(1, 31) : random.Next(162, 191)) * 0.25 + Off(), z = random.Next(33, 160) * 0.25 + Off();
                        if (n % 3 == 1) z += 0.1;
                        var cell = new Vector3D(x, 1.02 + random.NextDouble() * 7.5, z);
                        ask[2 * n] = new Vector4((Vector3)(Vector3D.Transform((cell - 0.5 + (Vector3D)hall.Min) * size, hall.World) - camera), 0f);
                        ask[2 * n + 1] = new Vector4(Vector3.Up, 0f);
                    }

                    foreach (float leans in new[] { 0f, 1e-6f, 1e-4f, 1e-3f, 1e-2f })
                    {
                        FallShadow.State state = StateOf(new[] { hall }, packed, camera, new Vector3(8f * leans, -8f, -5f * leans));
                        Vector4[] says = Put(device, state, ask, 1, out _, ShaderText.Get("FallLeft.hlsl") + UprightQuestion);
                        FallShadow.Asker its = FallShadow.Ask(state, MatrixD.CreateTranslation(camera), FallShadow.Falling);
                        int air = 0, face = 0, trace = 0, processor = 0, dry = 0;
                        for (int n = 0; n < count; n++)
                        {
                            var at = new Vector3(ask[2 * n].X, ask[2 * n].Y, ask[2 * n].Z);
                            float should = under[n] ? 0f : 1f;
                            dry += under[n] ? 1 : 0;
                            air += Math.Abs(says[n].X - should) > 0.01f ? 1 : 0;
                            face += Math.Abs(says[n].Y - should) > 0.01f ? 1 : 0;
                            trace += Math.Abs(says[n].Z - should) > 0.01f ? 1 : 0;
                            processor += Math.Abs(its.Reaches(at) - should) > 0.01f ? 1 : 0;
                        }

                        Judge(air + face + trace + processor == 0, "blocks of " + N(size) + " m, rain leaning by " + leans.ToString("0.######", Plain) + ": " + dry + " places under a roof are dry and " + (count - dry) + " beside it are not, but for "
                            + air + " in the air, " + face + " on a face, " + trace + " by the wet's own line and " + processor + " on the processor");
                    }
                }
        }
    }
}
