using System;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    /// <summary>
    /// The new drawing of the cloud: the contract between its parts, in C# (near-far-plan.md, sections 2 and 5). Owner: the joiner (the whole).
    /// Read only for the map builder and the rays builder: a change is asked of the joiner by a line in docs-research/tools/night/mail/whole.txt.
    /// Shaders/CloudDraw.hlsl has the same for the card; tools/cloud-draw-check.ps1 holds the two together (Ends and Over over 1,000 lines).
    /// </summary>
    internal static class DrawContract
    {
        // ---- sizes ----
        public const int ListMost = 524288;         // entries in the list of lines, 16 bytes each (8 MB), both kinds, one list for both lots
        public const int EntryBytes = 16;
        public const int LooksMost = 160;           // DrawLooksMost: the most looks a line of either kind may have
        public const float Tolerance = 8f;          // how far off what was foretold may be at g = 1, steps of 255
        public const int MapShots = 40;             // photographs a frame at the most
        public const int PlacesInTile = 5184;       // 72 x 72 places of a photograph's tile
        public const uint MapKind = 0x80000000u;
        public const int CutStep = 16;              // pixels from one corner of Cut to the next

        // ---- slots (texture registers of the new drawing's shaders; the near rays' own pictures are theirs, CloudDrawNear.hlsl) ----
        public const int SlotList = 65, SlotMapShots = 66, SlotCut = 67, SlotFarLight = 68, SlotFarDistance = 69, SlotCutNearest = 98;
        public const int ConstantsSlot = 8;         // DrawConstants, b8

        // ---- fault parts (Faults.cs) ----
        public const int FaultNear = 22, FaultMap = 23;

        /// <summary>Kind 0, a near ray: code 0 = 16 px, 1 = 8, 2 = 4, 3 = 2; (i, j) the corner in that spacing's picture (the +16 is put on here).</summary>
        public static uint NearWhat(uint code, uint i, uint j) => (code << 23) | ((j + 16u) << 12) | (i + 16u);

        /// <summary>Kind 1, a place of the map's photograph: slot 0 to 39, place = i + 72 j.</summary>
        public static uint MapWhat(uint slot, uint place) => MapKind | (slot << 13) | place;

        /// <summary>The cut (2.2): 1/S3 and 1/S1 (per metre) for the line d (unit) from the camera. Everything as in DrawConstants:
        /// went = Wv (m), growth = U (m), toMiddle = M - C (m), h the camera's height over Rb, rb = Rb, w the angle of a pixel; fixedM = drawFixed in metres (0: by itself).
        /// (0, 0) where the map is off.</summary>
        public static Vector2D Ends(Vector3D d, Vector3D went, double growth, Vector3D toMiddle, double h, double rb, double w, double slide, double fixedM, bool mapOn)
        {
            if (!mapOn)
                return new Vector2D(0.0, 0.0);
            if (fixedM > 0.0)
                return new Vector2D(3.0 / fixedM, 1.0 / fixedM);
            double q = h * (2.0 * rb + h), b = Vector3D.Dot(-toMiddle, d), inside = b * b - q;
            bool meets = h > 0.0 && b < 0.0 && inside > 0.0;
            double root = Math.Sqrt(Math.Max(inside, 0.0)), p = meets ? q / (root - b) : 1e30;
            double o = meets ? SmoothStep(0.15, 0.22, root / rb) : 0.0;
            Vector3D across = went - d * Vector3D.Dot(went, d);
            double side = Math.Sqrt(across.LengthSquared() + 0.09 * went.LengthSquared());
            double k = (2.0 - o) * slide, slid = side + growth;
            double s1 = slid / Math.Max(k * w + side * o / p, 1e-12), s3 = slid / Math.Max(3.0 * k * w + side * o / p, 1e-12);
            s1 = s1 + (Math.Min(s1, p) - s1) * o;
            s3 = s3 + (Math.Min(s3, p) - s3) * o;
            return new Vector2D(1.0 / Math.Max(s3, 50.0), 1.0 / Math.Max(s1, 50.0));
        }

        /// <summary>The map's share of the density at distance t (m) on a line with these ends: 0 nearer than S3, 1 beyond S1.</summary>
        public static double Over(double t, Vector2D ends)
        {
            if (ends.X <= 0.0)
                return 0.0;
            double span = ends.X - ends.Y;
            double u = span > 1e-12 ? Saturate((ends.X - 1.0 / Math.Max(t, 1e-3)) / span) : (t * ends.X >= 1.0 ? 1.0 : 0.0);
            return u * u * (3.0 - 2.0 * u);
        }

        public static double Saturate(double x) => x < 0.0 ? 0.0 : x > 1.0 ? 1.0 : x;

        public static double SmoothStep(double a, double b, double x)
        {
            double t = Saturate((x - a) / (b - a));
            return t * t * (3.0 - 2.0 * t);
        }

        public const double LidToday = 109800.0;

        /// <summary>The work budget (section 6): the lid at a given detail and window. Work = rays + looks / 55. 109,800 is today's walk at draw scale 8 beside a cloud at the
        /// owner's 2740 x 1434; the near rays go in one lot since 16 December and take half the time for the same work, so half as much again is allowed and the whole is still cheaper than that.</summary>
        public static double Lid(double detail, int width, int height) => LidToday * 1.5 * detail * (width * (double)height / LidPixels);

        /// <summary>The window the lid was measured at: the owner's 2740 x 1434 of December 2026.</summary>
        public const double LidPixels = 3.93e6;

        /// <summary>
        /// The far map's work, of the lid (section 6; Govern). The near rays have what they ask for first, up to three quarters; the map has the rest, never less than a quarter,
        /// or than half while it is filling. That share grows with the window as the lid does, but a photograph is 5,184 rays at any size of window: at 3840 x 2160 the map was
        /// given 2.1 times what it was measured with and spent it (review of 21 December 2026). So while nothing presses it has the share of the measured window and no more
        /// (`lift` 0), and the whole of today's when something does (`lift` 1: MapLift).
        /// </summary>
        public static double MapWork(double lid, double nearWork, bool filling, double pixels, double lift)
        {
            double far = lid / 1.5, share = Math.Min(Math.Max(far - nearWork, far * (filling ? 0.5 : 0.25)), far * 0.75);
            double measured = Math.Min(1.0, LidPixels / Math.Max(pixels, 1.0));
            return share * (measured + (1.0 - measured) * Saturate(lift));
        }

        /// <summary>
        /// When the far map is given more than the measured window's share (0: not, 1: all of today's): where leaves in view have nothing to be drawn with (`empty`, their
        /// share: all of it from a twentieth), where the camera goes fast past the cloud (m/s, from 10 to 30) or turns (degrees a second, from 10 to 30: new leaves come into
        /// view), and where the photographs that are clearly wrong (MapPlan.Urgent) would wait longer for the measured share than a tenth of a second (all of it from three tenths).
        /// </summary>
        public static double MapLift(double empty, double speed, double turn, double urgentSeconds) =>
            Math.Max(Math.Max(Saturate(empty / 0.05), Saturate((speed - 10.0) / 20.0)), Math.Max(Saturate((turn - 10.0) / 20.0), Saturate((urgentSeconds - 0.1) / 0.2)));
    }

    /// <summary>The constants of every shader of the new drawing, b8 (the same order as Shaders/CloudDraw.hlsl).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DrawConstants
    {
        public Vector4 CutWent;     // xyz Wv (m), w U (m)
        public Vector4 CutBall;     // xyz M - C (m, from doubles), w h
        public Vector4 CutMore;     // x Rb, y w, z drawSlide, w drawFixed (m)
        public Vector4 CutUse;      // x 0.15, y 0.22, z map on, w drawShow
        public Vector4 DrawGrid;    // x, y Cut corners across, down; z 16; w g
        public Vector4 DrawWind;    // xyz wind (m/s), w dt
        public Vector4 DrawLook;    // x 160, y tolerance 8, z near lid in work, w jumped
        public Vector4 DrawPace;    // x T, y rate, z fps, w spare
    }

    internal static unsafe partial class Sky
    {
        /// <summary>
        /// Everything a part of the new drawing is given about one frame (render thread only; made by CloudDraw.Frame). Distances in metres,
        /// directions unit length, in the world's axes; the camera is the origin of everything the shaders get.
        /// </summary>
        internal struct DrawFrame
        {
            public Device Device;
            public DeviceContext Context;
            public int Width, Height;
            public Vector3D CameraFromMiddle;           // the camera from the planet's middle (doubles)
            public Vector3D Ahead, Right, Upward;       // the camera's axes
            public Vector3D Sun;                        // towards the sun
            public double TanX, TanY;                   // tangent of half the field of view across and down
            public double Low, Depth;                   // the slab cloud is looked for in: its floor's radius and its depth
            public double Seconds;                      // since the last frame
            public double Clock;                        // the drawing's own clock, seconds (frames added up; never the wall clock)
            public double Rate;                         // the weather clock's speed against the game's
            public Vector3D Velocity;                   // the camera's own (m/s)
            public Vector3D Wind;                       // the weather's wind in the middle of the view (m/s)
            public bool Jumped;                         // the camera jumped: nothing of the last frame counts
            public ShaderResourceView Depth3D;          // the game's depth picture (null offline: what the picture drew)
            public ShaderResourceView Maps;             // the game's shadow maps (null offline)
            public Buffer MapSettings;
            public Vector3 Moved, WasBack;              // where the camera was a frame ago, from where it is; which way its back was then
        }

        /// <summary>One part of the new drawing (the map, the near rays). CloudDraw.Frame calls each in the order of near-far-plan.md section 3, and skips a part that is not Ready.</summary>
        internal interface IDrawPart
        {
            bool Ready { get; }

            /// <summary>Pass P (processor): what this frame asks for, within `work` (rays + looks / 55).</summary>
            void Plan(in DrawFrame f, float work);

            /// <summary>One of the frame's passes, by its number in section 3 (3 cut, 4 map list, 6 rays, 7 map put, 8 far picture, ...). Passes a part has nothing for are passed by.</summary>
            void Record(int pass, in DrawFrame f);

            /// <summary>Lets go of everything on the card.</summary>
            void Release();

            /// <summary>A line for the menu.</summary>
            string Tell();
        }

        /// <summary>The passes of a frame (near-far-plan.md section 3), by number.</summary>
        internal static class DrawPass
        {
            public const int Ride = 1, Solid = 2, Cut = 3, MapList = 4, Which = 5, Rays1 = 6, MapPut = 7, FarPicture = 8, Judge = 9, WhichMore = 10, Rays2 = 11, Fill = 12, Lay = 14;
        }
    }
}
