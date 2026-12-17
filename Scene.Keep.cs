using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.Game.World;

namespace WeatherSurfaces
{
    // What lies on ships, bases, the player and what is round them (the records of Scene.cs), kept with the world from one visit to
    // the next (WorldStore.cs) and handed across a hot reload (ReloadRecord.cs).
    //
    // The ground's own record (GroundRecord.Keep.cs) was kept with the world, these were not: after loading a world the ground
    // was white and the ship standing on it bare, and a hot reload took the snow off everything but the ground.
    //
    // Loading a world, no time has gone by: what lay on each thing lies there still, as it does on the ground. Across a hot
    // reload the seconds between are made up as they are for a grid that comes back into range (RecordFor): with nothing new
    // landing, and each material going in its own time. Things that are gone from the world are dropped, and no more than
    // MostKept are kept at all, those most lately met first.
    internal static partial class Scene
    {
        private const string KeepName = "things";
        private const int KeepLayout = 1;               // goes up when the form of the bytes changes
        private const int KeepMagic = 0x48545357;       // the letters WSTH
        private const int MostKept = 256;               // records kept with the world at the most, besides the ground's
        private const long GroundId = 0L;               // the ground's record (no entity has this number)

        private static readonly long LookAfterLoad = Stopwatch.Frequency * 5;      // awake so long after a world is taken up, so that the grids round the camera are met
        private static readonly long GoneEvery = Stopwatch.Frequency * 60;          // how often things that are gone from the world are looked for

        private static byte[] _inHand;          // what the copy of the plugin before a hot reload left, until a world is met
        private static long _wakeUntil;         // Stopwatch time until which the tracking stays awake after a world is taken up
        private static long _nextGone;          // Stopwatch time things that are gone are next looked for

        /// <summary>Whether an entity is still in the world. Game's thread. (The checks put their own in its place.)</summary>
        internal static Func<long, bool> Exists = id => MyEntities.EntityExists(id);

        /// <summary>Whether this game holds the whole world, so that an entity it does not have is gone, and not only not sent to it yet.</summary>
        internal static Func<bool> Whole = () => Sandbox.Game.Multiplayer.Sync.IsServer;

        // From here on what lies on things is kept with the world the game is in. Game's thread, on meeting a world, after Reset.
        private static void Keep(long now)
        {
            byte[] left = _inHand;
            _inHand = null;
            bool inHand = false;
            if (left != null)
            {
                try
                {
                    TakeUp(left, true);
                    inHand = true;
                }
                catch (Exception ex)
                {
                    Plugin.Log("Scene: what the copy of the plugin before left on things could not be taken up (" + ex.Message + "); what the world has is taken instead.");
                }
            }

            WorldStore.Register(KeepName, KeepLayout, () => Pack(false), (state, to) => to.Write((byte[])state), (from, version) =>
            {
                if (inHand)
                    return true;

                // (A damaged section throws here: the store sets it aside, says so in the log once, and the records begin bare.)
                TakeUp(from.ReadBytes((int)(from.BaseStream.Length - from.BaseStream.Position)), false);
                Plugin.Log("Scene: what lay on " + Records.Count + " things and on the ground round the camera is taken up as it was last saved with the world.");
                return true;
            });

            _wakeUntil = now + LookAfterLoad;
            _nextGone = now + GoneEvery;
        }

        // All that has anything on it, the ground's first, then the rest, those most lately met first. Game's thread (a save, a hot reload).
        // `withTicks`: with each one's Stopwatch time, for the next copy of the plugin in this same process; never in a world's file.
        private static byte[] Pack(bool withTicks)
        {
            var kept = new List<KeyValuePair<long, DepositRecord>>(Records.Count + 1);
            foreach (KeyValuePair<long, DepositRecord> pair in Records)
                if (pair.Value.Max > 0f)
                    kept.Add(pair);

            // (Stable: those not met in this visit keep the order they came in.)
            var order = new List<int>(kept.Count);
            for (int i = 0; i < kept.Count; i++)
                order.Add(i);
            order.Sort((a, b) => kept[a].Value.LastTicks != kept[b].Value.LastTicks ? kept[b].Value.LastTicks.CompareTo(kept[a].Value.LastTicks) : a.CompareTo(b));
            int count = Math.Min(order.Count, MostKept);

            using (var stream = new MemoryStream(64 + (count + 1) * 88))
            using (var w = new BinaryWriter(stream, Encoding.UTF8))
            {
                w.Write(KeepMagic);
                w.Write(KeepLayout);
                w.Write(withTicks);
                w.Write(count + 1);
                Write(w, GroundId, Ground, withTicks);
                for (int i = 0; i < count; i++)
                    Write(w, kept[order[i]].Key, kept[order[i]].Value, withTicks);
                w.Flush();
                return stream.ToArray();
            }
        }

