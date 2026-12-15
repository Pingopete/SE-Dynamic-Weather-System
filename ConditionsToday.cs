using System;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    // The conditions (Conditions.cs) as today's weather model has them.
    //
    // This stands in until the new weather model gives them out itself: that one replaces FillToday, and nothing that
    // reads the conditions has to know. Today's model keeps no heights, no layers and no air masses, so most of this is
    // read into what it does keep (cloud, humidity, rain, the rising of the air, warmth, wind, lows and highs, and how
    // far the sun has heated the ground), by plain rules, each with its reason beside it.
    internal sealed partial class WeatherMap
    {
        private Resolved _handedUse;                // what the conditions last given out were worked out from:
        private double _handedClock = double.NaN;   // the settings' values, the weather's clock,
        private int _handedDetail = -1;             // and how much of the ground had been read

        // How high the ground stands over the low ground, metres, evened out over a few kilometres and over a dozen; and the
        // wind's climbing of slopes and the slow rising of the air, evened over a few kilometres (the model works them out
        // from the slope of each cell by itself, and what one hillside does is not what the weather over it does).
        private float[] _groundNear, _groundWide, _climbNear, _riseNear, _evenSpare;
        private int _evenedDetail = -1;
        private const float NearWidth = 3000f, WideWidth = 12000f;

        // On the stepping thread, each time the map goes to the drawing: the conditions are worked out and given out if the
        // weather, the settings or what is known of the ground has changed since they last were.
        private void HandConditions()
        {
            if (_new)
            {
                HandConditionsNew();
                return;
            }

            Resolved use = Resolved.Now;
            if (_handedUse == null)
            {
                // (After a hot reload the great wind and the lows are not there until the next step, because the state handed
                // on has no need of them: a step makes them afresh from the clock and the pressure systems. So they are
                // made here, the same way. It draws no chance and changes nothing of the weather to come.)
                FindWind(_radius);
                Parallel.For(0, FineH, y =>
                {
                    float gy = (y + 0.5f) / FineH * H - 0.5f;
                    for (int x = 0; x < FineW; x++)
                        Low[x + y * FineW] = Between(Deep, W, H, (x + 0.5f) / FineW * W - 0.5f, gy);
                });
            }

            if (_clock == _handedClock && ReferenceEquals(use, _handedUse) && _detail == _handedDetail)
                return;

            Conditions into = Conditions.Blank();
            // (Asked after the blank one was begun and not before: a model let go in between is then either seen here, or has
            // its conditions refused when it gives them out. See Conditions.Clear.)
            if (!ReferenceEquals(_now, this) || !_started)
                return;

            _handedUse = use;
            _handedClock = _clock;
            _handedDetail = _detail;
            FillToday(into, use);
            Conditions.Publish(into);
        }

        /// <summary>For looking at outside the game: the conditions of the model as it stands are worked out and given out.</summary>
        internal static void ConditionsNow()
        {
            Conditions into = Conditions.Blank();
            _now.FillToday(into, Resolved.Now);
            Conditions.Publish(into);
        }

        // What lies on the ground, as it was last copied out for the filling of one: half a megabyte, used again by the next.
        [ThreadStatic] private static byte[] _lies;

        /// <summary>And the same so many steps of the weather later. How many seconds of its time that is.</summary>
        internal static double Later(int steps)
        {
            double was = _now._clock;
            _now.Advance(steps);
            ConditionsNow();
            return _now._clock - was;
        }

        /// <summary>
        /// For the check outside the game: is the weather itself left alone? The weather as it stands is copied out and taken up
        /// twice, as across a hot reload. Both are run on for so many steps, one as it is, and the other giving out the conditions
        /// before every step, each time as it does the first time after a reload (when it makes the great wind for itself).
        /// Says what differs between the two at the end, bit for bit; empty if nothing does. `given` is called when the copy has given out its first (with 0), and again a step later (with 1).
        /// </summary>
        internal static string Untouched(int steps, Action<int> given)
        {
            WeatherMap was = _now;
            byte[] state = was.Pack();
            WeatherMap plain = Unpack(state, out _), giving = Unpack(state, out _);
            _checkSystems = 7;      // (as the made-up planet has them: see MakeUp)
            try
            {
                plain.Advance(steps);
                _now = giving;
                for (int n = 0; n < steps; n++)
                {
                    giving._handedUse = null;
                    giving.HandConditions();
                    if (n < 2)
                        given(n);
                    giving.Advance(1);
                }

                string apart = Unlike(plain.Pack(), giving.Pack());
                byte[] one = new byte[FN * 12], other = new byte[FN * 12];
                plain.Fill(one, 0);
                giving.Fill(other, 0);
                return apart.Length > 0 ? apart : Same(one, other) ? string.Empty : "the map for the drawing";
            }
            finally
            {
                _checkSystems = -1;
                _now = was;
            }
        }

        /// <summary>
        /// Today's model as conditions. The one function the new model replaces.
        ///
        /// Two things carry the planet: depth, the whole depth of the weather, and dryLift, how far dry air has to rise
        /// before it makes cloud. All other heights are the ground's own or shares of those.
        /// </summary>
        private void FillToday(Conditions into, Resolved use)
        {
            if (_new)
            {
                FillNew(into);      // (the new model tells them itself)
                return;
            }

            EvenGround();
            Even(Climb, _climbNear, NearWidth);
            Even(Rise, _riseNear, NearWidth);

            float depth = use.SkyDepth, foot = use.SkyHeight, dryLift = DryLift * use.Planet.AirDepth;
            float cover = use.CloudCover, daily = use.DailyHeating, fairDepth = use.CloudShallow * depth, follow = use.BaseFollow, eagerness = use.ConvectionAmount;
            float lowShare = _lowShare;

            into.Key = _key;
            into.Seed = _seed;
            into.Clock = _clock;
            into.Radius = _radius;
            into.LowGround = _key == 0L ? Planets.Now.LowGround : _lowGround;       // (a made-up planet's is in its made-up record)
            into.Depth = depth;

            // (What lies on the ground is the ground record's, as it was last given out. Only how much dust can rise goes by it.)
            byte[] lies = _lies ?? (_lies = new byte[FN * 4]);
            GroundRecord.GiveSky(lies, 0, _key);

            Condition[] cells = into.Cells;
            float[] clouds = _cloud;
            Parallel.For(0, FineH, y =>
            {
                double lat = (0.5 - (y + 0.5) / FineH) * Math.PI;
                float degrees = (float)Math.Abs(lat * 180.0 / Math.PI), middle = (float)(Math.Sin(2.0 * lat) * Math.Sin(2.0 * lat));        // (0 at the equator and the poles, 1 half way)
                float poleward = lat >= 0.0 ? 1f : -1f;
                for (int x = 0; x < FineW; x++)
                {
                    int at = x + y * FineW;

                    // ---- what today's model has here, in plain words
                    float inLow = Math.Max(Low[at], 0f), inHigh = Math.Max(-Low[at], 0f);       // how far inside a low or a high (about 1 in the middle of an ordinary one)
                    float broad = Math.Max(_riseNear[at], 0f);                                  // slow rising: into lows, along the belts, up slopes
                    float patch = Math.Max(Updraft[at] - Rise[at], 0f);                         // and what warm ground sets off by itself
                    float updraft = _riseNear[at] + patch;                                      // the two together
                    float swing = Swing(Heat[at], daily), sunned = Math.Max(swing * 2f, 0f);    // the sun on the ground: 1 at noon of an ordinary clear day, 0 at night
                    float dry = DryShare(at), wet = MathHelper.Clamp(Wet[at], 0f, 1f);          // how dry the air is, and how wet the ground
                    float ground = Warm[at] + 14f * swing;                                      // degrees at the ground itself, just now
                    float filled = MathHelper.Clamp(clouds[at] * cover, 0f, 1f);                // the cloud there is to draw
                    float east = AirE[at], north = AirN[at], wind = (float)Math.Sqrt(east * east + north * north);

                    Condition here;

                    // ---- heights
                    // The air mass: what the ground's warmth would be at the low ground's height (the model takes 28 degrees from
                    // the lowest ground to the highest), with a third of what the sun has put on the ground just now.
                    here.Air = Warm[at] + 28f * (High[at] - lowShare) + 14f * 0.33f * swing;
                    here.Freeze = Conditions.FreezeHeight(here.Air, depth);

                    // The base is where the drawing has it today: the height set for it, raised by broad high country as far as it
                    // is set to follow it, raised to the ground itself where the wind climbs it, and higher in dry air.
                    float under = _groundWide[at] * follow;
                    float rise = under + Math.Max(_groundNear[at] - under, 0f) * MathHelper.Clamp(_climbNear[at] * 1.5f, 0f, 1f);
                    here.Base = foot + rise + dryLift * dry;

                    // The highest any cell gets: lower over cold country, as the top of the weather is.
                    // (But never so low that there is no room over a base that high ground has raised.)
                    here.Top = Math.Max(foot + 0.93f * depth * (0.72f + 0.28f * MathHelper.Clamp((here.Air + 10f) / 35f, 0f, 1f)), here.Base + 0.3f * depth);

                    // Fair-weather cloud is as deep as it is set to be on an ordinary day. The sun and the unsettled air of a low
                    // lift the lid, and the sinking air of a high presses it down.
                    float lidOver = fairDepth * (0.7f + 0.3f * sunned + 0.5f * patch + 0.6f * inLow) * (1f - 0.4f * Math.Min(inHigh, 1f));
                    here.Lid = Math.Min(here.Base + lidOver, here.Top - 0.05f * depth);

                    // ---- low cloud
                    // Slow broad rising makes layers, and warm patches and the sun make heaps: how much of each there is in what
                    // rises here. (With neither, on a still night, what cloud there is lies in a thin even sheet.)
                    float slow = 0.12f + 0.8f * broad + 0.7f * inLow, quick = 0.08f + 0.55f * sunned + 1.6f * patch;
                    float layered = slow / (slow + quick), deepness = MathHelper.Clamp(0.55f * inLow + 0.5f * broad, 0f, 1f);

                    // Steady rain is what the drawing lays down as that today: where cloud is thick and does not stand in towers (with the
                    // rising evened out, as everything here that goes by slopes is).
                    float steady = MathHelper.Clamp(Rain[at], 0f, 1f) * (1f - 0.7f * MathHelper.Clamp(updraft, 0f, 1f)) * MathHelper.Clamp((clouds[at] * cover - 0.88f) * 8f, 0f, 1f);
                    // (And it falls from a deep layer: where there is some, there is a layer for it to fall from.)
                    float rains = MathHelper.Clamp(steady * 15f, 0f, 1f), room = here.Top - here.Base;
                    here.Low = filled;
                    here.Layered = Math.Max(layered, 0.75f * rains);
                    here.Deck = Math.Min(depth * Math.Max(0.045f + 0.55f * deepness, 0.35f * rains), 0.75f * room);

                    // Cold air coming from the pole over warmer wet ground boils up in open rings; under a high, over wet ground
                    // with little sun on it, the cloud lies in closed cells.
                    float fromPole = MathHelper.Clamp(-north * poleward / 10f, 0f, 1f) * MathHelper.Clamp((degrees - 20f) / 20f, 0f, 1f);
                    float closed = MathHelper.Clamp(0.25f + inHigh, 0f, 1f) * wet * (1f - MathHelper.Clamp(sunned, 0f, 1f)) * (1f - MathHelper.Clamp(inLow * 2f, 0f, 1f));
                    here.Open = MathHelper.Clamp(1.5f * fromPole * wet - closed * (1f - fromPole), -1f, 1f);

                    // Rows want a fresh wind, though not a gale, and ground warm enough to set off heaps.
                    here.Rows = Slope((wind - 5f) / 7f) * (1f - Slope((wind - 26f) / 12f)) * MathHelper.Clamp(0.15f + sunned, 0f, 1f) * (1f - here.Layered);

                    // ---- the high sheet: over a low and well out ahead of it, over anything that rises slowly, and a wisp anywhere. It
                    // lies between the top of the layer under it and the highest top.
                    here.High = MathHelper.Clamp(0.06f + 0.8f * inLow + 0.45f * broad - 0.3f * inHigh, 0f, 1f);
                    here.HighDeep = Math.Min(depth * (0.03f + 0.09f * here.High), room - here.Deck - 0.03f * depth);
                    here.HighBase = Math.Max(Math.Min(foot + 0.68f * depth, here.Top - here.HighDeep), here.Base + here.Deck + 0.02f * depth);

                    // ---- rising air
                    // The sun's heating is 1 on an ordinary day, as the owner's setting for it multiplies it. A closed sheet stirs itself,
                    // cooling at its top.
                    here.Rising = 0.12f + 0.85f * sunned + 1.3f * patch + 0.7f * broad + 0.25f * inLow + 0.4f * Math.Max(-here.Open, 0f) * filled;
                    // Where the drawing has towers today (the rising of the air past what it is set to take), they get through the
                    // lid, and they gain the more the warmer and damper the air; if there is room over the lid to grow into.
                    float feeds = MathHelper.Clamp((ground + 5f) / 25f, 0f, 1f) * (1f - dry);
                    here.Unstable = MathHelper.Clamp((updraft * eagerness - 0.16f) / 0.3f, 0f, 2.5f) * (0.35f + 0.65f * feeds) * MathHelper.Clamp((here.Top - here.Lid) / (0.1f * depth) - 1.4f, 0f, 1f);
                    // (Cloud that fills the sky has damp air about it. The model carries cloud on the wind into drier air than it
                    // formed in, and lets it thin there.)
                    here.Dry = Math.Min(dry, 1f - 0.55f * filled);

                    // ---- what falls
                    here.Steady = steady;
                    here.Drizzle = 0.6f * MathHelper.Clamp((filled - 0.85f) * 7f, 0f, 1f) * MathHelper.Clamp((0.3f - dry) / 0.2f, 0f, 1f) * (1f - MathHelper.Clamp(steady * 4f, 0f, 1f)) * (1f - MathHelper.Clamp(deepness * 1.6f, 0f, 1f));
                    here.Snow = Land.Cold(ground);

                    // ---- the wind: the model's own is the one that carries the cloud. Higher up it is stronger the same way, and
                    // in the middle latitudes there are westerlies over everything.
                    here.WindE = east;
                    here.WindN = north;
                    here.ShearE = 0.45f * east + 12f * middle;
                    here.ShearN = 0.3f * north;

                    // ---- the rest
                    here.Press = -Low[at];
                    // Loose dust: dry ground with nothing lying on it, and a wind that can lift it.
                    here.Dust = MathHelper.Clamp((0.22f - wet) / 0.15f, 0f, 1f) * MathHelper.Clamp((wind - 9f) / 10f, 0f, 1f)
                        * (1f - MathHelper.Clamp(lies[at * 4 + 1] * (3f / 255f), 0f, 1f)) * (1f - MathHelper.Clamp(lies[at * 4 + 2] * (2f / 255f), 0f, 1f)) * (1f - MathHelper.Clamp(Rain[at] * 3f, 0f, 1f));

                    cells[at] = here;
                }
            });
        }

        // 0 to 1, with an easy start and finish.
        private static float Slope(float t)
        {
            t = MathHelper.Clamp(t, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        // The ground evened out: worked out again only when more of it has been read.
        private void EvenGround()
        {
            if (_evenSpare == null)
            {
                _groundNear = new float[FN];
                _groundWide = new float[FN];
                _climbNear = new float[FN];
                _riseNear = new float[FN];
                _evenSpare = new float[FN];
            }

            if (_evenedDetail == _detail)
                return;

            _evenedDetail = _detail;
            var over = new float[FN];
            for (int at = 0; at < FN; at++)
                over[at] = Math.Max(High[at] - _lowShare, 0f) * _span;
            Even(over, _groundNear, NearWidth);
            Even(over, _groundWide, WideWidth);
        }

        // A field averaged over so many metres each way, twice over (which comes near the round shape of a bell): along each
        // row, over more cells the nearer the pole it is, and then along each column.
        private void Even(float[] field, float[] into, float metres)
        {
            float cell = MathHelper.TwoPi * _radius / FineW;
            int tall = Math.Min((int)(0.5f * metres / cell + 0.5f), FineH / 4);
            float[] spare = _evenSpare;
            for (int time = 0; time < 2; time++)
            {
                float[] from = time == 0 ? field : into;
                Parallel.For(0, FineH, y =>
                {
                    int row = y * FineW, reach = Math.Min((int)(0.5f * metres / (cell * Math.Max(FineCos[y], 0.002f)) + 0.5f), FineW / 2 - 1);
                    float sum = 0f, share = 1f / (2 * reach + 1);
                    for (int i = -reach; i <= reach; i++)
                        sum += from[row + (i + FineW) % FineW];
                    for (int x = 0; x < FineW; x++)
                    {
                        spare[row + x] = sum * share;
                        sum += from[row + (x + reach + 1) % FineW] - from[row + (x - reach + FineW) % FineW];
                    }
                });

                Parallel.For(0, FineH, y =>
                {
                    int row = y * FineW;
                    float share = 1f / (2 * tall + 1);
                    for (int x = 0; x < FineW; x++)
                        into[row + x] = spare[row + x] * share;
                    for (int j = 1; j <= tall; j++)
                    {
                        int up = Math.Max(y - j, 0) * FineW, down = Math.Min(y + j, FineH - 1) * FineW;
                        for (int x = 0; x < FineW; x++)
                            into[row + x] += (spare[up + x] + spare[down + x]) * share;
                    }
                });
            }
        }
    }
}
