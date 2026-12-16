using Sandbox.Graphics.GUI;
using VRage.Utils;
using VRageMath;

namespace WeatherSurfaces
{
    // The rows that only one of the two weathers has. Which they are is said in the settings table and nowhere else (OldOnly and
    // NewOnly, SettingsTable.cs): whatever adds a row to a page asks here first whether it is to be left out, and Update has the
    // page laid out afresh when the weather is switched. What is left out is the row: its setting stays what it is.
    internal sealed partial class WsMenu
    {
        private bool _builtNew;     // the page was laid out for the new weather

        // A heading, and whether rows have been left out under it. One that has nothing left under it goes as well.
        private struct Heading
        {
            public float Y;             // where the page stood before it
            public int From, To;        // its own controls in the page
            public bool Short;
        }

        private Heading _section, _subtitle;

        private bool LeftOut(MenuRow row, string label, float min = 0f, float max = 0f)
        {
            if (!Settings.LeftOut((MenuPage)_group, row, label, min, max))
                return false;
            _section.Short = _subtitle.Short = true;
            return true;
        }

        private void BeginSection(ref float y)
        {
            EndHeadings(ref y);
            _section = new Heading { Y = y, From = _target.Count };
        }

        private void BeginSubtitle(ref float y)
        {
            End(ref _subtitle, ref y);
            _subtitle = new Heading { Y = y, From = _target.Count };
        }

        // Before the next heading, and at the foot of the page.
        private void EndHeadings(ref float y)
        {
            End(ref _subtitle, ref y);
            End(ref _section, ref y);
        }

        private void End(ref Heading heading, ref float y)
        {
            if (heading.Short && heading.To > heading.From && _target.Count == heading.To)
            {
                for (int n = heading.To - 1; n >= heading.From; n--)
                    _target.Remove(_target[n]);
                y = heading.Y;
            }

            heading = default(Heading);
        }

        // The foot of the weather page. (The new model's own lines are longer than the page is wide.)
        private static string WeatherFigures(string legend)
        {
            if (!NewWeather.Wanted)
                return WeatherWords.Line() + "\n" + legend + WeatherMap.Status;
            string[] lines = WeatherMap.Status.Split('\n');
            for (int n = 0; n < lines.Length; n++)
                lines[n] = WeatherWords.Wrapped(lines[n], WeatherNow.Wide);
            return legend + string.Join("\n", lines);
        }

        // What the new weather is doing now, under its switch (WeatherNow.cs), with room for as many lines as it can come to.
        private void AddWeatherNow(ref float y)
        {
            if (!NewWeather.Wanted)
                return;
            MyGuiControlLabel now = Label(string.Empty, new Vector2(Left, y - 0.009f), 0.48f, "White");
            now.OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
            Add(now);
            _readouts.Add(new ReadoutBinding(now, WeatherNow.Text));
            y += WeatherNow.Lines * 0.0129f + 0.004f;
        }
    }
}
