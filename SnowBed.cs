using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    /// <summary>
    /// What the lying snow lies on: how high the ground near the camera is, to the centimetre, as it is on the screen.
    ///
    /// The planet's ground is drawn by the game from pieces of mesh that it has built (32 cells of a metre each way near by, twice as coarse in each next ring). Those pieces are on the card
    /// already. Here they are drawn once more, straight from above, into four squares of heights round the camera: 5 cm to a cell in the first, twice as much in each next one, the last
    /// reaching some 100 m. Highest surface first: a cave has its roof's top, and what lies under an overhang has no snow anyhow. Trees, stones and blocks are not in those pieces.
    /// The game's shader moves no corner of a piece near by (it has a sum for melting one ring into the next, and never uses it): one ring goes over into the next by dots for a second, and
    /// the squares have the new piece from the first frame of it.
    ///
    /// The squares stand still in the world, in a level frame (At, East, North, Up) that is laid anew only after a kilometre or so, and wrap round: as the camera goes along only the strips
    /// that come into sight are drawn, and otherwise only where a piece has come, gone, or been dug (SnowBed.Pieces.cs finds that by the buffers themselves). In most frames that is nothing.
    ///
    /// Each cell says too whether its height is known, and whether it is the planet's own snow. SnowBed.hlsli reads all of it. SnowBed.Test.cs holds it against the game's picture in play.
    ///
    /// Nothing of the game's is changed. While nobody asks for it (Update not called, Rest called) there is nothing of it: no memory, no time.
    /// Drawing thread only.
    /// </summary>
    internal static unsafe partial class SnowBed
    {
        /// <summary>Cells across a square, how many squares, and metres to a cell of the first. The first two must match SnowBed.hlsli.</summary>
        internal const int Side = 512, Levels = 4;
        internal const float Finest = 0.05f;
        private const int Step = 32;                    // the squares go along by so many cells
        private const int MostWork = 400000;            // corners drawn in a frame before the rest waits for the next

        /// <summary>The level frame: heights and places of the squares are counted in it. `Number` goes up with each new one.</summary>
        internal struct LevelFrame
        {
            public Vector3D At, East, North, Up;
            public int Number;

            public Vector3D To(Vector3D world)
            {
                Vector3D d = world - At;
                return new Vector3D(Vector3D.Dot(d, East), Vector3D.Dot(d, North), Vector3D.Dot(d, Up));
            }
        }

        internal static LevelFrame Frame { get; private set; }

        /// <summary>For the shaders, one for each square: x, y its first cell, z metres to a cell, w 1 if it is there.</summary>
        internal static readonly Vector4[] Squares = new Vector4[Levels];
        internal static ShaderResourceView High { get; private set; }
        internal static ShaderResourceView Mark { get; private set; }

        /// <summary>Whether the squares are there and whole: nothing waits to be drawn.</summary>
        internal static bool Ready { get; private set; }

        /// <summary>For the status line: pieces near by, places waiting to be drawn, and what has been drawn since the start (times and corners).</summary>
        internal static int PiecesNow => Kept.Count;
        internal static int Waiting { get; private set; }
        internal static long Draws, Corners;
        internal static string Trouble;

        /// <summary>Where the ground has become another in this frame (a piece come, gone, or dug), metres in the level frame. Not the strips that only came into sight.</summary>
        internal static readonly List<Box> Changed = new List<Box>();

        private struct Cells
        {
            public int X, Y, Wide, Tall;
            public Cells(int x, int y, int wide, int tall) { X = x; Y = y; Wide = wide; Tall = tall; }
            public bool None => Wide <= 0 || Tall <= 0;

            public Cells In(Cells other)
            {
                int x = Math.Max(X, other.X), y = Math.Max(Y, other.Y);
                return new Cells(x, y, Math.Min(X + Wide, other.X + other.Wide) - x, Math.Min(Y + Tall, other.Y + other.Tall) - y);
            }

            public Cells With(Cells other)
            {
                int x = Math.Min(X, other.X), y = Math.Min(Y, other.Y);
                return new Cells(x, y, Math.Max(X + Wide, other.X + other.Wide) - x, Math.Max(Y + Tall, other.Y + other.Tall) - y);
            }
        }

        private sealed class Square
        {
            public float Cell;
            public bool Any;
            public int X, Y;                            // its first cell
            public readonly List<Cells> Due = new List<Cells>();
            public Cells All => new Cells(X, Y, Side, Side);
        }

        private static readonly Square[] All = new Square[Levels];

        private struct Paper { public Vector4 At; public fixed uint Own[8]; }

        // ---- a frame --------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Once a frame, after the game has taken in its new pieces and before anything is drawn (ShelterFeed.OnFrame is such a place). Draws what has changed, a little in a frame.
        /// `centre`: the middle of the planet. False: there is nothing to go by (yet).
        /// </summary>
        internal static bool Update(Device device, DeviceContext game, Vector3D camera, Vector3D centre)
        {
            if (!Make(device))
                return false;
            long started = Perf.Now();
            Changed.Clear();
            Lay(camera, centre);
            if (!Gather(camera, centre))
            {
                Empty();
                return Ready = false;
            }

            Vector3D at = Frame.To(camera);
            int work = 0;
            bool begun = false;
            Waiting = 0;
            for (int l = 0; l < Levels; l++)
            {
                Square square = All[l];
                // (A square goes along only in a frame in which its strips are drawn too: until then it says truly where it is.)
                int must = 0, n = 0;
                if (work < MostWork)
                    must = Follow(square, at);
                else
                    Waiting++;
                for (; n < square.Due.Count && (n < must || work < MostWork); n++)
                {
                    if (!begun)
                        Begin();
                    begun = true;
                    work += Lies(l, square, square.Due[n].In(square.All));
                }

                square.Due.RemoveRange(0, n);
                Waiting += square.Due.Count;
                Squares[l] = new Vector4(square.X, square.Y, square.Cell, square.Any ? 1f : 0f);
            }

            if (begun)
            {
                _context.ClearState();
                using (CommandList commands = _context.FinishCommandList(false))
                {
                    GpuTime.Open(game);
                    game.ExecuteCommandList(commands, true);
                    GpuTime.Close(game, "snow: heights of the ground");
                }

                Draws++;
                Corners += work;
            }

            Perf.Took("draw: snow, heights of the ground", started, 1.0);
            return Ready = Waiting == 0;
        }

        // The level frame: laid anew once the camera has gone so far that level ground would no longer be level in it.
        private static void Lay(Vector3D camera, Vector3D centre)
        {
            Vector3D from = camera - centre;
            double far = from.Length();
            if (Frame.Number > 0)
            {
                Vector3D gone = Frame.To(camera);
                double most = Math.Min(1000.0, 0.03 * far);
                if (gone.X * gone.X + gone.Y * gone.Y < most * most && Math.Abs(gone.Z) < 3000.0)
                    return;
            }

            Vector3D up = far > 1.0 ? from / far : Vector3D.Up;
            Vector3D east = Vector3D.Cross(Math.Abs(up.Y) < 0.99 ? Vector3D.Up : Vector3D.Right, up);
            east.Normalize();
            Lay(new LevelFrame { At = camera, East = east, North = Vector3D.Cross(up, east), Up = up });
        }

        /// <summary>Lays the level frame by hand; all is drawn anew.</summary>
        internal static void Lay(LevelFrame frame)
        {
            frame.Number = Frame.Number + 1;
            Frame = frame;
            Empty();
        }

        private static void Empty()
        {
            Kept.Clear();
            foreach (Square square in All)
                if (square != null)
                {
                    square.Any = false;
                    square.Due.Clear();
                }
            Array.Clear(Squares, 0, Levels);
        }

        // Moves a square along with the camera, by whole steps, and notes the strips that come into sight, before all else. How many.
        private static int Follow(Square square, Vector3D at)
        {
            int x = (int)Math.Floor(at.X / square.Cell), y = (int)Math.Floor(at.Y / square.Cell);
            int toX = (int)Math.Round(x / (double)Step) * Step - Side / 2, toY = (int)Math.Round(y / (double)Step) * Step - Side / 2;
            if (!square.Any)
            {
                square.Any = true;
                square.X = toX;
                square.Y = toY;
                square.Due.Clear();
                square.Due.Add(square.All);
                return 1;
            }

            // (Not to and fro on a line between two steps.)
            if (Math.Abs(x - square.X - Side / 2) <= Step * 3 / 4)
                toX = square.X;
            if (Math.Abs(y - square.Y - Side / 2) <= Step * 3 / 4)
                toY = square.Y;
            int byX = toX - square.X, byY = toY - square.Y;
            if (byX == 0 && byY == 0)
                return 0;
            square.X = toX;
            square.Y = toY;
            if (Math.Abs(byX) >= Side || Math.Abs(byY) >= Side)
            {
                square.Due.Clear();
                square.Due.Add(square.All);
                return 1;
            }

            if (byX != 0)
                square.Due.Insert(0, new Cells(byX > 0 ? toX + Side - byX : toX, toY, Math.Abs(byX), Side));
            if (byY != 0)
                square.Due.Insert(0, new Cells(toX, byY > 0 ? toY + Side - byY : toY, Side, Math.Abs(byY)));
            return (byX != 0 ? 1 : 0) + (byY != 0 ? 1 : 0);
        }

        // Something has changed between these places (metres in the level frame).
        private static void Due(Box where)
        {
            Changed.Add(where);
            foreach (Square square in All)
            {
                if (!square.Any)
                    continue;
                int x = (int)Math.Floor(where.X0 / square.Cell) - 1, y = (int)Math.Floor(where.Y0 / square.Cell) - 1;
                Cells cells = new Cells(x, y, (int)Math.Ceiling(where.X1 / square.Cell) + 1 - x, (int)Math.Ceiling(where.Y1 / square.Cell) + 1 - y).In(square.All);
                if (cells.None)
                    continue;
                // (One that lies mostly over another is drawn with it.)
                for (int n = 0; n < square.Due.Count; n++)
                {
                    Cells both = square.Due[n].With(cells);
                    if (both.Wide * both.Tall > square.Due[n].Wide * square.Due[n].Tall + cells.Wide * cells.Tall)
                        continue;
                    cells = both;
                    square.Due.RemoveAt(n);
                    n = -1;
                }

                square.Due.Add(cells);
            }
        }

        // ---- drawing --------------------------------------------------------------------------------------------------------

        private static void Begin()
        {
            DeviceContext c = _context;
            SendRows(c);
            c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            c.Rasterizer.State = _raster;
            c.VertexShader.SetConstantBuffer(0, _numbers);
        }

        // One stretch of a square, cut where the paper wraps round.
        private static int Lies(int level, Square square, Cells due)
        {
            if (due.None)
                return 0;
            int work = 0;
            for (int sheetY = Down(due.Y); sheetY <= Down(due.Y + due.Tall - 1); sheetY += Side)
                for (int sheetX = Down(due.X); sheetX <= Down(due.X + due.Wide - 1); sheetX += Side)
                    work += Sheet(level, square, due.In(new Cells(sheetX, sheetY, Side, Side)), sheetX, sheetY);
            return work;
        }

        private static int Down(int cell) => cell >= 0 ? cell / Side * Side : -((-cell + Side - 1) / Side * Side);

        private static int Sheet(int level, Square square, Cells part, int sheetX, int sheetY)
        {
            DeviceContext c = _context;
            var numbers = new Paper { At = new Vector4(sheetX, sheetY, square.Cell, Side) };
            for (int n = 0; n < 8; n++)
                numbers.Own[n] = OwnSnow[n];
            c.UpdateSubresource(ref numbers, _numbers);
            c.OutputMerger.SetRenderTargets(_depthInto, _highInto[level], _markInto[level]);
            c.Rasterizer.SetViewport(0, 0, Side, Side);
            c.Rasterizer.SetScissorRectangle(part.X - sheetX, part.Y - sheetY, part.X - sheetX + part.Wide, part.Y - sheetY + part.Tall);

            c.InputAssembler.InputLayout = null;
            c.OutputMerger.SetDepthStencilState(_any);
            c.VertexShader.Set(_vsAll);
            c.PixelShader.Set(_psNone);
            c.Draw(3, 0);

            c.ClearDepthStencilView(_depthInto, DepthStencilClearFlags.Depth, 1f, 0);
            c.InputAssembler.InputLayout = _layout;
            c.OutputMerger.SetDepthStencilState(_highest);
            c.VertexShader.Set(_vsPiece);
            c.PixelShader.Set(_psPiece);
            c.InputAssembler.SetVertexBuffers(1, new VertexBufferBinding(_rows, 48, 0));
            float x0 = part.X * square.Cell, y0 = part.Y * square.Cell, x1 = x0 + part.Wide * square.Cell, y1 = y0 + part.Tall * square.Cell;
            int work = 0;
            foreach (Piece piece in Kept.Values)
            {
                if (piece.Box.X0 > x1 || piece.Box.X1 < x0 || piece.Box.Y0 > y1 || piece.Box.Y1 < y0 || piece.Corners == null)
                    continue;
                c.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(piece.Corners, 16, 0));
                c.InputAssembler.SetIndexBuffer(piece.Order, piece.Wide ? Format.R32_UInt : Format.R16_UInt, 0);
                c.DrawIndexedInstanced(piece.Count, 1, 0, 0, piece.Row);
                work += piece.Count;
            }

            return work + 1;
        }

        // ---- what it is made of ---------------------------------------------------------------------------------------------

        private static string Text => ShaderText.Get("SnowBed.hlsl", "#define BED_ASK 1");
        internal static readonly string[][] Parts = { new[] { "VSPiece", "vs_5_0" }, new[] { "PSPiece", "ps_5_0" }, new[] { "VSAll", "vs_5_0" }, new[] { "PSNone", "ps_5_0" }, new[] { "CSAsk", "cs_5_0" } };
        internal static void Shaders(List<string[]> into) { foreach (string[] part in Parts) into.Add(new[] { Text, part[0], part[1] }); }

        private static Device _device;
        private static DeviceContext _context;
        private static Task<byte[][]> _making;
        private static Texture2D _highPaper, _markPaper, _depthPaper;
        private static readonly RenderTargetView[] _highInto = new RenderTargetView[Levels], _markInto = new RenderTargetView[Levels];
        private static DepthStencilView _depthInto;
        private static Buffer _numbers, _rows;
        private static int _rowsFit;
        private static VertexShader _vsPiece, _vsAll;
        private static PixelShader _psPiece, _psNone;
        private static ComputeShader _csAsk;
        private static InputLayout _layout;
        private static RasterizerState _raster;
        private static DepthStencilState _any, _highest;
        private static SamplerState _round;

        /// <summary>The sampler the squares are read with: between cells, wrapping round.</summary>
        internal static SamplerState Round => _round;

        private static bool Make(Device device)
        {
            if (_context != null && ReferenceEquals(device, _device))
                return true;
            if (_device != null && !ReferenceEquals(device, _device))
                Rest();
            if (_making == null)
                _making = Task.Run(() =>
                {
                    var built = new byte[Parts.Length][];
                    for (int n = 0; n < built.Length; n++)
                        using (ShaderBin.Built one = ShaderBin.Compile(Text, Parts[n][0], Parts[n][1]))
                            built[n] = one.Bytecode.Data;
                    return built;
                });
            if (!_making.IsCompleted)
                return false;
            byte[][] code = _making.GetAwaiter().GetResult();
            _device = device;
            _vsPiece = new VertexShader(device, code[0]);
            _psPiece = new PixelShader(device, code[1]);
            _vsAll = new VertexShader(device, code[2]);
            _psNone = new PixelShader(device, code[3]);
            _csAsk = new ComputeShader(device, code[4]);
            _layout = new InputLayout(device, code[0], new[]
            {
                new InputElement("POSITION", 0, Format.R32G32B32_Float, 0, 0), new InputElement("MATERIAL", 0, Format.R8G8B8A8_UInt, 12, 0),
                new InputElement("EAST", 0, Format.R32G32B32A32_Float, 0, 1, InputClassification.PerInstanceData, 1), new InputElement("NORTH", 0, Format.R32G32B32A32_Float, 16, 1, InputClassification.PerInstanceData, 1),
                new InputElement("UP", 0, Format.R32G32B32A32_Float, 32, 1, InputClassification.PerInstanceData, 1),
            });
            var solid = RasterizerStateDescription.Default();
            solid.CullMode = CullMode.None;
            solid.IsScissorEnabled = true;
            solid.IsDepthClipEnabled = false;
            _raster = new RasterizerState(device, solid);
            _any = new DepthStencilState(device, new DepthStencilStateDescription { IsDepthEnabled = false, DepthComparison = Comparison.Always });
            _highest = new DepthStencilState(device, new DepthStencilStateDescription { IsDepthEnabled = true, DepthWriteMask = DepthWriteMask.All, DepthComparison = Comparison.Less });
            _round = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagLinearMipPoint, AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap, AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue });
            _numbers = GpuMemory.Made(new Buffer(device, sizeof(Paper), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0), "SnowBed.numbers");
            Texture2D Picture(Format format, BindFlags use, int many, string name) => GpuMemory.Made(new Texture2D(device, new Texture2DDescription
            {
                Width = Side, Height = Side, ArraySize = many, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = use,
            }), name);
            _highPaper = Picture(Format.R32_Float, BindFlags.RenderTarget | BindFlags.ShaderResource, Levels, "SnowBed.heights");
            _markPaper = Picture(Format.R8G8_UNorm, BindFlags.RenderTarget | BindFlags.ShaderResource, Levels, "SnowBed.marks");
            _depthPaper = Picture(Format.D32_Float, BindFlags.DepthStencil, 1, "SnowBed.depth");
            _depthInto = new DepthStencilView(device, _depthPaper);
            for (int l = 0; l < Levels; l++)
            {
                RenderTargetViewDescription Slice(Format format) => new RenderTargetViewDescription { Format = format, Dimension = RenderTargetViewDimension.Texture2DArray, Texture2DArray = new RenderTargetViewDescription.Texture2DArrayResource { FirstArraySlice = l, ArraySize = 1 } };
                _highInto[l] = new RenderTargetView(device, _highPaper, Slice(Format.R32_Float));
                _markInto[l] = new RenderTargetView(device, _markPaper, Slice(Format.R8G8_UNorm));
                All[l] = new Square { Cell = Finest * (1 << l) };
            }

            High = new ShaderResourceView(device, _highPaper);
            Mark = new ShaderResourceView(device, _markPaper);
            _context = new DeviceContext(device);
            return true;
        }

        /// <summary>Lets go of everything: when the snow is switched off, and on unload.</summary>
        internal static void Rest()
        {
            if (_device == null && _making == null)
                return;
            Empty();
            RestPieces();
            RestTest();
            ShaderResourceView high = High, mark = Mark;
            Utilities.Dispose(ref high);
            Utilities.Dispose(ref mark);
            High = Mark = null;
            for (int l = 0; l < Levels; l++)
            {
                Utilities.Dispose(ref _highInto[l]);
                Utilities.Dispose(ref _markInto[l]);
                All[l] = null;
            }

            Utilities.Dispose(ref _depthInto);
            Utilities.Dispose(ref _highPaper);
            Utilities.Dispose(ref _markPaper);
            Utilities.Dispose(ref _depthPaper);
            Utilities.Dispose(ref _numbers);
            Utilities.Dispose(ref _rows);
            Utilities.Dispose(ref _vsPiece);
            Utilities.Dispose(ref _vsAll);
            Utilities.Dispose(ref _psPiece);
            Utilities.Dispose(ref _psNone);
            Utilities.Dispose(ref _csAsk);
            Utilities.Dispose(ref _layout);
            Utilities.Dispose(ref _raster);
            Utilities.Dispose(ref _any);
            Utilities.Dispose(ref _highest);
            Utilities.Dispose(ref _round);
            Utilities.Dispose(ref _context);
            _rowsFit = 0;
            _device = null;
            _making = null;
            Ready = false;
            Waiting = 0;
            Frame = default;
        }
    }
}
