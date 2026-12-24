using System;
using SharpDX.Direct3D11;
using SharpDX.Mathematics.Interop;
using MathHelper = VRageMath.MathHelper;
using Vector2 = VRageMath.Vector2;
using Vector3 = VRageMath.Vector3;
using Vector4 = VRageMath.Vector4;

namespace WeatherSurfaces
{
    // The drawing of the maps in small pieces over several frames (MapWork plans them). A square is drawn off to the side, all of it for one place, one moment and one list of domes, and
    // brought over with its sheets when the last piece is there: nothing half drawn is ever read.
    internal static unsafe partial class CloudMaps
    {
        // What a square is drawn with, held from its first piece to its last.
        private struct Job
        {
            public Square At;           // where it is, and (Drawn) the moment of the weather's clock that it is drawn for
            public float Since, Above, Outward, Near;
            public Vector4 Eye;
            public Vector2 Fade;
            public long Of;             // the list of domes
        }

        // What the sheets of a square go by besides the weather and its moment.
        private struct SheetLook
        {
            public long Even;
            public float Trail, Lift;
            public Vector4 High, Anvil, Soft, Kinds;      // Kinds: how far undersides can hang down, and the types of noise of cirrus and anvils

            public bool Same(in SheetLook o) => Even == o.Even && Trail == o.Trail && Lift == o.Lift && High == o.High && Anvil == o.Anvil && Soft == o.Soft && Kinds == o.Kinds;
        }

        private static readonly MapWork _work = new MapWork();
        private static readonly Job[] Shown = new Job[Levels];
        private static readonly SheetLook[] SheetsDrawn = new SheetLook[Levels];
        private static readonly int[] Needs = new int[Levels];
        private static readonly double[] Off = new double[Levels];
        private static readonly string[] RimLabels = { "rims L0", "rims L1", "rims L2", "rims L3", "rims L4" };
        private static Job _job;
        private static Vector3 _lastFoot;
        private static double _usual;       // how far the weather's clock goes in a frame, evened
        private static int _sinceWhole, _still, _idle, _droppedBefore;
        private static float _spent;        // what this frame's pieces should have cost in domes, milliseconds

        private static float TopOf(int level, float since, float big, float depth, float outward) =>
            Math.Max((_shown.Tops[level] + _shown.TopsGrow[level] * since) * 1.04f + outward + 40f * big, 0.12f * depth);

        private static SheetLook Looks(float groundLift, float trail) =>
            new SheetLook { Even = _evenOf, Trail = trail, Lift = groundLift, High = Nest[45], Anvil = Nest[46], Soft = Nest[47], Kinds = Nest[NestNumbers - 1] };

        // Whether the clock or the camera has gone so far since the last frame that what there is stands for something else: then all the squares are drawn at once, and not one after another. Not again and
        // again: where every frame is such a jump the squares follow as fast as their pieces do. (A fast clock is no jump: it goes so far in every frame.)
        private static bool Leaps(ConditionsView view, Vector3 foot, float half)
        {
            double dt = view.Clock - _clock;
            float radius = view.LowGround;
            bool clock = dt < -1.0 || dt > Math.Max(10.0, 4.0 * _usual);
            bool place = Squares[0].Good && (Squares[0].Middle - foot).Length() * radius > half && (foot - _lastFoot).Length() * radius > 0.25f * half;
            bool leaps = (clock || place) && _sinceWhole >= 30;
            if (clock || dt < 0)
                _usual = Math.Max(dt, 0.0);
            else if (dt > 0)
                _usual = _usual > 0 ? _usual + 0.25 * (dt - _usual) : dt;
            // (The clock stands still for a frame now and then while it runs.)
            _still = dt == 0 ? Math.Min(_still + 1, 1000) : 0;
            return leaps;
        }

        // The half-drawn square of another size, for a small planet: one frame ahead of the change.
        private static void Stage(DeviceContext context, ConditionsView view, Vector3 foot, float half, float big, Vector2 fade, float since, ShaderResourceView ground, float groundLift, float trail)
        {
            _prepared = Squares[0];
            Place(ref _prepared, foot, half, view, true);
            _prepared.Drawn = _clock;
            _prepared.Top = TopOf(0, since, big, view.Depth, _outward);
            _preparedDepth = view.Depth;
            _preparedFade = fade;
            _preparedSince = since;
            _preparedAbove = _above;
            _preparedOutward = _outward;
            _preparedNear = _near;
            _preparedRate = view.Rate;
            _preparedOf = _shown.Number;
            Square visible = Squares[0];
            try
            {
                Squares[0] = _prepared;
                PutNest(context, view, big, _clock, _clock, fade, _outward);
                DrawWhole(context, view, 0, new Job { At = _prepared, Since = since, Above = _above, Eye = _mapEye, Fade = fade, Outward = _outward, Near = _near }, _fineWork, 0, groundLift, trail);
                GpuTime.Detail(context, "domes L0 resize");
                _resizeHalf = half;
                _nextLoad = Load.Fine;
            }
            finally
            {
                Squares[0] = visible;
            }
        }

