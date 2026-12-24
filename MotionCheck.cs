using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    // How the clouds in the sky move and change at the clock's ordinary speed (tools\motion-check.ps1): the intervals made one after another as the game has them (CloudInterval.MakeFollowing), every cell in them followed
    // from interval to interval, against the wind it stands in. Test code: nothing in the game asks for it.
    internal sealed partial class WeatherMap
    {
        /// <summary>`asked` (name=value with ; between): seed, minutes, size, life, gap (seconds between two intervals). A line for each size of cell.</summary>
        public static string Motion(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            TurnBack();
            WeatherState.SkySpeed = 1f;
            Resolved.Fresh();
            Conditions.Clear();
            var time = new MadeUpTime();
            WeatherMap map = Unbegun(time);
            map._seed = time.Seed = ulong.Parse(plan.Word("seed", "5638544561464412840"), c);
            _now = map;
            if (!map.Prepared(_generation)) return "no weather";
            map.Passes(20);
            Vector3 foot = TestStormiest();
            double gap = plan.Number("gap", 6f), length = 10.0, minutes = plan.Number("minutes", 30f);
            CellRule rule;
            using (ConditionsView view = TestView())
                rule = new CellRule(view.LowGround, view.Depth, (uint)(view.Seed ^ (view.Seed >> 32)), Resolved.Now.WxCellSize, Resolved.Now.WxCellLife).Raining(1f, 1f);
            float[] reach = { 12000f, 30000f, 60000f };
            var from = new CellField(); var to = new CellField();
            CloudInterval was = null;
            var off = new List<float>[3]; var grows = new List<float>[3]; var climbs = new List<float>[3]; var away = new List<float>[3]; var jumps = new List<float>[3];
            for (int k = 0; k < 3; k++) { off[k] = new List<float>(); grows[k] = new List<float>(); climbs[k] = new List<float>(); away[k] = new List<float>(); jumps[k] = new List<float>(); }
            double made = 0; int makes = 0; var ours = new double[3, 3]; var rules = new double[3, 3];
            for (double at = 0; at < minutes * 60.0; at += gap)
            {
                // (What is shown runs behind the model, so the later end is known.)
                using (ConditionsView view = TestView()) from.Make(view, view.Clock);
                map.Passes(length);
                using (ConditionsView view = TestView()) to.Make(view, from.Clock + length);
                map.Passes(gap - length > 0 ? gap - length : 0);
                var one = new CloudInterval();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                one.MakeFollowing(rule, from, to, foot, reach, 500f, was);
                made += watch.Elapsed.TotalMilliseconds; makes++;
                var plain = new CellSet(); rule.Find(to, foot, reach, plain);
                for (int k = 0; k < 3; k++)
                    for (int n = 0; n < one.B.Count[k]; n++)
                    {
                        // (How much there is of it, against what the rule has at the same moment: what keeps a cloud from changing at once must not make more of them, or fewer.)
                        ref Cell now = ref one.B.Cells[k][n]; ref Cell bare = ref plain.Cells[k][n];
                        ours[k, 0] += now.Radius * (double)now.Radius; ours[k, 1] += now.Spread * (double)now.Spread; ours[k, 2] += now.Rain * (double)now.Radius * now.Radius;
                        rules[k, 0] += bare.Radius * (double)bare.Radius; rules[k, 1] += bare.Spread * (double)bare.Spread; rules[k, 2] += bare.Rain * (double)bare.Radius * bare.Radius;
                    }
                for (int k = 0; k < 3; k++)
                    for (int n = 0; n < one.A.Count[k]; n++)
                    {
                        ref Cell a = ref one.A.Cells[k][n]; ref Cell b = ref one.B.Cells[k][n];
                        if (a.Round != b.Round || Math.Max(a.Radius, b.Radius) < 150f || (a.Way - foot).Length() * rule.Radius > 0.55f * reach[k]) continue;
                        float s = (float)(one.To - one.From);
                        off[k].Add(((b.Way - a.Way) * (rule.Radius / s) - from.Transport(a.Way, k)).Length());
                        grows[k].Add(Math.Abs(b.Radius - a.Radius) / s);
                        climbs[k].Add(Math.Abs(b.Height - a.Height) / s);
                        if (plain.Cells[k][n].Patch == b.Patch) away[k].Add((plain.Cells[k][n].Way - b.Way).Length() * rule.Radius);
                        if (was != null && n < was.A.Count[k] && was.A.Cells[k][n].Patch == a.Patch && was.B.Cells[k][n].Round == a.Round && was.A.Cells[k][n].Round == a.Round)
                            jumps[k].Add((was.At(k, n, one.From).Way - a.Way).Length() * rule.Radius);
                    }
                was = one;
            }

            string[] sizes = { "small", "medium", "large" };
            var said = new StringBuilder();
            string Of(List<float> v) { if (v.Count == 0) return "-"; float[] s = v.ToArray(); Array.Sort(s); return string.Join(" ", new[] { 0.5, 0.95, 0.99, 1.0 }.Select(p => s[(int)(p * (s.Length - 1))].ToString("0.0", c))); }
            for (int k = 2; k >= 0; k--)
                said.Append("  " + sizes[k] + ": " + off[k].Count + " seen; off its wind, m/s " + Of(off[k]) + "; widens or narrows, m/s " + Of(grows[k]) + "; climbs or sinks, m/s " + Of(climbs[k]) + "; from the rule's own place, m " + Of(away[k]) + "; jump between two intervals, m " + Of(jumps[k]) + "; of what the rule has: towers " + (100 * ours[k, 0] / Math.Max(rules[k, 0], 1)).ToString("0", c) + " %, sheets " + (100 * ours[k, 1] / Math.Max(rules[k, 1], 1)).ToString("0", c) + " %, rain " + (100 * ours[k, 2] / Math.Max(rules[k, 2], 1)).ToString("0", c) + " %\n");
            return said.Append("  ms an interval " + (made / makes).ToString("0.0", c) + "\n").ToString();
        }
    }
}
