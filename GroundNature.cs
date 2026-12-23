using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WeatherSurfaces
{
    /// <summary>
    /// What a piece of ground is like, as weather feels it: numbers from 0 to 1, and not a class. Ground that is part one
    /// thing and part another is simply between the two.
    /// </summary>
    internal struct GroundNature
    {
        /// <summary>How fast and how far it heats under the sun, and cools again at night: 0 open water, 0.3 forest, 0.5 grass, 1 dry sand.</summary>
        public float Heats;

        /// <summary>How much water it gives the air, against open water under the same sky: 1 open water, 0.55 grass, 0.05 sand. (Ice is rated high: it is what a planet here has in the place of seas.)</summary>
        public float Water;

        /// <summary>How much it holds the wind back: 0 smooth ice, 0.5 grass, 1 forest or broken rock. See RoughLength.</summary>
        public float Rough;

        /// <summary>How much loose fine stuff lies on it for a wind to lift: 0 none, 1 dunes or ash.</summary>
        public float Dust;

        /// <summary>The share of the sunlight it throws back: 0.07 open water, 0.2 grass, 0.4 sand, 0.8 snow.</summary>
        public float Bright;

        /// <summary>How much of it is ice or snow.</summary>
        public float Frozen;

        /// <summary>How much of it stands under trees.</summary>
        public float Trees;

        /// <summary>The roughness length of the books, in metres: 0.2 mm at 0, 2 cm at a half, 2 m at 1. (Each quarter is ten times the last.)</summary>
        public float RoughLength => 0.0002f * (float)Math.Pow(10.0, 4.0 * Rough);

        public static GroundNature Mix(GroundNature a, GroundNature b, float share)
        {
            return new GroundNature
            {
                Heats = a.Heats + (b.Heats - a.Heats) * share,
                Water = a.Water + (b.Water - a.Water) * share,
                Rough = a.Rough + (b.Rough - a.Rough) * share,
                Dust = a.Dust + (b.Dust - a.Dust) * share,
                Bright = a.Bright + (b.Bright - a.Bright) * share,
                Frozen = a.Frozen + (b.Frozen - a.Frozen) * share,
                Trees = a.Trees + (b.Trees - a.Trees) * share
            };
        }

        public override string ToString()
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            return "heats " + Heats.ToString("0.00", c) + ", water " + Water.ToString("0.00", c) + ", rough " + Rough.ToString("0.00", c)
                + ", dust " + Dust.ToString("0.00", c) + ", bright " + Bright.ToString("0.00", c) + ", frozen " + Frozen.ToString("0.00", c) + ", trees " + Trees.ToString("0.00", c);
        }
    }

    /// <summary>What decided what a surface is, the best evidence first.</summary>
    internal enum GroundEvidence
    {
        Override,       // the line for it in the planet's own file
        Name,           // the words in its own name
        Plants,         // what its maker has growing on it
        Label,          // the game's type label
        None            // nothing: it is given a middling nature
    }

    /// <summary>One kind of surface of a planet (a material, with what grows on it in one part of the planet), and what it was taken to be. Not changed once made.</summary>
    internal sealed class GroundSurface
    {
        public string Name = "?";           // the material's own name
        public string Label = "";           // the game's type label for it
        public string Called = "?";         // what it was taken to be, in words, for the views
        public GroundEvidence By = GroundEvidence.None;
        public string Why = "";             // the words, the plants or the label it went by
        public GroundNature Nature;
    }

    /// <summary>What grows on a surface, summed up: how thick each kind stands, as the game's planting sows it.</summary>
    internal struct GroundPlants
    {
        public bool Known;          // the planet's maker says what grows where (on this surface somewhere, or on the planet at all)
        public float Grass;         // blades of grass to a square metre, of the surface's own
        public float Trees;         // chance of a tree at each of the game's planting spots (0.6 is its thickest forest), at its usual spacing of them
        public float Bushes;        // the same for bushes and undergrowth
        public float Fungi;         // and for giant mushrooms
        public float Stones;        // and for loose rocks
    }

    /// <summary>
    /// Tells what a surface is like from what its maker called it, and from what grows on it.
    ///
    /// The order of evidence is the owner's: the planet's own file of overrides; the words in the surface's name; what
    /// its maker has growing on it; the game's type label, only when all of that says nothing; and then a middling
    /// nature. The label is last because it is the maker's choice of stock weather for the surface and not a fact about it: forest
    /// is labelled dry grass, salt flats are labelled snow and lakes of acid are labelled yellow grass.
    ///
    /// A name is read as words. It is cut where the letters change to digits or signs or from small to capital, and each
    /// word is looked up whole. A long word that is not known is tried as two or more known words run together, and then for a known word at
    /// its beginning or its end. So "old" is only ever the word old, and is not found in Gold or Mold. Words are of four
    /// sorts: things (sand, grass, rock), which each count in full; what things are like (sandy, rocky, desert), which count
    /// half; states (dry, bare, cracked, black), which change whatever the things come to; and words that say nothing
    /// about the ground (colours, alien, field, the names of planets). A name with two things in it is a mixture of both, and
    /// muddy ice is ice with some mud in it.
    ///
    /// All of it is worked out from strings and numbers, with nothing of the game's, so tools\survey-list.ps1 can ask it
    /// about every planet there is a file of without the game.
    /// </summary>
    internal static class GroundWords
    {
        // One word as it is known.
        private sealed class Word
        {
            public string Called;
            public float Weight;            // how much it counts for: a thing 1, what a thing is like a half; 0: it is only a state, or says nothing
            public GroundNature Nature;
            public State State;             // the state it says the whole is in, if it says one
        }

        private enum State { None, Arid, Damp, Dry, Old, Wet, Bare, Cracked, Burnt, Dark, Light }

        // The things ground is made of. Each line: what it is called, how much the words count for, the seven numbers
        // (heats, water, rough, dust, bright, frozen, trees), and the words for it. Words are whole words, in small
        // letters, and their plurals are found by themselves. Some say as well what state the rest of the name is in:
        // the soil of a desert, or of Mars, is dry soil, and muddy rock is wet rock.
        private static readonly string[] Table =
        {
            // water, ice and snow
            "water|1|0.05 1.00 0.00 0.00 0.07 0 0|water sea ocean lake pond river lagoon liquid reservoir canal",
            "oasis|1|0.40 0.75 0.60 0.00 0.15 0 0.3|oasis",
            "acid|0.25|0.10 0.85 0.00 0.00 0.10 0 0|acid acidic ammonia methane brine",
            "ice|1|0.25 0.60 0.08 0.00 0.50 1 0|ice glacier iceberg icecap floe eis hielo",
            "icy|0.5|0.25 0.60 0.08 0.00 0.50 1 0|icy glacial frozen frost frosty frosted iced freeze",
            "permafrost|1|0.35 0.35 0.30 0.02 0.30 0.7 0|permafrost",
            "snow|1|0.30 0.40 0.15 0.00 0.80 1 0|snow firn neve schnee neige nieve",
            "snowy|0.5|0.30 0.40 0.15 0.00 0.80 1 0|snowy snowed snowcapped",

            // sand, dust and salt
            "sand|1|1.00 0.05 0.20 0.90 0.40 0 0|sand dune sandbank sandbar sandpit arena sable",
            "sandy|0.5|1.00 0.05 0.20 0.90 0.40 0 0|sandy",
            "desert|0.5|1.00 0.04 0.22 0.85 0.38 0 0|desert dunal wueste sahara erg|Arid",
            "beach|1|0.85 0.30 0.20 0.40 0.40 0 0|beach shore shoreline coast strand",
            "quicksand|1|0.60 0.60 0.15 0.10 0.30 0 0|quicksand",
            "dust|1|0.95 0.04 0.20 1.00 0.30 0 0|dust powder",
            "dusty|0.7|0.95 0.04 0.30 1.00 0.30 0 0|dusty powdery",
            "ash|1|0.90 0.04 0.20 1.00 0.15 0 0|ash cinder soot tephra",
            "ashen|0.5|0.90 0.04 0.20 1.00 0.15 0 0|ashen ashy sooty",
            "salt|1|0.60 0.08 0.10 0.45 0.55 0 0|salt saltpan saltflat halite playa gypsum",
            "salty|0.5|0.60 0.08 0.10 0.45 0.55 0 0|salty saline",
            "sulphur|1|0.70 0.03 0.25 0.50 0.45 0 0|sulfur sulphur brimstone",
            "lunar|0.5|0.95 0.00 0.25 0.80 0.15 0 0|moon lunar|Arid",
            "regolith|1|0.95 0.00 0.25 0.80 0.15 0 0|regolith",
            "martian|0.5|0.90 0.03 0.25 0.90 0.25 0 0|mars martian|Arid",

            // soil and mud
            "soil|1|0.65 0.40 0.35 0.30 0.18 0 0|soil dirt loam humus silt topsoil subsoil erde tierra",
            "soil|0.25|0.65 0.40 0.35 0.30 0.18 0 0|earth earthen",
            "clay|1|0.60 0.40 0.25 0.25 0.25 0 0|clay loess",
            "mud|1|0.35 0.80 0.35 0.00 0.10 0 0|mud sludge mudflat mire quagmire lodo",
            "muddy|0.5|0.35 0.80 0.35 0.00 0.10 0 0|muddy sludgy|Damp",
            "puddle|0.5|0.15 0.95 0.05 0.00 0.08 0 0|puddle",
            "swamp|1|0.35 0.85 0.60 0.00 0.10 0 0.2|swamp marsh bog fen wetland marshland swampland bayou mangrove everglade",
            "swampy|0.5|0.35 0.85 0.60 0.00 0.10 0 0.2|swampy marshy boggy|Damp",
            "peat|1|0.45 0.70 0.35 0.02 0.08 0 0|peat moor",

            // rock
            "rock|1|0.75 0.08 0.70 0.03 0.20 0 0|rock stone boulder cliff crag granite bedrock slate shale gneiss marble gabbro limestone dolomite schist rhyolite andesite siltstone mudstone stein fels roche roca",
            "rocky|0.5|0.75 0.08 0.70 0.03 0.20 0 0|rocky stony craggy mountain mountainous canyon ravine ridge summit crater",
            "sandstone|1|0.80 0.06 0.60 0.15 0.33 0 0|sandstone",
            "basalt|1|0.85 0.05 0.65 0.04 0.08 0 0|basalt obsidian pumice",
            "gravel|1|0.80 0.08 0.45 0.18 0.25 0 0|gravel pebble scree rubble shingle cobble cobblestone",
            "crystal|1|0.60 0.02 0.60 0.00 0.40 0 0|crystal quartz gem gemstone geode",
            "crystal|0.5|0.60 0.02 0.60 0.00 0.40 0 0|crystalline",
            "ore|1|0.75 0.05 0.60 0.02 0.20 0 0|ore iron nickel cobalt silicon silver gold platinum uranium uraninite magnesium copper titanium",

            // what fire has made
            "lava|1|0.90 0.02 0.60 0.08 0.05 0 0|lava magma",
            "volcanic|0.5|0.90 0.02 0.60 0.08 0.05 0 0|volcanic volcano molten igneous",

            // what grows. (Trees stand over a floor: the last number is the trees, and the rest is the floor they stand on. See UnderTrees.)
            "grass|1|0.50 0.55 0.50 0.02 0.20 0 0|grass meadow lawn turf pasture clover sward gras hierba herbe pampas",
            "grassy|0.5|0.50 0.55 0.50 0.02 0.20 0 0|grassy",
            "grassland|1|0.52 0.50 0.50 0.03 0.20 0 0|plains prairie grassland farmland cropland veld",
            "grassland|0.25|0.52 0.50 0.50 0.03 0.20 0 0|plain",
            "dry grassland|1|0.62 0.30 0.48 0.12 0.25 0 0.05|steppe savanna savannah outback chaparral",
            "tundra|1|0.40 0.50 0.35 0.00 0.25 0.3 0|tundra",
            "reeds|1|0.35 0.80 0.60 0.00 0.15 0 0|reed rush papyrus",
            "flowery|0.5|0.48 0.60 0.45 0.02 0.22 0 0|flower blossom petal",
            "scrub|1|0.55 0.35 0.68 0.06 0.18 0 0|bush shrub scrub heath scrubland shrubland bramble thicket undergrowth foliage vegetation plant",
            "ferns|1|0.40 0.70 0.60 0.00 0.15 0 0.1|fern",
            "cactus|0.5|0.80 0.15 0.45 0.40 0.30 0 0|cactus cacti",
            "forest|1|0.50 0.55 0.50 0.00 0.16 0 1|forest wood woods woodland rainforest taiga grove copse tree pine spruce fir birch oak orchard timber wald foret bosque",
            "wooded|0.5|0.50 0.55 0.50 0.00 0.16 0 1|wooded forested woody",
            "jungle|1|0.40 0.75 0.60 0.00 0.14 0 1|jungle",
            "palms|1|0.60 0.40 0.45 0.15 0.25 0 0.5|palm",
            "leaf litter|1|0.45 0.50 0.40 0.02 0.14 0 0.5|leaf leaves mulch",
            "roots|0.5|0.45 0.50 0.55 0.02 0.15 0 0.4|root",
            "moss|1|0.40 0.70 0.35 0.00 0.15 0 0|moss peatmoss",
            "mossy|0.5|0.40 0.70 0.35 0.00 0.15 0 0|mossy",
            "lichen|1|0.60 0.25 0.45 0.02 0.25 0 0|lichen",
            "algae|1|0.25 0.90 0.10 0.00 0.10 0 0|algae alga seaweed kelp plankton",
            "fungus|1|0.40 0.65 0.45 0.02 0.20 0 0|fungus fungi fungal mushroom shroom mycelium mycel mycelia mold mould mildew spore toadstool",
            "mouldy|0.5|0.40 0.65 0.45 0.02 0.20 0 0|moldy mouldy",

            // what something or somebody has left
            "coral|1|0.50 0.40 0.60 0.00 0.35 0 0|coral",
            "bone|1|0.65 0.05 0.45 0.10 0.50 0 0|bone skeleton fossil shell",
            "living matter|1|0.40 0.55 0.40 0.00 0.15 0 0|flesh meat biomass organic organics hive nest infestation tentacle chitin",
            "goo|1|0.40 0.45 0.25 0.00 0.10 0 0|goo gooey slime slimy ooze gel jelly tar pitch bitumen resin",
            "wreckage|1|0.85 0.02 0.75 0.05 0.20 0 0|debris scrap wreck wreckage ruin metal steel rust junk trash garbage rubbish machinery hull plating circuitry",
            "paving|1|0.90 0.02 0.25 0.04 0.18 0 0|asphalt tarmac concrete road pavement brick tile cement",
            "glass|1|0.60 0.00 0.10 0.00 0.15 0 0|glass"
        };

        // The states a thing can be in, which change whatever the things in the name come to.
        private static readonly string[] States =
        {
            "dry|Dry|dry arid parched dried drought sere",
            "old|Old|old dead withered dying wilted",
            "wet|Wet|wet damp moist soaked flooded lush humid soggy",
            "bare|Bare|bare barren eroded worn trampled",
            "cracked|Cracked|cracked fissured",
            "burnt|Burnt|burnt burned charred scorched burning",
            "black|Dark|black dark",
            "pale|Light|white pale light bright bleached"
        };

        // Words that say nothing of what the ground is. They are known so that a long word made of them and of a known thing can
        // be taken apart (redsand, icefield), and so that nothing is looked for inside them (rocket, thousand).
        private const string Nothing = "alien red green blue yellow orange brown pink purple violet grey gray cyan teal magenta crimson golden tan beige "
            + "field flat land ground terrain surface floor carpet layer bed patch sheet slab plate wall face side top base bottom edge core center centre rim "
            + "deep shallow big small large medium huge tiny tall short thin thick rough smooth soft hard hot cold warm cool fine coarse broken ancient new fresh young wild "
            + "north south east west northern southern polar tropic tropical equator equatorial lowland highland upland hill valley basin plateau slope "
            + "var variant variation alt alternative test mod custom planet planetary world default generic blend mix mixed main material voxel far near detail "
            + "rocket sandwich sandal thousand shamrock hollywood lavatory woodpecker milestone keystone";

        private static Dictionary<string, Word> _words;
        private static readonly object Sync = new object();

        // The words that may be found at the beginning or the end of a longer word that is not known itself. (None
        // shorter than four letters, and none that turns up in words for other things: salt is in basalt and cobalt.)
        private static readonly string[] Parts =
        {
            "snow", "sand", "grass", "rock", "stone", "forest", "wood", "swamp", "marsh", "desert", "glacier", "glacial", "mushroom", "shroom", "fungus", "fungi",
            "mycel", "lava", "volcan", "basalt", "moss", "gravel", "crystal", "tundra", "jungle", "savann", "lichen", "dust", "pebble", "meadow", "regolith"
        };

        private static Dictionary<string, Word> Words()
        {
            lock (Sync)
            {
                if (_words != null)
                    return _words;

                var words = new Dictionary<string, Word>();
                foreach (string line in Table)
                {
                    string[] cells = line.Split('|');
                    var word = new Word { Called = cells[0], Weight = Number(cells[1]), Nature = Numbers(cells[2]) };
                    if (cells.Length > 4)
                        word.State = (State)Enum.Parse(typeof(State), cells[4]);
                    foreach (string name in cells[3].Split(' '))
                        words[name] = word;
                }

                foreach (string line in States)
                {
                    string[] cells = line.Split('|');
                    var word = new Word { Called = cells[0], State = (State)Enum.Parse(typeof(State), cells[1]) };
                    foreach (string name in cells[2].Split(' '))
                        words[name] = word;
                }

                var nothing = new Word();
                foreach (string name in Nothing.Split(' '))
                    if (!words.ContainsKey(name))
                        words[name] = nothing;

                return _words = words;
            }
        }

        /// <summary>On unload: lets go of the table of words. (It is made again when next asked for.)</summary>
        public static void Reset()
        {
            lock (Sync)
                _words = null;
        }

        private static float Number(string text)
        {
            return float.Parse(text, CultureInfo.InvariantCulture);
        }

        private static GroundNature Numbers(string text)
        {
            string[] n = text.Split(' ');
            return new GroundNature { Heats = Number(n[0]), Water = Number(n[1]), Rough = Number(n[2]), Dust = Number(n[3]), Bright = Number(n[4]), Frozen = Number(n[5]), Trees = Number(n[6]) };
        }

        // ---- a name as words ---------------------------------------------------------------------------------------

        /// <summary>A name cut into words, in small letters: at anything that is not a letter, and where a small letter is followed by a capital.</summary>
        public static List<string> Cut(string name)
        {
            var words = new List<string>();
            var word = new StringBuilder();
            name = name ?? "";
            for (int n = 0; n < name.Length; n++)
            {
                char c = name[n];
                bool starts = char.IsUpper(c) && word.Length > 0
                    && (char.IsLower(name[n - 1]) || (n + 1 < name.Length && char.IsUpper(name[n - 1]) && char.IsLower(name[n + 1])));
                if ((!char.IsLetter(c) || starts) && word.Length > 0)
                {
                    words.Add(word.ToString());
                    word.Clear();
                }

                if (char.IsLetter(c))
                    word.Append(char.ToLowerInvariant(c));
            }

            if (word.Length > 0)
                words.Add(word.ToString());
            return words;
        }

        // One word looked up: as it is, or as a plural.
        private static Word Find(string word)
        {
            Dictionary<string, Word> words = Words();
            if (words.TryGetValue(word, out Word found))
                return found;
            if (word.Length > 3 && word.EndsWith("s", StringComparison.Ordinal) && words.TryGetValue(word.Substring(0, word.Length - 1), out found))
                return found;
            if (word.Length > 4 && word.EndsWith("es", StringComparison.Ordinal) && words.TryGetValue(word.Substring(0, word.Length - 2), out found))
                return found;
            if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal) && words.TryGetValue(word.Substring(0, word.Length - 3) + "y", out found))
                return found;
            return null;
        }

        // A long word that is not known, taken apart into words that are, from its beginning on, the longest first: all
        // of it or nothing. Each part has three letters at least.
        private static bool Apart(string word, List<Word> into)
        {
            if (word.Length == 0)
                return true;
            for (int length = word.Length; length >= 3; length--)
            {
                Word found = Find(word.Substring(0, length));
                if (found == null)
                    continue;
                int held = into.Count;
                into.Add(found);
                if (Apart(word.Substring(length), into))
                    return true;
                into.RemoveRange(held, into.Count - held);
            }

            return false;
        }

        // What the words of a name say, put together.
        private sealed class Said
        {
            public float Weight;                // of all the things in it: 0 if it names none
            public GroundNature Nature;
            public readonly List<State> States = new List<State>();
            public readonly List<string> Like = new List<string>(), Things = new List<string>();        // for saying what it is
            public readonly List<string> Read = new List<string>();                                     // the words it went by
        }

        private static Said Listen(string name)
        {
            var said = new Said();
            var sum = new GroundNature();
            var found = new List<Word>();
            foreach (string word in Cut(name))
            {
                found.Clear();
                Word known = Find(word);
                if (known != null)
                    found.Add(known);
                else if (word.Length >= 6 && !Apart(word, found))
                {
                    found.Clear();
                    foreach (string part in Parts)
                    {
                        if (!word.StartsWith(part, StringComparison.Ordinal) && !word.EndsWith(part, StringComparison.Ordinal))
                            continue;
                        known = Find(part) ?? Find(part == "mycel" ? "mycelium" : part == "volcan" ? "volcano" : part == "savann" ? "savanna" : part);
                        if (known != null)
                            found.Add(known);
                        break;
                    }
                }

                foreach (Word one in found)
                {
                    if (one.State != State.None && !said.States.Contains(one.State))
                        said.States.Add(one.State);
                    if (one.Weight > 0f)
                    {
                        sum = Add(sum, one.Nature, one.Weight);
                        said.Weight += one.Weight;
                        List<string> to = one.Weight >= 1f ? said.Things : said.Like;
                        if (!to.Contains(one.Called))
                            to.Add(one.Called);
                    }
                    else if (one.State == State.None)
                        continue;       // (it says nothing)

                    if (!said.Read.Contains(word))
                        said.Read.Add(word);
                }
            }

            // (These two come with the things themselves, so they are done first: bare mud is mud, and then bare.)
            said.States.Sort((a, b) => (a == State.Arid || a == State.Damp ? 0 : 1).CompareTo(b == State.Arid || b == State.Damp ? 0 : 1));
            if (said.Weight > 0f)
                said.Nature = Add(new GroundNature(), sum, 1f / said.Weight);
            return said;
        }

        /// <summary>How much of a surface is snow to look at, 0 to 1, by its name, and by the game's type label where the name says nothing at all. Ice is not snow, nor salt, though
        /// makers of planets label both so; of a name with several things in it (snowy rock) snow is its part.</summary>
        internal static float SnowShare(string name, string label)
        {
            Said said = Listen(name);
            if (said.Things.Count + said.Like.Count == 0)
                return string.Equals(label, "Snow", StringComparison.OrdinalIgnoreCase) ? 1f : 0f;
            float snow = said.Things.Contains("snow") ? 1f : said.Like.Contains("snowy") ? 0.5f : 0f;
            return snow / Math.Max(said.Things.Count + 0.5f * said.Like.Count, 1f);
        }

        private static GroundNature Add(GroundNature to, GroundNature what, float weight)
        {
            to.Heats += what.Heats * weight;
            to.Water += what.Water * weight;
            to.Rough += what.Rough * weight;
            to.Dust += what.Dust * weight;
            to.Bright += what.Bright * weight;
            to.Frozen += what.Frozen * weight;
            to.Trees += what.Trees * weight;
            return to;
        }

        // What a state does to a thing. (`grows`: there is something growing in it. Old grass is dry grass, and old stone is stone.)
        private static GroundNature Put(GroundNature n, State state, bool grows)
        {
            switch (state)
            {
                case State.Arid:
                    // (As dry as the place it is named for, if it is not so already.)
                    n.Heats += (1f - n.Heats) * 0.3f;
                    n.Water = Math.Min(n.Water, 0.1f + 0.15f * n.Water);
                    n.Dust += (1f - n.Dust) * 0.15f * (1f - n.Frozen);
                    break;
                case State.Damp:
                    n.Heats *= 0.9f;
                    n.Water += Math.Max(0.85f - n.Water, 0f) * 0.4f;
                    n.Dust *= 0.15f;
                    break;
                case State.Old:
                    if (!grows)
                        return n;
                    goto case State.Dry;
                case State.Dry:
                    n.Heats += 0.15f;
                    n.Water *= 0.45f;
                    n.Dust += (0.08f + 0.4f * n.Dust) * (1f - n.Frozen);
                    n.Bright += 0.05f;
                    break;
                case State.Cracked:
                    n.Heats += 0.15f * (1f - n.Frozen);
                    n.Water *= n.Frozen > 0.5f ? 1f : 0.4f;
                    n.Dust += 0.15f * (1f - n.Frozen);
                    n.Rough += 0.1f;
                    break;
                case State.Wet:
                    n.Heats -= 0.12f;
                    n.Water += Math.Max(0.85f - n.Water, 0f) * 0.6f;
                    n.Dust *= 0.1f;
                    n.Bright *= 0.8f;
                    break;
                case State.Bare:
                    // (With nothing growing on it, it gives less water and has loose stuff on it, unless it is wet.)
                    float wet = Math.Min(Math.Max((n.Water - 0.4f) / 0.4f, 0f), 1f);
                    n.Heats += 0.12f * (1f - n.Frozen) * (1f - 0.5f * wet);
                    n.Water *= 0.7f + 0.3f * wet;
                    n.Rough = Math.Max(n.Rough - 0.15f, Math.Min(n.Rough, 0.15f));
                    n.Dust += 0.12f * (1f - n.Frozen) * (1f - wet);
                    n.Trees *= 0.3f;
                    break;
                case State.Burnt:
                    n.Heats += 0.12f;
                    n.Water *= 0.4f;
                    n.Dust += 0.2f;
                    n.Bright = Math.Min(n.Bright, 0.07f);
                    n.Trees *= 0.3f;
                    break;
                case State.Dark:
                    n.Heats += 0.05f * (1f - n.Frozen);
                    n.Bright *= 0.4f;
                    break;
                case State.Light:
                    n.Bright += Math.Max(0.65f - n.Bright, 0f) * 0.4f;
                    break;
            }

            return n;
        }

        // The floor of a wood and the trees over it, as the air meets them: the trees take the sun, stop the wind, and give
        // off water all summer. (Trees on snow give off none of it, and stand darker than the snow under them.)
        private static GroundNature UnderTrees(GroundNature n)
        {
            float cover = Math.Min(Math.Max(n.Trees, 0f), 1f);
            n.Heats += (0.30f - n.Heats) * cover;
            n.Water += (0.75f - n.Water) * cover * (1f - n.Frozen);
            n.Rough += (1.00f - n.Rough) * cover;
            n.Dust *= 1f - cover;
            n.Bright += (0.12f + 0.18f * n.Frozen - n.Bright) * cover;
            return n;
        }

        private static GroundNature Held(GroundNature n)
        {
            n.Heats = Math.Min(Math.Max(n.Heats, 0f), 1f);
            n.Water = Math.Min(Math.Max(n.Water, 0f), 1f);
            n.Rough = Math.Min(Math.Max(n.Rough, 0f), 1f);
            n.Dust = Math.Min(Math.Max(n.Dust, 0f), 1f);
            n.Bright = Math.Min(Math.Max(n.Bright, 0f), 1f);
            n.Frozen = Math.Min(Math.Max(n.Frozen, 0f), 1f);
            n.Trees = Math.Min(Math.Max(n.Trees, 0f), 1f);
            return n;
        }

        // ---- what grows there ----------------------------------------------------------------------------------------

        // The game's thickest forests put a tree at six in ten of its planting spots: taken as ground wholly under trees.
        private const float FullForest = 0.6f;

        /// <summary>
        /// Adds one thing the planet's maker has put on a surface to what grows there. `type` is the game's sort of it
        /// (Tree, Bush, Forageable, VoxelMap, Bot), `name` its own name, `density` its share of the planting spots.
        ///
        /// The name is read first: makers of planets file rocks, aerials, bushes and giant mushrooms as trees, because
        /// trees are what the game draws furthest.
        /// </summary>
        public static void Count(ref GroundPlants plants, string type, string name, float density)
        {
            if (type == "Forageable" || type == "VoxelMap" || type == "Bot" || density <= 0f)
                return;

            bool tree = false, bush = false, fungus = false, stone = false, thing = false, grass = false;
            Tell(name, ref tree, ref bush, ref fungus, ref stone, ref thing, ref grass);
            if (!tree && !bush && !fungus && !stone && !thing)
            {
                // (Its name says nothing: the game's sort of it has to do, and if that says nothing either it is passed over.)
                Tell(type, ref tree, ref bush, ref fungus, ref stone, ref thing, ref grass);
                if (!tree && !bush && !fungus && !stone && !grass)
                    return;
            }

            // (The game's own names say what ground a plant stands on as well as what it is: RockGrassForestEdge is trees,
            // RockGrassFoliage is undergrowth. Stones are stones unless a word for a plant goes with them: StoneFoliage,
            // which is small stones, is the one that is both.)
            if (fungus)
                plants.Fungi += density;
            else if (thing && !tree && !bush)
                return;
            else if (stone && !tree && (!bush || !grass && type == "Bush" && name.StartsWith("Stone", StringComparison.Ordinal)))
                plants.Stones += density;
            else if (tree && !(bush && type != "Tree"))
                plants.Trees += density;
            else
                plants.Bushes += density;
        }

        private static void Tell(string name, ref bool tree, ref bool bush, ref bool fungus, ref bool stone, ref bool thing, ref bool grass)
        {
            foreach (string word in Cut(name))
            {
                switch (word)
                {
                    case "tree": case "trees": case "forest": case "forests": case "wood": case "woods": case "pine": case "pines": case "palm": case "palms": case "birch": case "oak": case "spruce": case "jungle":
                        tree = true;
                        break;
                    case "bush": case "bushes": case "foliage": case "shrub": case "shrubs": case "fern": case "ferns": case "flower": case "flowers": case "plant": case "plants": case "cactus": case "cacti": case "undergrowth":
                        bush = true;
                        break;
                    case "grass": case "grasses":
                        grass = true;
                        break;
                    case "shroom": case "shrooms": case "mushroom": case "mushrooms": case "fungus": case "fungi":
                        fungus = true;
                        break;
                    case "rock": case "rocks": case "stone": case "stones": case "boulder": case "boulders": case "pebble": case "pebbles": case "crystal": case "crystals":
                        stone = true;
                        break;
                    case "antenna": case "antennas": case "debris": case "wreck": case "wrecks": case "ruin": case "ruins": case "tower": case "towers": case "statue": case "bones":
                        thing = true;
                        break;
                }
            }
        }

        // What a surface is when only what grows on it can say: null if nothing does that would tell.
        private static GroundSurface FromPlants(GroundPlants plants)
        {
            float trees = Math.Min(plants.Trees / FullForest, 1f), fungi = Math.Min(plants.Fungi / FullForest, 1f);
            float grass = Math.Min(plants.Grass / 3f, 1f), bushes = Math.Min(plants.Bushes / 1f, 1f);
            if (Math.Max(Math.Max(trees, fungi), Math.Max(grass, bushes)) < 0.15f)
                return null;

            // The floor is soil, by as much as it is not grass or undergrowth.
            GroundNature soil = Find("soil").Nature, floor = GroundNature.Mix(soil, Find("grass").Nature, Math.Max(grass, trees * 0.5f));
            floor = GroundNature.Mix(floor, Find("scrub").Nature, 0.5f * bushes * (1f - trees));
            floor = GroundNature.Mix(floor, Find("fungus").Nature, fungi);
            floor.Trees = trees;

            var parts = new List<string>();
            if (fungi >= 0.15f)
                parts.Add("fungus");
            if (trees >= 0.15f)
                parts.Add(trees > 0.7f ? "forest" : trees > 0.35f ? "open forest" : "scattered trees");
            if (grass >= 0.3f && trees <= 0.7f)
                parts.Add(grass < 0.6f ? "thin grass" : "grass");
            if (bushes >= 0.4f && trees <= 0.7f && parts.Count < 2)
                parts.Add("scrub");
            return new GroundSurface { Called = parts.Count > 0 ? string.Join(" and ", parts) : "thin growth", Nature = floor, By = GroundEvidence.Plants };
        }

        // ---- the planet's own file --------------------------------------------------------------------------------------

        /// <summary>
        /// One line of a planet's file of overrides: which surfaces it is for (a name, in which * stands for anything),
        /// what they are in words, and any of the seven numbers set outright.
        /// </summary>
        internal sealed class Line
        {
            public string Name = "";
            public string Words = "";
            public readonly float[] Set = { float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN };
        }

        private static readonly string[] Names = { "heats", "water", "rough", "dust", "bright", "frozen", "trees" };

        /// <summary>
        /// Reads a planet's file of overrides. Anything after a # is a remark. Each other line is `name = words`, with or
        /// without numbers: `Green_05 = forest`, `Salt_Flats_* = salt, dust 0.2`, `Grass = water 0.3`. What cannot be read
        /// is named in `faults` and left out.
        /// </summary>
        public static List<Line> Read(string text, List<string> faults)
        {
            var lines = new List<Line>();
            int number = 0;
            foreach (string whole in (text ?? "").Replace("\r", "").Split('\n'))
            {
                number++;
                int remark = whole.IndexOf('#');
                string kept = (remark >= 0 ? whole.Substring(0, remark) : whole).Trim();
                if (kept.Length == 0)
                    continue;

                int equals = kept.IndexOf('=');
                string name = equals > 0 ? kept.Substring(0, equals).Trim() : "";
                if (name.Length == 0)
                {
                    faults.Add("line " + number + ": there is no `name = ...` in it");
                    continue;
                }

                var line = new Line { Name = name };
                var words = new List<string>();
                string[] told = kept.Substring(equals + 1).Split(new[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                for (int n = 0; n < told.Length; n++)
                {
                    // (A word for one of the numbers counts as that only with a number after it: "water" alone is open water.)
                    int which = Array.IndexOf(Names, told[n].ToLowerInvariant());
                    if (which >= 0 && n + 1 < told.Length && float.TryParse(told[n + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                    {
                        line.Set[which] = Math.Min(Math.Max(value, 0f), 1f);
                        n++;
                        continue;
                    }

                    Word known = Find(told[n].ToLowerInvariant());
                    if (known == null || (known.Weight <= 0f && known.State == State.None))
                        faults.Add("line " + number + ": \"" + told[n] + "\" is not a word for a kind of ground");
                    else
                        words.Add(told[n].ToLowerInvariant());
                }

                line.Words = string.Join(" ", words);
                bool sets = false;
                foreach (float value in line.Set)
                    sets |= !float.IsNaN(value);
                if (line.Words.Length > 0 || sets)
                    lines.Add(line);
                else
                    faults.Add("line " + number + ": it says nothing of \"" + name + "\" that can be used");
            }

            return lines;
        }

        // Whether a name is one a line is for: letter for letter whatever the case, with * for any run of letters.
        private static bool Fits(string name, string pattern)
        {
            int n = 0, p = 0, star = -1, from = 0;
            name = name.ToLowerInvariant();
            pattern = pattern.ToLowerInvariant();
            while (n < name.Length)
            {
                if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    from = n;
                }
                else if (p < pattern.Length && pattern[p] == name[n])
                {
                    p++;
                    n++;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    n = ++from;
                }
                else
                    return false;
            }

            while (p < pattern.Length && pattern[p] == '*')
                p++;
            return p == pattern.Length;
        }

        // ---- the whole of it ---------------------------------------------------------------------------------------------

        /// <summary>
        /// What a surface is like: from the planet's file, its name, what grows on it, its label, or failing all of them a
        /// middling nature, in that order.
        /// </summary>
        public static GroundSurface Resolve(string name, string label, GroundPlants plants, List<Line> overrides)
        {
            GroundSurface surface = null;
            Line line = null;
            if (overrides != null)
            {
                // (The last line that fits is the one that counts, so a line for one surface can stand under a line for many.)
                foreach (Line one in overrides)
                    if (Fits(name ?? "", one.Name))
                        line = one;
            }

            Said said = null;
            List<State> states = null;
            if (line != null && line.Words.Length > 0)
            {
                said = Listen(line.Words);
                if (said.Weight > 0f)
                    surface = From(said, GroundEvidence.Override, "the planet's file: " + line.Words);
                else
                    states = said.States;       // (it only says dry, or bare: of whatever the rest of the evidence makes it)
            }

            if (surface == null)
            {
                Said named = Listen(name);
                if (named.Weight > 0f)
                    surface = From(named, GroundEvidence.Name, "the words " + string.Join(", ", named.Read));
                else if (named.States.Count > 0 && states == null)
                    states = named.States;      // (Green_02_bare: bare, but not bare what)
                if (surface == null && plants.Known)
                {
                    surface = FromPlants(plants);
                    if (surface != null)
                        surface.Why = "what grows there: " + Says(plants);
                }

                if (surface == null)
                {
                    Said labelled = Listen(label);
                    if (labelled.Weight > 0f)
                        surface = From(labelled, GroundEvidence.Label, "the game's label " + label);
                }

                if (surface == null)
                {
                    surface = new GroundSurface
                    {
                        Called = "unknown ground", By = GroundEvidence.None, Why = "nothing says what it is",
                        Nature = new GroundNature { Heats = 0.6f, Water = 0.35f, Rough = 0.45f, Dust = 0.15f, Bright = 0.22f }
                    };
                }

                if (states != null)
                {
                    foreach (State state in states)
                    {
                        surface.Nature = Put(surface.Nature, state, true);
                        surface.Called = Called(state) + " " + surface.Called;
                    }

                    if (line != null && line.Words.Length > 0)
                        surface.By = GroundEvidence.Override;
                }
            }

            surface.Name = name ?? "?";
            surface.Label = label ?? "";
            Planted(surface, plants);
            surface.Nature = Held(UnderTrees(surface.Nature));

            if (line != null)
            {
                bool sets = false;
                foreach (float value in line.Set)
                    sets |= !float.IsNaN(value);
                if (sets)
                {
                    GroundNature n = surface.Nature;
                    n.Heats = Or(line.Set[0], n.Heats);
                    n.Water = Or(line.Set[1], n.Water);
                    n.Rough = Or(line.Set[2], n.Rough);
                    n.Dust = Or(line.Set[3], n.Dust);
                    n.Bright = Or(line.Set[4], n.Bright);
                    n.Frozen = Or(line.Set[5], n.Frozen);
                    n.Trees = Or(line.Set[6], n.Trees);
                    surface.Nature = n;
                    surface.Why += (line.Words.Length > 0 ? ", with" : "; the planet's file sets") + " numbers of its own";
                    surface.By = GroundEvidence.Override;
                }
            }

            return surface;
        }

        private static float Or(float set, float otherwise)
        {
            return float.IsNaN(set) ? otherwise : set;
        }

        private static string Called(State state)
        {
            switch (state)
            {
                case State.Dark: return "black";
                case State.Light: return "pale";
                default: return state.ToString().ToLowerInvariant();
            }
        }

        // A surface from what words say of it.
        private static GroundSurface From(Said said, GroundEvidence by, string why)
        {
            GroundNature nature = said.Nature;
            bool grows = false;
            foreach (string thing in said.Things)
                grows |= thing == "grass" || thing == "grassland" || thing == "dry grassland" || thing == "forest" || thing == "jungle" || thing == "moss" || thing == "scrub" || thing == "ferns" || thing == "leaf litter" || thing == "palms";
            foreach (State state in said.States)
                nature = Put(nature, state, grows);

            var text = new StringBuilder();
            foreach (State state in said.States)
                if (state != State.Arid && state != State.Damp && (state != State.Old || grows))
                    text.Append(Called(state)).Append(' ');
            // (A thing said twice over, as in DesertDunes or rocky mountain, is said once.)
            List<string> like = said.Like, things = said.Things;
            for (int n = 0; n < like.Count; n++)
                if (things.Count > 0 || n < like.Count - 1)
                    text.Append(like[n] == "puddle" ? "puddled" : like[n]).Append(' ');
            text.Append(things.Count > 0 ? string.Join(" and ", things) : like.Count > 0 ? Alone(like[like.Count - 1]) : "");
            return new GroundSurface { Called = text.ToString().Trim(), Nature = nature, By = by, Why = why };
        }

        // What ground is called when its name only says what it is like.
        private static string Alone(string like)
        {
            switch (like)
            {
                case "icy": return "ice";
                case "snowy": return "snow";
                case "sandy": return "sand";
                case "rocky": return "rock";
                case "grassy": return "grass";
                case "muddy": return "mud";
                case "puddle": return "puddles";
                case "mossy": return "moss";
                case "swampy": return "swamp";
                case "dusty": return "dust";
                case "salty": return "salt";
                case "ashen": return "ash";
                case "wooded": return "forest";
                case "mouldy": return "fungus";
                case "volcanic": return "volcanic rock";
                case "flowery": return "flowers";
                case "martian": return "martian soil";
                case "lunar": return "lunar soil";
                default: return like;
            }
        }

        // What its maker has growing on a surface, laid over what the surface is. Trees are believed as they are
        // planted. A name that says trees where none are planted, on a planet whose maker does plant them, is believed
        // by half: it is a meadow with the look of a wood.
        private static void Planted(GroundSurface surface, GroundPlants plants)
        {
            if (!plants.Known)
                return;

            GroundNature n = surface.Nature;
            float trees = Math.Min(plants.Trees / FullForest, 1f), named = n.Trees;
            if (surface.By != GroundEvidence.Override)
                n.Trees = Math.Max(trees, 0.5f * named);
            else
                n.Trees = Math.Max(trees, named);

            // Undergrowth and loose rocks hold the wind, and undergrowth holds the dust down; giant mushrooms stand like trees, with no shade to speak of.
            float bushes = Math.Min(plants.Bushes, 1f) * 0.5f, stones = Math.Min(plants.Stones / FullForest, 1f) * 0.5f, fungi = Math.Min(plants.Fungi / FullForest, 1f) * 0.6f;
            n.Rough += Math.Max(0.65f - n.Rough, 0f) * bushes;
            n.Dust *= 1f - 0.6f * bushes;
            n.Rough += Math.Max(0.65f - n.Rough, 0f) * stones;
            n.Rough += Math.Max(0.85f - n.Rough, 0f) * fungi;
            surface.Nature = n;

            if (surface.By == GroundEvidence.Plants)
                return;
            if (trees > 0.7f)
                surface.Called += surface.Called.Contains("forest") ? "" : " under forest";
            else if (trees > 0.15f)
                surface.Called += surface.Called.Contains("forest") ? ", open" : " with trees";
            if (trees > 0.15f)
                surface.Why += "; with what grows there: " + Says(plants);
        }

        private static string Says(GroundPlants plants)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            var parts = new List<string>();
            if (plants.Trees > 0.005f)
                parts.Add("trees " + plants.Trees.ToString("0.##", c));
            if (plants.Bushes > 0.005f)
                parts.Add("undergrowth " + plants.Bushes.ToString("0.##", c));
            if (plants.Fungi > 0.005f)
                parts.Add("giant mushrooms " + plants.Fungi.ToString("0.##", c));
            if (plants.Grass > 0.005f)
                parts.Add("grass " + plants.Grass.ToString("0.#", c) + " blades a square metre");
            if (plants.Stones > 0.005f)
                parts.Add("loose rocks " + plants.Stones.ToString("0.##", c));
            return parts.Count > 0 ? string.Join(", ", parts) : "nothing";
        }
    }
}
