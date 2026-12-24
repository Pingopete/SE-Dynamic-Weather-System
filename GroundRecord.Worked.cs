using System;
using System.IO;
using VRageMath;

namespace WeatherSurfaces
{
    // What the weather has done to the surface of the snow, for the shapes the 3D snow has there (Shaders\SnowFace.hlsli). Two things are remembered of each cell, beside how deep it lies (GroundRecord.Deep.cs):
    //
    //   Work   how far the wind has worked it, 0 to 1, and the way it went (two numbers, east and north). Wind moves loose cold snow from about 5 m/s on, settled snow from 8, wet snow and a crust hardly at all;
    //          over that it goes quickly, by how much snow such a wind carries. Another wind first takes down what the last one made and then makes its own. When it is over all stays as it is.
    //   Thaw   how far it has thawed and sunk together, 0 to 1.
    //
    // New snow buries both, by as much as falls; warmth and rain round off what the wind made. That is all: ripples, tongues, drifts, smooth new snow and dimpled old snow come of it by themselves.
    //
    // It goes by the wind of the conditions, as all of the record does, and near the camera by the wind that is set by hand if one is. Also where no snow is on record but the planet's own ground is snow.
    // Moved on with the depth (every eighth pass), on the record's own thread; carried between the levels, and kept with the world. What nobody has kept count of (the snow there is at the beginning, a world
    // from before) has been worked as by the wind of a rougher day than this one, from the same side (BeforeTimes).
    internal static partial class GroundRecord
    {
        internal const float MovesLoose = 5f, MovesSettled = 8f, MovesCrust = 9f, MovesWet = 6f;       // m/s near the ground from which wind moves snow: as it fell, settled; and so much more with a crust and when it is wet

        /// <summary>
        /// The surface of one place moved on. `east`, `north`: the wind near the ground, m/s; `laid`: metres of new snow meanwhile; `fresh` 1 as it fell to 0 settled; `rains` 0 to 1; `pace`: how many times as fast
        /// new snow lies down there (HandPace).
        /// </summary>
        internal static void Work(ref float workE, ref float workN, ref float thaw, float east, float north, float laid, float fresh, float warmth, float rains, float days, float pace)
        {
            float much = (float)Math.Sqrt(workE * workE + workN * workN), hours = days * 24f;
            if (laid > 0f)
            {
                // (Ripples are gone under a hand's breadth, long drifts under two or three.)
                float left = (float)Math.Exp(-laid / (0.03f + 0.14f * much));
                workE *= left;
                workN *= left;
                thaw *= (float)Math.Exp(-laid / 0.04f);
            }

            float melts = hours * (Math.Max(warmth, 0f) + (rains >= Trace ? 4f + 12f * rains : 0f));     // degrees times hours
            if (melts > 0f)
            {
                float left = (float)Math.Exp(-melts / 14f);
                workE *= left;
                workN *= left;
                thaw += (1f - thaw) * (1f - (float)Math.Exp(-melts / 9f));
            }

            float wind = (float)Math.Sqrt(east * east + north * north);
            float over = wind - MathHelper.Lerp(MovesSettled, MovesLoose, fresh) - MovesCrust * thaw - MovesWet * MathHelper.Clamp(1f + warmth, 0f, 1f);
            if (over > 0f)
            {
                float by = 1f - (float)Math.Exp(-hours * pace * 0.05f * over * (1f + 0.2f * over)), wayE = east / wind, wayN = north / wind;
                float along = workE * wayE + workN * wayN, acrossE = workE - along * wayE, acrossN = workN - along * wayN;
                along += (Math.Max(1f - (float)Math.Exp(-over / 4.5f), along) - along) * by;       // (a weaker wind the same way leaves standing what a stronger one made)
                workE = along * wayE + acrossE * (1f - by);
                workN = along * wayN + acrossN * (1f - by);
            }

            if (!(workE * workE + workN * workN + thaw < 10f))
                workE = workN = thaw = 0f;      // (not a number)
        }

        internal const float BeforeTimes = 1.8f, BeforeDays = 0.5f;

        [Flags]
        internal enum WorkedBefore { None = 0, Fallen = 1, Own = 2 }        // (the planet's own snow may only be known later than the wind is)

