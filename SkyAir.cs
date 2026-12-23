using System;
using System.Collections.Generic;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // ---- The air grid ----
    //
    // The air in view (haze, mist, light shafts, the blue of distance), worked out once for a coarse grid that fills the view and read by whatever lies behind it. What it is stands in the sky's
    // text (Sky.cs, "The air, worked out once"); AirFill.hlsl fills it, in one go of the card's.
    //
    // It is kept in two pictures with depth, and a third for lightning's light on it while there is a thunderstorm in reach. How many places and sheets it has goes by three things: the two settings
    // airGridWide and airGridSheets (the file's; the most there can be), and the rows "Haze detail" and "Haze depth" of the PERFORMANCE page. How often it is worked out goes by the row
    // "Air and haze": in between, the last one is read where its own camera saw each place (AirPlace). There is one grid only, whatever the rows say.
    //
    // (Until 22 December 2026 it was a draw for each sheet and four numbers for each of three, 1.6 ms and 112 MB, and to be worked out over several frames it needed a second set of 112 MB.
    // Now it is 0.41 to 0.45 ms and 70 MB at the finest: so what is spread over frames is no longer a share of the grid in each, but all of it in one of them.)
    internal static unsafe partial class Sky
    {
        private static Texture3D _airBox, _airMost;         // the light, and how much shows in the colour that is stopped least; how much shows in the one stopped most (AirShown)
        private static ShaderResourceView _airBoxView, _airMostView;
        private static UnorderedAccessView _airBoxInto, _airMostInto;
        private static ComputeShader _airFill, _airFillStruck;      // without lightning, and with
        private static int _airWide, _airTall, _airDeep;
        private static bool _airFilled;                     // the grid holds a whole frame's air

        // (Lightning's light on the air, while a flash is lit; the grid is then worked out in every frame.)
        private const double AirFlashKept = 120.0;      // seconds without a thunderstorm in reach before it is let go of
        private static Texture3D _airFlashBox;
        private static ShaderResourceView _airFlashView;
        private static UnorderedAccessView _airFlashInto;
        private static long _airFlashAsked, _airFlashFailed;
        private static bool _airFlashed;                // the grid has a flash in it

        public static string AirStatus = "off";
        public static float TestNoAirGrid;      // for the checks: 1 = the air walked on every line, whatever is set

        // The camera a grid is made for.
        private struct AirCamera
        {
            public Vector3 Right, Up, Back, Middle;     // (Middle: the planet's, from there)
            public float LensX, LensY;
        }

        private static AirCamera _airSeen;              // the grid's
        private static int _airAge, _airOver = 1, _airTurns;        // frames since it was worked out; one in how many it is
        internal static int AirDone;                    // sheets worked out in the last frame
        private static readonly AirCamera[] AirWas = new AirCamera[6];      // the last frames' cameras, the newest at _airTurns - 1

        private static string AirText(bool struck) => NewText + "\n" + ShaderText.Get("AirFill.hlsl", struck ? "#define AIR_STRUCK 1" : "");

        private static void AirShaders(List<string[]> into)
        {
            into.Add(new[] { AirText(false), "CSAirFill", "cs_5_0" });
            into.Add(new[] { AirText(true), "CSAirFill", "cs_5_0" });
        }

        private static void AirShadersMake(Device device)
        {
            using (ShaderBin.Built plain = ShaderBin.Compile(AirText(false), "CSAirFill", "cs_5_0"))
            using (ShaderBin.Built struck = ShaderBin.Compile(AirText(true), "CSAirFill", "cs_5_0"))
            {
                _airFill = new ComputeShader(device, plain.Bytecode);
                _airFillStruck = new ComputeShader(device, struck.Bytecode);
            }
        }

        private static void AirShadersRelease()
        {
            Dispose(ref _airFill);
            Dispose(ref _airFillStruck);
        }

        private static void AirFlashRelease()
        {
            _airFlashed = false;
            Dispose(ref _airFlashInto);
            Dispose(ref _airFlashView);
            Dispose(ref _airFlashBox);
        }

        // The picture for lightning's light: made when a thunderstorm comes into reach (Lightning.Near; at the latest with the flash itself), and let go of a while after
        // the last one has gone. False: it is wanted and the card would not give it. The air then goes without lightning's light on it for as long, and it is asked for again every ten
        // seconds: made in play as it is, an error in the making would otherwise stop the whole grid.
        private static bool AirFlashRoom(Device device, bool wanted)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!wanted)
            {
                if (_airFlashBox != null && !_airFlashed && (now - _airFlashAsked) / (double)System.Diagnostics.Stopwatch.Frequency > AirFlashKept)
                    AirFlashRelease();
                return true;
            }

            _airFlashAsked = now;
            if (_airFlashBox != null)
                return true;
            if (_airFlashFailed != 0 && (now - _airFlashFailed) / (double)System.Diagnostics.Stopwatch.Frequency < 10.0)
                return false;
            long step = PerfTrace.On ? Perf.Now() : 0;
            try
            {
                // (Fewer figures than the rest: it is seen for a tenth of a second, and has a grain that hides the steps.)
                AirPicture(device, _airWide, _airTall, _airDeep, Format.R11G11B10_Float, "Sky.AirFlash", out _airFlashBox, out _airFlashView, out _airFlashInto);
            }
            catch (Exception ex)
            {
                AirFlashRelease();
                if (_airFlashFailed == 0)
                    Plugin.Log("No room on the graphics card for lightning's light on the air (" + ex.Message + "): the air goes without it, and it is asked for again every ten seconds.");
                _airFlashFailed = now;
                return false;
            }

            _airFlashFailed = 0;
            PerfTrace.Leg(ref step, "air: room for lightning");
            return true;
        }

        // The grid's pictures, for whoever reads it (AirRead, at t30 to t32). Lightning's only while there is some in it: nothing bound reads nought.
        private static ShaderResourceView AirSee(int n) => n == 0 ? _airBoxView : n == 1 ? _airMostView : _airFlashed ? _airFlashView : null;

        private static void AirRelease()
        {
            _airFilled = false;
            _airTurns = 0;
            AirFlashRelease();
            Dispose(ref _airBoxInto);
            Dispose(ref _airMostInto);
            Dispose(ref _airBoxView);
            Dispose(ref _airMostView);
            Dispose(ref _airBox);
            Dispose(ref _airMost);
            _airWide = _airTall = _airDeep = 0;
        }

        /// <summary>
        /// Works the air grid out for this frame's view, and sets what the shaders need to read it. After VolumeRun (it
        /// takes its shadow from the light volume, and there is no grid without one), with the same things set on `context`.
        /// `maps`, `mapSettings`: the game's shadow maps, if they are to hand. `depth`: how far off what is solid is.
        /// </summary>
        private static void AirRun(Device device, DeviceContext context, ref Constants data, ShaderResourceView maps, Buffer mapSettings, ShaderResourceView depth, int width, int height)
        {
            data.AirCells = new Vector4(0f, 0f, 0f, data.AirCells.W);      // (w is not the air grid's: see WalkConstants)
            context.PixelShader.SetShaderResource(30, null);
            context.PixelShader.SetShaderResource(31, null);
            context.PixelShader.SetShaderResource(32, null);
            bool airWanted = WeatherState.AirGrid && TestNoAirGrid <= 0.5f && _volGood && data.VolNorth.W >= 0.5f && data.TuneC.Z >= 0.5f && _airFill != null;
            if (!airWanted || Faults.Holds(Faults.AirGrid))
            {
                AirStatus = !WeatherState.AirGrid ? "off" : airWanted ? "stopped" : "not in use (it needs the light volume and our own air)";
                _airFilled = false;     // (what it holds is of some time ago when it is next wanted: worked out whole then, and not read meanwhile, whatever "Air and haze" stands at)
                context.UpdateSubresource(ref data, _constants);
                return;
            }

            try
            {
                Faults.Trip(Faults.AirGrid);
                int wide = MathHelper.Clamp((int)(Math.Min(Resolved.Now.AirGridWide, PerfPage.Value(PerfPage.AirAcross)) / 8f + 0.5f) * 8, 64, 320);
                int tall = Math.Max(8, (int)Math.Round(wide * (double)height / Math.Max(width, 1)));
                int deep = MathHelper.Clamp((int)(Math.Min(Resolved.Now.AirGridSheets, PerfPage.Value(PerfPage.AirDeep)) + 0.5f), 16, 128);
                if (_airBox == null || wide != _airWide || tall != _airTall || deep != _airDeep)
                {
                    // (Another size: the old one is let go of first, and the new one filled in this same frame. Nothing is read of it before.)
                    bool flashes = _airFlashBox != null;
                    AirRelease();
                    AirPicture(device, wide, tall, deep, Format.R16G16B16A16_Float, "Sky.AirBox", out _airBox, out _airBoxView, out _airBoxInto);
                    AirPicture(device, wide, tall, deep, Format.R16_Float, "Sky.AirMost", out _airMost, out _airMostView, out _airMostInto);
                    _airWide = wide;
                    _airTall = tall;
                    _airDeep = deep;
                    if (flashes)
                        AirFlashRoom(device, true);
                }

                bool flash = WeatherSurfaces.Lightning.Active || data.FlashAt0.W + data.FlashAt1.W > 0f;      // (the one is set anew on this thread while the other is a frame's own: either)
                flash &= AirFlashRoom(device, flash || WeatherSurfaces.Lightning.Near);

                // (What is set here stays set for the passes that follow.)
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                context.OutputMerger.SetBlendState(null);
                context.PixelShader.SetShaderResource(8, null);
                context.PixelShader.SetConstantBuffer(4, null);
                context.PixelShader.SetShaderResource(0, _mapView);
                context.PixelShader.SetShaderResource(9, _liftView);
                context.PixelShader.SetShaderResource(26, _keptView);
                context.PixelShader.SetShaderResource(2, _puffView);
                context.PixelShader.SetShaderResource(10, _blueView);

                bool rests = _airFilled && FrameTest.Skips(FrameTest.Air);        // (the frame test: the grid as it was last worked out is read)
                bool other = rests ? _airOver > 1 : AirWork(context, ref data, maps, mapSettings, depth, flash);

                _airFilled = true;
                data.AirCells = new Vector4(0f, other ? 2f : 1f, deep, data.AirCells.W);
                if (other)
                {
                    data.AirRight = new Vector4(_airSeen.Right, _airSeen.LensX);
                    data.AirUp = new Vector4(_airSeen.Up, _airSeen.LensY);
                    data.AirBack = new Vector4(_airSeen.Back, 0f);
                    data.AirFrom = new Vector4(new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z) - _airSeen.Middle, 0f);
                }
                context.UpdateSubresource(ref data, _constants);
                for (int n = 0; n < 3; n++)
                    context.PixelShader.SetShaderResource(30 + n, AirSee(n));
                if (ShelterFeed.MenuOpen())
                    AirStatus = wide + " by " + tall + " by " + deep + " sheets, " + ((wide * tall * (long)deep * (_airFlashBox != null ? 14 : 10) + 524288) >> 20) + " MB, "
                        + (_airOver > 1 ? "worked out one frame in " + _airOver : "worked out each frame");
            }
            catch (Exception ex)
            {
                // The setting is left as the owner has it: the part is marked stopped, and is tried again later (see Faults).
                string then = Faults.Stop(Faults.AirGrid, ex);
                Plugin.Log("The air grid stopped (the air is walked on every line meanwhile). " + then + " " + ex);
                AirStatus = "stopped";
                AirLent(context, null, null, false);
                AirRelease();
                data.AirCells = new Vector4(0f, 0f, 0f, data.AirCells.W);
                context.UpdateSubresource(ref data, _constants);
            }
        }

        private static void AirPicture(Device device, int wide, int tall, int deep, Format format, string name, out Texture3D box, out ShaderResourceView see, out UnorderedAccessView into)
        {
            see = null;
            into = null;
            box = GpuMemory.Made(new Texture3D(device, new Texture3DDescription
            {
                Width = wide,
                Height = tall,
                Depth = deep,
                MipLevels = 1,
                Format = format,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.UnorderedAccess | BindFlags.ShaderResource,
            }), name);
            see = new ShaderResourceView(device, box);
            into = new UnorderedAccessView(device, box);
        }

        /// <summary>
        /// This frame's work on the air grid. With "Air and haze" of the PERFORMANCE page at its top, all of it, for this frame's camera. Below it, all of it one frame in two, three or four; the frames
        /// between read it where its own camera saw each place (AirPlace). It is then made for the way the camera will look half way through that time, by how it has been turning, and a little wider than
        /// the view. When the view has turned out of it all the same, after a jump, and while there is lightning, it is worked out at once. True: the grid is another camera's.
        /// </summary>
        private static bool AirWork(DeviceContext context, ref Constants data, ShaderResourceView maps, Buffer mapSettings, ShaderResourceView depth, bool flash)
        {
            var now = new AirCamera
            {
                Right = new Vector3(data.Right.X, data.Right.Y, data.Right.Z), Up = new Vector3(data.Up.X, data.Up.Y, data.Up.Z), Back = new Vector3(data.Back.X, data.Back.Y, data.Back.Z),
                Middle = new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z), LensX = data.Lens.X, LensY = data.Lens.Y,
            };
            int over = (int)PerfPage.Value(PerfPage.Air);
            bool cut = _airTurns > 0 && AirCut(ref now);
            if (cut)
                _airTurns = 0;
            AirWas[_airTurns++ % AirWas.Length] = now;
            AirDone = 0;
            if (over > 1 && _airFilled && !cut && !flash && !_airFlashed && ++_airAge < over && AirHolds(ref now, ref _airSeen))
            {
                _airOver = over;
                return true;
            }

            AirCamera seen = now;
            bool ahead = over > 1 && !cut && !flash;
            if (ahead)
            {
                float frames = 0.5f * (over - 1);
                do
                    seen = AirAhead(ref now, frames);
                while (!AirHolds(ref now, ref seen) && (frames -= 0.5f) >= 0f);
            }

            AirFill(context, ref data, now, seen, ahead, maps, mapSettings, depth, flash);
            _airSeen = seen;
            _airFlashed = flash;
            _airAge = 0;
            _airOver = ahead ? over : 1;
            return ahead;
        }

        // The whole grid worked out for a camera that looks `seen`'s way from where this frame's stands.
        private static void AirFill(DeviceContext context, ref Constants data, AirCamera now, AirCamera seen, bool turned, ShaderResourceView maps, Buffer mapSettings, ShaderResourceView depth, bool flash)
        {
            Constants fill = data;
            fill.Right = new Vector4(seen.Right, data.Right.W);
            fill.Up = new Vector4(seen.Up, data.Up.W);
            fill.Back = new Vector4(seen.Back, data.Back.W);
            fill.Lens.X = seen.LensX;
            fill.Lens.Y = seen.LensY;
            // (And this frame's camera in the place of the grid's own, for finding a line of the grid in the picture's depths: AirSolid.)
            fill.AirCells.Y = turned ? 2f : 1f;
            fill.AirCells.Z = _airDeep;
            fill.AirRight = new Vector4(now.Right, now.LensX);
            fill.AirUp = new Vector4(now.Up, now.LensY);
            fill.AirBack = new Vector4(now.Back, 0f);
            fill.AirFrom = Vector4.Zero;
            context.UpdateSubresource(ref fill, _constants);
            AirLent(context, maps, mapSettings, true);
            ComputeShaderStage card = context.ComputeShader;
            card.SetShaderResource(1, depth);
            card.SetUnorderedAccessView(0, _airBoxInto);
            card.SetUnorderedAccessView(1, _airMostInto);
            card.SetUnorderedAccessView(2, flash ? _airFlashInto : null);
            card.Set(flash ? _airFillStruck : _airFill);
            context.Dispatch((_airWide + 7) / 8, (_airTall + 7) / 8, 1);
            AirLent(context, null, null, false);
            AirDone = _airDeep;
        }

        // What the filling reads, lent to the compute stage, and taken away again. (The record of light is there already: LightBind.)
        private static void AirLent(DeviceContext context, ShaderResourceView maps, Buffer mapSettings, bool on)
        {
            ComputeShaderStage card = context.ComputeShader;
            for (int n = 30; n < 33; n++)
                card.SetShaderResource(n, null);
            card.SetConstantBuffer(0, on ? _constants : null);
            bool mapped = on && maps != null && mapSettings != null;
            card.SetConstantBuffer(4, mapped ? mapSettings : null);
            card.SetShaderResource(8, mapped ? maps : null);
            card.SetShaderResource(0, on ? _mapView : null);
            card.SetShaderResource(1, null);
            card.SetShaderResource(2, on ? _puffView : null);
            card.SetShaderResource(9, on ? _liftView : null);
            card.SetShaderResource(10, on ? _blueView : null);
            card.SetShaderResource(28, on ? VolView[_volNow] : null);
            if (on)
            {
                card.SetSampler(0, _round);
                card.SetSampler(1, _exact);
                card.SetSampler(2, _tile);
                card.SetSampler(3, _smooth);
                ConditionsCard.Bind(card);
                CloudMaps.Bind(card);
                return;
            }

            for (int n = 0; n < 3; n++)
                card.SetUnorderedAccessView(n, null);
            CloudMaps.Unbind(card);
            card.Set(null);
        }

        // Whether the picture before this one was of another place or another view: turned by more than ten degrees at once, or gone much further than in the frame before.
        private static bool AirCut(ref AirCamera now)
        {
            AirCamera was = AirWas[(_airTurns - 1) % AirWas.Length];
            float went = Vector3.Distance(now.Middle, was.Middle), before = _airTurns > 1 ? Vector3.Distance(was.Middle, AirWas[(_airTurns - 2) % AirWas.Length].Middle) : 0f;
            return Vector3.Dot(now.Back, was.Back) < 0.985f || Vector3.Dot(now.Up, was.Up) < 0.985f || went > 20f + 3f * before;
        }

        // Whether a grid has the whole view in it, but for three hundredths of its width at a side.
        private static bool AirHolds(ref AirCamera now, ref AirCamera grid)
        {
            for (int corner = 0; corner < 4; corner++)
            {
                Vector3 line = now.Right * ((corner & 1) == 0 ? now.LensX : -now.LensX) + now.Up * ((corner & 2) == 0 ? now.LensY : -now.LensY) - now.Back;
                float ahead = -Vector3.Dot(line, grid.Back);
                if (ahead < 0.1f || Math.Abs(Vector3.Dot(line, grid.Right)) > 1.06f * grid.LensX * ahead || Math.Abs(Vector3.Dot(line, grid.Up)) > 1.06f * grid.LensY * ahead)
                    return false;
            }

            return true;
        }

        // The camera so many frames on, if it goes on turning as it has over the last few, and a twentieth wider than it is.
        private static AirCamera AirAhead(ref AirCamera now, float frames)
        {
            AirCamera ahead = now;
            ahead.LensX *= 1.05f;
            ahead.LensY *= 1.05f;
            int back = Math.Min(_airTurns, AirWas.Length) - 1;
            if (back < 1)
                return ahead;
            AirCamera was = AirWas[(_airTurns - 1 - back) % AirWas.Length];
            // (The turn between the two, as an axis and an angle: from how each of the three directions went. Small, so their cross products add up to twice the sine times the axis.)
            Vector3 turned = (Vector3.Cross(was.Right, now.Right) + Vector3.Cross(was.Up, now.Up) + Vector3.Cross(was.Back, now.Back)) * 0.5f;
            float sine = turned.Length();
            if (sine < 1e-6f)
                return ahead;
            float angle = Math.Min((float)Math.Asin(Math.Min(sine, 1f)) / back * frames, 0.35f);
            Vector3 axis = turned / sine;
            ahead.Right = TurnedAbout(now.Right, axis, angle);
            ahead.Up = TurnedAbout(now.Up, axis, angle);
            ahead.Back = TurnedAbout(now.Back, axis, angle);
            return ahead;
        }
    }
}
