using System;
using System.Reflection;
using HarmonyLib;
using Sandbox.Definitions;
using VRage.Game;

namespace WeatherSurfaces
{
    /// <summary>
    /// Light in lying snow: what the lighting (Shaders\SnowLight.hlsli) and the drawing of the ground have to know for it.
    ///
    /// The lighting cannot tell snow by its look: ice, pale rock and white paint have the same colour. So each surface says what it is as it is drawn (WS_MarkSnow,
    /// Overlay.hlsli): the snow this plugin lays by how much of it lies there, and the planet's own snow by the material of the ground. For that each of the game's ground
    /// materials is told here whether it is snow, in a number of its constants that the game's own shaders never read.
    ///
    /// Nothing of it is done, and nothing is marked, while all three settings are at 0.
    /// </summary>
    internal static class SnowGround
    {
        private const int LookEvery = 120;      // frames between two looks at whether the game has filled its table of materials anew
        private static bool _sought, _failed;
        private static FieldInfo _table, _dirty, _simple, _standard, _spare;
        private static MethodInfo _again;
        private static int _wait;

        /// <summary>Whether any of the three is asked for just now (drawing thread; the lighting takes the shader that can do it by this).</summary>
        internal static bool Wanted { get; private set; }

        /// <summary>For the status page: how many of the game's ground materials are taken for snow.</summary>
        internal static string Said = "Planet snow: not looked for yet.";

        /// <summary>The numbers of it for the shaders (ws_snowLight), once a frame on the drawing thread.</summary>
        internal static unsafe void Fill(float* f, Resolved use)
        {
            Wanted = use.SnowLightOurs > 0f || use.SnowLightPlanet > 0f || use.SnowLightSparkle > 0f;
            f[0] = use.SnowLightOurs;
            f[1] = use.SnowLightPlanet;
            // (Crystals on snow that thaws are rounded, and glint less: all of it under a degree of frost, a quarter from two degrees above.)
            f[2] = use.SnowLightSparkle * Crystals(WeatherMap.HereWarmth);
            f[3] = Wanted ? 1f : 0f;
            if (Wanted && !_failed && --_wait <= 0)
            {
                _wait = LookEvery;
                Mark();
            }
        }

        internal static float Crystals(float warmth) => Math.Min(Math.Max(1f - (warmth + 1f) * 0.25f, 0.25f), 1f);

        // Tells the game's materials whether they are snow. The table is the game's own; it is filled when a world is loaded, and read again for the card where it is marked as changed.
        private static void Mark()
        {
            try
            {
                if (!_sought)
                {
                    _sought = true;
                    Type materials = AccessTools.TypeByName("VRageRender.MyVoxelMaterials");
                    _table = materials == null ? null : AccessTools.Field(materials, "Table");
                    _dirty = materials == null ? null : AccessTools.Field(materials, "m_dirtyMaterials");
                    Type one = _table?.FieldType.GetElementType();
                    _simple = one == null ? null : AccessTools.Field(one, "SimpleTilingSetup");
                    _standard = one == null ? null : AccessTools.Field(one, "StandardTilingSetup");
                    _spare = _simple == null ? null : AccessTools.Field(_simple.FieldType, "_padding1");
                    _again = _dirty == null ? null : AccessTools.Method(_dirty.FieldType, "Add", new[] { typeof(int) });
                    if (_standard == null || _spare == null || _spare.FieldType != typeof(float) || _again == null)
                        throw new MissingMemberException("the game's table of ground materials is not as expected");
                }

                MyDefinitionManager definitions = MyDefinitionManager.Static;
                if (!(_table.GetValue(null) is Array table) || definitions == null)
                    return;
                object dirty = _dirty.GetValue(null);
                int snow = 0, told = 0;
                for (int n = 0; n < table.Length && n < 255; n++)
                {
                    MyVoxelMaterialDefinition material = definitions.GetVoxelMaterialDefinition((byte)n);
                    float share = material == null ? 0f : GroundWords.SnowShare(material.Id.SubtypeName, material.MaterialTypeName);
                    snow += share > 0f ? 1 : 0;
                    object one = table.GetValue(n), simple = _simple.GetValue(one);
                    if ((float)_spare.GetValue(simple) == share)
                        continue;
                    object standard = _standard.GetValue(one);
                    _spare.SetValue(simple, share);
                    _spare.SetValue(standard, share);
                    _simple.SetValue(one, simple);
                    _standard.SetValue(one, standard);
                    table.SetValue(one, n);
                    _again.Invoke(dirty, new object[] { n });
                    told++;
                }

                Said = "Planet snow: " + snow + " of " + table.Length + " ground materials.";
                if (told > 0)
                    Plugin.Log(Said);
            }
            catch (Exception ex)
            {
                _failed = true;
                Said = "Planet snow: cannot be told from other ground (" + ex.Message + ").";
                Plugin.Log(Said + " Light in planet snow does nothing.");
            }
        }
    }
}
