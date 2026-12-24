using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace WeatherSurfaces
{
    /// <summary>
    /// Draws the surface overlay (Shaders\Overlay.hlsli) without the game, to look at and to compare: run by
    /// tools\overlay-check.ps1. Nothing in the game calls this.
    ///
    /// The overlay is given a made-up scene (Shaders\OverlayStub.hlsl, which also stands in for the few things of the
    /// game's the overlay uses) and the plugin's own constants, filled by the same ShelterFeed.Fill that fills them in the
    /// game, from a made-up table of objects; the drops are those of a run of the real drop simulation. Every number the
    /// overlay hands back to the game is kept in 32-bit pictures, so two texts of the overlay can be compared to the last
    /// bit, which pictures of 8 bits cannot do: a difference of less than one step of those would pass unseen, and add up
    /// from one change to the next.
    ///
    /// The scenes are in two kinds. In those where only rain is about, the overlay must come out the same as the text it
    /// is compared with: the owner has judged that look and it is not to move. In the others the comparison is only
    /// reported, or allowed a little (see Must). Two things are new on purpose, and for comparing they are put back as they
    /// were, by macros nothing else sets: what the loose specks go by (WS_SPECKS_BY_RECORD), and that ground has its own up
    /// and not the camera's (WS_GROUND_AS_BEFORE).
    /// </summary>
    internal static unsafe partial class OverlayCheck
    {
        // (WS_OVERLAY_FINER: so many times as many pixels each way; for what is too fine for small pictures and left out of them, such as rings of rain in puddles.)
        private static readonly int Finer = int.TryParse(Environment.GetEnvironmentVariable("WS_OVERLAY_FINER"), out int finer) ? finer : 1;
        private const int Solids = 3, Glasses = 2;
        private static int Wide = 640 * Finer, Tall = 360 * Finer;

        // The most a number may differ where the two are to be the same but for the compiler having put a sum together in
        // another order: under a quarter of one step of the 8-bit surfaces the game keeps these in.
        private const float Little = 1f / 1024f;

        private const float GroundUnder = -4.2f;         // how high the level ground lies under the base's middle, metres
        private const float PlanetRadius = 60000f, HillsReach = 2000f;

        /// <summary>What is asked of a scene when it is compared.</summary>
        private enum Must
        {
            BeSame,         // every number the same to the last bit, or within Little if the compiler would not have it
            BeSameButSpecks,    // the same once the loose specks are driven as they were (the text built a second way): within Little
            BeLookedAt      // nothing: it is new, and the pictures are for judging it
        }

        private sealed class Case
        {
            public string Name;
            public bool Approved;       // with the rain the owner judged excellent on 2026-12-02 (presets\heavy-rain.txt); if not, with the settings given
            public Material Falling = Materials.Rain;
            public float Falls;         // how hard it is coming down now
            public float Over;          // seconds since it stopped raining, whatever is falling now: the drops are let dry for so long first
            public float Wet, Snow, Dust;       // what lies on the side of everything that took the most of it
            public float LandWet, LandSnow, LandDust;   // and on the ground, by the record of it
            public float Snowed, Rained;        // if either is set, what lies on everything is worked out instead, by the plugin's own sums: so many seconds of snow on bare surfaces, and then so many of rain
            public bool NoSquares;      // for an overlay from before the record of the whole planet's ground: there are no squares of ground either, and it goes by the build-up where the camera is
            public bool OwnGround;      // the ground has a rule of its own now in this scene, and is left out of the comparing
            public bool NoBuffer;       // the plugin's buffer is not reaching the shader
            public bool DebugView;
            public bool Canopy;         // something stands over a part of the deck and of the ground
            public Must Must = Must.BeSame;
            public float SnowLine = float.NaN;      // if set, the record of the ground has its snow by height: none at a cell's own height, and from so many metres over the planet's radius up a whole cover (GroundRecord.Heights.cs)

            // For what lies on things as the weather leaves it (Scene.OnThing): `Snowed` seconds of it falling at `FellAt` degrees (NaN:
            // at `Warmth`), with what falls left to the temperature; then `Later` seconds with nothing falling at `Warmth` (NaN: none of
            // this), out in the weather or in a sealed room (`Sealed`), at time speed 1.
            public float Warmth = float.NaN, FellAt = float.NaN, Later;
            public bool Sealed;

            // With the rain shadow on windows (PaneShadow.cs) worked out for the base's panes: for everything that is solid on it, and for a row of blocks that goes out
            // two blocks over half of the room's window if `Roof` is set (those are not drawn, nor in the map of the rooms). `Still`: without wind.
            public bool Net, Roof, Still;

            public float Leans;         // over nought: what keeps the rain off is asked of the map of its fall, as in play, and the rain has gone so far along for each metre down (OverlayCheck.Left.cs)
        }

        private static readonly Case[] Cases =
        {
            // Only rain about.
            new Case { Name = "rain-approved", Approved = true, Falls = 1f, Wet = 1f, LandWet = 0.9f },
            new Case { Name = "rain-approved-light", Approved = true, Falls = 0.3f, Wet = 0.35f, LandWet = 0.3f },
            new Case { Name = "rain-downpour", Falls = 1f, Wet = 1f, LandWet = 0.9f },
            new Case { Name = "rain-light", Falls = 0.35f, Wet = 0.4f, LandWet = 0.3f },
            new Case { Name = "rain-no-squares", Falls = 0.8f, Wet = 0.8f, LandWet = 0.8f, NoSquares = true },
            new Case { Name = "rain-no-buffer", Falls = 0.7f, Wet = 0.7f, NoBuffer = true },
            new Case { Name = "rain-under-snowy-hills", Falls = 0.8f, Wet = 0.8f, LandWet = 0.5f, LandSnow = 0.7f },
            new Case { Name = "rain-just-over", Over = 5f, Wet = 0.6f, LandWet = 0.6f },
            new Case { Name = "fair" },
            // (Rain on ground that holds no wet yet, with the shadow of what stands over it handed over: there the ground asks nothing about where the rain lands, and
            // must come out as it did when it asked.)
            new Case { Name = "rain-on-dry-ground", Falls = 1f, Wet = 1f, Canopy = true },

            // A gale that lays the rain over: open floors are wet all over, and the puddles whole, however far (RainDirections.hlsl).
            new Case { Name = "rain-laid-over", Falls = 1f, Wet = 1f, LandWet = 0.9f, Leans = 2.6f, Must = Must.BeLookedAt },
            new Case { Name = "rain-laid-over-more", Falls = 1f, Wet = 1f, LandWet = 0.9f, Leans = 2.9f, Must = Must.BeLookedAt },

            // The same rain with something standing over a part of the deck and of the ground, and an hour's wet with nothing falling any more (OverlayCheck.Left.cs).
            new Case { Name = "rain-under-a-canopy", Falls = 1f, Wet = 1f, LandWet = 0.9f, Canopy = true, Must = Must.BeLookedAt },
            new Case { Name = "rain-over-under-a-canopy", Over = 300f, Wet = 0.7f, LandWet = 0.7f, Canopy = true, Must = Must.BeLookedAt },

            // Only snow about, and only dust.
            new Case { Name = "snow-a-dusting", Falling = Materials.Snow, Falls = 0.5f, Snow = 0.2f, LandSnow = 0.2f, Must = Must.BeSameButSpecks },
            new Case { Name = "snow-half", Falling = Materials.Snow, Falls = 0.5f, Snow = 0.6f, LandSnow = 0.6f, Must = Must.BeSameButSpecks },
            new Case { Name = "snow-full", Falling = Materials.Snow, Falls = 1f, Snow = 1f, LandSnow = 1f, Must = Must.BeSameButSpecks },
            // (Where there were no squares of ground, snow and dust lay on it by which way each face of it looked, the wind's side more. Now
            // they lie on it by how steep it is, always.)
            new Case { Name = "snow-no-squares", Falling = Materials.Snow, Falls = 0.5f, Snow = 0.6f, LandSnow = 0.6f, NoSquares = true, OwnGround = true, Must = Must.BeSameButSpecks },
            new Case { Name = "snow-no-buffer", Falling = Materials.Snow, Falls = 0.6f, Snow = 0.6f, NoBuffer = true, Must = Must.BeSameButSpecks },
            // (Without the squares of ground: snow lying by them had its brightness put on this view's flat colours too, which it was never meant to have.)
            new Case { Name = "snow-debug-view", Falling = Materials.Snow, Falls = 0.5f, Snow = 0.6f, LandSnow = 0.6f, NoSquares = true, OwnGround = true, DebugView = true, Must = Must.BeSameButSpecks },
            new Case { Name = "dust-a-dusting", Falling = Materials.Dust, Falls = 0.5f, Dust = 0.2f, LandDust = 0.2f, NoSquares = true, OwnGround = true, Must = Must.BeSameButSpecks },
            new Case { Name = "dust-half", Falling = Materials.Dust, Falls = 0.5f, Dust = 0.6f, LandDust = 0.6f, NoSquares = true, OwnGround = true, Must = Must.BeSameButSpecks },
            new Case { Name = "dust-full", Falling = Materials.Dust, Falls = 1f, Dust = 1f, LandDust = 1f, NoSquares = true, OwnGround = true, Must = Must.BeSameButSpecks },

            // More than one of them about. There was only ever one amount before, of whatever was falling, so these have nothing to be the same as.
            new Case { Name = "mixed-rain-on-snow", Falls = 0.6f, Wet = 0.6f, Snow = 0.6f, LandWet = 0.5f, LandSnow = 0.5f, Must = Must.BeLookedAt },
            new Case { Name = "mixed-rain-on-dust", Falls = 0.4f, Wet = 0.5f, Dust = 0.55f, LandWet = 0.5f, LandDust = 0.55f, NoSquares = true, Must = Must.BeLookedAt },
            new Case { Name = "mixed-snow-after-rain", Falling = Materials.Snow, Falls = 0.5f, Over = 6f, Wet = 0.7f, Snow = 0.4f, LandWet = 0.6f, LandSnow = 0.3f, Must = Must.BeLookedAt },
            new Case { Name = "mixed-snow-and-dust", Falling = Materials.Snow, Falls = 0.5f, Snow = 0.35f, Dust = 0.3f, LandSnow = 0.35f, LandDust = 0.3f, NoSquares = true, Must = Must.BeLookedAt },
            new Case { Name = "mixed-thaw", Wet = 0.9f, Snow = 0.45f, LandWet = 0.6f, LandSnow = 0.5f, Must = Must.BeLookedAt },
            new Case { Name = "mixed-snow-over", Falling = Materials.Snow, Snow = 0.6f, LandSnow = 0.6f, Must = Must.BeLookedAt },

            // A minute of snow in three degrees of frost, and then it turns to rain as hard at two degrees above: from nothing but the weather, by
            // the plugin's own sums.
            new Case { Name = "turned-00s", Falling = Materials.Snow, Falls = 0.6f, Snowed = 60f, NoSquares = true, Must = Must.BeLookedAt },
            new Case { Name = "turned-04s", Falls = 0.6f, Snowed = 60f, Rained = 4f, NoSquares = true, Must = Must.BeLookedAt },
            new Case { Name = "turned-08s", Falls = 0.6f, Snowed = 60f, Rained = 8f, NoSquares = true, Must = Must.BeLookedAt },
            new Case { Name = "turned-12s", Falls = 0.6f, Snowed = 60f, Rained = 12f, NoSquares = true, Must = Must.BeLookedAt },
            new Case { Name = "turned-30s", Falls = 0.6f, Snowed = 60f, Rained = 30f, NoSquares = true, Must = Must.BeLookedAt },
            new Case { Name = "turned-120s", Falls = 0.6f, Snowed = 60f, Rained = 120f, NoSquares = true, Must = Must.BeLookedAt },

            // What lies on things: two minutes of snow, and then half an hour with nothing falling, in hard frost, at freezing and at two
            // degrees; two and five minutes in a sealed, heated room, the frost outside; and a minute of what falls at freezing, where three
            // parts of it are snow and one is rain.
            new Case { Name = "things-snow-at-minus10", Falling = Materials.Snow, Falls = 0.7f, Snowed = 120f, Warmth = -10f, LandSnow = 0.6f, Must = Must.BeLookedAt },
            new Case { Name = "things-snow-at-minus10-30min-later", Falling = Materials.Snow, Snowed = 120f, Warmth = -10f, Later = 1800f, LandSnow = 0.6f, Must = Must.BeLookedAt },
            new Case { Name = "things-snow-at-0-30min-later", Falling = Materials.Snow, Snowed = 120f, Warmth = 0f, FellAt = -1f, Later = 1800f, LandSnow = 0.6f, Must = Must.BeLookedAt },
            new Case { Name = "things-snow-at-plus2-30min-later", Falling = Materials.Snow, Snowed = 120f, Warmth = 2f, FellAt = -1f, Later = 1800f, LandSnow = 0.6f, Must = Must.BeLookedAt },
            new Case { Name = "things-snow-at-plus2-90min-later", Falling = Materials.Snow, Snowed = 120f, Warmth = 2f, FellAt = -1f, Later = 5400f, LandSnow = 0.6f, Must = Must.BeLookedAt },
            new Case { Name = "things-snow-in-hangar-2min-later", Falling = Materials.Snow, Snowed = 120f, Warmth = -10f, Later = 120f, Sealed = true, LandSnow = 0.6f, Must = Must.BeLookedAt },
            new Case { Name = "things-snow-in-hangar-5min-later", Falling = Materials.Snow, Snowed = 120f, Warmth = -10f, Later = 300f, Sealed = true, LandSnow = 0.6f, Must = Must.BeLookedAt },
            new Case { Name = "things-mixed-at-freezing", Falls = 0.7f, Snowed = 60f, Warmth = 0f, LandSnow = 0.5f, LandWet = 0.4f, Must = Must.BeLookedAt },

            // The hills of the made-up country, up to 1,500 m, at three temperatures: in each the snow is whole over the height of freezing and none
            // under it, inside every cell of the record. White peaks over bare valleys; steep faces bare by snow's own slope.
            new Case { Name = "mountain-cold", SnowLine = 250f, Must = Must.BeLookedAt },
            new Case { Name = "mountain-mild", SnowLine = 600f, Must = Must.BeLookedAt },
            new Case { Name = "mountain-warm", SnowLine = 1000f, Must = Must.BeLookedAt },

            // The rain shadow on the base's windows: nothing at all in the way, not the base itself (which must be as it is without it), and a roof that goes out over half of the one of the room, in wind and without.
            new Case { Name = "window-shadow-nothing-over", Falls = 0.8f, Wet = 0.8f, LandWet = 0.5f, Net = true, Must = Must.BeLookedAt },
            new Case { Name = "window-shadow-roof-wind", Falls = 0.8f, Wet = 0.8f, LandWet = 0.5f, Net = true, Roof = true, Must = Must.BeLookedAt },
            new Case { Name = "window-shadow-roof-still", Falls = 0.8f, Wet = 0.8f, LandWet = 0.5f, Net = true, Roof = true, Still = true, Must = Must.BeLookedAt },
        };

        // How the record of the ground writes heights in the scenes with a snow line: from 300 m under the planet's radius to 2,000 m over it, a degree to 88 m.
        private static readonly GroundRecord.Heights SceneHeights = new GroundRecord.Heights(PlanetRadius - 300f, PlanetRadius, PlanetRadius - 300f, PlanetRadius + HillsReach, 88f);

        // Whether there are drops: while it rains, and for a while after.
        private static bool Drops(Case test)
        {
            return test.Over > 0f || (test.Falling == Materials.Rain && test.Falls > 0f);
        }

        private sealed class View
        {
            public string Name;
            public Vector3 Eye, At;     // in the base's own metres
            public float Lens = 70f;    // degrees across
            public Vector3D Camera;
            public Vector3 Right, Above, Ahead;
            public float TanX, TanY;
            public Target[] Surfaces;   // the scene as it is before the overlay
            public Target Depth;
        }

        private static readonly View[] Views =
        {
            new View { Name = "deck", Eye = new Vector3(-12.6f, 1.9f, 10.2f), At = new Vector3(-1f, -1.2f, -2f) },
            new View { Name = "room from outside", Eye = new Vector3(1.3f, 0.5f, 2.1f), At = new Vector3(3.9f, 0.3f, 0.2f) },
            new View { Name = "room from inside", Eye = new Vector3(6.4f, 0.5f, 0.4f), At = new Vector3(3.75f, 0.35f, -1.1f) },
            new View { Name = "slanted pane from inside", Eye = new Vector3(-4.7f, 0.25f, 2.2f), At = new Vector3(-7.6f, 0.45f, 3.9f), Lens = 80f },
            new View { Name = "tank and ramp", Eye = new Vector3(-5.4f, 2.3f, -3.0f), At = new Vector3(-5.6f, -0.7f, -8.8f), Lens = 85f },
            new View { Name = "ship and figure", Eye = new Vector3(-6.9f, 0.9f, -1.7f), At = new Vector3(-2.3f, -0.3f, -5.4f), Lens = 66f },
            new View { Name = "ground", Eye = new Vector3(-34f, -2.2f, 30f), At = new Vector3(0f, -3f, -60f), Lens = 75f },
            new View { Name = "hills", Eye = new Vector3(-60f, 130f, 60f), At = new Vector3(2400f, -160f, -5200f), Lens = 60f },
        };

        // ---- the made-up world ---------------------------------------------------------------------------------------

        // (Out of line with the world's axes, and a long way from its middle, as anything on a planet is.)
        private static readonly Vector3 Up = Vector3.Normalize(new Vector3(0.31f, 0.87f, -0.38f));
        private static readonly Vector3 East = Vector3.Normalize(Vector3.Cross(Up, new Vector3(0f, 0f, 1f))), North = Vector3.Cross(East, Up) * -1f;
        private static readonly Vector3 WindWay = Vector3.Normalize(East * 0.82f + North * 0.57f);
        private const float WindSpeed = 9f;

        private static MatrixD _base, _ship, _man;
        private static Vector3D _planetMiddle;

        // The base's map, in the bytes the game side makes (Scene.cs): its cells from this one, so many each way.
        private static readonly Vector3I MapLow = new Vector3I(-6, -2, -6), MapSize = new Vector3I(14, 6, 12);

        // (The blocks of OverlayStub.hlsl, in metres: STUB_LOW and STUB_HIGH there. Keep the two alike.)
        private static readonly Vector3[] BlocksLow =
        {
            new Vector3(-13.75f, -3.75f, -13.75f), new Vector3(11.25f, -1.25f, -6.25f), new Vector3(3.75f, -1.25f, -6.25f), new Vector3(3.75f, -1.25f, 1.25f), new Vector3(3.75f, 3.75f, -6.25f),
            new Vector3(-3.75f, -1.25f, -1.25f), new Vector3(-8.75f, -1.25f, -1.25f), new Vector3(-8.75f, -1.25f, 6.25f), new Vector3(-6.25f, 1.25f, -1.25f), new Vector3(8.75f, -1.25f, -13.75f), new Vector3(-13.75f, -1.25f, 8.75f)
        };
        private static readonly Vector3[] BlocksHigh =
        {
            new Vector3(16.25f, -1.25f, 11.25f), new Vector3(13.75f, 3.75f, 3.75f), new Vector3(11.25f, 3.75f, -3.75f), new Vector3(11.25f, 3.75f, 3.75f), new Vector3(13.75f, 6.25f, 3.75f),
            new Vector3(-1.25f, 1.25f, 8.75f), new Vector3(-3.75f, 1.25f, 1.25f), new Vector3(-3.75f, 1.25f, 8.75f), new Vector3(-1.25f, 3.75f, 8.75f), new Vector3(11.25f, 6.25f, -11.25f), new Vector3(-11.25f, 1.25f, 11.25f)
        };

        private static byte[] MakeMap()
        {
            var map = new byte[MapSize.X * MapSize.Y * MapSize.Z];
            for (int z = 0; z < MapSize.Z; z++)
            for (int y = 0; y < MapSize.Y; y++)
            for (int x = 0; x < MapSize.X; x++)
            {
                int cx = x + MapLow.X, cy = y + MapLow.Y, cz = z + MapLow.Z;
                var middle = new Vector3(cx, cy, cz) * 2.5f;
                byte held = 0;
                for (int n = 0; n < BlocksLow.Length; n++)
                {
                    if (middle.X > BlocksLow[n].X && middle.Y > BlocksLow[n].Y && middle.Z > BlocksLow[n].Z && middle.X < BlocksHigh[n].X && middle.Y < BlocksHigh[n].Y && middle.Z < BlocksHigh[n].Z)
                        held = 255;
                }

                // The panes' cells, the air of the two rooms behind them, and a corner of the deck half kept out of the weather, as a room is while it fills.
                if ((cx == 2 && cy >= 0 && cy <= 1 && cz >= -1 && cz <= 0) || (cx == -3 && cy == 0 && cz >= 1 && cz <= 2))
                    held = 254;
                else if ((cx >= 3 && cx <= 4 && cy >= 0 && cy <= 1 && cz >= -1 && cz <= 0) || (cx == -2 && cy == 0 && cz >= 1 && cz <= 2))
                    held = 253;
                else if (cy == 0 && cx >= 1 && cx <= 2 && cz <= -4)
                    held = 127;         // (odd: an even one is only under cover, Scene.ShareByte)
                map[x + MapSize.X * (y + MapSize.Y * z)] = held;
            }

            return map;
        }

        private static void MakeWorld()
        {
            var place = new Vector3D(23012.37, 51871.22, -18123.91);
            _planetMiddle = place + (Vector3D)(Up * GroundUnder) - (Vector3D)Up * PlanetRadius;

            // The base was set down by eye: a degree out of level, which puddles are to forgive.
            Vector3 tilted = Vector3.Normalize(Up + East * 0.012f + North * 0.016f);
            Vector3 forward = Vector3.Normalize(Vector3.Cross(tilted, East * 0.9f + North * 0.42f));
            _base = MatrixD.CreateWorld(place, forward, tilted);

            MatrixD shipTurned = MatrixD.CreateFromYawPitchRoll(0.65, -0.16, 0.24);
            shipTurned.Translation = new Vector3D(-2.6, -0.35, -5.4);
            _ship = shipTurned * _base;

            MatrixD manTurned = MatrixD.CreateRotationY(1.1);
            manTurned.Translation = new Vector3D(-4.6, -1.25, -3.3);
            _man = manTurned * _base;

            foreach (View view in Views)
            {
                view.Camera = Vector3D.Transform((Vector3D)view.Eye, _base);
                view.Ahead = (Vector3)Vector3D.Normalize(Vector3D.Transform((Vector3D)view.At, _base) - view.Camera);
                view.Right = Vector3.Normalize(Vector3.Cross(view.Ahead, Up));
                view.Above = Vector3.Cross(view.Right, view.Ahead);
                view.TanX = (float)Math.Tan(MathHelper.ToRadians(view.Lens) * 0.5);
                view.TanY = view.TanX * Tall / Wide;
            }
        }

        // ---- what lies on each thing ---------------------------------------------------------------------------------

        // How much of the deepest side's amount each of a thing's six sides has: the top most, then what faces the wind, a
        // little on the lee, nothing under. (+X +Y +Z -X -Y -Z of its own frame, as a record keeps them.)
        private static float[] Shares(Vector3 x, Vector3 y, Vector3 z)
        {
            var shares = new float[6];
            for (int n = 0; n < 6; n++)
            {
                Vector3 way = (n % 3 == 0 ? x : n % 3 == 1 ? y : z) * (n < 3 ? 1f : -1f);
                shares[n] = MathHelper.Clamp(Math.Max(Vector3.Dot(way, Up), 0.75f * Vector3.Dot(way, -WindWay)) + 0.06f * (1f - Math.Abs(Vector3.Dot(way, Up))), 0f, 1f);
            }

            return shares;
        }

        // What lies on one thing, whose sides face these ways and which is moving so fast.
        private static BuiltUp Lay(Vector3 x, Vector3 y, Vector3 z, Vector3 velocity, Case test)
        {
            if (!float.IsNaN(test.Warmth))
            {
                // (As the game side does it: what falls by the warmth, the thing's own fades, Scene.OnThing; the falls set for it first.)
                var record = new DepositRecord();
                MatrixD inverse = MatrixD.Invert(new MatrixD(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
                bool valid = WeatherMap.HereValid, auto = WeatherState.TypeAuto;
                float warmth = WeatherMap.HereWarmth, speed = WeatherState.SkySpeed, intensity = WeatherState.Intensity;
                WeatherMap.HereWarmth = float.IsNaN(test.FellAt) ? test.Warmth : test.FellAt;
                WeatherMap.HereValid = true;
                WeatherState.TypeAuto = true;
                WeatherState.SkySpeed = 1f;
                WeatherState.Intensity = 0.7f;
                Weathering meets = Scene.Meets(Scene.WeatherHere(), velocity, inverse, false);
                for (int n = 0; n < (int)(test.Snowed * 10f + 0.5f); n++)
                    record.Step(meets, 0.1f);
                WeatherMap.HereWarmth = test.Warmth;
                if (test.Later > 0f)
                    record.Away(Scene.Meets(Scene.WeatherHere(), velocity, inverse, test.Sealed), test.Later);
                WeatherMap.HereWarmth = warmth;
                WeatherMap.HereValid = valid;
                WeatherState.TypeAuto = auto;
                WeatherState.SkySpeed = speed;
                WeatherState.Intensity = intensity;
                return record.Handed();
            }

            if (test.Snowed > 0f || test.Rained > 0f)
            {
                // (The weather is put to each in turn and the record is taken through it in tenths of a second, as the game side does it.
                // The weather model is not there to say how warm it is, and that decides how long snow lasts by itself, so it is said for it.)
                var record = new DepositRecord();
                MatrixD inverse = MatrixD.Invert(new MatrixD(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
                bool valid = WeatherMap.HereValid;
                float warmth = WeatherMap.HereWarmth, seconds = test.Snowed;
                foreach (Material falling in new[] { Materials.Snow, Materials.Rain })
                {
                    WeatherState.Type = falling.Number;
                    WeatherMap.HereWarmth = falling == Materials.Snow ? -3f : 2f;
                    WeatherMap.HereValid = true;
                    Weathering meets = Scene.Meets(Scene.WeatherHere(), velocity, inverse, false);
                    for (int n = 0; n < (int)(seconds * 10f + 0.5f); n++)
                        record.Step(meets, 0.1f);
                    seconds = test.Rained;
                }

                WeatherState.Type = test.Falling.Number;
                WeatherMap.HereWarmth = warmth;
                WeatherMap.HereValid = valid;
                return record.Handed();
            }

            float[] shares = Shares(x, y, z);
            return new BuiltUp { Wet = Lay(shares, test.Wet), Snow = Lay(shares, test.Snow), Dust = Lay(shares, test.Dust) };
        }

        private static SixSides Lay(float[] shares, float held)
        {
            return new SixSides { PX = shares[0] * held, PY = shares[1] * held, PZ = shares[2] * held, NX = shares[3] * held, NY = shares[4] * held, NZ = shares[5] * held };
        }

        // Of the material that is falling, as the fallback for when the plugin's buffer is missing has it.
        private static float Held(Case test)
        {
            return test.Falling == Materials.Rain ? test.Wet : test.Falling == Materials.Snow ? test.Snow : test.Dust;
        }

        private static Scene.Frame MakeFrame(Case test, View view)
        {
            Vector3 flow = WeatherState.GroundFlow;
            var frame = new Scene.Frame
            {
                Count = 3,
                GroundRow0 = East,
                GroundRow1 = Up,
                GroundRow2 = North,
                GroundFlow = flow,
                GroundMoved = new Vector3(1.31f, -0.42f, 2.27f),
                GroundPath = 3.1f,
                GroundRate = WeatherState.DropRate(Up, WeatherState.Air),
                GroundMovedS = new Vector3(0.31f, -0.12f, 0.27f),
                GroundPathS = 0.4f,
                GroundRateS = WeatherState.DropRate(Up, WeatherState.Air, WeatherState.DropSmall),
                Supply = 123.4f,
                SupplyRate = 1f,
                CameraThen = view.Camera,
                PlanetCentre = _planetMiddle,
                PlanetRadius = PlanetRadius + HillsReach,
            };

            frame.GroundBuilt = Lay(East, Up, North, Vector3.Zero, test);
            frame.MaxDepth = Deepest(frame.GroundBuilt);

            // The figure, the ship and the base: the smaller first, as the game side lists them, since a surface belongs to the first whose box it is in.
            for (int n = 0; n < 3; n++)
            {
                ref Scene.Entry entry = ref frame.Entries[n];
                MatrixD world = n == 0 ? _man : n == 1 ? _ship : _base;
                entry.WorldInv = MatrixD.Invert(world);
                entry.Id = 100 + n;
                Vector3 x = (Vector3)world.Right, y = (Vector3)world.Up, z = (Vector3)world.Backward;
                if (n == 0)
                {
                    entry.Scale = Vector3D.One;
                    entry.Offset = new Vector3D(0.62, 0.35, 0.62);
                    entry.Size = new Vector3(1.24f, 2.51f, 1.24f);
                    entry.AtlasX = Scene.CharacterEntry;
                }
                else if (n == 1)
                {
                    // (With a cell of room all round, as the game side gives every grid: without it the hull's outermost faces lie
                    // on the very edge of the box, and half their pixels, at random, are taken for the base's.)
                    entry.Scale = new Vector3D(2.0);
                    entry.Offset = new Vector3D(1.5);
                    entry.Size = new Vector3(12f, 6f, 8f);
                    entry.AtlasX = -1f;
                }
                else
                {
                    entry.Scale = new Vector3D(1.0 / 2.5);
                    entry.Offset = new Vector3D(0.5 - MapLow.X, 0.5 - MapLow.Y, 0.5 - MapLow.Z);
                    entry.Size = new Vector3(MapSize.X, MapSize.Y, MapSize.Z);
                    entry.AtlasX = 0f;
                }

                Vector3 own = n == 1 ? x * 6f : Vector3.Zero;       // (the ship is under way)
                entry.Flow = flow - own;
                Vector3 airLocal = (Vector3)Vector3D.TransformNormal((Vector3D)(WeatherState.Air - own), entry.WorldInv), upLocal = (Vector3)Vector3D.TransformNormal((Vector3D)Up, entry.WorldInv);
                entry.UpLocal = upLocal;
                entry.AirLocal = airLocal;
                entry.Moved = new Vector3(0.7f, 1.9f, 0.4f);
                entry.Path = 2.2f;
                entry.Rate = WeatherState.DropRate(upLocal, airLocal);
                entry.MovedS = new Vector3(0.2f, 0.5f, 0.1f);
                entry.PathS = 0.6f;
                entry.RateS = WeatherState.DropRate(upLocal, airLocal, WeatherState.DropSmall);
                entry.Built = Lay(x, y, z, own, test);
                frame.MaxDepth = Math.Max(frame.MaxDepth, Deepest(entry.Built));
            }

            return frame;
        }

        // How much there is on the base's top, and on the side of it that faces the wind, in words; and the most snow there is on any side of anything.
        private static string OnTheBase(Case test)
        {
            Scene.Frame frame = MakeFrame(test, Views[0]);
            BuiltUp built = frame.Entries[2].Built;
            float most = Math.Max(Deepest(frame.Entries[0].Built.Snow), Math.Max(Deepest(frame.Entries[1].Built.Snow), Deepest(built.Snow)));
            Vector3 x = (Vector3)_base.Right, z = (Vector3)_base.Backward;
            float alongX = Vector3.Dot(x, WindWay), alongZ = Vector3.Dot(z, WindWay);
            Func<SixSides, float> windward = sides => Math.Abs(alongX) > Math.Abs(alongZ) ? (alongX > 0f ? sides.NX : sides.PX) : alongZ > 0f ? sides.NZ : sides.PZ;
            Func<float, string> number = value => value.ToString("0.00", CultureInfo.InvariantCulture);
            return "on the base's top wet " + number(built.Wet.PY) + ", snow " + number(built.Snow.PY) + "; on its windward side wet " + number(windward(built.Wet)) + ", snow " + number(windward(built.Snow))
                + "; the most snow on any side of anything " + number(most);
        }

        private static float Deepest(BuiltUp built)
        {
            return Math.Max(Deepest(built.Wet), Math.Max(Deepest(built.Snow), Deepest(built.Dust)));
        }

        private static float Deepest(SixSides sides)
        {
            return Math.Max(Math.Max(sides.PX, Math.Max(sides.PY, sides.PZ)), Math.Max(sides.NX, Math.Max(sides.NY, sides.NZ)));
        }

        // The plugin's constants for one view of one scene: filled by the plugin itself, then what it would have added from
        // things that are not there without the game (the record of the ground, the light of the sky, a lamp).
        private static float[] MakeConstants(Case test, View view)
        {
            var made = new float[ShelterFeed.FloatCount];
            Scene.Frame frame = MakeFrame(test, view);
            float level = test.Falling == Materials.Rain ? test.Falls : 0f, ago = (float)Math.Exp(-test.Over / 30.0);
            bool drops = Drops(test);
            Vector3D eye = Vector3D.Transform(view.Camera, frame.Entries[2].WorldInv);
            ShelterFeed.Pretend(drops ? 2 : -1, (Vector3)eye, (Vector3)(frame.Entries[2].Offset / frame.Entries[2].Scale), level, drops ? 0.85f * ago : 0f, drops ? 0.8f * ago : 0f, Loose(test));
            // (Rings in puddles come on over seconds in the game: here at once, as hard as it rains in the scene. None unless the settings have them.)
            Ripples.TestRain = level;
            fixed (float* f = made)
            {
                ShelterFeed.Fill(f, frame, view.Camera, true, 0.01f);
                f[ShelterFeed.WetIndex + 3] = 1f;

                // What lies on the ground: for this overlay it is in a picture of the whole planet (MakeRecord), and all the buffer says
                // is that there is one. For one from before that, the same amounts are in the two squares round the camera it goes by.
                // (An overlay from before the record had heights in it is told of it in another place, and has one of its own form: RecordWas.)
                f[ShelterFeed.LiesIndex + 3] = 1f;
                // (The plugin always tells how it writes heights, as it does here; where there is no snow line, every cell has its foot at the
                // bottom and its line at the top, which leaves its snow as it is at every height.)
                GroundRecord.FillHeights(f + ShelterFeed.HighIndex, SceneHeights);
                f[ShelterFeed.FlatIndex + 3] = 1f;
                Lying land = OnTheLand(test);
                f[7] = Math.Max(f[7], Math.Max(land.Wet, Math.Max(land.Snow, land.Dust)));
                // (The deepest in sight counts the snow on the heights of a cell too, as GroundRecord.Show has it: here a whole cover over the snow line.)
                if (!float.IsNaN(test.SnowLine))
                    f[7] = 1f;
                if (!test.NoSquares)
                {
                    Square(f + ShelterFeed.LandIndex, view, test, 24f, 12000f);
                    Square(f + ShelterFeed.Land2Index, view, test, 2100f, 20000f);
                }

                // (What stands over things is asked of the maps of the fall, as in the game: Over has them made.)
                if (test.Canopy)
                    f[ShelterFeed.LandIndex] = RainDirections.Selector;

                // A lamp on the deck before the room's window, for the glints in the drops.
                var lamp = (Vector3)(Vector3D.Transform(new Vector3D(-0.5, 1.4, -0.4), _base) - view.Camera);
                float* l = f + ShelterFeed.LightsIndex;
                l[0] = lamp.X; l[1] = lamp.Y; l[2] = lamp.Z; l[3] = 14f;
                l[4] = 2.2f; l[5] = 1.9f; l[6] = 1.4f; l[7] = -1f;
                f[ShelterFeed.MoreIndex + 1] = 1f;
                if (test.Leans > 0f)
                    f[ShelterFeed.LandIndex] = RainDirections.Selector;
            }

            return made;
        }

        // What is loose about: as the plugin has it once the weather has been the same for a while.
        private static Vector3 Loose(Case test)
        {
            float falls = Math.Min(4f * test.Falls, 1f);
            return test.Falling == Materials.Rain ? new Vector3(falls, 0f, 0f) : test.Falling == Materials.Snow ? new Vector3(0f, falls, 0f) : new Vector3(0f, 0f, falls);
        }

        // What lies on the ground in a scene. Where what lies on everything is worked out from the weather, so is this, by the
        // ground record's own rule for a place.
        private static Lying OnTheLand(Case test)
        {
            if (test.Snowed <= 0f && test.Rained <= 0f)
                return new Lying { Wet = test.LandWet, Snow = test.LandSnow, Dust = test.LandDust };

            var ask = new GroundRecord.Ask();
            GroundRecord.Settle(ask);
            GroundRecord.Paces paces = ask.Paces;
            paces.Player = paces.Planet = 0.1f;
            float wet = 0f, snow = 0f, dust = 0f;
            for (int n = 0; n < (int)((test.Snowed + test.Rained) * 10f); n++)
            {
                bool snows = n < (int)(test.Snowed * 10f);
                var here = new GroundRecord.Weather { Snow = snows ? test.Falls : 0f, Rain = snows ? 0f : test.Falls, Warmth = snows ? -3f : 2f, Dries = 900f, Blows = 7200f };
                GroundRecord.Step(ref wet, ref snow, ref dust, here, paces);
            }

            return new Lying { Wet = wet, Snow = snow, Dust = dust };
        }

        // Whether the ground has the same on it all over in a scene: where it is compared, since an overlay from before the
        // record was made kept it in other cells. For looking at, it is what a few showers would have left, full in places and
        // thinning away between.
        private static bool Even(Case test) => test.Must != Must.BeLookedAt;

        // The numbers one of the old squares can hold: snow in so many parts of 1,023, and wet as the fraction left over.
        private static float Held(float wet, float snow)
        {
            return (float)Math.Floor(snow * 1023f) + Math.Min(wet, 0.999f);
        }

        // One of the two squares of ground an earlier overlay goes by.
        private static void Square(float* at, View view, Case test, float cell, float w)
        {
            Vector3D middle = _planetMiddle + Vector3D.Normalize(view.Camera - _planetMiddle) * PlanetRadius;
            var off = (Vector3)(middle - view.Camera);
            const int Side = ShelterFeed.SquareSide;
            at[0] = off.X; at[1] = off.Y; at[2] = off.Z; at[3] = Side * cell * 0.5f;
            at[4] = East.X; at[5] = East.Y; at[6] = East.Z; at[7] = Side;
            at[8] = North.X; at[9] = North.Y; at[10] = North.Z; at[11] = w;
            Lying land = OnTheLand(test);
            for (int n = 0; n < Side * Side; n++)
                at[12 + n] = Held(land.Wet, land.Snow);
        }

        // The record of the ground, as the overlay reads it: in whole numbers, so that it holds exactly what the squares did. The same amount lies at every height.
        // (In floats, and not in two bytes to a number as the plugin sends it: so that snow is the same to the last bit for both.)
        private static void MakeRecord(Case test)
        {
            Lying land = OnTheLand(test);
            float held = Held(land.Wet, land.Snow), wet = held - (float)Math.Floor(held), snow = (float)Math.Floor(held) / 1023f;
            float[] cells = new float[GroundRecord.Cells * 4], was = new float[GroundRecord.Cells * 4];
            for (int y = 0; y < GroundRecord.Tall; y++)
            for (int x = 0; x < GroundRecord.Wide; x++)
            {
                int at = (x + y * GroundRecord.Wide) * 4;
                float lumps = 0.5f + 0.25f * (float)(Math.Sin(x * 2.31) + Math.Sin(y * 1.93 + x * 0.72));
                // (Dust is a byte in the record as it is now, beside the snow's foot: rounded so for both.)
                float isDust = (int)((Even(test) ? land.Dust : MathHelper.Clamp(land.Dust * (0.45f + 0.75f * lumps), 0f, 1f)) * 255f + 0.5f), foot = 0f;
                was[at] = cells[at] = Even(test) ? wet : MathHelper.Clamp(wet * (0.55f + 0.6f * lumps), 0f, 1f);
                was[at + 1] = cells[at + 1] = Even(test) ? snow : MathHelper.Clamp(snow * (0.45f + 0.75f * lumps), 0f, 1f);
                was[at + 2] = isDust / 255f;
                was[at + 3] = 1f;
                cells[at + 3] = 1f;
                if (!float.IsNaN(test.SnowLine))
                {
                    ushort line = SceneHeights.Number(test.SnowLine + PlanetRadius - SceneHeights.LowRadius);
                    foot = (line + 128) / 257;
                    cells[at + 3] = line / 65535f;
                }

                cells[at + 2] = (foot * 256f + isDust) / 65535f;
            }

            fixed (float* f = cells, g = was)
            {
                _context.UpdateSubresource(new SharpDX.DataBox((IntPtr)f, GroundRecord.Wide * 16, 0), _recordPicture, 0);
                _context.UpdateSubresource(new SharpDX.DataBox((IntPtr)g, GroundRecord.Wide * 16, 0), _recordPictureWas, 0);
            }
        }

        private static float[] MakeFrameConstants(Case test, View view)
        {
            var made = new float[22 * 4];
            bool grey = test.Falls > 0f;
            int at = 0;
            Action<float, float, float, float> put = (x, y, z, w) =>
            {
                made[at++] = x;
                made[at++] = y;
                made[at++] = z;
                made[at++] = w;
            };
            Action<Vector3, float> way = (v, w) => put(v.X, v.Y, v.Z, w);
            Action<MatrixD> frame = m =>
            {
                way((Vector3)m.Right, 0f);
                way((Vector3)m.Up, 0f);
                way((Vector3)m.Backward, 0f);
                way((Vector3)(m.Translation - view.Camera), 0f);
            };

            put(view.TanX, view.TanY, Wide, Tall);
            way(view.Right, 77.7f);
            way(view.Above, grey ? 0.9f : 0.25f);
            way(view.Ahead, grey ? 1.5f : 0.95f);
            way(Up, PlanetRadius);
            way(East, GroundUnder);
            way(North, test.Falling.Number);
            way(Vector3.Normalize(Up * 0.62f + East * 0.5f - North * 0.6f), grey ? 0.35f : 1.5f);
            way(WindWay, Held(test));
            way(new Vector3(Wrapped(view.Camera.X), Wrapped(view.Camera.Y), Wrapped(view.Camera.Z)), 0f);
            frame(_base);
            frame(_ship);
            frame(_man);
            return made;
        }

        private static float Wrapped(double place)
        {
            return (float)(place - Math.Floor(place / 256.0) * 256.0);
        }

        // ---- the shaders ---------------------------------------------------------------------------------------------

        internal sealed class OverlayInclude : Include
        {
            public string Text;
            public IDisposable Shadow { get; set; }

            public Stream Open(IncludeType type, string fileName, Stream parentStream)
            {
                return new MemoryStream(Encoding.UTF8.GetBytes(ShaderText.Whole(Text)));
            }

            public void Close(Stream stream)
            {
                stream.Dispose();
            }

            public void Dispose()
            {
            }
        }

        private sealed class Built
        {
            public string Name, Entry, Profile, Overlay, Error;
            public ShaderMacro[] Macros;
            public byte[] Code;
            public double Seconds;
            public int Instructions;
        }

        // (Compiled here and not through ShaderBin: that keeps what it builds in the folder the game reads its shaders from,
        // and tells nothing of how long a build took.)
        private static void Compile(string stub, List<Built> wanted)
        {
            var threads = new List<Thread>();
            foreach (Built each in wanted)
            {
                Built one = each;
                var thread = new Thread(() =>
                {
                    var watch = Stopwatch.StartNew();
                    try
                    {
                        string kept = KeptAs(stub, one);
                        if (kept != null && File.Exists(kept))
                        {
                            one.Code = File.ReadAllBytes(kept);
                            return;
                        }

                        using (var include = new OverlayInclude { Text = one.Overlay })
                        using (CompilationResult result = ShaderBytecode.Compile(stub, one.Entry, one.Profile, ShaderFlags.None, EffectFlags.None, one.Macros ?? new ShaderMacro[0], include, "OverlayStub.hlsl"))
                        {
                            if (result == null || result.HasErrors || result.Bytecode == null)
                            {
                                one.Error = result?.Message ?? "the compiler gave nothing back";
                                return;
                            }

                            one.Code = result.Bytecode.Data;
                            one.Seconds = watch.Elapsed.TotalSeconds;
                            if (kept != null)
                                File.WriteAllBytes(kept, one.Code);
                            using (var read = new ShaderReflection(result.Bytecode))
                                one.Instructions = read.Description.InstructionCount;
                        }
                    }
                    catch (Exception ex)
                    {
                        one.Error = ex.Message;
                    }
                }, 64 * 1024 * 1024) { IsBackground = true, Name = "WS overlay check " + one.Name };
                thread.Start();
                threads.Add(thread);
            }

            foreach (Thread thread in threads)
                thread.Join();
        }

        // One text of the overlay, built for each kind of surface: blocks, the skinned figure, the ground, glass.
        private static readonly string[] Parts = { "blocks", "figure", "ground", "glass" };

        private static List<Built> Wanted(string name, string overlay, bool asBefore)
        {
            var list = new List<Built>();
            for (int n = 0; n < 4; n++)
            {
                var macros = new List<ShaderMacro> { new ShaderMacro("STUB_WITH_OVERLAY", "1"), new ShaderMacro("RENDERING_PASS", n == 3 ? "5" : "0") };
                if (n == 3)
                    macros.Add(new ShaderMacro("WS_GLASS", "1"));
                else
                    macros.Add(new ShaderMacro("STUB_KIND", (n + 1).ToString(CultureInfo.InvariantCulture)));
                if (n == 1)
                    macros.Add(new ShaderMacro("USE_SKINNING", "1"));
                if (n == 2)
                    macros.Add(new ShaderMacro("USE_VOXEL_DATA", "1"));
                if (asBefore)
                {
                    macros.Add(new ShaderMacro("WS_SPECKS_BY_RECORD", "1"));
                    macros.Add(new ShaderMacro("WS_GROUND_AS_BEFORE", "1"));
                }

                list.Add(new Built { Name = name + " " + Parts[n], Entry = n == 3 ? "PSGlass" : "PSSolid", Profile = "ps_5_0", Overlay = overlay, Macros = macros.ToArray() });
            }

            return list;
        }

        private sealed class Overlay : IDisposable
        {
            public readonly PixelShader[] Parts = new PixelShader[4];
            public bool OneWater;       // it is from before the three sets of water maps were a picture each
            public bool NoHeights;      // it is from before the record of the ground had heights in it
            public float[][] Out;       // what it made of the view last drawn, one picture after another
            public byte[] Shown;        // and how that looks

            public void Dispose()
            {
                foreach (PixelShader part in Parts)
                    part?.Dispose();
            }
        }

        // ---- drawing -------------------------------------------------------------------------------------------------

        private sealed class Target : IDisposable
        {
            public readonly Texture2D Picture;
            public readonly RenderTargetView Into;
            public readonly ShaderResourceView From;

            public Target(Device device, Format format)
            {
                Picture = new Texture2D(device, new Texture2DDescription
                {
                    Width = Wide, Height = Tall, MipLevels = 1, ArraySize = 1, Format = format, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                });
                Into = new RenderTargetView(device, Picture);
                From = new ShaderResourceView(device, Picture);
            }

            public void Dispose()
            {
                From.Dispose();
                Into.Dispose();
                Picture.Dispose();
            }
        }

        private static Device _device;
        private static DeviceContext _context;
        private static VertexShader _vs;
        private static PixelShader _psScene, _psPane, _psLight, _psFinal;
        private static Buffer _frameBuffer, _extraBuffer;
        private static SamplerState _point, _linear;
        private static RasterizerState _raster;
        private static Target[] _made, _glass;
        private static Target _lit, _shown;
        private static Texture2D _readFloats, _readBytes;
        private static ShaderResourceView _map, _record, _recordWas;
        private static Texture2D _recordPicture, _recordPictureWas;

        private static T Keep<T>(List<IDisposable> all, T one) where T : IDisposable
        {
            all.Add(one);
            return one;
        }

        private static void Pass(PixelShader shader, Target[] into, params KeyValuePair<int, ShaderResourceView>[] reads)
        {
            _context.ClearState();
            var targets = new RenderTargetView[into.Length];
            for (int n = 0; n < into.Length; n++)
            {
                targets[n] = into[n].Into;
                _context.ClearRenderTargetView(targets[n], new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
            }

            _context.OutputMerger.SetRenderTargets(null, targets);
            _context.Rasterizer.State = _raster;
            _context.Rasterizer.SetViewport(0, 0, Wide, Tall);
            _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            _context.VertexShader.Set(_vs);
            _context.PixelShader.SetConstantBuffer(0, _frameBuffer);
            _context.PixelShader.SetSampler(0, _point);
            _context.PixelShader.SetSampler(1, _linear);
            foreach (KeyValuePair<int, ShaderResourceView> read in reads)
                _context.PixelShader.SetShaderResource(read.Key, read.Value);
            _context.PixelShader.Set(shader);
        }

        private static KeyValuePair<int, ShaderResourceView> At(int slot, ShaderResourceView view)
        {
            return new KeyValuePair<int, ShaderResourceView>(slot, view);
        }

        private static void Give(Buffer buffer, float[] values)
        {
            fixed (float* f = values)
                _context.UpdateSubresource(new SharpDX.DataBox((IntPtr)f), buffer, 0);
        }

        // The scene as it is before anything lies on it. It does not change from scene to scene, only from view to view.
        private static void DrawScene(View view)
        {
            Give(_frameBuffer, MakeFrameConstants(Cases[0], view));
            Pass(_psScene, new[] { view.Surfaces[0], view.Surfaces[1], view.Surfaces[2], view.Surfaces[3], view.Depth });
            _context.Draw(3, 0);
            Pass(_psPane, new[] { view.Surfaces[4], view.Surfaces[5] });
            _context.Draw(3, 0);
        }

        // What the overlay reads besides the scene: the plugin's numbers, its map of the rooms, its record of the ground and its water map.
        private static void Reads(Overlay overlay, Case test)
        {
            if (test.NoBuffer)
                return;
            _context.PixelShader.SetConstantBuffer(ShelterFeed.ConstantSlot, _extraBuffer);
            _context.PixelShader.SetShaderResource(ShelterFeed.TextureSlot, test.Canopy ? _mapUnder : _map);
            if (test.Canopy || test.Leans > 0f)
            {
                FallShadow.Bind(_context.PixelShader);
                RainDirections.BindMaps(_context.PixelShader);
                RainDirections.BindSeen(_context.PixelShader);
            }
            _context.PixelShader.SetShaderResource(ShelterFeed.RecordSlot, overlay.NoHeights ? _recordWas : _record);
            if (DropSim.View != null)
            {
                if (overlay.OneWater)
                    _context.PixelShader.SetShaderResource(DropSim.TextureSlot, WaterInOne());
                else
                    DropSim.Bind(_context.PixelShader);
                _context.PixelShader.SetSampler(DropSim.SamplerSlot, DropSim.Sampler);
            }

            _context.PixelShader.SetShaderResource(PaneShadow.TextureSlot, test.Net && !_unbound ? _net?.Picture : null);
            if (Resolved.Now.PuddleEdge + Resolved.Now.PuddleMargin + Resolved.Now.WindRipples > 0f)
            {
                if (PuddleShore.View == null)
                    PuddleShore.Make(_device, PuddleShore.Drawn());
                PuddleShore.Bind(_context.PixelShader);
            }
        }

        // The water maps as they were kept once, for an overlay from then: all nine in one picture. (They have to be of one size for it, as they are with the rows at their defaults.)
        private static Texture2D _inOne;
        private static ShaderResourceView _inOneView;

        private static ShaderResourceView WaterInOne()
        {
            DropSim.Set set = DropSim.Main;
            if (_inOne == null)
            {
                Texture2DDescription made = set.Maps.Description;
                made.ArraySize = 9;
                _inOne = new Texture2D(_device, made);
                _inOneView = new ShaderResourceView(_device, _inOne);
            }

            for (int map = 0; map < 9; map++)
                _context.CopySubresourceRegion(set.Sheets[map / 3].Maps, map % 3, null, _inOne, map);
            return _inOneView;
        }

        private static void Draw(Overlay overlay, Case test, View view)
        {
            Over(test, view);
            // The overlay on the solid surfaces, a kind at a time. (Each leaves alone every pixel that is not of its kind, so
            // only the first may clear the pictures.)
            for (int kind = 0; kind < 4; kind++)
            {
                if (kind == 3)
                {
                    // The solid surfaces lit: what is seen through the glass, and what the glass bends.
                    Pass(_psLight, new[] { _lit }, At(6, _made[0].From), At(7, _made[1].From), At(8, _made[2].From));
                    _context.Draw(3, 0);
                }

                if (kind == 0 || kind == 3)
                    Pass(overlay.Parts[kind], kind == 3 ? _glass : _made);
                else
                    _context.PixelShader.Set(overlay.Parts[kind]);

                for (int n = 0; n < 6; n++)
                    _context.PixelShader.SetShaderResource(n, view.Surfaces[n].From);
                if (kind == 3)
                {
                    _context.PixelShader.SetShaderResource(18, _lit.From);
                    _context.PixelShader.SetShaderResource(21, view.Depth.From);
                }

                Reads(overlay, test);
                _context.Draw(3, 0);
            }

            Pass(_psFinal, new[] { _shown }, At(9, _glass[0].From), At(18, _lit.From));
            _context.Draw(3, 0);
            _context.ClearState();

            overlay.Out = new float[Solids + Glasses][];
            for (int n = 0; n < Solids + Glasses; n++)
                overlay.Out[n] = ReadFloats(n < Solids ? _made[n] : _glass[n - Solids]);
            overlay.Shown = ReadShown();
        }

        // Exercise the material path without relying on a change being visible in the scene pictures.
        private static bool Foliage(string stub, string overlay, Overlay current, StringBuilder said)
        {
            var probe = new Built
            {
                Name = "foliage", Entry = "PSFoliage", Profile = "ps_5_0", Overlay = overlay,
                Macros = new[] { new ShaderMacro("STUB_WITH_OVERLAY", "1"), new ShaderMacro("RENDERING_PASS", "0"),
                    new ShaderMacro("STUB_KIND", "1"), new ShaderMacro("STUB_FOLIAGE", "1"), new ShaderMacro("ALPHA_MASKED", "1") }
            };
            Compile(stub, new List<Built> { probe });
            if (probe.Error != null)
                throw new InvalidOperationException(probe.Error);

            bool ok = true;
            using (var ps = new PixelShader(_device, probe.Code))
            foreach (float carried in new[] { 1f, 0f })
            {
                var test = new Case { Falling = Materials.Snow, Snow = carried, Falls = carried, SnowLine = 600f };
                SetWeather(test);
                MakeRecord(test);
                Give(_frameBuffer, MakeFrameConstants(test, Views[0]));
                Give(_extraBuffer, MakeConstants(test, Views[0]));
                Pass(ps, new[] { _made[0] });
                _context.Rasterizer.SetViewport(0, 0, 4, 1);
                Reads(current, test);
                _context.Draw(3, 0);
                float[] p = ReadFloats(_made[0]);
                bool match = p[0] == 0f && p[1] == 0f && p[2] == 0f && p[4] > 0.99f && p[5] > 0.99f
                    && p[3] == 1f && p[7] == 1f && p[11] == 1f && p[15] == 0f
                    && p[8] == 0f && (carried > 0f ? p[12] > 0.5f : p[12] == 0f);
                said.AppendFormat(CultureInfo.InvariantCulture,
                    "  local sky on leaves only, carried {0}, valley {1:F2}, loose {2:F2}, mountain {3:F2}, underside {4:F2}, hull {5:F2} {6}",
                    carried, p[0], p[2], p[4], p[8], p[12], match ? "OK" : "FAILED").AppendLine();
                ok &= match;
            }
            return ok;
        }

        private static float[] ReadFloats(Target target)
        {
            var read = new float[Wide * Tall * 4];
            _context.CopyResource(target.Picture, _readFloats);
            SharpDX.DataBox box = _context.MapSubresource(_readFloats, 0, MapMode.Read, MapFlags.None);
            for (int y = 0; y < Tall; y++)
                System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, read, y * Wide * 4, Wide * 4);
            _context.UnmapSubresource(_readFloats, 0);
            return read;
        }

        private static byte[] ReadShown()
        {
            var read = new byte[Wide * Tall * 4];
            _context.CopyResource(_shown.Picture, _readBytes);
            SharpDX.DataBox box = _context.MapSubresource(_readBytes, 0, MapMode.Read, MapFlags.None);
            for (int y = 0; y < Tall; y++)
                System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, read, y * Wide * 4, Wide * 4);
            _context.UnmapSubresource(_readBytes, 0);
            return read;
        }

        // ---- how long it takes ---------------------------------------------------------------------------------------

        // How long the card takes over the overlay on the ground of a view, in milliseconds to a million pixels of ground: the same
        // ground drawn many times over, by the card's own clock. Least of a few goes, since anything else the card has to do only adds to it.
        private static double Takes(Overlay overlay, Case test, View view, int pixels)
        {
            const int Over = 60, Goes = 7;
            double least = double.MaxValue;
            using (var whole = new Query(_device, new QueryDescription { Type = QueryType.TimestampDisjoint }))
            using (var before = new Query(_device, new QueryDescription { Type = QueryType.Timestamp }))
            using (var after = new Query(_device, new QueryDescription { Type = QueryType.Timestamp }))
            {
                for (int go = 0; go < Goes; go++)
                {
                    Pass(overlay.Parts[2], _made);
                    for (int n = 0; n < 6; n++)
                        _context.PixelShader.SetShaderResource(n, view.Surfaces[n].From);
                    Reads(overlay, test);
                    _context.Begin(whole);
                    _context.End(before);
                    for (int n = 0; n < Over; n++)
                        _context.Draw(3, 0);
                    _context.End(after);
                    _context.End(whole);
                    _context.Flush();
                    QueryDataTimestampDisjoint clock;
                    long from, to;
                    while (!_context.GetData(whole, AsynchronousFlags.None, out clock) || !_context.GetData(before, AsynchronousFlags.None, out from) || !_context.GetData(after, AsynchronousFlags.None, out to))
                        Thread.Sleep(1);
                    if (!clock.Disjoint && clock.Frequency > 0)
                        least = Math.Min(least, (to - from) * 1000.0 / clock.Frequency / Over / (pixels / 1e6));
                }
            }

            _context.ClearState();
            return least;
        }

        // The ground of two views, with nothing lying on it and with a good deal, by one text of the overlay and by the other.
        private static void SayTimes(StringBuilder said, Overlay now, Overlay was, string settings)
        {
            said.AppendLine().AppendLine("the ground's shader on the card, milliseconds to a million pixels of ground (all of the stand-in's work on them in it):");
            foreach (string name in new[] { "fair", "rain-under-snowy-hills", "snow-half", "mixed-thaw" })
            {
                Case test = Array.Find(Cases, one => one.Name == name);
                Settings.Restore(settings);
                SetWeather(test);
                MakeRecord(test);
                said.Append("  ").Append(name.PadRight(24));
                foreach (View view in new[] { Views[6], Views[7] })
                {
                    int pixels = 0;
                    float[] kinds = ReadFloats(view.Surfaces[1]);
                    for (int n = 3; n < kinds.Length; n += 4)
                        pixels += Math.Abs(kinds[n] - 3f) < 0.5f ? 1 : 0;
                    Give(_frameBuffer, MakeFrameConstants(test, view));
                    Give(_extraBuffer, MakeConstants(test, view));
                    double takes = Takes(now, test, view, Math.Max(pixels, 1));
                    said.Append("  ").Append(view.Name).Append(" ").Append(takes.ToString("0.000", CultureInfo.InvariantCulture));
                    if (was != null)
                        said.Append(" (").Append(Takes(was, test, view, Math.Max(pixels, 1)).ToString("0.000", CultureInfo.InvariantCulture)).Append(" with the one compared with)");
                }

                said.AppendLine();
            }
        }

        // The ground of the two ground views in rain that has not wetted it yet, by one text of the overlay and by the other: on whatever draws, the processor too.
        private static void SayDryTimes(StringBuilder said, Overlay now, Overlay was, Case test)
        {
            said.Append("; the ground's shader, ms to a million pixels of it:");
            foreach (View view in new[] { Views[6], Views[7] })
            {
                int pixels = 0;
                float[] kinds = ReadFloats(view.Surfaces[1]);
                for (int n = 3; n < kinds.Length; n += 4)
                    pixels += Math.Abs(kinds[n] - 3f) < 0.5f ? 1 : 0;
                Give(_frameBuffer, MakeFrameConstants(test, view));
                Give(_extraBuffer, MakeConstants(test, view));
                double took = Takes(now, test, view, Math.Max(pixels, 1)), tookWas = Takes(was, test, view, Math.Max(pixels, 1));
                said.Append(" ").Append(view.Name).Append(" ").Append(took.ToString("0.0", CultureInfo.InvariantCulture)).Append(" (").Append(tookWas.ToString("0.0", CultureInfo.InvariantCulture)).Append(" with the one compared with)");
            }
        }

        // ---- comparing -----------------------------------------------------------------------------------------------

        private static readonly string[] Channels =
        {
            "colour red", "colour green", "colour blue", "metal", "facing x", "facing y", "facing z", "gloss", "light all round", "glow", "distance", "kind",
            "glass red", "glass green", "glass blue", "glass cover", "glass say", "glass distance", "-", "-"
        };

        private sealed class Difference
        {
            public long Pixels, Over;       // how many pixels differ at all, and by more than Little
            public float Most;
            public string Where = "";

            // (Without the ground: nor the glass, since the ground is seen through it.)
            public void Add(float[][] one, float[][] other, string view, bool ground)
            {
                for (int p = 0; p < Wide * Tall; p++)
                {
                    if (!ground && other[2][p * 4 + 3] > 2.5f)
                        continue;

                    bool any = false, over = false;
                    for (int n = 0; n < (ground ? one.Length : Solids); n++)
                    {
                        for (int c = 0; c < 4; c++)
                        {
                            float a = one[n][p * 4 + c], b = other[n][p * 4 + c];
                            if (a.Equals(b))
                                continue;

                            any = true;
                            float off = float.IsNaN(a) || float.IsNaN(b) ? float.PositiveInfinity : Math.Abs(a - b);
                            over |= off > Little;
                            if (off > Most)
                            {
                                Most = off;
                                Where = Channels[n * 4 + c] + " at " + p % Wide + ", " + p / Wide + " of \"" + view + "\" (" + a.ToString("R", CultureInfo.InvariantCulture) + " against " + b.ToString("R", CultureInfo.InvariantCulture) + ")";
                            }
                        }
                    }

                    if (any)
                        Pixels++;
                    if (over)
                        Over++;
                }
            }

            public string Said()
            {
                return Pixels == 0 ? "the same to the last bit"
                    : Pixels + " pixels differ, " + Over + " by more than 1/1024; most " + Most.ToString("G4", CultureInfo.InvariantCulture) + ", " + Where;
            }
        }

        // ---- the settings and the drops ------------------------------------------------------------------------------

        // The weather where the camera is, as the plugin would have worked it out from the game. (Nothing here asks the game.)
        private static void SetWeather(Case test)
        {
            WeatherState.Type = test.Falling.Number;
            WeatherState.Intensity = test.Falls;
            WeatherState.DebugView = test.DebugView;
            WeatherState.Up = Up;
            WeatherState.East = East;
            WeatherState.North = North;
            WeatherState.Gravity = 1f;
            WeatherState.AirDensity = 1f;
            WeatherState.AirPressure = 1f;
            WeatherState.WindDirection = WindWay;
            WeatherState.WindSpeedSteady = WeatherState.WindSpeedNow = test.Still ? 0f : WindSpeed;
            WeatherState.FallSpeedNow = WeatherState.FallSpeedAuto ? WeatherState.AutoFallSpeed(WeatherState.Type, 1f, 1f) : WeatherState.FallSpeed;
            WeatherState.GroundFlow = WeatherState.WindDirection * WeatherState.WindSpeedNow - Up * WeatherState.FallSpeedNow;
            WeatherState.RainDropAmountNow = WeatherState.RainDropAmountAuto ? WeatherState.AutoDropAmount(test.Falls) : WeatherState.RainDropAmount;
            WeatherState.TerrainEnabled = true;
            WeatherState.ShelterEnabled = true;
            Resolved.Fresh();
        }

        private static PaneShadow _net;         // of the scene being drawn; null: none
        private static bool _unbound;           // drawn without it all the same, for comparing

        // The glass of the base, and what is solid on it, for the rain shadow on its windows.
        private static List<PaneShadow.Panes> BaseGlass()
        {
            var items = new List<Scene.GlassItem>();
            foreach (bool slanted in new[] { false, true })
            {
                // (The room's: 5 m by 5 m, upright. The cabin's: across its cells at a slant.)
                Vector3 middle = slanted ? new Vector3(-7.5f, 0f, 3.75f) : new Vector3(3.75f, 1.25f, -1.25f), normal = slanted ? Vector3.Normalize(new Vector3(-1f, 1f, 0f)) : Vector3.Left;
                Vector3 up = slanted ? Vector3.Normalize(new Vector3(1f, 1f, 0f)) * 1.7677f : Vector3.Up * 2.5f, along = Vector3.Backward * 2.5f;
                var places = new List<Scene.GlassPlace>();
                for (float a = -0.95f; a < 1f; a += 0.1f)
                    for (float b = -0.95f; b < 1f; b += 0.1f)
                        places.Add(new Scene.GlassPlace { At = up * a + along * b, Normal = normal });
                items.Add(new Scene.GlassItem { Centre = middle, Radius = 3.6f, Faces = new[] { normal }, Places = places.ToArray(), At = Matrix.CreateTranslation(middle) });
            }

            return new List<PaneShadow.Panes> { new PaneShadow.Panes { Grid = 102, Items = items.ToArray(), Own = true } };
        }

        // What the net says of the room's window, at two heights from its one end to the other, and how many drops its map has there.
        private static string OnTheWindow()
        {
            Func<float, string> number = value => value.ToString("0.00", CultureInfo.InvariantCulture);
            Vector3 fall = (Vector3)Vector3D.TransformNormal((Vector3D)WeatherState.FlowOf(Materials.Rain), MatrixD.Invert(_base));
            var said = new StringBuilder("the fall on the base (" + number(fall.X) + ", " + number(fall.Y) + ", " + number(fall.Z) + ") m/s; fall/fall and spray/on the map, and drops to a square metre, along the room's window");
            foreach (float y in new[] { 3.4f, 0.4f })
            {
                said.Append(y > 1f ? ", high: " : "; low: ");
                for (float z = -3.4f; z < 1.2f; z += 1.1f)
                {
                    uint texel = _net.TexelAt(new Vector3(3.74f, y, z), Vector3.Right);
                    int many = 0;
                    DropSim.Plane plane = DropSim.Main.Planes[3];
                    for (int i = 0; i < plane.Used; i++)
                        many += plane.Sitting[i].R > 0f && Math.Abs(plane.Sitting[i].X * DropSim.Scales[1] - y) < 0.35f && Math.Abs(plane.Sitting[i].Y * DropSim.Scales[1] - z) < 0.35f ? 1 : 0;
                    said.Append(number((texel & 255) / 255f)).Append('/').Append(number((texel >> 8 & 255) / 255f)).Append('/').Append(number((texel >> 24) / 255f)).Append(' ').Append((int)(many / 0.49f)).Append("  ");
                }
            }

            return said.ToString();
        }

        private static FallShadow.State OverTheBase(bool roof)
        {
            byte[] map = MakeMap();
            var blocks = new FallShadow.Blocks { Cells = new ulong[2 * map.Length], X = MapSize.X, Y = MapSize.Y, Z = MapSize.Z };
            for (int cell = 0; cell < map.Length; cell++)
            {
                int x = cell % MapSize.X + MapLow.X, y = cell / MapSize.X % MapSize.Y + MapLow.Y, z = cell / MapSize.X / MapSize.Y + MapLow.Z;
                bool over = roof && y == 2 && x >= 0 && x <= 1 && z >= -2 && z <= -1;       // (over the half of the window at -Z)
                for (int part = 0; part < 64; part++)
                    if (roof && (map[cell] == 255 || map[cell] == 254 && x == 2 && (part & 3) == 0 || over && (part >> 2 & 3) == 0))
                        BlockCover.Put(blocks.Cells, cell, part, 3);
            }

            var state = new FallShadow.State { Blocks = blocks, Count = 1 };
            for (int way = 0; way < FallShadow.Ways; way++)
                state.Goes[way] = WeatherState.FlowOf(Materials.Rain);
            state.Grids[0] = new FallShadow.Grid { Id = 102, WorldInv = MatrixD.Invert(_base), Size = 2.5, Min = MapLow, Dims = MapSize };
            return state;
        }

        // Runs the real drops on the base for so long, the camera at the room's window.
        private static bool Rain(float level, float seconds, FallShadow.State over = null)
        {
            FallShadow.Asker asks = over != null ? FallShadow.Ask(over, _base, FallShadow.Falling, 102) : null;
            if (_net != null)
                _net.Follow(102, BaseGlass(), Views[1].Eye);
            MatrixD inverse = MatrixD.Invert(_base);
            Vector3 air = (Vector3)Vector3D.TransformNormal((Vector3D)WeatherState.Air, inverse), up = (Vector3)Vector3D.TransformNormal((Vector3D)Up, inverse);
            for (int n = 0; n < (int)(seconds * 60f); n++)
            {
                var input = new DropSim.Inputs
                {
                    Grid = 102,
                    Camera = _rainEye ?? Views[1].Eye,
                    Up = up,
                    Air = air,
                    Seconds = 1f / 60f,
                    Level = level,
                    Amount = WeatherState.RainDropAmountNow,
                    Size = WeatherState.DropSizeNow,
                    Wander = WeatherState.RainWander,
                    Vary = WeatherState.RainVary,
                    Spread = WeatherState.RainSpread,
                    SmallGrip = WeatherState.RainSmallGrip,
                    Jag = WeatherState.RainJag,
                    WipeSeconds = WeatherState.RainFrostSeconds,
                    Fall = (Vector3)Vector3D.TransformNormal((Vector3D)WeatherState.FlowOf(Materials.Rain), inverse),
                    Lee = WeatherState.RainLee,
                    Even = true,
                    Soaked = level > 0f ? 2000f : 0f,       // (it has rained for some minutes already)
                    Slip = 1f / Math.Max(WeatherState.RainFriction, 0.1f),
                };
                if (_net != null)
                {
                    _net.Step(asks, asks, 1f / 60f, 0.3f, null);
                    input.Kept = _net;
                }

                if (!DropSim.Step(DropSim.Main, _device, ref input))
                    return false;
            }

            _net?.Send(_device);

            return true;
        }

        // ---- the whole of it -----------------------------------------------------------------------------------------

        /// <summary>
        /// Draws every scene with one text of the overlay and, if another is given, with that too, and compares the two.
        /// To be called on a thread with a deep stack of its own making: see tools\overlay-check.ps1.
        /// </summary>
        /// <param name="stub">The text of Shaders\OverlayStub.hlsl.</param>
        /// <param name="overlay">The overlay to be looked at.</param>
        /// <param name="against">The overlay to compare it with, or null.</param>
        /// <param name="approved">The settings of the approved rain, as a settings file's text.</param>
        /// <param name="settings">The settings for every other scene, the same way; null for the built-in ones.</param>
        /// <param name="folder">Where the pictures go, one sheet a scene; null for none.</param>
        /// <param name="only">Only scenes with this in their name; null for all.</param>
        /// <param name="both">Also draw sheets of the overlay compared with.</param>
        /// <param name="hardware">Draw on the graphics card itself, and time the ground's shader on it. Otherwise the processor stands in for one, and nothing is timed.</param>
        internal static string Run(string stub, string overlay, string against, string approved, string settings, string folder, string only, bool both, bool hardware, out bool passed)
        {
            var said = new StringBuilder();
            passed = false;
            var held = new List<IDisposable>();
            bool sizes = only == DropSizes || only == DropRows;
            _glassSmall = only == GlassGustsSmall;
            bool gusts = (only == GlassGustsOnly || _glassSmall) && folder != null || only == GlassGustsTime;
            _keepIn = (sizes || gusts) && folder != null ? folder : Environment.GetEnvironmentVariable("WS_KEEP_SHADERS");
            if (sizes && hardware) { Wide = 3840; Tall = 2160; }
            else if (only == DropRows || gusts) { Wide = 1920; Tall = 1080; }
            PuddleShore.TestFills = true;       // (its picture is made on the way, Reads)
            try
            {
                // The shaders: what stands in for the game once, then each overlay for each kind of surface.
                var standing = new List<Built>
                {
                    new Built { Name = "full screen", Entry = "VSFull", Profile = "vs_5_0" },
                    new Built { Name = "scene", Entry = "PSScene", Profile = "ps_5_0" },
                    new Built { Name = "panes", Entry = "PSPane", Profile = "ps_5_0" },
                    new Built { Name = "light", Entry = "PSLight", Profile = "ps_5_0" },
                    new Built { Name = "final", Entry = "PSFinal", Profile = "ps_5_0" },
                };
                // (The texts that are compared are built at the same time as one another, so that how long each takes can be set side by side.)
                List<Built> now = Wanted("this", overlay, false), was = against != null ? Wanted("that", against, true) : new List<Built>(), asWas = against != null ? Wanted("this, specks and the ground's up as they were,", overlay, true) : new List<Built>();
                Compile(stub, standing);
                var timed = new List<Built>(now);
                timed.AddRange(was);
                Compile(stub, timed);
                Compile(stub, asWas);
                var all = new List<Built>(standing);
                all.AddRange(timed);
                all.AddRange(asWas);
                foreach (Built one in all)
                {
                    if (one.Error != null)
                        return said.Append("The shader \"").Append(one.Name).Append("\" did not build: ").AppendLine(one.Error).ToString();
                }

                said.AppendLine("overlay, by the kind of surface it is built for (stand-in for the game's shader; seconds to build, instructions):");
                for (int n = 0; n < 4; n++)
                {
                    said.Append("  ").Append(Parts[n].PadRight(8)).Append(now[n].Seconds.ToString("0.00", CultureInfo.InvariantCulture)).Append(" s, ").Append(now[n].Instructions).Append(" instructions");
                    if (against != null)
                        said.Append("   (compared with: ").Append(was[n].Seconds.ToString("0.00", CultureInfo.InvariantCulture)).Append(" s, ").Append(was[n].Instructions).Append("; instructions ")
                            .Append((100.0 * now[n].Instructions / was[n].Instructions - 100.0).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture)).Append("%)");
                    said.AppendLine();
                }

                MakeWorld();
                _device = Keep(held, new Device(hardware ? DriverType.Hardware : DriverType.Warp, DeviceCreationFlags.None));
                _context = _device.ImmediateContext;
                _vs = Keep(held, new VertexShader(_device, standing[0].Code));
                _psScene = Keep(held, new PixelShader(_device, standing[1].Code));
                _psPane = Keep(held, new PixelShader(_device, standing[2].Code));
                _psLight = Keep(held, new PixelShader(_device, standing[3].Code));
                _psFinal = Keep(held, new PixelShader(_device, standing[4].Code));
                _frameBuffer = Keep(held, new Buffer(_device, new BufferDescription(22 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                _extraBuffer = Keep(held, new Buffer(_device, new BufferDescription(ShelterFeed.FloatCount * 4, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));
                SamplerStateDescription sampling = SamplerStateDescription.Default();
                sampling.Filter = Filter.MinMagMipPoint;
                _point = Keep(held, new SamplerState(_device, sampling));
                sampling.Filter = Filter.MinMagMipLinear;
                _linear = Keep(held, new SamplerState(_device, sampling));
                RasterizerStateDescription raster = RasterizerStateDescription.Default();
                raster.CullMode = CullMode.None;
                _raster = Keep(held, new RasterizerState(_device, raster));
                _made = new Target[Solids];
                for (int n = 0; n < Solids; n++)
                    _made[n] = Keep(held, new Target(_device, Format.R32G32B32A32_Float));
                _glass = new Target[Glasses];
                for (int n = 0; n < Glasses; n++)
                    _glass[n] = Keep(held, new Target(_device, Format.R32G32B32A32_Float));
                _lit = Keep(held, new Target(_device, Format.R32G32B32A32_Float));
                _shown = Keep(held, new Target(_device, Format.B8G8R8A8_UNorm));
                _readFloats = Keep(held, Staging(Format.R32G32B32A32_Float));
                _readBytes = Keep(held, Staging(Format.B8G8R8A8_UNorm));

                byte[] map = MakeMap();
                fixed (byte* bytes = map)
                {
                    var made = Keep(held, new Texture3D(_device, new Texture3DDescription
                    {
                        Width = MapSize.X, Height = MapSize.Y, Depth = MapSize.Z, MipLevels = 1, Format = Format.R8_UNorm, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                    }, new[] { new SharpDX.DataBox((IntPtr)bytes, MapSize.X, MapSize.X * MapSize.Y) }));
                    _map = Keep(held, new ShaderResourceView(_device, made));
                }

                MakeUnder(held);

                var record = new Texture2DDescription
                {
                    Width = GroundRecord.Wide, Height = GroundRecord.Tall, MipLevels = 1, ArraySize = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                };
                _recordPicture = Keep(held, new Texture2D(_device, record));
                _record = Keep(held, new ShaderResourceView(_device, _recordPicture));
                _recordPictureWas = Keep(held, new Texture2D(_device, record));
                _recordWas = Keep(held, new ShaderResourceView(_device, _recordPictureWas));

                Overlay one_ = Keep(held, Make(now)), other = against != null ? Keep(held, Make(was)) : null, quiet = against != null ? Keep(held, Make(asWas)) : null;
                if (other != null)
                {
                    other.NoHeights = !against.Contains("ws_flat");
                    other.OneWater = !against.Contains("WS_WaterFar");
                }

                if (sizes)
                {
                    said.Append(only == DropRows ? LookAtDropRows(stub, settings, one_, other, held, folder, hardware) : LookAtDropSizes(settings, one_, held, folder, hardware));
                    passed = said.ToString().Contains(only == DropRows ? "DROP ROWS PASSED" : "DROP SIZES PASSED");
                    return said.ToString();
                }

                if (gusts)
                {
                    said.Append(LookAtGlassGusts(settings, one_, held, only == GlassGustsTime ? null : folder));
                    passed = said.ToString().Contains("GLASS GUSTS DRAWN");
                    return said.ToString();
                }

                bool oldDrops = other != null && !against.Contains("float WS_RainLess(");
                foreach (View view in Views)
                {
                    view.Surfaces = new Target[6];
                    for (int n = 0; n < 6; n++)
                        view.Surfaces[n] = Keep(held, new Target(_device, Format.R32G32B32A32_Float));
                    view.Depth = Keep(held, new Target(_device, Format.R32_Float));
                    DrawScene(view);
                }

                // Every scene in turn. The settings are put to the scene's own each time, and the drops run afresh whenever what
                // they depend on is not what they were run for.
                string builtIn = Settings.Snapshot(), rained = null;
                int failed = 0, compared = 0, drawn = 0;
                bool materialTest = only == "material-test";
                var seenMode = new bool[FrameTest.MaterialNames.Length];
                var watch = Stopwatch.StartNew();
                said.AppendLine().AppendLine("scenes (" + Views.Length + " views each, " + Wide + " x " + Tall + "; every number the overlay hands on, as 32-bit numbers):");
                foreach (Case test in Cases)
                {
                    if (materialTest ? test.Name != "rain-under-a-canopy" && test.Name != "mixed-snow-after-rain"
                        : !string.IsNullOrEmpty(only) && test.Name.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    Settings.Restore(builtIn);
                    Settings.Restore(test.Approved ? approved : settings);
                    // (Held against an overlay from before the edge of puddles, the new one has to give the same picture to the bit: without it.)
                    if (other != null && !against.Contains("ws_shore"))
                        WeatherState.PuddleEdge = WeatherState.PuddleMargin = WeatherState.WindRipples = 0f;
                    if (other != null && !against.Contains("ws_ripples"))
                        WeatherState.PuddleRipples = 0f;
                    SetWeather(test);
                    if (Drops(test))
                    {
                        string wants = test.Approved + " " + test.Falls + " " + test.Over + " " + test.Net + test.Roof + test.Still;
                        if (rained != wants)
                        {
                            DropSim.Main.Clear();
                            DropSim.Main.Grid = 0;
                            float level = test.Over > 0f ? 0.8f : test.Falls;
                            if (test.Over > 0f && WeatherState.RainDropAmountAuto)
                                WeatherState.RainDropAmountNow = WeatherState.AutoDropAmount(level);
                            _net?.Release();
                            _net = test.Net ? new PaneShadow() : null;
                            if (!Rain(level, 10f, test.Net ? OverTheBase(test.Roof) : null) || (test.Over > 0f && !Rain(0f, test.Over)))
                                return said.AppendLine("The drop simulation failed.").ToString();
                            rained = wants;
                        }

                        WeatherState.RainDropAmountNow = WeatherState.RainDropAmountAuto ? WeatherState.AutoDropAmount(test.Falls) : WeatherState.RainDropAmount;
                    }

                    MakeRecord(test);
                    Difference difference = new Difference(), asItIs = new Difference(), neutral = new Difference();
                    var sheet = new byte[Views.Length][];
                    var otherSheet = new byte[Views.Length][];
                    string mark;
                    using (SHA1 sha = SHA1.Create())
                    {
                        var bytes = new byte[Wide * Tall * 16];
                        for (int n = 0; n < Views.Length; n++)
                        {
                            View view = Views[n];
                            Give(_frameBuffer, MakeFrameConstants(test, view));
                            float[] constants = MakeConstants(test, view);
                            int maps = test.Canopy ? RainDirections.Selector : 0;
                            if (materialTest) constants[ShelterFeed.LandIndex] = maps;
                            Give(_extraBuffer, constants);
                            Draw(one_, test, view);
                            if (materialTest)
                            {
                                var full = one_.Out;
                                for (int mode = 1; mode < seenMode.Length; mode++)
                                {
                                    if (seenMode[mode]) continue;
                                    constants[ShelterFeed.LandIndex] = maps | mode;
                                    Give(_extraBuffer, constants);
                                    Draw(one_, test, view);
                                    var bypass = new Difference();
                                    bypass.Add(one_.Out, full, view.Name, true);
                                    seenMode[mode] = bypass.Pixels > 0;
                                }
                                constants[ShelterFeed.LandIndex] = maps;
                                Give(_extraBuffer, constants);
                                Draw(one_, test, view);
                                var restored = new Difference();
                                restored.Add(one_.Out, full, view.Name, true);
                                if (restored.Pixels != 0)
                                    throw new Exception("Material test failed to restore " + view.Name);
                            }
                            sheet[n] = one_.Shown;
                            foreach (float[] picture in one_.Out)
                            {
                                System.Buffer.BlockCopy(picture, 0, bytes, 0, bytes.Length);
                                sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
                            }

                            // (With nothing over the windows the glass must come out as it does with nothing said of them.)
                            if (test.Net && !test.Roof)
                            {
                                float[][] with = Array.ConvertAll(one_.Out, picture => (float[])picture.Clone());
                                _unbound = true;
                                Draw(one_, test, view);
                                _unbound = false;
                                neutral.Add(with, one_.Out, view.Name, true);
                            }

                            if (other == null)
                                continue;

                            Draw(other, test, view);
                            otherSheet[n] = other.Shown;

                            // Only the historical overlay lacks per-pane thinning. A current reference
                            // must get the same tallest-drop height as the candidate, even in a self-test.
                            if (oldDrops)
                            {
                                constants[ShelterFeed.FlowIndex + 3] = 0f;
                                Give(_extraBuffer, constants);
                                if (test.Must == Must.BeSame)
                                    Draw(one_, test, view);
                            }
                            // (With only rain about, as it is, on everything but the ground. And in any case all of it, with the two things
                            // put back that are new on purpose: what the specks go by, and which way is up on ground that is some way off.)
                            if (test.Must == Must.BeSame)
                                asItIs.Add(one_.Out, other.Out, view.Name, false);
                            Draw(quiet, test, view);
                            difference.Add(quiet.Out, other.Out, view.Name, !test.OwnGround);
                        }

                        sha.TransformFinalBlock(bytes, 0, 0);
                        mark = BitConverter.ToString(sha.Hash).Replace("-", "").Substring(0, 12).ToLowerInvariant();
                    }

                    drawn++;
                    said.Append("  ").Append(test.Name.PadRight(24)).Append(mark);
                    if (test.Snowed > 0f || test.Rained > 0f)
                        said.Append("  (").Append(OnTheBase(test)).Append(")");
                    if (other != null)
                    {
                        bool ok = test.Must == Must.BeLookedAt || difference.Over == 0 && asItIs.Over == 0;
                        compared += test.Must == Must.BeLookedAt ? 0 : 1;
                        failed += ok ? 0 : 1;
                        said.Append("  ").Append(test.Must == Must.BeLookedAt ? "new     " : difference.Pixels == 0 ? "IDENTICAL" : ok ? "NEARLY  " : "DIFFERS ")
                            .Append("  ").Append(test.OwnGround ? "(all but the ground) " : "").Append(difference.Said());
                        if (asItIs.Over > 0)
                            said.Append("; and AS IT IS, on all but the ground: ").Append(asItIs.Said());
                    }

                    if (test.Name == "rain-on-dry-ground" && other != null)
                        SayDryTimes(said, one_, other, test);
                    if (test.Net)
                        said.Append("; ").Append(OnTheWindow());
                    if (test.Net && !test.Roof)
                    {
                        said.Append("; against the same glass with no shadow known: ").Append(neutral.Said());
                        failed += neutral.Pixels > 0 && neutral.Most > 0.02f ? 1 : 0;
                    }

                    said.AppendLine();
                    if (folder != null)
                    {
                        Save(sheet, Path.Combine(folder, "overlay-" + test.Name + ".png"));
                        if (both && other != null)
                            Save(otherSheet, Path.Combine(folder, "overlay-" + test.Name + "-was.png"));
                    }
                }

                if (materialTest)
                    for (int mode = 1; mode < seenMode.Length; mode++)
                    {
                        if (!seenMode[mode]) failed++;
                        said.AppendLine(FrameTest.MaterialNames[mode] + (seenMode[mode] ? " changed and restored" : " did not change"));
                    }
                bool probeFoliage = string.IsNullOrEmpty(only) || string.Equals(only, "foliage", StringComparison.OrdinalIgnoreCase);
                if (probeFoliage)
                {
                    Settings.Restore(builtIn);
                    Settings.Restore(settings);
                    if (!Foliage(stub, overlay, one_, said))
                    {
                        Settings.Restore(builtIn);
                        return said.ToString();
                    }
                }

                if (hardware && string.IsNullOrEmpty(only))
                    SayTimes(said, one_, other, settings);
                Settings.Restore(builtIn);
                said.AppendLine("  " + drawn + " scenes drawn" + (other != null ? " twice and compared" : "") + " in " + watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s, on " + Card());
                if (other != null && compared > 0)
                    said.AppendLine(failed == 0 ? "All " + compared + " scenes that must not change are the same." : failed + " of the " + compared + " scenes that must not change are DIFFERENT.");
                passed = failed == 0 && (drawn > 0 || probeFoliage);
                return said.ToString();
            }
            catch (Exception ex)
            {
                return said.AppendLine("FAILED: " + ex).ToString();
            }
            finally
            {
                _net?.Release();
                _net = null;
                Wide = 640;
                Tall = 360;
                if (sizes) Visor.TestOver();
                DropSim.Release();
                // (What the last scene had put in the feed is taken out again: the plugin's own tests, run after this, go by what is in it.)
                ShelterFeed.Pretend(-1, Vector3.Zero, Vector3.Zero, 0f, 0f, 0f, Vector3.Zero);
                _context?.ClearState();
                _context?.Flush();
                held.Reverse();
                foreach (IDisposable one in held)
                {
                    try { one.Dispose(); } catch { }
                }
            }
        }

        /// <summary>
        /// Whether a block's shader and a pane's, built with the overlay from this folder, expect each thing in the plugin's
        /// constants where ShelterFeed puts it, and the constants and the map of rooms in the slots it binds them to.
        /// </summary>
        internal static bool Layout(string vanilla, string live, out string said)
        {
            var sb = new StringBuilder();
            bool right = true;
            for (int pane = 0; pane < 2; pane++)
            {
                string text = pane == 0 ? ShaderOverride.DescribeConstants(vanilla, live, "WS_Extra") : ShaderOverride.DescribeGlass(vanilla, live, "WS_Extra");
                var found = new Dictionary<string, int>();
                foreach (string line in text.Split('\n'))
                {
                    string[] parts = line.Trim().Split(' ');
                    if (parts.Length == 3)
                        found[parts[0]] = parts[0] == "total" ? int.Parse(parts[2], CultureInfo.InvariantCulture) : int.Parse(parts[1], CultureInfo.InvariantCulture);
                }

                int good = 0, expected = 0;
                Action<string, int> check = (name, at) =>
                {
                    expected++;
                    if (found.TryGetValue(name, out int got) && got == at)
                        good++;
                    else
                        sb.Append("  ").Append(name).Append(": the plugin has it at ").Append(at).Append(", the shader ").AppendLine(found.ContainsKey(name) ? "at " + got : "does not have it");
                };
                foreach (KeyValuePair<string, int> place in ShelterFeed.Places)
                    check(place.Key, place.Value * 4);
                check("total", ShelterFeed.FloatCount * 4);
                check("slot:WS_Extra", ShelterFeed.ConstantSlot);
                check("slot:WS_SealedMap", ShelterFeed.TextureSlot);
                // (And nothing in the shader's that the plugin does not know of.)
                foreach (string name in found.Keys)
                {
                    if (name.StartsWith("ws_", StringComparison.Ordinal) && Array.FindIndex(ShelterFeed.Places, place => place.Key == name) < 0)
                    {
                        sb.Append("  ").Append(name).AppendLine(": the shader has it and the plugin does not say where it is");
                        good--;
                    }
                }

                sb.Append("  ").Append(pane == 0 ? "a block's shader" : "a pane's shader").Append(": ").Append(good).Append(" of ").Append(expected).AppendLine(good == expected ? " places agree with the plugin's, " + ShelterFeed.FloatCount * 4 + " bytes in all" : " places agree with the plugin's: WRONG");
                right &= good == expected;
            }

            said = sb.ToString();
            return right;
        }

        private static Overlay Make(List<Built> parts)
        {
            var made = new Overlay();
            for (int n = 0; n < parts.Count; n++)
                made.Parts[n] = new PixelShader(_device, parts[n].Code);
            return made;
        }

        private static Texture2D Staging(Format format)
        {
            return new Texture2D(_device, new Texture2DDescription
            {
                Width = Wide, Height = Tall, MipLevels = 1, ArraySize = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read,
            });
        }

        private static string Card()
        {
            using (var dxgi = _device.QueryInterface<SharpDX.DXGI.Device>())
            using (Adapter adapter = dxgi.Adapter)
                return adapter.Description.Description.Trim('\0', ' ');
        }

        // The views of one scene on one sheet, four across, each with its name on it.
        private static void Save(byte[][] views, string path)
        {
            const int across = 4;
            int down = (views.Length + across - 1) / across;
            using (var sheet = new System.Drawing.Bitmap(Wide * across, Tall * down, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                System.Drawing.Imaging.BitmapData into = sheet.LockBits(new System.Drawing.Rectangle(0, 0, sheet.Width, sheet.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, sheet.PixelFormat);
                for (int n = 0; n < views.Length; n++)
                {
                    for (int y = 0; y < Tall; y++)
                        System.Runtime.InteropServices.Marshal.Copy(views[n], y * Wide * 4, into.Scan0 + (n / across * Tall + y) * into.Stride + n % across * Wide * 4, Wide * 4);
                }

                sheet.UnlockBits(into);
                using (System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(sheet))
                using (var font = new System.Drawing.Font("Segoe UI", 11f))
                {
                    for (int n = 0; n < views.Length; n++)
                    {
                        graphics.DrawString(Views[n].Name, font, System.Drawing.Brushes.Black, n % across * Wide + 7, n / across * Tall + 5);
                        graphics.DrawString(Views[n].Name, font, System.Drawing.Brushes.White, n % across * Wide + 6, n / across * Tall + 4);
                    }
                }

                sheet.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
}
