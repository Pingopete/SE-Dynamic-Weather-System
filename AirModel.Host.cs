using System;
using System.Collections.Generic;
using System.IO;
using static WeatherSurfaces.Globe;

namespace WeatherSurfaces
{
    // What the plugin needs of the model besides what its designer gave it, in a file of its own, so that the model's other files
    // stay as the prototype has them. (The model is run by WeatherMap.New.cs.)
    internal sealed unsafe partial class AirModel
    {
        /// <summary>
        /// The length of the steps changed, between two of them: 0 for the ordinary ones, or as many seconds as are wanted (it is
        /// held to the most that stands). The carried fields are kept afresh first: how far back the air is looked for goes by
        /// the length of a step times how many there have been since, so that number has to begin again with the new length.
        /// </summary>
        public void Pace(bool quick, float step)
        {
            if (Quick == quick && QuickStep == step)
                return;
            Keep();
            Quick = quick;
            QuickStep = step;
            Measure();
        }

        /// <summary>The same for anything else that may change the length of a step (the length of the day).</summary>
        public void Anew()
        {
            Keep();
            Measure();
        }

        /// <summary>
        /// Every field that the weather to come is worked out from, and the name each is kept under: whole numbers, bit for bit, and
        /// not the rounded ones of Pack, so a weather put back goes on exactly as it would have.
        /// </summary>
        public KeyValuePair<string, float[]>[] State()
        {
            var all = new List<KeyValuePair<string, float[]>>
            {
                new KeyValuePair<string, float[]>("new.warmKept", WarmKept), new KeyValuePair<string, float[]>("new.dampKept", DampKept), new KeyValuePair<string, float[]>("new.chillKept", ChillKept),
                new KeyValuePair<string, float[]>("new.warmSince", WarmSince), new KeyValuePair<string, float[]>("new.dampSince", DampSince), new KeyValuePair<string, float[]>("new.chillSince", ChillSince),
                new KeyValuePair<string, float[]>("new.warm", Warm), new KeyValuePair<string, float[]>("new.damp", Damp), new KeyValuePair<string, float[]>("new.chill", Chill),
                new KeyValuePair<string, float[]>("new.heat", Heat), new KeyValuePair<string, float[]>("new.mixed", Mixed), new KeyValuePair<string, float[]>("new.shade", Shade), new KeyValuePair<string, float[]>("new.soil", Soil),
                new KeyValuePair<string, float[]>("new.highDamp", HighDamp), new KeyValuePair<string, float[]>("new.highWarm", HighWarm), new KeyValuePair<string, float[]>("new.sunLag", SunLag), new KeyValuePair<string, float[]>("new.tide", Tide),
                new KeyValuePair<string, float[]>("new.coarseHeat", CHeat), new KeyValuePair<string, float[]>("new.coarseShowers", CShow), new KeyValuePair<string, float[]>("new.coarseDamp", CDamp),
            };
            // (The weather up to 22 December 2026 had none of these three: by that a state of it is known, StateHas.)
            if (!_older)
            {
                all.Add(new KeyValuePair<string, float[]>(NewsName, Raised));
                all.Add(new KeyValuePair<string, float[]>("new.loaded", Loaded));
                all.Add(new KeyValuePair<string, float[]>("new.loadedRise", LoadedRise));
            }

            return all.ToArray();
        }

        private const string NewsName = "new.raised";

        /// <summary>Whether the state is one of the weather before this one and has not been brought over yet. (For the checks.)</summary>
        internal bool StateIsOlder { get { return _older; } set { _older = value; } }

        /// <summary>Before a kept state is read into the fields of State: which blocks there are, and so whether it is one of the older weather. (Measure then brings it over.)</summary>
        public void StateHas(Func<string, bool> block) { _older = !block(NewsName); }

        /// <summary>The rest of the state: what the model is told, its clock, its chance.</summary>
        public void Write(BinaryWriter to)
        {
            to.Write(Air); to.Write(Depth); to.Write(Gravity); to.Write(Density); to.Write(Warmer);
            to.Write(Quick); to.Write(QuickStep);
            to.Write(Clock); to.Write(Steps); to.Write(SinceKept); to.Write(Chance);
        }

        public void Read(BinaryReader from)
        {
            Air = from.ReadSingle(); Depth = from.ReadSingle(); Gravity = from.ReadSingle(); Density = from.ReadSingle(); Warmer = from.ReadSingle();
            Quick = from.ReadBoolean(); QuickStep = from.ReadSingle();
            Clock = from.ReadDouble(); Steps = from.ReadInt64(); SinceKept = from.ReadInt32(); Chance = from.ReadUInt64();
        }

        public void WriteLows(BinaryWriter to)
        {
            to.Write(LowCount); to.Write(BornSoFar);
            for (int n = 0; n < LowCount; n++)
            {
                Low l = Lows[n];
                to.Write(l.At.X); to.Write(l.At.Y); to.Write(l.At.Z); to.Write(l.Size); to.Write(l.Want); to.Write(l.Grown); to.Write(l.Turns); to.Write(l.Age); to.Write(l.Way);
                to.Write(l.Contrast); to.Write(l.Moist); to.Write(l.Heat); to.Write(l.Fed); to.Write(l.Best); to.Write(l.Born.X); to.Write(l.Born.Y); to.Write(l.Born.Z);
            }
        }

        public void ReadLows(BinaryReader from)
        {
            int count = from.ReadInt32();
            if (count < 0 || count > Lows.Length)
                throw new InvalidDataException("it has " + count + " lows");
            BornSoFar = from.ReadInt64();
            LowCount = count;
            for (int n = 0; n < count; n++)
            {
                var l = new Low();
                l.At.X = from.ReadSingle(); l.At.Y = from.ReadSingle(); l.At.Z = from.ReadSingle(); l.Size = from.ReadSingle(); l.Want = from.ReadSingle(); l.Grown = from.ReadSingle(); l.Turns = from.ReadSingle(); l.Age = from.ReadSingle(); l.Way = from.ReadSingle();
                l.Contrast = from.ReadSingle(); l.Moist = from.ReadSingle(); l.Heat = from.ReadSingle(); l.Fed = from.ReadSingle(); l.Best = from.ReadSingle(); l.Born.X = from.ReadSingle(); l.Born.Y = from.ReadSingle(); l.Born.Z = from.ReadSingle();
                Lows[n] = l;
            }
        }
    }
}
