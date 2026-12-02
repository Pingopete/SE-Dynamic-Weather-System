using System;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// How much has built up on one object: six amounts, one for each side of the object's own
    /// frame. That is the whole memory of an object, whether it is a 2,000-block base, a ship,
    /// the ground or a character.
    ///
    /// A side gains while the flow hits it and every side loses at the fade rate all the time.
    /// So when an object turns, the side that now faces away stops gaining and drains, while the
    /// side that now faces the flow starts filling. No game types in here.
    /// </summary>
    internal sealed class DepositRecord
    {
        // Order: +X, +Y, +Z, -X, -Y, -Z.
        public readonly float[] Sides = new float[6];

        /// <summary>Stopwatch timestamp of the last update, for catching up on fade after a gap.</summary>
        public long LastTicks;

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
        /// Advances the record by <paramref name="seconds"/>.
        /// </summary>
        /// <param name="flowLocal">Particle velocity relative to the object, in the object's own frame, m/s.</param>
        /// <param name="intensity">Storm strength 0 to 1; 0 (or sheltered) means nothing arrives.</param>
        /// <param name="fallSpeed">Fall speed in still air. A side hit squarely at this speed fills in <paramref name="buildSeconds"/>.</param>
        public void Integrate(Vector3 flowLocal, float intensity, float fallSpeed, float seconds, float buildSeconds, float fadeSeconds)
        {
            if (seconds <= 0f)
                return;

            // What lands on a side per second is the part of the flow driving into it. Faster air
            // delivers more, up to a limit so a ship at speed does not coat itself instantly.
            float reference = Math.Max(fallSpeed, 1f);
            float loss = seconds / Math.Max(fadeSeconds, 0.1f);

            for (int i = 0; i < 6; i++)
            {
                float into = -Vector3.Dot(Normals[i], flowLocal) / reference;
                float gain = intensity > 0f && into > 0f
                    ? intensity * Math.Min(into, 3f) * seconds / Math.Max(buildSeconds, 0.1f)
                    : 0f;

                Sides[i] = MathHelper.Clamp(Sides[i] + gain - loss, 0f, 1f);
            }
        }

        /// <summary>Applies only the fade, for time that passed while the object was not being tracked.</summary>
        public void Fade(float seconds, float fadeSeconds)
        {
            Integrate(Vector3.Zero, 0f, 1f, seconds, 1f, fadeSeconds);
        }

        public void Set(float value)
        {
            for (int i = 0; i < 6; i++)
                Sides[i] = value;
        }
    }
}
