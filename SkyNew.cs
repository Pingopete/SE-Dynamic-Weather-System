using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // The sky's side of the new weather system: which text its shaders are built from, the maps of the new cloud in place of the
    // old tables of cells, the constants that mean something else now, and rain and lightning asked of the cells.
    internal static unsafe partial class Sky
    {
        /// <summary>For moving pictures outside the game (TestFlicker): how many seconds the weather's clock goes on in one of the player's, sixty frames to the second (0: it stands). 120 is the game's usual pace.</summary>
        public static float TestClockRate = 0f;

        /// <summary>For moving pictures outside the game: the camera, and the weather's clock with it, start as far on as they get in so many frames. A picture that stands still there (no TestFlicker) is what that frame of the moving one ought to be.</summary>
        public static float TestStart = 0f;

        /// <summary>For measuring outside the game: 1 has the card say how long it takes over each pass of a frame, by its own clock.</summary>
        public static float TestParts = 0f;

        /// <summary>For finding faults outside the game: 1 paints the rain's picture with what the dust's walk finds at the camera, 2 with what its haze gathers (DustAir.hlsl).</summary>
        public static float TestDust = 0f;

        // ---- the shaders' text ----------------------------------------------------------------------------------------
        //
        // The text (ShaderSource) is the weather's own. (The old weather's parts, between #ifdef NEW_WEATHER, #else and #endif, were
        // taken out of it on 16 December: removal-plan.md, step 6.)

        private static string _newText;

        internal static string NewText => _newText ?? (_newText = WithoutNear(WithoutStruck(WholeText)));

        /// <summary>The same with the smallest gusts in it (between #ifdef SMALL_GUSTS and #endif): for those that ask what the wind does at a place. Apart from the rest for the same reason as the near rays:
        /// the walk through the cloud asks for no gust, and need not be built again for them.</summary>
        internal static string GustText => _gustText ?? (_gustText = "#define SMALL_GUSTS 1\n" + WithoutNear(WithoutStruck(WithoutPart(AllText, "RAIN_WIDE"))));
        private static string _gustText, _allText;

        /// <summary>The whole text, with what only the near rays' shaders read in it (between #ifdef NEAR_RAYS and its #else or #endif).</summary>
        internal static string WholeText => _wholeText ?? (_wholeText = WithoutPart(WithoutPart(AllText, "RAIN_WIDE"), "SMALL_GUSTS"));
        // (With the part, too, that only the passes have which lay the rain by wide cells: CloudDrawNear.cs, DrawText.)
        internal static string AllText => _allText ?? (_allText = WithoutPart(StandsText, "SNOW_STANDS"));
        // (And with the part that goes by the height of the 3D snow, for the three passes and the one map that draw snow blown over it: SnowDeepStands.cs. To all others it is as if there were none.)
        internal static string StandsText => _standsText ?? (_standsText = "#define CLOUD_IN_SKY 1\n" + Files(ShaderSource));
        private static string _standsText;
        // Which of the sky's own shaders ask for the gust at a place. (Found by reading what each of them calls. The rain in the air and the last lay have their own: CloudDrawNear, RainText and DrawText.)
        internal static string TextFor(string entry) => entry == "PSRainMap" || entry == "PSHere" || entry == "PSRain" || entry == "PSRainDust" || entry == "PSDraw" ? GustText : NewText;

        private static string _wholeText;

        // Every other shader gets the text without the near rays' parts. It would leave them out by itself; but a shader is kept under a name made from its whole text (ShaderBin),
        // so one word changed in the near rays had all sixty others built again: twenty minutes, or a minute's wait in the game after a hot reload.
        internal static string WithoutNear(string text, string part = "NEAR_RAYS")
        {
            var kept = new System.Text.StringBuilder(text.Length);
            int deep = 0;               // how many #if deep in a part of the near rays' (0: not in one)
            bool skip = false;
            foreach (string line in text.Split('\n'))
            {
                string l = line.TrimStart();
                if (deep == 0)
                {
                    if (l.StartsWith("#ifdef " + part)) { deep = 1; skip = true; }
                    else if (l.StartsWith("#ifndef " + part)) { deep = 1; skip = false; }
                    else kept.Append(line).Append('\n');
                    continue;
                }

                if (l.StartsWith("#if")) deep++;
                else if (l.StartsWith("#endif") && --deep == 0) { skip = false; continue; }
                else if (l.StartsWith("#else") && deep == 1) { skip = !skip; continue; }
                if (!skip) kept.Append(line).Append('\n');
            }

            return kept.ToString();
        }
        private static string Text => NewText;

        // Adds a shader to the list of those to be built.
        private static void ShadersOf(string one, List<string[]> into)
        {
            string[] named = one.Split(':');
            into.Add(new[] { TextFor(named[0]), named[0], named[1] });
        }

        // Each line //@Name.hlsl gives way to that file.
        private static string Files(string text)
        {
            var whole = new StringBuilder();
            foreach (string line in text.Split('\n'))
                if (line.StartsWith("//@", StringComparison.Ordinal))
                    whole.Append(ShaderText.Get(line.Substring(3).Trim()));
                else
                    whole.Append(line).Append('\n');
            return whole.ToString();
        }

        /// <summary>The sky's block of noise, made once: what the high sheet's own is made from (for the maps, wherever they are drawn).</summary>
        internal static ShaderResourceView PuffView => _puffView;
        internal static byte[] PuffBlock() { return (_puffMaking ?? (_puffMaking = Task.Run(() => MakePuff(PuffSide)))).Result; }

        // ---- each frame -------------------------------------------------------------------------------------------------

        private static float _slabLow, _slabHigh;

        private static int _cloudGeneration;

        // Prepare the current planet's maps and the constants used by later passes.
        private static void CloudsRun(Device device, DeviceContext context, ref Constants data, bool wait, bool picture)
        {
            Resolved use = Resolved.Now;
            var middle = new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z);
            double far = middle.Length();
            bool good = false;
            if (far > 1.0 && !Faults.Holds(Faults.NewClouds))
            {
                try
                {
                    Faults.Trip(Faults.NewClouds);
                    float detail = CloudDraw.On && !Faults.NearRays.Stopped ? Math.Max(WeatherState.DrawDetail, 0.05f) : 0f;
                    CloudLooks.SeenBy(data.Lens.X, _wide, detail, data.Shift, data.Real);
                    good = CloudMaps.Run(device, context, middle / (float)-far, far, _liftView, data.Rise.X, (use.PrecipSlantAuto ? SlantWorkedOut() : use.PrecipSlant) / 8f, PuffBlock(), wait);
                }
                catch (Exception ex)
                {
                    string then = Faults.Stop(Faults.NewClouds, ex);
                    Plugin.Log("The weather's cloud stopped: no cloud is drawn until it is tried again. " + then + " " + ex);
                    CloudMaps.Release();
                    CloudCells.Clear();
                }
            }

            // A different planet can have exactly the same radius and slab.
            // Its previous images and shadows must not be reused during arrival.
            if (_cloudGeneration != CloudMaps.Generation)
            {
                _cloudGeneration = CloudMaps.Generation;
                _volGood = _keptGood = false;
                CloudShade.Release();
                CloudDraw.ForgetPlanet();
            }

            // (What drawing the maps has changed on the context, set as the passes after this expect it.)
            context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            context.InputAssembler.InputLayout = null;
            context.VertexShader.Set(_vs);
            context.PixelShader.SetConstantBuffer(0, _constants);
            context.Rasterizer.State = _raster;
            context.OutputMerger.SetDepthStencilState(_noDepth);
            context.OutputMerger.SetBlendState(null);
            NewPack(use, ref data, picture);
            context.UpdateSubresource(ref data, _constants);
            CloudMaps.Bind(context.PixelShader);
            if (CloudMaps.SlabLow != _slabLow || CloudMaps.SlabHigh != _slabHigh)
            {
                // (The light volume is laid out between the two heights.)
                _slabLow = CloudMaps.SlabLow;
                _slabHigh = CloudMaps.SlabHigh;
                _volGood = false;
            }

            // The pictures of the light that comes down through the cloud to far ground (CloudShade.cs), a few rows more: only while cloud shadow is laid on the ground.
            bool shade = picture ? TestShadow > 0.5f : WeatherState.CloudSunShadow && WeatherState.CloudGroundShadow > 0f && WeatherState.SkyShow == 0;
            if (good && shade && !Faults.Holds(Faults.SunShadow))
            {
                try
                {
                    CloudShade.Run(device, context, data.Planet, data.Sun, _puffView, wait);
                }
                catch (Exception ex)
                {
                    string then = Faults.Stop(Faults.SunShadow, ex);
                    Plugin.Log("Cloud shadow on far ground stopped (and with it the cloud shadow in the game's sunlight). " + then + " " + ex);
                    CloudShade.Release();
                }

                context.OutputMerger.SetTargets((DepthStencilView)null, (RenderTargetView)null);
            }
        }

        // The constants that mean something else with the new cloud. Last of all that is done to them, wherever a set is put together.
        private static void NewPack(Resolved use, ref Constants data, bool picture)
        {
            // (The slab that cloud is looked for in goes from just under the low ground to over the top of the weather, the same all the time: what is clear in it is
            // known from the maps. sunGives.w is how far over its floor the highest cloud base is: rain is looked for up to there.)
            bool there = CloudMaps.Ready;
            float low = data.TuneF.Y, bases = there ? CloudMaps.BaseHigh - CloudMaps.SlabLow : 0f;
            float was = data.Planet.W;
            data.Planet.W = low + (there ? CloudMaps.SlabLow : 0f);
            data.FarOff.X += was - data.Planet.W;       // (how high the camera is over it: see FromHere)
            data.SunGives.W = bases;
            data.More.X = there ? Math.Max(CloudMaps.SlabHigh - CloudMaps.SlabLow - bases, 1f) : 0f;
            // (The density of the old: light is lost at 0.008 of this a metre. 3.125 gives the twenty-fifth part a metre that cumulus has, seen at the steps of a walk; less where the weather is deeper, so that a cloud is as hard to see through on any planet.)
            data.Ground.W = 3.125f / Math.Max(CloudMaps.Big, 0.01f) * use.WxCloudSolid;
            // (Its light: the owner's sliders for the old cloud were set to make up for what the old cloud was. The new one has its own, at 1 as it is in life.)
            // (1.3: sunlit heads as bright as the old cloud's at the owner's own setting. 0.7 for how coloured the light of sky and ground is, at the setting's built-in 0.6444: some of the sky's blue is lost where cloud lights cloud. The 0.7 stood here by itself, and the slider did nothing.)
            data.Ground.Y = 1.3f * use.WxCloudBright;
            data.TuneC.Y = use.WxUnderlight;
            data.Shape2.W = 0.7f / 0.6444f * use.CloudAmbientColour;
            if (picture || !there)
                return;
            float under = low + CloudMaps.BaseHere - new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z).Length();
            data.Rooms.Z = TrailShare(use, under, Math.Max(under, 0f) + data.DriftMore.X);
        }

        // ---- rain and lightning, asked of the cells -------------------------------------------------------------------------

        // How hard it rains at a place, as drawn: RainAt for the new weather. The same steps as the shaders take (RainSetsOut and RainIn).
        private static bool NewRainAt(Vector3D place, out float rate) =>
            NewRainAt(place, out rate, out _, true);

        // A detached camera can be on the other side of a shower, even
        // inside the normal 60 m camera readback allowance.
        internal static void FallingAt(Vector3D place, out float rain, out float flakes)
        {
            // One weather lookup for both sounds. Never use the camera's
            // falling rate or drift contribution for a detached listener.
            bool model = WeatherState.SkyModel && WeatherState.SkyDrive;
            float rate = 0f, snow = 0f;
            bool sampled = model && NewRainAt(place, out rate, out snow, false);
            bool mixed = sampled && WeatherState.Mixes;
            float liquid = mixed ? 1f - Sat(snow) : WeatherState.WaterShare;
            float rainRate = model && WeatherState.IntensityAuto ? rate : WeatherState.IntensityToSave;
            rain = Sat(rainRate * liquid);
            flakes = rate * (mixed ? Sat(snow) : WeatherState.SnowShare);
        }

        private static bool NewRainAt(Vector3D place, out float rate, out float snow, bool camera)
        {
            snow = 0f;
            Resolved use = Resolved.Now;
            rate = 0f;
            long hereTicks = _hereTicks;
            if (camera && hereTicks != 0 && System.Diagnostics.Stopwatch.GetTimestamp() - hereTicks < System.Diagnostics.Stopwatch.Frequency && Vector3D.DistanceSquared(place, _hereAt) < 60.0 * 60.0)
            {
                rate = Sat(_hereRain);
                return true;
            }

            if (!FallsFrom(use, place, out Falling falls))
                return false;
            if (falls.Over > 1.5f * falls.Depth)
                return true;        // (over any cloud there can be)
            if (!CloudAsk.Over(falls.From, out CloudHere over))
                return false;
            Condition air = falls.Air;
            snow = air.Snow;
            rate = NewRains(use, over, falls.From * falls.Low, falls.Wind, falls.Clock, air.Snow) * CloudFalls.Ramp(ref air, over.Swell, falls.Depth, falls.Over) * SurvivingRain(use, ref falls);

            float ripples = Ripples(use, ref falls);
            if (ripples > 0.001f && rate > 0f)
                rate = Sat(rate * Math.Max(1f + ripples * 1.6f * Gusts.At(Gusts.SmallOn ? place : place + (Vector3D)Landing(use, ref falls)), 0f));

            rate = Sat(rate * use.PrecipDensity);
            return true;
        }

        // From the camera as it is now to where the shader has its curtain of rain meet the ground, for `gustFoot`: the ground of the weather's map can lie some tens of metres over or under the real one,
        // and the wind carries the curtain on in that fall. Pockets of ten metres would stand elsewhere in the rain than in the grass under it.
        private static Vector3 SheetFoot()
        {
            HereNew here = NewHere;
            return here == null ? Vector3.Zero : here.Sheet - WeatherState.Up * (float)Vector3D.Dot(ShelterFeed.CameraNow - here.At, WeatherState.Up);
        }

        // How strong the gusts' sheets are in what falls there, and from the place to where that comes down on the ground: there the gust is asked for all of the curtain (RainSetsOut in CloudRain.hlsl, `landing`; the splashes and GlassGusts ask there too).
        private static float Ripples(Resolved use, ref Falling falls) =>
            Gusts.Strength * Ripple(use, falls.Air.Snow);

        // The same before how gusty it is.
        private static float Ripple(Resolved use, float snow) => Materials.Seen(use, snow, m => m.CurtainRipple);

        private static Vector3 Landing(Resolved use, ref Falling falls)
        {
            float depth = falls.Air.Base - falls.Ground;
            return falls.Blown - falls.Wind * (Trails(use, Math.Max(depth, 0f), depth) * Slower(falls.Air.Snow))
                + falls.Way * (falls.Fallen - falls.Over - depth);
        }

        /// <summary>The same two for the rain sound's sides (RainSides), with which way is up: from a place to where NewRainAt asks for the gust in its rain, nowhere else as long as there are any of the smallest gusts. False where there is no weather to ask.</summary>
        internal static bool SheetsAt(Vector3D place, out float ripples, out Vector3 landing, out Vector3 up)
        {
            Resolved use = Resolved.Now;
            ripples = 0f;
            landing = up = Vector3.Zero;
            if (!FallsFrom(use, place, out Falling falls))
                return false;
            ripples = Ripples(use, ref falls);
            landing = Gusts.SmallOn ? Vector3.Zero : Landing(use, ref falls);
            up = falls.Way;
            return true;
        }

        private static float SurvivingRain(Resolved use, ref Falling falls) =>
            (float)Math.Exp(-falls.Fallen * Sat((falls.Air.Dry - 0.35f) / 0.65f) / (400f * use.Planet.RainHeights));

        // Where what falls at a place in the world has come from. The wind has carried it along on its way down, so it set out from under another part of the cloud than stands over the place.
        private struct Falling
        {
            public Vector3 Way, From;       // the place, and the one it set out from at the cloud's base: ways from the planet's middle
            public Vector3 Blown, Wind;     // how far it was carried, metres; the wind at the cloud, m/s
            public Condition Air;           // at the place
            public double Clock;
            public float Ground;           // terrain height over low ground, metres
            public float Fallen;            // how far it has fallen, metres
            public float Over;              // how far over the cloud's base the place is, metres: nought under it (CloudFalls.Ramp)
            public float Depth;             // of the weather, metres
            public float Low;               // the radius of the planet's low ground, metres
        }

        /// <summary>The weather's wind over a place in the world at the frame's moment, m/s, before the ground holds it back; near the ground as the ground turns it. False where there is no weather to ask.</summary>
        internal static bool WindOver(Vector3D place, float overGround, out Vector3 wind)
        {
            wind = Vector3.Zero;
            if (!RainPlanet(out Vector3D centre, out _))
                return false;
            var way = (Vector3)(place - centre);
            if (way.LengthSquared() < 1f)
                return false;
            float ground = SurfaceShare(0f), here = SurfaceShare(overGround);
            float up = ground < 0.999f ? MathHelper.Clamp((here - ground) / (1f - ground), 0f, 1f) : 1f, whole = 1f / Math.Max(ground, 0.05f);
            using (ConditionsView view = Conditions.Take())
            {
                wind = view.WindAt(way, up, whole);
                return view.Weather;
            }
        }

        private static bool FallsFrom(Resolved use, Vector3D place, out Falling falls)
        {
            using (ConditionsView view = Conditions.Take())
                return FallsFrom(use, place, view, out falls);
        }

        private static bool FallsFrom(Resolved use, Vector3D place, ConditionsView view, out Falling falls)
        {
            falls = default(Falling);
            if (!RainPlanet(out Vector3D rainCentre, out falls.Low))
                return false;
            Vector3 rel = (Vector3)(place - rainCentre);
            float r = rel.Length();
            if (r < 1f)
                return false;
            Vector3 way = falls.Way = falls.From = rel / r;
            if (!view.Weather)
                return false;
            falls.Air = view.At(way);
            falls.Clock = view.Clock;
            falls.Depth = view.Depth;

            float u = (float)(Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5), v = (float)(0.5 - Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / Math.PI);
            float ground = falls.Ground = LiftEased(u, v).X * WeatherMap.GroundLift;
            falls.Fallen = falls.Low + falls.Air.Base - r;
            falls.Over = Math.Max(-falls.Fallen, 0f);
            falls.Fallen = Math.Max(falls.Fallen, 0f);

            falls.Wind = Conditions.Along(way, falls.Air.WindE, falls.Air.WindN);
            falls.Blown = falls.Wind * (Trails(use, falls.Fallen, falls.Air.Base - ground) * Slower(falls.Air.Snow));
            falls.From = Vector3.Normalize(rel + falls.Blown);
            return true;
        }

        /// <summary>What the new weather is doing where the camera is, for whatever goes by it on the game's thread: how gusty it is, the wind, how overcast, how large the drops are. Never changed after it is given out.</summary>
        internal sealed class HereNew
        {
            public float GroundRain;                    // physical rate under the cloud, before visual controls
            public float Rising;                        // how hard the air rises here (Condition.Rising)
            public float Cover;                         // how much of the sky overhead is low cloud, 0 to 1
            public float Steady, Shower, Drizzle;       // how hard each kind of rain comes out of the cloud that what falls here has come from, 0 to 1
            public float Drops;                         // how large its drops are against the owner's setting; 0: nothing comes down
            public float Outflow;                       // 0 to 1: the edge of a storm's cold air is going over
            public Vector3 OutflowWay;                  // which way it blows
            public Vector3 Foot => Gusts.SmallOn ? Vector3.Zero : Sheet;       // where the gust of its curtain of rain is asked for, from the camera: with the smallest gusts on, where the curtain passes it (RainIn)
            public Vector3 Sheet;                       // from the camera, as it was then (`At`), to where the curtain of rain it is in meets the ground, metres
            public Vector3D At;
            internal long Moment;                       // (of one that is between two answers: the frame's moment it was made for)
            public float Ripple;                        // how strong the gusts' sheets in what falls here are, before how gusty it is
        }

        // The newest answer, and what was shown when it came: what is shown goes over from the one to the other (AsShown).
        private sealed class HereWay
        {
            public HereNew From, To;
            public long Began, Takes;
            public HereNew Shown;       // the last one made between the two
        }

        private static HereWay _newHere;

        /// <summary>What is shown of them in this frame. Null: there is no air here, or nothing is known yet.</summary>
        internal static HereNew NewHere
        {
            get
            {
                HereWay way = Volatile.Read(ref _newHere);
                if (way?.From == null || way.To == null)
                    return way?.To;
                float share = AsShown.Share(way.Began, way.Takes);
                if (share >= 1f)
                    return way.To;
                long moment = AsShown.Moment;
                HereNew shown = Volatile.Read(ref way.Shown);
                if (shown == null || shown.Moment != moment)
                {
                    shown = Between(way.From, way.To, share);
                    shown.Moment = moment;
                    Volatile.Write(ref way.Shown, shown);
                }
                return shown;
            }
        }

        private static HereNew Between(HereNew a, HereNew b, float share)
        {
            float L(float from, float to) => from + (to - from) * share;
            // (The cold air's edge goes by what it blows, so that it turns as a wind does.)
            Vector3 blows = a.OutflowWay * a.Outflow * (1f - share) + b.OutflowWay * b.Outflow * share;
            float strong = blows.Length();
            // (After a jump it is the new place that the old weather is still in for a tenth of a second.)
            bool far = Jumped(a.At, b.At);
            return new HereNew
            {
                GroundRain = L(a.GroundRain, b.GroundRain), Rising = L(a.Rising, b.Rising), Cover = L(a.Cover, b.Cover),
                Steady = L(a.Steady, b.Steady), Shower = L(a.Shower, b.Shower), Drizzle = L(a.Drizzle, b.Drizzle), Drops = L(a.Drops, b.Drops),
                Outflow = L(a.Outflow, b.Outflow), OutflowWay = strong > 1e-4f ? blows / strong : b.OutflowWay,
                Sheet = far ? b.Sheet : a.Sheet + (b.Sheet - a.Sheet) * share, At = far ? b.At : a.At + (b.At - a.At) * share, Ripple = L(a.Ripple, b.Ripple),
            };
        }

        /// <summary>Whether a camera that was at the one place an instant ago has been put to the other, and has not gone there.</summary>
        internal static bool Jumped(Vector3D was, Vector3D now) => (now - was).LengthSquared() > 200.0 * 200.0;

        /// <summary>The newest answer, for whoever works out the next from it, on the game's thread. Not for showing.</summary>
        internal static HereNew NewestHere => Volatile.Read(ref _newHere)?.To;

        internal static void TellHere(HereNew now)
        {
            HereWay was = Volatile.Read(ref _newHere);
            long moment = AsShown.Moment;
            Volatile.Write(ref _newHere, new HereWay { From = now == null ? null : NewHere, To = now, Began = moment, Takes = AsShown.Takes(was?.Began ?? 0L, moment) });
        }

        /// <summary>Game thread, ten times a second: asks the cells about the camera's place.</summary>
        internal static void NoteNewHere(Vector3D camera)
        {
            HereNew now = null;
            // (Not while the cloud stands stopped: an ask that failed would fail and be written to the log ten times a second until
            // CloudsRun tries the cloud again. The flag is read, not Holds: trying again is CloudsRun's.)
            if (Planets.AirHere && CloudCells.Now != null && !Faults.NewClouds.Stopped)
                try
                {
                    Resolved use = Resolved.Now;
                    Falling falls;
                    CloudHere over, comes;
                    bool known;
                    using (ConditionsView view = Conditions.Take())
                    {
                        known = FallsFrom(use, camera, view, out falls);
                        if (known)
                            CloudAsk.CameraPair(view, falls.Way, falls.Air, falls.From, out over, out comes);
                        else
                            over = comes = default;
                    }
                    if (known)
                    {
                        float ramp = CloudFalls.Ramp(ref falls.Air, comes.Swell, falls.Depth, falls.Over);
                        now = new HereNew
                        {
                            Rising = over.Air.Rising, Cover = over.Cover, Outflow = over.Outflow, OutflowWay = over.OutflowWay,
                            GroundRain = comes.Rain * ramp * SurvivingRain(use, ref falls),
                            Sheet = Landing(use, ref falls), At = camera,
                            Steady = comes.Steady, Shower = comes.Shower, Drizzle = comes.Drizzle,
                            Drops = comes.Rain > 0.002f && ramp > 0f ? comes.Drops : 0f,
                            Ripple = Ripple(use, falls.Air.Snow),
                        };
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log("The new weather could not be asked where the camera is. " + Faults.Stop(Faults.NewClouds, ex) + " " + ex);
                }

            TellHere(now);
        }

        /// <summary>For the checks: has this be what is known at the camera.</summary>
        internal static void PretendNewHere(HereNew here) => Volatile.Write(ref _newHere, new HereWay { To = here });

        // The cores, the gaps and the edge of what falls out of a cloud: Rains in CloudSky.hlsl, word for word. `on`: the place, from the planet's middle, at its low ground's radius.
        private static float NewRains(Resolved use, CloudHere over, Vector3 on, Vector3 wind, double clock, float snow)
        {
            float rate = over.Rain, sharp = Materials.Seen(use, snow, m => m.CurtainSharp), cores = Materials.Seen(use, snow, m => m.CurtainDetail) * Sat((rate - 0.1f) * 10f);
            if (rate <= 0.002f)
                return 0f;
            Task<byte[]> making = _puffMaking;
            if (cores > 0.001f && making != null && making.Status == TaskStatus.RanToCompletion)
            {
                byte[] puff = making.Result;
                CloudMaps.Turns(clock, out float one, out float two, out float inTwo);
                float size = use.Planet.LightLooks;
                Vector3 a = on - wind * one, b = on - wind * two;
                float core = MathHelper.Lerp(PuffAt(puff, a / (3200f * size) + new Vector3(0.15f, 0.55f, 0.35f)).Y, PuffAt(puff, b / (3200f * size) + new Vector3(0.75f, 0.05f, 0.65f)).Y, inTwo);
                float band = MathHelper.Lerp(PuffAt(puff, a / (800f * size) + new Vector3(0.31f, 0.83f, 0.09f)).X, PuffAt(puff, b / (800f * size) + new Vector3(0.59f, 0.27f, 0.71f)).X, inTwo);
                rate = Sat(rate * MathHelper.Lerp(1f, Sat((0.65f * core + 0.35f * band - 0.38f) * 3.2f) * 1.8f, cores));
            }

            float edge = Sat(rate * 4f * sharp);
            return edge * Math.Max(rate, 0.25f * edge);
        }

        // How much lightning the cloud over a place can make, 0 to 1: ThunderAt for the new weather. (Lightning.cs goes by the list of storms itself, CloudAsk.Storms; this is for whoever asks about one place.)
        private static float NewThunderAt(Vector3D place, out Vector3D ground, out Vector3D cloud)
        {
            ground = cloud = place;
            if (!RainPlanet(out Vector3D rainCentre, out float rainLow))
                return 0f;
            Vector3D rel = place - rainCentre;
            double r = rel.Length();
            if (r < 1.0)
                return 0f;
            var way = (Vector3)(rel / r);
            Storm[] near = new Storm[4];
            if (CloudAsk.Storms(way, 12000f * Resolved.Now.Planet.AirDepth, near) == 0)
                return 0f;
            Storm storm = near[0];
            NewStormPlaces(storm, rainCentre, rainLow, storm.Way, out ground, out cloud);
            return Sat(storm.Charge * Resolved.Now.LightningReach);
        }

        /// <summary>Where the ground is under a place in a storm, and the part of its cloud that lightning comes from: half way up it. `way`: out from the planet's middle.</summary>
        internal static void NewStormPlaces(Storm storm, Vector3D rainCentre, float rainLow, Vector3 way, out Vector3D ground, out Vector3D cloud)
        {
            float u = (float)(Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5), v = (float)(0.5 - Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / Math.PI);
            ground = rainCentre + (Vector3D)way * (rainLow + LiftEased(u, v, 4).X * WeatherMap.GroundLift);
            cloud = rainCentre + (Vector3D)way * (rainLow + storm.Base + storm.Height * 0.45f);
        }

        /// <summary>The storms within so many metres of a place in the world, the strongest first, and the middle of each cloud's base. Gives how many. `rate`: how fast the weather's clock is running (CloudAsk.Storms).</summary>
        internal static int StormsNear(Vector3D place, double within, Storm[] storms, Vector3D[] bases, out double rate)
        {
            rate = 0.0;
            if (!RainPlanet(out Vector3D rainCentre, out float rainLow))
                return 0;
            Vector3D rel = place - rainCentre;
            double r = rel.Length();
            if (r < 1.0)
                return 0;
            int found = CloudAsk.Storms((Vector3)(rel / r), (float)within, storms, out rate);
            for (int n = 0; n < found; n++)
                bases[n] = rainCentre + (Vector3D)storms[n].Way * (rainLow + storms[n].Base);
            return found;
        }

        /// <summary>The ground under a place in the world, as the map of its height has it.</summary>
        internal static Vector3D GroundUnder(Vector3D place)
        {
            if (!RainPlanet(out Vector3D rainCentre, out float rainLow))
                return place;
            NewStormPlaces(default(Storm), rainCentre, rainLow, (Vector3)Vector3D.Normalize(place - rainCentre), out Vector3D ground, out _);
            return ground;
        }
    }
}
