using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace WeatherSurfaces
{
    // What lies on a planet's ground, kept with the world from one visit to the next (WorldStore.cs).
    //
    // It goes into the world's file whenever the game saves the world, and is given back when the planet is first come to in
    // a later visit, before its first pass: the snow that was there is there, down to the last number. No time counts as
    // having gone between two visits. (How hard it was coming down on each cell is not kept: the first pass looks at the
    // whole planet anew.)
    internal static partial class GroundRecord
    {
        private const string KeepUnder = "ground/";
        private const int KeepLeft = 4;         // planets of earlier visits that are kept beside those of this one: each is some hundreds of kilobytes in every save

        /// <summary>
        /// From here on a planet's ground is kept with the world. Gives what it goes on from: what there is of it already (`inHand`,
        /// left by the copy of the plugin before a hot reload), or what the world has of it, or bare ground. Game's thread, before
        /// the first pass on that planet. It stays registered until the world is left, wherever the player goes meanwhile:
        /// copying it out takes a thousandth of a second or so, and letting go of it would pack it up on the game's own thread.
        /// </summary>
        private static Store Keep(PlanetFacts planet, Store inHand)
        {
            // (Nothing is thrown away after faults, as the weather's own state is: nothing that can lie on the ground stops a
            // pass, and numbers that are none are not taken up.)
            Store store = inHand;
            WorldStore.Register(KeepUnder + planet.Key.ToString(CultureInfo.InvariantCulture), PackLayout,
                () => CopyOut(store),
                (state, to) => to.Write((byte[])state),
                (from, version) =>
                {
                    if (store == null)
                        store = TakeUp(from, planet);
                    return true;
                });
            WorldStore.KeepLast(KeepUnder, KeepLeft);
            if (store == null)
                store = new Store { Key = planet.Key, Radius = planet.Radius, Player = _player, Planet = _planet };
            store.WithWorld = true;
            return store;
        }

        // As it stands between two passes, which take a few hundredths of a second each. Game's thread.
        private static object CopyOut(Store store)
        {
            bool held = false;
            try
            {
                Monitor.TryEnter(store, 500, ref held);
                if (!held)
                    throw new TimeoutException("the pass on it did not end in half a second");
                return Pack(store);
            }
            finally
            {
                if (held)
                    Monitor.Exit(store);
            }
        }

        private static Store TakeUp(BinaryReader from, PlanetFacts planet)
        {
            Store found = Unpack(from.ReadBytes((int)(from.BaseStream.Length - from.BaseStream.Position)), out string why);
            if (found != null && (found.Key != planet.Key || Math.Abs(found.Radius - planet.Radius) > 1f))
            {
                why = "it is the ground of another planet";
                found = null;
            }

            if (found == null)
                throw new InvalidDataException(why);
            Plugin.Log("Ground record: what lies on this planet's ground is taken up as it was last saved with the world.");
            return found;
        }
    }
}
