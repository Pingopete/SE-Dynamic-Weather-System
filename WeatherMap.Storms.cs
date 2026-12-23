using System;
using System.Diagnostics;
using VRageMath;

namespace WeatherSurfaces
{
    internal sealed partial class WeatherMap
    {
        /// <summary>Whether what is shown is the new weather, or the one from before it. What is made from the conditions alone goes by this: how a cell stands, how high a full sky reaches, what is said of them.</summary>
        internal static volatile bool ShowsNew;

        private Conditions _takeTold;
        private CellField _takeField;
        private CellSet _takeSet;
        private CellRule _takeRule;
        private float _takeSize, _takeLife;
        private uint _takeSeed;
        private static readonly float[] TakeReach = { 1e-3f, 1e-3f, 1e6f };

        // The storms' work on the air (the new weather's): the large cells of this moment, over the whole planet and by the cells' own rule, and what each of them does to the air it stands in (AirModel.StormsTook). It is a part of the
        // step, and so is done after every one, before the state is copied or told: a weather taken up again has it in its state. It asks for nothing of what is shown, since the model may be one that is only on its way (WeatherMap.Turn.cs).
        private void StormsTake(AirModel air)
        {
            if (!air.By.New)
                return;
            long began = Stopwatch.GetTimestamp();
            if (_takeTold == null)
            {
                _takeTold = Conditions.Own();
                _takeField = new CellField();
                _takeSet = new CellSet();
            }

            TellNew(_takeTold, air, air.Clock);
            _takeTold.Finish();
            var view = new ConditionsView(_takeTold, _takeTold, 0f, air.Clock, 0.0);       // (never given out, so nothing is given back)

            // (As CloudCells.Step has them.)
            Resolved use = Resolved.Now;
            float size = MathHelper.Clamp(use.WxCellSize, 0.25f, 4f), life = MathHelper.Clamp(use.WxCellLife, 0.1f, 10f);
            uint seed = (uint)(view.Seed ^ (view.Seed >> 32));
            if (_takeRule == null || _takeRule.Radius != view.LowGround || _takeRule.Depth != view.Depth || _takeSeed != seed || _takeSize != size || _takeLife != life)
            {
                _takeRule = new CellRule(view.LowGround, view.Depth, seed, size, life).As(true);
                _takeSeed = seed;
                _takeSize = size;
                _takeLife = life;
            }

            if (_takeRule.Rains != air.By.Rain || _takeRule.Breaks != air.By.Breaks)
                _takeRule = _takeRule.Raining(air.By.Rain, air.By.Breaks);
            _takeField.Make(view, air.Clock);
            _takeRule.Find(_takeField, Vector3.Up, TakeReach, _takeSet);
            air.StormsTook(_takeSet);
            air.Took += (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency;
            air.Taken++;
        }
    }
}
