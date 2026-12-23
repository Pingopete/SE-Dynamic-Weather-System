using System;
using System.Threading.Tasks;
using VRageMath;

namespace WeatherSurfaces
{
    // The same field for the storms' own work on the air (WeatherMap.StormsTake), which is done after every step and asks for little: the winds and the rising air of the whole planet, which say where the large cells are,
    // and then what those cells stand in, at the nine places round each that a reading takes. What is read is the same number for number as from a field made with Make; it is a twentieth of the work, and of the memory.
    internal sealed unsafe partial class CellField
    {
        private bool _storms;
        private float[] _rise, _airs;                   // the rising air; the wind as a way in the world, three numbers a place
        private int[] _slot, _rawSlot;                  // for each place where in _some and in Raw it is, or -1
        private int[] _places = new int[8192];          // the places that are read, in the order they were asked for
        private int _many, _rawMany, _span;
        private float _north;
        private Condition[] _some = new Condition[8192];

        /// <summary>The conditions as the model tells them, of the places that Asked names: before they are held to their ranges and evened out towards the poles.</summary>
        public Condition[] Raw = new Condition[8192];

        public void Begin(float[] rises, float[] windE, float[] windN, float lowGround, float depth, double clock)
        {
            Clock = clock;
            LowGround = lowGround;
            Depth = depth;
            _storms = true;
            if (_rise == null)
            {
                _rise = new float[W * H];
                _airs = new float[W * H * 3];
                _slot = new int[W * H];
                _rawSlot = new int[W * H];
            }

            _north = (float)(Math.PI * lowGround / H);
            _span = Math.Max(1, Math.Min(H / 8, (int)Math.Round(0.75f * Depth / _north)));
            SizeWinds(_north, out int medium);
            int bands = H / _stormScale, parts = CellRule.Threads;
            Parallel.For(0, parts, part =>
            {
                float* spare = stackalloc float[W * 3];
                for (int band = bands * part / parts; band < bands * (part + 1) / parts; band++)
                {
                    for (int y = band * _stormScale; y < (band + 1) * _stormScale; y++)
                        fixed (float* up = &rises[y * W], east = &windE[y * W], north = &windN[y * W], rise = &_rise[y * W], airs = &_airs[y * W * 3])
                            Conditions.WindRow(y, up, east, north, rise, airs, spare);
                    LargeWinds(_airs, 3, medium, band);
                }
            });
        }

        /// <summary>Which places the cells older than `age` will read, and which of the model's own those come of: for each place of the map where its conditions belong in Raw, or -1.</summary>
        public int[] Asked(Cell[] cells, int count, float age)
        {
            for (int n = 0; n < W * H; n++)
                _slot[n] = _rawSlot[n] = -1;
            _many = _rawMany = 0;
            int* rows = stackalloc int[3], columns = stackalloc int[3];
            for (int n = 0; n < count; n++)
            {
                if (cells[n].Age <= age)
                    continue;
                Conditions.Spot at = Conditions.Find(cells[n].Way);
                rows[0] = at.Y0; rows[1] = at.Y1; rows[2] = at.Y2;
                columns[0] = at.X0; columns[1] = at.X1; columns[2] = at.X2;
                for (int j = 0; j < 3; j++)
                    for (int i = 0; i < 3; i++)
                    {
                        int place = rows[j] + columns[i];
                        if (_slot[place] >= 0)
                            continue;
                        if (_many == _places.Length)
                        {
                            Array.Resize(ref _places, 2 * _many);
                            Array.Resize(ref _some, 2 * _many);
                        }

                        _places[_many] = place;
                        _slot[place] = _many++;
                        int reach = Conditions.EvenedOver(rows[j] / W), from = reach < 0 ? 0 : columns[i] - reach, to = reach < 0 ? W - 1 : columns[i] + reach;
                        for (int x = from; x <= to; x++)
                        {
                            int raw = rows[j] + (x & (W - 1));
                            if (_rawSlot[raw] < 0)
                                _rawSlot[raw] = _rawMany++;
                        }
                    }
            }

            if (_rawMany > Raw.Length)
                Raw = new Condition[_rawMany + _rawMany / 2];
            return _rawSlot;
        }

