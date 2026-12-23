using System;
using VRageMath;

namespace WeatherSurfaces
{
    internal static partial class WeatherState
    {
        // Gust bursts on windows and the visor (GlassGusts.cs): 1 what lands and what pushes the drops goes with each gust as the rain and the wind outside do, 0 only with the eased rain.
        public static float GlassBursts = 1f;

        /// <summary>Whether the rain here is the one that is drawn, with the gusts' sheets in it, and not one set by hand.</summary>
        internal static bool RainIsDrawn => _rainDriving;

        // What Intensity and RainDropAmountNow make of a sheet of rain, for GlassGusts: the first eases over so many seconds (0.12 of the way ten times a second), and the second goes no faster than
        // so much of the heaviest rain a second (a quarter of a drop amount ten times a second, of 14.75). With the drop amount set by hand it is the level that is held, to a third (ShelterFeed.RunDrops).
        internal const float IntensityEase = 0.78f;
        internal static float LandingPace => RainDropAmountAuto ? 0.17f : 0.333f;
    }

    /// <summary>
    /// The gusts on glass. The water on glass goes by the rain at the camera eased over a second or more, as how wet it is, the mist on it and which maps are worked must not go up and down
    /// with every gust. Here is what that leaves out of a gust, for the drops that land at this moment and for those that run:
    ///
    /// - The sheets of rain that go with the gusts (RainIn in Sky.cs, NewRainAt in SkyNew.cs; the drops in the air and the splashes ask the map of the rain, which has them): the sheet at the
    ///   camera now, over the same sheet as the slow rain has it by now. So it comes when the splashes do, and as much lands in the long run as before.
    /// - The wind throws the rain at the glass: as many times faster as it comes, so many times more of it lands. (Which way it comes is in the drops already: Inputs.Fall.) Against how it
    ///   comes in the mean of the gusts. On a fast ship its own way is nearly all of that speed, and this comes to nothing by itself.
    /// - And the push of a gust on the drops that run. The air past the glass is held down for all of flight (Streak wind, WeatherState.AirScale), and with it the gusts of a storm moved a drop
    ///   on a standing ship by nothing that could be seen. What a gust has over the mean wind is given to them whole, and less the faster the ship goes: there its own way blows the drops, and
    ///   held down alike with the gusts it has the right slant with them already.
    ///
    /// Without gusts, and with the slider at 0, each of these is exactly nothing.
    /// </summary>
    internal static class GlassGusts
    {
        // The sheets are met this gently (seconds). Standing, a sheet takes three to twenty seconds to go by and nothing is lost; at a hundred metres a second two come in a second, and are evened out.
        private const float Meets = 0.2f;
        private const float MeanOver = 15f;     // the mean of the gusts, against which one is a gust
        private const float SumOver = 60f;
        private const float Hardest = 1.8f;     // as many times the slow rain at most: only the heaviest rain comes there, and each drop more is work for the processor in that second
        private const float Most = 2.5f;        // and with the slider over 1
        private const float MostPush = 7f;      // m/s
        private const float WholeTo = 12f, NoneFrom = 30f;      // m/s of air as the drops have it (half of the true speed): any storm on a ship that stands, and a ship at sixty metres a second. (Given whole at a hundred, the runs on a side window swung to and fro by up to eighteen degrees.)

        private static float _sheet = 1f, _eased = 1f, _follows = 1f, _slow = 1f;
        private static float _blows = 1f, _blowsMean = 1f;
        private static Vector3D _at;
        private static float _rained;           // how much of what the slow rain brings is rain, and not the wet of a cloud, which no gust changes

        /// <summary>The sheet of rain at the camera against the mean, 1 with no gusts.</summary>
        public static float Sheet => _sheet;

        /// <summary>What the wind here has over (or under) the mean of its gusts just now, m/s in the world's axes.</summary>
        public static Vector3 Gust => WeatherState.WindDirection * (WeatherState.WindSpeedLocal * (_blows - _blowsMean));

        /// <summary>Once a frame, before anything lands. `rain`: how hard it rains at the camera, eased, and `cloud`: how wet the cloud makes the glass there.</summary>
        public static void Update(Vector3D camera, float seconds, float rain, float cloud)
        {
            Sky.HereNew here = WeatherState.RainIsDrawn ? Sky.NewHere : null;
            _rained = here != null && rain > 0f ? 1f - Math.Min(cloud / rain, 1f) : 0f;
            Step(camera, seconds, rain, here == null ? 0f : Gusts.Strength * here.Ripple, here == null ? Vector3.Zero : here.Foot, Gusts.Speed(1f, Gusts.Here));
        }

