using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace WeatherSurfaces
{
    // What lies on a planet's ground, kept with the world from one visit to the next (WorldStore.cs).
    //
    // It goes into the world's file whenever the game saves the world, and is given back when the planet is first come to in
    // a later visit, before its first pass: the snow that was there is there, down to the last number. No time counts as
    // having gone between two visits.
    //
    // And it goes on from there as it would have if the world had never been left, to the last bit. For that two more things are kept,
    // which lie on no ground: how much time had gone since the last pass, and how hard it was known to be coming down on each cell,
    // which is eased from one look to the next and looked at in turns. (Everything else a pass goes by is the weather's, which keeps itself.)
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

        // ---- the blocks of its bytes that are no ground ------------------------------------------------------------

        private static void PackBlock(BinaryWriter to, string name, float[] field)
        {
            to.Write(name);
            to.Write(field.Length * 4);
            Put(to, field);
        }

        private static void Put(BinaryWriter to, float[] field)
        {
            var bytes = new byte[field.Length * 4];
            Buffer.BlockCopy(field, 0, bytes, 0, bytes.Length);
            to.Write(bytes);
        }

        // Gives 1 if it was one of these.
        private static int UnpackBlock(string name, byte[] bytes, KeyValuePair<string, float[]>[] fields)
        {
            foreach (KeyValuePair<string, float[]> field in fields)
            {
                if (field.Key != name || bytes.Length != field.Value.Length * 4)
                    continue;
                Buffer.BlockCopy(bytes, 0, field.Value, 0, bytes.Length);
                foreach (float number in field.Value)
                    if (float.IsNaN(number) || float.IsInfinity(number))
                        throw new InvalidDataException("\"" + name + "\" has something in it that is not a number");
                return 1;
            }

            return 0;
        }

        private const string OwedName = "owed", LooksName = "looks";

        private static void PackOwed(Store store, double player, double planet, BinaryWriter to)
        {
            to.Write(OwedName);
            to.Write(16);
            to.Write(Math.Max(player - store.Player, 0.0));
            to.Write(Math.Max(planet - store.Planet, 0.0));
        }

        private static void UnpackOwed(Store store, string name, byte[] bytes)
        {
            if (name != OwedName || bytes.Length != 16)
                return;
            double player = BitConverter.ToDouble(bytes, 0), planet = BitConverter.ToDouble(bytes, 8);
            if (!(player >= 0.0 && player < 1e9 && planet >= 0.0 && planet < 1e12))
                return;
            store.Player -= player;
            store.Planet -= planet;
        }

        // What was known to be coming down, if this is the planet that was looked at last. (Of one left behind nothing is known: it is looked at anew when somebody comes back.)
        private static void PackLooks(Store store, BinaryWriter to)
        {
            Looks looks = store.Seen ?? Volatile.Read(ref _looks);
            if (looks == null || looks.Key != store.Key || looks.Round <= 0)
                return;

            using (var stream = new MemoryStream(Cells * 4 * 3 + Square.Held * 4 * 2 * NearMost + 64))
            using (var w = new BinaryWriter(stream))
            {
                int round = looks.Round;
                w.Write(round);
                Put(w, looks.Rain);
                Put(w, looks.Snow);
                Put(w, looks.Dust);
                SquareLooks[] near = looks.NearKey == store.Key ? looks.Near : null;
                foreach (Square one in store.Squares)
                {
                    SquareLooks seen = near?[one.Level - 1];
                    if (seen == null || !seen.There)
                        break;
                    w.Write(one.Level);
                    w.Write(seen.X);
                    w.Write(seen.Y);
                    Put(w, seen.Rain);
                    Put(w, seen.Snow);
                }

                // (Had a pass on another planet begun meanwhile, this would be partly of that one: then it is left out.)
                Thread.MemoryBarrier();
                if (looks.Key != store.Key || looks.Round != round)
                    return;
                w.Flush();
                to.Write(LooksName);
                to.Write((int)stream.Length);
                to.Write(stream.GetBuffer(), 0, (int)stream.Length);
            }
        }

        private static void UnpackLooks(Store store, string name, byte[] bytes)
        {
            const int Whole = 4 + Cells * 4 * 3, EachNear = 12 + Square.Held * 4 * 2;
            if (name != LooksName || bytes.Length < Whole || (bytes.Length - Whole) % EachNear != 0)
                return;
            var looks = new Looks { Key = store.Key, NearKey = store.Key, Round = BitConverter.ToInt32(bytes, 0) };
            if (looks.Round <= 0)
                return;
            int from = 4;
            bool good = Take(bytes, ref from, looks.Rain) & Take(bytes, ref from, looks.Snow) & Take(bytes, ref from, looks.Dust);
            SquareLooks[] near = Near(looks);
            while (good && from < bytes.Length)
            {
                int level = BitConverter.ToInt32(bytes, from);
                if (level < 1 || level > near.Length)
                    break;
                SquareLooks seen = near[level - 1];
                seen.X = BitConverter.ToInt32(bytes, from + 4);
                seen.Y = BitConverter.ToInt32(bytes, from + 8);
                from += 12;
                good = Take(bytes, ref from, seen.Rain) & Take(bytes, ref from, seen.Snow);
                seen.There = good;
            }

            if (good)
                store.Seen = looks;
        }

        private static bool Take(byte[] bytes, ref int from, float[] field)
        {
            Buffer.BlockCopy(bytes, from, field, 0, field.Length * 4);
            from += field.Length * 4;
            foreach (float number in field)
                if (!(number >= 0f && number <= 1f))
                    return false;
            return true;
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
