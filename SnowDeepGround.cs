using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sandbox.Definitions;
using VRage.Game;
using SharpDX.Direct3D11;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// 3D snow, ground: how high the ground that the game draws stands, from straight above. This is the side the rest of the snow sees; the work is in SnowBed.cs (the squares and what is drawn when),
    /// SnowBed.Pieces.cs (the game's own pieces of ground) and SnowBed.Test.cs (the squares held against the game's picture, in play).
    /// </summary>
    internal static partial class SnowDeepGround
    {
        /// <summary>SnowGroundAt and SnowMarkAt (Shaders\SnowDeep.hlsli has their shape), or null.</summary>
        internal static ShaderResourceView View, MarkView;

        internal static bool MadeUp;            // (outside the game only: the squares are SnowDeepStubs.cs's, or a check's own)
        private static int _laid;
        private static int _own;                // how many of the game's ground materials have been asked whether they are snow
        private static MyVoxelMaterialDefinition _first;

        /// <summary>The ground round the camera is known out to where the sheet ends, or as far as there is any.</summary>
        // (The five squares' numbers in the frame outside the game may be made up: SnowDeepStubs.cs. Then the views are not of this part.)
        internal static bool Ready => View != null && MarkView != null && (!ReferenceEquals(View, SnowBed.High) || SnowBed.Whole);

        /// <summary>For the status line, a few words.</summary>
        internal static string Status => SnowBed.Status();

        internal static void Shaders(List<string[]> into) => SnowBed.Shaders(into);

        /// <summary>This part's own rows of the numbers.</summary>
        internal static void Fill(ref SnowNumbers numbers, SnowFrame frame)
        {
            Vector4[] squares = SnowBed.Squares;
            numbers.Ground0 = squares[0];
            numbers.Ground1 = squares[1];
            numbers.Ground2 = squares[2];
            numbers.Ground3 = squares[3];
            numbers.Ground4 = squares[4];
        }

        /// <summary>Once a frame, drawing thread, immediate context, before the game draws: the squares go along with the camera, and where a piece of ground has come, gone or been dug they are drawn anew.</summary>
        internal static void Step(Device device, DeviceContext context, SnowFrame frame)
        {
            if (MadeUp)
                return;
            if (_laid != frame.Laid)
            {
                _laid = frame.Laid;
                SnowBed.Lay(new SnowBed.LevelFrame { At = frame.Origin, East = frame.East, North = frame.North, Up = frame.Up });
            }

            if (!Own())
                return;
            bool whole = SnowBed.Whole;
            SnowBed.Update(device, context, frame.Camera, frame.Middle);
            UnderEye(device, context, frame);
            View = SnowBed.High;
            MarkView = SnowBed.Mark;
            if (whole)
                foreach (SnowBed.Box box in SnowBed.Changed)
                    SnowDeep.Touched(new Vector2(box.X0, box.Y0), new Vector2(box.X1, box.Y1));
            else if (SnowBed.Whole)
                SnowDeep.Touched(new Vector2(-1e5f), new Vector2(1e5f));
        }

        // Which of the game's ground materials are snow: by the same words as for the light in it (SnowGround.cs). Some in each frame, as reading a name takes a while; again only for another world's.
        private static bool Own()
        {
            MyDefinitionManager definitions = MyDefinitionManager.Static;
            if (definitions == null)
                return false;
            MyVoxelMaterialDefinition first = definitions.GetVoxelMaterialDefinition(0);
            if (!ReferenceEquals(first, _first))
            {
                _first = first;
                _own = 0;
            }

            for (int n = 0; n < 16 && _own < 255; n++, _own++)
            {
                MyVoxelMaterialDefinition material = definitions.GetVoxelMaterialDefinition((byte)_own);
                SnowBed.Own((byte)_own, material != null && GroundWords.SnowShare(material.Id.SubtypeName, material.MaterialTypeName) > 0.5f);
            }

            return _own == 255;
        }

        /// <summary>When the game has drawn all that is solid and before the sheet goes over it: a few points of its picture are held against the squares.</summary>
        internal static void Hold(DeviceContext context, SnowFrame frame)
        {
            ShaderResourceView depth = ShelterFeed.SceneDepth();
            ShelterFeed.SceneSurfaces(out ShaderResourceView faces, out ShaderResourceView _);
            SnowBed.Ask(context, depth, faces, frame, SnowDeep.Numbers);
        }

        /// <summary>For the test in the game (PerfRows.cs; game thread): lines of its own.</summary>
        internal static void Test(StringBuilder into) => into.Append(SnowBed.Tell()).AppendLine(EyeTell());

        /// <summary>All of it on the card is let go of. May be called when there is nothing.</summary>
        internal static void Release()
        {
            SnowBed.Rest();
            EyeRest();
            View = MarkView = null;
            _laid = 0;
            _own = 0;
            _first = null;
        }
    }
}
