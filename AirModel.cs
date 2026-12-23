using System;
using System.Threading.Tasks;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    /// <summary>
    /// The numbers the weather's rules go by, in one place. Times are in crossings (the time the air takes to go one radius of the planet at 10 m/s:
    /// 6,000 s on the stock planet) or in shares of a day, heights in shares of the weather's depth, distances in radians or shares of the depth: so the
    /// same numbers hold on every planet. Winds are metres a second everywhere.
    /// </summary>
    internal static partial class AirRules
    {
        // the air mass
        public static float Coldest = -12f, SunWarms = 43f;         // C: what ground without sun asks the air to be, and how much more the equator's sun gives it
        public static float HourWarms = 14f;                        // C for each share of sun over or under the day's mean, where the day is long against a crossing
        public static float DarkCools = 14f;                        // C: how much colder still the middle of a side that never sees the sun
        public static float AirTakes = 1f;                          // crossings for the air to become what the ground asks
        public static float Fall = 28f;                             // C colder at the top of the weather than at the low ground, for ground that reaches up there
        public static float Swing = 14f;                            // C between full sun and deep night at the ground, for ground that heats readily
        // the wind
        public static float BeltSpeed = 7f;                         // m/s in the middle of a belt
        public static float Rub = 2.5e-4f, RubMore = 1.5e-5f;       // friction at the ground, /s, and more of it for each m/s
        public static float RubCloud = 0.45f;                       // share of it at cloud height
        public static float RubUpper = 6e-5f, RubUpperMore = 2e-6f; // and higher up
        public static float WarmLow = 1.2e-4f;                      // m/s2 for each K a radian: warm air makes low pressure at the ground
        public static float WarmHigh = 8e-4f;                       // and high pressure aloft
        public static float WarmMost = 45f;                         // K: air warmer or colder than its belt by more than this makes little more pressure (cold air lies shallow)
        public static float Steer = 0.45f;                          // lows go at this share of the wind higher up
        public static float TurnLeast = 1.2e-3f;                    // /s: the turning a low's own wind has at the least, where the planet spins
        // lows
        public static float LowSize = 0.055f, LowSpread = 0.38f;    // radians from its middle to its strongest wind, and how unequal they are
        public static float LowWind = 15f, LowWindSpread = 0.35f;   // m/s, strongest wind of a middling low when grown
        public static float Births = 30f;                           // lows born in a crossing over the whole planet, if all of it were as ready as a middling front
        public static float LowReach = 4.5f;                        // how far its wind goes, in sizes
        public static float LowGrows = 3.6f, LowFades = 1f;         // for one turn of its own wind: how fast a well fed one grows, and how fast any fades
        public static float LowMixes = 2.6f;                        // turns after which its own air is wound up and mixed
        public static float LowDrift = 0.4f;                        // m/s toward the pole when grown
        // their arms, and how the cloud of a full sky is broken up (AirModel.Arms.cs)
        public static float ArmOpen = 1.3f, ArmWinds = 2.3f;        // how far round an arm goes for each time it gets e times as far from the middle: when born, and how much more when wound up
        public static float ArmGoes = 0.35f, ArmLumps = 0.6f;       // how fast the arms go round, against the low's own wind; and for how many of its turns a lump in them lasts
        public static float ArmRagged = 1.7f, ArmSharp = 1f;        // how far the lumps push an arm to and fro, radians; and how narrow the arms are against the gaps
        public static float ArmSecond = 0.6f;                       // how strong the second arm of a front's low is against the leading one
        public static float OwnFull = 6f, OwnRain = 0.8f, OwnRises = 0.35f, OwnMost = 1.2f, OwnYields = 0.6f;       // what makes an arm or a lump of the air itself, the most it counts, and how much of it gives way under the arms of a low
        public static float ShieldHolds = 0.95f;                    // how far steady rain, and what lies round it, keeps the sky closed
        public static float GapFrom = 4.2f, GapOpens = 6f, ArmFills = 5f, ArmFinds = 0.05f;                        // how far the sky opens between two arms and fills on one (on the scale where a share is as far from nothing as from all); and how much of that filling even an almost clear sky gets
        public static float HighOpens = 0.92f, HighThins = 0.7f;    // and the high sheet between two arms; and how much of it is left out where it is quite full: solid from rim to rim it was a lid of its own over everything
        public static float FloorDeep = 0.11f, FloorWet = 0.15f, CrestDeep = 0.13f, CrestDeck = 0.22f;     // depths: the floor of a full sky, more where steady rain falls, more on an arm, and more there where the layered cloud is deep
        // the air above
        // K: how much colder than the air mass under it the air above would be by itself, over cold ground, and how much more over the hottest. Under 0 it lies warmer: that is the lid which most days
        // have in a temperate or cold country, so that low air wants more than its own warmth, a front or a wet hot day, to break through. (At 1.5 and 6 it thundered on 62 of 100 days there.)
        // (13 over the hottest and not 10.5: the low air of the hot lands was worth less than nothing against the air above it, on the mean of a day, so the towers there stopped half way up. At 14 thunder was heard in 28 of 100 hours at the equator. At 11.5 fewer towers carry the low air's water up, and the nights there close over twice as often.)
        public static float HighCools = -7f, HighCoolsWarm = 13f;
        public static float HighSinks = 7f, HighLifts = 3f;         // K: how much warmer air that sinks broadly gets it, and how much colder air that is lifted
        public static float HighWarms = 90f;                        // K a crossing that showers over the whole of a place would warm it
        public static float HighDries = 1f;                      // share a crossing in which it dries of itself
        // water
        public static float WetAt15 = 9f, WetSteep = 0.05f;         // g/kg that fills air of 15 C, and how much steeper for each K
        public static float GivesOff = 0.36f;                        // crossings for open water to fill the air over it
        public static float GivesDark = 1.05f, GivesSun = 0.1f;      // how fast that goes without sun, and how much faster in full sun (warm air takes up more by itself: it goes by what would fill air as warm as the ground)
        public static float Dries = 0.42f;                           // share a crossing of the low water lost by stirring in the air above, by full heating
        public static float HighLandFrom = 10f, HighLandDries = 0.25f;  // K colder: land that is higher than that stands up into that drier air. How much more of it is lost there, for each K beyond: without it such land lies in cloud for good
        public static float Scale = 2500f;                          // m: height of the cloud base over ground with quite dry air, on the stock depth
        public static float CloudFrom = 0.61f, CloudFull = 0.89f;    // fullness at the top of the stirred air where cloud begins, and where it closes
        public static float DryEats = -0.5f, DampFeeds = 2.4f;      // an instability under upper air of a fullness h counts so much: DryEats + DampFeeds x h, none under 0 (dry air up there eats what rises through it)
        public static float BreaksBy = 12f;                         // K that low air is worth over the air above for an instability of 1
        public static float SheetFrom = 0.69f, SheetBy = 7f;        // fullness from which cloud holds with nothing rising into it, and how fast it comes to hold all of it
        public static float HeapsOpen = 0.8f, HeapsOpenBy = 0.7f;    // share of the sky that opens between heaps where the sun stirs the air well and the air above holds no water (three tenths of that where it is full, as what the stirring dries goes by it too), and how fast it comes to that
        public static float AridDries = 0.24f;                      // how much less full the air over a desert is at the top of the stirred layer, besides what its sinking takes
        public static float AridLid = 20f;                          // K: how much warmer the air over a desert lies than its neighbours' (it sinks there): taken from what low air is worth
        public static float FogNight = 0.52f;                       // how much fuller the air gets that lies on wet ground through a still, clear night
        public static float FogStill = 9f, FogStillBy = 0.15f;     // m/s of wind over the ground from which a night is too windy for that, and how fast it comes below it (on a clear night the air at the ground comes to rest under a good deal of wind. From 4.5 on only the calm belts had fog, a line right round the planet at 27 degrees)
        public static float LidOver = 1.35f;                        // ordinary heaps reach this many times as high as the air is stirred
        public static float SheetNight = 0.05f;                     // share of the weather depth that the air under a sheet which nearly closes the sky stays stirred to through the night: its top cools, the cold sinks through it and keeps it turning over, so the sheet holds and thickens till morning
        public static float LidMoist = 4f;                          // and so much more again where the air round the cloud is moist (fully where Condition.Dry is 0.3 and under, none from 0.5, and none over a desert): dry air mixed into a heap from above stops it, moist air lets it grow on, high enough to shower
        // storms by the hour
        public static float NightKept = 0.6f;                       // share of the ground's cooling at night that the air a storm feeds on does not have: only what lies on the ground cools so far, and the day's air keeps over it
        public static float StormsKeep = 0.7f;                      // rising air that is left where the air goes on by itself (CellRule.GoesOn), when no sun stirs it: storms go on into the night
        public static float StirsLag = 0.8f, StirsDeep = 3.3f;      // how much of the rising air over sunny ground goes by how high the air is stirred by now (1/StirsDeep of the depth for all of it): so heaps are strongest some hours after noon
        public static float CellRides = 1f;                         // ordinary lives: how far from the middle of its life a cell's way with the wind is reckoned at the most (CellRule.Rides)
        // few storms (CellRule.Few.cs)
        public static float StormsFew = 0.4f;                       // of the cells that could go through the lid and flash, how many do, with Thunderstorms at 1 (at 3: all of them)
        public static float StormsElse = 0.2f;                      // the share of the instability above the lid that the others get: they stay heaps, some with a shower
        public static float StormsMore = 0.25f;                     // how much more the low air is worth for each 1 of Thunderstorms over 1
        public static float FlashFrom = 0.5f, FlashTo = 0.68f;      // share of a storm's life at which its lightning begins to go, and is gone: its rain has choked what rose into it
        // (trials of the water of the air higher up: at these values the model is as it was)
        public static float TryHighGo = 0.6f;                       // share of the wind up there that carries that air
        public static float TryBack = 0f;                           // how much of what flows across the lines of pressure low down comes back higher up and carries that air
        public static float TryBackLows = 0f;                       // the same with the lows' own inflow in it
        public static float TryKeen = 0f;                           // 1: that air is read off a smooth curve when it is carried (cubic, held between its neighbours) and so is not smeared out
        public static float TryEvery = 1f;                          // it is carried once in so many steps
        public static float TryFreeze = 0f;                         // how much of the water itself, not of the fullness, is what is carried: air that gets into colder country fills up
        public static float TryHighFrom = 0.45f, TryHighFull = 1f;   // fullness from which there is high cloud, and where it closes
        public static float TryHighLift = 4f, TryHighTo = 1.15f, TryHighRest = 0.25f, TryHighRain = 1.2f, TryHighSink = 0.8f;
        public static float TryGets = 0f;                           // share of the water the low air loses by stirring that the air higher up gets
        // (trials of the low water and the low sheets)
        public static float TryClimbs = 0.25f;                      // how much of the broad lift is air blown up a slope
        public static float TrySlopeRain = 0f;                      // how much of the water that air blown up a slope can no longer hold falls there
        public static float TryVents = 0.5f;                        // water that the heaps take up out of the low air
        public static float TrySource = 0f;                         // 1: the control Moisture says how much water the ground has to give, and not how full it can fill the air
        public static float TryHighRoot = 0f;                       // 1: how much of the sky the high cloud hides goes by the usual rule for cloud in air that is not equally full everywhere, 1 - root((1 - h) / (1 - from)), and not by an S curve
        public static float TryBackWarm = 1f;                       // the warmth up there goes with that return flow too (0: what the flow brings and what its sinking and rising do to the warmth cancel out)
        public static float TrySlopeShown = 0f;                     // over 0: what of that rain of the slopes goes over this much is told as steady rain too
        public static float TryPlain = 0f;                          // (trial: the plain form only, for what has not been put into the wide one)
        // anvils
        public static float AnvilFrom = 0.55f;                      // share of the room under the top of the weather from which a tower through its lid begins to spread
        public static float AnvilBegins = 1.2f, AnvilSpreads = 0.6f, AnvilStretch = 4f; // half-widths of its tower that it begins with, and that it grows by while that stands; and how much longer it gets down the wind for each of its lean
        // rain
        public static float SteadyFrom = 0.21f, SteadyBy = 2.2f;    // broad lift where steady rain begins, and how fast it comes to full
        public static float DrizzleFrom = 0.9f;                     // fullness at the top of the stirred air where a sheet begins to drizzle
        public static float DrizzleClosed = 0.85f;                  // cover from which a sheet is closed enough to drizzle: what the sun has broken up into heaps does not
        // fronts
        public static float ComesBy = 32f;                          // K a crossing that it gets colder by the wind alone: from about here cold air that comes on counts as a front's
        public static float WarmCounts = 0.35f;                     // warm air that comes on takes so much of its own from that: a warm front throws nothing up
        public static float FrontWide = 0.6f;                       // depths: over how far round its line a cold front tells. The largest heaps stand 1.1 depths apart, and most would miss a narrower one.
        public static float ColdSinks = 3f;                         // how hard the cold air sinks and spreads behind the line: that clears the sky there for some two or three depths
        public static float FrontLifts = 1.8f;                      // rising air before a strong cold front, on top of what any front gives
        public static float FrontRaises = 0.04f;                    // depths that the lid is raised there for each g/kg the air holds: heaps under it get high enough to rain. It is the lid alone that rises, not the stirred layer: that keeps for an hour and more, and left grey drizzle behind every front on a long day
        public static float FrontFeeds = 5f;                        // K that low air is worth more there for each g/kg it holds: the warmest and wettest of it goes first, and here and there breaks through
        // ---- TRIALS (part heat, 22 December): each off at 0, and then the model is the old one to the bit
        public static float TryClimb = 0f;                          // s, at the stock depth: how long the air of a tower is on its way up. A storm goes by the air that went into it then, not by the air of this moment
        public static float TryLid = 0f, TryLidWorn = 0.25f, TryLidLift = 2f, TryLidSinks = 0.5f;   // K that low air wants to get through the lid; the stirred depth (share of the weather's) at which it is worn away; how lift thins it; and what sinking air adds
        public static float TryStorms = 0f;                         // 1: the storms that stand (the cells' own rule) dry and cool the low air under them and warm the air above, there and then, in place of a mean over the country
        public static float TryPool = 9f, TryDries = 0.3f;          // K of the cold air under a storm at the most, and the share of the low air's water that its downdraughts take
        public static float TryEven = 0f, TryEvenBy = 0.35f, TryWave = 40f;     // times a crossing that the warmth of the air above is evened out by waves, over how many radians, and how fast those go (m/s): where the planet turns the air little, far
        public static float TryCools = 0f, TryHolds = 0.15f;        // K a crossing that the sky takes from the air above, everywhere the same, in place of following the ground under it; and what is left of that following where the air is not turned
        public static float TryGust = 0f, TryGustLasts = 900f;      // rising air where the cold air of a storm pushes out under the warm, all round it; and s that it goes on after the storm
        public static float TryChokes = 0f;                         // times in 900 s that the cold air under a storm takes the place of the warm air that was on its way up there
        public static float TryGustTurn = 0f;                       // how much less of that rising air there is where the wind hardly changes with height
        public static float TryRise = 0f;                           // s, as TryClimb: the same for how strongly the air rises that the cells are told of
        public static float TryLobes = 0f;                          // 1: the cold air under a storm runs out in lobes and farther down the wind, and thins toward its edge, in place of an even round
        public static float TryCarried = 0f;                        // 1: what TryClimb and TryRise remember goes along with the wind that carries the clouds (a front's storms go with the front)
        // ---- TRIALS (the challenge of the joint design)
        public static float TryGustEdge = 0f;                       // over 0: the rising air at the rim of a storm's cold air goes by how steeply that cold air ends (K a km for all of it), and lasts as long as that lies there; no memory of its own
        public static float TryBooks = 0f;                          // 1: a storm warms the air above by the warmth of the water that its rain takes, and by nothing else (HighWarms out of use for it)
        public static float TryRoom = 1f;                           // the bounds of a low's size times so much (they were set for LowSize 0.055)
        public static float TryRestBy = 0f;                         // over 0: what the air higher up dries towards goes by how full the planet's low air is on the mean, and is all of TryHighRest where that is so full: a dry planet, or thin air, has no water up there out of nothing
        public static float TrySinks = 0f;                          // how much more the low air dries where air sinks (times 0.8)
        // ---- TRIALS (the joint design)
        public static float TryUpWind = 0f, TryUpSlope = 1.6f;      // how far the wind higher up goes by the warmth of the air up there itself, and not by the low air's; and how much more each K of it counts (its slope is so much less)
        public static float TryMoistBy = 0f;                        // 1: lows that live on rain are born and fed where low air is worth more than the air above it and that is moist, whatever the degrees and g/kg; 0: by fixed degrees and g/kg
        public static float TryLevel = 0f;                          // radians: how far round waves even out the warmth of the air above where the planet turns the air little (TryWave: how fast they go)
        public static float TryRound = 0f;                          // m/s: air that meets high ground goes round it in a wind much weaker than this and over it in a stronger one (cold and still it can not climb): so the lift on slopes comes with the wind of lows and not from every steady breeze
        public static float TrySteadyWarms = 0f;                    // K a crossing that steady rain over the whole of a place would warm the air above
        public static bool Trying => TryGust > 0f || TryRise > 0f || TryClimb > 0f || TryLid > 0f || TryStorms > 0f || TryEven > 0f || TryCools > 0f || TryGlide > 0f || TryGlideSinks > 0f || TryHeld > 0f || TryFine > 0f || TryLineCools > 0f;
    }

    /// <summary>The owner's hand on the mechanisms: each 1 as the planet gives it, 0 for none of it. (They come in by Take: AirControls.cs.)</summary>
    internal sealed partial class AirControls
    {
        public float Moisture = 1f, Rising = 1f, Lid = 1f, Instability = 1f, Dust = 1f, Wind = 1f, Spin = 1f, LowsLikely = 1f, LowsSize = 1f, LowsStrength = 1f, High = 1f, Rain = 1f, Heat = 1f, Arms = 1f, Breaks = 1f;
    }

    /// <summary>A low: a dip in the pressure, with what bore it and how far it has come.</summary>
    internal struct Low
    {
        public Vector3 At;          // direction from the planet's middle
        public float Size;          // radians to its strongest wind
        public float Want;          // m/s: its strongest wind when fully grown
        public float Grown;         // 0..1 of that now
        public float Turns;         // how many times its own wind has gone round since it was born
        public float Age;           // seconds
        public float Way;           // which way it turns: +1 or -1 (the sign of twice the spin's part along the outward direction)
        public float Contrast, Moist, Heat;     // shares of what bore it, and so of what feeds it: together 1
        public float Fed;           // what it got at its last step (for views)
        public float Best;          // m/s: the strongest it has been (for views)
        public Vector3 Born;        // where (for views)
    }

    internal sealed partial class AirModel
    {
        // ---- what it is told --------------------------------------------------------------------------------------
        public AirGround Land; public AirSun Sun; public AirControls By = new AirControls();
        public float Air = 1f;              // how much air there is against the stock planet (PlanetFacts.AirAmount)
        public float Depth = 5700f;         // of the weather, metres
        public float Gravity = 9.81f, Density = 1f;      // (the density is only for how readily wind lifts dust: PlanetFacts.DustAir)
        public float Warmer;                // K the whole planet is warmer than its ground and sun alone would make it: its stated class of temperature
        public bool Quick;                  // longer steps: for the run-in, and for a clock that runs very fast
        public int Threads = 1;             // rows of the maps are done side by side by so many: the result is the same for any number

        public float QuickStep;             // seconds wanted, or 0 for the longest that holds

        // ---- what follows from it ---------------------------------------------------------------------------------
        public float R, Crossing, Dt;       // metres; seconds to go one radius at 10 m/s; seconds a step
        public int Hold;                    // steps between keepings of the carried fields
        public float SpinRate;              // radians a second, 0 for a sun that stands still
        public float Belts, BeltShare;      // belts to a half, and how much of them there is
        public float Supply = 1f;           // how much water the planet's ground has to give, against the stock planet's: goes into Holds
        public float DayShare;              // how far the air mass goes with the sun of the hour, not of the day
        private Vector3 _spin;              // 2 x the spin as a vector: f = its part along the outward direction

        // ---- the state: all of it is saved ------------------------------------------------------------------------
        public double Clock; public long Steps; public int SinceKept; public ulong Chance;
        public readonly float[] WarmKept = new float[N], DampKept = new float[N], ChillKept = new float[N];       // as they were when last kept
        public readonly float[] WarmSince = new float[N], DampSince = new float[N], ChillSince = new float[N];    // what ground, sun and rain have put in since, where they put it
        public readonly float[] Warm = new float[N], Damp = new float[N], Chill = new float[N];                    // now: C at the low ground's height, g/kg, K of rain-cooled air
        public readonly float[] Heat = new float[N];        // 0..1: the sun at the ground, as the ground has answered to it
        public readonly float[] Mixed = new float[N];       // m: how high the stirred air reaches over the ground round here
        public readonly float[] Shade = new float[N];       // share of sunlight cloud let through at the last step
        public readonly float[] Soil = new float[N];        // 0..1: wet ground from rain
        public readonly float[] HighDamp = new float[CN];   // 0..1.2: how full of water the air higher up is
        public readonly float[] HighWarm = new float[CN];   // C: the air higher up, brought down to the low ground as the mean air cools with height
        public readonly float[] SunLag = new float[CN];     // the sun of the hour as the air mass feels it, 1 = the equator's mean
        public readonly float[] Tide = new float[CN];       // K: the ground's daily warmth as the pressure feels it
        public readonly float[] CHeat = new float[CN], CShow = new float[CN], CDamp = new float[CN];               // coarse means of the last step that the next one uses
        public readonly Low[] Lows = new Low[64]; public int LowCount;

        // ---- worked out each step ---------------------------------------------------------------------------------
        public readonly float[] PressLow = new float[N], PressUp = new float[N];
        public readonly float[] GroundE = new float[N], GroundN = new float[N], CloudE = new float[N], CloudN = new float[N], CarryE = new float[N], CarryN = new float[N];
        public readonly float[] Conv = new float[N], Front = new float[N], Comes = new float[N];       // air that runs together; fronts; and colder air that the wind brings, K a crossing, evened (below nought where it brings warmer)
        public readonly float[] ForceE = new float[N], ForceN = new float[N], Turn = new float[N];
        public readonly float[] HighDampF = new float[N], HighWarmF = new float[N], SunLagF = new float[N];
        public readonly float[] CWarm = new float[CN], CSmooth = new float[CN], CPress = new float[CN], CPressUp = new float[CN], CSteerE = new float[CN], CSteerN = new float[CN], CAlongE = new float[CN], CAlongN = new float[CN], CRate = new float[CN], CLift = new float[CN], CRain = new float[CN];
        private readonly float[] _fromX = new float[N], _fromY = new float[N], _scratch = new float[N];

        // ---- worked out once for a planet -------------------------------------------------------------------------
        public readonly float[] Region = new float[N], RiseE = new float[N], RiseN = new float[N], Colder = new float[N], Richer = new float[N];     // the land round here: metres, slopes, K colder, how much richer water is worth up there
        public readonly float[] Country = new float[N], Floor = new float[N];     // the land further round, metres: what the base of cloud keeps its height over; and the floor of the valleys, which fog lies on (AirModel.Tell.cs)
        public readonly float[] Clime = new float[N], Mass = new float[N];                                                                         // the day's mean sun, and the air mass this ground asks for
        public readonly float[] Drag = new float[N], Answers = new float[N], AirHeats = new float[N], AirWater = new float[N], Crags = new float[N], Arid = new float[N];
        private readonly float[] _latC = new float[CN], _climeC = new float[CN], _beltC = new float[CN], _fC = new float[CN], _cRiseE = new float[CN], _cRiseN = new float[CN], _scratchC = new float[CN];
        private readonly float[] _zone = new float[38], _zoneN = new float[38];

        // Water that fills air of a temperature, g/kg: from a table, since it is asked several times for every cell.
        private static readonly float[] _full = BuildFull();
        private static float[] BuildFull() { var f = new float[1402]; for (int k = 0; k < f.Length; k++) f[k] = AirRules.WetAt15 * (float)Math.Exp(AirRules.WetSteep * (k * 0.1 - 70.0 - 15.0)); return f; }
        public static float Full(float t) { float at = (t + 70f) * 10f; if (at < 0f) at = 0f; else if (at > 1400f) at = 1400f; int k = (int)at; return _full[k] + (_full[k + 1] - _full[k]) * (at - k); }
        public static float Sat(float v) { return v < 0f ? 0f : v > 1f ? 1f : v; }
        public static float Ease(float a, float b, float v) { float t = Sat((v - a) / (b - a)); return t * t * (3f - 2f * t); }

        // ---- chance -----------------------------------------------------------------------------------------------
        private double Draw()
        {
            Chance ^= Chance >> 12; Chance ^= Chance << 25; Chance ^= Chance >> 27;
            return (Chance * 2685821657736338717UL >> 11) / 9007199254740992.0;
        }
        private float Bell() { return (float)(Math.Sqrt(-2.0 * Math.Log(1.0 - Draw())) * Math.Cos(2.0 * Math.PI * Draw())); }

        // The rows in bands of four (one row of the coarse map), by as many threads as it is given. No band writes what another reads.
        private void Bands(Action<int> band)
        {
            if (Threads <= 1) { for (int cy = 0; cy < CH; cy++) band(cy); return; }
            Parallel.For(0, CH, new ParallelOptions { MaxDegreeOfParallelism = Threads }, band);
        }

        // ---- beginning -------------------------------------------------------------------------------------------

        /// <summary>Everything that follows from the planet, the sun and the controls. Called at the start, and between two steps whenever one of them changes (or more of the ground has been read). It does not touch the state.</summary>
        public void Measure()
        {
            R = Land.Radius;
            Crossing = R / 10f;
            double day = Sun.Day;
            float least = (float)Math.Round(MathHelper.Clamp(Math.Min(Crossing / 100f, day > 0 ? (float)(day / 120.0) : 120f), 5f, 120f)), most = (float)Math.Round(MathHelper.Clamp(Math.Min(Crossing / 25f, day > 0 ? (float)(day / 24.0) : 600f), least, 600f));
            Dt = Quick ? QuickStep > 0f ? MathHelper.Clamp(QuickStep, least, most) : most : least;
            Hold = (int)MathHelper.Clamp((float)Math.Round(1.6f * Step * R / 10f / Dt), 1f, 64f);
            SpinRate = day > 0 ? (float)(2.0 * Math.PI / day) : 0f;
            // The sun goes round its axis right-handed, so against it the planet turns the other way.
            _spin = Sun.Axis * (-2f * SpinRate * By.Spin);
            float speed = SpinRate * By.Spin * R / (float)(2.0 * Math.PI / 7200.0 * 60000.0);      // at the equator, against the stock planet's
            Belts = speed > 0f ? 3f * (float)Math.Pow(speed, 0.25) : 0f;
            BeltShare = speed / (speed + 0.02f);
            DayShare = day > 0 ? (float)(day / (day + 12.0 * Crossing)) : 0f;

            // The land round here. Cold with height goes by the weather's depth, or by the planet's own relief where that is the greater (as on large planets: their high land is not all ice).
            float deep = Math.Max(Depth, 0.9f * Land.Relief), fall = AirRules.Fall / deep;
            for (int i = 0; i < N; i++) _scratch[i] = Math.Max(Land.Height[i], 0f);
            Mean(_scratch, _scratchC);
            Smooth(_scratchC, CW, CH, CCos, 0.06f, 2);
            Spread(_scratchC, Region);
            Smooth(_scratchC, CW, CH, CCos, LevelReach, 2);
            Spread(_scratchC, Country);
            Floors(Land.Height);        // (the ground as it is: the lowest tenth of a planet lies under the low ground, by up to a kilometre on the stock planet, and fog hung in the air over it)
            // The slope the air feels: of ground evened over a cell and a half.
            Smooth(_scratch, W, H, Cos, 1.5f * Step, 2);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = x + y * W;
                    Grad(_scratch, x, y, out float ge, out float gn);
                    RiseE[i] = ge / R; RiseN[i] = gn / R;
                    Colder[i] = fall * Math.Min(Region[i], 1.35f * deep);
                    Richer[i] = (float)Math.Exp(AirRules.WetSteep * Colder[i]); Thins[i] = AirRules.TryThins > 0f ? (float)Math.Exp(-AirRules.TryThins * AirRules.WetSteep * Colder[i]) : 1f;
                }
            Mean(RiseE, _cRiseE); Mean(RiseN, _cRiseN);

            // The stirred air mixes what comes off the ground over about a third of the weather's depth; rough ground slows the wind for some way beyond it (or the wind would jump from cell to cell and pile air up at every wood's edge).
            float mixes = Math.Max(0.3f * Depth / R, 1f * Step);
            Array.Copy(Land.Heats, AirHeats, N); Smooth(AirHeats, W, H, Cos, mixes, 2);
            Array.Copy(Land.Water, AirWater, N); Smooth(AirWater, W, H, Cos, mixes, 2);
            for (int i = 0; i < N; i++) { Drag[i] = 0.7f + 0.8f * Land.Rough[i]; Crags[i] = Land.Steep[i]; }
            Smooth(Drag, W, H, Cos, 2.5f * Step, 2);
            Smooth(Crags, W, H, Cos, mixes, 2);
            for (int i = 0; i < N; i++) Crags[i] = Sat(Crags[i] * 1.6f);

            // Dry ground is the best evidence there is of a dry climate: the air over it sinks and is dry. What sinks in one place has to rise in others, so it
            // goes by how much drier a place is than the planet: one that is all desert has none of it.
            // (Evidence is ground that gives little water and has loose dust on it. Bare rock on a steep slope is bare because it is steep, and ice is no desert.)
            for (int i = 0; i < N; i++) Arid[i] = Sat((0.36f - Land.Water[i]) / 0.28f) * Sat(0.2f + 4f * Land.Dust[i]) * (1f - Sat(1.5f * (Land.Steep[i] - 0.4f))) * (1f - Land.Frozen[i]);
            Smooth(Arid, W, H, Cos, 0.03f, 2);
            double sum = 0, area = 0;
            for (int i = 0; i < N; i++) { sum += Arid[i] * Cos[i / W]; area += Cos[i / W]; }
            float even = (float)(sum / area);
            for (int i = 0; i < N; i++) Arid[i] = Sat((Arid[i] - even) * 1.3f);
            // And a planet that has little water anywhere cannot fill its air.
            sum = 0; for (int i = 0; i < N; i++) sum += Land.Water[i] * Cos[i / W];
            Supply = Math.Min(0.85f + 0.4f * (float)(sum / area), 1f);

            // What the sun gives on the mean of a day, 1 = a place it passes overhead on an even day. (SunPath.MeanSun x pi.)
            Vector3 a = Sun.Axis; float cone = Vector3.Dot(a, Sun.Start), wide = (float)Math.Sqrt(Math.Max(1f - cone * cone, 0f));
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = x + y * W; Vector3 n = Way(x, y);
                    float g = Gains(Vector3.Dot(n, a) * cone, (float)Math.Sqrt(Math.Max(1f - Vector3.Dot(n, a) * Vector3.Dot(n, a), 0f)) * wide, n);
                    Clime[i] = g;
                    float dim = day > 0 ? Math.Max(-Vector3.Dot(n, a) * cone, 0f) : Math.Max(-Vector3.Dot(n, Sun.Start), 0f);
                    Mass[i] = AsksFor(i, g) - AirRules.DarkCools * dim * (1f - Sat(g * 4f));
                    float lag = day > 0 ? (float)day * (0.05f + 0.09f * (1f - Land.Heats[i])) : 1800f;
                    Answers[i] = 1f - (float)Math.Exp(-Dt / lag);
                }
            for (int y = 0; y < CH; y++)
                for (int x = 0; x < CW; x++)
                {
                    int i = x + y * CW; Vector3 n = CWay(x, y);
                    _latC[i] = (float)Math.Asin(MathHelper.Clamp(Vector3.Dot(n, a), -1f, 1f));
                    _fC[i] = Vector3.Dot(n, _spin);
                    _climeC[i] = Gains(Vector3.Dot(n, a) * cone, (float)Math.Sqrt(Math.Max(1f - Vector3.Dot(n, a) * Vector3.Dot(n, a), 0f)) * wide, n);
                }
            BuildBelts();
            for (int i = 0; i < CN; i++) _beltC[i] = BeltAt(_latC[i]);
        }

        // The sun's mean over a day for a place, 1 = cos 0 / pi. A + B cos h is how high it stands through the day.
        private float Gains(float A, float B, Vector3 n)
        {
            if (Sun.Day <= 0) return (float)Math.PI * Math.Max(Vector3.Dot(n, Sun.Start), 0f);
            if (A >= B) return A * (float)Math.PI;
            if (A <= -B) return 0f;
            double h = Math.Acos(-A / B);
            return (float)(A * h + B * Math.Sin(h));
        }

        /// <summary>Warmth from the sun's gain: ever less for more than the equator's mean. Under a sun that stands still the whole gain falls on one side: there its own rule, which does not fill the day side evenly.</summary>
        private float Warmth(float gain) { return Sun.Day <= 0 ? 1.25f * (float)Math.Pow(gain / Math.PI, 0.9) : gain <= 1f ? gain * (float)Math.Sqrt(gain) : 1f + 0.35f * (float)Math.Log(gain); }

        // The air mass this ground asks for, C at the low ground's height. Bright ground sends the sun back; dry ground spends none of it on drying.
        private float AsksFor(int i, float gain)
        {
            float dark = (0.24f - Land.Bright[i]) * 22f, dry = (0.35f - Land.Water[i]) * 7f;
            return AirRules.Coldest + Warmer + (AirRules.SunWarms + dark + dry) * Warmth(gain) * By.Heat;
        }

        private readonly float[] _belt = new float[181];
        private void BuildBelts()
        {
            // Pressure by sun latitude, from the equator up, such that the wind it makes is BeltSpeed x sin(2 n lat) whatever the spin.
            double sum = 0, mean = 0, area = 0; float spin = 2f * SpinRate * By.Spin;
            for (int k = 0; k <= 180; k++)
            {
                double lat = k * 0.5 * Math.PI / 180.0;
                _belt[k] = (float)sum;
                double f = spin * Math.Sin(lat + 0.25 * Math.PI / 180.0), r = AirRules.Rub + AirRules.RubMore * AirRules.BeltSpeed;
                double v = AirRules.BeltSpeed * (1.0 - 0.35 * Math.Sin(lat) * Math.Sin(lat)) * Math.Sin(2.0 * Belts * lat) * (1.0 - Ease(72f, 88f, k * 0.5f));
                sum += Math.Sqrt(r * r + f * f) * v * 0.5 * Math.PI / 180.0;
                mean += _belt[k] * Math.Cos(lat); area += Math.Cos(lat);
            }
            for (int k = 0; k <= 180; k++) _belt[k] = (_belt[k] - (float)(mean / area)) * BeltShare;
        }
        private float BeltAt(float lat) { float at = Math.Abs(lat) * (360f / (float)Math.PI); int k = Math.Min((int)at, 179); return _belt[k] + (_belt[k + 1] - _belt[k]) * (at - k); }

        private static void Grad(float[] f, int x, int y, out float east, out float north)
        {
            int l = (x - 1) & (W - 1), r = (x + 1) & (W - 1);
            east = (f[r + y * W] - f[l + y * W]) / (2f * Step * Math.Max(Cos[y], 0.02f));
            float up = y > 0 ? f[x + (y - 1) * W] : f[((x + W / 2) & (W - 1))], down = y < H - 1 ? f[x + (y + 1) * W] : f[((x + W / 2) & (W - 1)) + y * W];
            north = (up - down) / (2f * Step);
        }

        /// <summary>A first state near what the climate will settle to, so that the run-in is short. `clock`: the weather's clock to begin at.</summary>
        public void Begin(ulong seed, double clock)
        {
            Chance = seed == 0 ? 0x9E3779B97F4A7C15UL : seed; for (int i = 0; i < 8; i++) Draw();
            Clock = clock; Steps = 0; SinceKept = 0; LowCount = 0; Array.Clear(Raised, 0, N); Array.Clear(Loaded, 0, N); Array.Clear(LoadedRise, 0, N); Array.Clear(Gust, 0, N);
            // The low air is as full as the ground of the land round about keeps it in the long run (what it gives against what is lost): the wind mixes it that far.
            float holds = Holds, rains = Sat((Supply - 0.88f) * 10f);       // (rains: 0 on a planet with hardly any water, 1 on one like the stock planet)
            Mean(Land.Water, _scratchC); Smooth(_scratchC, CW, CH, CCos, 0.25f, 2); Spread(_scratchC, _scratch);
            for (int i = 0; i < CN; i++) { SunLag[i] = _climeC[i]; Tide[i] = 0; HighDamp[i] = 0.5f; CShow[i] = 0f; }
            Vector3 sun = Sun.At(clock);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = x + y * W;
                    Heat[i] = Sun.Day > 0 ? Math.Max(Vector3.Dot(Way(x, y), sun), 0f) * 0.8f : Clime[i] / (float)Math.PI; Shade[i] = 0.8f; Mixed[i] = (0.06f + 0.25f * Heat[i]) * Depth; Soil[i] = 0.35f * rains * (1f - Arid[i]);
                    float wet = 2.2f * (_scratch[i] + 0.21f * rains * (1f - _scratch[i]));
                    WarmKept[i] = Warm[i] = Mass[i]; WarmSince[i] = DampSince[i] = ChillSince[i] = 0f;
                    DampKept[i] = Damp[i] = Full(Warm[i] - Colder[i]) * holds * wet / (wet + 0.25f) / Thins[i];
                    ChillKept[i] = Chill[i] = 0f;
                }
            Mean(Warm, CWarm); Mean(Damp, CDamp); Mean(Heat, CHeat); for (int i = 0; i < CN; i++) CHeat[i] *= 0.45f;
            Array.Copy(CWarm, HighWarm, CN); Smooth(HighWarm, CW, CH, CCos, 0.15f, 2);
            for (int i = 0; i < CN; i++) HighWarm[i] -= AirRules.HighCools + AirRules.HighCoolsWarm * Sat((HighWarm[i] + 5f) / 35f);
            // Lows of every age, where they would be born: so there is weather at once.
            Pressure(); float dt = Dt; Dt = Crossing;
            for (int k = 0; k < 22; k++) { int had = LowCount; Bear(); if (LowCount == had) continue; ref Low low = ref Lows[had]; low.Grown = 0.3f + 0.6f * (float)Draw(); low.Turns = 2f * (float)Draw(); low.Age = 0.3f * low.Turns * Crossing; }
            Dt = dt;
        }

        private float Sizes => Math.Max(By.LowsSize, 0.1f);
        /// <summary>How near to full the ground can bring the air: less in thin air and on a planet with little water, more by the owner's moisture.</summary>
        private float Holds => Math.Min(0.9f * (float)Math.Sqrt(Math.Min(Air, 1f)) * Supply * (AirRules.TrySource > 0f ? 1f : By.Moisture), 1.25f);
    }
}
