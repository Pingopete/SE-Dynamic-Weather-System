namespace WeatherSurfaces
{
    /// <summary>
    /// Few storms. The air of a hot, wet country is such for hours that every strong cell in it could go through its lid and flash; and on a planet a hundredth as wide as the Earth each of them is heard over a
    /// hundredth part of it, so that there it thundered in one hour of six. As in life few of them do: which ones goes by each cell's own draw, and how many by the owner's Thunderstorms. The others stop a little over
    /// the lid, as heaps, some of them with a shower. So more or fewer storms leaves where they stand, at what hour, their shape and all the other cloud as they are.
    /// (The count of what falls and flashes, CellOdds in WeatherKinds.cs, and the model's own share of thunder, AirModel.Step.cs and AirModel.Wide.cs, go by the same.)
    /// </summary>
    internal sealed partial class CellRule
    {
        /// <summary>Of the cells that could become a storm, how many do, 0 to 1.</summary>
        public float Storms { get; private set; } = StormsOf(1f);

        /// <summary>The same rule with more or fewer storms: a new one, as with Raining.</summary>
        public CellRule Storming(float storms)
        {
            var other = (CellRule)MemberwiseClone();
            other.Storms = storms;
            return other;
        }

        /// <summary>What the owner's Thunderstorms comes to: none at 0, StormsFew at 1, all of them at 3.</summary>
        internal static float StormsOf(float control)
        {
            // (A made-up scene of the checks says for itself where storms stand, and every cell of it that can be one is.)
            if (Sky.TestScene > 0.5f)
                return 1f;
            return Sat(control < 1f ? AirRules.StormsFew * control : AirRules.StormsFew + (1f - AirRules.StormsFew) * 0.5f * (control - 1f));
        }

        internal static float StormsNow => StormsOf(Resolved.Now.ModelInstability);

        // Whether the cell of a draw is one of them: 1 or 0, and between those only while the control is being moved past it.
        private float Storm(uint draw) => Sat((1.04f * Storms - Unit(draw, 23u)) * 25f);

        /// <summary>How unstable the air over the lid is to a cell that is one of them (1), or is not (0).</summary>
        internal static float Goes(float unstable, float storm) => unstable * Mixed(AirRules.StormsElse, 1f, storm);

        /// <summary>How much of its lightning a storm has by its age: all of it while air goes up in it, and none once its own rain has choked that. The rain goes on, and the anvil after it.</summary>
        internal static float Flashes(float age) => 1f - Ease(AirRules.FlashFrom, AirRules.FlashTo, age);
    }
}