        private static void Write(BinaryWriter w, long id, DepositRecord record, bool withTicks)
        {
            w.Write(id);
            if (withTicks)
                w.Write(record.LastTicks);
            foreach (DepositLayer layer in new[] { record.Wet, record.Snow, record.Dust })
                for (int side = 0; side < 6; side++)
                    w.Write(layer.Sides[side]);
        }

        // Puts what was packed in place of what there is. Throws if it is not whole and sound: then nothing is changed.
        private static void TakeUp(byte[] packed, bool withTicks)
        {
            var found = new Dictionary<long, DepositRecord>();
            using (var r = new BinaryReader(new MemoryStream(packed, false), Encoding.UTF8))
            {
                if (r.ReadInt32() != KeepMagic || r.ReadInt32() != KeepLayout)
                    throw new InvalidDataException("it is in another form");
                if (r.ReadBoolean() != withTicks)
                    throw new InvalidDataException("it was packed for " + (withTicks ? "a world's file" : "a hot reload"));
                int count = r.ReadInt32();
                if (count < 1 || count > MostKept + 1)
                    throw new InvalidDataException("it says it holds " + count + " records");

                for (int n = 0; n < count; n++)
                {
                    long id = r.ReadInt64();
                    var record = new DepositRecord { LastTicks = withTicks ? r.ReadInt64() : 0L };
                    foreach (DepositLayer layer in new[] { record.Wet, record.Snow, record.Dust })
                        for (int side = 0; side < 6; side++)
                        {
                            float amount = r.ReadSingle();
                            if (!(amount >= 0f && amount <= 1f))
                                throw new InvalidDataException("a record has an amount in it that is none");
                            layer.Sides[side] = amount;
                        }

                    if ((n == 0) != (id == GroundId) || found.ContainsKey(id))
                        throw new InvalidDataException("its records are not in order");
                    found[id] = record;
                }

                if (r.BaseStream.Position != r.BaseStream.Length)
                    throw new InvalidDataException("there is more in it than it says");
            }

            Records.Clear();
            foreach (KeyValuePair<long, DepositRecord> pair in found)
            {
                if (pair.Key != GroundId)
                    Records[pair.Key] = pair.Value;
            }

            DepositRecord ground = found[GroundId];
            for (int side = 0; side < 6; side++)
            {
                Ground.Wet.Sides[side] = ground.Wet.Sides[side];
                Ground.Snow.Sides[side] = ground.Snow.Sides[side];
                Ground.Dust.Sides[side] = ground.Dust.Sides[side];
            }

            Ground.LastTicks = ground.LastTicks;
        }

        // Every minute or so: the records of things that are no longer in the world go. Only where this game holds the whole
        // world (alone, or as the host): a guest is sent only what is near it, and the rest of its records are held to MostKept
        // when saved. (Game's thread.)
        private static void DropGone(long now)
        {
            if (now < _nextGone)
                return;

            _nextGone = now + GoneEvery;
            try
            {
                if (Whole())
                    DropGone();
            }
            catch (Exception ex)
            {
                Plugin.Log("Scene: could not look for things that are gone (" + ex.Message + "); their records stay.");
            }
        }

        internal static int DropGone()
        {
            List<long> gone = null;
            foreach (long id in Records.Keys)
            {
                if (id != _characterId && !Exists(id))
                    (gone ?? (gone = new List<long>())).Add(id);
            }

            if (gone == null)
                return 0;

            foreach (long id in gone)
            {
                Records.Remove(id);
                Travels.Remove(id);
            }

            return gone.Count;
        }

