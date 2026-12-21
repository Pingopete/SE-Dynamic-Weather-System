using System;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Optional comparison only. One page per occupied cell of the main stationary
    // grid. Reuse the index while its immutable geometry survives. Recompute
    // exposure with this frame's wind, occluders and camera-facing sides.
    internal static class RainFaces
    {
        internal const int Selector = 15;
        private const int PagesSlot = 87, ValuesSlot = 89;
        private const int PageLimit = 4096;
        private static uint[] _layout, _seen;
        private static int _grid, _owner, _pages;
        private static Vector3I _size;
        private static Vector3 _right, _up, _forward;
        private static float _tanX, _tanY;
        private static Vector3 _eye, _r, _u, _f;
        private static float _radius;
        private static bool _culled;
        private static ComputeShader _bake;
        private static Buffer _indices, _values;
        private static ShaderResourceView _indexView, _valueView;
        private static UnorderedAccessView _write;
        private static bool _failed;
        internal static bool Ready { get; private set; }
        internal static bool Allocated => _bake != null || _failed || _seen != null || RainPixels.Allocated;

        // A hint for selecting pages once at the beginning of the fixed-view
        // test. Turning away cannot produce a stale sample. A cell without
        // a page takes the reference path.
        internal static void View(Vector3 right, Vector3 up, Vector3 forward, float tanX, float tanY)
        {
            _right = right;
            _up = up;
            _forward = forward;
            _tanX = tanX;
            _tanY = tanY;
        }

        internal static void Observe(FallShadow.State state)
        {
            _seen = null;
            if (state.Keeps <= 0f || state.Goes[FallShadow.Lasting].LengthSquared() < 1e-6f)
                return;
            for (int i = 0; i < FallShadow.GridsNow; i++)
            {
                ref FallShadow.Grid g = ref state.Grids[i];
                if (g.Paths == null || g.Velocity.LengthSquared() > 0.01f || g.Paths.Length <= (_seen?.Length ?? 0))
                    continue;
                _seen = g.Paths;
                _grid = i;
                _size = g.Dims;
                _eye = (Vector3)(Vector3D.Transform(state.CameraThen, g.WorldInv) / g.Size - (Vector3D)g.Min);
                _r = (Vector3)Vector3D.TransformNormal(_right, g.WorldInv);
                _u = (Vector3)Vector3D.TransformNormal(_up, g.WorldInv);
                _f = (Vector3)Vector3D.TransformNormal(_forward, g.WorldInv);
                _radius = (float)(150.0 / g.Size) + 1f;
            }
        }

        private static unsafe void Layout(Device device)
        {
            bool cull = _tanX > 0f && _tanY > 0f;
            if (_layout == _seen && _owner == _grid && _culled == cull)
                return;
            FreeMaps();
            _owner = _grid;
            _culled = cull;
            int cells = _seen.Length;
            var index = new uint[1 + cells + Math.Min(cells, PageLimit)];
            index[0] = (uint)_owner + 1;
            for (int cell = 0; cell < cells && _pages < PageLimit; cell++)
            {
                if ((_seen[cell] & 4096u) != 0)
                    continue;
                if (cull)
                {
                    var p = new Vector3(cell % _size.X, cell / _size.X % _size.Y, cell / (_size.X * _size.Y)) - _eye;
                    float depth = Vector3.Dot(p, _f) + 1f;
                    if (depth < 0f || p.LengthSquared() > _radius * _radius ||
                        Math.Abs(Vector3.Dot(p, _r)) > depth * _tanX + 1f ||
                        Math.Abs(Vector3.Dot(p, _u)) > depth * _tanY + 1f)
                        continue;
                }
                index[1 + cells + _pages] = (uint)cell;
                index[1 + cell] = (uint)++_pages;
            }
            if (_pages > 0)
            {
                fixed (uint* ptr = index)
                    _indices = GpuMemory.Made(new Buffer(device, (IntPtr)ptr, new BufferDescription(
                        index.Length * 4, ResourceUsage.Immutable, BindFlags.ShaderResource, CpuAccessFlags.None,
                        ResourceOptionFlags.BufferStructured, 4)), "RainFaces.pages");
                _indexView = new ShaderResourceView(device, _indices);
                _values = GpuMemory.Made(new Buffer(device, new BufferDescription(
                    _pages * 3 * 32 * 32 * 4, ResourceUsage.Default, BindFlags.ShaderResource | BindFlags.UnorderedAccess,
                    CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4)), "RainFaces.coverage");
                _write = new UnorderedAccessView(device, _values);
                _valueView = new ShaderResourceView(device, _values);
            }
            _layout = _seen;
        }

        internal static void Bind(CommonShaderStage stage)
        {
            stage.SetShaderResource(PagesSlot, Ready ? _indexView : null);
            stage.SetShaderResource(ValuesSlot, Ready ? _valueView : null);
        }

        internal static int Frame(Device device, int trial)
        {
            try
            {
                if (Ready)
                {
                    Ready = false;
                    Bind(device.ImmediateContext.PixelShader);
                }
                if (!PerfTrace.TestingFaces)
                {
                    Release();
                    return trial == Selector ? 0 : trial;
                }
                bool mapped = false;
                if (!_failed && _seen != null)
                {
                    Prepare(device);
                    if (trial == Selector && _pages != 0)
                    {
                        var context = device.ImmediateContext;
                        GpuTime.Open(context);
                        Bake(context);
                        GpuTime.Close(context, "block rain map");
                        mapped = true;
                    }
                }
                PerfTrace.Put("rain_faces", "active,grid,pages,width,height,depth",
                    mapped ? 1 : 0, _owner, _pages, _size.X, _size.Y, _size.Z);
                RainPixels.Frame(device, mapped);
                return mapped ? Selector : 0;
            }
            catch (Exception ex)
            {
                Release();
                _failed = true;
                Plugin.Log("Block wetness comparison reverted to pixel traces. " + ex);
                return 0;
            }
            finally
            {
                // Require a fresh observation even when there was no shadow update.
                _seen = null;
            }
        }

        internal static void Prepare(Device device)
        {
            if (_bake == null)
            {
                using (var code = ShaderBin.Compile(ShaderText.Get("RainFaces.hlsl"), "CSRainFaces", "cs_5_0"))
                    _bake = new ComputeShader(device, code.Bytecode);
            }
            Layout(device);
        }

        internal static void Bake(DeviceContext context)
        {
            var stage = context.ComputeShader;
            try
            {
                FallShadow.Bind(stage);
                stage.SetShaderResource(PagesSlot, _indexView);
                stage.SetUnorderedAccessView(0, _write);
                stage.Set(_bake);
                context.Dispatch(4, 4, _pages * 3);
            }
            finally
            {
                stage.SetUnorderedAccessView(0, null);
                stage.SetShaderResource(PagesSlot, null);
                FallShadow.Unbind(stage);
                stage.Set(null);
            }
            Ready = true;
        }

        private static void FreeMaps()
        {
            Ready = false;
            _layout = null;
            _pages = 0;
            _write?.Dispose();
            _valueView?.Dispose();
            _indexView?.Dispose();
            _values?.Dispose();
            _indices?.Dispose();
            _write = null;
            _valueView = _indexView = null;
            _values = _indices = null;
        }

        internal static void Release()
        {
            RainPixels.Release();
            FreeMaps();
            _bake?.Dispose();
            _bake = null;
            _failed = false;
            _tanX = _tanY = 0f;
            _seen = null;
        }
    }
}
