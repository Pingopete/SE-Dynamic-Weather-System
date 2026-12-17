using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// A STAND-IN, to be thrown away when the night's light is joined (branch night-light), which brings a MoonLight.cs of its own with the
    /// same four names: the strongest planet or moon over the horizon as a light, worked out once a frame. Here it stays at nothing, so
    /// that the shadows (MoonShadow.cs, its only reader) rest; the checks give it numbers.
    /// </summary>
    internal static class MoonLight
    {
        /// <summary>The way to it from the camera, length 1, along the axes of the world.</summary>
        public static Vector3 Direction = Vector3.Up;

        /// <summary>Half its width in the sky, radians.</summary>
        public static float HalfWidth = 0.02f;

        /// <summary>Its light on a surface square to it, past the air.</summary>
        public static Vector3 Colour = Vector3.Zero;

        /// <summary>How far it is the main light now, 0 to 1: 0 by day and in bright dusk, and with none over the horizon.</summary>
        public static float Share = 0f;
    }
}