        /// <summary>On unload, before Reset: what lies on things is left for the next copy of the plugin, with when each was last met.</summary>
        public static void Leave()
        {
            try
            {
                if (_session != null && (Records.Count > 0 || Ground.Max > 0f))
                    ReloadRecord.Leave(KeepName, Pack(true));
                else if (_inHand != null)
                    ReloadRecord.Leave(KeepName, _inHand);
            }
            catch (Exception ex)
            {
                Plugin.Log("Scene: what lies on things could not be handed on (" + ex.Message + ").");
            }
        }

        /// <summary>On load: holds what the copy before left until the world is met (Update).</summary>
        public static void Arrive()
        {
            _inHand = ReloadRecord.Take(KeepName, true) as byte[];
        }

        // ---- for the checks (tools\store-check.ps1, tools\hotreload-check.ps1) ----------------------------------------------

        /// <summary>A world is met, as the first update in it does it.</summary>
        internal static void TestMeet()
        {
            Reset();
            _session = MySession.Static;
            Keep(Stopwatch.GetTimestamp());
        }

        /// <summary>Lays something on the ground's record, on a few things and on the player (whose number is `character`), from a seed.</summary>
        internal static void TestLay(int seed, long character, params long[] things)
        {
            var dice = new Random(seed);
            long now = Stopwatch.GetTimestamp();
            var all = new List<DepositRecord> { Ground };
            foreach (long id in things)
                all.Add(RecordFor(id, now, VRageMath.Vector3D.Zero));
            _characterId = character;
            _character = RecordFor(character, now, VRageMath.Vector3D.Zero);
            all.Add(_character);
            foreach (DepositRecord record in all)
                foreach (DepositLayer layer in new[] { record.Wet, record.Snow, record.Dust })
                    for (int side = 0; side < 6; side++)
                        layer.Sides[side] = dice.NextDouble() < 0.3 ? 0f : (float)dice.NextDouble();
        }

        /// <summary>Makes a record have been met so many seconds ago.</summary>
        internal static void TestAgo(long id, double seconds)
        {
            if (Records.TryGetValue(id, out DepositRecord record))
                record.LastTicks = Stopwatch.GetTimestamp() - (long)(seconds * Stopwatch.Frequency);
        }

        /// <summary>For tools\hotreload-check.ps1: lays something on the ground and on three things, one of them met ten minutes ago, for the next copy to take up.</summary>
        public static string TestHold()
        {
            Reset();
            _session = new object();
            TestLay(11, 7001L, 7002L, 7003L);
            TestAgo(7003L, 600.0);
            return TestTaken();
        }

        /// <summary>What lies on everything: how many records, and a number that is different if anything of it is. Takes up what is in hand first.</summary>
        public static string TestTaken()
        {
            if (_inHand != null)
            {
                TakeUp(_inHand, true);
                _inHand = null;
                _session = new object();
            }

            if (Records.Count == 0 && Ground.Max <= 0f)
                return "nothing";

            byte[] packed = Pack(false);
            ulong sum = 14695981039346656037UL;
            foreach (byte one in packed)
                sum = (sum ^ one) * 1099511628211UL;
            return Records.Count + " things and the ground, " + packed.Length + " bytes, sum " + sum.ToString("x16");
        }

        /// <summary>Each record is met again, as a grid coming into range is: what has gone since it was last met goes. Says of each whether it is the same, or what share of it is left.</summary>
        public static string TestMetAgain()
        {
            long now = Stopwatch.GetTimestamp();
            var ids = new List<long>(Records.Keys);
            var said = new StringBuilder();
            foreach (long id in ids)
            {
                DepositRecord record = Records[id];
                float before = record.Wet.Max + record.Snow.Max + record.Dust.Max;
                RecordFor(id, now, VRageMath.Vector3D.Zero);
                float after = record.Wet.Max + record.Snow.Max + record.Dust.Max;
                said.Append(id).Append(after == before ? " same" : " " + (after / Math.Max(before, 1e-9f)).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)).Append(";");
            }

            return said.ToString();
        }

        /// <summary>The packed bytes as a world's file has them.</summary>
        internal static byte[] TestPacked() => Pack(false);
    }
}
