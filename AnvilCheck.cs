using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Whether an anvil hangs on its tower. A weather that satellite.ps1 has kept goes on for some time, and every storm of the planet is followed through it, by the very rule and the very domes that the game's
    /// drawing is given: how high its tower stands and where its crown is, and where the underside of its anvil is over it. And the same storm drawn at chosen moments. Test code (satellite.ps1 -Anvils).
    /// </summary>
    internal sealed partial class WeatherMap
    {
        // One look at one storm.
        private struct AnvilLook
        {
            public double Clock;
            public Vector3 Way;
            public float Age, Life, Base, Tower, Crown, Top, Under, Aside, Amount, Radius, Old, Core, Wide, Stretch, Room, Lid, Ragged, Charge, Rain, Tall;
            public bool Left;           // it is what the patch's last storm left

            public float Gap => Under - Crown;      // metres of clear air between the highest cloud of the tower and the anvil's underside over it (under 0: they run into each other)
        }

        private static WeatherMap SatOpen(string file, out string why)
        {
            byte[] state;
            using (var from = File.OpenRead(file))
            using (var packed = new GZipStream(from, CompressionMode.Decompress))
            using (var whole = new MemoryStream())
            {
                packed.CopyTo(whole);
                state = whole.ToArray();
            }

            WeatherMap map = Unpack(state, out why);
            if (map == null)
                return null;
            _now = map;
            map._air.Threads = QuickThreads;
            map.Ready();
            map.SatAsItIs();
            return map;
        }

        private void SatAsItIs()
        {
            _clock = _air.Clock;
            _toldClock = double.NaN;
            _started = false;
        }

        private static AnvilLook LookAt(CellRule rule, ref Cell cell, in Condition at, bool left, Dome[] domes, double clock)
        {
            AnvilShape cap = left ? cell.LeftAnvil : rule.DrawAnvil(ref cell);
            var one = new AnvilLook
            {
                Clock = clock, Way = cell.Way, Age = left ? cell.Age + 1f : cell.Age, Life = (float)(cell.Ends - cell.Born), Base = cell.Base, Tower = cell.Radius < 9f ? 0f : cell.Height, Tall = cell.Height, Top = cap.Top - cell.Base, Amount = cap.Amount, Radius = cap.Radius,
                Old = cap.Old, Core = left ? 0f : cap.Core, Wide = cell.Radius, Stretch = cap.Stretch, Room = at.Top - at.Base, Lid = at.Lid - at.Base, Ragged = cell.Ragged, Charge = cell.Charge, Rain = cell.Rain, Left = left,
            };
            // Where the tower's crown is, and how high its highest lump stands under the anvil. (Everything of the tower that lies within the anvil's own width; the drawing takes the same domes.)
            Vector3 crown = cell.Way;
            if (cell.Radius >= 9f)
            {
                int many = rule.Domes(ref cell, 1f, 60f, domes);
                for (int n = 0; n < many; n++)
                {
                    if (domes[n].Radius <= 0f)
                        continue;
                    if (domes[n].Height > one.Crown)
                    {
                        one.Crown = domes[n].Height;
                        crown = domes[n].Ball > 0.5f ? domes[n].At + cell.Lean * ((domes[n].Height - domes[n].Radius) / rule.Radius) : domes[n].At + cell.Lean * (domes[n].Height / rule.Radius);
                    }
                }
            }

            // (The anvil's underside in the place of the crown: PSAnvils in CloudMaps.hlsl.)
            Vector3 off = (Vector3.Normalize(crown) - cap.Way) * rule.Radius;
            one.Aside = off.Length();
            one.Under = one.Top - rule.AnvilDeep(ref cap, off);
            return one;
        }

        /// <summary>
        /// `asked` (name=value with ; between): state (a file of a run), minutes (how long it goes on), into (a file for the looks one by one, may be left out). Told: every storm that had an anvil, by its age, and all of them together.
        /// </summary>
        public static string AnvilTell(string asked)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var plan = new Planned(asked);
            Resolved.Fresh();
            MadeUpNew();
            WeatherMap map = SatOpen(plan.Word("state"), out string why);
            if (map == null)
                return "failed: " + why;
            AirModel air = map._air;
            int steps = Math.Max((int)Math.Round(plan.Number("minutes", 60f) * 60.0 / air.Dt), 1);
            var field = new CellField();
            var sets = new[] { new CellSet(), new CellSet() };
            var storms = new Dictionary<long, List<AnvilLook>>();
            var domes = new Dome[CellRule.DomesMost];
            CellRule rule = null;
            for (int n = 0; n <= steps; n++)
            {
                if (n > 0)
                    map.Followed(1, 1);
                using (ConditionsView view = map.SatTold())
                {
                    if (rule == null)
                        rule = SatRule(view);
                    field.Make(view, air.Clock);
                    CellSet now = sets[n & 1];
                    rule.FindForInterval(field, Vector3.Up, new[] { 1e-3f, 1e-3f, 1e6f }, now, null, n == 0 ? null : sets[1 - (n & 1)]);
                    for (int k = 0; k < now.Count[2]; k++)
                    {
                        Cell cell = now.Cells[2][k];
                        for (int left = 0; left < 2; left++)
                        {
                            if ((left == 0 ? cell.OwnAnvil : cell.LeftAnvil).Amount <= 0.02f)
                                continue;
                            field.At(cell.Way, out Condition at, out _, out _);
                            long key = ((long)cell.Patch << 28) ^ ((cell.Round - left) & 0xFFFFFFF);
                            if (!storms.TryGetValue(key, out List<AnvilLook> looks))
                                storms[key] = looks = new List<AnvilLook>();
                            looks.Add(LookAt(rule, ref cell, at, left == 1, domes, air.Clock));
                        }
                    }
                }
            }

            var each = new StringBuilder("storm\tlat\tlon\tminute\tage\tlife min\troom\tlid\ttower\tcrown\tanvil top\tunderside\tgap\taside\ttower half width\tanvil half width\tamount\told\tcore\tstretch\tragged\tcharge\train\tleft\n");
            foreach (KeyValuePair<long, List<AnvilLook>> storm in storms)
                foreach (AnvilLook o in storm.Value)
                    each.AppendFormat(c, "{0}.{1}\t{2:0.00}\t{3:0.00}\t{4:0.0}\t{5:0.000}\t{6:0}\t{7:0}\t{8:0}\t{9:0}\t{10:0}\t{11:0}\t{12:0}\t{13:0}\t{14:0}\t{15:0}\t{16:0}\t{17:0.00}\t{18:0.00}\t{19:0}\t{20:0.0}\t{21:0.00}\t{22:0.00}\t{23:0.00}\t{24}\n",
                        storm.Key >> 28, storm.Key & 0xFFFFFFF, MathHelper.ToDegrees((float)Math.Asin(MathHelper.Clamp(o.Way.Y, -1f, 1f))), MathHelper.ToDegrees((float)Math.Atan2(o.Way.Z, o.Way.X)), (o.Clock - air.Clock) / 60.0 + steps * air.Dt / 60.0,
                        o.Age, o.Life / 60f, o.Room, o.Lid, o.Tower, o.Crown, o.Top, o.Under, o.Gap, o.Aside, o.Wide, o.Radius, o.Amount, o.Old, o.Core, o.Stretch, o.Ragged, o.Charge, o.Rain, o.Left ? 1 : 0);
            string into = plan.Word("into");
            if (into.Length > 0)
                File.WriteAllText(into, each.ToString());

            var text = new StringBuilder();
            AnvilLook[] all = storms.Values.SelectMany(s => s).Where(o => o.Amount > 0.15f).ToArray();
            text.AppendFormat(c, "{0} storms with an anvil, {1} looks, the weather's depth {2:0} m, a look every {3:0} s\n", storms.Values.Count(s => s.Any(o => o.Amount > 0.15f)), all.Length, rule.Depth, air.Dt);
            text.Append("   age      looks  tower m  crown m  underside  gap: middle  1 in 10 over  | more than 60 m clear %  | crown aside m  of anvil's half width | amount   old\n");
            float[] ages = { 0f, 0.3f, 0.4f, 0.5f, 0.6f, 0.65f, 0.7f, 0.75f, 0.8f, 0.85f, 0.9f, 0.95f, 1f, 1.1f, 1.5f };
            float Middle(IEnumerable<float> of, float part) { float[] sorted = of.OrderBy(v => v).ToArray(); return sorted.Length == 0 ? float.NaN : sorted[(int)(part * (sorted.Length - 1))]; }
            void Row(string name, AnvilLook[] of)
            {
                if (of.Length == 0)
                    return;
                text.AppendFormat(c, "{0,-11}{1,5} {2,8:0} {3,8:0} {4,9:0} {5,12:0} {6,12:0} {7,20:0} {8,20:0} {9,17:0.00} {10,12:0.00} {11,8:0.00}\n", name, of.Length, Middle(of.Select(o => o.Tower), 0.5f), Middle(of.Select(o => o.Crown), 0.5f), Middle(of.Select(o => o.Under), 0.5f),
                    Middle(of.Select(o => o.Gap), 0.5f), Middle(of.Select(o => o.Gap), 0.9f), 100f * of.Count(o => o.Gap > 60f) / of.Length, Middle(of.Select(o => o.Aside), 0.5f), Middle(of.Select(o => o.Aside / Math.Max(o.Radius, 1f)), 0.5f), of.Average(o => o.Amount), of.Average(o => o.Old));
            }

            for (int n = 0; n + 1 < ages.Length; n++)
                Row(string.Format(c, "{0:0.00}-{1:0.00}", ages[n], ages[n + 1]), all.Where(o => o.Age >= ages[n] && o.Age < ages[n + 1]).ToArray());
            Row("all under 1", all.Where(o => o.Age < 1f).ToArray());
            // (What the eye takes for a storm: a tower that still stands, half as wide or more as it was at its widest.)
            var standing = storms.Values.SelectMany(s => { float most = s.Max(o => o.Left ? 0f : o.Wide); return s.Where(o => !o.Left && o.Amount > 0.15f && o.Wide > 0.4f * most); }).ToArray();
            Row("it stands", standing);
            Conditions.Clear();
            return text.ToString();
        }

        /// <summary>
        /// A camera at the storm nearest to a place, some minutes on: it is found at the kept moment and followed. storm (latitude longitude), minutes, off (metres away), up (metres over the storm's cloud base; "ground": from the ground),
        /// side (degrees from the way its anvil is drawn out: 90 square on to it), lens. With stand=1 the camera stays where it is at the kept moment, and the weather goes by it. The sun stands behind the camera's shoulder, so that one storm's life is seen in one light.
        /// </summary>
        private static void AnvilEye(WeatherMap map, Planned plan, TourView one)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            float[] of = plan.Word("storm").Split(' ').Select(v => float.Parse(v, c)).ToArray();
            Vector3 sought = SatWay(of[0], of[1]);
            var field = new CellField();
            var set = new CellSet();
            int patch = -1;
            long round = 0;
            Cell cell = default(Cell);
            float low = Planets.Now.LowGround, room = 0f;
            void Find()
            {
                using (ConditionsView view = map.SatTold())
                {
                    CellRule rule = SatRule(view);
                    field.Make(view, map._air.Clock);
                    rule.Find(field, Vector3.Up, new[] { 1e-3f, 1e-3f, 1e6f }, set);
                    float least = float.MaxValue;
                    for (int k = 0; k < set.Count[2]; k++)
                    {
                        Cell a = set.Cells[2][k];
                        float off = (a.Way - sought).LengthSquared();
                        if (patch >= 0 ? a.Patch == patch : a.OwnAnvil.Amount > 0.02f && off < least || a.LeftAnvil.Amount > 0.02f && off < least)
                        {
                            least = off;
                            cell = a;
                        }
                    }

                    field.At(cell.Way, out Condition at, out _, out _);
                    room = at.Top - at.Base;
                }
            }

            Find();
            patch = cell.Patch;
            round = cell.Round;
            // (The camera stays by the storm and keeps the bearing that it had at the kept moment.)
            Vector3 along = cell.OwnAnvil.Radius > 0f ? cell.OwnAnvil.Along : cell.LeftAnvil.Along;
            int steps = (int)Math.Round(plan.Number("minutes", 0f) * 60.0 / map._air.Dt);
            bool stands = plan.Number("stand", 0f) > 0.5f;
            if (steps > 0)
            {
                map.Followed(steps, 1);
                map.SatAsItIs();
                if (!stands)
                    Find();
            }

            Vector3 way = cell.Way;
            if (cell.Round != round && cell.LeftAnvil.Amount > 0.02f)
                way = cell.LeftAnvil.Way;
            along = Vector3.Normalize(along - way * Vector3.Dot(along, way));
            float turn = MathHelper.ToRadians(plan.Number("side", 90f)), off1 = plan.Number("off", 14000f);
            Vector3 back = along * (float)Math.Cos(turn) + Vector3.Cross(along, way) * (float)Math.Sin(turn), right = Vector3.Cross(way, back);
            one.Foot = Vector3.Normalize(way * (float)Math.Cos(off1 / low) + back * (float)Math.Sin(off1 / low));
            float ground = Globe.At(map._land.Height, Globe.W, Globe.H, one.Foot);
            one.Height = plan.Word("up") == "ground" ? ground + 3f : Math.Max(cell.Base + plan.Number("up", 3000f), ground + 100f);
            one.Forward = Vector3.Normalize(way * (low + cell.Base + plan.Number("look", 0.4f) * room) - one.Foot * (low + one.Height));
            one.Lens = plan.Number("lens", one.Lens);
            one.Sun = Vector3.Normalize(way * 0.7f + back * 0.6f + right * 0.5f);
        }
    }
}
