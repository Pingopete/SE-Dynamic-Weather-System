using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WeatherSurfaces
{
    // For tools\fault-check.ps1: what happens when the weather's steps stop on an error, now that there is no other weather to fall
    // back on. The made-up planet's weather is begun on its own thread as in the game; an error is thrown in its steps; the weather
    // must then stand still as it was last told and the menu say so; the game thread's watch must leave it stopped for five seconds
    // and then begin it again, afresh, on a thread of its own, which is told and steps. (The fault's clock is the test's: Sky.TestFaultClock.)
    internal sealed partial class WeatherMap
    {
        public static string StopCheck()
        {
            var said = new StringBuilder();
            void Line(bool holds, string what) => said.Append(holds ? "  ok     " : "  FAULT  ").Append(what).Append('\n');
            bool Until(Func<bool> there, double seconds)
            {
                for (long end = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency); Stopwatch.GetTimestamp() < end; Thread.Sleep(3))
                    if (there())
                        return true;
                return there();
            }

            bool Told(WeatherMap model)
            {
                using (ConditionsView now = Conditions.Take())
                    return now.Weather && now.New.Seed == model._seed;
            }

            WeatherMap was = _now;
            float testNew = Sky.TestNew, fault = Sky.TestFault, times = Sky.TestFaultTimes, held = Sky.TestFaultClock, speed = WeatherState.SkySpeed;
            try
            {
                Faults.Clear(Faults.NewModel);
                Sky.TestNew = 1f;
                WeatherState.SkySpeed = 120f;
                var made = new WeatherMap { _new = true };
                made.MakeUp();
                made._air = null;       // (its own thread makes the model, as in the game)
                made._seed = SeedNew(TestSeed);
                made._name = "Made up";
                made.GroundKnown();
                Setup();
                _now = made;
                Conditions.Clear();
                int generation = ++_generation;
                _died = -1;
                Task.Factory.StartNew(() => made.Run(generation, made._seed, false), TaskCreationOptions.LongRunning);
                Line(Until(() => Told(made), 60.0), "the weather of the made-up planet runs on its own thread, and is told");

                Sky.TestFaultClock = 1000f;
                Sky.TestFaultTimes = 1f;
                Sky.TestFault = 13f;
                bool stopped = Until(() => Faults.NewModel.Stopped && _died == generation, 20.0);
                Sky.TestFault = 0f;
                Line(stopped && NewWeather.On && ReferenceEquals(_now, made) && (Faults.NewModel.Message ?? string.Empty).IndexOf("made for the test", StringComparison.Ordinal) >= 0,
                    "an error in its steps stops it (" + Faults.NewModel.Message + "); the weather is still on, and no other weather takes its place");
                string status = Status ?? string.Empty;
                Line(status.IndexOf("STOPPED", StringComparison.Ordinal) >= 0, "the model's line in the menu says so (" + status.Replace('\n', ' ') + ")");
                // (At time speed 120 what is shown catches up with the newest step within a second or so, and goes no further.)
                Thread.Sleep(2000);
                string stands = TestShown();
                Thread.Sleep(1500);
                Line(stands != "nothing" && TestShown() == stands && Told(made), "the weather stands still as it was last told, and is still drawn");

                Sky.TestFaultClock = 1004f;
                Watch();
                Line(ReferenceEquals(_now, made) && Faults.NewModel.Stopped && _died == generation, "4 s on, the game thread's watch leaves it stopped");
                Sky.TestFaultClock = 1006f;
                Watch();
                WeatherMap again = _now;
                Line(!ReferenceEquals(again, made) && again._new && _died == -1 && Until(() => Told(again), 60.0) && !Faults.NewModel.Stopped && Faults.NewModel.Times == 1,
                    "6 s on, the watch begins it again on a thread of its own, afresh, and it is told");
                double from = again._clock;
                Line(Until(() => again._clock > from, 20.0), "and it steps (its clock went from " + from.ToString("0") + " s to " + again._clock.ToString("0") + " s)");
            }
            finally
            {
                _generation++;
                Thread.Sleep(100);
                _died = -1;
                Sky.TestNew = testNew;
                Sky.TestFault = fault;
                Sky.TestFaultTimes = times;
                Sky.TestFaultClock = held;
                WeatherState.SkySpeed = speed;
                Faults.Clear(Faults.NewModel);
                _now = was;
                Conditions.Clear();
            }

            return said.ToString();
        }
    }
}
