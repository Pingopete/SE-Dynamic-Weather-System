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
        /// <summary>For the checks: 1 the new weather on, -1 off, 0 as the setting says.</summary>
        public static float TestNew = 0f;

        /// <summary>For moving pictures outside the game (TestFlicker): how many seconds the weather's clock goes on in one of the player's, sixty frames to the second (0: it stands). 120 is the game's usual pace.</summary>
        public static float TestClockRate = 0f;

        /// <summary>For moving pictures outside the game: the camera, and the weather's clock with it, start as far on as they get in so many frames. A picture that stands still there (no TestFlicker) is what that frame of the moving one ought to be.</summary>
        public static float TestStart = 0f;

        /// <summary>For measuring outside the game: 1 has the card say how long it takes over each pass of a frame, by its own clock.</summary>
        public static float TestParts = 0f;

        // Whether the shaders on the card now are the new weather's (set when they are made: Create).
        private static bool _newIn;

        // ---- the shaders' text ----------------------------------------------------------------------------------------
        //
        // Both weathers are in one text (ShaderSource): what belongs to one of them stands between #ifdef NEW_WEATHER (or
        // #ifndef), #else and #endif. The two are taken apart here and not by the compiler, so that the old weather's text is
        // letter for letter what it was before there was a new one, and a change to one leaves the other's shaders as they are kept.

        private static readonly string[] OldOnly = { "PSCells:ps_5_0", "PSCellSeats:ps_5_0", "PSSpan:ps_5_0", "PSSpanDown:ps_5_0" };
        private static string _oldText, _newText;

        internal static string OldText => _oldText ?? (_oldText = Only(ShaderSource, false));
        internal static string NewText => _newText ?? (_newText = "#define CLOUD_IN_SKY 1\n" + Files(Only(ShaderSource, true)));
        private static string Text => _newIn ? NewText : OldText;

        // Adds a shader to the list of those to be built, in each of the texts that has it.
        private static void ShadersOf(string one, List<string[]> into)
        {
            string[] named = one.Split(':');
            into.Add(new[] { OldText, named[0], named[1] });
            if (Array.IndexOf(OldOnly, one) < 0)
                into.Add(new[] { NewText, named[0], named[1] });
        }

        // The text with only one weather's parts in it. (Other #if lines, and what is between them, are left as they are.)
        private static string Only(string text, bool on)
        {
            var kept = new StringBuilder(text.Length);
            var open = new Stack<int>();        // 0: somebody else's #if; 1: ours, and wanted; 2: ours, and not
            int off = 0, at = 0;
            while (at < text.Length)
            {
                int end = text.IndexOf('\n', at) + 1, first = at;
                if (end == 0)
                    end = text.Length;
                while (first < end && text[first] == ' ')
                    first++;
                bool ours = false;
                if (first < end && text[first] == '#')
                {
                    string line = text.Substring(first, end - first).TrimEnd();
                    if (line == "#ifdef NEW_WEATHER" || line == "#ifndef NEW_WEATHER")
                    {
                        bool wanted = line == "#ifdef NEW_WEATHER" == on;
                        open.Push(wanted ? 1 : 2);
                        off += wanted ? 0 : 1;
                        ours = true;
                    }
                    else if (line.StartsWith("#if", StringComparison.Ordinal))
                        open.Push(0);
                    else if (line == "#else" && open.Count > 0 && open.Peek() != 0)
                    {
                        int was = open.Pop();
                        open.Push(3 - was);
                        off += was == 1 ? 1 : -1;
                        ours = true;
                    }
                    else if (line.StartsWith("#endif", StringComparison.Ordinal) && open.Count > 0)
                    {
                        int was = open.Pop();
                        off -= was == 2 ? 1 : 0;
                        ours = was != 0;
                    }
                }

                if (!ours && off == 0)
                    kept.Append(text, at, end - at);
                at = end;
            }

            return kept.ToString();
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
        internal static byte[] PuffBlock() { return (_puffMaking ?? (_puffMaking = Task.Run(() => MakePuff(PuffSide)))).Result; }

        // ---- each frame -------------------------------------------------------------------------------------------------

        private static float _slabLow, _slabHigh;

        // The new cloud's maps, in the place of the old tables of cells (CellsRun, SpanRun): made, handed to every shader that follows on this context, and the constants that go with them.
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
                    CloudLooks.SeenBy(2f * data.Lens.X * data.Shift.Z, data.Real.X, data.Real.W);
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
                    CloudShade.Run(device, context, data.Planet, _puffView, wait);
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
            // (1.3: sunlit heads as bright as the old cloud's at the owner's own setting. 0.7: some of the sky's blue is lost where cloud lights cloud.)
            data.Ground.Y = 1.3f * use.WxCloudBright;
            data.TuneC.Y = use.WxUnderlight;
            data.Shape2.W = 0.7f;
            if (picture || !there)
                return;
            float under = low + CloudMaps.BaseHere - new Vector3(data.Planet.X, data.Planet.Y, data.Planet.Z).Length();
            data.Rooms.Z = TrailShare(use, under, Math.Max(under, 0f) + data.DriftMore.X);
        }

        // ---- rain and lightning, asked of the cells -------------------------------------------------------------------------

        // How hard it rains at a place, as drawn: RainAt for the new weather. The same steps as the shaders take (RainSetsOut and RainIn).
        private static bool NewRainAt(Vector3D place, out float rate)
        {
            Resolved use = Resolved.Now;
            rate = 0f;
            long hereTicks = _hereTicks;
            if (hereTicks != 0 && System.Diagnostics.Stopwatch.GetTimestamp() - hereTicks < System.Diagnostics.Stopwatch.Frequency && Vector3D.DistanceSquared(place, _hereAt) < 60.0 * 60.0)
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
            rate = NewRains(use, over, falls.From * falls.Low, falls.Wind, falls.Clock, air.Snow) * CloudFalls.Ramp(ref air, over.Swell, falls.Depth, falls.Over) * (float)Math.Exp(-falls.Fallen * Sat((air.Dry - 0.35f) / 0.65f) / (400f * use.Planet.RainHeights));

            // (The gusts' sheets, as the old has them.)
            float ripples = WeatherSurfaces.Gusts.Strength * Materials.Seen(use, air.Snow, m => m.CurtainRipple);
            if (ripples > 0.001f && rate > 0f)
            {
                Vector3 set = WeatherSurfaces.Gusts.Wrapped(place + (Vector3D)falls.Blown, 4096.0) - WeatherSurfaces.Gusts.DriftWrapped(4096.0);
                float sheets = 0.6f * WeatherSurfaces.Gusts.Noise(set / 128f, 32) + 0.4f * WeatherSurfaces.Gusts.Noise(set / 32f, 128);
                rate = Sat(rate * Math.Max(1f + ripples * 1.6f * (sheets * 2f - 1f), 0f));
            }

            rate = Sat(rate * use.PrecipDensity);
            return true;
        }

        // Where what falls at a place in the world has come from. The wind has carried it along on its way down, so it set out from under another part of the cloud than stands over the place.
        private struct Falling
        {
            public Vector3 Way, From;       // the place, and the one it set out from at the cloud's base: ways from the planet's middle
            public Vector3 Blown, Wind;     // how far it was carried, metres; the wind at the cloud, m/s
            public Condition Air;           // at the place
            public double Clock;
            public float Fallen;            // how far it has fallen, metres
            public float Over;              // how far over the cloud's base the place is, metres: nought under it (CloudFalls.Ramp)
            public float Depth;             // of the weather, metres
            public float Low;               // the radius of the planet's low ground, metres
        }

        private static bool FallsFrom(Resolved use, Vector3D place, out Falling falls)
        {
            falls = default(Falling);
            if (!RainPlanet(out Vector3D rainCentre, out falls.Low))
                return false;
            Vector3 rel = (Vector3)(place - rainCentre);
            float r = rel.Length();
            if (r < 1f)
                return false;
            Vector3 way = falls.Way = falls.From = rel / r;
            using (ConditionsView view = Conditions.Take())
            {
                if (!view.Weather)
                    return false;
                falls.Air = view.At(way);
                falls.Clock = view.Clock;
                falls.Depth = view.Depth;
            }

            float u = (float)(Math.Atan2(way.Z, way.X) / (Math.PI * 2.0) + 0.5), v = (float)(0.5 - Math.Asin(MathHelper.Clamp(way.Y, -1f, 1f)) / Math.PI);
            float ground = LiftEased(u, v).X * WeatherMap.GroundLift;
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
            public float Rising;                        // how hard the air rises here (Condition.Rising)
            public float Cover;                         // how much of the sky overhead is low cloud, 0 to 1
            public float Steady, Shower, Drizzle;       // how hard each kind of rain comes out of the cloud that what falls here has come from, 0 to 1
            public float Drops;                         // how large its drops are against the owner's setting; 0: nothing comes down
            public float Outflow;                       // 0 to 1: the edge of a storm's cold air is going over
            public Vector3 OutflowWay;                  // which way it blows
        }

        private static HereNew _newHere;

        /// <summary>The newest of them. Null: the old weather runs, there is no air here, or nothing is known yet.</summary>
        internal static HereNew NewHere => Volatile.Read(ref _newHere);

        /// <summary>Game thread, ten times a second: asks the cells about the camera's place.</summary>
        internal static void NoteNewHere(Vector3D camera)
        {
            HereNew now = null;
            // (Not while the cloud stands stopped: NewWeather.On no longer says so, and an ask that failed would fail and be written
            // to the log ten times a second until CloudsRun tries the cloud again. The flag is read, not Holds: trying again is CloudsRun's.)
            if (Planets.AirHere && CloudCells.Now != null && NewWeather.On && !Faults.NewClouds.Stopped)
                try
                {
                    if (FallsFrom(Resolved.Now, camera, out Falling falls) && CloudAsk.Over(falls.Way, out CloudHere over) && CloudAsk.Over(falls.From, out CloudHere comes))
                        now = new HereNew
                        {
                            Rising = over.Air.Rising, Cover = over.Cover, Outflow = over.Outflow, OutflowWay = over.OutflowWay,
                            Steady = comes.Steady, Shower = comes.Shower, Drizzle = comes.Drizzle, Drops = comes.Rain > 0.002f && CloudFalls.Ramp(ref falls.Air, comes.Swell, falls.Depth, falls.Over) > 0f ? comes.Drops : 0f,
                        };
                }
                catch (Exception ex)
                {
                    Plugin.Log("The new weather could not be asked where the camera is. " + Faults.Stop(Faults.NewClouds, ex) + " " + ex);
                }

            Volatile.Write(ref _newHere, now);
        }

        /// <summary>For the checks: has this be what is known at the camera.</summary>
        internal static void PretendNewHere(HereNew here) => Volatile.Write(ref _newHere, here);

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
