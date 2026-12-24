using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static partial class SnowDeepDraw
    {
        /// <summary>What the sheet of this frame is drawn from, for others that go by its height: the frame of measure (that of before while a new one is not ready), its numbers, heights, ground and marks. False: there is no sheet.</summary>
        internal static bool Drawn(out SnowFrame frame, out Buffer numbers, out ShaderResourceView tops, out ShaderResourceView ground, out ShaderResourceView marks)
        {
            Laying now = _drawn;
            frame = now?.Frame;
            numbers = now?.Numbers;
            tops = now?.Tops;
            ground = now?.Ground;
            marks = now?.Marks;
            return frame != null && frame.Fade > 0f && numbers != null && tops != null && ground != null && marks != null;
        }

        /// <summary>Up to where the sheet stands as high as the snow lies, metres.</summary>
        internal static float Whole(SnowFrame frame) => Ends(frame) * (EndFrom / EndTo);

        /// <summary>From where the sheet is wholly down again, metres.</summary>
        internal static float Ends(SnowFrame frame) => Math.Min(EndTo * frame.Far, EndMost);
    }

    /// <summary>
    /// How high the 3D snow stands, for every effect that goes by a height of its own: above all the snow blown along the ground (Sky.cs, OverLayer and Drift), and the flakes in it (PSRainMap).
    /// docs-research/refactor/snow3d/EFFECTS.md goes through all of them.
    ///
    /// Those effects had the ground from a survey of one height to each 12.5 metres (NearGround). Where the snow has a shape they now go by its own surface, and by how the wind goes over that: Snow3dStands.hlsl makes a small
    /// picture of both once a frame from the sheet's own maps, with the sheet's own fading, and SnowStands.hlsli reads it. It is made only in a frame that has snow in the air over the ground, when the sky is
    /// drawn (Run); with 3D snow off, or none near by, nothing here runs or is held, and the shaders that draw are the ones there were before.
    ///
    /// The processor asks too: how thick the blown snow is where the camera and the character stand (visor, sound, what lands on things). For that a place or two of the picture come back from the card some frames later,
    /// and nobody waits for them (Over).
    /// </summary>
    internal static class SnowDeepStands
    {
        internal const int Slot = 61, NumbersSlot = 3;
        private const int Cells = 160, Slices = 3, Asks = 2, Turns = 4;
        private static float Cell(int k) => 0.125f * (1 << (2 * k));

        [StructLayout(LayoutKind.Sequential)]
        private struct Part { public Vector4 Wind; public Vector4I Low0, Low1, Low2; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Vector4I { public int X, Y, Z, W; public Vector4I(int x, int y) { X = x; Y = y; Z = W = 0; } }

        [StructLayout(LayoutKind.Sequential)]
        private struct Read { public Vector4 East, North, Up, Low0, Low1, Low2; }

        private static Device _device;
        private static Texture2D _picture;
        private static ShaderResourceView _view;
        private static UnorderedAccessView _into;
        private static Buffer _part, _read;
        private static ComputeShader _shader;
        private static SamplerState _round, _clamped;
        private static bool _made;                  // the picture is of this frame

        /// <summary>For the checks: the way the wind goes, along the frame's axes, in place of the weather's.</summary>
        internal static Vector2? TestWind;

        internal static void Shaders(List<string[]> into)
        {
            into.Add(new[] { ShaderText.Get("Snow3dStands.hlsl"), "CSSnowStands", "cs_5_0" });
        }

        /// <summary>Each frame, before anything of it is drawn: the picture there is belongs to the frame before.</summary>
        internal static void Begin(DeviceContext immediate)
        {
            _made = false;
            if (_picture != null)
                Hear(immediate);
        }

        /// <summary>The picture is of this frame: what draws may go by it (Bind).</summary>
        internal static bool Made => _made;

        /// <summary>Drawing thread, on the list the sky is drawn with, when there is snow in the air over the ground: the picture of this frame. Whether there is any snow with a shape to go by.</summary>
        internal static bool Run(Device device, DeviceContext context)
        {
            _made = false;
            if (!SnowDeep.On || !SnowDeepDraw.Drawn(out SnowFrame frame, out Buffer numbers, out ShaderResourceView tops, out ShaderResourceView ground, out ShaderResourceView marks))
                return false;
            if (!ReferenceEquals(device, _device) || _picture == null)
                Make(device);

            var eye = new Vector2(frame.Eye.X, frame.Eye.Y);
            Vector2 wind = TestWind ?? Flat(frame.WayIn(WeatherState.WindDirection));
            var low = new Vector4I[Slices];
            var from = new Vector4[Slices];
            for (int k = 0; k < Slices; k++)
            {
                // (Whole places of the world: as the camera goes the picture's places stand still, and nothing swims.)
                float t = Cell(k);
                low[k] = new Vector4I((int)Math.Floor(eye.X / t) - Cells / 2, (int)Math.Floor(eye.Y / t) - Cells / 2);
                from[k] = new Vector4(low[k].X * t - eye.X, low[k].Y * t - eye.Y, 1f / (Cells * t), 0f);
            }

            var part = new Part { Wind = new Vector4(wind, 0f, 0f), Low0 = low[0], Low1 = low[1], Low2 = low[2] };
            var read = new Read
            {
                East = new Vector4(frame.East, Math.Min(SnowDeepDraw.Ends(frame) + 2f, (0.5f * Cells - 2f) * Cell(Slices - 1))), North = new Vector4(frame.North, 0f), Up = new Vector4(frame.Up, 0f), Low0 = from[0], Low1 = from[1], Low2 = from[2],
            };
            context.UpdateSubresource(ref part, _part);
            context.UpdateSubresource(ref read, _read);

            ComputeShaderStage card = context.ComputeShader;
            Buffer[] had = card.GetConstantBuffers(0, 2);
            SamplerState[] samplers = card.GetSamplers(0, 2);
            card.SetConstantBuffer(0, numbers);
            card.SetConstantBuffer(1, _part);
            card.SetSampler(0, _round);
            card.SetSampler(1, _clamped);
            card.SetShaderResource(0, ground);
            card.SetShaderResource(1, marks);
            card.SetShaderResource(6, tops);
            card.SetUnorderedAccessView(0, _into);
            card.Set(_shader);
            context.Dispatch(Cells / 8, Cells / 8, Slices);
            card.SetUnorderedAccessView(0, null);
            card.SetShaderResource(0, null);
            card.SetShaderResource(1, null);
            card.SetShaderResource(6, null);
            for (int n = 0; n < 2; n++)
            {
                card.SetConstantBuffer(n, had[n]);
                card.SetSampler(n, samplers[n]);
                had[n]?.Dispose();
                samplers[n]?.Dispose();
            }

            Ask(device, context, frame, low[0], low[1]);
            _made = true;
            return true;
        }

        private static Vector2 Flat(Vector3 way)
        {
            var flat = new Vector2(way.X, way.Y);
            float long_ = flat.Length();
            return long_ > 1e-3f ? flat / long_ : new Vector2(1f, 0f);
        }

        internal static void Bind(PixelShaderStage stage, bool on)
        {
            stage.SetConstantBuffer(NumbersSlot, on ? _read : null);
            stage.SetShaderResource(Slot, on ? _view : null);
        }

        // ---- the processor's own asking ----------------------------------------------------------------------------

        // What the card has said of one place: how high the snow stands there, in frame metres, and the rest as in the picture.
        private sealed class Known
        {
            public SnowFrame Frame;
            public Vector2 At;
            public float High, Share, Wake, Gain;
            public long Ticks;
        }

        private sealed class Asking { public SnowFrame Frame; public Vector2[] At = new Vector2[Asks]; public long Ticks; }

        private static readonly Texture2D[] Backs = new Texture2D[Turns];
        private static readonly Query[] Done = new Query[Turns];
        private static readonly Asking[] Waiting = new Asking[Turns];
        private static readonly Known[] Said = new Known[Asks];
        private static int _turn;
        private static Vector3D _feet;              // where the character's feet were last asked for (game thread)
        private static long _feetTicks;
        private static readonly object Gate = new object();

        private static void Ask(Device device, DeviceContext context, SnowFrame frame, Vector4I near, Vector4I wide)
        {
            if (Waiting[_turn] != null)
                return;             // (the card is so far behind: another frame)
            if (Done[_turn] == null)
                Done[_turn] = new Query(device, new QueryDescription { Type = QueryType.Event });
            if (Backs[_turn] == null)
                Backs[_turn] = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
                {
                    Width = Asks, Height = 1, MipLevels = 1, ArraySize = 1, Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read,
                }), "SnowDeepStands.back[]");
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            Vector3D feet;
            lock (Gate)
                feet = _feet != Vector3D.Zero && now - _feetTicks < System.Diagnostics.Stopwatch.Frequency ? _feet : frame.Camera;
            var asking = new Asking { Frame = frame, Ticks = now };
            for (int n = 0; n < Asks; n++)
            {
                Vector3 at = n == 0 ? frame.Eye : frame.In(feet);
                bool close = Math.Max(Math.Abs(at.X - frame.Eye.X), Math.Abs(at.Y - frame.Eye.Y)) < 9.5f;
                float t = Cell(close ? 0 : 1);
                Vector4I low = close ? near : wide;
                int x = MathHelper.Clamp((int)Math.Floor(at.X / t) - low.X, 0, Cells - 1), y = MathHelper.Clamp((int)Math.Floor(at.Y / t) - low.Y, 0, Cells - 1);
                asking.At[n] = new Vector2((low.X + x + 0.5f) * t, (low.Y + y + 0.5f) * t);
                context.CopySubresourceRegion(_picture, close ? 0 : 1, new ResourceRegion(x, y, 0, x + 1, y + 1, 1), Backs[_turn], 0, n);
            }

            context.End(Done[_turn]);
            Waiting[_turn] = asking;
            _turn = (_turn + 1) % Turns;
        }

        private static unsafe void Hear(DeviceContext immediate)
        {
            // (The oldest first; one that is not there yet is asked for again in the next frame. One not there after a second is let go of: it would count for nothing, and were the list it was asked with
            // never carried out, no later one would ever be heard.)
            for (int n = 0; n < Turns; n++)
            {
                int turn = (_turn + n) % Turns;
                Asking of = Waiting[turn];
                if (of == null)
                    continue;
                if (!immediate.GetData(Done[turn], AsynchronousFlags.DoNotFlush, out int ready) || ready == 0)
                {
                    if (System.Diagnostics.Stopwatch.GetTimestamp() - of.Ticks < System.Diagnostics.Stopwatch.Frequency)
                        return;
                    Waiting[turn] = null;
                    continue;
                }

                SharpDX.DataBox box = immediate.MapSubresource(Backs[turn], 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);       // (the card has been past it: nothing waits)
                if (box.DataPointer == IntPtr.Zero)
                    return;
                try
                {
                    var from = (ushort*)box.DataPointer;
                    for (int k = 0; k < Asks; k++)
                    {
                        float High(int at) => VRageMath.PackedVector.HalfUtils.Unpack(from[4 * k + at]);
                        float share = High(1), per = share > 0.004f ? 1f / share : 0f;
                        Said[k] = new Known { Frame = of.Frame, At = of.At[k], High = of.Frame.Eye.Z + High(0) * per, Share = per > 0f ? Math.Min(share, 1f) : 0f, Wake = High(2) * per, Gain = High(3) * per, Ticks = of.Ticks };
                    }
                }
                finally
                {
                    immediate.UnmapSubresource(Backs[turn], 0);
                    Waiting[turn] = null;
                }
            }
        }

        /// <summary>Where the character's feet are (any thread): asked of the card with the next picture.</summary>
        internal static void Feet(Vector3D at)
        {
            if (!WeatherState.Snow3D)
                return;
            lock (Gate)
            {
                _feet = at;
                _feetTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            }
        }

        /// <summary>
        /// How high a place in the world is over the snow, metres, as the card said some frames ago of a place within three metres of it. `share`: how much of it is to be gone by, 0 to 1 (0: nothing is known, or there is no
        /// snow with a shape); `wake` and `gain` as in the picture. Any thread; it never waits.
        /// </summary>
        internal static float Over(Vector3D place, out float share, out float wake, out float gain)
        {
            share = wake = gain = 0f;
            if (!SnowDeep.On)
                return 0f;
            Known best = null;
            float least = 9f;
            Vector3 at = Vector3.Zero;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int n = 0; n < Asks; n++)
            {
                Known one = System.Threading.Volatile.Read(ref Said[n]);
                if (one == null || one.Share <= 0f || now - one.Ticks > System.Diagnostics.Stopwatch.Frequency)
                    continue;
                Vector3 p = one.Frame.In(place);
                float off = (new Vector2(p.X, p.Y) - one.At).LengthSquared();
                if (off >= least)
                    continue;
                least = off;
                best = one;
                at = p;
            }

            if (best == null)
                return 0f;
            share = best.Share;
            wake = best.Wake;
            gain = best.Gain;
            return at.Z - best.High;
        }

        // ---- made and let go of ------------------------------------------------------------------------------------

        private static void Make(Device device)
        {
            Release();
            _device = device;
            using (ShaderBin.Built built = ShaderBin.Compile(ShaderText.Get("Snow3dStands.hlsl"), "CSSnowStands", "cs_5_0"))
                _shader = new ComputeShader(device, built.Bytecode);
            _picture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = Cells, Height = Cells, MipLevels = 1, ArraySize = Slices, Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            }), "SnowDeepStands.picture");
            _view = new ShaderResourceView(device, _picture);
            _into = new UnorderedAccessView(device, _picture);
            Buffer Numbers(int size, string name) => GpuMemory.Made(new Buffer(device, new BufferDescription(size, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), name);
            _part = Numbers(Marshal.SizeOf(typeof(Part)), "SnowDeepStands.part");
            _read = Numbers(Marshal.SizeOf(typeof(Read)), "SnowDeepStands.read");
            SamplerState Look(TextureAddressMode sides) => new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear, AddressU = sides, AddressV = sides, AddressW = TextureAddressMode.Clamp, ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue,
            });
            _round = Look(TextureAddressMode.Wrap);
            _clamped = Look(TextureAddressMode.Clamp);
        }

        internal static void Release()
        {
            _made = false;
            _device = null;
            SharpDX.Utilities.Dispose(ref _view);
            SharpDX.Utilities.Dispose(ref _into);
            SharpDX.Utilities.Dispose(ref _picture);
            SharpDX.Utilities.Dispose(ref _part);
            SharpDX.Utilities.Dispose(ref _read);
            SharpDX.Utilities.Dispose(ref _shader);
            SharpDX.Utilities.Dispose(ref _round);
            SharpDX.Utilities.Dispose(ref _clamped);
            for (int n = 0; n < Turns; n++)
            {
                SharpDX.Utilities.Dispose(ref Backs[n]);
                SharpDX.Utilities.Dispose(ref Done[n]);
                Waiting[n] = null;
            }

            for (int n = 0; n < Asks; n++)
                Said[n] = null;
            _turn = 0;
        }
    }
}
