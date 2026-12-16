using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Sandbox.Game.World;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>What lies on the ground at one place, 0 to 1 each.</summary>
    internal struct Lying
    {
        public float Wet, Snow, Dust;
    }

    /// <summary>
    /// What lies on the ground of a planet: how wet it is, how much snow and how much dust is on it. It belongs to the
    /// world and not to the camera: the whole planet is kept, coarsely, all the time, whether anyone is there to see it
    /// or not. A storm on the far side leaves its track of snow, the track melts in its own time, and whoever comes there
    /// later finds what is left of it. A mountain range under snow is white from across the plain, from the air and from
    /// orbit, because it is the same record that is read from everywhere.
    ///
    /// This is the only place it is kept and the only one that changes it. (There were three, each with its own rule: two
    /// flat squares of cells laid out round the camera, and two fields inside the weather model. The squares were read by
    /// the terrain, the model's fields by the blown snow; they disagreed, and past the edge of the far square there was
    /// nothing at all.)
    ///
    /// The planet is cut into 512 by 256 cells by longitude and latitude: the same cells the weather model, the ground
    /// survey and the conditions have. A cell is 1/256 of the way from pole to pole: 740 m on a 60 km planet, 120 m on one
    /// of 10 km. Round the camera there are finer levels of it, squares of cells a quarter and a sixteenth as wide, and what
    /// changes in those is carried up to these (GroundRecord.Near.cs).
    ///
    /// It has a worker of its own and does not need the weather model: with the model switched off, weather set by hand
    /// wets the ground round the camera like any other. Twice a second the game's own update starts one pass on it:
    ///
    ///   Look   for one row of cells in eight, what is coming down there and how warm and windy it is (all of the planet
    ///          every four seconds, and where something is falling sooner, if the planet's clock runs fast). What comes down
    ///          is the rain as it is drawn, by a rule that has no camera in it. Then the same for the finer squares.
    ///   Go     every cell is moved on by the time that has gone: things build up, melt, dry, blow off and are washed off.
    ///          Ground that a finer square covers is moved on there, and the planet's cells follow it.
    ///   Show   a copy of it all is given out, and never changed afterwards. Everybody reads that: the terrain's shader as
    ///          a picture, everyone else through At.
    ///
    /// Time is counted in game updates. How fast ground is covered and dries goes by the player's clock, as it does for
    /// everything else that gets wet; snow melts by the planet's. Both stand still while the weather is held.
    /// </summary>
    internal static partial class GroundRecord
    {
        public const int Wide = WeatherMap.FineW, Tall = WeatherMap.FineH, Cells = Wide * Tall;

        private const int Every = 30;       // game updates from one pass to the next
        private const int Parts = 8;        // a pass looks at one row of cells in so many (and where something is falling at more of them: Hurry)
        private const int Block = 8;        // and which parts of the planet those are is kept by blocks of so many cells each way
        private const float Trace = 0.01f;  // less than this coming down is nothing coming down (Land.Lands)

        // Weather set by hand falls on the ground this far round the camera, as an angle at the planet's middle, and thins
        // away to nothing over this much more: on a 60 km planet twenty kilometres and then twelve.
        private const float HandReach = 1f / 3f, HandFades = 0.2f;

        // ---- what is kept, planet by planet ------------------------------------------------------------------------

        /// <summary>
        /// One planet's ground. Written by the pass alone, and by one pass at a time. It is kept when the planet is left, and
        /// found again as it was, less what has melted and dried meanwhile.
        /// </summary>
        internal sealed class Store
        {
            public long Key;                // the game's number for the planet
            public float Radius;            // its average radius, metres
            public bool Begun;              // what lay there before the weather began has been put in (Begin)
            public bool WithWorld;          // it is kept with the world the game is in (Keep)
            public double Player, Planet;   // up to when it has been moved on, on each of the two clocks (seconds since this copy of the plugin was loaded)

            public readonly float[] Wet = new float[Cells], Snow = new float[Cells], Dust = new float[Cells];

            // The wind the snow came in, m/s towards the east and the north: the average over the snow that lies, so where the
            // heaviest of it fell from counts for most. From it anything standing on the ground can be given its snow on the
            // side it was driven against, long after the storm has gone, without anything having been kept for the thing itself.
            // Nought where no snow lies: the next to fall there has only its own wind.
            public readonly float[] FromE = new float[Cells], FromN = new float[Cells];

            /// <summary>The finer levels round the camera, the coarsest first, as they lay at the last pass (GroundRecord.Near.cs). None on a planet nobody has been to yet.</summary>
            public Square[] Squares = new Square[0];
        }

        // What each cell's weather was when it was last looked at. It is of the planet that was looked at last, and none of it
        // is worth keeping when that changes.
        internal sealed class Looks
        {
            public long Key;
            public int Round;               // how many passes have looked
            public readonly float[] Rain = new float[Cells], Snow = new float[Cells], Dust = new float[Cells];       // how hard each comes down, 0 to 1
            public readonly float[] Warmth = new float[Cells];      // degrees, at the ground
            public readonly float[] Dries = new float[Cells];       // the player's seconds for soaked ground to dry
            public readonly float[] Blows = new float[Cells];       // and for a cover of dust to be blown off it
            public readonly bool[] Busy = new bool[Wide / Block * (Tall / Block)];     // for each block of cells: something is coming down there, or may be by the next look (Hurry)
            public readonly Sky.GroundFalls Falls = new Sky.GroundFalls();
            public CloudShowers.Map Showers;    // the new weather's: where the showers stand all round the planet, for this pass; null: not known
            public GroundSurvey Surveyed;   // the survey of the ground the next was made from
            public readonly float[] Settles = new float[Cells];     // how much of the dust in the air over each cell settles there to be seen, 0 to 1 (Settling)
            public bool Drawn;              // what Asks said in this pass
            public SquareLooks[] Near;      // the same for the finer squares (GroundRecord.Near.cs),
            public long NearKey;            // of this planet;
            public float[] Snowy;           // how much of what falls on the planet's cells round them is snow, to be read between those (SnowyRound),
            public Places Asked;            // the places of them that are being asked about,
            public long AskedFor;           // and how many that has been so far (for the check)
        }

        private static readonly Dictionary<long, Store> Stores = new Dictionary<long, Store>();     // (game thread only)
        private static Looks _looks;                                                                // (the pass only)

        // ---- the rule for one cell ---------------------------------------------------------------------------------

        /// <summary>What the weather is doing to one piece of ground.</summary>
        internal struct Weather
        {
            public float Rain, Snow, Dust;  // how hard each comes down, 0 to 1
            public float Warmth;            // degrees, at the ground
            public float Dries, Blows;      // the player's seconds for soaked ground to dry, and for a cover of dust to be blown off
        }

        /// <summary>How much time has gone, and how fast things go: the same for the whole planet.</summary>
        internal struct Paces
        {
            public float Player, Planet;                        // seconds gone, on the player's clock and on the planet's
            public float BuildRain, BuildSnow, BuildDust;       // the player's seconds for the heaviest fall of each to cover the ground
            public float WashesSnow, WashesDust;                // how fast rain takes each of them off, against how fast it wets
            public float LeavesWet;                             // how wet a full cover of snow leaves the ground as it melts
            public float SnowGoes;                              // over 0: snow goes in so many of the player's seconds, however warm it is (with no weather model nobody knows how warm it is)
        }

        /// <summary>
        /// One piece of ground moved on. Snow piles up while it falls and melts by how warm it is; rain soaks the ground, as
        /// far as rain that hard can, and takes snow and dust off it; ground under melting snow is wet; what is left to itself
        /// dries, or freezes over if it is cold enough, and dust blows off.
        /// </summary>
        internal static void Step(ref float wet, ref float snow, ref float dust, in Weather here, in Paces by)
        {
            if (by.Player <= 0f)
                return;

            float lay = snow, wasWet = wet, wasDust = dust;
            float lasts = by.SnowGoes > 0f ? by.SnowGoes : by.Planet > 0f ? Land.SnowLasts(here.Warmth) * by.Player / by.Planet : float.PositiveInfinity;
            snow = Land.Lands(snow, here.Snow, by.Player, by.BuildSnow, lasts, true);
            float melted = here.Warmth > 0f ? Math.Max(lay - snow, 0f) : 0f;       // (in the cold it goes straight off into the air)
            dust = Land.Lands(dust, here.Dust, by.Player, by.BuildDust, here.Blows);

            float washes = here.Rain * by.Player / by.BuildRain;
            snow = Math.Max(snow - washes * by.WashesSnow, 0f);
            dust = Math.Max(dust - washes * by.WashesDust, 0f);

            float dries = here.Dries;
            if (here.Warmth < 0f && by.Planet > 0f)
                dries = 1f / (1f / dries + by.Planet / by.Player / Land.Freezes(here.Warmth));
            wet = Land.Lands(wet, here.Rain, by.Player, by.BuildRain, melted > 0f ? float.PositiveInfinity : dries);
            if (melted > 0f)
                wet = Math.Min(wet + melted * by.LeavesWet, 1f);

            // (What is not a number, wherever in the weather it came from, changes nothing here: it would lie on this ground for good, and be saved with the world.)
            if (float.IsNaN(wet + snow + dust))
            {
                wet = wasWet;
                snow = lay;
                dust = wasDust;
            }
        }

        /// <summary>
        /// How warm the ground is at a place, from what its conditions say: the height of freezing over it, and how much of
        /// what falls there is snow, which is the ground's own say in it (Land.Cold, the other way about).
        /// </summary>
        internal static float WarmthOn(float freeze, float snow, float height, float depth)
        {
            // (What is as good as all snow is all snow: a share of 0.9999999, which is what an average of ones can come to, is
            // not ground at half a degree of frost.)
            if (snow > 0.001f && snow < 0.999f)
                return 1.5f - 2f * snow;
            float air = (freeze - height) / Conditions.FreezeHeight(1f, Math.Max(depth, 1f));
            return snow > 0.5f ? Math.Min(air, -0.5f) : Math.Max(air, 1.5f);
        }

        // ---- what a pass is asked to do ----------------------------------------------------------------------------

        /// <summary>Weather that is set by hand and not the model's: it falls round the camera.</summary>
        internal struct ByHand
        {
            public bool On;
            public Material Falls;          // what falls; null: rain or snow by how cold each place is
            public float Strength;          // 0 to 1
        }

        /// <summary>Everything a pass goes by, read together on the game's thread as the pass is started. Nothing in it is changed afterwards.</summary>
        internal sealed class Ask
        {
            public Store Store;
            public double Player, Planet;   // up to when the store is to be moved on
            public Vector3 Camera = Vector3.Up;     // the way to the camera from the planet's middle (length 1),
            public double Far;              // and how far off it is, metres
            public float LowRadius, MaxRadius;
            public Resolved Use;
            public bool NewCloud;           // the new weather's cloud is the one that is drawn, and rains
            public ByHand Hand;
            public bool ByItself;           // how fast ground dries is left to the weather; or it is HandDries
            public float HandDries;         // the player's seconds for what is wet here to dry, as surfaces at the camera do
            public Paces Paces;
            public bool Coming;             // the fault view that shows what is coming down is on
            public int Near;                // how many finer levels there may be round the camera. None: the planet's own cells and nothing else, which the camera has no part in (a check may want that)
        }

        // ---- the game's thread -------------------------------------------------------------------------------------

        private static double _player, _planet;         // seconds gone on each clock since this copy of the plugin was loaded
        private static int _tick;
        private static Task _pass;
        private static volatile int _generation;        // a pass begun under another number gives nothing out: what it was working for has been let go
        private static MySession _session;              // the visit to a world that what is kept is of

        /// <summary>Game thread, every update, after the weather model's.</summary>
        public static void Update()
        {
            // (A world can be loaded over another, or over an earlier save of itself, with the same planets in it: what lay on
            // the ground in the visit before is no part of this one.)
            MySession session = MySession.Static;
            if ((session == null || _session != null && !ReferenceEquals(session, _session)) && (Stores.Count > 0 || _shown != null) && !_testHeld)
                Forget();
            _session = session;
            if (session == null)
                return;
            if (_tick % Every == 0)
                GroundSurvey.LetGoOfGone();

            if (!WeatherState.Held)
            {
                _player += 1.0 / 60.0;
                _planet += MathHelper.Clamp(WeatherState.SpeedNow, 0f, 5000f) / 60.0;
            }

            // (One pass at a time. If the last one is not done, the time it is owed is made up in the next.)
            if (++_tick % Every != 0 || _pass != null && !_pass.IsCompleted || Faults.Holds(Faults.GroundRecord))
                return;

            try
            {
                PlanetFrame frame = Planets.Now;
                if (frame.Sky == null || MySector.MainCamera == null)
                    return;

                Ask ask = AskFor(frame, MySector.MainCamera.Position);
                int generation = _generation;
                _pass = Task.Run(() => Pass(ask, generation));
            }
            catch (Exception ex)
            {
                Plugin.Log("Ground record stopped. " + Faults.Stop(Faults.GroundRecord, ex) + " " + ex);
            }
        }

        internal static Ask AskFor(PlanetFrame frame, Vector3D camera)
        {
            PlanetFacts planet = frame.Sky;
            if (!Stores.TryGetValue(planet.Key, out Store store) || !store.WithWorld)
                Stores[planet.Key] = store = Keep(planet, store);

            Planets.Terrain(frame, out Vector3D centre, out float reach);
            _lastCentre = centre;
            _lastReach = reach;
            Vector3D off = camera - planet.Centre;
            double far = Math.Max(off.Length(), 1.0);
            var ask = new Ask
            {
                Store = store, Player = _player, Planet = _planet, Camera = (Vector3)(off / far), Far = far,
                LowRadius = frame.GroundKnown ? frame.LowGround : planet.MinRadius, MaxRadius = planet.MaxRadius, Coming = WeatherState.GroundView == 5,
                Hand = HandNow(frame), Near = NearMost,
            };
            Settle(ask);
            return ask;
        }

        // The settings' part of it.
        internal static void Settle(Ask ask)
        {
            Resolved use = Resolved.Now;
            ask.Use = use;
            ask.NewCloud = NewWeather.On;
            ask.ByItself = WeatherState.FadeAuto;
            ask.HandDries = Math.Max(WeatherState.DryingNow, 1f);
            ask.Paces = new Paces
            {
                BuildRain = Math.Max(WeatherState.BuildOf(Materials.Rain), 1f), BuildSnow = Math.Max(WeatherState.BuildOf(Materials.Snow), 1f),
                BuildDust = Math.Max(WeatherState.BuildOf(Materials.Dust), 1f), WashesSnow = Materials.Snow.WashedBy * use.RainWashes,
                WashesDust = Materials.Dust.WashedBy * use.RainWashes, LeavesWet = Materials.Snow.LeavesWet,
            };
        }

        // Whether what falls where the camera is is as set by hand, and what it is. It goes by the settings, and not by
        // whether the model has weather to give just now: while it is still being worked out, after a world is loaded, whatever
        // strength was once left set by hand is not to be laid on the ground.
        internal static ByHand HandNow(PlanetFrame frame)
        {
            bool model = WeatherState.SkyModel && WeatherState.SkyDrive && !Faults.Model.Stopped;
            if (model && WeatherState.IntensityAuto || !frame.OnSkyPlanet)
                return default;

            Material falls = Materials.Now;
            return new ByHand { On = true, Falls = model && WeatherState.TypeAuto && falls.ByTemperature ? null : falls, Strength = MathHelper.Clamp(WeatherState.StormHere, 0f, 1f) };
        }

        // The world is gone, and all its planets.
        private static void Forget()
        {
            _generation++;
            _session = null;
            Stores.Clear();
            _shown = null;
            _lastReach = 0f;
            InSight = HereWet = HereSnow = HereDust = 0f;
        }

        /// <summary>On unload, before Reset: what lies on the ground is left for the next copy of the plugin.</summary>
        public static void Leave()
        {
            // (Whatever pass is running ends on its own in a few hundredths of a second. If it has not in half a second,
            // nothing is left: half a pass is not a record.)
            _generation++;
            Task pass = _pass;
            if (pass != null && !pass.Wait(500))
            {
                Plugin.Log("Ground record: its pass did not end in half a second; what lies on the ground is not handed on.");
                return;
            }

            var left = new List<byte[]>();
            foreach (Store store in Stores.Values)
                left.Add(Pack(store));
            if (left.Count > 0)
                ReloadRecord.Leave("ground", left.ToArray());
        }

        /// <summary>On load: takes up what the copy before left.</summary>
        public static void Arrive()
        {
            if (!(ReloadRecord.Take("ground", true) is byte[][] left))
                return;

            foreach (byte[] one in left)
            {
                Store store = Unpack(one, out string why);
                if (store != null)
                    Stores[store.Key] = store;
                else
                    Plugin.Log("Ground record: what lay on one planet could not be taken up: " + why);
            }

            if (Stores.Count > 0)
                Plugin.Log("Ground record: what lies on the ground is taken up where the copy of the plugin before left it (planets: " + Stores.Count + ").");
        }

        /// <summary>On unload: lets go of everything, the planets' ground too.</summary>
        public static void Reset()
        {
            Forget();
            _looks = null;
            _pass = null;
            lock (Pool)
                Pool.Clear();
        }

        // ---- the pass, on a thread of the pool ---------------------------------------------------------------------

        private static void Pass(Ask ask, int generation)
        {
            try
            {
                Faults.Trip(Faults.GroundRecord);
                long began = Stopwatch.GetTimestamp();
                using (ConditionsView view = Conditions.Take())
                {
                    // (Held while it is changed: a save of the world copies it out on the game's thread, and waits for it.)
                    lock (ask.Store)
                        Work(ask, view, generation);
                    if (_generation != generation)
                        return;
                    Show(ask, generation);
                }

                Milliseconds = Milliseconds * 0.9 + (Stopwatch.GetTimestamp() - began) * 100.0 / Stopwatch.Frequency;
            }
            catch (Exception ex)
            {
                if (_generation == generation)
                    Plugin.Log("Ground record stopped. " + Faults.Stop(Faults.GroundRecord, ex) + " " + ex);
            }
        }

        /// <summary>The store moved on to the time asked for.</summary>
        internal static void Work(Ask ask, ConditionsView view, int generation)
        {
            Store store = ask.Store;
            // (A made-up planet, outside the game, has no number of its own in the conditions.)
            bool model = view.Weather && (view.Key == store.Key || view.Key == 0L);
            double player = Math.Max(ask.Player - store.Player, 0.0), planet = Math.Max(ask.Planet - store.Planet, 0.0);
            Looks looks = _looks ?? (_looks = new Looks());
            if (model)
                Look(ask, looks, view, (float)planet);
            if (_generation != generation)
                return;

            if (model && !store.Begun)
            {
                Begin(store, looks, view);
                store.Begun = true;
                store.Squares = new Square[0];      // (laid before there was any weather: they are to take up what has just been put on the ground)
                player = planet = 0.0;
            }

            // (A time away from the planet is made up for in one: what was there has had so long to melt and to dry, as warm as
            // the place is now. What fell there meanwhile nobody knows.)
            Paces paces = ask.Paces;
            float gone = (float)planet;
            if (model && player > 10.0)
            {
                paces.Player = (float)(player - 1.0);
                paces.Planet = (float)(planet * (player - 1.0) / player);
                GoOn(ask, looks, true, true, paces);
                planet -= paces.Planet;
                player = 1.0;
            }

            // The finer squares come with the camera (also while the weather is held), and are looked at where they lie now.
            Accompany(ask);
            if (model)
                LookNear(ask, looks, view, gone);

            paces.Player = (float)Math.Min(player, 10.0);
            paces.Planet = (float)planet;
            if (player > 0.0)
                GoOn(ask, looks, model, false, paces);

            store.Player = ask.Player;
            store.Planet = ask.Planet;
        }

        // The middle of each column of cells and of each row, or any other spot in them: the sines and cosines a direction is made of.
        private static void Ways(float acrossBy, float downBy, float[] lonCos, float[] lonSin, float[] latCos, float[] latSin)
        {
            for (int x = 0; x < Wide; x++)
            {
                double lon = (x + 0.5 + acrossBy) / Wide * Math.PI * 2.0 - Math.PI;
                lonCos[x] = (float)Math.Cos(lon);
                lonSin[x] = (float)Math.Sin(lon);
            }

            for (int y = 0; y < Tall; y++)
            {
                double lat = (0.5 - (y + 0.5 + downBy) / Tall) * Math.PI;
                latCos[y] = (float)Math.Cos(lat);
                latSin[y] = (float)Math.Sin(lat);
            }
        }

        private static readonly float[] LonCos = new float[Wide], LonSin = new float[Wide], LatCos = new float[Tall], LatSin = new float[Tall];
        private static readonly float[] SpotLonCos = new float[Wide], SpotLonSin = new float[Wide], SpotLatCos = new float[Tall], SpotLatSin = new float[Tall];

        // What is coming down, how warm it is and how fast things dry: one row of cells in eight each time, all of them the first
        // time on a planet. Rain is looked for at another spot of the cell every time, in an order that fills the cell evenly,
        // so that a shower narrower than a cell is neither missed nor taken for all of it.
        //
        // (`gone`: seconds of the planet's since the last pass.)
        private static void Look(Ask ask, Looks looks, ConditionsView view, float gone)
        {
            Store store = ask.Store;
            if (looks.Key != store.Key)
            {
                looks.Key = store.Key;
                looks.Round = 0;
            }

            bool first = looks.Round == 0;
            int parts = first ? 1 : Hurry(looks, store.Radius, gone), round = looks.Round, turn = first ? 0 : round / parts + 1;
            looks.Round++;
            Resolved use = ask.Use;
            bool drawn = Asks(ask, looks, view);
            Ways((float)((0.5 + turn * 0.7548776662) % 1.0 - 0.5), (float)((0.5 + turn * 0.5698402910) % 1.0 - 0.5), SpotLonCos, SpotLonSin, SpotLatCos, SpotLatSin);

            GroundSurvey survey = GroundSurvey.Of(store.Key);
            if (!ReferenceEquals(survey, looks.Surveyed) || first)
                Settling(looks, survey);
            Condition[] old = view.Old.Cells, next = view.New.Cells;
            float share = view.Share, depth = view.Depth, nearGround = Sky.SurfaceShare(0f), amount = use.PrecipDensity, dusty = use.GroundDust;
            looks.Drawn = drawn;
            for (int y = 0; y < Tall; y++)
            {
                bool due = first || y % Parts == round % Parts, soon = parts < Parts && y % parts == round % parts;
                if (!due && !soon)
                    continue;
                for (int x = 0, at = y * Wide; x < Wide; x++, at++)
                {
                    bool busy = soon && looks.Busy[x / Block + y / Block * (Wide / Block)];
                    if (!due && !busy)
                    {
                        x += Block - 1;
                        at += Block - 1;
                        continue;
                    }

                    ref Condition a = ref old[at], b = ref next[at];
                    float snowy = a.Snow + (b.Snow - a.Snow) * share;
                    float warmth = WarmthOn(a.Freeze + (b.Freeze - a.Freeze) * share, snowy, survey != null ? survey.Height[at] : 0f, depth);
                    float east = a.WindE + (b.WindE - a.WindE) * share, north = a.WindN + (b.WindN - a.WindN) * share;
                    float wind = (float)Math.Sqrt(east * east + north * north) * nearGround;

                    var way = new Vector3(SpotLatCos[y] * SpotLonCos[x], SpotLatSin[y], SpotLatCos[y] * SpotLonSin[x]);
                    float falls = Comes(ask, looks, drawn, way, at, a.Steady + (b.Steady - a.Steady) * share, a.Drizzle + (b.Drizzle - a.Drizzle) * share, a.Low + (b.Low - a.Low) * share, amount);
                    // (Ground that stands up in the cloud has less of it, and what looks out over the sheet has none: as it is drawn.)
                    if (ask.NewCloud && falls > 0f && survey != null && survey.Height[at] > a.Base + (b.Base - a.Base) * share)
                    {
                        var here = new Condition
                        {
                            Base = a.Base + (b.Base - a.Base) * share, Lid = a.Lid + (b.Lid - a.Lid) * share, Deck = a.Deck + (b.Deck - a.Deck) * share,
                            Layered = a.Layered + (b.Layered - a.Layered) * share, Low = a.Low + (b.Low - a.Low) * share,
                        };
                        falls *= CloudFalls.Ramp(ref here, 0f, depth, survey.Height[at] - here.Base);
                    }

                    float dust = Sound((a.Dust + (b.Dust - a.Dust) * share) * looks.Settles[at] * dusty);

                    // (What falls is eased over two looks or so, so that the shape of a shower does not flicker as the spot moves.)
                    float ease = first ? 1f : 0.5f, snows = Sound(falls * snowy), rains = falls - snows;
                    looks.Rain[at] += (rains - looks.Rain[at]) * ease;
                    looks.Snow[at] += (snows - looks.Snow[at]) * ease;
                    looks.Dust[at] += (dust - looks.Dust[at]) * ease;
                    looks.Warmth[at] = warmth;

                    // (How much sun gets through is by the same measure as where the camera is: WeatherState.Overcast.)
                    float overcast = Math.Max(MathHelper.Clamp((a.Low + (b.Low - a.Low) * share - 0.3f) / 0.5f, 0f, 1f), MathHelper.Clamp(falls * 3f, 0f, 1f));
                    looks.Dries[at] = ask.ByItself ? Land.Dries(wind, overcast, warmth) : ask.HandDries;
                    looks.Blows[at] = BlownOff(wind);

                    // The snow that lands now remembers the wind it came in, by how much of the snow that lies it is.
                    if (snows >= Trace && wind >= 0f)
                    {
                        float new0 = Math.Min(snows * ((busy ? parts : Parts) * Every / 60f) / ask.Paces.BuildSnow / Math.Max(store.Snow[at], 0.05f), 1f);
                        store.FromE[at] += (east - store.FromE[at]) * new0;
                        store.FromN[at] += (north - store.FromN[at]) * new0;
                    }
                }
            }
        }

        // One row of cells in how many is to be looked at this time where something is falling, and which blocks of cells those are.
        //
        // With the planet's clock running fast a band of rain has crossed several cells by the time the last of eight rows has its
        // turn. It would be caught at one place in one row and at another in the next, and what it leaves would lie in stripes. So
        // it is to go no further than two cells and a half between two looks at a row, as weather travels (some 15 m/s), if that can
        // be done; and a block is looked at as often as that if something is falling in it, or within as far of it as twice that
        // speed carries. All the rest of the planet, most of it, has its eight turns.
        private static int Hurry(Looks looks, float radius, float gone)
        {
            const int Across = Wide / Block, Down = Tall / Block;
            float cell = (float)Math.PI * radius / Tall;
            int parts = Parts;
            while (parts > 1 && parts * gone * 15f > 2.5f * cell)
                parts /= 2;
            if (parts == Parts)
                return parts;

            var falls = new bool[Across * Down];
            for (int y = 0, at = 0; y < Tall; y++)
                for (int x = 0; x < Wide; x++, at++)
                    if (looks.Rain[at] + looks.Snow[at] + looks.Dust[at] >= Trace)
                        falls[x / Block + y / Block * Across] = true;

            // (Towards a pole the cells are narrower, and the same way goes through more of them.)
            float reach = 1f + parts * gone * 30f / (cell * Block);
            int up = Math.Min((int)reach, Down);
            for (int y = 0; y < Down; y++)
            {
                int along = Math.Min((int)(reach / Math.Max(Math.Sin((y + 0.5) / Down * Math.PI), 0.01)), Across / 2);
                for (int x = 0; x < Across; x++)
                {
                    bool near = false;
                    for (int n = Math.Max(y - up, 0); n <= Math.Min(y + up, Down - 1) && !near; n++)
                        for (int m = -along; m <= along && !near; m++)
                            near = falls[((x + m + Across) & (Across - 1)) + n * Across];
                    looks.Busy[x + y * Across] = near;
                }
            }

            return parts;
        }

        // Dust in the air is dust off the ground, and it does not go far: it is laid where there is loose ground within four
        // cells or so, upwind or not (some three kilometres on a 60 km planet), and not over all the dry country there is. And
        // on ground that is itself loose dust it shows nothing. What the ground is like is the survey's to say: until there is
        // one, no dust is laid.
        private static void Settling(Looks looks, GroundSurvey survey)
        {
            const int Reach = 4;
            looks.Surveyed = survey;
            float[] settles = looks.Settles;
            Array.Clear(settles, 0, Cells);
            if (survey == null)
                return;

            // (The average of the cells round each, taken along the rows and then down the columns.)
            var rows = new float[Cells];
            for (int y = 0; y < Tall; y++)
            {
                float sum = 0f;
                for (int x = -Reach; x < Wide + Reach; x++)
                {
                    sum += survey.Dust[((x + Wide) & (Wide - 1)) + y * Wide];
                    if (x >= Reach + 1)
                        sum -= survey.Dust[((x - 2 * Reach - 1 + Wide) & (Wide - 1)) + y * Wide];
                    if (x >= Reach)
                        rows[x - Reach + y * Wide] = sum / (2 * Reach + 1);
                }
            }

            for (int x = 0; x < Wide; x++)
            {
                for (int y = 0; y < Tall; y++)
                {
                    float sum = 0f;
                    for (int n = -Reach; n <= Reach; n++)
                        sum += rows[x + Math.Min(Math.Max(y + n, 0), Tall - 1) * Wide];
                    int at = x + y * Wide;
                    settles[at] = MathHelper.Clamp(sum / (2 * Reach + 1) * 2f, 0f, 1f) * (1f - 0.9f * MathHelper.Clamp(survey.Dust[at], 0f, 1f));
                }
            }
        }

        // ---- how hard it comes down at a place ---------------------------------------------------------------------
        //
        // These two are the only place that says so: whoever has another rule for where rain falls changes it here and nowhere
        // else. Asks, once for a pass, takes up whatever the rule goes by, so that the whole pass goes by one moment of it;
        // Comes then says it for each spot.
        //
        // It is to be what is seen falling. The old cloud can be asked: its curtains, and the showers under its towers. Until it
        // has been drawn it is the steady rain of the conditions. A low grey sheet in damp air leaves the ground damp under it, a
        // fifth as hard as its drizzle says.
        //
        // The new cloud's rain goes by the new cloud's rule (CloudFalls): steady rain and drizzle of the conditions for the share
        // of a cell that has cloud over it, and the showers from a map of the whole planet's (CloudShowers), which is the same
        // wherever the camera is.

        // True: the old cloud's drawn rain can be asked in this pass.
        private static bool Asks(Ask ask, Looks looks, ConditionsView view)
        {
            looks.Showers = ask.NewCloud ? CloudShowers.For(view) : null;
            return !ask.NewCloud && looks.Falls.Take(ask.Use);
        }

        // 0 to 1, whether as rain or as snow, at a spot (`way`, from the planet's middle) in a cell (`at`). The steady rain, the
        // drizzle and the low cloud are that cell's conditions, 0 to 1 each, and `amount` the one scale on all the rain there is.
        private static float Comes(Ask ask, Looks looks, bool drawn, Vector3 way, int at, float steady, float drizzle, float low, float amount)
        {
            if (ask.NewCloud)
            {
                float under = CloudFalls.UnderAll(low);
                return Sound(CloudFalls.Rate(CloudFalls.SteadyMost * steady * under, looks.Showers != null ? looks.Showers.Rain[at] : 0f, drizzle * under) * amount);
            }

            return Sound(Math.Max(drawn ? looks.Falls.On(way) : steady * amount, 0.2f * drizzle * amount));
        }

        // 0 to 1, and nothing where it is not a number at all: what comes down is kept from one look to the next, and one such would never go again.
        private static float Sound(float v) => v > 0f ? Math.Min(v, 1f) : 0f;

        // The player's seconds for a cover of dust to go when no more is coming down: two hours in still air, and by the cube of
        // the wind near the ground, as wind moves grain: a quarter of an hour in ten metres a second, a few minutes in a gale.
        private static float BlownOff(float wind)
        {
            float w = wind / 5f;
            return 7200f / (1f + w * w * w);
        }

        // Ground nobody has been to yet does not begin bare. What has fallen there before is taken from what the place is like:
        // where it is freezing and the air is not bone dry there is snow, less of it towards the snow line, and where it is
        // raining now it is wet already. From then on it goes by the weather.
        private static void Begin(Store store, Looks looks, ConditionsView view)
        {
            Condition[] old = view.Old.Cells;
            for (int at = 0; at < Cells; at++)
            {
                ref Condition here = ref old[at];
                float cold = MathHelper.Clamp((0.5f - looks.Warmth[at]) / 4f, 0f, 1f), damp = MathHelper.Clamp((0.95f - here.Dry) / 0.3f, 0f, 1f);
                store.Snow[at] = Math.Max(store.Snow[at], Sound(cold * damp));
                store.Wet[at] = Math.Max(store.Wet[at], Land.Reach(looks.Rain[at]));
                bool known = store.Snow[at] > 0f && !float.IsNaN(here.WindE + here.WindN);
                store.FromE[at] = known ? here.WindE : 0f;
                store.FromN[at] = known ? here.WindN : 0f;
            }
        }

        // How much of what falls at a place is what is set by hand: all of it near the camera. (`along`: the cosine of how far off it is, as an angle at the planet's middle.)
        private static readonly float HandWithin = (float)Math.Cos(HandReach), HandWithout = (float)Math.Cos(HandReach + HandFades);

        private static float Handed(float along)
        {
            if (along <= HandWithout)
                return 0f;
            float by = Math.Min((along - HandWithout) / (HandWithin - HandWithout), 1f);
            return by * by * (3f - 2f * by);
        }

        private static void Hand(ref Weather here, in ByHand hand, float by, float warmth)
        {
            float snows = hand.Falls == null ? Land.Cold(warmth) : hand.Falls == Materials.Snow ? 1f : 0f, dusts = hand.Falls == Materials.Dust ? 1f : 0f;
            here.Rain += (hand.Strength * (1f - snows) * (1f - dusts) - here.Rain) * by;
            here.Snow += (hand.Strength * snows - here.Snow) * by;
            here.Dust += (hand.Strength * dusts - here.Dust) * by;
        }

        // Every one of the planet's cells moved on, but for those that a finer square covers. `nothingFalls`: for making up a time away.
        private static void Go(Ask ask, Looks looks, bool model, bool nothingFalls, Paces paces)
        {
            Store store = ask.Store;
            Ways(0f, 0f, LonCos, LonSin, LatCos, LatSin);
            ByHand hand = nothingFalls ? default : ask.Hand;
            if (!model && !hand.On)
                return;

            Vector3 camera = ask.Camera;
            Square finer = store.Squares.Length > 0 && store.Squares[0].There ? store.Squares[0] : null;
            int firstX = finer != null ? finer.X / Square.Finer : 0, firstY = finer != null ? finer.Y / Square.Finer : 0;
            Paces alone = paces;        // (with no model: snow goes as everything does that is wet here)
            alone.SnowGoes = ask.HandDries;
            float[] wet = store.Wet, snow = store.Snow, dust = store.Dust;
            for (int y = 0; y < Tall; y++)
            {
                float up = LatSin[y] * camera.Y, level = LatCos[y];
                bool crossed = finer != null && y >= firstY && y < firstY + Square.Parents;
                for (int x = 0, at = y * Wide; x < Wide; x++, at++)
                {
                    if (crossed && ((x - firstX) & (Wide - 1)) < Square.Parents)
                        continue;
                    float by = hand.On ? Handed(up + level * (LonCos[x] * camera.X + LonSin[x] * camera.Z)) : 0f;

                    // (With no weather model nothing is known of the rest of the planet. Its snow and dust are left as they are,
                    // and what was wet when the camera was there dries as it does here.)
                    if (!model && by <= 0f)
                    {
                        if (wet[at] > 0f)
                            wet[at] = Math.Max(wet[at] - paces.Player / ask.HandDries, 0f);
                        continue;
                    }

                    Weather here = default;
                    if (model && !nothingFalls)
                    {
                        here.Rain = looks.Rain[at];
                        here.Snow = looks.Snow[at];
                        here.Dust = looks.Dust[at];
                    }

                    if (by > 0f)
                        Hand(ref here, hand, by, looks.Warmth[at]);

                    if (here.Rain < Trace && here.Snow < Trace && here.Dust < Trace && wet[at] <= 0f && snow[at] <= 0f && dust[at] <= 0f)
                        continue;

                    if (model)
                    {
                        here.Warmth = looks.Warmth[at];
                        here.Dries = looks.Dries[at];
                        here.Blows = looks.Blows[at];
                        Step(ref wet[at], ref snow[at], ref dust[at], here, paces);
                    }
                    else
                    {
                        here.Warmth = 0f;
                        here.Dries = here.Blows = ask.HandDries;
                        Step(ref wet[at], ref snow[at], ref dust[at], here, alone);
                    }

                    if (snow[at] <= 0f)
                        store.FromE[at] = store.FromN[at] = 0f;
                }
            }
        }

        // ---- the record as plain bytes -----------------------------------------------------------------------------
        //
        // A number that says what this is, the number of this layout, the planet, and then blocks, each with a name, a length
        // and its contents, as the weather model's state has them: whoever reads it finds its blocks by name, passes over those
        // it does not know, and takes nothing up if one it needs is missing. Numbers are kept whole, bit for bit. It crosses a
        // hot reload in this form, and is saved with the world in it (GroundRecord.Keep.cs).

        private const int PackMagic = 0x52475357;       // the letters WSGR
        private const int PackLayout = 1;               // goes up when a block changes its meaning or its form

        private static KeyValuePair<string, float[]>[] Kept(Store store)
        {
            return new[]
            {
                new KeyValuePair<string, float[]>("wet", store.Wet), new KeyValuePair<string, float[]>("snow", store.Snow), new KeyValuePair<string, float[]>("dust", store.Dust),
                new KeyValuePair<string, float[]>("from.east", store.FromE), new KeyValuePair<string, float[]>("from.north", store.FromN),
            };
        }

        /// <summary>One planet's ground as plain bytes. Not while a pass is running.</summary>
        internal static byte[] Pack(Store store)
        {
            using (var stream = new MemoryStream(Cells * 4 * 5 + 256))
            using (var w = new BinaryWriter(stream, Encoding.UTF8))
            {
                w.Write(PackMagic);
                w.Write(PackLayout);
                w.Write(store.Key);
                w.Write(store.Radius);
                w.Write(store.Begun);
                foreach (KeyValuePair<string, float[]> field in Kept(store))
                {
                    var bytes = new byte[field.Value.Length * 4];
                    System.Buffer.BlockCopy(field.Value, 0, bytes, 0, bytes.Length);
                    w.Write(field.Key);
                    w.Write(bytes.Length);
                    w.Write(bytes);
                }

                PackSquares(store, w);
                w.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>A planet's ground from its bytes, or null and why not. It is taken up as it stood: no time counts as having gone since.</summary>
        internal static Store Unpack(byte[] packed, out string why)
        {
            why = null;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(packed), Encoding.UTF8))
                {
                    if (r.ReadInt32() != PackMagic || r.ReadInt32() != PackLayout)
                    {
                        why = "it is in another form";
                        return null;
                    }

                    var store = new Store { Key = r.ReadInt64(), Radius = r.ReadSingle(), Begun = r.ReadBoolean(), Player = _player, Planet = _planet };
                    KeyValuePair<string, float[]>[] fields = Kept(store);
                    int found = 0;
                    while (r.BaseStream.Position < r.BaseStream.Length)
                    {
                        string name = r.ReadString();
                        byte[] bytes = r.ReadBytes(r.ReadInt32());
                        UnpackSquare(store, name, bytes);
                        foreach (KeyValuePair<string, float[]> field in fields)
                        {
                            if (field.Key != name || bytes.Length != field.Value.Length * 4)
                                continue;
                            System.Buffer.BlockCopy(bytes, 0, field.Value, 0, bytes.Length);
                            foreach (float number in field.Value)
                                if (float.IsNaN(number) || float.IsInfinity(number))
                                    throw new InvalidDataException("\"" + name + "\" has something in it that is not a number");
                            found++;
                        }
                    }

                    if (found == fields.Length)
                        return store;
                    why = "part of it is missing";
                    return null;
                }
            }
            catch (Exception ex)
            {
                why = ex.Message;
                return null;
            }
        }
    }
}
