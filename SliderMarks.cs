namespace WeatherSurfaces
{
    /// <summary>
    /// The thin marks on both sides of a weather slider's handle: where what comes out lands when the slider stands there, on the slider's own
    /// scale. Half of the outcomes lie between the inner pair, 95 in 100 between the outer. Only the sliders that move the middle of something
    /// which falls out unequally from one time or place to the next have them.
    ///
    /// The weather cannot be run for days to draw a menu, so the numbers were counted beforehand: over 100 to 200 hours of the weather model on the game's
    /// EarthLike at each of the values in a table, each divided by the middle outcome at 1 (tools\marks-count.ps1; tools\marks-check.ps1 holds these
    /// tables against the model). A cell's life needs no counting: it is drawn evenly from 0.75 to 1.25 of the middle one (CellRule.Put).
    /// </summary>
    internal sealed class SliderMarks
    {
        // In each row: the slider's value, then the 2.5th, the 25th, the 75th and the 97.5th in a hundred.
        private readonly float[][] _rows;

        private SliderMarks(params float[][] rows) { _rows = rows; }

        private static float[] Row(float at, float outerLow, float innerLow, float innerHigh, float outerHigh) => new[] { at, outerLow, innerLow, innerHigh, outerHigh };

        /// <summary>How many lows there are on the planet at a time. (Past 2 there are no more: no room.)</summary>
        public static readonly SliderMarks LowsLikely = new SliderMarks(
            Row(0f, 0f, 0f, 0f, 0f),
            Row(0.25f, 0.08f, 0.20f, 0.28f, 0.36f),
            Row(0.5f, 0.28f, 0.44f, 0.56f, 0.72f),
            Row(1f, 0.72f, 0.88f, 1.12f, 1.28f),
            Row(1.5f, 1.32f, 1.48f, 1.68f, 1.80f),
            Row(2f, 1.72f, 1.88f, 2.08f, 2.28f),
            Row(2.5f, 1.72f, 1.92f, 2.16f, 2.36f),
            Row(3f, 1.72f, 1.92f, 2.16f, 2.36f));

        /// <summary>How wide one low gets.</summary>
        public static readonly SliderMarks LowsSize = new SliderMarks(
            Row(0f, 0f, 0f, 0f, 0f),
            Row(0.25f, 0.09f, 0.14f, 0.25f, 0.70f),
            Row(0.5f, 0.19f, 0.39f, 0.82f, 1.23f),
            Row(1f, 0.43f, 0.77f, 1.31f, 2.17f),
            Row(1.5f, 0.62f, 1.03f, 1.85f, 3.05f),
            Row(2f, 0.79f, 1.32f, 2.41f, 4.02f),
            Row(3f, 1.13f, 1.82f, 3.52f, 6.46f));

        /// <summary>How hard one low blows at its strongest.</summary>
        public static readonly SliderMarks LowsStrength = new SliderMarks(
            Row(0f, 0f, 0f, 0f, 0f),
            Row(0.25f, 0.09f, 0.17f, 0.34f, 0.57f),
            Row(0.5f, 0.19f, 0.36f, 0.67f, 1.14f),
            Row(1f, 0.41f, 0.74f, 1.34f, 2.23f),
            Row(1.5f, 0.60f, 1.10f, 2.07f, 3.62f),
            Row(2f, 0.79f, 1.50f, 2.85f, 4.86f),
            Row(3f, 1.25f, 2.31f, 4.41f, 7.84f));

        /// <summary>How hard it blows at a place, over all places and hours.</summary>
        public static readonly SliderMarks Wind = new SliderMarks(
            Row(0f, 0f, 0f, 0f, 0f),
            Row(0.25f, 0.03f, 0.16f, 0.33f, 0.60f),
            Row(0.5f, 0.06f, 0.31f, 0.65f, 1.19f),
            Row(1f, 0.12f, 0.62f, 1.28f, 2.27f),
            Row(1.5f, 0.20f, 0.94f, 1.91f, 3.26f),
            Row(2f, 0.29f, 1.25f, 2.53f, 4.19f),
            Row(3f, 0.49f, 1.99f, 3.83f, 6.27f));

        /// <summary>How long one cloud lives: as likely anything between three quarters of the middle life and five quarters.</summary>
        public static readonly SliderMarks CellLife = new SliderMarks(
            Row(0f, 0f, 0f, 0f, 0f),
            Row(1f, 0.7625f, 0.875f, 1.125f, 1.2375f),
            Row(4f, 3.05f, 3.5f, 4.5f, 4.95f));

        /// <summary>The same for a slider that works by a curve under the new weather (SettingCurve): the tables are of what the model is given, and the marks stand where the slider would have to stand for each outcome.</summary>
        public bool OnSlider(float value, SettingCurve curve, out float outerLow, out float innerLow, out float innerHigh, out float outerHigh)
        {
            if (!WeatherState.ModelNew)
                curve = null;
            bool any = At(curve == null ? value : curve.Used(value), out outerLow, out innerLow, out innerHigh, out outerHigh);
            if (curve == null)
                return any;
            outerLow = curve.Back(outerLow);
            innerLow = curve.Back(innerLow);
            innerHigh = curve.Back(innerHigh);
            outerHigh = curve.Back(outerHigh);
            return any;
        }

        /// <summary>
        /// Where the four marks stand with the slider at <paramref name="value"/>, on its own scale: the outer and the inner one under the middle, then
        /// the inner and the outer one over it. They are straight between two rows of the table, and may lie past an end of the scale: whoever draws
        /// them holds them there. False where there is nothing to mark.
        /// </summary>
        public bool At(float value, out float outerLow, out float innerLow, out float innerHigh, out float outerHigh)
        {
            int n = 1;
            while (n < _rows.Length - 1 && value > _rows[n][0])
                n++;
            float[] a = _rows[n - 1], b = _rows[n];
            float by = System.Math.Max(0f, System.Math.Min(1f, (value - a[0]) / (b[0] - a[0])));
            outerLow = a[1] + (b[1] - a[1]) * by;
            innerLow = a[2] + (b[2] - a[2]) * by;
            innerHigh = a[3] + (b[3] - a[3]) * by;
            outerHigh = a[4] + (b[4] - a[4]) * by;
            return value > 0.001f;
        }
    }
}
