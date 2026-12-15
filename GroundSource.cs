using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.Engine.Voxels.Planet;
using Sandbox.Game.Entities;
using Sandbox.Game.WorldEnvironment.Definitions;
using VRage;
using VRage.Game;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// Where the ground survey (Survey.cs) gets its spots from: the planet itself, in the game (PlanetGround), or, for
    /// the tools, whatever tells it (ToldGround).
    /// </summary>
    internal abstract class GroundSource
    {
        public long Key;                        // the game's number for the planet
        public string Name = "?", Kind = "?";
        public float Radius;                    // the planet's average radius, metres

        /// <summary>
        /// One spot, for the way to it from the planet's middle: how far from the middle its ground lies (metres), how
        /// steep it is (metres up for a metre along), and a number for what it is made of and what grows there. The
        /// same number is always the same surface.
        /// </summary>
        public abstract void Ask(Vector3 way, out float height, out float steep, out long surface);

        /// <summary>The surface with that number, made out by the words and the planet's file of overrides as they are now.</summary>
        public abstract GroundSurface Make(long surface, List<GroundWords.Line> overrides);
    }

    /// <summary>
    /// The ground of a planet in the game, by the game's own question for a spot's material. Game thread.
    ///
    /// A surface's number has the material's own number in its lowest eight bits, then the part of the planet (the game
    /// calls it the biome), and then one bit for each of the maker's sowings that apply there. So the same grass with
    /// trees on it and without them are two surfaces.
    /// </summary>
    internal sealed class PlanetGround : GroundSource
    {
        public readonly MyPlanet Planet;

        private readonly MyPlanetMaterialProvider _ask;
        private readonly float _above;          // how far out the questions are asked from: over the highest ground
        private readonly Vector3 _middle;       // of the planet's block of voxels, from its corner
        private readonly Dictionary<MyBiomeMaterial, List<MyEnvironmentItemMapping>> _sown;     // what the planet's maker has growing where
        private readonly float _thick;          // how thick that is sown, against the game's usual planting
        private readonly bool _planted;         // there are trees somewhere on this planet

        private const int MostSowings = 40;     // that one spot's number has room for

        public PlanetGround(MyPlanet planet)
        {
            Planet = planet;
            Key = planet.EntityId;
            Name = planet.StorageName ?? "?";
            Radius = planet.AverageRadius;
            _ask = planet.Provider?.Material ?? throw new InvalidOperationException("the planet has no maker of its ground to ask");
            _above = planet.MaximumRadius + 10f;
            _middle = planet.SizeInMetresHalf;

            MyPlanetGeneratorDefinition made = planet.Generator;
            if (made == null)
                return;
            Kind = made.Id.SubtypeName;
            if (!(made.EnvironmentDefinition is MyProceduralEnvironmentDefinition plants))
                return;

            _sown = plants.MaterialEnvironmentMappings;
            _thick = (float)(plants.ItemDensity / 0.0034);      // (0.0034 to the square metre is what the game takes for a planet that does not say)
            var any = new GroundPlants();
            if (plants.Items != null)
            {
                foreach (MyRuntimeEnvironmentItemInfo item in plants.Items)
                    Count(ref any, item);
            }

            _planted = any.Trees > 0f;
        }

        private static void Count(ref GroundPlants plants, MyRuntimeEnvironmentItemInfo item)
        {
            if (item != null)
                GroundWords.Count(ref plants, item.Type != null ? item.Type.Name : "", item.Subtype.String, item.Density);
        }

        // The game is asked from over the highest ground, and answers for the ground under that: the top layer of it, and its
        // height. It is asked in the way that works everything out afresh, as the model's own reading is and for the same reason.
        public override void Ask(Vector3 way, out float height, out float steep, out long surface)
        {
            Vector3 spot = way * _above + _middle;
            _ask.GetMaterialForPositionDebug(ref spot, out MyPlanetStorageProvider.SurfacePropertiesExtended found);
            height = found.GroundHeight;
            float cos = MathHelper.Clamp(found.Slope, 0.05f, 1f);       // (the game gives the cosine of the slope)
            steep = (float)Math.Sqrt(1f / (cos * cos) - 1f);

            MyVoxelMaterialDefinition material = found.Material;
            surface = -1L;
            if (material == null)
                return;

            // Which of the maker's sowings apply here, by the game's own test of them, given what the game gives it.
            long sown = 0L;
            if (_sown != null && _sown.TryGetValue(new MyBiomeMaterial(found.BiomeValue, material.Index), out List<MyEnvironmentItemMapping> sowings))
            {
                for (int n = 0; n < sowings.Count && n < MostSowings; n++)
                    if (sowings[n].Valid && sowings[n].Rule.Check(found.HeightRatio, found.Latitude, found.Longitude, found.Slope))
                        sown |= 1L << n;
            }

            // (Where nothing is sown it does not matter which part of the planet it is.)
            surface = sown == 0L ? material.Index : material.Index | ((long)found.BiomeValue << 8) | (sown << 16);
        }

        public override GroundSurface Make(long surface, List<GroundWords.Line> overrides)
        {
            MyVoxelMaterialDefinition material = surface < 0L ? null : MyDefinitionManager.Static.GetVoxelMaterialDefinition((byte)(surface & 0xFF));
            if (material == null)
                return GroundWords.Resolve("?", "", new GroundPlants(), overrides);

            var plants = new GroundPlants { Known = _planted };
            MyRenderFoliageData? foliage = material.RenderParams.Foliage;
            if (foliage.HasValue && foliage.Value.Type == MyFoliageType.Grass)
                plants.Grass = foliage.Value.Density;

            long sown = surface >> 16;
            if (sown != 0L && _sown != null && _sown.TryGetValue(new MyBiomeMaterial((byte)((surface >> 8) & 0xFF), material.Index), out List<MyEnvironmentItemMapping> sowings))
            {
                // (Where several sowings apply the game takes one of them by chance for each thing it plants: so the average of them.)
                int apply = 0;
                var all = new GroundPlants();
                for (int n = 0; n < sowings.Count && n < MostSowings; n++)
                {
                    if ((sown & (1L << n)) == 0L || sowings[n].Samplers.Length == 0)
                        continue;
                    apply++;
                    foreach (MyRuntimeEnvironmentItemInfo item in sowings[n].Samplers[0])       // (the first of them has every item in it, and a null for "nothing here")
                        Count(ref all, item);
                }

                float share = _thick / Math.Max(apply, 1);
                plants.Trees = all.Trees * share;
                plants.Bushes = all.Bushes * share;
                plants.Fungi = all.Fungi * share;
                plants.Stones = all.Stones * share;
            }

            return GroundWords.Resolve(material.Id.SubtypeName, material.MaterialTypeName, plants, overrides);
        }
    }

    /// <summary>
    /// Outside the game: spots told by somebody else. tools\survey-list.ps1 works them out from a planet's own map files
    /// by the game's rules, so the whole of the survey can be run and looked at with no game.
    /// </summary>
    internal sealed class ToldGround : GroundSource
    {
        internal delegate void Teller(Vector3 way, out float height, out float steep, out long surface);

        public Teller Told;
        public Func<long, List<GroundWords.Line>, object> Made;     // (gives a GroundSurface; a tool has no name for the class)

        public override void Ask(Vector3 way, out float height, out float steep, out long surface)
        {
            Told(way, out height, out steep, out surface);
        }

        public override GroundSurface Make(long surface, List<GroundWords.Line> overrides)
        {
            return (GroundSurface)Made(surface, overrides);
        }
    }
}
