using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace WeatherSurfaces
{
    // A planet's weather, kept with the world from one visit to the next (WorldStore.cs): today's and the new one, each under a
    // name of its own, so that the world can have both and the switch between them can be thrown either way at any time.
    //
    // It goes into the world's file whenever the game saves the world, and stays with the world when the planet is left for
    // another or the weather is switched off. When the planet is come to again, in the same visit or in a later one, it goes
    // on from where it stood, to the bit and with the chance where it had got to (Begin, in WeatherMap.cs). A world that is
    // loaded has stood still meanwhile, and so has its weather. Where the world went on without its planet, today's weather has
    // stood still all the same; the new one makes up for the time (GoneBy, in WeatherMap.New.cs).
    //
    // What is written of today's weather is below. What is written of the new one is in WeatherMap.KeepNew.cs.
    internal sealed partial class WeatherMap
    {
        private const string KeepUnder = "weather/", KeepNewUnder = "air/";
        private const int KeepLeft = 2;             // planets left whose weather is kept beside that of the one at hand: each is some megabytes in every save

        private static string _keptAs;              // the name the weather in hand is registered under; null: none

        /// <summary>
        /// From here on a planet's weather is kept with the world, the new one (`isNew`) or today's. Gives what it is to go on from:
        /// what the copy of the plugin before a hot reload left (`left`), which is newer than anything else, or what the world has of
        /// it. Null: it begins. Game thread, before the weather takes its first step and while the one before is still in hand.
        /// </summary>
        private static WeatherMap Keep(bool isNew, long key, ulong seed, float radius, WeatherMap left)
        {
            LetGo();

            // (The number that the weather is begun from is part of the name: it is made of the planet's own, so a planet put in the
            // place of another has a weather of its own.)
            string under = isNew ? KeepNewUnder : KeepUnder, name = under + key.ToString(CultureInfo.InvariantCulture) + "/" + seed.ToString("X16", CultureInfo.InvariantCulture);

            // Stopped on an error for the second time: what it was given back the first time may be what stops it.
            if ((isNew ? Faults.NewModel : Faults.Model).Times > 1)
                WorldStore.Forget(name);

            WeatherMap kept = left;
            if (isNew)
                WorldStore.Register(name, SeenLayout,
                    () => CopySeen(key, seed),
                    (state, to) => ((SeenWeather)state).Write(to),
                    (from, version) =>
                    {
                        if (kept == null)
                            kept = TakeUpSeen(from, version, key, seed, radius);
                        return true;
                    });
            else
                WorldStore.Register(name, PackLayout,
                    () => CopyOut(key, seed),
                    (state, to) => to.Write((byte[])state),
                    (from, version) =>
                    {
                        if (kept == null)
                            kept = TakeUp(from, key, seed, radius);
                        return true;
                    });
            WorldStore.KeepLast(under, KeepLeft);
            // (What the old weather system kept, in a world saved while it ran, nobody asks for any more: it goes at the next save.)
            if (isNew)
                WorldStore.KeepLast(KeepUnder, 0);
            _keptAs = name;
            return kept;
        }

        // The planet is left or the weather switched off: its weather stays with the world as it stands now. (Nothing is done if
        // the world itself has been left: it has the weather of its last save.)
        private static void LetGo()
        {
            string name = _keptAs;
            if (name == null)
                return;
            _keptAs = null;
            WorldStore.Release(name);
        }

        // The weather in hand as it stands between two of its steps, which take a few milliseconds each. Game thread.
        private static object CopyOut(long key, ulong seed)
        {
            // (A stepping that has stopped on an error more than once would do so again in the next visit, from the same state and
            // with the same chance: that visit is to begin afresh.)
            if (Faults.ModelSteps.Times > 1)
                return WorldStore.Nothing;

            WeatherMap model = _now;
            if (!model._started || model._key != key || model._seed != seed)
                return null;

            bool held = false;
            try
            {
                Monitor.TryEnter(model.Stepping, 500, ref held);
                if (!held)
                    throw new TimeoutException("the weather's step did not end in half a second");
                return model.Pack();
            }
            finally
            {
                if (held)
                    Monitor.Exit(model.Stepping);
            }
        }

        private static WeatherMap TakeUp(BinaryReader from, long key, ulong seed, float radius)
        {
            WeatherMap found = Unpack(from.ReadBytes((int)(from.BaseStream.Length - from.BaseStream.Position)), out string why);
            if (found != null && (found._key != key || found._seed != seed || found._radius != radius))
                why = "it is the weather of another planet, \"" + found._name + "\"";
            else if (found != null && found.Astray())
                why = "there are numbers in it that are none";
            else if (found != null)
                return found;
            throw new InvalidDataException(why);
        }

        // Whether one of its numbers is none. Such a one spreads over the whole planet in a few steps and never goes away again:
        // it is not to follow the world into every later visit.
        private bool Astray()
        {
            foreach (KeyValuePair<string, float[]> field in Kept())
                foreach (float value in field.Value)
                    if (float.IsNaN(value) || float.IsInfinity(value))
                        return true;
            return false;
        }

        /// <summary>
        /// For tools\store-check.ps1, which has no planet: the made-up planet's weather is taken up the way Begin does it for a real
        /// one. It goes on from what the world has of it, or is begun and run some steps. Says what it then is.
        /// </summary>
        internal static string TestKeep(int steps, out bool goesOn)
        {
            WeatherMap kept = Keep(false, 0L, TestSeed, Planets.MadeUpFacts(Sky.TestRadius, Sky.TestMountains).Radius, null);
            goesOn = kept != null;
            if (kept == null)
            {
                SelfCheck(steps, out _);
                _now._started = true;       // (a weather run for a picture is let go when that is done)
            }
            else
            {
                Setup();
                _now = kept;
            }

            return _now.Print();
        }

        /// <summary>For the same check: the weather in hand is run on, as its stepping thread would. Says what it then is.</summary>
        internal static string TestStep(int steps)
        {
            _checkSystems = 7;
            try
            {
                lock (_now.Stepping)
                    _now.Advance(steps);
                return _now.Print();
            }
            finally
            {
                _checkSystems = -1;
            }
        }

        /// <summary>For the same check: the planet is left.</summary>
        internal static void TestLeave()
        {
            Stop("left, for the check");
        }

        /// <summary>For the same check: one number of the weather in hand is none.</summary>
        internal static void TestSpoil()
        {
            _now._humid[FN / 3] = float.NaN;
        }
    }
}
