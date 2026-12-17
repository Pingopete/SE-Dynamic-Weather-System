using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>An amount for each of the six sides of a thing's own frame: a plain value, for handing over to the drawing side.</summary>
    internal struct SixSides
    {
        public float PX, PY, PZ, NX, NY, NZ;

        /// <summary>The deepest of the six.</summary>
        public float Most => Math.Max(Math.Max(Math.Max(PX, PY), Math.Max(PZ, NX)), Math.Max(NY, NZ));
    }

    /// <summary>What has built up on one thing, material by material, as it is handed over to the drawing side.</summary>
    internal struct BuiltUp
    {
        public SixSides Wet, Snow, Dust;

        /// <summary>What one material has left there. (Rain leaves it wet.)</summary>
        public SixSides Of(Material material)
        {
            return material == Materials.Snow ? Snow : material == Materials.Dust ? Dust : Wet;
        }
    }

    /// <summary>One material coming down, as one thing meets it.</summary>
    internal struct Coming
    {
        /// <summary>Its velocity past the thing, m/s: wind and fall, less the thing's own motion. In the thing's own frame by the time it is added up.</summary>
        public Vector3 Flow;

        /// <summary>How hard it is coming down, 0 to 1. 0: none of it reaches the thing.</summary>
        public float Strength;

        /// <summary>How fast it falls in still air, m/s. A side hit squarely at this speed at full strength fills in <see cref="Build"/>.</summary>
        public float FallSpeed;

        /// <summary>Seconds for such a side to fill, and for a full one to clear again with nothing more arriving.</summary>
        public float Build, Fade;
    }

    /// <summary>Everything the weather is doing to surfaces at one moment: what is coming down of each material, and what they do to one another.</summary>
    internal struct Weathering
    {
        public Coming Rain, Snow, Dust;

        /// <summary>How fast rain takes snow, and dust, off a side it lands on, against how fast it wets that side: at 2 a full cover is gone in half the time the side takes to soak.</summary>
        public float WashesSnow, WashesDust;

        /// <summary>How wet a full cover of snow leaves the side under it as it melts (1 = soaked).</summary>
        public float LeavesWet;
    }

    /// <summary>
    /// How much of one thing (water, snow or dust) has built up on one object: six amounts, one for each side of the
    /// object's own frame.
    ///
    /// A side gains while the flow hits it and every side loses at the fade rate all the time.
    /// So when an object turns, the side that now faces away stops gaining and drains, while the
    /// side that now faces the flow starts filling. No game types in here.
    /// </summary>
    internal sealed class DepositLayer
    {
        // Order: +X, +Y, +Z, -X, -Y, -Z.
        public readonly float[] Sides = new float[6];

        private static readonly Vector3[] Normals =
        {
            new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1),
            new Vector3(-1, 0, 0), new Vector3(0, -1, 0), new Vector3(0, 0, -1),
        };

        public float Max
        {
            get
            {
                float max = 0f;
                for (int i = 0; i < 6; i++)
                    max = Math.Max(max, Sides[i]);
                return max;
            }
        }

        /// <summary>
        /// What lands on one side in so many seconds. It is the part of the flow driving into it: faster air
        /// delivers more, up to a limit so a ship at speed does not coat itself instantly.
        /// </summary>
        public static float Gain(int side, in Coming coming, float seconds)
        {
            float reference = Math.Max(coming.FallSpeed, 1f);
            float into = -Vector3.Dot(Normals[side], coming.Flow) / reference;
            return coming.Strength > 0f && into > 0f
                ? coming.Strength * Math.Min(into, 3f) * seconds / Math.Max(coming.Build, 0.1f)
                : 0f;
        }

        /// <summary>What every side loses in so many seconds, whatever lands on it.</summary>
        public static float Loss(in Coming coming, float seconds)
        {
            return seconds / Math.Max(coming.Fade, 0.1f);
        }

        public void Set(float value)
        {
            for (int i = 0; i < 6; i++)
                Sides[i] = value;
        }

        public SixSides Handed()
        {
            return new SixSides { PX = Sides[0], PY = Sides[1], PZ = Sides[2], NX = Sides[3], NY = Sides[4], NZ = Sides[5] };
        }
    }

    /// <summary>
    /// The whole memory of an object, whether it is a 2,000-block base, a ship, the ground or a character: how wet it is,
    /// how much snow lies on it and how much dust, side by side. Each builds up from its own fall and goes in its own
    /// time, so snow is still snow after the weather has turned to rain. (There used to be one amount, and it was of
    /// whatever was falling at the moment: when snow turned to rain, all the snow on a ship became water in that instant.)
    /// </summary>
    internal sealed class DepositRecord
    {
        // The longest stretch a time away is made up in, and the most stretches it is cut into: see Away.
        private const float Stretch = 20f;
        private const int MostStretches = 100;

        // Rain does not stay where it lands: it runs on over the sides it does not land on. This is how much of it is at work there, as
        // a share of what lands on the side that gets the most. (Without it a side out of the rain kept its snow for as long as snow lasts
        // on the ground: for hours, in the rain, on a ship whose other sides had been clear in half a minute. The wind most often turns
        // just as snow gives way to rain, so there nearly always was such a side.)
        private const float RunsOn = 0.1f;

        public readonly DepositLayer Wet = new DepositLayer(), Snow = new DepositLayer(), Dust = new DepositLayer();

        /// <summary>Stopwatch timestamp of the last update, for catching up on fade after a gap.</summary>
        public long LastTicks;

        /// <summary>The deepest of any of them on any side.</summary>
        public float Max => Math.Max(Wet.Max, Math.Max(Snow.Max, Dust.Max));

        /// <summary>What one material has left here. (Rain leaves it wet.)</summary>
        public DepositLayer Of(Material material)
        {
            return material == Materials.Snow ? Snow : material == Materials.Dust ? Dust : Wet;
        }

        /// <summary>Which of them there is most of. With nothing here at all, the material in use.</summary>
        public Material Mostly()
        {
            float wet = Wet.Max, snow = Snow.Max, dust = Dust.Max;
            if (wet <= 0f && snow <= 0f && dust <= 0f)
                return Materials.Now;
            return snow > wet && snow >= dust ? Materials.Snow : dust > wet ? Materials.Dust : Materials.Rain;
        }

        /// <summary>
        /// Moves all three on by <paramref name="seconds"/>, with what they do to one another: rain landing on a side
        /// takes snow and dust off it, what runs on over the other sides takes it off them more slowly, and snow that
        /// melts leaves things wet. Where there is neither snow nor dust, the wet goes exactly as it did when it was the
        /// only one kept.
        /// </summary>
        /// <param name="weather">The flows in it as this object meets them, in the object's own frame.</param>
        public void Step(in Weathering weather, float seconds)
        {
            if (seconds <= 0f)
                return;

            float dries = DepositLayer.Loss(weather.Rain, seconds), melts = DepositLayer.Loss(weather.Snow, seconds), thins = DepositLayer.Loss(weather.Dust, seconds);
            float runsOn = 0f;
            for (int i = 0; i < 6; i++)
                runsOn = Math.Max(runsOn, RunsOn * DepositLayer.Gain(i, weather.Rain, seconds));

            for (int i = 0; i < 6; i++)
            {
                float water = DepositLayer.Gain(i, weather.Rain, seconds);
                float snow = Snow.Sides[i] + DepositLayer.Gain(i, weather.Snow, seconds);
                float dust = Dust.Sides[i] + DepositLayer.Gain(i, weather.Dust, seconds);
                float melted = Math.Min(snow, melts);

                // (Only where there is something for it to take. A bare side that the rain does not land on stays dry, as it always has.)
                if (snow > 0f || dust > 0f)
                    water = Math.Max(water, runsOn);

                // (Taken off by the rain after all that has landed in these seconds is there to be taken.)
                Snow.Sides[i] = MathHelper.Clamp(snow - melted - water * weather.WashesSnow, 0f, 1f);
                Dust.Sides[i] = MathHelper.Clamp(dust - thins - water * weather.WashesDust, 0f, 1f);
                Wet.Sides[i] = MathHelper.Clamp(Wet.Sides[i] + water - dries + melted * weather.LeavesWet, 0f, 1f);
            }
        }

        /// <summary>
        /// Makes up for a time the object was not looked at, with nothing having landed on it. In stretches, not in one:
        /// what melted in the first of a long time has dried by the last of it.
        /// </summary>
        public void Away(Weathering weather, float seconds)
        {
            weather.Rain.Strength = weather.Snow.Strength = weather.Dust.Strength = 0f;
            if (Max <= 0f || !(seconds > 0f))
                return;

            int stretches = MathHelper.Clamp((int)Math.Ceiling(seconds / Stretch), 1, MostStretches);
            for (int n = 0; n < stretches && Max > 0f; n++)
                Step(weather, seconds / stretches);
        }

        public void Clear()
        {
            Wet.Set(0f);
            Snow.Set(0f);
            Dust.Set(0f);
        }

        public BuiltUp Handed()
        {
            return new BuiltUp { Wet = Wet.Handed(), Snow = Snow.Handed(), Dust = Dust.Handed() };
        }
    }
}