        private static void Stamp(int level, in Job job, ConditionsView view)
        {
            DomesDrawn[level] = new DomeStamp
            {
                Grid = job.At, Interval = job.Of, Half = _half, Radius = view.LowGround, Depth = view.Depth, Outward = job.Outward, Near = job.Near, Hangs = _hangs, Since = job.Since, Fade = job.Fade, Above = job.Above,
            };
            Shown[level] = job;
        }

        private static void DrawWhole(DeviceContext context, ConditionsView view, int level, in Job job, Layers output, int first, float groundLift, float trail)
        {
            bool rim = NearRim(level, job.Outward, job.Near, view.Depth / CellRule.StockDepth) < WideRim(level, job.Outward);
            for (int half = 0; half < (level < FineSquares ? 2 : 1); half++)
            {
                if (rim)
                {
                    DrawPiece(context, view, level, job, new MapWork.Step { Kind = MapWork.Kind.Rim, Half = half, Right = Texels, First = true }, output, first, groundLift, trail);
                    DrawPiece(context, view, level, job, new MapWork.Step { Kind = MapWork.Kind.Lay, Half = half, Right = Texels, First = true }, output, first, groundLift, trail);
                }

                DrawPiece(context, view, level, job, new MapWork.Step { Kind = MapWork.Kind.Near, Half = half, Right = Texels, First = true }, output, first, groundLift, trail);
            }

            context.OutputMerger.SetRenderTargets((RenderTargetView)null);
        }

        // One piece of a square's domes. The viewport is the whole square's, SV_Position with it, whatever the piece: a square in pieces is the same to the bit as in one.
        private static void DrawPiece(DeviceContext context, ConditionsView view, int level, in Job job, in MapWork.Step step, Layers output, int first, float groundLift, float trail)
        {
            float big = view.Depth / CellRule.StockDepth, nothing = -4000f * big, near = NearRim(level, job.Outward, job.Near, big);
            bool rim = near < WideRim(level, job.Outward), coarse = step.Kind == MapWork.Kind.Rim;
            int from = step.Half * (SliceLayers - 1), texels = coarse ? MapWork.RimTexels(level) : Texels;
            RenderTargetView[] targets = DomeTargets;
            Array.Copy((coarse ? _rim : output).Targets, coarse ? 0 : first + from, targets, 0, SliceLayers - 1);
            targets[SliceLayers - 1] = coarse ? _rim.Targets[SliceLayers - 1] : output.Targets[first + SliceCount(level) - 1];
            PutPass(context, view, level, job, texels, groundLift, trail, from, coarse ? 0f : near);
            // (The wide rim is laid over whatever is there; over the lower half's last layer, which both halves share, as the greater of the two.)
            bool lays = step.Kind == MapWork.Kind.Lay, clears = step.First && (lays ? step.Half > 0 : coarse || !rim);
            // (The coarse drawing begins at the end of its rim and not far below it: what is read between two of its spots stays right up to there. PSSpread makes nothing of that again.)
            float clear = coarse ? -WideRim(level, job.Outward) : nothing;
            if (clears)
                for (int n = 0; n < SliceLayers - 1; n++)
                    context.ClearRenderTargetView(targets[n], new RawColor4(clear, clear, clear, clear));
            if (clears && !lays && (coarse || step.Half == 0))
                context.ClearRenderTargetView(targets[SliceLayers - 1], new RawColor4(0f, 0f, 0f, 0f));
            context.OutputMerger.SetBlendState(lays && step.Half == 0 ? null : _most);
            Into(context, texels, targets);
            if (lays)
            {
                context.PixelShader.SetShaderResource(63, _rim.View);
                Full(context, _psSpread);
                context.PixelShader.SetShaderResource(63, null);
                return;
            }

            context.Rasterizer.State = _clipped;
            context.Rasterizer.SetScissorRectangle(step.Left * texels / Texels, 0, step.Right * texels / Texels, texels);
            Squared(context, _vsDomes, _psDomes, 46, _shown.Domes, _shown.DomeCount);
            context.Rasterizer.State = _flat;
        }

