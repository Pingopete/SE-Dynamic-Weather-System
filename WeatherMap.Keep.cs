using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace WeatherSurfaces
{
    // A planet's weather, kept with the world from one visit to the next (WorldStore.cs).
    //
    // It goes into the world's file whenever the game saves the world, and stays with the world when the planet is left for
    // another. When the planet is come to again, in the same visit or in a later one, it goes on from how it was last seen
    // (Begin, in WeatherMap.cs), and makes up for the time the world went on without it (GoneBy, in WeatherMap.New.cs). What is
    // written of it is in WeatherMap.KeepNew.cs.
    internal sealed partial class WeatherMap
    {
        private const string KeepUnder = "weather/", KeepNewUnder = "air/";     // (KeepUnder: the old weather system's, which nobody asks for any more)
        private const int KeepLeft = 2;             // planets left whose weather is kept beside that of the one at hand: each is some megabytes in every save

        private static string _keptAs;              // the name the weather in hand is registered under; null: none

        /// <summary>
        /// From here on a planet's weather is kept with the world. Gives what it is to go on from: what the copy of the plugin before
        /// a hot reload left (`left`), which is newer than anything else, or what the world has of it. Null: it begins. Game thread,
        /// before the weather takes its first step and while the one before is still in hand.
        /// </summary>
        private static WeatherMap Keep(long key, ulong seed, float radius, WeatherMap left)
        {
            LetGo();

            // (The number that the weather is begun from is part of the name: it is made of the planet's own, so a planet put in the
            // place of another has a weather of its own.)
            string name = KeepNewUnder + key.ToString(CultureInfo.InvariantCulture) + "/" + seed.ToString("X16", CultureInfo.InvariantCulture);

            // Stopped on an error for the second time: what it was given back the first time may be what stops it.
            if (Faults.NewModel.Times > 1)
                WorldStore.Forget(name);

            WeatherMap kept = left;
            WorldStore.Register(name, SeenLayout,
                () => CopySeen(key, seed),
                (state, to) => ((SeenWeather)state).Write(to),
                (from, version) =>
                {
                    if (kept == null)
                        kept = TakeUpSeen(from, version, key, seed, radius);
                    return true;
                });
            WorldStore.KeepLast(KeepNewUnder, KeepLeft);
            // (What the old weather system kept, in a world saved while it ran, nobody asks for any more: it goes at the next save.)
            WorldStore.KeepLast(KeepUnder, 0);
            _keptAs = name;
            return kept;
        }

        // The planet is left: its weather stays with the world as it stands now. (Nothing is done if the world itself has been
        // left: it has the weather of its last save.)
        private static void LetGo()
        {
            string name = _keptAs;
            if (name == null)
                return;
            _keptAs = null;
            WorldStore.Release(name);
        }

        /// <summary>For tools\store-check.ps1: the planet is left.</summary>
        internal static void TestLeave()
        {
            Stop("left, for the check");
        }
    }
}
