using System;
using VRageMath;

namespace WeatherSurfaces
{
    internal static partial class Sky
    {
        /// <summary>
        /// Rain made up by the checks of the ground record (GroundCheck.cs), in place of the weather's cloud's: what comes down at a
        /// place, 0 to 1, rain or snow. The ground record goes by it only when a check has said so (GroundRecord's NewCloud off).
        ///
        /// (It was the old cloud's rain, the sum of FallsAt done on a copy of the maps that were drawn. That cloud is no more, and
        /// what the weather's cloud lets fall is asked of CloudShowers and CloudAsk.)
        /// </summary>
        internal sealed class GroundFalls
        {
            /// <summary>What comes down at a place, in place of the weather's cloud's. Null in the game.</summary>
            internal static Func<Vector3, float> Pretend;

            /// <summary>False: there is nothing made up to go by.</summary>
            public bool Take(Resolved use) => Pretend != null;

            /// <summary>How hard it comes down on the ground in a direction from the planet's middle, 0 to 1, rain or snow.</summary>
            public float On(Vector3 way) => Pretend != null ? Pretend(way) : 0f;
        }
    }
}