        /// <summary>The model has told Raw: what the cells read is made of it.</summary>
        public void Told()
        {
            Conditions.Hold(Raw, _rawMany);
            int parts = CellRule.Threads;
            Parallel.For(0, parts, part =>
            {
                for (int n = (int)((long)_many * part / parts); n < (int)((long)_many * (part + 1) / parts); n++)
                {
                    int place = _places[n];
                    Conditions.EvenOne(Raw, _rawSlot, place, out _some[n]);
                    _some[n].Rising = _rise[place];
                }
            });
        }

        private Condition SomeAt(ref Conditions.Spot at)
        {
            Condition here = default(Condition);
            float* sum = (float*)&here;
            fixed (Condition* some = _some)
                for (int j = 0; j < 3; j++)
                {
                    int row = j == 0 ? at.Y0 : j == 1 ? at.Y1 : at.Y2;
                    float down = j == 0 ? at.B0 : j == 1 ? at.B1 : at.B2, a = down * at.A0, b = down * at.A1, c = down * at.A2;
                    float* p = (float*)(some + _slot[row + at.X0]), q = (float*)(some + _slot[row + at.X1]), r = (float*)(some + _slot[row + at.X2]);
                    for (int n = 0; n < Condition.Numbers; n++)
                        sum[n] += p[n] * a + q[n] * b + r[n] * c;
                }

            return here;
        }

        /// <summary>How fast rising air gets stronger to the east and to the north of a place, a metre, against how strong it is.</summary>
        public void Pull(Vector3 way, out float pullEast, out float pullNorth)
        {
            Conditions.Spot at = Conditions.Find(way);
            float east = 0f, north = 0f;
            fixed (float* v = _all, rise = _rise)
                for (int j = 0; j < 3; j++)
                {
                    int row = j == 0 ? at.Y0 : j == 1 ? at.Y1 : at.Y2;
                    float down = j == 0 ? at.B0 : j == 1 ? at.B1 : at.B2, a = down * at.A0, b = down * at.A1, c = down * at.A2;
                    if (_storms)
                    {
                        // (As MakeRow works them out for every place.)
                        int y = row / W, up = Math.Max(y - _span, 0), low = Math.Min(y + _span, H - 1);
                        double lat = (0.5 - (y + 0.5) / H) * Math.PI;
                        float wide = (float)(2.0 * Math.PI * LowGround / W * Math.Max(Math.Cos(lat), 0.02)), high = Math.Max(low - up, 1) * _north;
                        int across = Math.Max(1, Math.Min(W / 8, (int)Math.Round(_span * _north / wide)));
                        float* e = stackalloc float[3], n = stackalloc float[3];
                        for (int i = 0; i < 3; i++)
                        {
                            int x = i == 0 ? at.X0 : i == 1 ? at.X1 : at.X2;
                            float here = Math.Max(rise[x + y * W], CellRule.Still) + 0.3f;
                            e[i] = (rise[((x + across) & (W - 1)) + y * W] - rise[((x + W - across) & (W - 1)) + y * W]) / (2f * across * wide) / here;
                            n[i] = (rise[x + up * W] - rise[x + low * W]) / high / here;
                        }

                        east += e[0] * a + e[1] * b + e[2] * c;
                        north += n[0] * a + n[1] * b + n[2] * c;
                        continue;
                    }

                    float* p = v + (row + at.X0) * Each + Condition.Numbers, q = v + (row + at.X1) * Each + Condition.Numbers, r = v + (row + at.X2) * Each + Condition.Numbers;
                    east += p[0] * a + q[0] * b + r[0] * c;
                    north += p[1] * a + q[1] * b + r[1] * c;
                }

            pullEast = east;
            pullNorth = north;
        }
    }
}
