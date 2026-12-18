using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The conditions on the graphics card (Conditions.cs; read in shaders through Shaders\Conditions.hlsl, which says
    /// which numbers share a map): six maps of 512 by 256 with smaller copies, four half-sized numbers to a cell.
    ///
    /// The card is sent each step of the weather once, as the step is first needed, and mixes the two that the moment
    /// lies between by itself, so a step of the weather costs one sending (6.3 MB, every two minutes of the planet's time)
    /// and what is read moves on evenly from frame to frame.
    ///
    /// Nothing is made or sent until somebody asks. Whoever draws from the conditions does this each frame, on the render
    /// thread, before it sets up its own drawing:
    ///
    ///     using (ConditionsView now = Conditions.Take())      one view for the frame, for the processor's side and the card's
    ///     {
    ///         if (ConditionsCard.Run(device, context, now))
    ///             ConditionsCard.Bind(context.PixelShader);   maps t50 to t55 and sampler s5
    ///         ... draw ...
    ///         ConditionsCard.Unbind(context.PixelShader);
    ///     }
    ///
    /// Run changes the shaders, the pixel shader's maps 0 to 11 and constants 0, the targets and the view they are drawn
    /// through, and the raster, blend and depth states. An error in it is the caller's to catch: the part of the drawing that
    /// needs the conditions is the one that stops (Faults.cs), and Release lets go of what had been made.
    /// </summary>
    internal static unsafe class ConditionsCard
    {
        public const int FirstMap = 50, FirstSampler = 5;       // the places Conditions.hlsl reads them from, unless it is told of others
        public const int Copies = 6;

        // One step of the weather, as it was sent.
        private sealed class Sent
        {
            public long Number = -1;
            public long Used;
            public readonly Texture2D[] Map = new Texture2D[Conditions.Maps];
            public readonly ShaderResourceView[] View = new ShaderResourceView[Conditions.Maps];
        }

        // (Three: the two the moment lies between, and one to send the next into while both are in use.)
        private static readonly Sent[] Steps = { new Sent(), new Sent(), new Sent() };
        private static readonly Texture2D[] Shown = new Texture2D[Conditions.Maps];
        private static readonly RenderTargetView[] ShownTarget = new RenderTargetView[Conditions.Maps];
        private static readonly ShaderResourceView[] ShownView = new ShaderResourceView[Conditions.Maps];
        private static readonly ShaderResourceView[] MixFrom = new ShaderResourceView[Conditions.Maps * 2], NoMaps = new ShaderResourceView[Conditions.Maps * 2];
        private static VertexShader _corners;
        private static PixelShader _mix;
        private static Buffer _by;
        private static SamplerState _round;
        private static Device _device;
        private static long _old, _new, _uses;
        private static float _share;
        private static bool _made, _good;

        // How far the moment has to move from one step towards the next before the maps are mixed again: a step takes two
        // minutes as a rule, so this is about twice a second, and what changes each time is this share of what a step changes.
        private const float Finest = 1f / 256f;

        /// <summary>For the menu and the checks: how many steps have been sent, how often they have been mixed, and how long the last of each kept the render thread, milliseconds.</summary>
        public static int SentCount, MixCount;
        public static double SentMs, MixMs;

        /// <summary>True once the maps are there to be read (Run has run on this card since the last Release, with weather).</summary>
        public static bool Ready => _good;

        private static string Text => ShaderText.Get("Conditions.hlsl", "#define CONDITIONS_MIX 1");

        /// <summary>The shaders this draws with, for building ahead of time (Sky.Shaders).</summary>
        internal static void Shaders(List<string[]> into)
        {
            into.Add(new[] { Text, "VSConditions", "vs_5_0" });
            into.Add(new[] { Text, "PSConditions", "ps_5_0" });
        }

        /// <summary>
        /// Brings the maps up to the moment of `now`. Costs nothing to speak of unless the moment has moved on. False if the planet has
        /// no weather: there is then nothing to read. Render thread only; the state it leaves is said above.
        /// </summary>
        public static bool Run(Device device, DeviceContext context, ConditionsView now)
        {
            if (now == null || !now.Weather)
                return _good = false;

            Conditions.WantPacked();
            if (!_made || !ReferenceEquals(device, _device))
                Make(device);

            long old = now.Old.Number, next = now.New.Number;
            float share = old == next ? 0f : now.Share;
            if (_good && old == _old && next == _new && Math.Abs(share - _share) < Finest)
                return true;

            Sent from = Send(context, now.Old, null), to = next == old ? from : Send(context, now.New, from);
            Mix(context, from, to, share);
            _old = old;
            _new = next;
            _share = share;
            return _good = true;
        }

        /// <summary>Puts the maps and their sampler where Conditions.hlsl reads them. Of any kind of shader.</summary>
        public static void Bind(CommonShaderStage stage, int firstMap = FirstMap, int sampler = FirstSampler)
        {
            if (!_good)
                return;
            stage.SetShaderResources(firstMap, ShownView);
            stage.SetSampler(sampler, _round);
        }

        /// <summary>And takes them away again: they cannot be mixed while a shader still has them.</summary>
        public static void Unbind(CommonShaderStage stage, int firstMap = FirstMap)
        {
            for (int n = 0; n < Conditions.Maps; n++)
                stage.SetShaderResource(firstMap + n, null);
        }

        // The step's maps on the card: there already, or sent now into the place that has gone longest unused (but not `keep`).
        private static Sent Send(DeviceContext context, Conditions step, Sent keep)
        {
            Sent place = null;
            foreach (Sent one in Steps)
            {
                if (one.Number == step.Number)
                {
                    one.Used = ++_uses;
                    return one;
                }

                if (one != keep && (place == null || one.Used < place.Used))
                    place = one;
            }

            long began = Stopwatch.GetTimestamp();
            place.Number = -1;
            fixed (ushort* packed = step.Packed())
            {
                for (int n = 0; n < Conditions.Maps; n++)
                    context.UpdateSubresource(new DataBox((IntPtr)(packed + (long)n * Conditions.Count * 4), Conditions.Wide * 8, 0), place.Map[n], 0);
            }

            place.Number = step.Number;
            place.Used = ++_uses;
            SentCount++;
            SentMs = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
            return place;
        }

        private static void Mix(DeviceContext context, Sent from, Sent to, float share)
        {
            long began = Stopwatch.GetTimestamp();
            var by = new RawVector4(share, 0f, 0f, 0f);
            context.UpdateSubresource(ref by, _by);
            for (int n = 0; n < Conditions.Maps; n++)
            {
                MixFrom[n] = from.View[n];
                MixFrom[Conditions.Maps + n] = to.View[n];
            }

            Unbind(context.PixelShader);        // (nobody is to be reading what is about to be drawn into)
            context.InputAssembler.InputLayout = null;
            context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            context.VertexShader.Set(_corners);
            context.PixelShader.Set(_mix);
            context.PixelShader.SetConstantBuffer(0, _by);
            context.PixelShader.SetShaderResources(0, MixFrom);
            context.Rasterizer.State = null;
            context.Rasterizer.SetViewport(0, 0, Conditions.Wide, Conditions.Tall);
            context.OutputMerger.SetBlendState(null);
            context.OutputMerger.SetDepthStencilState(null);
            context.OutputMerger.SetRenderTargets((DepthStencilView)null, ShownTarget);
            context.Draw(3, 0);
            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
            context.PixelShader.SetShaderResources(0, NoMaps);
            foreach (ShaderResourceView view in ShownView)
                context.GenerateMips(view);
            MixCount++;
            MixMs = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
        }

        private static void Make(Device device)
        {
            Release();
            _device = device;
            try
            {
                // (Built on threads with a deep stack, as every shader here is, if they are not already kept: see ShaderBin.)
                var wanted = new List<string[]>();
                Shaders(wanted);
                string failed = ShaderBin.CompileEach(wanted);
                if (failed != null)
                    throw new InvalidOperationException("the conditions' shaders did not build: " + failed);
                using (ShaderBin.Built code = ShaderBin.Compile(wanted[0][0], wanted[0][1], wanted[0][2]))
                    _corners = new VertexShader(device, code.Bytecode);
                using (ShaderBin.Built code = ShaderBin.Compile(wanted[1][0], wanted[1][1], wanted[1][2]))
                    _mix = new PixelShader(device, code.Bytecode);

                var plain = new Texture2DDescription
                {
                    Width = Conditions.Wide, Height = Conditions.Tall, ArraySize = 1, MipLevels = 1, Format = Format.R16G16B16A16_Float,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                };
                Texture2DDescription shown = plain;
                shown.MipLevels = Copies;
                shown.BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget;
                shown.OptionFlags = ResourceOptionFlags.GenerateMipMaps;
                for (int n = 0; n < Conditions.Maps; n++)
                {
                    foreach (Sent step in Steps)
                    {
                        step.Map[n] = GpuMemory.Made(new Texture2D(device, plain), "ConditionsCard.step.Map[]");
                        step.View[n] = new ShaderResourceView(device, step.Map[n]);
                    }

                    Shown[n] = GpuMemory.Made(new Texture2D(device, shown), "ConditionsCard.Shown[]");
                    ShownView[n] = new ShaderResourceView(device, Shown[n]);
                    ShownTarget[n] = new RenderTargetView(device, Shown[n]);
                }

                _by = GpuMemory.Made(new Buffer(device, 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "ConditionsCard.by");
                _round = new SamplerState(device, new SamplerStateDescription
                {
                    Filter = Filter.MinMagMipLinear,
                    AddressU = TextureAddressMode.Wrap,
                    AddressV = TextureAddressMode.Clamp,
                    AddressW = TextureAddressMode.Clamp,
                    ComparisonFunction = Comparison.Never,
                    MaximumLod = float.MaxValue,
                });
                _made = true;
            }
            catch
            {
                Release();
                throw;
            }
        }

        /// <summary>Lets go of everything on the card. The next Run makes it again. (Sky.Release: the world left, another card, the plugin unloaded.)</summary>
        public static void Release()
        {
            _made = _good = false;
            foreach (Sent step in Steps)
            {
                step.Number = -1;
                for (int n = 0; n < Conditions.Maps; n++)
                {
                    Drop(ref step.View[n]);
                    Drop(ref step.Map[n]);
                }
            }

            for (int n = 0; n < Conditions.Maps; n++)
            {
                Drop(ref ShownView[n]);
                Drop(ref ShownTarget[n]);
                Drop(ref Shown[n]);
            }

            Array.Clear(MixFrom, 0, MixFrom.Length);
            Drop(ref _round);
            Drop(ref _by);
            Drop(ref _mix);
            Drop(ref _corners);
            _device = null;
        }

        private static void Drop<T>(ref T thing) where T : class, IDisposable
        {
            T old = thing;
            thing = null;
            try { old?.Dispose(); } catch { }
        }

        /// <summary>A line for the checks.</summary>
        internal static string Says()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} steps sent (the last in {1:0.00} ms), mixed {2} times (the last in {3:0.00} ms of this thread)", SentCount, SentMs, MixCount, MixMs);
        }
    }
}