        // What each square needs besides getting older: MapWork.Pressing.
        private static void FindNeeds(ConditionsView view, Vector3 foot, float half, Vector2 fade, float since, float big, bool stands)
        {
            for (int level = 0; level < Levels; level++)
            {
                ref DomeStamp stamp = ref DomesDrawn[level];
                Off[level] = (Squares[level].Middle - foot).Length() * view.LowGround / (half * (1 << level));
                if (!stamp.Alike(view, half, fade))
                {
                    Needs[level] = _work.Level == level && _job.Outward == _outward && _job.Near == _near && _job.Fade == fade ? 0 : 2;
                    continue;
                }

                Needs[level] = 0;
                if (!stands || _work.Level == level)
                    continue;
                Square wanted = Squares[level];
                Place(ref wanted, foot, half * (1 << level), view, false);
                wanted.Drawn = _clock;
                wanted.Top = TopOf(level, since, big, view.Depth, _outward);
                // (While the clock stands the domes stay as they are drawn, for as long as the square stays where it lies.)
                if (stamp.Matches(wanted, view, half, since, fade))
                    Off[level] = 0.0;
                else
                    Needs[level] = stamp.Grid.Drawn != _clock || stamp.Grid.Middle != wanted.Middle ? 2 : 1;
            }
        }

        // A frame's share of the drawing.
        private static void Pieces(DeviceContext context, ConditionsView view, Vector3 foot, float height, float big, Vector2 fade, double before, CloudInterval now, float groundLift, float trail)
        {
            // The frame test (FrameTest.cs): the maps as they stand go on being read and carried by the wind.
            // (And nothing heavy is announced for the frame to come.)
            if (FrameTest.Skips(FrameTest.Maps))
            {
                _work.Drop();
                _nextLoad = Load.Normal;
                PutNest(context, view, big, _clock, before, fade, _outward);
                Said(0u, 0u, 0f, before);
                return;
            }

            float half = _half, since = SinceAt(_clock);
            bool stands = _still >= 15 || view.Rate <= 0.0;
            double dt = stands ? 0.0 : _usual;
            FindNeeds(view, foot, half, fade, since, big, stands);
            int due = _work.Next(_clock, dt, Needs, Off, out double pressing);
            float allowance = _work.Allowance(dt, pressing), spent = 0f;
            uint shown = 0u, touched = 0u;
            Square visible = default;
            bool within = false;
            _spent = 0f;
            for (;;)
            {
                if (!_work.Busy)
                {
                    // (A new list of domes waits: it is taken up at the next frame, and the next square is of it.)
                    if (due < 0 || _next != null && _next.Held)
                        break;
                    float wide = WideRim(due, _outward), near = NearRim(due, _outward, _near, big);
                    double ahead = _work.Begin(due, _clock, dt, _shown.Loads, half, near, wide, MapWork.RimTexels(due), allowance), at = Math.Min(_clock + ahead, Math.Max(_clock, _shown.To));
                    _job = new Job { At = Squares[due], Since = SinceAt(at), Above = _above, Eye = _mapEye, Fade = fade, Outward = _outward, Near = _near, Of = _shown.Number };
                    Place(ref _job.At, foot, half * (1 << due), view, false);
                    _job.At.Drawn = at;
                    _job.At.Top = TopOf(due, _job.Since, big, view.Depth, _outward);
                }

                int level = _work.Level;
                MapWork.Step step = _work.Steps[_work.At];
                if (spent > 0f && spent + step.Ms > allowance)
                    break;
                if (!within)
                {
                    // (Its own place and moment for as long as it is drawn on. The others are read where they are at that moment.)
                    visible = Squares[level];
                    Squares[level] = _job.At;
                    PutNest(context, view, big, _job.At.Drawn, _job.At.Drawn, _job.Fade, _job.Outward);
                    within = true;
                }

                touched |= 1u << level;
                spent += step.Ms;
                if (step.Kind != MapWork.Kind.Show)
                {
                    DrawPiece(context, view, level, _job, step, _fineWork, 0, groundLift, trail);
                    GpuTime.Detail(context, step.Kind == MapWork.Kind.Near ? DomeLabels[level] : RimLabels[level]);
                    _spent += step.Ms;
                }
                else
                {
                    context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                    _fineWork.Publish(context, _slices, level);
                    Stamp(level, _job, view);
                    DrawSheets(context, view, level, _job, groundLift, trail);
                    DrawSpans(context, view, level, _job, groundLift, trail);
                    shown |= 1u << level;
                    Published++;
                    within = false;
                }

                if (_work.Done())
                {
                    FindNeeds(view, foot, half, fade, since, big, stands);
                    due = _work.Next(_clock, dt, Needs, Off, out _);
                }
            }

            if (within)
            {
                context.OutputMerger.SetRenderTargets((RenderTargetView)null);
                Squares[_work.Level] = visible;
            }

            if (spent == 0f)
                Sheets(context, view, big, groundLift, trail);
            PutNest(context, view, big, _clock, before, fade, _outward);
            FindNeeds(view, foot, half, fade, since, big, stands);
            float next = _work.Ahead(_clock, dt, Needs, Off, _shown.Loads, half, k => NearRim(k, _outward, _near, big), k => WideRim(k, _outward));
            _nextLoad = next >= HeavyMs ? Load.Split : Load.Normal;
            Said(shown, touched, allowance, before);
        }

