using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The lamps near the camera, for glints in rain drops on glass.
    ///
    /// The game draws glass in a stage that is never told about lamps, spotlights or the suit light
    /// (those are applied afterwards, to solid surfaces only), so water on a pane had nothing to
    /// catch but the sky and the sun, and at night nothing at all. This gathers a handful of lamps
    /// on the game side and hands them to the overlay shader: the player's suit light, and the
    /// nearest and brightest lighting blocks on the tracked grids.
    ///
    /// There are no shadows in this: a lamp behind a wall still glints in a drop that is within
    /// its reach. Reach is kept short for that reason.
    /// </summary>
    internal static class Lights
    {
        public const int Max = 8;
        private const float Near = 25f;     // lamps further from the camera than this are left out

        public struct Lamp
        {
            public Vector3D Place;
            public float Range;
            public Vector3 Color;   // colour times strength
            public float Cone;      // cosine of the half-angle of its beam; -1 for a lamp that shines all round
            public Vector3 Aim;     // which way a beam points
            public float Wide;      // how wide it looks, as an angle, if that is not to go by how far off it is (0: it is a lamp, and does); for lightning
        }

        private static readonly object Sync = new object();
        private static readonly Lamp[] Shared = new Lamp[Max];
        private static int _sharedCount;

        private static readonly Lamp[] Working = new Lamp[Max];
        private static readonly MyLightingBlock[] Blocks = new MyLightingBlock[Max - 1];
        private static readonly float[] Scores = new float[Max - 1];
        private static readonly List<MyCubeGrid> Grids = new List<MyCubeGrid>();
        private static int _blockCount, _tick;

        /// <summary>For the menu.</summary>
        public static string Status = "Lamps for glints: none.";

        /// <summary>Game thread, every update.</summary>
        public static void UpdateGame()
        {
            try
            {
                var camera = MySector.MainCamera;
                MySession session = MySession.Static;
                // (Wanted for glints in drops on glass, and for the rain seen falling, which the lamps light as it passes through their beams: either is enough.)
                bool glints = WeatherState.RainGlint > 0f && WeatherState.Type == WeatherState.TypeRain && WeatherState.Intensity > 0f;
                bool falling = WeatherState.RainStreaksAround > 0f;
                if (camera == null || session == null || !(glints || falling))
                {
                    lock (Sync)
                        _sharedCount = 0;
                    _blockCount = 0;
                    Status = "Lamps for glints: none.";
                    return;
                }

                // Which lighting blocks: looked for twice a second. Where they are: every update, so
                // lamps on a moving ship stay on the ship.
                if (_tick++ % 30 == 0)
                    FindBlocks(camera.Position);

                int count = 0;
                MyCharacter character = session.LocalCharacter;
                if (character != null && character.LightEnabled && !character.Closed)
                {
                    MatrixD head = character.GetHeadMatrix(true);
                    Working[count++] = new Lamp
                    {
                        Place = head.Translation + head.Forward * 0.15,
                        Range = 40f,
                        Color = new Vector3(1f, 0.97f, 0.92f),
                        Cone = 0.80f,
                        Aim = (Vector3)head.Forward,
                    };
                }

                for (int i = 0; i < _blockCount && count < Max; i++)
                {
                    MyLightingBlock block = Blocks[i];
                    if (block == null || block.Closed || !block.IsWorking)
                        continue;

                    MatrixD world = block.WorldMatrix;
                    bool beam = block is MyReflectorLight;
                    float strength = MathHelper.Clamp(block.Intensity / 4f, 0.1f, 3f);
                    Working[count++] = new Lamp
                    {
                        Place = block.PositionComp.WorldAABB.Center,
                        Range = Math.Max(beam ? block.ReflectorRadius : block.Radius, 1f),
                        Color = block.Color.ToVector3() * strength,
                        Cone = beam ? 0.75f : -1f,
                        Aim = (Vector3)world.Forward,
                    };
                }

                lock (Sync)
                {
                    Array.Copy(Working, Shared, count);
                    _sharedCount = count;
                }

                // (For the menu alone: put together only while it is open, not at every update as it was.)
                if (WsMenu.IsOpen)
                    Status = "Lamps for glints: " + count + (character != null && character.LightEnabled ? " (suit light and " + (count - 1) + " on grids)." : " on grids.");
            }
            catch (Exception ex)
            {
                lock (Sync)
                    _sharedCount = 0;
                Status = "Lamps for glints: stopped (" + ex.Message + ").";
            }
        }

        // The working lighting blocks nearest the camera, the brighter and nearer first.
        private static void FindBlocks(Vector3D camera)
        {
            int found = 0;
            Grids.Clear();
            Scene.GetTrackedGrids(Grids);
            foreach (MyCubeGrid grid in Grids)
            {
                foreach (MyCubeBlock fat in grid.GetFatBlocks())
                {
                    var block = fat as MyLightingBlock;
                    if (block == null || block.Closed || !block.IsWorking)
                        continue;

                    double away = Vector3D.Distance(block.PositionComp.WorldAABB.Center, camera);
                    if (away > Near)
                        continue;

                    float score = block.Intensity * Math.Max(block.Radius, block.ReflectorRadius) / (1f + (float)(away * away));

                    // Keep the list in order of score, best first; drop the worst when it is full.
                    int at = found;
                    while (at > 0 && Scores[at - 1] < score)
                        at--;
                    if (at >= Blocks.Length)
                        continue;

                    int last = Math.Min(found, Blocks.Length - 1);
                    for (int i = last; i > at; i--)
                    {
                        Blocks[i] = Blocks[i - 1];
                        Scores[i] = Scores[i - 1];
                    }

                    Blocks[at] = block;
                    Scores[at] = score;
                    if (found < Blocks.Length)
                        found++;
                }
            }

            for (int i = found; i < Blocks.Length; i++)
                Blocks[i] = null;
            _blockCount = found;
            Grids.Clear();
        }

        /// <summary>Render thread: the lamps as last gathered. Returns how many.</summary>
        public static int Copy(Lamp[] into)
        {
            lock (Sync)
            {
                Array.Copy(Shared, into, _sharedCount);
                return _sharedCount;
            }
        }

        public static void Reset()
        {
            lock (Sync)
                _sharedCount = 0;
            _blockCount = 0;
            Array.Clear(Blocks, 0, Blocks.Length);
        }
    }
}