        /// <summary>The same with nothing asked of the weather, for the checks. `ripples`: how strong the sheets are; `foot`: from the camera to where what falls past it comes to the ground; `blows`: the wind here against the steady wind.</summary>
        internal static void Step(Vector3D camera, float seconds, float rain, float ripples, Vector3 foot, float blows)
        {
            _sheet = ripples > 0.001f ? Math.Max(1f + ripples * 1.6f * Gusts.At(camera + (Vector3D)foot), 0f) : 1f;
            if (Vector3D.DistanceSquared(camera, _at) > 200.0 * 200.0)
            {
                _eased = _follows = _slow = _sheet;     // (another place: nothing is known of what went before)
                _blows = _blowsMean = blows;
            }

            _at = camera;
            float meets = 1f - (float)Math.Exp(-seconds / Meets);
            _eased += (_sheet - _eased) * meets;
            _follows += (_sheet - _follows) * (1f - (float)Math.Exp(-seconds / WeatherState.IntensityEase));
            float pace = seconds * WeatherState.LandingPace * Math.Max(_slow, 0.1f) / MathHelper.Clamp(rain, 0.02f, 1f);
            _slow += MathHelper.Clamp(_follows - _slow, -pace, pace);
            if (_sheet == 1f && Near(_eased) && Near(_slow) && Near(_follows))
                _eased = _follows = _slow = 1f;

            _blows += (blows - _blows) * meets;
            _blowsMean += (blows - _blowsMean) * Math.Min(1f, seconds / MeanOver);
            if (blows == 1f && Near(_blows) && Near(_blowsMean))
                _blows = _blowsMean = 1f;
        }

        private static bool Near(float x) => Math.Abs(x - 1f) < 0.002f;

        /// <summary>
        /// How much more lands on glass at this moment than the slow rain says: 0 nothing, 1 twice as much, -1 nothing lands. `comes`: how what falls goes past the glass with the gust in it, m/s,
        /// and `gust`: Gust, both in the glass's own axes.
        /// </summary>
        public static float Lands(ref Sum sum, Vector3 comes, Vector3 gust, float seconds, float rain) => More(ref sum, comes, gust, seconds, rain) * _rained;

        // What has landed, with the gusts and without, over the last minute or so: rain and wind come together, and without this the gusts would bring up to a tenth more in the long run.
        internal struct Sum { public float With, Without; }

        internal static float More(ref Sum sum, Vector3 comes, Vector3 gust, float seconds, float rain)
        {
            float harder = gust == Vector3.Zero ? 1f : (comes.Length() + 2f) / ((comes - gust).Length() + 2f);
            float now = Math.Min(_eased / Math.Max(_slow, 0.2f) * harder, Hardest), by = WeatherState.GlassBursts;
            if (now == 1f || by <= 0f)
            {
                sum = default(Sum);
                return 0f;
            }

            if (sum.Without <= 0f)
                sum.With = sum.Without = Math.Max(rain, 0.01f);
            float part = Math.Min(1f, seconds / SumOver);
            sum.With += (rain * now - sum.With) * part;
            sum.Without += (rain - sum.Without) * part;
            return MathHelper.Clamp(by * (now * MathHelper.Clamp(sum.Without / Math.Max(sum.With, 1e-3f), 0.7f, 1.4f) - 1f), -1f, Most - 1f);
        }

        /// <summary>What a gust adds to the air that pushes the drops along (`air`, as they have it), in the axes both are given in. In a lull nothing.</summary>
        public static Vector3 Pushes(Vector3 gust, Vector3 air)
        {
            float by = WeatherState.GlassBursts;
            if (by <= 0f || _blows <= _blowsMean)
                return Vector3.Zero;
            float fast = MathHelper.Clamp((air.Length() - WholeTo) / (NoneFrom - WholeTo), 0f, 1f);
            gust *= 1f - fast * fast * (3f - 2f * fast);
            float much = gust.Length() * by;
            return much > MostPush ? gust * (MostPush * by / much) : gust * by;
        }

        /// <summary>For the checks: as if there had never been a gust.</summary>
        internal static void Reset()
        {
            _sheet = _eased = _follows = _slow = _blows = _blowsMean = 1f;
            _rained = 0f;
        }
    }
}
