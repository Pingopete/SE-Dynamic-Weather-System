using System;
using System.IO;

namespace WeatherSurfaces
{
    /// <summary>
    /// Where the game keeps its data, found by the game's own rule (MyCommonProgramStartup.GetAppDataPath): the folder that is named
    /// after -appdata on its command line, and otherwise %APPDATA%\SpaceEngineers.
    ///
    /// Nearly all of the plugin asks the game for it (MyFileSystem.UserDataPath). Two things took the player's own folder whatever
    /// the game had been told: the place the swappable logic is loaded from, and the report of a hot reload that hangs. Both
    /// are needed where the game may not be there to be asked. With them here, -appdata is the one switch by which a game
    /// started for a test (tools\game-test.ps1) has a folder of its own for everything, and nothing of the player's is read or
    /// written.
    /// </summary>
    internal static class DataFolder
    {
        /// <summary>The folder the game was given on its command line, or null: it uses the player's own. Nobody but a test gives one.</summary>
        public static readonly string Given = Read(Environment.GetCommandLineArgs());

        /// <summary>The game's data folder.</summary>
        public static string Whole => Given ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers");

        /// <summary>The plugin's own folder in it.</summary>
        public static string Weather => Path.Combine(Whole, "WeatherSurfaces");

        /// <summary>The folder that a command line names, or null. (The same as the game does with it, word for word.)</summary>
        internal static string Read(string[] args)
        {
            int at = Array.IndexOf(args, "-appdata") + 1;
            if (at == 0)
                at = Array.IndexOf(args, "--appdata") + 1;
            if (at == 0 || args.Length <= at || args[at].StartsWith("-"))
                return null;
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(args[at]));
        }
    }
}
