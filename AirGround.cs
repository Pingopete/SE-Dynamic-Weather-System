using System;
using System.IO;
using VRageMath;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    // What the new model is told of the planet's ground and of its sun. These two stand where the prototype has its Ground and
    // SunWay, with the same names in them, so the model's own files (AirModel*.cs, Carry.cs, Globe.cs) stay as the prototype
    // has them.

    /// <summary>
    /// The ground as one planet's weather has it: the fields of the survey (GroundSurvey), in arrays of the model's own. They
    /// are its own because a finer reading of the ground, when the survey gives one out, is taken up a little at each step:
    /// taken up at once it would move every slope, every wood's edge and every desert in one step, and the weather with them.
    /// </summary>
    internal sealed class AirGround
    {
        public float Radius = 60000f;                           // of the planet, metres
        public float Relief;                                    // highest over the low ground, metres
        public readonly float[] Height = new float[N];          // metres over the low ground (the lowest tenth of a planet is under 0)
        public readonly float[] Steep = new float[N];           // metres up for a metre along, at the fineness of the planet's own map
        public readonly float[] Heats = new float[N], Water = new float[N], Rough = new float[N], Dust = new float[N], Bright = new float[N], Frozen = new float[N], Trees = new float[N];

        private GroundSurvey _toward;       // the reading it is, or is on its way to (null: none yet, or it has been put back from a kept state)
        private int _stage = -1;            // which reading that is (GroundSurvey.Reading): a lesser one is not taken up after it
        private int _left;                  // steps still to go there

        /// <summary>Every field there is, and the names they are kept under.</summary>
        public float[][] Fields => new[] { Height, Steep, Heats, Water, Rough, Dust, Bright, Frozen, Trees };
        public static readonly string[] Names = { "height", "steep", "heats", "water", "rough", "dust", "bright", "frozen", "trees" };

        private static float[][] Of(GroundSurvey survey)
        {
            return new[] { survey.Height, survey.Steep, survey.Heats, survey.Water, survey.Rough, survey.Dust, survey.Bright, survey.Frozen, survey.Trees };
        }

        /// <summary>It is on its way to a finer reading.</summary>
        public bool Moving => _left > 0;

        /// <summary>The reading, whole and at once: for a planet whose weather is only beginning. (`radius` is the planet's. It is the survey's own but for a check that lays one planet's ground on another's size: heights go with it.)</summary>
        public void Take(GroundSurvey survey, float radius)
        {
            float[][] from = Of(survey), to = Fields;
            for (int n = 0; n < to.Length; n++)
                Array.Copy(from[n], to[n], N);
            float by = radius / survey.Radius;
            if (Math.Abs(by - 1f) > 0.01f)
                for (int i = 0; i < N; i++)
                    Height[i] *= by;
            Radius = radius;
            _toward = survey;
            _stage = (int)survey.Stage;
            _left = 0;
            Highest();
        }

        /// <summary>
        /// With no survey (it has stopped on an error): what the weather model's own first reading of the ground has, which is how high
        /// it lies and how wet it is, and the rest as it usually goes with that.
        /// </summary>
        public void Plain(float[] high, float[] wet, float lowShare, float span, float radius)
        {
            for (int i = 0; i < N; i++)
            {
                Height[i] = (high[i] - lowShare) * span;
                Steep[i] = 0.1f;
                Heats[i] = 1f - 0.6f * wet[i];
                Water[i] = wet[i];
                Rough[i] = 0.2f + 0.4f * wet[i];
                Dust[i] = MathHelper.Clamp((0.2f - wet[i]) * 5f, 0f, 1f);
                Bright[i] = 0.35f - 0.2f * wet[i];
                Frozen[i] = 0f;
                Trees[i] = 0f;
            }

            Radius = radius;
            _toward = null;
            _stage = -1;
            _left = 0;
            Highest();
        }

        /// <summary>
        /// Before a step: if the survey has a newer reading than the one in hand, sets out towards it, to be there after so many
        /// steps; and goes one step of the way, if it is on its way. True if anything moved (the model is to be measured again).
        /// </summary>
        public bool Follow(GroundSurvey survey, int steps)
        {
            if (survey != null && !ReferenceEquals(survey, _toward) && (int)survey.Stage >= _stage)
            {
                // (Put back from a kept state with part of the way still to go, it goes on from there, as it would have.)
                bool goesOn = _toward == null && _left > 0;
                _toward = survey;
                _stage = (int)survey.Stage;
                // (After a hot reload the survey is a new object with the same reading in it: nothing to do then.)
                if (!goesOn)
                    _left = Same(survey) ? 0 : Math.Max(steps, 1);
            }

            if (_left <= 0 || _toward == null)
                return false;

            // (Steps may be further apart by now than when it set out: the clock was slowed. Then it is there after as many as it would take from here on.)
            _left = Math.Min(_left, Math.Max(steps, 1));

            // So much of what is left that the steps are even ones, and the last of them ends on the reading itself, to the bit.
            float[][] from = Of(_toward), to = Fields;
            float share = 1f / _left;
            for (int n = 0; n < to.Length; n++)
            {
                float[] a = from[n], b = to[n];
                if (_left == 1)
                    Array.Copy(a, b, N);
                else
                    for (int i = 0; i < N; i++)
                        b[i] += (a[i] - b[i]) * share;
            }

            _left--;
            Highest();
            return true;
        }

        private bool Same(GroundSurvey survey)
        {
            float[][] from = Of(survey), to = Fields;
            for (int n = 0; n < to.Length; n++)
            {
                float[] a = from[n], b = to[n];
                for (int i = 0; i < N; i++)
                    if (a[i] != b[i])
                        return false;
            }

            return true;
        }

        // After anything has been written to the fields.
        private void Highest()
        {
            _still = null;
            float most = 0f;
            for (int i = 0; i < N; i++)
                if (Height[i] > most)
                    most = Height[i];
            Relief = most;
        }

        // ---- kept with the weather (its fields are kept by name with the others: WeatherMap.KeptNew) --------------------

        public void Write(BinaryWriter to)
        {
            to.Write(Radius);
            to.Write(_stage);
            to.Write(_left);
        }

        public void Read(BinaryReader from)
        {
            Radius = from.ReadSingle();
            _stage = from.ReadInt32();
            _left = from.ReadInt32();
            _toward = null;
        }

        /// <summary>When its fields have been put back.</summary>
        public void PutBack()
        {
            Highest();
        }

        private float[][] _still;

        /// <summary>The fields as they stand, in a copy that nobody writes to. It is the same one until the ground moves again, which it hardly ever does: so the copies of the model's state have one ground between them.</summary>
        public float[][] Still()
        {
            if (_still == null)
                _still = Array.ConvertAll(Fields, field => (float[])field.Clone());
            return _still;
        }

        /// <summary>Whether they still are as they were in such a copy.</summary>
        public bool Stands(float[][] still)
        {
            return ReferenceEquals(_still, still);
        }

        /// <summary>The fields as they were in such a copy.</summary>
        public void Put(float[][] still)
        {
            float[][] to = Fields;
            for (int n = 0; n < to.Length; n++)
                Array.Copy(still[n], to[n], N);
            Highest();
            _still = still;
        }
    }

    /// <summary>
    /// The sun over the planet by the weather's own clock.
    ///
    /// The sun goes by the world's clock (SunPath). The weather's clock goes faster, by the time speed setting. So the two are
    /// laid beside each other once (Weather and World: what they stood at, at one and the same moment, and the Rate between
    /// them), and from then on the sun of any step follows from the step's own time and nothing else. That pairing is a part of
    /// the saved state: the weather put back and run on then has the very same sun at each step, to the last bit. It is laid
    /// afresh only when the two have come apart by more than can be seen: see WeatherMap.Beside.
    ///
    /// Over time speed 1 the weather has a sun of its own, that goes round in one of the world's days by the weather's clock (Rate 1), and World is then
    /// what the world's clock would stand at if it had gone along: see WeatherMap.Beside too. A Rate of its own is told from the owner's time speed by
    /// its last bits (Marked), which that one, a single-precision number, never has. So a saved weather needs no more in its file to go on as it would have.
    /// </summary>
    internal sealed class AirSun
    {
        public Vector3 Axis = Vector3.Up, Start = Vector3.Backward;
        public double Day = 7200;           // one turn of the sun in seconds of the WORLD's clock; 0: it stands still
        public double Weather, World;       // seconds
        public double Rate = 1;             // seconds of the weather's clock to one of the world's; 0: the weather is held, and its sun with it.

        /// <summary>The sun is the weather's own just now, and not where the world's is.</summary>
        public bool Own => Rate != (float)Rate;

        /// <summary>From a time of the weather's clock on, the sun goes on from where it stands then, as the weather's own: by one second of the world's day in so many of the weather's.</summary>
        public void Goes(double rate, double clock)
        {
            rate = Marked(rate);
            if (Rate == rate)
                return;
            World = WorldAt(clock);
            Weather = clock;
            Rate = rate;
        }

        /// <summary>A rate as the weather's own sun has it: a part in a million million more, where it could be taken for a time speed.</summary>
        public static double Marked(double rate)
        {
            return rate != (float)rate ? rate : rate * (1.0 + 1e-12);
        }

        /// <summary>What the world's clock stands at when the weather's stands at this.</summary>
        public double WorldAt(double clock)
        {
            return Rate > 0.0 ? World + (clock - Weather) / Rate : World;
        }

        /// <summary>The way to the sun at a time of the weather's clock. (The sum is the prototype's own, kept as it is so that the two can be compared number for number.)</summary>
        public Vector3 At(double clock)
        {
            if (Day <= 0) return Start;
            double a = WorldAt(clock) / Day; a = (a - Math.Floor(a)) * 2 * Math.PI;
            float c = (float)Math.Cos(a), s = (float)Math.Sin(a);
            return Start * c + Vector3.Cross(Axis, Start) * s + Axis * (Vector3.Dot(Axis, Start) * (1f - c));
        }

        /// <summary>Goes by this path from now on. True if it is another than it was.</summary>
        public bool Go(SunPath path)
        {
            Vector3 axis = (Vector3)path.Axis, start = (Vector3)path.Start;
            if (Axis == axis && Start == start && Day == path.DaySeconds)
                return false;
            Axis = axis;
            Start = start;
            Day = path.DaySeconds;
            return true;
        }

        public void Write(BinaryWriter to)
        {
            to.Write(Axis.X); to.Write(Axis.Y); to.Write(Axis.Z); to.Write(Start.X); to.Write(Start.Y); to.Write(Start.Z);
            to.Write(Day); to.Write(Weather); to.Write(World); to.Write(Rate);
        }

        public void Read(BinaryReader from)
        {
            Axis = new Vector3(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
            Start = new Vector3(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
            Day = from.ReadDouble(); Weather = from.ReadDouble(); World = from.ReadDouble(); Rate = from.ReadDouble();
        }
    }
}
