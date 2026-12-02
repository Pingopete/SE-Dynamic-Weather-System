using System;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The inputs that drive the layer: how hard it is coming down, what it is, and the air it
    /// travels in. Set from the Ctrl+W menu and chat commands; the "auto" switches hand a value
    /// over to the game's weather (for now only loosely; a fuller weather model comes later).
    ///
    /// Everything that collects material works from one vector, the flow: the velocity of the
    /// particles as seen from the surface.
    ///     flow = wind velocity + fall velocity - the object's own velocity
    /// </summary>
    internal static class WeatherState
    {
        public const int TypeSnow = 0;
        public const int TypeDust = 1;
        public const int TypeRain = 2;

        // ---- set by hand ---------------------------------------------------------------------------------------

        /// <summary>Storm strength, 0 to 1. 0 means nothing new arrives and what is there fades.</summary>
        public static float Intensity;

        public static int Type = TypeSnow;

        /// <summary>When true the wind direction comes from the game's weather; otherwise from <see cref="WindAngle"/>.</summary>
        public static bool WindDirectionAuto;

        /// <summary>Heading the wind blows towards, in degrees around the up axis, 0 to 360.</summary>
        public static float WindAngle;

        /// <summary>When true the wind speed comes from the game's weather; otherwise from <see cref="WindSpeed"/>.</summary>
        public static bool WindSpeedAuto;

        /// <summary>Wind speed in m/s when set by hand.</summary>
        public static float WindSpeed = 6f;

        /// <summary>How fast the particles fall in still air, m/s. Roughly 1.5 for snow, 8 for rain, under 1 for dust.</summary>
        public static float FallSpeed = 1.5f;

        /// <summary>
        /// When true the fall speed is worked out: the material's usual terminal speed on Earth, scaled for
        /// this planet's gravity and air (see <see cref="AutoFallSpeed"/>). Otherwise <see cref="FallSpeed"/> is used.
        /// </summary>
        public static bool FallSpeedAuto;

        /// <summary>Seconds for a surface facing straight into a full-strength fall to become fully covered.</summary>
        public static float BuildSeconds = 30f;

        /// <summary>Seconds for a fully covered surface to clear once nothing new arrives.</summary>
        public static float FadeSeconds = 120f;

        /// <summary>Amount of loose speckle on sides that are not collecting, 0 to 1.</summary>
        public static float Scatter = 0.3f;

        /// <summary>How far in front of a surface the sealed-room test looks, in grid cells.</summary>
        public static float Probe = 0.6f;

        /// <summary>Keep surfaces inside sealed rooms clear.</summary>
        public static bool ShelterEnabled = true;

        /// <summary>Draw the layer on planet and asteroid terrain as well.</summary>
        public static bool TerrainEnabled = true;

        /// <summary>Paint the sealed-room test result instead of the layer: red sealed, green open, blue outside any mapped grid.</summary>
        public static bool DebugView;

        // ---- worked out each update ----------------------------------------------------------------------------

        /// <summary>World "up" at the camera (against natural gravity).</summary>
        public static Vector3 Up = Vector3.Up;

        /// <summary>Two horizontal world directions that with <see cref="Up"/> make the frame wind headings are measured in.</summary>
        public static Vector3 North = Vector3.Forward;
        public static Vector3 East = Vector3.Right;

        /// <summary>Heading in use right now (hand-set or auto), degrees.</summary>
        public static float WindAngleNow;

        /// <summary>Wind speed in use right now (hand-set or auto), m/s.</summary>
        public static float WindSpeedNow;

        /// <summary>Unit world direction the wind blows towards.</summary>
        public static Vector3 WindDirection = Vector3.Forward;

        /// <summary>Fall speed in use right now (hand-set or auto), m/s.</summary>
        public static float FallSpeedNow = 1.5f;

        /// <summary>Natural gravity at the camera, in g. 0 in open space.</summary>
        public static float Gravity = 1f;

        /// <summary>Air density at the camera relative to a full atmosphere. 0 where there is no air.</summary>
        public static float AirDensity = 1f;

        /// <summary>Flow seen by anything standing still: wind plus fall, m/s.</summary>
        public static Vector3 GroundFlow = Vector3.Down;

        private static int _tick;

        public static void UpdateFromGame()
        {
            if (++_tick % 6 != 0)
                return;

            var camera = MySector.MainCamera;
            if (camera == null || MySession.Static == null)
                return;

            Vector3D position = camera.Position;
            Vector3 gravity = MyGravityProviderSystem.CalculateNaturalGravityInPoint(position);
            if (gravity.LengthSquared() > 1e-6f)
                Up = -Vector3.Normalize(gravity);

            Gravity = gravity.Length() / 9.81f;
            AirDensity = ReadAirDensity(position);
            FallSpeedNow = FallSpeedAuto ? AutoFallSpeed(Type, Gravity, AirDensity) : Math.Max(0f, FallSpeed);

            UpdateFrame();

            float angle = WindAngle;
            float speed = WindSpeed;
            if (WindDirectionAuto || WindSpeedAuto)
                ReadGameWeather(position, ref angle, ref speed);

            WindAngleNow = angle;
            WindSpeedNow = Math.Max(0f, speed);
            WindDirection = DirectionFromAngle(angle);
            GroundFlow = WindDirection * WindSpeedNow - Up * FallSpeedNow;
        }

        /// <summary>
        /// How fast a material falls once it has stopped speeding up. Terminal speed goes with the square
        /// root of gravity over air density, so the Earth figure is scaled by that. Thin air lets things fall
        /// faster; the density is held within sensible bounds so a wisp of atmosphere does not give silly numbers.
        /// Earth figures: a snowflake about 1.5 m/s, wind-blown dust about 0.5 m/s, a raindrop about 7 m/s.
        /// </summary>
        public static float AutoFallSpeed(int type, float gravity, float airDensity)
        {
            if (gravity <= 0.01f)
                return 0f; // nothing falls without gravity

            float earth = type == TypeRain ? 7f : type == TypeDust ? 0.5f : 1.5f;
            float density = MathHelper.Clamp(airDensity, 0.25f, 2f);
            return earth * (float)Math.Sqrt(gravity / density);
        }

        private static float ReadAirDensity(Vector3D position)
        {
            try
            {
                MyPlanet planet = MyGamePruningStructure.GetClosestPlanet(position);
                return planet != null && planet.HasAtmosphere ? planet.GetAirDensity(position) : 0f;
            }
            catch
            {
                return 1f;
            }
        }

        /// <summary>Sets the hand heading so the wind blows the way the camera is looking.</summary>
        public static bool SetWindFromCamera()
        {
            var camera = MySector.MainCamera;
            if (camera == null)
                return false;

            Vector3 forward = camera.ForwardVector;
            WindAngle = AngleFromDirection(forward);
            WindDirectionAuto = false;
            return true;
        }

        public static Vector3 DirectionFromAngle(float degrees)
        {
            float radians = MathHelper.ToRadians(degrees);
            return Vector3.Normalize(North * (float)Math.Cos(radians) + East * (float)Math.Sin(radians));
        }

        public static float AngleFromDirection(Vector3 direction)
        {
            float degrees = MathHelper.ToDegrees((float)Math.Atan2(Vector3.Dot(direction, East), Vector3.Dot(direction, North)));
            return degrees < 0f ? degrees + 360f : degrees;
        }

        // A fixed world axis flattened onto the horizon stands in for north. It only has to stay
        // put, so that a heading means the same thing from one moment to the next.
        private static void UpdateFrame()
        {
            Vector3 reference = Math.Abs(Vector3.Dot(Up, Vector3.Up)) < 0.95f ? Vector3.Up : Vector3.Right;
            Vector3 north = reference - Up * Vector3.Dot(reference, Up);
            North = Vector3.Normalize(north);
            East = Vector3.Normalize(Vector3.Cross(Up, North));
        }

        // Interim "auto": the direction a storm is travelling stands in for the wind direction, and its
        // strength sets the speed. Outside any weather the hand-set heading is kept and the air is a light breeze.
        private static void ReadGameWeather(Vector3D position, ref float angle, ref float speed)
        {
            try
            {
                var weather = MySession.Static.GetComponent<MySectorWeatherComponent>();
                if (weather == null)
                    return;

                float autoSpeed = 3f * weather.GetWindMultiplier(position);
                if (weather.GetWeather(position, out MyObjectBuilder_WeatherEffect effect) && effect != null)
                {
                    autoSpeed += 12f * weather.GetWeatherIntensity(position);

                    Vector3 travel = (Vector3)effect.Velocity;
                    travel -= Up * Vector3.Dot(travel, Up);
                    if (WindDirectionAuto && travel.LengthSquared() > 1e-4f)
                        angle = AngleFromDirection(Vector3.Normalize(travel));
                }

                if (WindSpeedAuto)
                    speed = autoSpeed;
            }
            catch
            {
                // Weather data not ready (world still loading): keep the hand-set values.
            }
        }
    }
}
