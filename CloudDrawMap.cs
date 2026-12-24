using System;
using System.Collections.Generic;
using System.Globalization;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The planet's map of far cloud on the graphics card (near-far-plan.md, the map builder's part; owner: copy far).
    /// MapPlan (CloudDrawMapPlan.cs) decides on the processor what is photographed and laid; this holds the store of
    /// photographs and draws the map's passes of the frame:
    ///   3a  Cut: the leaves in view into the cut's lattice (a corner every 16 pixels), adding up
    ///   7   Put: the walk's answers (ShotOut, written by the near rays' CSNear) into copy 0 of each photographed tile, and
    ///       the three smaller copies after it
    ///   8   Lay: the far picture (FarLight, FarDistance) at full size, each pixel looking its leaf's photograph up by the
    ///       cloud's own place
    /// Its shaders are Shaders/CloudDrawMap.hlsl, put after the sky's own text (as RainDrops does), so that it has the
    /// sky's camera, MeetsDrawn and WalkTint.
    ///
    /// Leaves are laid with CullMode.Front: a leaf's net is turned so that the side of the ball seen from outside (and of
    /// directions seen from inside) faces away in Direct3D's sense, and a leaf folded over the rim is laid once
    /// (proved on the card: every pixel in exactly one leaf at nine heights, scratch/far/m1).
    ///
    /// Used from the render thread only. Everything made here is let go of in Release (hot reload, device lost).
    /// </summary>
    internal sealed class CloudDrawMap
    {
        public const int StoreWidth = 4608, StoreHeight = 2304, Copies = 4;
        public const int ShotOutPlaces = MapPlan.MostShots * MapPlan.PlacesInTile;     // 207,360 uint4

        // Slots (near-far-plan.md 4): t66 the photographs of this frame, t70/t71 the store, t72 the leaves in view, t78 ShotOut read back by PSShot.
        public const int SlotShots = 66, SlotStoreLight = 70, SlotStoreDistance = 71, SlotLeaves = 72, SlotShotIn = 78, SlotRound = 83, PassConstants = 9;

        public readonly MapPlan Plan = new MapPlan();

        private Device _device;
        private VertexShader _leaf, _tile;
        private PixelShader _cut, _far, _farLate, _shot, _copy;
        private Buffer _leaves, _shots, _shotOut, _pass, _round, _quiet;
        private ShaderResourceView _leavesView, _shotsView, _shotOutView, _roundView, _quietView;
        private UnorderedAccessView _shotOutInto;
        private Texture2D _light, _distance;
        private readonly RenderTargetView[] _lightInto = new RenderTargetView[Copies], _distanceInto = new RenderTargetView[Copies];
        private readonly ShaderResourceView[] _lightOne = new ShaderResourceView[Copies], _distanceOne = new ShaderResourceView[Copies];
        private ShaderResourceView _lightAll, _distanceAll;
        private Texture2D _farLight, _farDistance;
        private RenderTargetView _farLightInto, _farDistanceInto;
        private int _width, _height;
        private BlendState _add, _addMost, _plain;
        private RasterizerState _leafRaster, _tileRaster;
        private readonly MapPlan.MapLeaf[] _shotRecords = new MapPlan.MapLeaf[MapPlan.MostShots];

        /// <summary>The far picture of this frame (pass 8): colour without air or lightning and hides, times weight, added up (t68).</summary>
        public ShaderResourceView FarLight { get; private set; }
        /// <summary>Hides x first, hides x middle, kilometres from the camera now (t69).</summary>
        public ShaderResourceView FarDistance { get; private set; }
        /// <summary>Where CSNear writes the map's answers (u6).</summary>
        public UnorderedAccessView ShotOut => _shotOutInto;
        /// <summary>This frame's photographs (t66), for the walk's MapLine.</summary>
        public ShaderResourceView ShotsView => _shotsView;
        public bool Ready => _device != null && _far != null && _light != null;

        // ---------------------------------------------------------------- shaders

        private static readonly string[] Names = { "VSLeaf:vs_5_0", "VSTile:vs_5_0", "PSCut:ps_5_0", "PSFar:ps_5_0", "PSShot:ps_5_0", "PSCopy:ps_5_0" };
        private static readonly Dictionary<string, string> Texts = new Dictionary<string, string>();

        private static string TextOf(string sky)
        {
            lock (Texts)
                return Texts.TryGetValue(sky, out string text) ? text : Texts[sky] = sky + "\n" + ShaderText.Get("CloudDrawMap.hlsl");
        }

        // (The far picture under full rate, in a text of its own: CloudDrawMapLate.hlsl.)
        private static string _lateOf, _lateText;
        private static string LateText(string sky)
        {
            lock (Texts)
            {
                if (_lateOf != sky) { _lateText = TextOf(sky) + "\n" + ShaderText.Get("CloudDrawMapLate.hlsl"); _lateOf = sky; }
                return _lateText;
            }
        }

        /// <summary>Adds the map's shaders to the list of those the build warms, for one of the sky's texts.</summary>
        internal static void Shaders(string sky, List<string[]> into)
        {
            foreach (string one in Names)
            {
                string[] named = one.Split(':');
                into.Add(new[] { TextOf(sky), named[0], named[1] });
            }
            into.Add(new[] { LateText(sky), "PSFarLate", "ps_5_0" });
        }

        /// <summary>Makes the shaders and the store. The store is 170 MB: if it cannot be made, half of it, then none (the map is then not Ready).</summary>
        internal void Create(Device device, string sky)
        {
            Release();
            _device = device;
            var built = new ShaderBin.Built[Names.Length];
            try
            {
                for (int i = 0; i < Names.Length; i++)
                {
                    string[] named = Names[i].Split(':');
                    built[i] = ShaderBin.Compile(TextOf(sky), named[0], named[1]);
                }
                _leaf = new VertexShader(device, built[0].Bytecode);
                _tile = new VertexShader(device, built[1].Bytecode);
                _cut = new PixelShader(device, built[2].Bytecode);
                _far = new PixelShader(device, built[3].Bytecode);
                _shot = new PixelShader(device, built[4].Bytecode);
                _copy = new PixelShader(device, built[5].Bytecode);
            }
            finally
            {
                foreach (ShaderBin.Built b in built) b?.Dispose();
            }

            using (ShaderBin.Built late = ShaderBin.Compile(LateText(sky), "PSFarLate", "ps_5_0"))
                _farLate = new PixelShader(device, late.Bytecode);

            Buffer Structured(int count, int stride, BindFlags bind) =>
                GpuMemory.Made(new Buffer(device, new BufferDescription(count * stride, ResourceUsage.Default, bind, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, stride)), "CloudDrawMap.Structured (plan)");
            _leaves = Structured(MapPlan.MostLeaves, 160, BindFlags.ShaderResource);
            _leavesView = new ShaderResourceView(device, _leaves);
            _round = Structured(MapPlan.MostLeaves * 8, 4, BindFlags.ShaderResource);
            _roundView = new ShaderResourceView(device, _round);
            _quiet = Structured(MapPlan.MostLeaves, 160, BindFlags.ShaderResource);
            _quietView = new ShaderResourceView(device, _quiet);
            _shots = Structured(MapPlan.MostShots, 160, BindFlags.ShaderResource);
            _shotsView = new ShaderResourceView(device, _shots);
            _shotOut = Structured(ShotOutPlaces, 16, BindFlags.ShaderResource | BindFlags.UnorderedAccess);
            _shotOutView = new ShaderResourceView(device, _shotOut);
            _shotOutInto = new UnorderedAccessView(device, _shotOut);
            _pass = GpuMemory.Made(new Buffer(device, new BufferDescription(32, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)), "CloudDrawMap.pass");

            Texture2D Store(Format f) => GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = StoreWidth, Height = StoreHeight, MipLevels = Copies, ArraySize = 1, Format = f, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            }), "CloudDrawMap.Store");
            _light = Store(Format.R16G16B16A16_Float);
            _distance = Store(Format.R16G16_Float);
            for (int k = 0; k < Copies; k++)
            {
                _lightInto[k] = new RenderTargetView(device, _light, new RenderTargetViewDescription { Format = Format.R16G16B16A16_Float, Dimension = RenderTargetViewDimension.Texture2D, Texture2D = { MipSlice = k } });
                _distanceInto[k] = new RenderTargetView(device, _distance, new RenderTargetViewDescription { Format = Format.R16G16_Float, Dimension = RenderTargetViewDimension.Texture2D, Texture2D = { MipSlice = k } });
                _lightOne[k] = new ShaderResourceView(device, _light, new ShaderResourceViewDescription { Format = Format.R16G16B16A16_Float, Dimension = ShaderResourceViewDimension.Texture2D, Texture2D = { MostDetailedMip = k, MipLevels = 1 } });
                _distanceOne[k] = new ShaderResourceView(device, _distance, new ShaderResourceViewDescription { Format = Format.R16G16_Float, Dimension = ShaderResourceViewDimension.Texture2D, Texture2D = { MostDetailedMip = k, MipLevels = 1 } });
            }
            _lightAll = new ShaderResourceView(device, _light);
            _distanceAll = new ShaderResourceView(device, _distance);

            BlendStateDescription add = BlendStateDescription.Default();
            add.IndependentBlendEnable = true;
            for (int n = 0; n < 2; n++)
                add.RenderTarget[n] = new RenderTargetBlendDescription
                {
                    IsBlendEnabled = true, SourceBlend = BlendOption.One, DestinationBlend = BlendOption.One, BlendOperation = BlendOperation.Add,
                    SourceAlphaBlend = BlendOption.One, DestinationAlphaBlend = BlendOption.One, AlphaBlendOperation = BlendOperation.Add, RenderTargetWriteMask = ColorWriteMaskFlags.All,
                };
            _add = new BlendState(device, add);
            // (The cut's second picture keeps the greatest of what is laid into it: PSCut.)
            add.RenderTarget[1].BlendOperation = add.RenderTarget[1].AlphaBlendOperation = BlendOperation.Maximum;
            _addMost = new BlendState(device, add);
            _plain = new BlendState(device, BlendStateDescription.Default());
            _leafRaster = new RasterizerState(device, new RasterizerStateDescription { CullMode = CullMode.Front, FillMode = FillMode.Solid, IsDepthClipEnabled = false });
            _tileRaster = new RasterizerState(device, new RasterizerStateDescription { CullMode = CullMode.None, FillMode = FillMode.Solid, IsDepthClipEnabled = false });
            Plan.Forget();
        }

        /// <summary>The far picture at the window's size (made anew when the window changes; the store is kept).</summary>
        internal void Window(int width, int height)
        {
            if (_device == null || width == _width && height == _height && _farLight != null) return;
            Utilities.Dispose(ref _farLightInto);
            Utilities.Dispose(ref _farDistanceInto);
            var light = FarLight; var distance = FarDistance;
            Utilities.Dispose(ref light);
            Utilities.Dispose(ref distance);
            Utilities.Dispose(ref _farLight);
            Utilities.Dispose(ref _farDistance);
            _width = width;
            _height = height;
            Texture2D Picture(Format f) => GpuMemory.Made(new Texture2D(_device, new Texture2DDescription
            {
                Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = f, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            }), "CloudDrawMap.Picture");
            _farLight = Picture(Format.R16G16B16A16_Float);
            _farDistance = Picture(Format.R16G16B16A16_Float);
            _farLightInto = new RenderTargetView(_device, _farLight);
            _farDistanceInto = new RenderTargetView(_device, _farDistance);
            FarLight = new ShaderResourceView(_device, _farLight);
            FarDistance = new ShaderResourceView(_device, _farDistance);
        }

        // ---------------------------------------------------------------- the frame

        /// <summary>Pass P: the plan on the processor, then its records onto the card (whole buffers: on a deferred context a part of a buffer can land in the wrong place).</summary>
        internal void PlanFrame(DeviceContext c, in MapPlan.View view, double work)
        {
            Plan.Plan(view, work);
            if (Plan.Count == 0 && Plan.ShotCount == 0) return;
            Diag.Draw.At("CloudDrawMap.PlanFrame: handing the plan to the card");
            c.UpdateSubresource(Plan.Leaves, _leaves);
            if (Follows)
            {
                c.UpdateSubresource(Plan.Beside, _round);
                c.UpdateSubresource(Plan.Quiet, _quiet);
            }
            for (int i = 0; i < Plan.ShotCount; i++) _shotRecords[i] = Plan.Shots[i].Record;
            c.UpdateSubresource(_shotRecords, _shots);
        }

        private void Pass(DeviceContext c, float copy)
        {
            float w = (float)(2 * _tanY / Math.Max(1, _height));
            c.UpdateSubresource(new float[] { _width, _height, w, 0f, copy, 0f, 0f, 0f }, _pass);
            c.VertexShader.SetConstantBuffer(PassConstants, _pass);
            c.PixelShader.SetConstantBuffer(PassConstants, _pass);
        }

        private double _tanY = Math.Tan(35 * Math.PI / 180);

        /// <summary>The tangent of half the field of view down, for the angle of a pixel.</summary>
        internal void Lens(double tanY) { _tanY = tanY; }

        private static void Leave(DeviceContext c)
        {
            c.OutputMerger.SetRenderTargets((RenderTargetView)null);
            for (int s = SlotShots; s <= SlotShotIn; s++)
            {
                c.VertexShader.SetShaderResource(s, null);
                c.PixelShader.SetShaderResource(s, null);
            }
        }

        /// <summary>Pass 3a: the leaves in view into Cut (adding up weight x (1000/S3, 1000/S1, ripe, 1)). and into `most` the nearest and the furthest beginning of them. The joiner fills what lacks (3b).</summary>
        internal void Cut(DeviceContext c, RenderTargetView cut, RenderTargetView most)
        {
            if (Plan.Count == 0) return;
            Pass(c, 0);
            c.OutputMerger.SetRenderTargets(null, cut, most);
            c.OutputMerger.SetBlendState(_addMost);
            c.Rasterizer.State = _leafRaster;
            // (Cut's pixel (i, j) is the window's corner (16 i, 16 j).)
            c.Rasterizer.SetViewport(0.5f, 0.5f, _width / 16f, _height / 16f);
            c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            c.InputAssembler.InputLayout = null;
            c.VertexShader.Set(_leaf);
            c.VertexShader.SetShaderResource(SlotLeaves, _leavesView);
            c.PixelShader.Set(_cut);
            c.PixelShader.SetShaderResource(SlotLeaves, _leavesView);
            c.DrawInstanced(96, Plan.Count, 0, 0);
            Leave(c);
        }

        /// <summary>Pass 7: this frame's photographs put down from ShotOut into copy 0 of their tiles, then the three smaller copies.</summary>
        internal void Put(DeviceContext c)
        {
            int count = Plan.ShotCount;
            if (count == 0) return;
            c.OutputMerger.SetBlendState(_plain);
            c.Rasterizer.State = _tileRaster;
            c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            c.InputAssembler.InputLayout = null;
            for (int k = 0; k < Copies; k++)
            {
                Pass(c, k);
                c.OutputMerger.SetRenderTargets(null, _lightInto[k], _distanceInto[k]);
                c.Rasterizer.SetViewport(0, 0, StoreWidth >> k, StoreHeight >> k);
                c.VertexShader.Set(_tile);
                c.VertexShader.SetShaderResource(SlotShots, _shotsView);
                c.PixelShader.Set(k == 0 ? _shot : _copy);
                c.PixelShader.SetShaderResource(SlotShots, _shotsView);
                if (k == 0)
                    c.PixelShader.SetShaderResource(SlotShotIn, _shotOutView);
                else
                {
                    c.PixelShader.SetShaderResource(SlotStoreLight, _lightOne[k - 1]);
                    c.PixelShader.SetShaderResource(SlotStoreDistance, _distanceOne[k - 1]);
                }
                c.DrawInstanced(6, count, 0, 0);
                Leave(c);
            }
        }

        // Under full rate, and only while some leaf's cloud has slid far.
        private bool Follows => Plan.Longer > 1.0 && Plan.Followed > 0;

        /// <summary>Pass 8: the far picture, cleared and laid at full size (the sky's constants at b0 and its samplers must be bound by the caller).</summary>
        internal void Lay(DeviceContext c)
        {
            c.ClearRenderTargetView(_farLightInto, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
            c.ClearRenderTargetView(_farDistanceInto, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
            if (Plan.Count == 0) return;
            Pass(c, 0);
            c.OutputMerger.SetRenderTargets(null, _farLightInto, _farDistanceInto);
            c.OutputMerger.SetBlendState(_add);
            c.Rasterizer.State = _leafRaster;
            c.Rasterizer.SetViewport(0, 0, _width, _height);
            c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            c.InputAssembler.InputLayout = null;
            c.VertexShader.Set(_leaf);
            c.VertexShader.SetShaderResource(SlotLeaves, _leavesView);
            c.PixelShader.SetShaderResource(SlotStoreLight, _lightAll);
            c.PixelShader.SetShaderResource(SlotStoreDistance, _distanceAll);
            if (Follows)
            {
                // (Those whose cloud has slid far, looked up along their lines; they stand first.)
                c.PixelShader.Set(_farLate);
                c.PixelShader.SetShaderResource(SlotLeaves, _leavesView);
                c.PixelShader.SetShaderResource(SlotRound, _roundView);
                c.DrawInstanced(96, Plan.Followed, 0, 0);
                c.PixelShader.SetShaderResource(SlotRound, null);
                c.VertexShader.SetShaderResource(SlotLeaves, _quietView);
            }
            c.PixelShader.Set(_far);
            c.PixelShader.SetShaderResource(SlotLeaves, Follows ? _quietView : _leavesView);
            c.DrawInstanced(96, Follows ? Plan.Count - Plan.Followed : Plan.Count, 0, 0);
            Leave(c);
        }

        /// <summary>A line for the menu: leaves, photographs, the change and the pace.</summary>
        internal string Tell()
        {
            return string.Format(CultureInfo.InvariantCulture, "map: {0} leaves in view, {1} photographed this frame of {2} kept ({5} of directions told of, cloud from {6:0.0} km), places {3:0.00} px, T {4:0.00} s",
                Plan.Count, Plan.ShotCount, Plan.Stored, Plan.FineNow, Plan.Pace, Plan.Known, Plan.KnownNearest > 0 ? 0.001 / Plan.KnownNearest : 0.0);
        }

        /// <summary>Lets go of everything on the card and every photograph (hot reload, device lost, another planet).</summary>
        internal void Release()
        {
            Utilities.Dispose(ref _leaf);
            Utilities.Dispose(ref _tile);
            Utilities.Dispose(ref _cut);
            Utilities.Dispose(ref _addMost);
            Utilities.Dispose(ref _far);
            Utilities.Dispose(ref _farLate);
            Utilities.Dispose(ref _roundView);
            Utilities.Dispose(ref _round);
            Utilities.Dispose(ref _quietView);
            Utilities.Dispose(ref _quiet);
            Utilities.Dispose(ref _shot);
            Utilities.Dispose(ref _copy);
            Utilities.Dispose(ref _leavesView);
            Utilities.Dispose(ref _shotsView);
            Utilities.Dispose(ref _shotOutView);
            Utilities.Dispose(ref _shotOutInto);
            Utilities.Dispose(ref _leaves);
            Utilities.Dispose(ref _shots);
            Utilities.Dispose(ref _shotOut);
            Utilities.Dispose(ref _pass);
            for (int k = 0; k < Copies; k++)
            {
                Utilities.Dispose(ref _lightInto[k]);
                Utilities.Dispose(ref _distanceInto[k]);
                Utilities.Dispose(ref _lightOne[k]);
                Utilities.Dispose(ref _distanceOne[k]);
            }
            Utilities.Dispose(ref _lightAll);
            Utilities.Dispose(ref _distanceAll);
            Utilities.Dispose(ref _light);
            Utilities.Dispose(ref _distance);
            Utilities.Dispose(ref _farLightInto);
            Utilities.Dispose(ref _farDistanceInto);
            var light = FarLight; var distance = FarDistance;
            Utilities.Dispose(ref light);
            Utilities.Dispose(ref distance);
            FarLight = FarDistance = null;
            Utilities.Dispose(ref _farLight);
            Utilities.Dispose(ref _farDistance);
            Utilities.Dispose(ref _add);
            Utilities.Dispose(ref _plain);
            Utilities.Dispose(ref _leafRaster);
            Utilities.Dispose(ref _tileRaster);
            _width = _height = 0;
            _device = null;
            Plan.Forget();
        }
    }
}
