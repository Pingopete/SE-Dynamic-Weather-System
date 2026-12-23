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
        private static readonly float[] Shares = new float[255];         // how much of each is snow, by its name
        private static readonly MyVoxelMaterialDefinition[] SharesOf = new MyVoxelMaterialDefinition[255];

        /// <summary>Whether any of the three is asked for just now (drawing thread; the lighting takes the shader that can do it by this).</summary>
        internal static bool Wanted { get; private set; }

        /// <summary>For the log: how many of the game's ground materials are taken for snow.</summary>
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

        private static void Seek()
        {
            if (_sought)
                return;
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

        // One material's own number, where it is not that already; and the game is told to send the material to the card again.
        private static bool Write(Array table, object dirty, int n, float share)
        {
            object one = table.GetValue(n), simple = _simple.GetValue(one);
            if ((float)_spare.GetValue(simple) == share)
                return false;
            object standard = _standard.GetValue(one);
            _spare.SetValue(simple, share);
            _spare.SetValue(standard, share);
            _simple.SetValue(one, simple);
            _standard.SetValue(one, standard);
            table.SetValue(one, n);
            _again.Invoke(dirty, new object[] { n });
            return true;
        }

        /// <summary>For SelfTest: the number is written into a table of the game's own kind, there and nowhere else, once.</summary>
        internal static string Test()
        {
            Assembly.Load("VRage.Render11");
            Seek();
            Type kind = _table.FieldType.GetElementType();
            Array table = Array.CreateInstance(kind, 3);
            FieldInfo scale = AccessTools.Field(_simple.FieldType, "TilingScale");
            object own = Activator.CreateInstance(kind), tiling = _simple.GetValue(own);
            scale.SetValue(tiling, 7f);
            _simple.SetValue(own, tiling);
            table.SetValue(own, 1);
            var dirty = new System.Collections.Generic.HashSet<int>();
            bool first = Write(table, dirty, 1, 1f), again = Write(table, dirty, 1, 1f), none = Write(table, dirty, 2, 0f);
            object now = table.GetValue(1), simple = _simple.GetValue(now);
            return first && !again && !none && dirty.Count == 1 && dirty.Contains(1) && (float)_spare.GetValue(simple) == 1f && (float)_spare.GetValue(_standard.GetValue(now)) == 1f && (float)scale.GetValue(simple) == 7f
                && _dirty.FieldType == dirty.GetType() ? null : "a material's number did not land as it should";
        }

        // Tells the game's materials whether they are snow. The table is the game's own; it is filled when a world is loaded, and read again for the card where it is marked as changed.
        private static void Mark()
        {
            try
            {
                Seek();
                MyDefinitionManager definitions = MyDefinitionManager.Static;
                if (!(_table.GetValue(null) is Array table) || definitions == null)
                    return;
                object dirty = _dirty.GetValue(null);
                int snow = 0, told = 0;
                for (int n = 0; n < table.Length && n < 255; n++)
                {
                    // (A name is read once: all of them take a while, and this is the drawing thread.)
                    MyVoxelMaterialDefinition material = definitions.GetVoxelMaterialDefinition((byte)n);
                    if (!ReferenceEquals(material, SharesOf[n]))
                    {
                        SharesOf[n] = material;
                        Shares[n] = material == null ? 0f : GroundWords.SnowShare(material.Id.SubtypeName, material.MaterialTypeName);
                    }

                    float share = Shares[n];
                    snow += share > 0f ? 1 : 0;
                    if (!Write(table, dirty, n, share))
                        continue;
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