        // What of a planet's snow is yet to have that, now that the wind there is known.
        private static WorkedBefore Before(Store store, in Winds winds, bool[] own) => winds.Old == null ? WorkedBefore.None : (WorkedBefore.Fallen | (own != null ? WorkedBefore.Own : WorkedBefore.None)) & ~store.Worked;

        // One cell. `warmth`: where its snow lies. `own`: the planet's own ground is snow there, settled, also with none on record.
        private static void WorkCell(Depths deep, int at, in Weather here, float hand, float laid, Vector2 wind, float warmth, bool own, in Paces by, WorkedBefore before = WorkedBefore.None)
        {
            if (!own && deep.Water[at] <= 0f && deep.High[at] <= 0f)
            {
                deep.WorkE[at] = deep.WorkN[at] = deep.Thaw[at] = 0f;
                return;
            }

            if (before != WorkedBefore.None && (before & (deep.Water[at] > 0f || deep.High[at] > 0f ? WorkedBefore.Fallen : WorkedBefore.Own)) != 0)
                Work(ref deep.WorkE[at], ref deep.WorkN[at], ref deep.Thaw[at], wind.X * BeforeTimes, wind.Y * BeforeTimes, 0f, 0f, warmth, 0f, BeforeDays, 1f);
            float rains = deep.Water[at] > 0f || own ? here.Rain : 0f;
            Work(ref deep.WorkE[at], ref deep.WorkN[at], ref deep.Thaw[at], wind.X, wind.Y, laid / Loose(warmth), Fresh(deep.Pack[at]), warmth, rains, by.Planet / 86400f, laid > 0f ? 1f + (HandPace - 1f) * hand : 1f);
        }

        // ---- the wind ------------------------------------------------------------------------------------------------

        // The wind near the ground, m/s towards the east and the north, on any cell of a pass.
        private struct Winds
        {
            public Condition[] Old, New;            // null: nobody knows it
            public float Share, Ground;
            public bool ByHand;                     // near the camera it is Hand
            public Vector3 Hand, Camera;

            private Vector2 Cell(int at)
            {
                ref Condition a = ref Old[at], b = ref New[at];
                return new Vector2(a.WindE + (b.WindE - a.WindE) * Share, a.WindN + (b.WindN - a.WindN) * Share) * Ground;
            }

            public Vector2 At(int at, float x, float y, float z) => Handed(Old == null ? Vector2.Zero : Cell(at), new Vector3(x, y, z));

            public Vector2 At(SquareLooks seen, int i, int j)
            {
                Vector2 wind = Vector2.Zero;
                if (Old != null)
                {
                    int west = seen.West[i], east = seen.East[i], up = seen.Up[j], under = seen.Under[j];
                    wind = Vector2.Lerp(Vector2.Lerp(Cell(up + west), Cell(up + east), seen.Across[i]), Vector2.Lerp(Cell(under + west), Cell(under + east), seen.Across[i]), seen.Below[j]);
                }

                return Handed(wind, ByHand ? new Vector3(seen.LatCos[j] * seen.LonCos[i], seen.LatSin[j], seen.LatCos[j] * seen.LonSin[i]) : Vector3.Zero);
            }

            private Vector2 Handed(Vector2 wind, Vector3 way)
            {
                float by = ByHand ? GroundRecord.Handed(Vector3.Dot(way, Camera)) : 0f;
                return by <= 0f ? wind : Vector2.Lerp(wind, new Vector2(Vector3.Dot(Hand, Conditions.East(way)), Vector3.Dot(Hand, Conditions.North(way))), by);
            }
        }

        // (Making up for a time away: what wind blew meanwhile nobody knows.)
        private static Winds WindsOf(Ask ask, Looks looks, bool model, bool away)
        {
            var winds = new Winds();
            if (away)
                return winds;
            if (model && looks.View != null)
            {
                winds.Old = looks.View.Old.Cells;
                winds.New = looks.View.New.Cells;
                winds.Share = looks.View.Share;
                winds.Ground = Sky.SurfaceShare(0f);
            }

            winds.ByHand = ask.WindByHand;
            winds.Hand = ask.HandWind;
            winds.Camera = ask.Camera;
            return winds;
        }

