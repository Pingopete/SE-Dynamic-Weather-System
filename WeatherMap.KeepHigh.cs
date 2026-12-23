using System;
using System.Collections.Generic;
using System.IO;
using VRageMath;

namespace WeatherSurfaces
{
    // The high sheet's own past, kept with the world and handed on at a hot reload.
    //
    // The high sheet that is shown is not the model's of the moment: it follows it over some two and a half minutes of the weather's
    // time (AdvanceCirrus, WeatherMap.New.cs). So it goes by what was shown before, which is in no state of the model and in no step
    // taken again. Without it a weather taken up again has the high sheet at once where it was still on its way to.
    //
    // So how far the sheet had come is kept for each step that may still be shown. A save takes that of the first one that is shown
    // (the others follow from it), and for each step whether it went on from the one before or began afresh. It stands after everything
    // else of the weather in the world's file: a build from before it reads as far as it knows, and never sees it.
    internal sealed partial class WeatherMap
    {
        private const int HighLayout = 1;

        // The high sheet as it stood when a step was told. Nothing writes to it once a save has it.
        private sealed class HighTold
        {
            public double Clock;                    // of that step
            public bool Eased;                      // it went on from the one before (or it began afresh: then it is what the model has)
            public bool Asked;                      // a save has it (holding _shelf)
            public Vector3[] Ice = new Vector3[FN]; // how much, its base, how deep
        }

        private readonly List<HighTold> _highs = new List<HighTold>();      // the oldest first; whoever looks at it holds _shelf
        private HighTold _high;                     // the newest,
        private double _cirrusTime = double.NaN;    // and its clock. None: the next begins afresh

        // The stepping thread, with the conditions of the step in hand: the high sheet in them goes on from the last one told, or begins afresh.
        private void EaseHigh(Condition[] cells, bool afresh)
        {
            double elapsed = afresh ? double.NaN : _clock - _cirrusTime, old = _showsFirst;
            using (ConditionsView view = Conditions.Take(_time.Now))
                if (view.Weather && view.Key == _key && view.Seed == _seed)
                    old = view.Old.Clock;

            // (What is shown later is later than what is shown now: those before that are written over.)
            HighTold now = null;
            lock (_shelf)
                for (int n = _highs.Count - 1; n >= 0; n--)
                    if (_highs[n].Clock < old && _highs[n] != _high)
                    {
                        if (!_highs[n].Asked)
                            now = _highs[n];
                        _highs.RemoveAt(n);
                    }

            now = now ?? new HighTold();
            if (_high != null)
                Array.Copy(_high.Ice, now.Ice, FN);
            AdvanceCirrus(cells, now.Ice, elapsed);
            now.Clock = _cirrusTime = _clock;
            now.Eased = elapsed >= 0.0 && elapsed < 900.0;
            _high = now;
            lock (_shelf)
            {
                _highs.RemoveAll(one => one.Clock == now.Clock);
                _highs.Add(now);
            }
        }

        // For a save (holding _shelf): which of these steps went on from the one before, and the sheet at the first that is shown. Null: that one began afresh.
        private HighTold HighOf(StepTaken[] steps)
        {
            HighTold first = null;
            bool any = false;
            for (int n = 0; n < steps.Length; n++)
            {
                if (!steps[n].Told && !steps[n].Passed)
                    continue;
                HighTold one = _highs.Find(high => high.Clock == steps[n].Clock);
                steps[n].Eased = one != null && one.Eased;
                if (!any && steps[n].Eased)
                {
                    first = one;
                    first.Asked = true;
                }

                any = true;
            }

            return first;
        }

        // Before the steps of a weather taken up again are told once more.
        private void TakeUpHigh(HighTold high)
        {
            _high = high;
            _cirrusTime = high != null ? high.Clock : double.NaN;
        }

        // ---- in bytes -------------------------------------------------------------------------------------------------

