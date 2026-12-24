using System;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// For the parts of the test in the game that record everything (OneTest.cs): the light of the finished sky picture (after cloud, air, rain and drops are laid over the world, before the game's exposure and bloom) as the mean
    /// of each of 16 x 9 parts, every frame. The card works them out into a picture of 16 x 9 pixels, which is copied and read some frames later, when it is there: nothing is waited for, and a frame whose
    /// copy finds no free place is left out. Nothing here runs or is made outside those parts.
    /// </summary>
    internal static unsafe class FlashGrid
    {
        internal const int Wide = 16, Tall = 9;

        private const string Text = @"
Texture2D<float4> Shown : register(t1);
float4 PSFlashGrid(float4 at : SV_Position) : SV_Target
{
    uint wide, tall;
    Shown.GetDimensions(wide, tall);
    float2 part = float2(wide, tall) / float2(16, 9), from = floor(at.xy) * part;
    float sum = 0.0, bad = 0.0, most = 0.0;
    // 24 x 24 places of each part, the same ones in every frame.
    [loop] for (int y = 0; y < 24; y++)
        [loop] for (int x = 0; x < 24; x++)
        {
            float light = dot(Shown.Load(int3(from + part * (float2(x, y) + 0.5) / 24.0, 0)).rgb, float3(0.2126, 0.7152, 0.0722));
            bool sound = (asuint(light) & 0x7F800000u) != 0x7F800000u;
            sum += sound ? light : 0.0;
            most = max(most, sound ? light : 0.0);
            bad += sound ? 0.0 : 1.0;
        }
    return float4(sum / 576.0, most, bad, 1);
}";

        internal static void Shaders(System.Collections.Generic.List<string[]> into) { into.Add(new[] { Text, "PSFlashGrid", "ps_5_0" }); }

        private static readonly string[] Names = Name();
        private static Device _device;
        private static PixelShader _shader;
        private static Texture2D _parts;
        private static RenderTargetView _target;
        private static readonly Texture2D[] Copies = new Texture2D[8];
        private static readonly Query[] Done = new Query[8];
        private static readonly long[] Of = new long[8];        // the frame it is of; 0: free
        private static int _missed;
        private static bool _failed;

        private static string[] Name()
        {
            var names = new string[Wide * Tall / 6];
            for (int n = 0; n < names.Length; n++)
                names[n] = "light_x1000 from part " + n * 6;        // (row by row from the top left; six to a line)
            return names;
        }

        /// <summary>On the drawing thread, with the sky finished: `into` is the list being written (its vertex shader and states are those of a pass over the whole picture).</summary>
        internal static void Take(Device device, DeviceContext into, RenderTargetView finished)
        {
            if (!PerfTrace.TakingFlash)
            {
                if (_device != null)
                    Release();
                return;
            }

            if (_failed)
                return;
            try
            {
                if (!ReferenceEquals(_device, device))
                    Make(device);
                Read(device.ImmediateContext);
                int free = Array.IndexOf(Of, 0L);
                if (free < 0)
                {
                    _missed++;
                    return;
                }

                using (Texture2D world = finished.ResourceAs<Texture2D>())
                {
                    if (world.Description.SampleDescription.Count != 1 || (world.Description.BindFlags & BindFlags.ShaderResource) == 0)
                        throw new NotSupportedException("the finished picture cannot be read");
                    using (var view = new ShaderResourceView(device, world, new ShaderResourceViewDescription { Format = finished.Description.Format, Dimension = SharpDX.Direct3D.ShaderResourceViewDimension.Texture2D, Texture2D = { MipLevels = 1 } }))
                    {
                        into.OutputMerger.SetBlendState(null);
                        into.OutputMerger.SetRenderTargets(_target);
                        into.Rasterizer.SetViewport(0, 0, Wide, Tall);
                        into.PixelShader.Set(_shader);
                        into.PixelShader.SetShaderResource(1, view);
                        into.Draw(3, 0);
                        into.PixelShader.SetShaderResource(1, null);
                        into.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    }
                }

                into.CopyResource(_parts, Copies[free]);
                into.End(Done[free]);
                Of[free] = PerfTrace.Frame;
            }
            catch (Exception ex)
            {
                _failed = true;
                PerfTrace.Put("missing", "flash picture");
                Plugin.Log("The test: the light of the picture could not be read; the rest is recorded. " + ex.Message);
                Release();
            }
        }

        private static void Read(DeviceContext reads)
        {
            for (int n = 0; n < Copies.Length; n++)
            {
                if (Of[n] == 0 || !reads.GetData(Done[n], AsynchronousFlags.DoNotFlush, out int ready) || ready == 0)
                    continue;
                DataBox box = reads.MapSubresource(Copies[n], 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                double whole = 0.0, bad = 0.0, most = 0.0;
                var six = new double[6];
                for (int part = 0; part < Wide * Tall; part++)
                {
                    float* one = (float*)((byte*)box.DataPointer + part / Wide * box.RowPitch) + part % Wide * 4;
                    six[part % 6] = one[0] * 1000.0;
                    whole += one[0];
                    most = Math.Max(most, one[1]);
                    bad += one[2];
                    if (part % 6 == 5)
                        PerfTrace.Put("flash", Names[part / 6], six[0], six[1], six[2], six[3], six[4], six[5], Of[n]);
                }

                reads.UnmapSubresource(Copies[n], 0);
                PerfTrace.Put("flash_whole", "light_x1000,brightest,not_numbers,frames_missed", whole / (Wide * Tall) * 1000.0, most, bad, _missed, frame: Of[n]);
                Of[n] = 0;
            }
        }

        private static void Make(Device device)
        {
            Release();
            _device = device;
            using (ShaderBin.Built built = ShaderBin.Compile(Text, "PSFlashGrid", "ps_5_0"))
                _shader = new PixelShader(device, built.Bytecode);
            var shape = new Texture2DDescription { Width = Wide, Height = Tall, ArraySize = 1, MipLevels = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.RenderTarget };
            _parts = GpuMemory.Made(new Texture2D(device, shape), "FlashGrid.parts");
            _target = new RenderTargetView(device, _parts);
            shape.Usage = ResourceUsage.Staging;
            shape.BindFlags = BindFlags.None;
            shape.CpuAccessFlags = CpuAccessFlags.Read;
            for (int n = 0; n < Copies.Length; n++)
            {
                Copies[n] = new Texture2D(device, shape);
                Done[n] = new Query(device, new QueryDescription { Type = QueryType.Event });
            }
        }

        internal static void Again() { _failed = false; _missed = 0; }

        internal static void Release()
        {
            _shader?.Dispose();
            _target?.Dispose();
            _parts?.Dispose();
            _shader = null;
            _target = null;
            _parts = null;
            for (int n = 0; n < Copies.Length; n++)
            {
                Copies[n]?.Dispose();
                Done[n]?.Dispose();
                Copies[n] = null;
                Done[n] = null;
                Of[n] = 0;
            }

            _device = null;
        }

        /// <summary>
        /// For the check outside the game (tools\flash-record-check.ps1): a made-up finished picture whose light is known, brighter in every other frame, recorded the way the game's is (a list written, then
        /// carried out, and the copies read later). Returns the folder's recording name and what was wrong, if anything.
        /// </summary>
        internal static string Check(Device device, string folder, int frames)
        {
            const string whole = "float4 VSFlashCheck(uint n : SV_VertexID) : SV_Position { return float4(n == 2 ? 3 : -1, n == 1 ? 3 : -1, 0, 1); }";
            string said = PerfTrace.Start(folder, true);
            using (var built = ShaderBin.Compile(whole, "VSFlashCheck", "vs_5_0"))
            using (var vs = new VertexShader(device, built.Bytecode))
            using (var picture = new Texture2D(device, new Texture2DDescription { Width = 640, Height = 360, ArraySize = 1, MipLevels = 1, Format = Format.R11G11B10_Float, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource }))
            using (var target = new RenderTargetView(device, picture))
            using (var list = new DeviceContext(device))
            {
                for (int n = 0; n < frames; n++)
                {
                    PerfTrace.Next(System.Diagnostics.Stopwatch.GetTimestamp(), System.Diagnostics.Stopwatch.GetTimestamp(), 0);
                    float light = (n & 1) == 0 ? 0.5f : 0.4f;
                    list.ClearRenderTargetView(target, new SharpDX.Mathematics.Interop.RawColor4(light, light, light, 1f));
                    list.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
                    list.VertexShader.Set(vs);
                    Take(device, list, target);
                    using (CommandList done = list.FinishCommandList(false))
                        device.ImmediateContext.ExecuteCommandList(done, true);
                    device.ImmediateContext.Flush();
                    PerfTrace.Put("shadow_maps", "turn_of_8,good_by_game,good,age_4,age_5,drawn_again", n % 8, (n & 1) == 0 ? 63 : 47, 63, n, n, 0);
                    PerfTrace.Put("near_grid", "ride_m", 100 + n);
                    System.Threading.Thread.Sleep(3);
                }
            }

            string stopped = PerfTrace.Stop("stop");
            Take(device, null, null);
            return _failed ? "FAULT: could not read" : _device != null ? "FAULT: something is kept after the recording" : said + " " + stopped;
        }
    }
}
