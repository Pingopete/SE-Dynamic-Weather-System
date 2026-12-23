using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// The record of light: one table of how much of the sun's light gets to each height of the air, and how much light there is from all round, for every
    /// height of the sun. Everything of the sky's reads it (Shaders\LightRecord.hlsl): air, haze, rain, snow, dust, cloud, what the sky sends down on the
    /// ground, and the colour of the game's own sun. Until now each of these had a sum of its own in which light was thrown on once, and the light that had been
    /// thrown on already was a guess.
    ///
    /// The table (Shaders\LightTable.hlsl) is worked out on the card by the planet's own air: how much its clean air stops of each colour, how much it sends on,
    /// its mist. It does not change with the time of day, so it is made when a planet is come to and again when its air or the dusk's settings are changed: one
    /// piece a frame over ten frames, and until the new one is whole the old one is read. A copy of it comes back to the processor for the colour of the game's
    /// sun; the card's and the processor's are changed over in the same frame, so the two always say the same.
    ///
    /// The second part is what the cloud lets down (Shaders\LightUnder.hlsl, PSLets): a small picture made each frame from the light volume.
    ///
    /// If either part fails it stops by itself (Faults.cs: LightRecord, LightUnder), and what it lit goes by the sums as they were. Drawing thread only, but for
    /// the processor's copy, which is one object never changed after it is made.
    /// </summary>
    internal static unsafe partial class Sky
    {
        // ---- the table's shape ---------------------------------------------------------------------------------------

        private const int RecWide = 256, RecTall = 48, RecSlices = 5, RecRounds = 8, LetsWide = 192;
        private const float RecTop = 12f;           // how many depths of air the table reaches up: there is a hundred-thousandth of it left there
        private const float RecWorld = 795f;        // how wide the Earth is in depths of its air: the edge of night has the Earth's colours on a planet of any size (a planet that is wider is taken as it is)
        private const float RecLiftPlace = 0.25f, RecLiftEye = 0.35f, RecLiftMost = 4f;     // by how much light is raised towards night, at Brightness of the dusk 1: a power of how much less light there is, by the place's own sun and by the sun at the eye, and the most of each
        private const float RecOzone = 1.3f;        // how much ozone, against the Earth's: this much gives the blue overhead that the Earth's dusk has
        private const float RecPurple = 0.02f;      // how much the thin haze high up stops, at Purple of the dusk 1
        private const float RecGround = 0.15f;      // how white the ground is taken to be
        private const float RecSoft = 7f;           // how many degrees either side of the level the day's slope goes over into the dusk's

        /// <summary>For the checks: those degrees (0: as built in; under 0.1: a corner, as it was on trial).</summary>
        public static float TestDuskSoft = 0f;
        /// <summary>For the checks: 1 = the record is made, but what is drawn goes by the sums as they were.</summary>
        public static float TestNoRecord = 0f;
        /// <summary>For the pictures: 1 = the sky's fill on cloud goes by the light volume's column alone, as before the fill was looked for (CloudSkyFill.hlsl).</summary>
        public static float TestFillOld = 0f;
        /// <summary>For the pictures and the cost: 1 = the sky's fill on cloud goes by how deep each place is under the cloud's face, with no looks (the cheaper way).</summary>
        public static float TestFillNear = 0f;
        /// <summary>
        /// How much of "Sky light on cloud" the sky's light takes where no sunlight gets to the cloud, after sunset and at night (CloudSkyStrength,
        /// LightRecord.hlsl). The sky's light on cloud in shade is raised some four times for the daylight the sun's own sum leaves out there
        /// (CloudSkyFill.hlsl), and the cloud's brightness raises it again: at night, where all of the cloud is in shade, that made it many times
        /// brighter than the ground under the same stars. The owner found the night's level by eye (21 December 2026: 0.0667 with the old one strength).
        /// The built-in day level, 0.36, is the one at which the sky's light and the sun's on cloud stand to each other as they do on white snow under
        /// the same sky (at 0.8 the sky's was twice too strong against the sun's and washed the colour out of the sunset; measured 21 December 2026).
        /// So the night's share of it is 0.0667 / 0.36.
        /// </summary>
        internal const float NightOnCloud = 5f / 27f;
        /// <summary>For the pictures: that share, if 0 or more (1: the night takes all of the slider, as it did before 21 December).</summary>
        public static float TestNightOnCloud = -1f;
        /// <summary>
        /// How many times the sky's light the sun's must be where the cloud is for all of "Sky light on cloud" (CloudSkyStrength): under that the
        /// strength falls to the night's share as the sun's light fails. By day and until the sun is nearly down the sun's light is some ten times
        /// the sky's and more, so the day and the sunset keep all of it.
        /// </summary>
        internal const float SunOnCloud = 4f;
        /// <summary>For the pictures: that figure, if over 0 (very small: all of the slider wherever any sunlight gets to).</summary>
        public static float TestSunOnCloud = -1f;

        [StructLayout(LayoutKind.Sequential)]
        private struct RecNow { public Vector4 On, Tab, Cloud, Grey; public NightNow Night; public Vector4 Fill; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RecMade
        {
            public Vector4 World, HazeIn, OzoneIn, HighIn, CleanIn, SendsIn, DuskIn, RaiseIn, MoreIn;

            public bool SameRounds(ref RecMade o)
            {
                return World == o.World && HazeIn == o.HazeIn && OzoneIn == o.OzoneIn && HighIn == o.HighIn && CleanIn == o.CleanIn && SendsIn == o.SendsIn;
            }

            public bool SameFinish(ref RecMade o)
            {
                return DuskIn == o.DuskIn && RaiseIn == o.RaiseIn && MoreIn == o.MoreIn;
            }
        }

        /// <summary>The table on the processor: a slice, a row and a column, four numbers each. Never changed once it is made.</summary>
        private sealed class RecCopy
        {
            public float[] Have;
            public float World, Dusk;

            private Vector4 At(int slice, int row, int column)
            {
                int n = ((slice * RecTall + row) * RecWide + column) * 4;
                return new Vector4(Have[n], Have[n + 1], Have[n + 2], Have[n + 3]);
            }

            /// <summary>As RecRead in the shader reads it, but for the raises: rgb = the light, w = the raise for the place's own sun, a power of two.</summary>
            public Vector4 Read(double h, double up, int slice)
            {
                double a = Math.Asin(MathHelper.Clamp(up, -1.0, 1.0)) * 2.0 / Math.PI;
                double x = (0.5 + 0.5 * Math.Sign(a) * Math.Sqrt(Math.Abs(a))) * (RecWide - 1), y = Math.Sqrt(MathHelper.Clamp(h / RecTop, 0.0, 1.0)) * (RecTall - 1);
                int x0 = Math.Min((int)x, RecWide - 2), y0 = Math.Min((int)y, RecTall - 2);
                float fx = (float)(x - x0), fy = (float)(y - y0);
                return Vector4.Lerp(Vector4.Lerp(At(slice, y0, x0), At(slice, y0, x0 + 1), fx), Vector4.Lerp(At(slice, y0 + 1, x0), At(slice, y0 + 1, x0 + 1), fx), fy);
            }
        }

        private static Buffer _recNow, _recMade;
        private static Texture2D _recTable, _recNext, _recColumns, _recSun, _recBack;
        private static readonly Texture2D[] RecRound = new Texture2D[2];
        private static readonly ShaderResourceView[] RecRoundView = new ShaderResourceView[2];
        private static readonly UnorderedAccessView[] RecRoundTo = new UnorderedAccessView[2];
        private static ShaderResourceView _recView, _recNextView, _recColumnsView, _recSunView, _letsView;
        private static UnorderedAccessView _recTo, _recNextTo, _recColumnsTo, _recSunTo;
        private static readonly ComputeShader[] RecDo = new ComputeShader[4];
        private static SamplerState _recClamp;
        private static Texture2D _lets;
        private static RenderTargetView _letsTarget;
        private static PixelShader _letsShader;
        private static Device _recDevice;

        // Where the making has got to: below nought nothing is being made; 0 the columns and the sun, 1 to 8 the rounds, 9 the finish, and from 10 on the copy is on its way back.
        private static int _recStep = -1;
        private static RecMade _recWant, _recHas;       // what is being made, or was made last; what the table in use was made by
        private static bool _recRounds;                 // the rounds that are kept belong to _recWant
        private static RecNow _recData;
        private static volatile RecCopy _recCopy;

        /// <summary>For the menu and the checks: whether the record is in use, and how far it is.</summary>
        public static string LightStatus = "off";
        /// <summary>How many times the whole table has been made since the plugin was loaded.</summary>
        internal static int LightMade;

        private static string TableText => ShaderText.Get("LightTable.hlsl");
        private static readonly string[] TableNames = { "CSColumns", "CSSun", "CSRound", "CSBake" };

        /// <summary>The shaders this draws with, for building ahead of time (Sky.Shaders).</summary>
        private static void LightShaders(List<string[]> into)
        {
            foreach (string one in TableNames)
                into.Add(new[] { TableText, one, "cs_5_0" });
            into.Add(new[] { NewText, "PSLets", "ps_5_0" });
        }

        // ---- each frame -------------------------------------------------------------------------------------------------

        /// <summary>
        /// Before the cloud's maps: a piece more of the table, if one is being made, and what the shaders are told of it, bound for all that follows on this
        /// context. `wait`: all of it now (outside the game, where there are no frames to spread it over).
        /// </summary>
        private static void LightRun(Device device, DeviceContext context, ref Constants data, bool wait)
        {
            var now = new RecNow { Tab = new Vector4(RecWide, RecTall, RecTop, RecWorld), Grey = new Vector4(0f, 1f, 2f, 0f) };
            bool wanted = WeatherState.LightRecord && WeatherState.SkyShow == 0;
            LightStatus = !wanted ? "off" : "stopped";
            MoonLight.Share = 0f;
            if (wanted && !Faults.Holds(Faults.LightRecord))
            {
                try
                {
                    Faults.Trip(Faults.LightRecord);
                    Resolved use = Resolved.Now;
                    RecMade want = LightWanted(use, ref data);
                    LightMake(device, context, ref want, wait);
                    RecCopy copy = _recCopy;
                    if (copy != null && _recView != null && TestNoRecord < 0.5f)
                    {
                        var middle = new Vector3D(data.Planet.X, data.Planet.Y, data.Planet.Z);
                        double far = Math.Max(middle.Length(), 1.0), high = (far - data.TuneF.Y) / data.TuneF.X;
                        double eye = Vector3D.Dot(-middle / far, new Vector3D(data.Sun.X, data.Sun.Y, data.Sun.Z));
                        // (Light is raised towards night only for an eye in the air. From space the planet has a lit side and a dark one, and the dark one is to stay dark: from one depth of air up to a little over three it fades.)
                        double t = MathHelper.Clamp((high - 1.0) / 2.2, 0.0, 1.0), inAir = 1.0 - t * t * (3.0 - 2.0 * t);
                        now.On = new Vector4(1f, (float)inAir, (float)(copy.Read(0.0, eye, 4).W * inAir), 0f);
                        now.Tab.W = copy.World;
                        now.Cloud = new Vector4(use.CloudSkyLight, use.CloudSkyColour, use.CloudGroundLight, 1.2f);
                        now.Grey = new Vector4(use.GreyUnderCloud, use.BrightUnderCloud, 2f, copy.Dusk);
                        // (The sky's fill on cloud, CloudSkyFill.hlsl: how strong where the sun's light is kept off, and whether each place's view of the sky is looked for.)
                        now.Fill = new Vector4(use.SkyFillCloud, TestFillOld > 0.5f ? 0f : TestFillNear > 0.5f || !use.SkyFillLooks ? 2f : 1f, TestNightOnCloud >= 0f ? TestNightOnCloud : NightOnCloud * use.CloudNight, TestSunOnCloud > 0f ? TestSunOnCloud : SunOnCloud);
                        now.Night = NightSet(use, ref data, copy, (float)inAir);
                        LightStatus = "in use" + (_recStep >= 0 ? ", being made anew (" + Math.Min(_recStep, RecRounds + 2) + " of " + (RecRounds + 2) + ")" : string.Empty);
                    }
                    else
                        LightStatus = "being made (" + Math.Min(Math.Max(_recStep, 0), RecRounds + 2) + " of " + (RecRounds + 2) + ")";
                }
                catch (Exception ex)
                {
                    string then = Faults.Stop(Faults.LightRecord, ex);
                    Plugin.Log("The record of light stopped: light goes by the sums as they were until it is tried again. " + then + " " + ex);
                    LightRelease();
                    now.On = new Vector4(0f, 0f, 0f, 0f);
                }
            }

            _recData = now;
            if (_recNow == null)
                _recNow = GpuMemory.Made(new Buffer(device, Marshal.SizeOf(typeof(RecNow)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "LightRecord.recNow");
            context.UpdateSubresource(ref _recData, _recNow);
            LightBind(context);
        }

        /// <summary>The record for all that follows on this context, in the state the last frame left it.</summary>
        private static void LightBind(DeviceContext context)
        {
            bool on = _recData.On.X > 0.5f;
            LightBind(context.PixelShader, on);
            LightBind(context.ComputeShader, on);
            LightBind(context.VertexShader, on);
        }

        private static void LightBind(CommonShaderStage stage, bool on)
        {
            stage.SetConstantBuffer(12, _recNow);
            stage.SetShaderResource(100, on ? _recView : null);
            stage.SetShaderResource(101, _recData.On.W > 0.5f ? _letsView : null);
        }

        // What the table is to be made of: the planet's air, in depths of air, and the settings of the dusk.
        private static RecMade LightWanted(Resolved use, ref Constants data)
        {
            // (The clean air is taken as our own air is drawn: 0.0464, 0.1085 and 0.2648 straight up on the stock planet, and times as much on another as its author has it.)
            var stops = new Vector3(0.0464f * data.AirOver.X / 0.045f, 0.1085f * data.AirOver.Y / 0.11f, 0.2648f * data.AirOver.Z / 0.26f);
            var sends = new Vector3(data.AirAlbedo.X, data.AirAlbedo.Y, data.AirAlbedo.Z);
            Vector3 most = Vector3.Min(Vector3.Max(sends, Vector3.Zero), Vector3.One);      // (air that sent on more than it stops would grow brighter from round to round without end: what is over is given to the sum of them)
            float like = MathHelper.Clamp(1f - data.AirOver.W, 0f, 1f), thick = MathHelper.Clamp(data.AirStops.W / 3.0e-6f, 0f, 1f), mist = data.AirTakes.W / 2.0e-5f;
            float soft = (TestDuskSoft > 0f ? TestDuskSoft : RecSoft) * (float)(Math.PI / 180.0), bright = Math.Max(use.DuskBright, 0f);
            return new RecMade
            {
                World = new Vector4(Math.Max(RecWorld, data.TuneF.Y / data.TuneF.X), RecTop, RecWide, RecTall),
                HazeIn = new Vector4(0.15f, 0.04f * mist, 0.8f, RecGround),
                // (Ozone and the thin haze high up are the Earth's own: a planet has them by how like the Earth-like planet's its sky is.)
                OzoneIn = new Vector4(new Vector3(0.0185f, 0.01417f, 0.00084f) * (RecOzone * like), 3.125f),
                HighIn = new Vector4(RecPurple * Math.Max(use.DuskPurple, 0f) * like * thick, 2.5f, 0.6f, 1.875f),
                CleanIn = new Vector4(stops, 128f),
                SendsIn = new Vector4(most, 32f),
                DuskIn = new Vector4(MathHelper.Clamp(use.DuskLength, 0.25f, 12f), soft, Math.Max(use.DuskColour, 0f), (float)Math.Pow(RecLiftMost, Math.Max(bright, 0.01f))),
                RaiseIn = new Vector4(RecLiftPlace * bright, RecLiftEye * bright, 0f, 0f),
                MoreIn = new Vector4(sends.X / Math.Max(most.X, 1e-6f), sends.Y / Math.Max(most.Y, 1e-6f), sends.Z / Math.Max(most.Z, 1e-6f), 0f),
            };
        }

        private static void LightMake(Device device, DeviceContext context, ref RecMade want, bool wait)
        {
            if (!ReferenceEquals(device, _recDevice))
            {
                LightRelease();
                LightCreate(device);
            }

            // (What is being made is finished before anything new is begun: a slider that is being drawn along asks for another table every frame.)
            if (_recStep < 0 && !(_recCopy != null && want.SameRounds(ref _recHas) && want.SameFinish(ref _recHas)))
            {
                _recStep = _recRounds && want.SameRounds(ref _recWant) ? RecRounds + 1 : 0;
                _recWant = want;
            }

            while (_recStep >= 0)
            {
                LightPiece(device, context, wait);
                if (!wait)
                    break;
            }
        }

        private static void LightPiece(Device device, DeviceContext context, bool wait)
        {
            if (_recStep <= RecRounds + 1)
            {
                context.UpdateSubresource(ref _recWant, _recMade);
                ComputeShaderStage card = context.ComputeShader;
                card.SetConstantBuffer(0, _recMade);
                card.SetSampler(0, _recClamp);
                card.SetShaderResources(0, null, null, null);
                const int Across = (RecWide + 7) / 8, Down = (RecTall + 7) / 8;
                if (_recStep == 0)
                {
                    _recRounds = false;
                    card.SetUnorderedAccessView(0, _recColumnsTo);
                    card.Set(RecDo[0]);
                    context.Dispatch(512 / 8, 256 / 8, 1);
                    card.SetUnorderedAccessView(0, _recSunTo);
                    card.SetShaderResource(0, _recColumnsView);
                    card.Set(RecDo[1]);
                    context.Dispatch(Across, Down, 1);
                    context.ClearUnorderedAccessView(RecRoundTo[0], new SharpDX.Mathematics.Interop.RawVector4(0f, 0f, 0f, 0f));
                }
                else if (_recStep <= RecRounds)
                {
                    int from = (_recStep - 1) & 1;
                    card.SetUnorderedAccessView(0, null);
                    card.SetShaderResource(1, _recSunView);
                    card.SetShaderResource(2, RecRoundView[from]);
                    card.SetUnorderedAccessView(0, RecRoundTo[1 - from]);
                    card.Set(RecDo[2]);
                    context.Dispatch(Across, Down, 1);
                    _recRounds = _recStep == RecRounds;
                }
                else
                {
                    card.SetUnorderedAccessView(0, null);
                    card.SetShaderResource(1, _recSunView);
                    card.SetShaderResource(2, RecRoundView[RecRounds & 1]);
                    card.SetUnorderedAccessView(0, _recNextTo);
                    card.Set(RecDo[3]);
                    context.Dispatch(Across, Down, 1);
                    card.SetUnorderedAccessView(0, null);
                    context.CopyResource(_recNext, _recBack);
                }

                card.SetUnorderedAccessView(0, null);
                card.SetShaderResources(0, null, null, null);
                card.Set(null);
                card.SetConstantBuffer(0, null);
                _recStep++;
                return;
            }

            // (The copy is asked for some frames after it was set off, when it is sure to be there: asked for at once, the frame would stand still for it.)
            if (!wait && _recStep++ < RecRounds + 6)
                return;
            var have = new float[RecSlices * RecTall * RecWide * 4];
            DeviceContext direct = device.ImmediateContext;
            for (int slice = 0; slice < RecSlices; slice++)
            {
                DataBox box = direct.MapSubresource(_recBack, slice, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                try
                {
                    for (int y = 0; y < RecTall; y++)
                    {
                        var row = (ushort*)((byte*)box.DataPointer + y * box.RowPitch);
                        int to = (slice * RecTall + y) * RecWide * 4;
                        for (int x = 0; x < RecWide * 4; x++)
                            have[to + x] = FromHalf(row[x]) / ((x & 3) == 3 ? 1f : 4096f);
                    }
                }
                finally
                {
                    direct.UnmapSubresource(_recBack, slice);
                }
            }

            // (A table with no number in it somewhere is not used: every light there is goes by it.)
            foreach (float one in have)
                if (float.IsNaN(one) || float.IsInfinity(one))
                    throw new InvalidOperationException("the table of light has a place without a number");
            if (!(have[(RecWide - 1) * 4 + 1] > 0.5f))
                throw new InvalidOperationException("the table of light is dark at noon");

            Swap(ref _recTable, ref _recNext);
            Swap(ref _recView, ref _recNextView);
            Swap(ref _recTo, ref _recNextTo);
            _recHas = _recWant;
            _recCopy = new RecCopy { Have = have, World = _recWant.World.X, Dusk = _recWant.DuskIn.X };
            _recStep = -1;
            LightMade++;
        }

        private static void Swap<T>(ref T a, ref T b)
        {
            T c = a;
            a = b;
            b = c;
        }

        private static void LightCreate(Device device)
        {
            _recDevice = device;
            for (int n = 0; n < TableNames.Length; n++)
                using (ShaderBin.Built built = ShaderBin.Compile(TableText, TableNames[n], "cs_5_0"))
                    RecDo[n] = new ComputeShader(device, built.Bytecode);
            _recMade = GpuMemory.Made(new Buffer(device, Marshal.SizeOf(typeof(RecMade)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "LightRecord.recMade");
            _recClamp = Sampler(device, Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp);
            RecPicture(device, 512, 256, 1, Format.R32G32B32A32_Float, out _recColumns, out _recColumnsView, out _recColumnsTo);
            RecPicture(device, RecWide, RecTall, 1, Format.R32G32B32A32_Float, out _recSun, out _recSunView, out _recSunTo);
            for (int n = 0; n < 2; n++)
                RecPicture(device, RecWide, RecTall, 3, Format.R32G32B32A32_Float, out RecRound[n], out RecRoundView[n], out RecRoundTo[n]);
            RecPicture(device, RecWide, RecTall, RecSlices, Format.R16G16B16A16_Float, out _recTable, out _recView, out _recTo);
            RecPicture(device, RecWide, RecTall, RecSlices, Format.R16G16B16A16_Float, out _recNext, out _recNextView, out _recNextTo);
            Texture2DDescription back = _recTable.Description;
            back.BindFlags = BindFlags.None;
            back.Usage = ResourceUsage.Staging;
            back.CpuAccessFlags = CpuAccessFlags.Read;
            _recBack = GpuMemory.Made(new Texture2D(device, back), "LightRecord.recBack");
            _recStep = -1;
            _recRounds = false;
        }

        private static void RecPicture(Device device, int wide, int tall, int slices, Format format, out Texture2D picture, out ShaderResourceView view, out UnorderedAccessView to)
        {
            picture = GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = wide, Height = tall, ArraySize = slices, MipLevels = 1, Format = format,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            }), "LightRecord.RecPicture (light record pictures)");
            view = new ShaderResourceView(device, picture);
            to = new UnorderedAccessView(device, picture);
        }

        // ---- what the cloud lets down -------------------------------------------------------------------------------------

        /// <summary>After the light volume, with the sky's constants as it left them: how much of the sky's light and of the sun's comes out of the cloud's underside at each place under it.</summary>
        private static void LightUnder(Device device, DeviceContext context)
        {
            bool on = _recData.On.X > 0.5f && WeatherState.CloudLetsDown;
            if (on && !Faults.Holds(Faults.LightUnder))
            {
                try
                {
                    Faults.Trip(Faults.LightUnder);
                    if (_letsShader == null)
                    {
                        using (ShaderBin.Built built = ShaderBin.Compile(NewText, "PSLets", "ps_5_0"))
                            _letsShader = new PixelShader(device, built.Bytecode);
                        Target(device, LetsWide, LetsWide, Format.R16G16B16A16_Float, out _lets, out _letsTarget, out _letsView);
                    }

                    if (_volGood)
                    {
                        context.PixelShader.SetShaderResource(101, null);
                        context.PixelShader.SetShaderResource(121, null);
                        context.OutputMerger.SetBlendState(null);
                        context.OutputMerger.SetRenderTargets(_letsTarget);
                        context.Rasterizer.SetViewport(0, 0, LetsWide, LetsWide);
                        context.PixelShader.Set(_letsShader);
                        context.Draw(3, 0);
                        context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    }

                    _recData.On.W = 1f;
                }
                catch (Exception ex)
                {
                    string then = Faults.Stop(Faults.LightUnder, ex);
                    Plugin.Log("The grey light under cloud stopped: air and rain under cloud are lit as they were. " + then + " " + ex);
                    LetsRelease();
                }
            }

            if (_recNow == null)
                return;
            context.UpdateSubresource(ref _recData, _recNow);
            LightBind(context);
        }

        // ---- on the processor ---------------------------------------------------------------------------------------------

        /// <summary>The record as it stands, or null: the sums as they were are to be gone by.</summary>
        private static RecCopy LightCopy => _recData.On.X > 0.5f ? _recCopy : null;

        /// <summary>The sun's light as it gets to a place (from the planet's middle), as RecSun in the shader has it.</summary>
        private static Vector3 RecSunAt(RecCopy copy, Vector3D place, double low, double depth, Vector3 sun)
        {
            double r = place.Length(), top = low + RecTop * depth;
            float eye = _recData.On.Z;
            if (r > top)
            {
                double b = Vector3D.Dot(place, (Vector3D)sun), k = b * b - r * r + top * top;
                if (b >= 0.0 || k <= 0.0)
                    return new Vector3((float)Math.Pow(2.0, eye));
                place += (Vector3D)sun * (-b - Math.Sqrt(k));
                r = top;
            }

            double h = MathHelper.Clamp((r - low) / depth, 0.0, RecTop), up = Vector3D.Dot(place, (Vector3D)sun) / place.Length();
            if (h > 3.0 && up < 0.0)
            {
                double lowest = (r * Math.Sqrt(Math.Max(1.0 - up * up, 0.0)) - low) / depth;
                double own = -Math.Sin(Math.Min(Math.Acos(MathHelper.Clamp((copy.World + lowest) / (copy.World + h), 0.0, 1.0)) * Math.Max(_recData.Grey.W, 1f), Math.PI / 2.0));
                own = Math.Max(own, up) + (own - Math.Max(own, up)) * Smoothly((h - 8.0) / 4.0);
                up += (own - up) * Smoothly((h - 3.0) / 1.6);
            }

            return RecRaised(copy.Read(h, up, 0));
        }

        /// <summary>The light from all round at a place under a clear sky, as RecLight in the shader has it (slice 1 twice its mean, 2 on a sheet that looks up, 3 down).</summary>
        private static Vector3 RecLightAt(RecCopy copy, Vector3D place, double low, double depth, Vector3 sun, int slice)
        {
            double r = place.Length();
            return RecRaised(copy.Read(Math.Max(r - low, 0.0) / depth, Vector3D.Dot(place, (Vector3D)sun) / r, slice));
        }

        private static double Smoothly(double t)
        {
            t = MathHelper.Clamp(t, 0.0, 1.0);
            return t * t * (3.0 - 2.0 * t);
        }

        private static Vector3 RecRaised(Vector4 kept)
        {
            return new Vector3(kept.X, kept.Y, kept.Z) * (float)Math.Pow(2.0, kept.W * _recData.On.Y + _recData.On.Z);
        }

        // ---- letting go ---------------------------------------------------------------------------------------------------

        private static void LetsRelease()
        {
            _recData.On.W = 0f;
            Dispose(ref _letsShader);
            Dispose(ref _letsView);
            Dispose(ref _letsTarget);
            Dispose(ref _lets);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SurfaceLight
        {
            public Vector4 Centre, Sun, Tab, Tune, Raw;
            public Vector4 Gives, VolUp, VolEast, VolNorth, Weather, Grey;
            public Vector4 FlashAt0, FlashAt1, FlashHue0, FlashHue1;
        }

        // (For LightCheck.Draw.cs.)
        internal static Type SurfaceLightKind => typeof(SurfaceLight);
        internal const int SurfaceLightSlot = 13;

        // The same with what the lighting's shader for frames with a flash asks besides (SurfaceFlash.hlsli): in no other frame.
        [StructLayout(LayoutKind.Sequential)]
        private struct SurfaceLightStruck
        {
            public SurfaceLight Surface;
            public BoltShadow.ForLighting Flash;
        }

        private static Buffer _surfaceLight, _surfaceStruck;
        private static bool _flashTold;

        /// <summary>The lighting was told in this frame what its shader for frames with a flash asks (LightFew.cs).</summary>
        internal static bool FlashTold => _flashTold;
        private static Vector3 _sunBeforeAir;
        private static long _sunBeforeTicks;
        private static int _surfaceVersion = -1;

        // The frame hook runs before the game's directional pass. Never divide by a
        // camera tint to recover these channels. They may already be black at dusk.
        internal static void NoteWorldSun(Vector3 raw)
        {
            lock (Gate)
            {
                _sunBeforeAir = raw;
                _sunBeforeTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            }
        }

        private static void SetSurfaceLight(Device device, DeviceContext context, Vector4 centre, Vector4 sun, Vector4 raw, float terrainRadius)
        {
            // PSLets was drawn using the last completed volume. Its axes and
            // scale stay fixed until VolumeRun swaps in a completed volume.
            bool cover = _recData.On.W > 0.5f && _volGood && CloudMaps.Ready && _letsView != null;
            var use = Resolved.Now;
            var data = new SurfaceLight
            {
                Centre = centre,
                Sun = sun,
                Tab = _recData.Tab,
                // The previous shader read a positive W as a small offset.
                // During hot reload neither version should use the other's units.
                Tune = new Vector4(_recData.On.Y, _recData.On.Z, _recData.Grey.W, -terrainRadius),
                Raw = raw,
                Gives = new Vector4(WeatherState.SunGives, 1.3f * use.WxCloudBright),
                VolUp = new Vector4(_volUp, _volRange),
                VolEast = new Vector4(_volEast, _volBend),
                VolNorth = new Vector4(_volNorth, cover ? 1f : 0f),
                Weather = new Vector4(centre.W + CloudMaps.SlabLow, 0.3f * CellRule.StockDepth * CloudMaps.Big,
                    _volSpread, Math.Abs(WeatherState.SkyLightTest - 1f) < 0.5f ? -1f : cover ? 1f : 0f),
                Grey = new Vector4(_recData.Grey.X, _recData.Grey.Y, use.AirBright * _skyReaches, use.BounceLight - 1f),
            };
            // The frame test (FrameTest.cs): the shaders' own ways of saying there is no light by place.
            if (FrameTest.Skips(FrameTest.SunByPlace))
                data.Raw.W = 0f;
            if (FrameTest.Skips(FrameTest.LocalSky) && data.Weather.X > 0f)
                data.Weather.X = 0f;
            _flashTold = false;
            BoltShadow.ForLighting told = default;
            if (WeatherSurfaces.Lightning.Active)
            {
                Vector3D camera = ShelterFeed.CameraNow;
                WeatherSurfaces.Lightning.Fill(camera, out data.FlashAt0, out Vector4 to0, out data.FlashHue0,
                    out data.FlashAt1, out Vector4 to1, out data.FlashHue1);
                LightDiscs.SurfaceFlashes(ref data.FlashAt0, ref data.FlashAt1);
                BoltShadow.Behind behind0 = BoltShadow.Planet(camera, data.FlashAt0), behind1 = BoltShadow.Planet(camera, data.FlashAt1);
                float bright = 0.5f * Math.Max(data.Gives.X, Math.Max(data.Gives.Y, data.Gives.Z)) * data.Gives.W;
                _flashTold = BoltShadow.Tell(context, camera, data.FlashAt0, to0, data.FlashHue0, data.FlashAt1, to1, data.FlashHue1, behind0, behind1, bright, out told);
                // (These two alone are what the game's own shader goes by: what the planet leaves at the camera.)
                data.FlashAt0.W *= behind0.Both;
                data.FlashAt1.W *= behind1.Both;
            }

            // (Two free places: of these the lighting reads only a flash's colour.)
            data.FlashHue0.W = use.ShadeColour - 1f;
            data.FlashHue1.W = use.CornerShade - 1f;
            if (_surfaceLight == null)
                _surfaceLight = MakeSurfaceLight(device);
            if (_flashTold)
            {
                var longer = new SurfaceLightStruck { Surface = data, Flash = told };
                if (_surfaceStruck == null)
                    _surfaceStruck = GpuMemory.Made(new Buffer(device, Marshal.SizeOf(typeof(SurfaceLightStruck)), ResourceUsage.Default,
                        BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "LightRecord.surfaceLight with a flash");
                context.UpdateSubresource(ref longer, _surfaceStruck);
            }
            else
                context.UpdateSubresource(ref data, _surfaceLight);
            context.PixelShader.SetShaderResource(120, _recView);
            context.PixelShader.SetShaderResource(121, cover ? _letsView : null);
            context.PixelShader.SetSampler(13, _recClamp);
            // Enable the lookup last so an interrupted bind keeps the frame's original light.
            context.PixelShader.SetConstantBuffer(13, _flashTold ? _surfaceStruck : _surfaceLight);
        }

        // "Shade colour" and "Corner shade" where no light by place is handed over: at a moon without air, in space, with the sky left to the game. All else is nought, by which the
        // shaders know that there is nothing more in it. Nothing at all is handed over while both are 1.
        private static void BindDials(Device device, DeviceContext context)
        {
            Resolved use = Resolved.Now;
            if (device == null || !Alive || use.ShadeColour == 1f && use.CornerShade == 1f)
                return;
            lock (Gate)
            {
                if (_recDevice != null && !ReferenceEquals(device, _recDevice))
                    return;
                if (_surfaceLight == null)
                    _surfaceLight = MakeSurfaceLight(device);
                var data = new SurfaceLight { FlashHue0 = new Vector4(0f, 0f, 0f, use.ShadeColour - 1f), FlashHue1 = new Vector4(0f, 0f, 0f, use.CornerShade - 1f) };
                context.UpdateSubresource(ref data, _surfaceLight);
                context.PixelShader.SetConstantBuffer(SurfaceLightSlot, _surfaceLight);
            }
        }

        private static Buffer MakeSurfaceLight(Device device) => GpuMemory.Made(new Buffer(device, Marshal.SizeOf(typeof(SurfaceLight)), ResourceUsage.Default,
            BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "LightRecord.surfaceLight");

        internal static void BindWorldSun(Device device, DeviceContext context)
        {
            _flashTold = false;
            context.PixelShader.SetConstantBuffer(13, null);
            context.PixelShader.SetShaderResource(120, null);
            context.PixelShader.SetShaderResource(121, null);
            context.PixelShader.SetSampler(13, null);
            BindDials(device, context);
            if (device == null || !Alive || !FrameFeed.Ready || !WeatherState.TintGameSun || !WeatherState.OwnAir ||
                !WeatherState.SkyModel || !WeatherState.LightRecord || WeatherState.SkyShow != 0 ||
                Planets.Now.Bare != null || FarPlanets.Ours <= 0f)
                return;

            lock (Gate)
            {
                if (!ReferenceEquals(device, _recDevice) || _recView == null || _recClamp == null || _recData.On.X < 0.5f ||
                    _sunBeforeTicks == 0 || System.Diagnostics.Stopwatch.GetTimestamp() - _sunBeforeTicks >= System.Diagnostics.Stopwatch.Frequency / 2)
                    return;
                // The sky's texture can be several frames old. Read this frame's centre and sun,
                // without copying weather cells or using the camera of an earlier sky update.
                if (!WeatherMap.Read(null, ref _surfaceVersion, out Vector3D centre, out _, out float low, out Vector3 sun))
                    return;
                SetSurfaceLight(device, context, new Vector4((Vector3)(centre - ShelterFeed.CameraNow), low),
                    new Vector4(sun, Resolved.Now.AirDepth), new Vector4(_sunBeforeAir, FarPlanets.Ours),
                    WeatherState.FarShiftOff > 0.5f ? 0f : (Planets.Now.Sky?.Radius ?? 0f));
            }
        }

        private static void LightRelease()
        {
            LetsRelease();
            _recData = new RecNow();
            _recCopy = null;
            _recStep = -1;
            _recRounds = false;
            _recDevice = null;
            Dispose(ref _surfaceLight);
            Dispose(ref _surfaceStruck);
            _sunBeforeTicks = 0;
            Dispose(ref _recNow);
            Dispose(ref _recMade);
            Dispose(ref _recClamp);
            Dispose(ref _recBack);
            Dispose(ref _recView);
            Dispose(ref _recTo);
            Dispose(ref _recTable);
            Dispose(ref _recNextView);
            Dispose(ref _recNextTo);
            Dispose(ref _recNext);
            Dispose(ref _recColumnsView);
            Dispose(ref _recColumnsTo);
            Dispose(ref _recColumns);
            Dispose(ref _recSunView);
            Dispose(ref _recSunTo);
            Dispose(ref _recSun);
            for (int n = 0; n < 2; n++)
            {
                Dispose(ref RecRoundView[n]);
                Dispose(ref RecRoundTo[n]);
                Dispose(ref RecRound[n]);
            }

            for (int n = 0; n < RecDo.Length; n++)
                Dispose(ref RecDo[n]);
        }
    }
}
