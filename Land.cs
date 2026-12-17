using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// How rain and snow lie on the ground: the plain rules, and nothing kept. What lies where is kept by the ground
    /// record (GroundRecord.cs), the whole planet over, and moved on by these.
    ///
    /// What falls on freezing ground lies as snow, what falls on warmer ground wets it, and near freezing some of each.
    /// Wet ground dries in a matter of minutes, on the player's clock. Snow goes by how warm the ground under it is, on
    /// the planet's own: hours on warm ground, weeks on frozen, and at the poles it stays.
    /// </summary>
    internal static class Land
    {
        /// <summary>How much of what falls on ground this warm is snow: all of it at freezing or under, none a degree or two over, some of each between.</summary>
        public static float Cold(float warmth)
        {
            return MathHelper.Clamp((1.5f - warmth) / 2f, 0f, 1f);
        }

        /// <summary>
        /// How much of the snow that lands on a surface this warm stays lying on it, 0 to 1: all of it at three degrees of frost
        /// and under, half at a degree and a quarter, a fifth at half a degree, next to none at freezing and none at half a degree
        /// over it, smoothly between. Snow that falls near freezing is wet, and lands on ground that still has some warmth in it:
        /// much of it is gone as it comes, so a cover builds slowly there and fast in the cold. It goes by the warmth of the
        /// surface and by nothing else: no height, no slope and no latitude. Ground and things both go by it, as they do by Cold
        /// and by the melting. (Not where snow is set by hand: that lies wherever it is asked for.)
        /// </summary>
        public static float Stays(float warmth)
        {
            float by = MathHelper.Clamp((StaysNone - warmth) / (StaysNone - StaysWhole), 0f, 1f);
            return by * by * (3f - 2f * by);
        }

        /// <summary>The warmth, degrees, at which all the snow that lands stays, and at which none does.</summary>
        public const float StaysWhole = -3f, StaysNone = 0.5f;

        /// <summary>
        /// The warmth at which as much snow comes to lie as the rain that falls with it takes off: on warmer ground none builds up.
        /// `washes`: how much faster the rain takes snow off than snow lays it (0: not at all).
        /// </summary>
        public static float LiesUnder(float washes)
        {
            float cold = StaysWhole, warm = StaysNone;
            for (int n = 0; n < 16; n++)
            {
                float middle = 0.5f * (cold + warm), snow = Cold(middle);
                if (snow * Stays(middle) > (1f - snow) * washes)
                    cold = middle;
                else
                    warm = middle;
            }

            return 0.5f * (cold + warm);
        }

        /// <summary>
        /// How long a full cover of snow lasts on ground this warm with nothing more falling on it, in seconds of the
        /// planet's own time (the clock the weather and the day run on, not the player's).
        ///
        /// As snow goes in the world. On ground above freezing it melts, faster in proportion to how far above: a fresh
        /// cover some ten centimetres deep loses about four tenths of itself a day for each degree, so it is gone in two or
        /// three days at one degree, half a day at five, and a few hours on ground at ten or twenty: snow that falls
        /// somewhere warm is gone by the afternoon. On frozen ground it does not melt at all. It only goes off slowly into
        /// the air, a few hundredths of it a day just under freezing and less the colder it is: a month at freezing, three
        /// months at ten degrees of frost, and at the poles it is there for good.
        /// </summary>
        public static float SnowLasts(float warmth)
        {
            float aDay = 0.03f * (float)Math.Exp(Math.Min(warmth, 0f) / 10f) + 0.4f * Math.Max(warmth, 0f);
            return 86400f / aDay;
        }

        /// <summary>
        /// Seconds (the player's own) for soaked ground to dry with nothing more falling on it: about a quarter of an hour
        /// on mild ground in still air under an overcast sky, and sooner the more wind there is over the ground to carry the
        /// water off and the more sun gets through to it. It is the same as for surfaces (WeatherState.DryingNow), worked out
        /// for the place and not for where the camera is, and by how warm the place is besides: warm air takes up water
        /// faster than cold, about twice as fast for every twelve degrees.
        /// </summary>
        public static float Dries(float windAtGround, float overcast, float warmth)
        {
            float still = 900f / (1f + MathHelper.Clamp(windAtGround / 10f, 0f, 2f) + 1.2f * (1f - MathHelper.Clamp(overcast, 0f, 1f)));
            return still * MathHelper.Clamp((float)Math.Exp(0.06f * (15f - warmth)), 0.25f, 6f);
        }

        /// <summary>
        /// Seconds of the planet's own time for soaked ground to freeze over, after which it is hard and dull and no longer wet to
        /// look at. A millimetre or two of water has to freeze, and it loses its heat as fast as the air is cold: at ten
        /// degrees of frost that takes some two hours, at one most of a day. Above freezing it never does.
        /// </summary>
        public static float Freezes(float warmth)
        {
            return warmth < 0f ? 66800f / -warmth : float.PositiveInfinity;
        }

        /// <summary>
        /// How much can come to lie where it falls this hard (0 to 1): light rain leaves ground damp and a flurry leaves a
        /// dusting, however long they go on; only the heaviest soaks the ground or blankets it. So what is drawn on the
        /// ground has the shape of the curtain that laid it: full under its core, thinning away under its edges, and
        /// not one flat patch with a line round it.
        /// </summary>
        public static float Reach(float falls)
        {
            return (float)Math.Pow(MathHelper.Clamp(falls, 0f, 1f), 0.6);
        }

        /// <summary>
        /// One layer on the ground, moved on by so many seconds with this much falling on it: it builds towards what that
        /// fall can leave (faster the harder it falls), keeps what a heavier fall left it for as long as anything is still
        /// falling, and goes when nothing is (`fade` seconds for all of it).
        /// </summary>
        /// <remarks>
        /// `piles`: the layer is snow, which goes on piling up for as long as it falls: a light fall takes longer to cover
        /// the ground than a heavy one, in proportion, but it gets there. (Wet ground does not: light rain only ever leaves
        /// it damp.) Snow was held to what its rate of fall could leave as wet ground is, and an ordinary steady snowfall,
        /// the kind seen falling all round, never laid enough to show on the ground at all.
        /// </remarks>
        public static float Lands(float level, float falls, float seconds, float build, float fade, bool piles = false)
        {
            float reach = piles ? (falls >= 0.01f ? 1f : 0f) : Reach(falls);
            if (level < reach)
                level = Math.Min(level + falls * seconds / build, reach);
            else if (falls < 0.01f)
                level -= seconds / fade;
            return MathHelper.Clamp(level, 0f, 1f);
        }
    }
}
