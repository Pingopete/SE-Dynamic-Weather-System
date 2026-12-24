using System;
using System.Collections.Generic;
using System.Linq;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // Things that go through the snow, for pictures of the carving (tools\snow3d-draw-check.ps1 -What carve): the game's own rover, a ship of its own that comes down and slides, its man by its own walk; they are
    // carved by the undersides and the bars the plugin makes of them (SnowDeepCarveShapesCheck.Things.cs). Only the blade of the plough is made up: the game has none. Nothing here is used by the game.
    internal static unsafe partial class OverlayCheck
    {
        private struct Corner { public Vector4 At, Look; }

        private sealed class Shape
        {
            public readonly List<Vector3> Points = new List<Vector3>();     // three to a triangle, own metres: x to the right, y up, z behind
            public readonly List<Vector4> Looks = new List<Vector4>();
            public readonly List<Vector3[]> Boxes = new List<Vector3[]>();  // for shadows: middle, half
            public CarveSkin Skin;

            public void Face(Vector3 a, Vector3 b, Vector3 c, Vector4 look) { Points.Add(a); Points.Add(b); Points.Add(c); Looks.Add(look); Looks.Add(look); Looks.Add(look); }
            public void Four(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector4 look) { Face(a, b, c, look); Face(a, c, d, look); }

            // A line of places (across, up) pulled out along z.
            public Shape Pulled(Vector2[] line, float from, float to, Vector4 look, bool alongX = false)
            {
                Vector3 P(Vector2 v, float z) => alongX ? new Vector3(z, v.Y, v.X) : new Vector3(v.X, v.Y, z);
                for (int k = 0; k < line.Length; k++)
                {
                    Vector2 a = line[k], b = line[(k + 1) % line.Length];
                    Four(P(a, from), P(a, to), P(b, to), P(b, from), look);
                    if (k > 0 && k + 1 < line.Length)
                    {
                        Face(P(line[0], from), P(a, from), P(b, from), look);
                        Face(P(line[0], to), P(a, to), P(b, to), look);
                    }
                }

                return this;
            }

            public Shape Made(Device device, List<IDisposable> held)
            {
                Skin = new CarveSkin { Many = Points.Count, Low = new Vector3(1e9f), High = new Vector3(-1e9f) };
                foreach (Vector3 p in Points)
                {
                    Skin.Low = Vector3.Min(Skin.Low, p);
                    Skin.High = Vector3.Max(Skin.High, p);
                }

                Skin.Vertices = Buffer.Create(device, BindFlags.VertexBuffer, Points.ToArray());
                Skin.Indices = Buffer.Create(device, BindFlags.IndexBuffer, Enumerable.Range(0, Points.Count).ToArray());
                held.Add(Skin.Vertices);
                held.Add(Skin.Indices);
                return this;
            }
        }

        private sealed class Moving
        {
            private static readonly Vector4 Yellow = new Vector4(0.72f, 0.50f, 0.16f, 0.35f), Grey = new Vector4(0.40f, 0.42f, 0.45f, 0.4f), Dark = new Vector4(0.12f, 0.12f, 0.13f, 0.2f), Glass = new Vector4(0.24f, 0.31f, 0.38f, 0.5f), Orange = new Vector4(0.70f, 0.32f, 0.14f, 0.3f), Steel = new Vector4(0.52f, 0.53f, 0.55f, 0.45f);
            public Func<float, float, float> Ground;
            public readonly List<Corner> Corners = new List<Corner>();
            public readonly List<Matrix> Boxes = new List<Matrix>();
            private static string F(double v, string how) => v.ToString(how, System.Globalization.CultureInfo.InvariantCulture);
            private readonly Shape _rover, _blade, _ship;
            private readonly Shape[] _wheels;
            private readonly Matrix[] _seats;           // of the wheels, in the rover's metres
            private readonly SnowDeepCarveShapesCheck.Man _man;
            private readonly float _radius;
            private int _steps;
            private float _goneThen;

            // One of the game's own: its triangles, its underside, and for the shadows a box to each of a number of slices of it.
            private static Shape Real(SnowDeepCarveShapesCheck.Whole of, Device device, List<IDisposable> held, int slices, Vector4 armour)
            {
                var shape = new Shape();
                shape.Points.AddRange(of.Points);
                foreach (int made in of.Made)
                    for (int k = 0; k < 3; k++)
                        shape.Looks.Add(made == 0 ? armour : made == 2 ? Glass : made == 3 ? Dark : Grey);
                Vector3 low = new Vector3(1e9f), high = new Vector3(-1e9f);
                foreach (Vector3 p in of.Points) { low = Vector3.Min(low, p); high = Vector3.Max(high, p); }
                float wide = (high.Z - low.Z) / slices;
                for (int n = 0; n < slices; n++)
                {
                    // (Well inside it, or its own faces would lie in its shadow; a wheel is round, about its Y.)
                    var in_ = of.Points.Where(p => p.Z >= low.Z + n * wide && p.Z <= low.Z + (n + 1) * wide).ToArray();
                    if (in_.Length < 20)
                        continue;
                    float[] x = in_.Select(p => p.X).OrderBy(v => v).ToArray(), y = in_.Select(p => p.Y).OrderBy(v => v).ToArray();
                    int k = in_.Length / 20;
                    Vector3 l = new Vector3(x[k], y[k], low.Z + n * wide), h = new Vector3(x[x.Length - 1 - k], y[y.Length - 1 - k], low.Z + (n + 1) * wide);
                    shape.Boxes.Add(new[] { 0.5f * (l + h), 0.5f * (h - l) * (slices == 1 ? new Vector3(0.68f, 0.85f, 0.68f) : new Vector3(0.82f, 0.82f, 1f)) });
                }

                shape.Skin = new CarveSkin { Many = of.Under.Corners.Length, Low = of.Under.Low, High = of.Under.High, Vertices = Buffer.Create(device, BindFlags.VertexBuffer, of.Under.Points), Indices = Buffer.Create(device, BindFlags.IndexBuffer, of.Under.Corners) };
                held.Add(shape.Skin.Vertices);
                held.Add(shape.Skin.Indices);
                return shape;
            }

            public Moving(Device device, List<IDisposable> held, Action<string> say)
            {
                List<SnowDeepCarveShapesCheck.Whole> rover = SnowDeepCarveShapesCheck.Things(@"Respawn\RespawnRover");
                _rover = Real(rover[0], device, held, 8, Yellow);
                // (From the back on, left and right.)
                MatrixD body = MatrixD.Invert(rover[0].Place);
                var wheels = rover.Skip(1).Select(w => (w, (Matrix)(w.Place * body))).OrderByDescending(w => w.Item2.Translation.Z > 0f ? 1 : 0).ThenBy(w => w.Item2.Translation.X).ToArray();
                if (wheels.Length != 4)
                    throw new InvalidOperationException("the rover has " + wheels.Length + " wheels");
                _wheels = wheels.Select(w => Real(w.w, device, held, 1, Dark)).ToArray();
                _seats = wheels.Select(w => w.Item2).ToArray();
                // (The prefab was saved as it hung over on one side: here all four stand alike, upright.)
                float high = _seats.Average(w => w.Translation.Y), back = 0.5f * (_seats[0].Translation.Z + _seats[1].Translation.Z), front = 0.5f * (_seats[2].Translation.Z + _seats[3].Translation.Z);
                for (int k = 0; k < 4; k++)
                {
                    float side = Math.Sign(_seats[k].Up.X);
                    _seats[k] = new Matrix(0f, side, 0f, 0f, side, 0f, 0f, 0f, 0f, 0f, -1f, 0f, _seats[k].Translation.X, high, k < 2 ? back : front, 1f);
                }

                _radius = 0.5f * (_wheels[0].Skin.High.X - _wheels[0].Skin.Low.X);
                _blade = new Shape().Pulled(new[] { new Vector2(-0.30f, 0f), new Vector2(-0.08f, 0.10f), new Vector2(0.02f, 0.45f), new Vector2(-0.10f, 1.0f), new Vector2(0.0f, 1.0f), new Vector2(0.12f, 0.45f), new Vector2(0.0f, 0.02f) }, -2.1f, 2.1f, Steel, true);
                _blade.Boxes.Add(new[] { new Vector3(0f, 0.5f, 0f), new Vector3(2.05f, 0.46f, 0.02f) });
                _blade.Made(device, held);
                SnowDeepCarveShapesCheck.Whole ship = SnowDeepCarveShapesCheck.Things(@"LegacyContent\Fighter")[0];
                _ship = Real(ship, device, held, 12, Steel);
                _man = new SnowDeepCarveShapesCheck.Man();
                say("the game's rover (" + rover[0].Blocks + " blocks, " + rover[0].Made.Count + " triangles, its underside " + rover[0].Under.Corners.Length / 3 + "; wheels of " + F(_radius, "0.00") + " m, underside " + rover[1].Under.Corners.Length / 3 + ", at " + string.Join(", ", _seats.Select(w => F(w.Translation.X, "0.00") + " " + F(w.Translation.Y, "0.00") + " " + F(w.Translation.Z, "0.00"))) + "), its ship (Fighter, " + ship.Blocks + " blocks, " + ship.Made.Count + " triangles, underside "
                    + ship.Under.Corners.Length / 3 + ", " + F(_ship.Skin.High.X - _ship.Skin.Low.X, "0.0") + " x " + F(_ship.Skin.High.Y - _ship.Skin.Low.Y, "0.0") + " x " + F(_ship.Skin.High.Z - _ship.Skin.Low.Z, "0.0") + " m), its man (" + _man.Bars.Length + " bars, " + _man.Glass.Length + " triangles, walks " + F(_man.Pace, "0.00") + " m/s)");
            }

            private SnowFrame _frame;
            private CarveSet _set;
            private bool _draws;

            /// <summary>Begins a look. `draws`: their corners are wanted too.</summary>
            public CarveSet Begin(SnowFrame frame, bool draws)
            {
                _frame = frame;
                _draws = draws;
                _set = SnowDeepCarve.Empty();
                if (draws)
                {
                    Corners.Clear();
                    Boxes.Clear();
                }

                return _set;
            }

            private void Put(Shape shape, long id, long whose, float leaves, Vector3 at, Vector3 ahead, Vector3 up)
            {
                ahead = Vector3.Normalize(ahead);
                Vector3 across = Vector3.Normalize(Vector3.Cross(ahead, up)), above = Vector3.Cross(across, ahead);
                Put(shape, id, whose, leaves, new Matrix(across.X, across.Y, across.Z, 0f, above.X, above.Y, above.Z, 0f, -ahead.X, -ahead.Y, -ahead.Z, 0f, at.X, at.Y, at.Z, 1f));
            }

            private Vector3 World(Vector3 v) => _frame.East * v.X + _frame.North * v.Y + _frame.Up * v.Z;

            // `into`: from its own metres to the scene's.
            private void Put(Shape shape, long id, long whose, float leaves, in Matrix into)
            {
                Matrix scene = into;
                _set.Things[_set.Many++] = new CarveThing { Id = id, Whose = whose, Skin = shape.Skin, Leaves = leaves, At = MatrixD.CreateWorld(_frame.Out(scene.Translation), World(scene.Forward), World(scene.Up)) };
                if (!_draws)
                    return;
                for (int n = 0; n < shape.Points.Count; n++)
                    Corners.Add(new Corner { At = new Vector4(Vector3.Transform(shape.Points[n], scene), 1f), Look = shape.Looks[n] });
                foreach (Vector3[] box in shape.Boxes)
                {
                    Vector3 m = Vector3.Transform(box[0], scene), x = scene.Right * box[1].X, y = scene.Up * box[1].Y, z = scene.Backward * box[1].Z;
                    Boxes.Add(new Matrix(m.X, m.Y, m.Z, 0f, x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f));
                }
            }

            /// <summary>The rover on its wheels; `rolled`: metres it has gone.</summary>
            public void Rover(long id, Vector2 at, Vector2 way, float rolled)
            {
                way = Vector2.Normalize(way);
                var side = new Vector2(way.Y, -way.X);
                var stands = new Vector3[4];
                for (int k = 0; k < 4; k++)
                {
                    Vector2 p = at + side * _seats[k].Translation.X - way * _seats[k].Translation.Z;
                    // (Round as it is it stands on the highest under it.)
                    float g = -1e9f;
                    for (int j = -3; j <= 3; j++)
                        g = Math.Max(g, Ground(p.X + way.X * 0.1f * j, p.Y + way.Y * 0.1f * j) - _radius + (float)Math.Sqrt(_radius * _radius - 0.01f * j * j));
                    stands[k] = new Vector3(p, g + _radius);
                }

                Vector3 rear = 0.5f * (stands[0] + stands[1]), front = 0.5f * (stands[2] + stands[3]), left = 0.5f * (stands[0] + stands[2]), right = 0.5f * (stands[1] + stands[3]), ahead = Vector3.Normalize(front - rear), up = Vector3.Normalize(Vector3.Cross(right - left, ahead)), across = Vector3.Cross(ahead, up);
                Vector3 mean = 0.25f * (_seats[0].Translation + _seats[1].Translation + _seats[2].Translation + _seats[3].Translation), root = 0.5f * (front + rear) - across * mean.X - up * mean.Y + ahead * mean.Z;
                var body = new Matrix(across.X, across.Y, across.Z, 0f, up.X, up.Y, up.Z, 0f, -ahead.X, -ahead.Y, -ahead.Z, 0f, root.X, root.Y, root.Z, 1f);
                Put(_rover, id, id, 0.04f, body);
                for (int k = 0; k < 4; k++)
                {
                    // (Its axle goes across: it is turned about that, the top of it ahead.)
                    Matrix seat = _seats[k];
                    Vector3 hub = seat.Translation;
                    seat.Translation = Vector3.Zero;
                    seat *= Matrix.CreateRotationX(-(rolled / _radius) % MathHelper.TwoPi);
                    seat.Translation = hub;
                    Put(_wheels[k], id + 1 + k, id, 0.06f, seat * body);
                }
            }

            public void Plough(long id, Vector2 at, Vector2 way, float rolled, float slant)
            {
                Rover(id, at, way, rolled);
                way = Vector2.Normalize(way);
                float c = (float)Math.Cos(slant), s = (float)Math.Sin(slant);
                var faces = new Vector2(way.X * c - way.Y * s, way.X * s + way.Y * c);
                Vector2 p = at + way * (0.9f - _rover.Skin.Low.Z);
                float high = -1e9f;
                for (int k = -5; k <= 5; k++)
                    high = Math.Max(high, Ground(p.X + faces.Y * 0.4f * k, p.Y - faces.X * 0.4f * k));
                Put(_blade, id + 9, id, 0.04f, new Vector3(p, high + 0.04f), new Vector3(faces, 0f), Vector3.UnitZ);
            }

            /// <summary>`at`: where the lowest of it is.</summary>
            public void Ship(long id, Vector3 at, Vector3 ahead, Vector3 up) => Put(_ship, id, id, 0.04f, at - Vector3.Normalize(up) * _ship.Skin.Low.Y, ahead, up);

            /// <summary>The man walks along a way by the game's own walk, `gone` metres; gives where a foot has just been set down.</summary>
            public void Walker(long id, Func<float, Vector2> along, float gone, List<Vector3[]> prints)
            {
                Vector2 at = along(gone), way = Vector2.Normalize(along(gone + 0.1f) - at);
                float ground = 0f;
                for (int k = -2; k <= 2; k++)
                    ground += 0.2f * Ground(at.X + 0.15f * k * way.X, at.Y + 0.15f * k * way.Y);
                if (gone < _goneThen || gone > _goneThen + 1f)
                {
                    _man.Begin();
                    _goneThen = gone - 1f / 60f;
                }

                float went = gone - _goneThen;
                _goneThen = gone;
                _man.Go(gone, _draws);
                MatrixD own = MatrixD.CreateWorld(_frame.Out(new Vector3(at, ground)), World(new Vector3(way, 0f)), World(Vector3.UnitZ));
                var scene = new Matrix(way.Y, -way.X, 0f, 0f, 0f, 0f, 1f, 0f, -way.X, -way.Y, 0f, 0f, at.X, at.Y, ground, 1f);
                int first = _set.BonesMany;
                foreach (CarveBone bar in _man.Bars)
                    _set.Bones[_set.BonesMany++] = bar;
                _set.Things[_set.Many++] = new CarveThing { Id = id, Whose = id, First = first, Many = _set.BonesMany - first, Leaves = 0.10f, Wades = true, At = own };
                for (int side = 0; side < 2; side++)
                    if (_man.Stepped(side, new MatrixD(scene), went * 60f, 1f / 60f, out Vector3D foot))
                    {
                        SnowDeepPrints.Kept sole = SnowDeepPrints.Sole(foot, new Vector3(way, 0f), 1f);
                        prints?.Add(new[] { new Vector3((float)sole.At.X, (float)sole.At.Y, ++_steps), new Vector3(way, 0f) });
                    }

                if (!_draws)
                    return;
                for (int n = 0; n < _man.Corners.Length; n++)
                    Corners.Add(new Corner { At = new Vector4(Vector3.Transform(_man.Points[_man.Corners[n]], scene), 1f), Look = _man.Glass[n / 3] ? Glass : Orange });
                foreach (CarveBone bar in _man.Bars)
                    Shade(Vector3.Transform(bar.A, scene), Vector3.Transform(bar.B, scene), bar.Radius);
            }

            // (A box for the shadow of a bar.)
            private void Shade(Vector3 a, Vector3 b, float r)
            {
                Vector3 up = b - a, u = Vector3.Normalize(up.LengthSquared() > 1e-8f ? up : Vector3.UnitZ), v = Vector3.Normalize(Vector3.Cross(u, Math.Abs(u.X) > 0.8f ? Vector3.UnitY : Vector3.UnitX)), w = Vector3.Cross(u, v);
                Vector3 mid = 0.5f * (a + b), h = u * (0.5f * up.Length() + 0.8f * r);
                Boxes.Add(new Matrix(mid.X, mid.Y, mid.Z, 0f, 0.62f * r * v.X, 0.62f * r * v.Y, 0.62f * r * v.Z, 0f, 0.62f * r * w.X, 0.62f * r * w.Y, 0.62f * r * w.Z, 0f, h.X, h.Y, h.Z, 0f));
            }
        }
    }
}
