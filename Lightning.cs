using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Lightning, from the weather the plugin already works out.
    ///
    /// A thundercloud charges itself where air is rising hard through a deep cloud: ice and soft hail
    /// thrown past one another in the updraft part the charge, and the harder and deeper the updraft
    /// the faster it builds, until it breaks down as a flash. So flashes come where the weather model
    /// has air rising strongly AND the tower that rising makes stands close to the top of the weather
    /// (the same two things that give a cloud its anvil), and they come the more often the stronger
    /// both are. A shallow shower, however wet, makes none.
    ///
    /// Places round the camera are asked after a few at a time, and those that could make lightning
    /// are remembered for half a minute. Each flash is put in one of them. With the new weather
    /// nothing is looked for by chance: its storms are known one by one (CloudAsk.Storms), each with
    /// how much lightning it makes, and the flashes are in them. Most stay inside the
    /// cloud and light it from within; about a third come to ground as a bolt. A flash is not one
    /// pulse but several strokes down the same channel, tens of milliseconds apart, each dying away
    /// quickly: that is its flicker. Thunder follows by the distance, at the speed of sound.
    ///
    /// The light is real light in the drawing (Sky.cs): it lights the cloud from inside, the rain,
    /// and through the picture of the sky's light the ground and everything on it.
    /// </summary>
    internal static partial class Lightning
    {
        private struct Flash
        {
            public Vector3D At, To;         // in the cloud, and where its bolt comes to ground (the same place if it has none)
            public long Start;
            public float Power, Seed, Lasts;
            public float Leader;            // seconds its bolt takes to find its way down, before the first bright stroke (0 if it has no bolt)
            public float Stretch;           // how drawn out it is against the usual: its strokes that much further apart and slower to die away
            public int Strokes;
            public bool Bolt, Heard, Across;
            public bool Known;              // in a storm of the new weather
            public System.Threading.Tasks.Task<ThunderSynth.Made> Sound;       // its thunder, being made or made (null: the game's own is used)
            public Vector3 Hue;             // its own colour at full saturation
            public bool Far;                // of a storm that is only seen (Lightning.Far.cs): no thunder
            public bool Full;               // it has one of the two full lights
            public float Wide, Over, Under; // its storm: half as wide, and how much of it is over the flash and under it, metres
        }

        private struct Spot
        {
            public Vector3D Ground, Cloud;      // (a storm of the new weather: both are the middle of its cloud's base)
            public float Strength;
            public float Often;                 // how much of the lightning is made here: its strength, and for a storm of the new weather less the further off it is
            public long Seen;
            public float Wide, Tall;            // a storm of the new weather: how wide its tower is from its middle, and how high it stands over the base, metres; 0: of the old
            public Vector3 Lean, Up;            // how far it leans, metres sideways for each metre up; and which way is up there
            public Vector3 Moves;               // which way it goes, m/s of the weather's time; and what time that was when it was found
            public double Clock;
        }

        private static readonly object Sync = new object();
        private static readonly List<Flash> Flashes = new List<Flash>();
        private static readonly List<Spot> Spots = new List<Spot>();
        private static readonly Random Rng = new Random();
        private static long _last;
        // Thunder is sounded from several places at once: a clap goes on for many seconds, and the next flash must not cut it
        // off. (There was one, and each new clap stopped the last: with flashes coming often, only the first instant of any
        // of them was ever heard.) Each new clap takes one that has finished, or failing that the one that began longest ago.
        private static readonly MyEntity3DSoundEmitter[] Thunders = new MyEntity3DSoundEmitter[12];
        private static readonly long[] ThunderBegan = new long[12];
        private static int _made;

        /// <summary>What it is doing, for the status page.</summary>
        public static string Status = "Lightning: not started.";

        /// <summary>True while a flash is lit: the picture of the sky's light is then worked out every frame.</summary>
        public static volatile bool Active;

        /// <summary>True while a storm that can make lightning is in reach: what its light needs on the card is got ready then, not at the first flash (Sky.AirFlashRoom).</summary>
        public static volatile bool Near;

        private static double Seconds(long from, long to)
        {
            return (to - from) / (double)System.Diagnostics.Stopwatch.Frequency;
        }

        private static bool _atBare;        // at the last update the camera was at a body without air

        // The new weather's: whether the places above are its storms, when they were last asked for, and how fast its clock ran then (seconds of it to one of the player's).
        private static long _asked;
        private static double _clockRate;
        private static readonly Storm[] Storms = new Storm[64];
        private static readonly Vector3D[] StormBases = new Vector3D[64];

        // How much of a storm's lightning is seen so many metres off, 1 close by: from far away only the strongest of its flashes are, the rest is lost in its own cloud, behind others and beyond
        // the planet's edge. So much fewer are made there. (Half at nine kilometres under the stock planet's sky, a tenth at the edge of what is asked for, which is as far as its top can be seen.)
        internal static double Seen(double far)
        {
            double half = 0.3 * Resolved.Now.Planet.LightningReach, away = far / half;
            return 1.0 / (1.0 + away * away);
        }

        // Twice a second: every storm in reach, as strong as it is now. None is remembered from before: they are known, not found.
        private static void StormsInReach(Vector3D camera, double within, long now)
        {
            if (_asked != 0 && Seconds(_asked, now) < 0.5)
                return;
            _asked = now;
            Spots.Clear();
            int found = Sky.StormsNear(camera, within, Storms, StormBases, out _clockRate);
            float reach = Resolved.Now.LightningReach;
            double clock = 0.0, away = 0.0;
            float low = 0f;
            if (found > 0)
            {
                using (ConditionsView view = Conditions.Take())
                    clock = view.Clock;
                if (Sky.StormPlanet(out Vector3D centre, out low))
                    away = (camera - centre).Length();
            }

            for (int n = 0; n < found; n++)
            {
                float strength = MathHelper.Clamp(Storms[n].Charge * reach, 0f, 1f);
                double far = Math.Max(Vector3D.Distance(StormBases[n], camera) - Storms[n].Radius, 0.0);
                // (What the planet hides whole makes none: its light came up through the ground. And from high up the storms below are those of Lightning.Far.cs alone: they were made in both, and those under the
                // camera flashed two to ten times as often as all others.)
                double share = FarDrawn && Resolved.Now.LightningFar > 0.001f ? 1.0 - Eased(0.8 * within, within, far) : 1.0;
                if (away > 0.0 && !OverTheEdge(Vector3D.Dot((Vector3D)Storms[n].Way, camera - Sky.StormCentre) / away, away, low, Storms[n].Base + Storms[n].Height))
                    share = 0.0;
                if (strength >= 0.02f && share > 0.0)
                    Spots.Add(new Spot
                    {
                        Ground = StormBases[n], Cloud = StormBases[n], Strength = strength, Seen = now, Wide = Storms[n].Radius, Tall = Storms[n].Height, Lean = Storms[n].Lean, Up = Storms[n].Way,
                        Moves = Storms[n].Moves, Clock = clock, Often = (float)(strength * Seen(far) * share),
                    });
            }
        }

        /// <summary>For tools\falls-check.ps1: how strong the storms in reach of a place are in all, as Update adds them up, with how many there are and how fast the weather's clock runs.</summary>
        internal static float AllInReach(Vector3D camera, out int found, out double clockRate)
        {
            _asked = 0;
            StormsInReach(camera, Resolved.Now.Planet.LightningReach, System.Diagnostics.Stopwatch.GetTimestamp());
            clockRate = _clockRate;
            found = Spots.Count;
            float all = 0f;
            foreach (Spot spot in Spots)
                all += spot.Often;
            return all;
        }

        // How many flashes in a second there are from storms that strong in all, by the new weather: one ripe storm at the setting 1 flashes every ten seconds, at 2.8 every three or four.
        // The weather's clock running faster brings more of them, but not as many more: at 120 times the usual pace five times as many, or the sky would do nothing but flash. None while it stands still.
        internal static double FlashRate(float setting, float all, double clockRate)
        {
            return clockRate <= 0.0 ? 0.0 : setting * 0.1 * Math.Min(all, 10f) * MathHelper.Clamp(Math.Pow(clockRate, 0.35), 1.0, 10.0);
        }

        /// <summary>Game thread, as often as it likes: finds where lightning can be, starts flashes, and sounds the thunder.</summary>
        public static void Update(Vector3D camera)
        {
            try
            {
                long now = Clock();
                double dt = _last == 0 ? 0.0 : Math.Min(Seconds(_last, now), 0.5);
                _last = now;

                float setting = Resolved.Now.Lightning;
                if (setting <= 0.001f || CloudCells.Now == null)
                    Near = false;
                // None at a moon or planet without air. (Flashes are looked for round the camera, thirty kilometres or so each
                // way: from there that would be a patch of another planet, straight below and far off.) What was lit or still
                // rolling when the camera came to it is let go with everything else.
                bool bare = Planets.Now.Bare != null;
                if (bare && !_atBare)
                    Stop();
                _atBare = bare;
                // (What storms there are on the planet it goes round are seen from there all the same: Lightning.Far.cs.)
                if (bare)
                {
                    Status = "Lightning: none. " + Planets.NoAirSays();
                    Spots.Clear();
                    Near = false;
                }

                // (Only while the model runs and has a map of its own: the drawing keeps its last copy of the map when
                // the model stops on an error or begins again, and thunder is not to be made from that under a sky
                // with no cloud in it.)
                // (The weather's storms are the cells that are drawn: there are some as soon as there is cloud of it.)
                if (setting <= 0.001f || CloudCells.Now == null || dt <= 0.0)
                {
                    if (setting <= 0.001f)
                        Status = "Lightning: off (set to 0).";
                    return;
                }

                // Where it could be: a few places a go, anywhere within thirty kilometres. (Thirty on a 60 km planet, and
                // on another as much further or nearer as its storms are in sight: PlanetFactors.LightningReach.)
                Vector3 east = WeatherState.East, north = WeatherState.North;
                double within = Resolved.Now.Planet.LightningReach;
                long step = PerfTrace.On ? Perf.Now() : 0;
                if (!bare)
                    StormsInReach(camera, within, now);
                PerfTrace.Leg(ref step, "lightning: check storm list");

                float all = 0f;
                for (int i = Spots.Count - 1; i >= 0; i--)
                {
                    if (Seconds(Spots[i].Seen, now) > 30.0)
                        Spots.RemoveAt(i);
                    else
                        all += Spots[i].Often;
                }

                Near = all > 0f;

                // How often: one storm at its fiercest flashes every few seconds; a weak one, now and then.
                // (The places found are a sample of the storm, so their strengths together stand for how much of it there is.)
                // And it goes with the planet's time: a storm is seen through in minutes at a fast time speed, and has as many
                // flashes in it as it would have had. Counted against the usual time speed (120 times), so at that it is as
                // above; ten times faster, ten times as often. (Not below a quarter, nor past forty times.)
                double rate = WeatherState.Held ? 0.0 : FlashRate(setting, all, _clockRate);       // (none while the weather is held with the game paused)
                // (No more than a dozen at once. In the new weather that is of those that shine just now: those whose thunder is still on its way were counted with them, for up to a minute, and
                // a few far storms were enough to keep the one overhead from flashing. There are never more than some dozens of them.)
                int lit;
                lock (Sync)
                {
                    lit = Flashes.Count;
                    _farLit = 0;
                    foreach (Flash flash in Flashes)
                        _farLit += flash.Far ? 1 : 0;
                    lit -= _farLit;
                    if (lit < 60)
                    {
                        lit = 0;
                        foreach (Flash flash in Flashes)
                            lit += !flash.Far && Seconds(flash.Start, now) < flash.Lasts ? 1 : 0;
                    }
                }

                bool near = all > 0f && lit < 12 && Rng.NextDouble() < rate * dt;
                bool seen = FarPick(camera, now, dt, setting, out Spot chosen, out Vector3 eastThere, out Vector3 northThere) && !near;
                PerfTrace.Leg(ref step, "lightning: distant storms");
                if (seen)
                {
                    east = eastThere;
                    north = northThere;
                }

                if (near || seen)
                {
                    if (near)
                    {
                        double pick = Rng.NextDouble() * all;
                        chosen = Spots[0];
                        foreach (Spot spot in Spots)
                        {
                            chosen = spot;
                            pick -= spot.Often;
                            if (pick <= 0.0)
                                break;
                        }
                    }

                    chosen = WhereNow(chosen);

                    // (Close to the middle of its tower: within a hundred and fifty metres of where the tower was found, and
                    // its bolt comes down nearly under that. It was put anywhere within seven hundred metres, and its bolt
                    // further out again: a bolt could come down out of clear air beside a cloud.)
                    // (These, and the lengths of the channel below, are the stock planet's. Where the weather is shallower they are
                    // as much less: on a 10 km planet storms are a kilometre high and stand a kilometre apart, and a channel of
                    // five would cross four of them.)
                    double small = Resolved.Now.Planet.AirDepthLess;
                    double off = 150.0 * small * Rng.NextDouble(), way = Rng.NextDouble() * Math.PI * 2.0;
                    Vector3D aside = (Vector3D)east * (Math.Cos(way) * off) + (Vector3D)north * (Math.Sin(way) * off);
                    bool bolt = Rng.NextDouble() < Resolved.Now.LightningBolts;

                    // In a storm of the new weather, which is known for what it is: anywhere in the middle parts of its tower, where the hail and the ice are, as that leans; and its bolt
                    // comes down on the ground under that or a little way off, still under the storm. `foot`: where on the ground. (The map of the ground's height is asked there: a storm is wide enough to stand over a hill and a valley.)
                    Vector3D foot = chosen.Ground, inside = chosen.Cloud;
                    if (chosen.Wide > 0f)
                    {
                        double aloft = chosen.Tall * (0.3 + 0.3 * Rng.NextDouble()), out0 = 0.5 * chosen.Wide * Math.Sqrt(Rng.NextDouble()), out1 = 0.4 * chosen.Wide * Rng.NextDouble(), way1 = Rng.NextDouble() * Math.PI * 2.0;
                        aside = (Vector3D)east * (Math.Cos(way) * out0) + (Vector3D)north * (Math.Sin(way) * out0);
                        inside = chosen.Cloud + (Vector3D)(chosen.Up + chosen.Lean) * aloft;
                        foot = Sky.GroundUnder(inside + aside + (Vector3D)east * (Math.Cos(way1) * out1) + (Vector3D)north * (Math.Sin(way1) * out1));
                    }

                    // Of those that do not come to ground, some are seen all the same: a channel that runs out sideways under
                    // the cloud base, a kilometre or several long, forking as it goes, and ends in the air or in the cloud
                    // further along. It is drawn as a bolt is, growing along its length and then blazing.
                    bool across = !bolt && Rng.NextDouble() < Resolved.Now.LightningAcross;
                    Vector3D acrossFrom = chosen.Cloud, acrossTo = chosen.Cloud;
                    if (across)
                    {
                        // (Of a storm the Cloud is the middle of its base.)
                        Vector3D up = (Vector3D)chosen.Up * 2.0;
                        double tall = up.Length();
                        if (tall > 1.0)
                        {
                            up /= tall;
                            double heading = Rng.NextDouble() * Math.PI * 2.0, length = small * (1200.0 + 4000.0 * Rng.NextDouble() * Rng.NextDouble());
                            Vector3D along = (Vector3D)east * Math.Cos(heading) + (Vector3D)north * Math.Sin(heading);
                            acrossFrom = chosen.Cloud + aside - up * (small * (40.0 + 80.0 * Rng.NextDouble()));        // just under the base
                            acrossTo = acrossFrom + along * length + up * ((Rng.NextDouble() - 0.6) * 0.12 * length);
                        }
                        else
                            across = false;
                    }
                    // How long it goes on. Flashes are not all alike: most have two or three strokes, a few one, a few five or
                    // six, and some are quick and some drawn out, each about its usual value as such things are (a bell curve,
                    // cut off at its ends). The setting scales the whole: the strokes further apart and longer in dying, and
                    // more of them.
                    float asked = Resolved.Now.LightningLength;
                    float stretch = asked * MathHelper.Clamp(1f + 0.3f * Bell(), 0.4f, 2f);
                    int strokes = (int)MathHelper.Clamp((float)Math.Round((2.6f + 1.1f * Bell()) * (float)Math.Sqrt(asked)), 1f, 8f);
                    // A bolt first finds its way down, faintly, and blazes when it touches: and it nearly always strikes
                    // twice or more down the channel it has made. (The way down takes a few hundredths of a second in life;
                    // here a little longer, a tenth and more, so that it can be seen to happen.)
                    // (And not the same for each: some drop almost at once, some creep down for half a second. Scattered widely
                    // about a sixth of a second, the long ones further from it than the short ones.)
                    bool drawn = bolt || across;
                    float leader = drawn ? stretch * MathHelper.Clamp(0.16f * (float)Math.Exp(0.65 * Bell()), 0.04f, 0.7f) : 0f;
                    if (bolt)
                        strokes = Math.Max(strokes, 2);
                    bolt = drawn;       // (from here on: whether it has a channel to draw)
                    var flash = new Flash
                    {
                        At = across ? acrossFrom : inside + aside,
                        To = chosen.Wide > 0f ? (across ? acrossTo : bolt ? foot : inside + aside)
                            : bolt ? chosen.Ground + aside * (0.5 + 1.5 * Rng.NextDouble()) : across ? acrossTo : chosen.Cloud + aside,
                        Start = now,
                        Power = (0.5f + (float)Rng.NextDouble()) * (bolt ? 1.3f : 1f) * (0.6f + 0.4f * chosen.Strength),
                        Seed = (float)(1.0 + Rng.NextDouble() * 900.0),
                        Strokes = strokes,
                        Lasts = (0.25f + strokes * 0.08f) * stretch + leader,
                        Leader = leader,
                        Stretch = stretch,
                        Bolt = bolt,
                        Across = across,
                        Known = chosen.Wide > 0f,
                        // Its colour. The channel is white-hot air and by itself nearly white, a little to the blue. What is seen
                        // is usually bluer: the blue of the light gets through air and rain best, and glowing nitrogen adds
                        // blue and violet of its own. Most flashes are blue-white; a good many are plainly violet (commonest
                        // seen through rain); a few, seen through a lot of dusty or hazy air, come out pale yellow.
                        Hue = Tint(Rng.NextDouble()),
                    };
                    if (flash.Known)
                    {
                        flash.Wide = chosen.Wide;
                        flash.Under = (float)Vector3D.Dot(flash.At - chosen.Cloud, chosen.Up);
                        flash.Over = chosen.Tall - flash.Under;
                    }

                    flash.Far = flash.Heard = seen;
                    if (!seen)
                        flash.Sound = MakeThunder(camera, flash);
                    lock (Sync)
                    {
                        GiveFull(ref flash, camera, now);
                        Flashes.Add(flash);
                    }

                    _made++;
                }

                // Thunder, when the sound has had time to arrive; and flashes that are over and heard are forgotten.
                PerfTrace.Leg(ref step, "lightning: flash and thunder preparation");
                lock (Sync)
                {
                    for (int i = Flashes.Count - 1; i >= 0; i--)
                    {
                        Flash flash = Flashes[i];
                        double age = Seconds(flash.Start, now);
                        double far = Vector3D.Distance(flash.Bolt ? (flash.At + flash.To) * 0.5 : flash.At, camera);
                        if (!flash.Heard && flash.Sound != null)
                        {
                            // Its own thunder, made from its shape: begun when the nearest of the channel has had time to be heard.
                            if (flash.Sound.IsFaulted || flash.Sound.IsCanceled)
                                flash.Sound = null;
                            else if (flash.Sound.IsCompleted && age >= Math.Min(flash.Sound.Result.Delay, 60.0))
                            {
                                flash.Heard = true;
                                ThunderSynth.Made made = flash.Sound.Result;
                                float loud = Loudness(flash, made.Delay * 343.0);
                                // (No samples: it was reckoned too faint to hear when the flash came, and never made (see
                                // MakeThunder). If it would be heard after all, the volume having been turned well up in
                                // the seconds since, the game's own thunder stands in for it.)
                                if (loud > 0.006f && (made.Samples == null || !ThunderVoice.Play(made.Samples, loud * 0.8f)))
                                    Thunder(camera, flash, far);
                                flash.Sound = null;
                            }

                            Flashes[i] = flash;
                        }
                        else if (!flash.Heard && age >= Math.Min(far / 343.0, 40.0))
                        {
                            flash.Heard = true;
                            Flashes[i] = flash;
                            Thunder(camera, flash, far);
                        }

                        if (flash.Heard && age > flash.Lasts)
                            Flashes.RemoveAt(i);
                    }
                }

                ThunderVoice.Tidy();
                PerfTrace.Leg(ref step, "lightning: sound and cleanup");
                // (For the status page alone: put together only while the menu is open, not at every update as it was.)
                if (!WsMenu.IsOpen)
                    return;

                Status = bare ? "Lightning: none here. " + Planets.NoAirSays() + FarSays() : "Lightning: " + Spots.Count + " storm" + (Spots.Count == 1 ? "" : "s") + " in reach that can make it (strength in all "
                    + all.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "), a flash about every "
                    + (rate > 1e-4 ? (1.0 / rate).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " s" : "never") + "; " + _made + " so far. Thunder: " + (!WeatherState.ThunderMade ? "the game's own" : ThunderVoice.Problem.Length > 0 ? "the game's own (" + ThunderVoice.Problem + ")" : "made from each flash, " + ThunderVoice.Count + " sounding") + "." + FarSays();
            }
            catch (Exception ex)
            {
                Status = "Lightning: " + ex.Message;
            }
        }

        // How loud, by how far. Sound spreads out, so it falls to half for each doubling of the distance (taken from a
        // kilometre, where a flash is as loud as it gets here); and the air soaks it up besides, a little for every kilometre,
        // which is what ends it: plain at five kilometres, faint at fifteen, gone by twenty-five or so.
        private static float Loudness(Flash flash, double far)
        {
            float setting = Resolved.Now.ThunderVolume;
            if (setting <= 0.001f || WeatherState.WeatherAir < 0.05f)
                return 0f;
            return setting * flash.Power * Carries(far) * (WeatherState.IndoorsHere ? 0.6f : 1f);
        }

        /// <summary>Outside the game (NoAirCheck.cs): how loud the thunder of a flash of the usual power would be here, so many metres off.</summary>
        internal static float Heard(double far)
        {
            return Loudness(new Flash { Power = 1f }, far);
        }

        /// <summary>Outside the game (NoAirCheck.cs): whether a flash that is lit at the moment the camera comes here goes on.</summary>
        internal static bool Tried(Vector3D camera)
        {
            lock (Sync)
            {
                Flashes.Clear();
                Flashes.Add(new Flash { At = camera, To = camera, Start = System.Diagnostics.Stopwatch.GetTimestamp(), Power = 1f, Lasts = 10f, Strokes = 1, Full = true });
            }

            _atBare = false;
            Update(camera);
            lock (Sync)
            {
                bool goesOn = Flashes.Count > 0;
                Flashes.Clear();
                return goesOn;
            }
        }

        // How much of a flash's loudness gets that far (metres). On its own so that it can be asked from the thread
        // the thunder is made on, before the making (see MakeThunder): it looks at nothing but the number given.
        private static float Carries(double far)
        {
            double km = far / 1000.0;
            return (float)(Math.Min(1.0 / Math.Max(km, 0.7), 1.4) * Math.Exp(-km / 9.0));
        }

        // A flash's thunder made from its own shape (ThunderSynth), begun at once on another thread: there are seconds before
        // it is wanted. Where the flash is, is put as the listener has it: to the right, up (away from the ground), and ahead
        // as the camera faces, level. Null if thunder is not being made, or the flash is too far off to hear.
        private static System.Threading.Tasks.Task<ThunderSynth.Made> MakeThunder(Vector3D camera, Flash flash)
        {
            try
            {
                if (!WeatherState.ThunderMade || WeatherState.ThunderVolume <= 0.001f || WeatherState.WeatherAir < 0.05f)
                    return null;
                if (Vector3D.Distance(flash.At, camera) > 30000.0)
                    return null;

                Vector3 up = WeatherState.Up;
                var eyes = Sandbox.Game.World.MySector.MainCamera;
                Vector3 ahead = eyes != null ? (Vector3)eyes.WorldMatrix.Forward : Vector3.Forward;
                ahead -= up * Vector3.Dot(ahead, up);
                if (ahead.LengthSquared() < 1e-4f)
                    ahead = Vector3.CalculatePerpendicularVector(up);
                ahead.Normalize();
                Vector3 right = Vector3.Cross(ahead, up);

                Vector3 top = (Vector3)(flash.At - camera), end = (Vector3)(flash.To - camera);
                var topL = new double[] { Vector3.Dot(top, right), Vector3.Dot(top, up), Vector3.Dot(top, ahead) };
                double[] endL = flash.Bolt ? new double[] { Vector3.Dot(end, right), Vector3.Dot(end, up), Vector3.Dot(end, ahead) } : null;
                bool across = flash.Across;
                // (How high the ears are over the ground: for a bolt to the ground, over where it lands.)
                double eye = flash.Bolt && !across ? Math.Max(-endL[1], 1.0) : 2.0;
                int strokes = flash.Strokes, seed = (int)(flash.Seed * 1000f);
                var tune = new ThunderSynth.Tune
                {
                    Headphones = WeatherState.ThunderHeadphones,
                    Indoors = WeatherState.IndoorsHere ? 0.7 : 0.0,
                    Crack = WeatherState.ThunderCrack,
                    Peals = WeatherState.ThunderPeals,
                    Width = WeatherState.ThunderWidth,
                };

                // Most flashes are too far off for their thunder to be heard at all, and how loud one is going to be is
                // known as soon as its channel is laid out, which costs next to nothing: it goes by how far off the
                // nearest of the channel is, the very figure the thunder is sounded by when its time comes (Loudness,
                // above). So that is asked first, and a thunder that would be silent is not made. (Every flash's used
                // to be made in full, some two dozen arrays of ten to fifty seconds of sound each, and only then found
                // too faint to play.)
                //
                // Where the listener goes between the flash and the thunder makes no difference to this: the sound is
                // made for where they were at the flash, and sounded by that distance. What can change meanwhile is
                // the volume setting and whether they are indoors. So it is reckoned as out of doors, and left unmade
                // only if under half of what can be heard: the volume would have to be more than doubled in those
                // seconds for it to be missed, and then the game's own thunder is played in its place.
                float most = Resolved.Now.ThunderVolume * flash.Power;
                Func<double, bool> heard = nearest => most * Carries(nearest) > 0.003f;
                return System.Threading.Tasks.Task.Run(() => ThunderSynth.Make(topL, endL, across, eye, strokes, seed, tune, heard));
            }
            catch
            {
                return null;
            }
        }

        // The game's own thunder, from the direction of the flash. It is only heard to a few kilometres as the game has it, so
        // it is sounded from a kilometre off in that direction and its loudness set here: full close by, fading out by thirty kilometres.
        private static void Thunder(Vector3D camera, Flash flash, double far)
        {
            try
            {
                float setting = Resolved.Now.ThunderVolume;
                if (setting <= 0.001f || WeatherState.WeatherAir < 0.05f)
                    return;

                // How loud, by how far. Sound spreads out, so it falls to half for each doubling of the distance (taken from
                // a kilometre, where a flash is as loud as it gets here); and the air soaks it up besides, a little for every
                // kilometre, which is what ends it: plain at five kilometres, faint at fifteen, gone by twenty-five or so.
                double km = far / 1000.0;
                float loud = setting * flash.Power * (float)(Math.Min(1.0 / Math.Max(km, 0.7), 1.4) * Math.Exp(-km / 9.0)) * (WeatherState.IndoorsHere ? 0.6f : 1f);
                if (loud <= 0.006f)
                    return;

                // One that is free; and if none is, this clap is not sounded: the ones already rolling are left to finish.
                // (The oldest used to be taken over, so with flashes coming often every clap was cut off within a second by
                // the next. And one counts as busy for its first two seconds whatever it says: a sound read from disc as it
                // plays says for a moment after it is started that it is not playing, and was being taken as free and started
                // over again by the very next clap.)
                long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                int pick = -1;
                for (int n = 0; n < Thunders.Length; n++)
                {
                    bool fresh = ThunderBegan[n] != 0 && Seconds(ThunderBegan[n], nowTicks) < 2.0;
                    if (Thunders[n] == null || (!fresh && !Thunders[n].IsPlaying))
                    {
                        pick = n;
                        break;
                    }
                }

                if (pick < 0)
                    return;

                if (Thunders[pick] == null)
                    Thunders[pick] = new MyEntity3DSoundEmitter(null);
                MyEntity3DSoundEmitter _thunder = Thunders[pick];
                ThunderBegan[pick] = System.Diagnostics.Stopwatch.GetTimestamp();
                Vector3D towards = (flash.Bolt ? (flash.At + flash.To) * 0.5 : flash.At) - camera;
                double length = towards.Length();
                _thunder.SetPosition(camera + (length > 1.0 ? towards / length : Vector3D.Up) * Math.Min(length, 1000.0));
                _thunder.CustomVolume = Math.Min(loud, 1.5f);
                _thunder.CustomMaxDistance = 6000f;
                _thunder.PlaySound(new MySoundPair("WM_Lightning"), false);

                // And how dull. The air takes the high part of a sound first: a crack close by, a low rumble from far off.
                // The game gives no way to take the high part out of a sound, only to play it lower and slower, which is the
                // nearest thing to it and is what is done: as recorded within a kilometre or two, down to a little over half
                // its pitch by fifteen. (Realistic Sound Plus, if it is running, muffles it further in its own way.)
                try
                {
                    VRage.Audio.IMySourceVoice voice = _thunder.Sound;
                    if (voice != null)
                        voice.FrequencyRatio = MathHelper.Lerp(1f, 0.55f, (float)MathHelper.Clamp((km - 1.5) / 13.5, 0.0, 1.0));
                }
                catch
                {
                }
            }
            catch
            {
                // (No thunder is no reason to lose the lightning.)
            }
        }

        // A number from a bell curve about nought, one wide (the sum of two even ones through the usual turn).
        private static float Bell()
        {
            double one = 1.0 - Rng.NextDouble(), two = Rng.NextDouble();
            return (float)(Math.Sqrt(-2.0 * Math.Log(one)) * Math.Cos(2.0 * Math.PI * two));
        }

        private static Vector3 Tint(double pick)
        {
            Vector3 blue = new Vector3(0.62f, 0.76f, 1f), violet = new Vector3(0.74f, 0.58f, 1f), pale = new Vector3(1f, 0.93f, 0.72f);
            if (pick < 0.6)
                return Vector3.Lerp(new Vector3(0.8f, 0.88f, 1f), blue, (float)(pick / 0.6));
            if (pick < 0.92)
                return Vector3.Lerp(blue, violet, (float)((pick - 0.6) / 0.32));
            return pale;
        }

        // How bright a flash is at an age: each stroke a sudden light that dies away in a twentieth of a second.
        private static float Bright(Flash flash, double age)
        {
            if (age < 0.0 || age > flash.Lasts)
                return 0f;

            // Finding its way down: faint, and flickering a little as it goes.
            if (age < flash.Leader)
                return flash.Power * (0.05f + 0.03f * (float)Math.Abs(Math.Sin(age * 90.0 + flash.Seed)));
            age -= flash.Leader;

            double sum = 0.0;
            for (int i = 0; i < flash.Strokes; i++)
            {
                double at = (i * 0.075 + 0.02 * Math.Abs(Math.Sin(flash.Seed * (i + 1) * 12.9898))) * flash.Stretch;
                if (age >= at)
                    sum += (i == 0 ? 1.0 : 0.35 + 0.6 * Math.Abs(Math.Sin(flash.Seed * (i + 3) * 78.233))) * Math.Exp(-(age - at) / (0.05 * (0.5 + 0.5 * flash.Stretch)));
            }

            return (float)(sum * flash.Power);
        }

        private static Vector3 Coloured(in Flash flash, float colour)
        {
            Vector3 tint = Vector3.Max(Vector3.One + (flash.Hue - Vector3.One) * colour, new Vector3(0.05f));
            return tint / Math.Max(0.3f * tint.X + 0.5f * tint.Y + 0.2f * tint.Z, 0.05f);
        }

        // How far down its bolt has got; and once down, 1 and how much is left of the branches, which die away over the first stroke.
        private static float Grown(in Flash flash, double aged)
        {
            return !flash.Bolt ? 1f
                : aged < flash.Leader ? (float)(aged / Math.Max(flash.Leader, 1e-3))
                : 1f + MathHelper.Clamp(1f - (float)((aged - flash.Leader) / (0.2 * flash.Stretch)), 0f, 1f);
        }

        /// <summary>
        /// Drawing thread: the two brightest flashes lit just now, for the shaders (in the new weather: the brightest as seen from
        /// here, so that a far one does not put out one that is near). Each as where it is in the cloud from the
        /// camera with how bright it is, and where its bolt comes to ground with a number of its own for the bolt's shape
        /// (under nought if it has no bolt).
        /// </summary>
        public static void Fill(Vector3D camera, out Vector4 at0, out Vector4 to0, out Vector4 hue0, out Vector4 at1, out Vector4 to1, out Vector4 hue1)
        {
            hue0 = hue1 = Vector4.One;
            Resolved use = Resolved.Now;
            float colour = use.LightningColour;
            at0 = at1 = Vector4.Zero;
            to0 = to1 = new Vector4(0f, 0f, 0f, -1f);
            float light = use.LightningLight;
            long now = Clock();
            float best0 = 0f, best1 = 0f;
            lock (Sync)
            {
                foreach (Flash flash in Flashes)
                {
                    // (The others have a cheap light on cloud alone: Lightning.Far.cs. Those that are a good way off have that too, and the less of this one the further off they are.)
                    if (!flash.Full)
                        continue;
                    float bright = Bright(flash, Seconds(flash.Start, now)) * light * FullShare(Vector3D.Distance(flash.At, camera));
                    if (bright <= 0.002f)
                        continue;

                    var at = new Vector4((Vector3)(flash.At - camera), bright);
                    var to = new Vector4((Vector3)(flash.To - camera), flash.Bolt ? flash.Seed : -1f);
                    // (White with none of its colour; its own colour at 1; pushed further from white past that. Kept as bright either way.)
                    var hue = new Vector4(Coloured(flash, colour), Grown(flash, Seconds(flash.Start, now)));
                    float shows = flash.Known ? bright * (float)Seen(((Vector3)(flash.At - camera)).Length()) : bright;
                    if (shows > best0)
                    {
                        at1 = at0; to1 = to0; hue1 = hue0; best1 = best0;
                        at0 = at; to0 = to; hue0 = hue; best0 = shows;
                    }
                    else if (shows > best1)
                    {
                        at1 = at; to1 = to; hue1 = hue; best1 = shows;
                    }
                }
            }

            Active = best0 > 0f;
        }

        /// <summary>
        /// Drawing thread: every flash with a bolt that is not over and has one of the two full lights, as Fill gives one. Also while it gives next to no light yet: when it strikes, the hills round it
        /// have to be known already (BoltShadow.Hills.cs). The others light cloud alone (Lightning.Far.cs) and throw no shadow: no hills are worked out for them.
        /// </summary>
        internal static void Coming(Vector3D camera, List<KeyValuePair<Vector4, Vector4>> into)
        {
            into.Clear();
            long now = Clock();
            lock (Sync)
                foreach (Flash flash in Flashes)
                    if (flash.Full && flash.Bolt && Seconds(flash.Start, now) < flash.Lasts)
                        into.Add(new KeyValuePair<Vector4, Vector4>(new Vector4((Vector3)(flash.At - camera), 1f), new Vector4((Vector3)(flash.To - camera), flash.Seed)));
        }

        public static void Stop()
        {
            try
            {
                ThunderVoice.Stop();
                foreach (MyEntity3DSoundEmitter one in Thunders)
                    one?.StopSound(true);
            }
            catch
            {
            }

            Array.Clear(Thunders, 0, Thunders.Length);
            lock (Sync)
                Flashes.Clear();
            Spots.Clear();
            _asked = 0;
            FarStop();
            Active = Near = false;
        }
    }
}
