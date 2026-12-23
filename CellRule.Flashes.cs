namespace WeatherSurfaces
{
    internal sealed partial class CellRule
    {
        /// <summary>How much of its lightning a storm of the new weather has by its age: all of it while air goes up in it, and none once its own rain has choked that. The rain goes on, and the anvil after it.</summary>
        internal static float Flashes(float age) => 1f - Ease(AirRules.FlashFrom, AirRules.FlashTo, age);
    }
}
