using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.ModAPI.Ingame;

namespace WeatherSurfaces
{
    /// <summary>
    /// For hunting a hitch that turned out to be a programmable block's script: lists the
    /// programmable blocks in the world by how long each one's last run took, with where each is
    /// and whether it is switched on. Called right after a stall, when the culprit's last run is
    /// the stall itself. A few times a load, then no more.
    /// </summary>
    internal static class Scripts
    {
        private static readonly FieldInfo Runtime = AccessTools.Field(typeof(MyProgrammableBlock), "m_runtime");
        private static int _logged;

        public static void LogSlowest()
        {
            if (_logged >= 3 || Runtime == null)
                return;

            _logged++;
            try
            {
                var found = new List<KeyValuePair<double, string>>();
                foreach (var entity in MyEntities.GetEntities())
                {
                    var grid = entity as MyCubeGrid;
                    if (grid == null || grid.Closed)
                        continue;

                    foreach (MyCubeBlock fat in grid.GetFatBlocks())
                    {
                        var block = fat as MyProgrammableBlock;
                        if (block == null)
                            continue;

                        var runtime = Runtime.GetValue(block) as IMyGridProgramRuntimeInfo;
                        double ms = runtime != null ? runtime.LastRunTimeMs : 0.0;
                        string how = runtime != null ? runtime.UpdateFrequency.ToString() : "?";
                        found.Add(new KeyValuePair<double, string>(ms,
                            "\"" + block.CustomName + "\" on \"" + grid.DisplayName + "\": last run " + ms.ToString("0.0", CultureInfo.InvariantCulture)
                            + " ms, " + (block.Enabled ? "switched ON" : "switched off") + (block.IsWorking ? ", working" : ", not working") + ", runs itself: " + how));
                    }
                }

                found.Sort((a, b) => b.Key.CompareTo(a.Key));
                var text = new StringBuilder("Hitch: programmable blocks in the world, slowest last run first (" + found.Count + " in all):");
                for (int i = 0; i < found.Count && i < 12; i++)
                    text.Append("\n    ").Append(found[i].Value);
                Plugin.Log(text.ToString());
            }
            catch (Exception ex)
            {
                Plugin.Log("Hitch: could not list the programmable blocks (" + ex.Message + ").");
            }
        }
    }
}