        /// <summary>From how much on, milliseconds, a frame's domes are announced to the light from all round, which then leaves some of what can wait (TakeLoad).</summary>
        internal const float HeavyMs = 0.3f;

        // How far into the list of domes a moment is, seconds. (An old one goes on for a quarter of its length past its end.)
        private static float SinceAt(double clock) => (float)MathHelper.Clamp(clock - _shown.From, 0.0, 1.25 * (_shown.To - _shown.From));

        // The sheets go by things that the domes do not: how high the camera is, the share of cloud that is laid out evenly, the settings of cirrus and anvils. In a frame that has no domes to draw a square's
        // are drawn again for its own moment: at once where one of those has changed, and otherwise one square every fourth such frame.
        private static void Sheets(DeviceContext context, ConditionsView view, float big, float groundLift, float trail)
        {
            SheetLook look = Looks(groundLift, trail);
            int level = -1;
            for (int k = 0; k < Levels && level < 0; k++)
                if (!SheetsDrawn[k].Same(look))
                    level = k;
            _idle++;
            if (level < 0)
            {
                if ((_idle & 3) != 0)
                    return;
                level = (_idle >> 2) % Levels;
                // (Domes of another list: these are drawn again soon enough, and all of a square is of one moment.)
                if (DomesDrawn[level].Interval != _shown.Number && _still < 15)
                    return;
            }

            Job job = Shown[level];
            job.Since = SinceAt(job.At.Drawn);
            job.Above = _above;
            job.Eye = _mapEye;
            PutNest(context, view, big, job.At.Drawn, job.At.Drawn, job.Fade, job.Outward);
            DrawSheets(context, view, level, job, groundLift, trail);
            DrawSpans(context, view, level, job, groundLift, trail);
        }

        // For the recorder.
        private static void Said(uint shown, uint touched, float allowance, double before)
        {
            if (PerfTrace.On)
            {
                float flat = Resolved.Now.FlatFarCloud;
                PerfTrace.Put("maps", "level_mask,domes,swells,anvils,half_m,cell_build_ms", shown, _shown.DomeCount, _shown.SwellCount, _shown.AnvilCount, _half, CloudCells.TookMs);
                PerfTrace.Put("map_policy", "flat_scale,flat_off,reused_l0,age_weather_s,split_half", flat, FlatFadeOff(flat) ? 1 : 0, (shown & 1u) == 0 ? 1 : 0,
                    Math.Abs(_clock - Squares[0].Drawn), (shown & 1u) != 0 ? 2 : (touched & 1u) != 0 ? 1 : 0);
                PerfTrace.Put("map_schedule", "level_in_work,next_load,abandoned,dt_s,cooldown", _work.Level, (int)_nextLoad, _work.Dropped != _droppedBefore ? 1 : 0, _clock - before, _cooldown);
                // (clock_stands 1: nothing but the camera makes the maps be drawn again, and what they cost then says nothing about play with the weather running.)
                PerfTrace.Put("map_pieces", "pieces_left,planned_ms,allowance_ms,clock_stands,wide_rim_m,narrow_rim_m", _work.Busy ? _work.Steps.Count - _work.At : 0, _spent, allowance, _still >= 15 ? 1 : 0,
                    WideRim(0, _outward), NearRim(0, _outward, _near, Big));
            }

            _droppedBefore = _work.Dropped;
        }
    }
}