        private static void WriteHigh(BinaryWriter to, HighTold high)
        {
            to.Write(high != null);
            if (high == null)
                return;
            to.Write(high.Clock);
            var one = new float[FN];
            for (int part = 0; part < 3; part++)
            {
                for (int at = 0; at < FN; at++)
                    one[at] = part == 0 ? high.Ice[at].X : part == 1 ? high.Ice[at].Y : high.Ice[at].Z;
                AirState.Put(to, one);
            }
        }

        private static HighTold ReadHigh(BinaryReader from)
        {
            if (!from.ReadBoolean())
                return null;
            var high = new HighTold { Clock = from.ReadDouble(), Eased = true, Asked = true };
            if (double.IsNaN(high.Clock) || double.IsInfinity(high.Clock))
                throw new InvalidDataException("its high sheet's clock is none");
            for (int part = 0; part < 3; part++)
            {
                float[] one = AirState.Get(from);
                if (one.Length != FN)
                    throw new InvalidDataException("its high sheet is of another size than this build's");
                for (int at = 0; at < FN; at++)
                {
                    // (Each goes on from the one before: one that is none would never go away again.)
                    if (float.IsNaN(one[at]) || float.IsInfinity(one[at]))
                        throw new InvalidDataException("there are numbers in its high sheet that are none");
                    if (part == 0)
                        high.Ice[at].X = one[at];
                    else if (part == 1)
                        high.Ice[at].Y = one[at];
                    else
                        high.Ice[at].Z = one[at];
                }
            }

            return high;
        }

        /// <summary>For tools\store-check.ps1: what is saved is as the builds before this wrote it.</summary>
        internal static bool TestWithoutHigh;

        private static void WriteHighs(BinaryWriter to, SeenWeather seen)
        {
            if (TestWithoutHigh)
                return;
            to.Write(HighLayout);
            foreach (StepTaken step in seen.Steps)
                to.Write((byte)((step.Eased ? 1 : 0) | (step.Passed ? 2 : 0)));
            WriteHigh(to, seen.High);
        }

        private static void ReadHighs(BinaryReader from, SeenWeather seen)
        {
            try
            {
                if (from.BaseStream.Position < from.BaseStream.Length && from.ReadInt32() == HighLayout)
                {
                    for (int n = 0; n < seen.Steps.Length; n++)
                    {
                        byte marks = from.ReadByte();
                        seen.Steps[n].Eased = (marks & 1) != 0;
                        seen.Steps[n].Passed = (marks & 2) != 0;
                    }

                    seen.High = ReadHigh(from);
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException)
            {
                // (The weather itself has been read by now, and is not to be lost for this.)
                Plugin.Log("Weather model: how far the high sheet had come was kept with the world, but cannot be used (" + ex.Message + "); it stands as the model has it, and the weather goes on.");
            }

            // (Without it, as in a save of a build from before this: the first step that is shown has the sheet as the model has it, and it goes on evenly from there.)
            int first = Array.FindIndex(seen.Steps, step => step.Told);
            for (int n = 0; n < seen.Steps.Length; n++)
            {
                seen.Steps[n].Eased = first >= 0 && n > first && seen.Steps[n].Told;
                seen.Steps[n].Passed = false;
            }
        }

        // ---- at a hot reload ------------------------------------------------------------------------------------------

        private const string HighLeft = "model high sheet";

        private void LeaveHigh()
        {
            HighTold high;
            lock (_shelf)
            {
                high = _highs.Count > 0 ? _highs[_highs.Count - 1] : null;
                if (high == null || double.IsNaN(_cirrusTime))
                    return;
                high.Asked = true;
            }

            using (var bytes = new MemoryStream())
            using (var to = new BinaryWriter(bytes))
            {
                WriteHigh(to, high);
                to.Flush();
                ReloadRecord.Leave(HighLeft, bytes.ToArray());
            }
        }

        private void TakeHighBack()
        {
            try
            {
                if (ReloadRecord.Take(HighLeft, true) is byte[] left)
                    TakeUpHigh(ReadHigh(new BinaryReader(new MemoryStream(left, false))));
            }
            catch (Exception ex)
            {
                Plugin.Log("Weather model: the high sheet left by the copy of the plugin before is not taken up (" + ex.Message + "); it begins afresh, and the weather goes on.");
            }
        }
    }
}
