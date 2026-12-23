namespace WeatherSurfaces
{
    /// <summary>
    /// The thin marks on both sides of a weather slider's handle: where what comes out lands when the slider stands there, on the slider's own
    /// scale. Half of the outcomes lie between the inner pair, 95 in 100 between the outer. Only the sliders that move the middle of something
    /// which falls out unequally from one time or place to the next have them.
    ///
    /// The weather cannot be run for days to draw a menu, so the numbers were counted beforehand: over 40 to 60 hours of the weather model on the game's
    /// EarthLike at the slider's 0, 0.5, 1, 2 and 3 (what the model is given there stands first in a row: SettingCurve), each divided by the middle outcome at 1 (tools\marks-count.ps1; tools\marks-check.ps1 holds these
    /// tables against the model). A cell's life needs no counting: it is drawn evenly from 0.75 to 1.25 of the middle one (CellRule.Put).
    /// </summary>
    internal sealed class SliderMarks
    {
        // In each row: the slider's value, then the 2.5th, the 25th, the 75th and the 97.5th in a hundred.
        private readonly float[][] _rows;

        private SliderMarks(params float[][] rows) { _rows = rows; }

        private static float[] Row(float at, float outerLow, float innerLow, float innerHigh, float outerHigh) => new[] { at, outerLow, innerLow, innerHigh, outerHigh };

        /// <summary>How many lows there are on the planet at a time. (They share the warmth and the water they live on: half the chances leave two thirds of them, and twice the chances make a third more.)</summary>
        public static readonly SliderMarks LowsLikely = new SliderMarks(
            Row(0f, 0f, 0f, 0f, 0f),
            Row(0.5f, 0.41f, 0.59f, 0.71f, 0.94f),
            Row(1f, 0.65f, 0.88f, 1.12f, 1.41f),
            Row(1.41f, 0.88f, 1.06f, 1.41f, 1.65f),
            Row(2f, 0.88f, 1.18f, 1.41f, 1.65f));

        /// <summary>How wide one low gets.</summary>
        public static readonly SliderMarks LowsSize = new SliderMarks(
            Row(0f, 0f, 0f, 0f, 0f),
            Row(0.4f, 0.29f, 0.4f, 0.63f, 1.02f),
            Row(0.63f, 0.34f, 0.53f, 0.87f, 1.52f),
            Row(1f, 0.53f, 0.79f, 1.28f, 2.01f),
            Row(1.48f, 0.79f, 1.11f, 1.93f, 3.11f),
            Row(2.2f, 0.92f, 1.74f, 2.81f, 5.96f));

        /// <summary>How hard one low blows at its strongest.</summary>
        public static readonly SliderMarks LowsStrength = new SliderMarks(
            Row(0f, 0f, 0f, 0f, 0f),
            Row(0.35f, 0.09f, 0.27f, 0.52f, 0.86f),
            Row(0.59f, 0.13f, 0.42f, 0.81f, 1.42f),
            Row(1f, 0.27f, 0.67f, 1.31f, 2.25f),
            Row(1.48f, 0.33f, 1.02f, 1.98f, 3.18f),
            Row(2.2f, 0.62f, 1.44f, 3.31f, 5.47f));

        /// <summary>How hard it blows at a place, over all places and hours.</summary>
        public static readonly SliderMarks Wind = new SliderMarks(
            Row(0f, 0f, 0f, 0f, 0f),
            Row(0.3f, 0.04f, 0.2f, 0.43f, 0.93f),
            Row(0.55f, 0.08f, 0.36f, 0.8f, 1.76f),
            Row(1f, 0.13f, 0.6f, 1.38f, 2.84f),
            Row(1.34f, 0.17f, 0.8f, 1.85f, 3.7f),
            Row(1.8f, 0.24f, 1.06f, 2.48f, 5.17f));

        /// <summary>How long one cloud lives: as likely anything between three quarters of the middle life and five quarters.</summary>
        public static readonly SliderMarks CellLife = new SliderMarks(
            Row(0f, 0f, 0f, 0f, 0f),
            Row(1f, 0.7625f, 0.875f, 1.125f, 1.2375f),
            Row(4f, 3.05f, 3.5f, 4.5f, 4.95f));

        /// <summary>The same for a slider that works by a curve (SettingCurve): the tables are of what the model is given, and the marks stand where the slider would have to stand for each outcome.</summary>
        public bool OnSlider(float value, SettingCurve curve, out float outerLow, out float innerLow, out float innerHigh, out float outerHigh)
        {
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