        // ---- where the planet's own ground is snow -------------------------------------------------------------------

        private static GroundSurvey _ownOf;
        private static bool[] _own;

        internal static bool[] TestOwnSnow(GroundSurvey survey) => OwnSnow(new Looks { Surveyed = survey });

        // The planet's cells whose own ground is snow, and those next to them; null: nobody knows, or none are. (The pass only.)
        private static bool[] OwnSnow(Looks looks)
        {
            GroundSurvey survey = looks.Surveyed;
            if (ReferenceEquals(survey, _ownOf))
                return _own;
            _ownOf = survey;
            _own = null;
            if (survey == null)
                return null;
            var snowy = new bool[256];
            bool any = false;
            for (int n = 0; n < survey.Surfaces.Length && n < 256; n++)
                any |= snowy[n] = GroundWords.SnowShare(survey.Surfaces[n].Name, survey.Surfaces[n].Label) > 0.5f;
            if (!any)
                return null;
            var own = new bool[Cells];
            for (int y = 0; y < Tall; y++)
                for (int x = 0; x < Wide; x++)
                    if (snowy[survey.What[x + y * Wide]])
                        for (int b = Math.Max(y - 1, 0); b <= Math.Min(y + 1, Tall - 1); b++)
                            for (int a = -1; a <= 1; a++)
                                own[((x + a) & (Wide - 1)) + b * Wide] = true;
            return _own = own;
        }

        // ---- between the levels, and kept ----------------------------------------------------------------------------

        // The cell over a block of sixteen has their mean.
        private static void WorkUp(Square one, Depths to, int at, int i, int j)
        {
            float east = 0f, north = 0f, thaw = 0f;
            for (int b = 0; b < Square.Finer; b++)
                for (int a = 0, from = Square.At(one.X + i * Square.Finer, one.Y + j * Square.Finer + b); a < Square.Finer; a++, from++)
                {
                    east += one.Deep.WorkE[from];
                    north += one.Deep.WorkN[from];
                    thaw += one.Deep.Thaw[from];
                }

            to.WorkE[at] = east / 16f;
            to.WorkN[at] = north / 16f;
            to.Thaw[at] = thaw / 16f;
        }

        // Blocks of their own: a world without them begins anew (Before), and a plugin that does not know them passes over them.
        private const string WorkedName = "worked", WorkedNames = "worked.";

        private static void PackWorked(Store store, BinaryWriter to)
        {
            if (store.Worked == WorkedBefore.None)
                return;
            to.Write(WorkedName);
            to.Write(Cells * 4 * 3);
            foreach (float[] field in store.Deep.Face)
                Put(to, field);
        }

        private static void PackWorked(Store store, Square one, BinaryWriter to)
        {
            if (store.Worked == WorkedBefore.None)
                return;
            to.Write(WorkedNames + one.Level);
            to.Write(Square.Held * 4 * 3);
            foreach (float[] field in one.Deep.Face)
                Put(to, field);
        }

        // (They come after the depth they belong to.)
        private static void UnpackWorked(Store store, string name, byte[] bytes)
        {
            Depths into = null;
            if (name == WorkedName)
                into = store.Deep;
            else if (name.StartsWith(WorkedNames, StringComparison.Ordinal) && int.TryParse(name.Substring(WorkedNames.Length), out int level) && level >= 1 && level <= store.Squares.Length)
                into = store.Squares[level - 1].Deep;
            if (into == null || bytes.Length != into.Thaw.Length * 12)
                return;
            int from = 0;
            bool right = true;
            foreach (float[] field in into.Face)
            {
                System.Buffer.BlockCopy(bytes, from, field, 0, field.Length * 4);
                from += field.Length * 4;
                foreach (float number in field)
                    right &= number >= -1.001f && number <= 1.001f;
            }

            if (!right)
                foreach (float[] field in into.Face)
                    Array.Clear(field, 0, field.Length);
            else if (into == store.Deep)
                store.Worked = WorkedBefore.Fallen | WorkedBefore.Own;
        }
    }
}
