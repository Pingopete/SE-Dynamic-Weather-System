using System;
using System.Globalization;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    internal static unsafe partial class Sky
    {
        /// <summary>
        /// The new drawing of the cloud (near-far-plan.md; owner: the joiner, the whole). Near cloud from rays of this frame alone, put where they are
        /// needed (CloudDrawNear.cs); far cloud from the planet's map, photographs fixed to the planet and kept for a while (CloudDrawMap.cs); who draws a
        /// piece of cloud by how fast it slides past the camera (Ends and Over, CloudDraw.Contract.cs and Shaders/CloudDraw.hlsl). Nothing seen is kept
        /// on the screen from one frame to the next; no edge is softened and nothing is sharpened afterwards.
        ///
        /// Behind the setting cloudDrawNew (a row of the SETTINGS page, on trial, off by itself), with the new weather's shaders. Called from DrawHeld and from the
        /// offline Picture in place of the walk and the keeping; the near rays' PSDraw then lays the cloud over the world, with the far picture behind it
        /// (LayFar, Shaders/CloudDrawLay.hlsl). Render thread only. Everything made here is let go of in Release (hot reload, device lost).
        ///
        /// What this first whole does of section 3's frame: P (the map's plan), 3 (the cut: the map's leaves, then PSCutFill), 4 (the map's places at the
        /// head of the first lot), 2, 5, 6, 12 (the near rays' own passes, CloudDrawNear.cs, as R1 left them: one lot a spacing), 7 (photographs put
        /// down), 8 (the far picture), 14 (the lay). Not yet: the rays' judge over the far picture and the two lots of R2 (passes 9 to 11),
        /// the plain form and the rungs of section 9 (on a fault of the near rays this frame is drawn the old way).
        /// </summary>
        /// <summary>For the checks (offline pictures): so many frames of the new drawing are drawn before the picture's own, the camera standing (the map's store fills
        /// in that time); and the work the map may spend a frame, in place of its share of the lid (0: its share). A small picture's lid buys less than one photograph.</summary>
        public static float TestDrawWarm = 0f, TestDrawWind = 0f, TestDrawWork = 0f, TestDrawWaits = 1f;
        /// <summary>(Offline, Sky.TestFlickerSays: the near rays' and the map's work as the card last told it, not evened out.)</summary>
        internal static double TestSawNear, TestSawMap;

        /// <summary>The map's places are walked so many times finer than the near rays (shorter steps, as many more of them allowed). A photograph is kept
        /// for many frames and each of its places is one line with nothing beside it to even it out: walked as coarsely as a near ray, far cloud came out
        /// in flecks and holes (the joiner's pictures, 16 December), and it was set to 4. But a line may look 160 times at the most, and walked four times finer one in five of those along a deck
        /// came to its most before it was through: it gave up, and the cloud had holes with sky in them (loose ends 108). At 1 none does, and from 10 km up 1 and 2 are as near the truth (2.06 and 2.03 of 255).</summary>
        public static float TestDrawFine = 1f;

        /// <summary>The views of drawShow, for the settings table and the menu.</summary>
        internal static string[] DrawShowNames => CloudDraw.ShowNames;

        /// <summary>The line under the menu's rows of the new drawing.</summary>
        internal static string DrawSaid => CloudDraw.Said;

        // (Private to Sky: it hands Sky's own Constants to the near rays.)
        private static partial class CloudDraw
        {
            // A number for how cloud is lit: the settings whose work is in a photograph of the map. Where one is moved, the photographs are taken again by and by, as the budget allows.
            private static int LitBy(Resolved use)
            {
                int n = WeatherState.SkyFillLooks ? 1 : 0;
                foreach (float one in new[] { use.CloudScatter, use.CloudScatterDepth, use.CloudGlow, use.CloudNight, use.SilverLining, use.SilverSpread,
                    use.CloudSkyLight, use.CloudSkyColour, use.CloudGroundLight, use.SkyFillCloud, use.WxCloudBright })
                    n = unchecked(n * 31 + one.GetHashCode());
                return n;
            }

            /// <summary>The views of drawShow, in the menu's order.</summary>
            public static readonly string[] ShowNames = { "Off: the cloud", "Near rays blue, map orange", "Cloud both have (test)", "Far cloud alone (test)", "Map off", "No new photographs" };

            /// <summary>The line under the menu's rows.</summary>
            public static string Said = "The new drawing of the cloud is off.";

            // The spacings of the near rays, widest first (16, 8, 4 and 2 pixels: section 5.2). (For the checks, Sky.TestNear asks for the near rays' own sets instead, so that the
            // new drawing with the map off can be held against their own lay: 1 = 8, 2, 1; 2 = 8, 2; 4 = 16, 4.)
            private static readonly int[] Steps = { 16, 8, 4, 2 };
            private static int[] _stepsMade;

            private static int[] StepsNow() => TestNear < 0.5f ? Steps : TestNear < 1.5f ? new[] { 8, 2, 1 } : TestNear < 2.5f ? new[] { 8, 2 } : new[] { 16, 4 };

            private static bool Same(int[] a, int[] b)
            {
                if (a == null || b == null || a.Length != b.Length) return false;
                for (int n = 0; n < a.Length; n++) if (a[n] != b[n]) return false;
                return true;
            }

            private static CloudDrawMap _map;
            private static Buffer _numbers;
            private static DrawConstants _k;
            private static Texture2D _cutSum, _cut, _cutMost, _cutNearest;
            private static RenderTargetView _cutSumTo, _cutTo, _cutMostTo, _cutNearestTo;
            private static ShaderResourceView _cutSumSee, _cutSee, _cutMostSee, _cutNearestSee;
            private static PixelShader _cutFill;
            private static int _cutWide, _cutTall, _wide, _tall;
            private static double _clock;
            private static bool _mapOn;
            private static int _idle;

            /// <summary>(Offline, TestTime: the frames being timed; nothing is waited for inside them.)</summary>
            internal static bool Timing;

            /// <summary>(Offline, TestParts: told after each part of the near rays' work, for the card's clock.)</summary>
            internal static Action<string> Marks;
            private static Constants _laid;

            /// <summary>
            /// What moves in this frame: how fast the camera goes, how fast the cloud is carried and how fast it grows. `moved`: where the camera was a frame ago, from where it is; `passed`: the seconds since;
            /// `speed`: the weather's clock against the player's.
            /// </summary>
            internal static void Moves(ref DrawFrame f, Vector3D moved, double passed, float speed)
            {
                // The game moves the camera sixty times a second and the card draws at its own pace: from one picture to the next the camera has gone no step, or one, or two. Reckoned from one picture alone its
                // speed jumped between nothing and twice what it was. Every photograph of the map taken in a frame `at rest` then began far too near, and in the next frame `at speed` was thrown away again, most
                // of the map from one picture to the next (16 December, the owner's blocks). So the speed is that of the straight line which fits the camera's places of the last three tenths of a second.
                double rate = Math.Max(0f, speed);
                f.Seconds = Math.Min(passed, 0.25);
                f.Rate = rate;
                f.Jumped = passed > 0.5 || moved.LengthSquared() > 2000.0 * 2000.0;
                f.Velocity = Steady(-moved, passed, f.Jumped);
                f.Wind = (Vector3D)CloudMaps.WindHere * rate;
            }

            private const int PlacesKept = 64;
            private const double SpeedOver = 0.3;
            private static readonly Vector3D[] _placeThen = new Vector3D[PlacesKept];
            private static readonly double[] _timeThen = new double[PlacesKept];
            private static int _places;
            private static Vector3D _speed;

            private static Vector3D Steady(Vector3D went, double passed, bool jumped)
            {
                if (passed <= 1e-4 && _places > 0 && !jumped)
                    return _speed;
                // (Carried off to another place, or a picture that took half a second: begun again, and until there is something to go by the speed stays what it was.)
                if (jumped || _places == 0)
                {
                    _places = 1;
                    _placeThen[0] = Vector3D.Zero;
                    _timeThen[0] = 0.0;
                    return _speed;
                }

                // (Places and times are kept as seen from the newest.)
                int keep = 0;
                for (int n = 0; n < _places; n++)
                    if (_timeThen[n] - passed > -SpeedOver && _places - n < PlacesKept)
                    {
                        _placeThen[keep] = _placeThen[n] - went;
                        _timeThen[keep++] = _timeThen[n] - passed;
                    }

                _placeThen[keep] = Vector3D.Zero;
                _timeThen[keep++] = 0.0;
                _places = keep;
                if (_places < 4)
                    return _places > 1 && _speed == Vector3D.Zero ? _placeThen[0] / _timeThen[0] : _speed;
                double middle = 0.0, spread = 0.0;
                Vector3D place = Vector3D.Zero, along = Vector3D.Zero;
                for (int n = 0; n < _places; n++)
                {
                    middle += _timeThen[n] / _places;
                    place += _placeThen[n] / _places;
                }

                for (int n = 0; n < _places; n++)
                {
                    double t = _timeThen[n] - middle;
                    spread += t * t;
                    along += (_placeThen[n] - place) * t;
                }

                return _speed = along / Math.Max(spread, 1e-9);
            }

            /// <summary>Whether the cloud is drawn the new way this frame.</summary>
            public static bool On => WeatherState.CloudDrawNew;

            /// <summary>Its shaders, for the list of those built ahead (besides the near rays' own and the map's).</summary>
            internal static void Shaders(System.Collections.Generic.List<string[]> into)
            {
                into.Add(new[] { NearText, "PSCutFill", "ps_5_0" });
                NearShaders(into);
                CloudDrawMap.Shaders(NewText, into);
            }

            /// <summary>
            /// The cloud of this frame, the new way, up to the lay: afterwards Lay draws it over the world. `held`: the frame's constants, as on the card at b0
            /// (put back by the caller after the lay). False: the near rays could not draw (fault 22 stands), and the caller draws this frame the old way.
            /// </summary>
            internal static bool Frame(ref DrawFrame f, ref Constants held)
            {
                if (Faults.Holds(Faults.NearRays))
                {
                    Said = "New drawing: " + Faults.Brief(Faults.NearRays);
                    return false;
                }

                DeviceContext c = f.Context;
                Device device = f.Device;
                _clock += Math.Min(Math.Max(f.Seconds, 0.0), 0.25);
                double lid = DrawContract.Lid(Math.Max(WeatherState.DrawDetail, 0.05f), f.Width, f.Height);
                double mapWork;
                try
                {
                    Faults.Trip(Faults.NearRays);
                    Common(device, f.Width, f.Height);
                    int[] steps = StepsNow();
                    if (_nearRays == null || _nearRays.Wide != f.Width || _nearRays.Tall != f.Height || !Same(steps, _stepsMade))
                    {
                        Dispose(ref _nearRays);
                        _nearRays = new NearRays(device, f.Width, f.Height, steps);
                        _stepsMade = steps;
                    }

                    // What the last frames cost, and how far off the cloud most of the window shows is (the squares ride along with it).
                    mapWork = Govern(ref f, lid);
                }
                catch (Exception ex)
                {
                    Faults.Stop(Faults.NearRays, ex);
                    Plugin.Log("New drawing of the cloud: the near rays stopped (" + ex.Message + "); the cloud is drawn the old way.");
                    Dispose(ref _nearRays);
                    return false;
                }

                // P: the map's plan on the processor, within its share of the work (section 6: Govern).
                if (WeatherState.DrawShow == 5)
                    mapWork = 0.0;
                else if (TestDrawWork > 0f)
                    mapWork = TestDrawWork;
                // (The plan reckons a photograph's cost by its distance alone; what they really cost is counted, some frames late.)
                _mapOn = WeatherState.DrawShow != 4 && MapPlan(ref f, mapWork / _mapDearer);
                _map?.Plan.Kept(_frames, _mapOn);
                MapTook[(int)(_frames++ % MapTook.Length)] = _mapOn ? _map.Plan.Took : 0.0;

                // b8: the cut's numbers for every shader of the new drawing.
                Numbers(ref f, lid);
                c.UpdateSubresource(ref _k, _numbers);

                // 3: the cut. The map's leaves into the lattice, adding up; then made whole (PSCutFill).
                c.ClearRenderTargetView(_cutSumTo, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, 0f, 0f));
                c.ClearRenderTargetView(_cutMostTo, new SharpDX.Mathematics.Interop.RawColor4(0f, 0f, -2000f, -2000f));
                if (_mapOn)
                    MapPass(c, () => _map.Cut(c, _cutSumTo, _cutMostTo));
                c.OutputMerger.SetBlendState(null);
                c.OutputMerger.SetRenderTargets(null, _cutTo, _cutNearestTo);
                c.Rasterizer.SetViewport(0, 0, _cutWide, _cutTall);
                c.PixelShader.Set(_cutFill);
                c.PixelShader.SetConstantBuffer(DrawContract.ConstantsSlot, _numbers);
                c.PixelShader.SetShaderResource(79, _cutSumSee);
                c.PixelShader.SetShaderResource(80, _cutMostSee);
                c.Draw(3, 0);
                c.PixelShader.SetShaderResource(79, null);
                c.PixelShader.SetShaderResource(80, null);
                c.OutputMerger.SetRenderTargets((RenderTargetView)null);

                GpuTime.Detail(c, "far map setup and cut");
                // 4 to 6 and 12: the near rays, with the map's places at the head of their first lot (written by their CSNearDummy, as kind 1 entries).
                try
                {
                    _nearRays.MapPlaces = _mapOn ? _map.Plan.ShotCount * DrawContract.PlacesInTile : 0;
                    _nearRays.MapShotsTo = _mapOn ? _map.ShotOut : null;
                    _nearRays.Lent = Lend;
                    _nearRays.Coarse(c, PerfPage.At(PerfPage.CloudCoarse));
                    _nearRays.Blown = f.Jumped ? Vector3.Zero : (Vector3)(f.Wind * f.Seconds);
                    _nearRays.Waits = TestDrawWarm > 0f && TestDrawWaits > 0.5f && !Timing;      // (offline: the walk's counts are waited for and said under the picture; not while it is timed)
                    NearRun(c, ref held, f.Depth3D, f.Maps, f.MapSettings, f.Moved, f.WasBack, Marks);
                    // (The near rays' PSDraw reads the constants as their own passes left them: the window's own pixels, nothing nudged or built up. The caller puts the frame's back after the lay.)
                    _laid = held;
                    _laid.Shift = new Vector4(0f, 0f, 1f / f.Width, 1f / f.Height);
                    _laid.Real = new Vector4(1f, 0f, 0f, 1f);
                    _laid.TuneD.Y = 0f;
                    _laid.TuneD.Z = 0f;
                    _laid.TuneD.W = 1f;
                    _laid.Span.W = 0f;
                }
                catch (Exception ex)
                {
                    Faults.Stop(Faults.NearRays, ex);
                    Plugin.Log("New drawing of the cloud: the near rays stopped (" + ex.Message + "); the cloud is drawn the old way.");
                    Dispose(ref _nearRays);
                    return false;
                }

                // 7 and 8: this frame's photographs put down, and the far picture laid at full size.
                if (_mapOn)
                {
                    MapPass(c, () =>
                    {
                        _map.Put(c);
                        GpuTime.Detail(c, "store far tiles");
                        // (The far picture asks the cut what the near rays have twice: MapTwice.)
                        c.PixelShader.SetConstantBuffer(DrawContract.ConstantsSlot, _numbers);
                        c.PixelShader.SetShaderResource(DrawContract.SlotCut, _cutSee);
                        c.PixelShader.SetShaderResource(DrawContract.SlotCutNearest, _cutNearestSee);
                        _map.Lay(c);
                        GpuTime.Detail(c, "lay far tiles");
                    });
                }

                _nearRays.Struck(c, _numbers, _mapOn ? _map.FarLight : null, _mapOn ? _map.FarDistance : null);
                c.Rasterizer.SetViewport(0, 0, f.Width, f.Height);
                Said = Tell(ref f, lid, mapWork);
                _filled = _nearRays;
                return true;
            }

            private static NearRays _filled;        // the near rays whose pictures hold a whole frame

            /// <summary>
            /// The frame test (FrameTest.cs): in place of Frame, and Lay then draws the last picture again. False if there is none of this size: Frame is
            /// to draw. What is kept from frame to frame stays as it was left.
            /// </summary>
            internal static bool Rests(ref DrawFrame f)
            {
                if (_nearRays == null || !ReferenceEquals(_filled, _nearRays) || _nearRays.Wide != f.Width || _nearRays.Tall != f.Height || Faults.NearRays.Stopped)
                    return false;
                _clock += Math.Min(Math.Max(f.Seconds, 0.0), 0.25);
                _nearRays.Rested();
                f.Context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                f.Context.OutputMerger.SetBlendState(null);
                return true;
            }

            // The budget (near-far-plan.md, 6). Work is rays + looks / 55, as the card counted it in the near rays' walk some frames ago (NearRays.Work), so nothing here goes by
            // the time a frame took. The lid is the same wherever the camera is. The near rays have what they ask for first, up to three quarters of it; the map has the rest, and never
            // less than a quarter, or than half while over a tenth of what it should draw has nothing to draw with (then it fills, and the near rays do its part meanwhile). What the
            // near rays ask for is held to what is left by how much they let pass before a square of them is cut (g, NearEase): inside a deck, where every square wants cutting, more
            // passes. Where there is room g is 1, and what may pass is what the setting Detail says (NearTolerance): it is never spent just because it is there. g moves by a few hundredths a frame at the most,
            // up faster than down, so that nothing is seen to jump.
            private static readonly double[] MapTook = new double[NearRays.Later + 1];
            private static long _frames;
            private static double _nearWork, _mapWork, _mapDearer = 1.3;

            private static double Govern(ref DrawFrame f, double lid)
            {
                if (f.Jumped)
                    NearEase = Math.Max(NearEase, 1f);
                double near, map;
                if (_nearRays != null && _nearRays.Work(f.Device.ImmediateContext, out near, out map))
                {
                    TestSawNear = near; TestSawMap = map;      // (offline only: the raw counts of that frame, for the flicker runs' line a picture)
                    _nearWork = _nearWork <= 0.0 ? near : _nearWork + (near - _nearWork) * 0.25;
                    _mapWork = _mapWork <= 0.0 ? map : _mapWork + (map - _mapWork) * 0.25;
                    double took = MapTook[(int)((_frames + MapTook.Length - (_nearRays.Waits ? 1 : NearRays.Later)) % MapTook.Length)];
                    // (And what that frame's photographs hold: by that the plan knows how long each keeps while the camera goes on.)
                    _map?.Plan.Told(_frames - (_nearRays.Waits ? 1 : NearRays.Later), _nearRays.MapSeen);
                    if (took > 0.0 && map > 0.0)
                        _mapDearer += (Math.Min(Math.Max(map / took, 0.5), 2.5) - _mapDearer) * 0.1;
                    double over = _nearWork / Math.Max(lid - (_mapOn ? _mapWork : 0.0), lid / 4.0);
                    NearEase = (float)Math.Min(Math.Max(NearEase * Math.Min(Math.Max(Math.Sqrt(over), over < 0.8 ? 0.975 : 0.99), 1.04), 1.0), 8.0);
                }

                bool filling = _mapOn && _map != null && _map.Plan.Empty > 0.1;
                // (The map's share is reckoned from the smaller lid it has had all along.)
                double pixels = f.Width * (double)f.Height, seconds = Math.Min(Math.Max(f.Seconds, 1e-3), 0.25), turn = 0.0, urgent = 0.0;
                if (!f.Jumped && _aheadWas.LengthSquared() > 0.5)
                    turn = Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector3D.Dot(_aheadWas, f.Ahead)))) * 180.0 / Math.PI / seconds;
                _aheadWas = f.Ahead;
                MapPlan plan = _mapOn && _map != null ? _map.Plan : null;
                double lift = 1.0;
                if (plan != null && !plan.Live && !f.Jumped)
                {
                    // (How long the photographs that are clearly wrong would wait for the measured share alone, as the plan counts work.)
                    double measured = DrawContract.MapWork(lid, _nearWork, filling, pixels, 0.0) / _mapDearer;
                    urgent = plan.Urgent / Math.Max(measured, 1.0) * seconds;
                    lift = DrawContract.MapLift(plan.Empty, (f.Velocity - f.Wind).Length(), turn, urgent);
                }

                // (Up at once, down over half a second: a turn of the head comes in jerks.)
                _mapLift = Math.Max(lift, _mapLift - 2.0 * seconds);
                double work = DrawContract.MapWork(lid, _nearWork, filling, pixels, _mapLift);
                // (The PERFORMANCE page's "Far cloud refresh": photographs are kept so many times as long, and so taking them again is given that much less a frame: MapPlan.Choose. Not while the map has yet to fill.)
                double longer = PerfPage.Value(PerfPage.CloudRefresh);
                if (plan != null)
                {
                    plan.Longer = longer;
                    plan.Sparing = !filling && !f.Jumped && longer > 1.0;
                }

                if (PerfTrace.On)
                    PerfTrace.Put("map_share", "work,lift,turn_deg_s,urgent_s,urgent_work", work, _mapLift, turn, urgent, plan?.Urgent ?? 0.0);
                return work;
            }

            private static double _mapLift = 1.0;

            /// <summary>(Offline, TestRefreshTurns: the map begun anew, so that one flight leaves nothing to the next. And what it keeps to: the width of a place, and the plan's own time.)</summary>
            internal static void TestForget() { _map?.Plan.Forget(); _mapLift = 1.0; NearEase = 1f; _nearWork = _mapWork = 0.0; _mapDearer = 1.3; }
            internal static double TestFine => _map?.Plan.FineNow ?? 0.0;
            private static Vector3D _aheadWas;

            /// <summary>Pass 14: what the near rays' PSDraw reads besides what the sky's drawing always reads (on), and lets go of it again (off).</summary>
            internal static void Lay(DeviceContext c, bool on)
            {
                if (on)
                    c.UpdateSubresource(ref _laid, _constants);
                _nearRays.Show(c, on);
                c.PixelShader.SetConstantBuffer(DrawContract.ConstantsSlot, on ? _numbers : null);
                c.PixelShader.SetShaderResource(DrawContract.SlotCut, on ? _cutSee : null);
                c.PixelShader.SetShaderResource(DrawContract.SlotCutNearest, on ? _cutNearestSee : null);
                c.PixelShader.SetShaderResource(DrawContract.SlotFarLight, on && _mapOn ? _map.FarLight : null);
                c.PixelShader.SetShaderResource(DrawContract.SlotFarDistance, on && _mapOn ? _map.FarDistance : null);
            }

            // What the near rays' compute passes are lent besides the pixel stage's own: the photographs (for MapLine), the cut and b8.
            private static void Lend(DeviceContext c, bool on)
            {
                c.ComputeShader.SetShaderResource(DrawContract.SlotMapShots, on && _mapOn ? _map.ShotsView : null);
                c.ComputeShader.SetShaderResource(DrawContract.SlotCut, on ? _cutSee : null);
                c.ComputeShader.SetShaderResource(DrawContract.SlotCutNearest, on ? _cutNearestSee : null);
                c.ComputeShader.SetConstantBuffer(DrawContract.ConstantsSlot, on ? _numbers : null);
            }

            // A pass of the map's, which sets its own shaders, blend and rasterizer state: the vertex stage is lent the sky's constants (VSLeaf reads the
            // camera), and the sky's own states are put back after it. A throw stops the map (fault 23); the near rays then draw everything.
            private static void MapPass(DeviceContext c, Action pass)
            {
                try
                {
                    Faults.Trip(Faults.CloudMap);
                    c.VertexShader.SetConstantBuffer(0, _constants);
                    pass();
                }
                catch (Exception ex)
                {
                    Faults.Stop(Faults.CloudMap, ex);
                    Plugin.Log("New drawing of the cloud: the planet's map stopped (" + ex.Message + "); the near rays draw the far cloud too.");
                    _map?.Release();
                    _map = null;
                    _mapOn = false;
                }
                finally
                {
                    c.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    c.VertexShader.SetConstantBuffer(0, null);
                    c.VertexShader.Set(_vs);
                    c.Rasterizer.State = _raster;
                    c.OutputMerger.SetBlendState(null);
                    c.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
                    c.InputAssembler.InputLayout = null;
                }
            }

            // P: the map made if it is not, and its plan for this frame. False: no map this frame (it is off, stopped, or has nothing in view).
            private static bool MapPlan(ref DrawFrame f, double work)
            {
                if (!CloudMaps.Ready || Faults.Holds(Faults.CloudMap))
                    return false;
                try
                {
                    Faults.Trip(Faults.CloudMap);
                    if (_map == null)
                    {
                        _map = new CloudDrawMap();
                        _map.Create(f.Device, NewText);
                    }

                    if (!_map.Ready)
                        return false;
                    _map.Window(f.Width, f.Height);
                    _map.Lens(f.TanY);
                    var view = new MapPlan.View
                    {
                        Camera = f.CameraFromMiddle, Ahead = f.Ahead, Right = f.Right, Upward = f.Upward, Sun = f.Sun,
                        TanX = f.TanX, TanY = f.TanY, Width = f.Width, Height = f.Height, Low = f.Low, Depth = f.Depth,
                        Time = _clock, WeatherTime = CloudMaps.DrawnClock, Rate = f.Rate, Jumped = f.Jumped,
                        CameraWind = f.Wind, Moving = f.Velocity - f.Wind, Slide = WeatherState.DrawSlide, Fixed = WeatherState.DrawFixed * 1000.0, Cut = true,
                        FlatFrom = CloudMaps.FlatFrom, LitBy = LitBy(Resolved.Now),
                    };
                    // One snapshot for the batch. Only freshly drawn tiles sample a wind.
                    using (ConditionsView air = Conditions.Take())
                    {
                        view.Air = air;
                        _map.PlanFrame(f.Context, view, work);
                    }
                    return _map.Plan.Count > 0;
                }
                catch (Exception ex)
                {
                    Faults.Stop(Faults.CloudMap, ex);
                    Plugin.Log("New drawing of the cloud: the planet's map stopped (" + ex.Message + "); the near rays draw the far cloud too.");
                    _map?.Release();
                    _map = null;
                    return false;
                }
            }

            // The contract's constants (b8) for this frame.
            private static void Numbers(ref DrawFrame f, double lid)
            {
                double pace = _mapOn ? _map.Plan.Pace : 0.5, rate = Math.Max(1.0, f.Rate);
                double rb = f.Low + 0.2 * f.Depth, h = f.CameraFromMiddle.Length() - rb;
                Vector3D went = (f.Velocity - f.Wind) * pace, toMiddle = -f.CameraFromMiddle;
                double w = 2.0 * f.TanY / Math.Max(f.Height, 1);
                _k = new DrawConstants
                {
                    CutWent = new Vector4((Vector3)went, (float)(3.0 * pace * rate)),
                    CutBall = new Vector4((Vector3)toMiddle, (float)h),
                    CutMore = new Vector4((float)rb, (float)w, WeatherState.DrawSlide, WeatherState.DrawFixed * 1000f),
                    CutUse = new Vector4(0.15f, 0.22f, _mapOn ? 1f : 0f, WeatherState.DrawShow),
                    DrawGrid = new Vector4(_cutWide, _cutTall, DrawContract.CutStep, NearEase),
                    DrawWind = new Vector4((Vector3)f.Wind, (float)f.Seconds),
                    DrawLook = new Vector4(DrawContract.LooksMost, DrawContract.Tolerance, (float)lid, f.Jumped ? 1f : 0f),
                    DrawPace = new Vector4((float)pace, (float)rate, f.Seconds > 1e-4 ? (float)(1.0 / f.Seconds) : 60f, Math.Max(TestDrawFine, 1f)),
                };
            }

            // The line for the menu: the map's own, and where the change stands straight ahead.
            private static string Tell(ref DrawFrame f, double lid, double mapWork)
            {
                var inv = CultureInfo.InvariantCulture;
                string map = _mapOn ? _map.Tell() : Faults.CloudMap.Stopped ? "map: " + Faults.Brief(Faults.CloudMap) : WeatherState.DrawShow == 4 ? "map: off (Show who draws what)" : _map != null && _map.Plan.Live ? "map: live rays during time change" : "map: nothing in view";
                Vector2D ends = DrawContract.Ends(f.Ahead, new Vector3D(_k.CutWent.X, _k.CutWent.Y, _k.CutWent.Z), _k.CutWent.W, -f.CameraFromMiddle, _k.CutBall.W, _k.CutMore.X,
                    _k.CutMore.Y, WeatherState.DrawSlide, WeatherState.DrawFixed * 1000.0, _mapOn);
                string change = ends.X > 0 ? string.Format(inv, "change straight ahead at {0:0.0} to {1:0.0} km", 0.001 / ends.X, 0.001 / ends.Y) : "near rays draw all of it";
                return string.Format(inv, "New drawing: near rays {4:0} work, squares cut at {5:0.0} steps; {0}; {1}; map {6:0} work of {3:0}; lid {2:0}; squares ride at {7:0.0} m, corner at {8:0.00}, {9:0.00}", map, change, lid, mapWork, _nearWork, NearTolerance * NearEase, _mapWork,
                    _nearRays?.Distance ?? 0f, _nearRays?.GridX ?? 0f, _nearRays?.GridY ?? 0f);
            }

            // What does not belong to either part: b8, the cut's lattice and its shader, at this window's size.
            private static void Common(Device device, int wide, int tall)
            {
                if (_numbers == null)
                    _numbers = GpuMemory.Made(new Buffer(device, System.Runtime.InteropServices.Marshal.SizeOf(typeof(DrawConstants)), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "CloudDraw.numbers");
                if (_cutFill == null)
                {
                    using (ShaderBin.Built built = ShaderBin.Compile(NearText, "PSCutFill", "ps_5_0"))
                        _cutFill = new PixelShader(device, built.Bytecode);
                }

                if (_cut == null || wide != _wide || tall != _tall)
                {
                    ReleaseCut();
                    _wide = wide;
                    _tall = tall;
                    _cutWide = (wide + DrawContract.CutStep - 1) / DrawContract.CutStep + 1;
                    _cutTall = (tall + DrawContract.CutStep - 1) / DrawContract.CutStep + 1;
                    Target(device, _cutWide, _cutTall, Format.R16G16B16A16_Float, out _cutSum, out _cutSumTo, out _cutSumSee);
                    Target(device, _cutWide, _cutTall, Format.R16G16B16A16_Float, out _cut, out _cutTo, out _cutSee);
                    Target(device, _cutWide, _cutTall, Format.R16G16B16A16_Float, out _cutMost, out _cutMostTo, out _cutMostSee);
                    Target(device, _cutWide, _cutTall, Format.R16G16_Float, out _cutNearest, out _cutNearestTo, out _cutNearestSee);
                }
            }

            private static void ReleaseCut()
            {
                Dispose(ref _cutSumSee);
                Dispose(ref _cutSumTo);
                Dispose(ref _cutSum);
                Dispose(ref _cutSee);
                Dispose(ref _cutTo);
                Dispose(ref _cut);
                Dispose(ref _cutMostSee);
                Dispose(ref _cutMostTo);
                Dispose(ref _cutMost);
                Dispose(ref _cutNearestSee);
                Dispose(ref _cutNearestTo);
                Dispose(ref _cutNearest);
                _wide = _tall = 0;
            }

            internal static void ForgetPlanet()
            {
                _map?.Release();
                _map = null;
                _mapOn = false;
                _places = 0;
                _speed = Vector3D.Zero;
                Array.Clear(MapTook, 0, MapTook.Length);
                _mapLift = 1.0;
                _aheadWas = Vector3D.Zero;
            }

            // Count only frames with the option off. A transient fallback or an
            // empty sky should leave the near rays and far map ready for use.
            internal static void KeepWhileRequested(bool requested)
            {
                if (requested)
                    _idle = 0;
                else if ((_numbers != null || _nearRays != null || _map != null) && ++_idle >= KeptIdleMost)
                    Release();
            }

            /// <summary>A frame without the new drawing: the rain that is carried from frame to frame ("Rain volume refresh" of the PERFORMANCE page) is not of the frame before when it is next drawn.</summary>
            internal static void Skipped() => _nearRays?.Rested();

            /// <summary>For the checks (Sky.TestRainSound): what is unsound in the rain's picture as it is handed to the next frame.</summary>
            internal static string RainSound(DeviceContext c) => _nearRays?.RainSound(c) ?? "";

            /// <summary>Drop all near and far GPU resources on shutdown, device change or prolonged disuse.</summary>
            internal static void Release()
            {
                _idle = 0;
                Dispose(ref _nearRays);
                DistantRelease();
                _filled = null;
                ForgetPlanet();
                ReleaseCut();
                Dispose(ref _cutFill);
                Dispose(ref _numbers);
                _clock = 0.0;
                _frames = 0;
                _nearWork = _mapWork = 0.0;
                _mapDearer = 1.3;
                NearEase = 1f;
                Said = "The new drawing of the cloud is off.";
            }
        }
    }
}
