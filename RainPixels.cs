using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using SharpDX.Direct3D11;
using SharpDX.Mathematics.Interop;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // For /ws perf pixels, which is gone (Shaders\FallLeft.hlsl, FALL_BY_MAPS), and still the place where a fourth target is put beside the game's three: WetKept.cs. Attach a private fourth colour target after each
    // geometry pass has bound the main G-buffer. Rasterisation, clipping and
    // depth testing decide which fragment is counted. No pixel shader UAV.
    internal static class RainPixels
    {
        private static Func<object, DeviceContext> _legacy, _instance;
        private static FieldInfo _main, _targets;
        private static PropertyInfo _depth, _binding, _dsv;
        private static long _session;
        private static int _slot;
        private static bool _failed;
        private static Capture _capture;
        private static volatile Capture _drawing;
        internal static bool Allocated => _session != 0;
        internal static bool Supported { get; private set; }

        internal static void Install(Harmony harmony, Type stage2, Func<object, DeviceContext> fromPass, Func<object, DeviceContext> fromRc)
        {
            try
            {
                var old = AccessTools.TypeByName("VRageRender.MyGBufferPass");
                var buffer = AccessTools.TypeByName("VRage.Render11.Resources.MyGBuffer");
                _main = AccessTools.Field(buffer, "Main");
                _targets = AccessTools.Field(buffer, "GbufferRtvs");
                _depth = AccessTools.Property(buffer, "DepthStencil");
                _binding = AccessTools.Property(_depth.PropertyType, "Dsv");
                _dsv = AccessTools.Property(_binding.PropertyType, "Dsv");
                if (_main == null || _targets?.FieldType != typeof(RenderTargetView[]) || _dsv?.PropertyType != typeof(DepthStencilView)
                    || AccessTools.Field(old, "GBuffer") == null || AccessTools.Field(stage2, "m_gbuffer") == null)
                    throw new MissingMemberException("Unknown geometry layout");
                _legacy = fromPass;
                _instance = fromRc;
                // MyRenderingPass.Begin is too early. Its derived Begin sets
                // the render targets after returning from the base method.
                harmony.Patch(AccessTools.DeclaredMethod(old, "Begin"), postfix: new HarmonyMethod(typeof(RainPixels), nameof(Legacy)));
                harmony.Patch(AccessTools.DeclaredMethod(stage2, "BeginDraw"), postfix: new HarmonyMethod(typeof(RainPixels), nameof(Instance)));
                Supported = true;
            }
            catch (Exception ex) { Plugin.Log("Rain pixel diagnostic unavailable. " + ex); }
        }

        private static void Legacy(object __instance, object ___GBuffer) => Bind(0, __instance, ___GBuffer);
        private static void Instance(object RC, object ___m_gbuffer) => Bind(1, RC, ___m_gbuffer);

        private static void Bind(int pass, object owner, object buffer)
        {
            Capture c = _drawing;
            if (c == null && WetKept.Wants)
            {
                WetKept.Attach(pass == 0 ? _legacy : _instance, owner, buffer);
                return;
            }
            if (c == null || !ReferenceEquals(buffer, c.Main) || PerfTrace.PixelSession != _session) return;
            try
            {
                DeviceContext rc = (pass == 0 ? _legacy : _instance)(owner);
                rc.OutputMerger.SetTargets(c.Depth, c.Targets[pass]);
                Interlocked.Increment(ref c.Binds[pass]);
            }
            catch (Exception ex) { c.Error = ex.Message; }
        }

        // The game's own three colour targets for what is solid, and their depth, as they are now. (Also for WetKept.cs, which adds one of its own to them.)
        internal static bool MainTargets(out object main, out RenderTargetView[] targets, out DepthStencilView depth)
        {
            main = null;
            targets = null;
            depth = null;
            if (!Supported) return false;
            main = _main.GetValue(null);
            if (main == null) return false;
            targets = (RenderTargetView[])_targets.GetValue(main);
            depth = (DepthStencilView)_dsv.GetValue(_binding.GetValue(_depth.GetValue(main)));
            return targets?.Length == 3 && depth != null && targets[0] != null && targets[1] != null && targets[2] != null;
        }

        // The previous frame has been submitted before the next frame's
        // update. Only one snapshot or pending read at a time. Skip a slot
        // if the GPU is behind, never stall a frame waiting for the result.
        internal static void Frame(Device device, bool mapped)
        {
            long session = PerfTrace.PixelSession;
            if (session != _session)
            {
                Release();
                _session = session;
            }
            if (session == 0 || _failed) return;
            try
            {
                var rc = device.ImmediateContext;
                var finished = _drawing;
                _drawing = null;
                if (finished != null) finished.Count(rc);
                if (_capture != null && !_capture.Read(rc)) return;
                double elapsed = PerfTrace.Ms(Stopwatch.GetTimestamp() - session);
                int slot = (int)(elapsed / 500);
                if (!mapped || slot < 2 || slot >= 14 || slot <= _slot) return;
                _slot = slot;
                var main = _main.GetValue(null);
                var targets = (RenderTargetView[])_targets.GetValue(main);
                var depth = (DepthStencilView)_dsv.GetValue(_binding.GetValue(_depth.GetValue(main)));
                if (targets?.Length != 3 || depth == null || targets[0] == null || targets[1] == null || targets[2] == null)
                    throw new InvalidOperationException("Unexpected main geometry targets");
                if (_capture == null)
                {
                    _capture = new Capture();
                    _capture.Create(device, main, targets, depth);
                }
                _capture.Start(rc, main, targets, depth);
                _drawing = _capture;
            }
            catch (Exception ex)
            {
                _drawing = null;
                _failed = true;
                PerfTrace.Put("pixel_error", ex.Message.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' '));
                Plugin.Log("Rain pixel capture stopped. " + ex);
            }
        }

        internal static void Release()
        {
            _drawing = null;
            _capture?.Dispose();
            _capture = null;
            _session = 0;
            _slot = 0;
            _failed = false;
        }

        internal sealed class Capture : IDisposable
        {
            internal object Main;
            internal DepthStencilView Depth;
            internal readonly RenderTargetView[][] Targets = new RenderTargetView[2][];
            internal readonly int[] Binds = new int[2];
            internal volatile string Error;
            private readonly Texture2D[] _image = new Texture2D[2];
            private readonly ShaderResourceView[] _view = new ShaderResourceView[2];
            private Buffer _bins, _read;
            private UnorderedAccessView _output;
            private ComputeShader _count;
            private Query _done;
            private int _width, _height;
            private long _frame;
            private bool _pending;

            internal void Create(Device device, object main, RenderTargetView[] targets, DepthStencilView depth)
            {
                Main = main;
                Depth = depth;
                Texture2DDescription desc;
                using (var picture = targets[0].ResourceAs<Texture2D>()) desc = picture.Description;
                if (desc.SampleDescription.Count != 1 || desc.ArraySize != 1 || desc.MipLevels != 1)
                    throw new NotSupportedException("Rain pixel capture needs single-sample geometry targets");
                _width = desc.Width;
                _height = desc.Height;
                desc.Format = SharpDX.DXGI.Format.R8_UNorm;
                desc.BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource;
                desc.OptionFlags = ResourceOptionFlags.None;
                for (int i = 0; i < 2; i++)
                {
                    _image[i] = GpuMemory.Made(new Texture2D(device, desc), "RainPixels.mask");
                    _view[i] = new ShaderResourceView(device, _image[i]);
                    Targets[i] = new[] { targets[0], targets[1], targets[2], new RenderTargetView(device, _image[i]) };
                }
                _bins = GpuMemory.Made(new Buffer(device, new BufferDescription(512, ResourceUsage.Default,
                    BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4)), "RainPixels.counts");
                _output = new UnorderedAccessView(device, _bins);
                _read = GpuMemory.Made(new Buffer(device, new BufferDescription { SizeInBytes = 512,
                    Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }), "RainPixels.read");
                _done = new Query(device, new QueryDescription { Type = QueryType.Event });
                using (var code = ShaderBin.Compile(ShaderText.Get("RainPixels.hlsl"), "CountRainPixels", "cs_5_0"))
                    _count = new ComputeShader(device, code.Bytecode);
            }

            internal void Start(DeviceContext rc, object main, RenderTargetView[] targets, DepthStencilView depth)
            {
                if (Main != main || Depth != depth || targets[0] != Targets[0][0] || targets[1] != Targets[0][1] || targets[2] != Targets[0][2])
                    throw new InvalidOperationException("Geometry targets changed during capture");
                _frame = PerfTrace.Frame;
                for (int i = 0; i < 2; i++)
                {
                    Binds[i] = 0;
                    rc.ClearRenderTargetView(Targets[i][3], new RawColor4());
                }
                PerfTrace.Put("pixel_capture", "width,height", _width, _height);
            }

            internal void Count(DeviceContext rc)
            {
                if (Error != null) throw new InvalidOperationException(Error);
                if (Binds[0] == 0 || Binds[1] == 0)
                {
                    PerfTrace.Put("pixel_error", "missing geometry pass", Binds[0], Binds[1], frame: _frame);
                    return;
                }
                var cs = rc.ComputeShader;
                rc.ClearUnorderedAccessView(_output, new RawInt4());
                try
                {
                    cs.SetShaderResource(0, _view[0]);
                    cs.SetShaderResource(1, _view[1]);
                    cs.SetUnorderedAccessView(0, _output);
                    cs.Set(_count);
                    rc.Dispatch((_width + 15) / 16, (_height + 15) / 16, 1);
                }
                finally
                {
                    cs.SetShaderResource(0, null);
                    cs.SetShaderResource(1, null);
                    cs.SetUnorderedAccessView(0, null);
                    cs.Set(null);
                }
                rc.CopyResource(_bins, _read);
                rc.End(_done);
                _pending = true;
            }

            internal unsafe bool Read(DeviceContext rc)
            {
                if (!_pending) return true;
                if (!rc.GetData(_done, AsynchronousFlags.DoNotFlush, out int ready) || ready == 0) return false;
                var data = rc.MapSubresource(_read, 0, MapMode.Read, MapFlags.None);
                try
                {
                    var bins = (uint*)data.DataPointer;
                    for (int pass = 0; pass < 2; pass++)
                    {
                        int start = 64 * pass;
                        for (int i = 1; i < 64; i++)
                            if (bins[start + i] != 0)
                                PerfTrace.Put("pixel_bins", pass == 0 ? "legacy" : "instanced", i, bins[start + i], frame: _frame);
                    }
                    PerfTrace.Put("pixel_result", "untagged,overdrawn,legacyBinds,instanceBinds",
                        bins[0], bins[64], Binds[0], Binds[1], frame: _frame);
                }
                finally { rc.UnmapSubresource(_read, 0); }
                _pending = false;
                return true;
            }

            public void Dispose()
            {
                for (int i = 0; i < 2; i++)
                {
                    // The other views and depth belong to the game.
                    Targets[i]?[3]?.Dispose();
                    _view[i]?.Dispose();
                    _image[i]?.Dispose();
                }
                _output?.Dispose();
                _bins?.Dispose();
                _read?.Dispose();
                _done?.Dispose();
                _count?.Dispose();
            }
        }
    }
}
