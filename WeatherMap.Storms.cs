using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    internal sealed partial class WeatherMap
    {
        private CellField _takeField;
        private CellSet _takeSet;
        private CellRule _takeRule;
        private float _takeSize, _takeLife;
        private uint _takeSeed;
        private static readonly float[] TakeReach = { 1e-3f, 1e-3f, 1e6f };

        // The storms' work on the air: the large cells of this moment, over the whole planet and by the cells' own rule, and what each of them does to the air it stands in (AirModel.StormsTook). It is a part of the
        // step, and so is done after every one, before the state is copied or told: a weather taken up again has it in its state. It asks for nothing of what is shown, since the model may be one that is only on its way (WeatherMap.Turn.cs).
        private void StormsTake(AirModel air)
        {
            long began = Stopwatch.GetTimestamp();
            if (_takeField == null)
            {
                _takeField = new CellField();
                _takeSet = new CellSet(small: true);
            }

            // (The winds and the rising air everywhere, since they say where the cells are; the rest only at the few thousand places where a cell reads it.)
            float lowGround = LowGroundNow, depth = air.Depth;
            _takeField.Begin(air.Rises, air.CloudE, air.CloudN, lowGround, depth, air.Clock);
            air.StormMark(4, began);
            double told = 0.0;
            _takeSet.Asks = (cells, count) =>
            {
                long from = Stopwatch.GetTimestamp();
                int[] only = _takeField.Asked(cells, count, CellRule.RainsAt);
                TellCells(_takeField.Raw, air, only);
                _takeField.Told();
                told = (Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency;
            };

            // (As CloudCells.Step has them.)
            Resolved use = Resolved.Now;
            float size = MathHelper.Clamp(use.WxCellSize, 0.25f, 4f), life = MathHelper.Clamp(use.WxCellLife, 0.1f, 10f);
            uint seed = (uint)(_seed ^ (_seed >> 32));
            if (_takeRule == null || _takeRule.Radius != lowGround || _takeRule.Depth != depth || _takeSeed != seed || _takeSize != size || _takeLife != life)
            {
                _takeRule = new CellRule(lowGround, depth, seed, size, life);
                _takeSeed = seed;
                _takeSize = size;
                _takeLife = life;
            }

            if (_takeRule.Rains != air.By.Rain || _takeRule.Breaks != air.By.Breaks)
                _takeRule = _takeRule.Raining(air.By.Rain, air.By.Breaks);
            long since = Stopwatch.GetTimestamp();
            _takeRule.FindStorms(_takeField, _takeSet, TakeReach);
            _takeSet.Asks = null;       // (it holds on to this model, and what keeps the weather of a picture's run (the tools) can put no such thing in a file)
            since = air.StormMark(6, since);
            air.StormMs[6] -= told; air.StormMs[5] += told;
            air.StormsTook(_takeSet);
            air.StormMark(7, since);
            air.Took += (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
            air.Taken++;
        }
    }
}
