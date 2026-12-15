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

        private GroundSurvey _toward;       // the reading it is, or is on its way to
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

        /// <summary>The reading, whole and at once: for a planet whose weather is only beginning.</summary>
        public void Take(GroundSurvey survey)
        {
            float[][] from = Of(survey), to = Fields;
            for (int n = 0; n < to.Length; n++)
                Array.Copy(from[n], to[n], N);
            Radius = survey.Radius;
            _toward = survey;
            _left = 0;
            Highest();
        }

        /// <summary>
        /// Before a step: if the survey has a newer reading than the one in hand, sets out towards it, to be there after so many
        /// steps; and goes one step of the way, if it is on its way. True if anything moved (the model is to be measured again).
        /// </summary>
        public bool Follow(GroundSurvey survey, int steps)
        {
            if (survey != null && !ReferenceEquals(survey, _toward))
            {
                // (After a hot reload the survey is a new object with the same reading in it: nothing to do then.)
                _left = Same(survey) ? 0 : Math.Max(steps, 1);
                _toward = survey;
            }

            if (_left <= 0)
                return false;

            // So much of what is left that the steps are even ones, and that the last of them ends on the reading itself, to the bit.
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

        private void Highest()
        {
            float most = 0f;
            for (int i = 0; i < N; i++)
                if (Height[i] > most)
                    most = Height[i];
            Relief = most;
        }

        /// <summary>After its fields have been put back from a kept state.</summary>
        public void PutBack(float radius)
        {
            Radius = radius;
            _toward = null;
            _left = 0;
            Highest();
        }
    }

    /// <summary>
    /// The sun over the planet by the weather's own clock.
    ///
    /// The sun goes by the world's clock (SunPath). The weather's clock goes faster, by the time speed setting. So the two are
    /// laid beside each other once (Weather and World: what they stood at, at one and the same moment, and the Rate between
    /// them), and from then on the sun of any step follows from the step's own time and nothing else. That pairing is a part of
    /// the saved state: the weather put back and run on then has the very same sun at each step, to the last bit. It is laid
    /// afresh only when the two have come apart by more than can be seen: see WeatherMap.SunBeside.
    /// </summary>
    internal sealed class AirSun
    {
        public Vector3 Axis = Vector3.Up, Start = Vector3.Backward;
        public double Day = 7200;           // one turn of the sun in seconds of the WORLD's clock; 0: it stands still
        public double Weather, World;       // seconds
        public double Rate = 1;             // seconds of the weather's clock to one of the world's; 0: the weather is held, and its sun with it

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
