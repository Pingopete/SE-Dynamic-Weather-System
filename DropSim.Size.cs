using System;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Device = SharpDX.Direct3D11.Device;

namespace WeatherSurfaces
{
    // How large the water maps are, how many sets of them there are, and how far off drops are seen: four rows of the PERFORMANCE page (PerfPage.DropMaps, DropFar, DropSets, DropFade).
    //
    // Each level's three maps are a picture of their own (Sheet), so one can be made anew, or let go of, while the others stay. Asked says what the rows come to: which levels there are, how many pixels each has.
    //
    // The drops themselves know nothing of the size of a map: they are worked out in metres, and are the same drops at every size down to half. What changes is what a map can hold of them.
    // A small drop is about as wide as a pixel of the largest map already. Drawn as it is into a smaller one it falls between the pixels: fewer of the small
    // drops are seen at all, those that are bend the view a third to a half less, and trails break up. So at the smaller sizes, and only there, a drop is drawn into the map a little
    // differently: never narrower than a pixel can carry, a trifle narrower where it is wider than that (reading between pixels widens it again), and higher at its middle, by as
    // much as brings back, once read, the number, the extent and the slope that it has at full size (Shaped, below; the sums are in tools\drop-size-fit.js). It costs a few sums a drop on the processor and nothing on the card.
    //
    // Under half, where nearly every drop would be smaller than a pixel, only some of them are drawn, larger, with as much water on the glass between them (Shaped.Soft).
    //
    // How large the drops of each set are is set by itself (SURFACE, Near, Middle and Far drop size): the set's square is then worked out in longer or shorter lengths, with fewer larger drops or more smaller ones in it
    // (Sheet.Coarser). And the square of the outermost set is no wider than drops are seen (Sheet.Square), so that its pixels lie closer together.
    internal static unsafe partial class DropSim
    {
        internal static int SizeAt(int full, int step) => step <= 0 ? full : (int)(full * PerfPage.DropMaps.Values[step] / Resolution / 4f + 0.5f) * 4;

        // Pixels across the visor's map at full size. It goes down with the windows' to a quarter and no further.
        private const int VisorResolution = 2048;
        internal static int VisorLast = 5;      // (a variable for the picture check, which looks further)
        internal static int VisorSizeAt(int step) => SizeAt(VisorResolution, Math.Min(step, VisorLast));

        /// <summary>One level's three maps on the card, and the lengths of what is drawn in them.</summary>
        internal sealed class Sheet
        {
            private readonly Set _set;
            private readonly int _level;

            public Texture2D Maps;
            public RenderTargetView[] Targets;      // one for each axis
            public ShaderResourceView View;
            public int Resolution;                  // pixels across a map
            public Shaped Shaped;                   // how drops are drawn into maps smaller than the full ones; null at full size
            public float Coarser;                   // how many times larger its drops are than the level's own, and by its square fewer
            public float Square;                    // how wide its square is against the level's own, at the most 1
            public bool Widened;                    // its square has just been made wider, and what came in is not all filled yet
            public float Shown = 1f;                // how much of its square is in use, from none to all: it grows out of the level inside it, and shrinks back into it
            public int Steps;                       // how many it has been through since its maps were made from nothing

            // What a drop's place and size are counted in: metres of the grid divided by `Scale`. In those lengths drops are of the same sizes and go by the same rules on every level and at every size of map,
            // and it is the square that is wider or narrower.
            public float Scale, Period, Reach, InversePeriod, HashScale;
            public int HashSide;

            public Sheet(Set set, int level)
            {
                _set = set;
                _level = level;
                Lay(set.Full, 1f, 1f);
            }

            /// <summary>Metres of the grid from the camera to the edge of the square.</summary>
            public float HalfSide => _set.Reach * Wide;

            /// <summary>How many times wider its square is than the nearest level's.</summary>
            public float Wide => Scales[_level] * Square;

            public long Bytes => Maps == null ? 0 : 4L * Resolution * Resolution * _set.SliceCount;

            public void Lay(int size, float coarser, float square)
            {
                Resolution = size;
                Coarser = coarser;
                Square = square;
                Scale = Scales[_level] * coarser;
                Period = _set.Period * square / coarser;
                Reach = _set.Reach * square / coarser;
                InversePeriod = 1f / Period;
                HashSide = _set.HashSide;
                while (HashSide * coarser > _set.HashSide * square * 1.01f) HashSide /= 2;       // (a bucket must not be narrower than drops reach: Touching looks no further than the next one)
                HashScale = HashSide / Period;
                float wider = (float)_set.Full / size / coarser * square;
                Shaped = wider < Shaped.Finer || TestPlain ? null : new Shaped(_set.OnlyAxis < 0 ? wider : Math.Min(wider, 2f), size);       // (the visor's drops have more than twice the pixels to begin with)
            }

            public void Release()
            {
                Dispose(ref View);
                if (Targets != null)
                {
                    for (int i = 0; i < Targets.Length; i++)
                        Dispose(ref Targets[i]);
                    Targets = null;
                }
                Dispose(ref Maps);
            }
        }

        // ---- what the rows come to --------------------------------------------------------------------------------------------

        internal struct Plan
        {
            public bool[] Use;          // by level
            public int[] Size;
            public float[] Coarser, Square;
            public float[] Times;       // how many times as large as ever the drops of each level are: what is set, held to what its map can show
            public float Begins, Ends;  // metres from the camera where drops begin to fade out, and where the last are gone

            /// <summary>How far out a level's square goes, metres.</summary>
            public float HalfSide(int level) => Reach * Scales[level] * Square[level];

            /// <summary>The level that one of the rows for the drops' size is for: 0 the innermost there is, 2 the outermost, 1 the one between. None: -1.</summary>
            public int LevelOf(int row)
            {
                int first = Array.IndexOf(Use, true), last = Last;
                if (row == 0) return first;
                if (row == 2) return last > first ? last : -1;
                for (int level = first + 1; level < last; level++)
                    if (Use[level]) return level;
                return -1;
            }

            public long Bytes(int maps)
            {
                long sum = 0;
                for (int level = 0; level < Use.Length; level++)
                    if (Use[level]) sum += 4L * Size[level] * Size[level] * maps;
                return sum;
            }

            public int Last
            {
                get
                {
                    int last = 0;
                    for (int level = 0; level < Use.Length; level++)
                        if (Use[level]) last = level;
                    return last;
                }
            }

            public bool Like(in Plan other)
            {
                for (int level = 0; level < Use.Length; level++)
                    if (Use[level] != other.Use[level] || Use[level] && (Size[level] != other.Size[level] || Coarser[level] != other.Coarser[level] || Square[level] != other.Square[level]))
                        return false;
                return true;
            }
        }

        // A level is there only if drops go on for more than this times as far as the one inside it reaches. Under that they end with the one inside, a little sooner than set.
        private const float Worth = 1.15f;

        internal static bool TestNearOnly;      // (for comparing: two sets are the two nearest and one is the nearest, so that they reach less far)
        internal static float TestFiner;        // (and with how much finer drops than its own a set that stands in for another is worked out; 0: Stands)

        // A level that has to do the work of the one inside it as well, which is not there, has drops of so much of its own size (and as many more). They would look too large so near.
        private const float Stands = 0.6f;

        // The largest a level's drops are made: its square is then two fifths as wide, in their lengths, as the full one, a little less than the visor's.
        private const float Largest = 5f;

        // The outermost square goes on past where the last drops are gone by the share of it over which a set fades out at its edge (the overlay's 0.2 of 1.85).
        private const float EdgeFades = 0.2f / Reach;

        /// <summary>Which levels of the windows' maps there are at these steps of the four rows, and what they are like. `inner`, `between`, `outer`: how many times larger than ever the drops of the innermost, the middle and the outermost set are to be.</summary>
        internal static Plan PlanOf(int maps, int far, int sets, int fade, float inner = 1f, float between = 1f, float outer = 1f)
        {
            float begins = PerfPage.DropFade.Values[fade], ends = begins + MathHelper.Clamp(0.5f * begins, 1f, 5f);
            int count = (int)PerfPage.DropSets.Values[sets];
            var plan = new Plan { Use = new bool[Levels], Size = new int[Levels], Coarser = new float[Levels], Square = new[] { 1f, 1f, 1f }, Times = new[] { 1f, 1f, 1f }, Begins = begins, Ends = ends };
            float near = Reach * Scales[0], middle = Reach * Scales[1], finer = TestFiner > 0f ? TestFiner : Stands;
            float[] finest = { 1f, 1f, 1f };
            plan.Use[0] = true;
            if (count >= 3 || TestNearOnly)
            {
                // Each only as long as anything is seen beyond the one inside it.
                for (int level = 1; level < Math.Min(count, Levels); level++)
                    plan.Use[level] = ends > Reach * Scales[level - 1] * Worth;
            }
            else if (count == 2)
            {
                // The nearest, and the one that reaches as far as drops are seen.
                if (ends > middle * Worth)
                {
                    plan.Use[2] = true;
                    finest[2] = finer;
                }
                else
                    plan.Use[1] = ends > near * Worth;
            }
            else if (ends > near * Worth)
            {
                plan.Use[0] = false;
                plan.Use[1] = true;
                finest[1] = finer;
            }

            for (int level = 0; level < Levels; level++)
            {
                plan.Size[level] = level == 0 ? SizeAt(Resolution, maps) : Math.Min(SizeAt(Resolution, maps), (int)PerfPage.DropFar.Values[far]);
                plan.Coarser[level] = finest[level];
            }

            // Drops end at the latest where the last set does, over a good part of the way there.
            float last = Reach * Scales[plan.Last];
            if (plan.Ends > last)
            {
                plan.Ends = last;
                plan.Begins = Math.Min(plan.Begins, 0.6f * last);
            }

            // Its square need not go on for much further than that.
            float needs = plan.Ends / (1f - EdgeFades) / last;
            if (plan.Last > 0 && needs < 0.97f)
                plan.Square[plan.Last] = needs;

            for (int row = 0; row < 3; row++)
            {
                int level = plan.LevelOf(row);
                if (level < 0)
                    continue;
                float by = row == 0 ? inner : row == 1 ? between : outer, own = finest[level], square = plan.Square[level], pixels = (float)Resolution / plan.Size[level] * square;
                if (by == 1f)
                    continue;

                // Not smaller than the pixels of its map let them be seen: past that a map shows fewer drops and no smaller ones (Shaped.Soft). And no more of them than the outer of two sets has at its own size, which is
                // about what there is room for (MaxSitting) and time for.
                float least = pixels / own > Shaped.Soft ? own : Math.Min(own, Math.Max(Stands * square, pixels / (Shaped.Soft - 0.001f)));
                plan.Coarser[level] = MathHelper.Clamp(own * by, least, Math.Max(own, Largest * square));
                plan.Times[level] = plan.Coarser[level] / own;
            }

            return plan;
        }

        private static int _keyAsked = -1;
        private static Vector3 _sizesAsked;
        private static Plan _asked;

        // For one body of water, as the rows are set now.
        private static void Asked(Set set, out Plan plan)
        {
            int maps = PerfPage.At(PerfPage.DropMaps);
            if (!ReferenceEquals(set, _main))
            {
                plan = new Plan { Use = new[] { true }, Size = new[] { VisorSizeAt(maps) }, Coarser = new[] { 1f }, Square = new[] { 1f } };
                return;
            }

            int far = PerfPage.At(PerfPage.DropFar), sets = PerfPage.At(PerfPage.DropSets), fade = PerfPage.At(PerfPage.DropFade);
            int key = maps + 16 * (far + 16 * (sets + 16 * (fade + 16 * ((TestNearOnly ? 1 : 0) + 2 * (int)(TestFiner * 100f)))));
            var sizes = new Vector3(WeatherState.RainDropNear, WeatherState.RainDropMiddle, WeatherState.RainDropFar);
            if (key != _keyAsked || sizes != _sizesAsked)
            {
                _asked = PlanOf(maps, far, sets, fade, sizes.X, sizes.Y, sizes.Z);
                _keyAsked = key;
                _sizesAsked = sizes;
            }

            plan = _asked;
        }

        /// <summary>For the menu: whether there is a set for that row now (0 near, 1 middle, 2 far), and how many times as large as ever its drops are, which its map may hold short of what is set.</summary>
        internal static bool Sized(int row, out float times)
        {
            Plan plan = PlanOf(PerfPage.At(PerfPage.DropMaps), PerfPage.At(PerfPage.DropFar), PerfPage.At(PerfPage.DropSets), PerfPage.At(PerfPage.DropFade), WeatherState.RainDropNear, WeatherState.RainDropMiddle, WeatherState.RainDropFar);
            int level = plan.LevelOf(row);
            times = level < 0 ? 1f : plan.Times[level];
            return level >= 0;
        }

        /// <summary>What both bodies of water take on the card with the rows at these steps, bytes.</summary>
        internal static long BytesAt(int maps, int far = 0, int sets = 0, int fade = 0)
        {
            long visor = VisorSizeAt(maps);
            return PlanOf(maps, far, sets, fade).Bytes(3) + 4 * visor * visor;
        }

        // ---- for whoever asks which levels there are ----------------------------------------------------------------------------

        /// <summary>Whether a level's drops are kept now.</summary>
        internal static bool Here(int level) => Main.Here(level);

        /// <summary>How far out a level's square goes, metres.</summary>
        internal static float HalfSide(int level) => Main.Sheets[level].HalfSide;

        /// <summary>Over how much of its reach a level goes over into the next, from its edge inwards: at the least the fifth of a metre (of the near set; of the wider ones as many times more) that it always was.</summary>
        internal static float Blends => MathHelper.Clamp(WeatherState.RainDropBlend, EdgeFades, 0.95f);

        /// <summary>From where on out a level is read, metres: some way inside the edge of the one before it. Nothing before it: from the camera on.</summary>
        internal static float ReadFrom(int level)
        {
            for (int inner = level - 1; inner >= 0; inner--)
                if (Main.Here(inner) && Main.Sheets[inner].Shown >= 1f)
                    return HalfSide(inner) * Math.Min(1f - Blends, 0.8f);
            return -1f;
        }

        /// <summary>The level that glass so far off reads, or the last there is.</summary>
        internal static int LevelAt(float far)
        {
            int at = 0;
            for (int level = 0; level < Levels; level++)
                if (Main.Here(level))
                {
                    at = level;
                    if (far <= HalfSide(level)) break;
                }

            return at;
        }

        // ---- for the shader (ws_sets, ws_setPixel, ws_setCoarser, ws_setWide) -----------------------------------------------------

        private static float _begins, _ends;

        /// <summary>Where the last of the drops are gone, metres from the camera.</summary>
        internal static float EndsAt => _ends > 0f ? _ends : 15f;

        internal static void Fill(float* f, float* wide)
        {
            Set set = Main;
            bool made = set.Maps != null && _ends > 0f;
            float inner = 0f;
            for (int level = 0; level < Levels; level++)
            {
                Sheet sheet = set.Sheets[level];
                float reach = HalfSide(level);
                if (made)
                {
                    // (A level that comes in between two others, or goes from there, does so from a little further out than the edge of the inner one: from where it is in full at that edge. The overlay blends two sets at a
                    // place and not three; nearer in, glass at the edge had less of this one than there was to blend, and nothing of the outer one: a dry ring for a tenth of a second.)
                    float from = inner;
                    for (int outer = level + 1; inner > 0f && outer < Levels; outer++)
                        if (set.Sheets[outer].Maps != null && set.Sheets[outer].Shown > 0f) from = inner + 0.2f * Scales[level];
                    reach = sheet.Maps == null || sheet.Shown <= 0f ? 0f : sheet.Shown >= 1f ? reach : MathHelper.Lerp(from, reach, sheet.Shown);
                }

                inner = Math.Max(inner, reach);
                f[level] = reach;
                f[4 + level] = sheet.Period / sheet.Resolution;
                f[8 + level] = sheet.Coarser / sheet.Square;
                wide[level] = sheet.Wide;
            }

            // (While the only set beyond the innermost comes in or goes, the way over to it gets longer or shorter with it: there is little of it yet to go over to.)
            float beyond = 0f;
            bool first = true;
            for (int level = 0; level < Levels; level++)
                if (set.Sheets[level].Maps != null && set.Sheets[level].Shown > 0f)
                {
                    if (!first) beyond = Math.Max(beyond, set.Sheets[level].Shown);
                    first = false;
                }

            wide[3] = made ? MathHelper.Lerp(EdgeFades, Blends, beyond) : Blends;

            f[3] = made ? _ends : 15f;
            f[7] = 1f / (made ? _ends - _begins : 5f);
        }

        // ---- going over to another size --------------------------------------------------------------------------------------

        internal static bool TestPlain;       // (for comparing: drops drawn into the smaller maps as into the full ones)

        internal static int SizesTold;      // (for the check: how many times the log has been told of drops of another size)
        private const int Settles = 8;      // frames for which the sliders have to have stood still: dragged across the steps, the maps are made anew once
        private const int Sharpest = 24;    // steps in which every map that is looked at has had its turn to be drawn afresh, the wider ones stepped every other time
        private const int Begun = 6;        // steps in which every map of a level that was just made has begun, one a step
        private const float Grows = 0.6f;   // seconds in which a level's square grows out from the one inside it, or shrinks back into it
        private const float FadeGoes = 12f; // metres a second at which the end of the drops goes to where it is set
        private static Plan _given;         // what the maps are being brought to: what was asked for once the sliders stood still
        private static bool _planned;
        private static int _visorSize, _stood;
        private static long _eased;

        /// <summary>The windows' maps were just made anew and are not all drawn afresh yet: steps are wanted, also while the game is paused.</summary>
        internal static bool Sharpening => _main != null && _main.Maps != null && _main.Sharpens > 0;

        /// <summary>
        /// Drawing thread, once a frame, after the drops have been moved on and before anything reads the maps, also while the game is paused. Maps of another size than the one
        /// that is set are made anew, those of one level a frame. What is in them goes over in the same frame, stretched to fit, so that nothing on the glass blinks; the drops
        /// are then drawn afresh, all that sit on a map at once, a map a step (Set.Anew): what is seen a quarter of a second later is what this size looks like, but for trails, which take four seconds to fade.
        /// A level that comes in is made, filled, and only then grows out over the glass; one that goes shrinks away and is let go of when nothing of it is seen any more. How far off drops are seen follows its row within a second.
        /// The old ones are let go of in that frame, and the card is rid of them half a second later (GiveBack).
        /// Maps nobody is looking at (RestMain, RestVisor) are only let go of, and made at the new size when they are next wanted.
        /// </summary>
        internal static void Fit(Device device)
        {
            Set main = Main;
            Asked(main, out Plan plan);
            int visor = VisorSizeAt(PerfPage.At(PerfPage.DropMaps));
            if (!_planned || !plan.Like(_given) || visor != _visorSize)
            {
                _given = plan;
                _visorSize = visor;
                _planned = true;
                _stood = 0;
                _movedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            }

            _given.Begins = plan.Begins;
            _given.Ends = plan.Ends;
            if (_stood < Settles)
                _stood++;
            else
            {
                bool fits = true;
                if (_device != null && ReferenceEquals(_device, device))
                {
                    fits = FitOne(_main, _given);
                    if (fits && _visor != null)
                    {
                        Asked(_visor, out Plan its);
                        fits = FitOne(_visor, its);
                    }
                }

                // (Never in a frame that makes maps as well.)
                if (fits) GiveBack(device);
            }

            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_toTell != 0 && _stood >= Settles && now - _movedAt > System.Diagnostics.Stopwatch.Frequency) TellSizes();
            Ease((float)MathHelper.Clamp((now - _eased) / (double)System.Diagnostics.Stopwatch.Frequency, 0.0, 0.05));
            _eased = now;
        }

        private static int _toTell;         // the levels, a bit each, whose drops are of another size than the log knows
        private static long _movedAt;       // when a slider was last moved

        // Drops are laid out anew at each rest of the slider, some frames long; the log gets the size that it is left at, a second later.
        private static void TellSizes()
        {
            var said = new System.Text.StringBuilder();
            for (int level = 0; level < Levels; level++)
                if ((_toTell & 1 << level) != 0 && _main.Sheets[level].Maps != null)
                    said.Append(said.Length > 0 ? "; level " : ", level ").Append(level + 1).Append(": drops ").Append((Scales[level] * _main.Sheets[level].Coarser).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(" times the nearest set's own");
            _toTell = 0;
            if (said.Length == 0) return;
            SizesTold++;
            Plugin.Log("Rain drop maps, " + _main.Name + said + ".");
        }

        // How much of each level is in use, and how far off drops end, on their way to what is asked for.
        internal static void Ease(float seconds)
        {
            Set set = Main;
            if (set.Maps == null || !_planned)
                return;

            bool ready = true;
            for (int level = 0; level < Levels; level++)
                ready &= !_given.Use[level] || set.Sheets[level].Maps != null && set.Sheets[level].Steps >= Begun;
            float outermost = 0f, stays = _given.HalfSide(_given.Last);
            for (int level = 0; level < Levels; level++)
            {
                Sheet sheet = set.Sheets[level];
                if (sheet.Maps == null)
                    continue;
                if (_given.Use[level])
                {
                    if (sheet.Steps >= Begun) sheet.Shown = Math.Min(sheet.Shown + seconds / Grows, 1f);
                }
                else if (ready && _stood >= Settles && (level < _given.Last || _ends <= stays))
                    sheet.Shown = Math.Max(sheet.Shown - seconds / Grows, 0f);

                if (sheet.Shown > 0f)
                    outermost = sheet.Shown >= 1f ? HalfSide(level) : MathHelper.Lerp(outermost, HalfSide(level), sheet.Shown);
            }

            float ends = Math.Min(_given.Ends, outermost), begins = _given.Ends <= outermost ? _given.Begins : Math.Min(_given.Begins, 0.6f * outermost);
            foreach (Sheet sheet in set.Sheets)
            {
                // (Not out over glass whose drops are not there yet.)
                if (set.Sharpens <= 0) sheet.Widened = false;
                if (sheet.Widened) ends = Math.Min(ends, _ends);
            }

            _ends = Toward(_ends, ends, FadeGoes * seconds);
            _begins = Math.Min(Toward(_begins, begins, FadeGoes * seconds), 0.8f * _ends);
        }

        private static float Toward(float at, float to, float most) => Math.Abs(to - at) <= most ? to : at + (to > at ? most : -most);

        // As the maps are all made at one go: nothing was seen before that it would have to go over from.
        private static void ShowAtOnce()
        {
            Asked(_main, out _given);
            _visorSize = VisorSizeAt(PerfPage.At(PerfPage.DropMaps));
            _planned = true;
            _begins = _given.Begins;
            _ends = _given.Ends;
            for (int level = 0; level < Levels; level++)
            {
                _main.Sheets[level].Shown = _given.Use[level] ? 1f : 0f;
                _main.Sheets[level].Steps = Begun;
            }
        }

        // The driver keeps what is let go of, for the next thing that is made: without this the card held 397 MB after full, five sixths, two thirds, where 160 are in use (Windows'
        // own figure for the process; five seconds later it was the same). So once the windows' maps have been another size for half a second, and the card is done with the old ones, it is
        // told once to give back what nobody uses. That can hold the drawing up for a frame (1 to 9 ms in the tests, 26 in one with all the rest of the plugin), which is why nothing but a move of these rows asks for it.
        private const int GivesBackAfter = 30;
        private static int _givesBack;

        private static void GiveBack(Device device)
        {
            if (_givesBack <= 0 || --_givesBack > 0)
                return;
            long started = Perf.Now();
            try
            {
                using (var card = device.QueryInterfaceOrNull<SharpDX.DXGI.Device3>())
                {
                    if (card == null)
                        return;
                    card.Trim();
                }

                Plugin.Log("Rain drop maps: the card's driver gave back what it had kept, in " + PerfTrace.Ms(Perf.Now() - started).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms.");
            }
            catch (Exception ex)
            {
                Plugin.Log("Rain drop maps: the card's driver could not be told to give back what it had kept: " + ex.Message);
            }
        }

        /// <summary>The same at once, for one set, whatever the sliders have done. For the checks. (A level that comes in is shown when it has been through its first steps.)</summary>
        internal static void FitNow(Set set)
        {
            Asked(set, out Plan plan);
            if (ReferenceEquals(set, _main))
            {
                _given = plan;
                _planned = true;
                _begins = plan.Begins;
                _ends = plan.Ends;
                for (int level = 0; level < Levels; level++)
                    if (!plan.Use[level]) set.Sheets[level].Shown = 0f;
            }

            while (!FitOne(set, plan)) { }
            if (ReferenceEquals(set, _main))
            {
                for (int level = 0; level < Levels; level++)
                    if (plan.Use[level]) set.Sheets[level].Shown = 1f;
            }
        }

        // False: something was made anew or let go of just now (the rest waits for the next frame).
        private static bool FitOne(Set set, in Plan plan)
        {
            if (set?.Maps == null)
                return true;
            for (int level = 0; level < set.Levels; level++)
            {
                Sheet sheet = set.Sheets[level];
                bool use = plan.Use[level], has = sheet.Maps != null;
                if (use ? has && sheet.Resolution == plan.Size[level] && sheet.Coarser == plan.Coarser[level] && sheet.Square == plan.Square[level] : !has || set.IdleSeconds <= 0f && sheet.Shown > 0f)
                    continue;

                // A square is made narrower only when nothing is seen any more of what it is to lose.
                if (use && has && plan.Square[level] < sheet.Square && set.IdleSeconds <= 0f && Seen(set, level, plan.HalfSide(level)))
                    continue;

                // (The drops alone, larger or smaller: their maps stay.)
                bool drops = use && has && sheet.Resolution == plan.Size[level] && sheet.Square == plan.Square[level];
                if (!drops) _givesBack = GivesBackAfter;
                if (set.IdleSeconds > 0f)
                {
                    ReleaseMaps(set);
                    return true;
                }

                string what = "Rain drop maps, " + set.Name + ", level " + (level + 1) + ": ";
                long started = Perf.Now();
                int was = has ? sheet.Resolution : 0;
                try
                {
                    if (!use)
                    {
                        sheet.Release();
                        set.Put(level, false);
                        Plugin.Log(what + "not wanted any more, let go of.");
                        return false;
                    }

                    if (drops)
                    {
                        Regrow(set, level, plan.Coarser[level]);
                        if (ReferenceEquals(set, _main)) _toTell |= 1 << level;
                        return false;
                    }

                    if (has)
                        Resize(set, level, plan.Size[level], plan.Coarser[level], plan.Square[level]);
                    else
                    {
                        MakeMaps(_device, set, sheet, plan.Size[level], plan.Coarser[level], plan.Square[level]);
                        set.Put(level, false);
                        set.Put(level, true);
                        sheet.Shown = 0f;
                        sheet.Steps = 0;
                        set.Sharpens = Sharpest;
                    }

                    Plugin.Log(what + "from " + was + " to " + sheet.Resolution + " pixels across, " + (sheet.Bytes / 1000000) + " MB, in " + PerfTrace.Ms(Perf.Now() - started).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms.");
                }
                catch (Exception ex)
                {
                    // (No room on the card for the old and the new at once, most likely. Everything is let go of and made at the size that is set at the next step, with room for one then:
                    // the drops are laid out again as wet as the rain has made things. Only if that fails too do they stop. It cannot go round: maps made there are of the right size.)
                    Release();
                    Plugin.Log(set.Name + " drops: their maps could not be made anew at another size beside the old ones; both are let go of and they begin again. " + ex);
                    return true;
                }

                return false;
            }

            return true;
        }

        // Whether drops are seen further out than that, or an outer level comes in before a narrower one would have gone.
        private static bool Seen(Set set, int level, float half)
        {
            if (!ReferenceEquals(set, _main)) return false;
            for (int outer = level + 1; outer < set.Levels; outer++)
                if (set.Sheets[outer].Maps != null) return true;
            return _ends > half;
        }

        // Drops of another size on the same maps. What the maps show stays, until each in its turn is drawn afresh.
        private static void Regrow(Set set, int level, float coarser)
        {
            Sheet sheet = set.Sheets[level];
            float scale = sheet.Scale;
            sheet.Lay(sheet.Resolution, coarser, sheet.Square);
            for (int map = level * 3; map < level * 3 + 3; map++)
                if (set.Planes[map] != null && set.Planes[map].Placed)
                {
                    set.Jobs[map].Recut(set.Planes[map], sheet, scale / sheet.Scale);
                    set.Anew[map] = true;
                }

            set.Sharpens = Sharpest;
        }

        // What is kept of one map's picture in one whose square is wider or narrower: the part that lies in both, piece by piece, as each repeats over another length. `half`: of that part, metres; the rest as in Wipe.
        private static void Kept(ref int used, Vector2 centre, float half, float wasPeriod, float period)
        {
            Vector2 from = centre - new Vector2(half), to = centre + new Vector2(half);
            float baseU = (float)Math.Floor(from.X / period), baseV = (float)Math.Floor(from.Y / period);
            float wasU = (float)Math.Floor(from.X / wasPeriod), wasV = (float)Math.Floor(from.Y / wasPeriod);
            for (int su = 0; su < 2; su++)
                for (int sv = 0; sv < 2; sv++)
                {
                    float x0 = Math.Max(from.X, (baseU + su) * period), x1 = Math.Min(to.X, (baseU + su + 1f) * period);
                    float y0 = Math.Max(from.Y, (baseV + sv) * period), y1 = Math.Min(to.Y, (baseV + sv + 1f) * period);
                    if (x1 <= x0 || y1 <= y0)
                        continue;
                    for (int n = 0; n < 6; n++)
                    {
                        float x = n == 1 || n == 2 || n == 4 ? x1 : x0, y = n == 2 || n == 4 || n == 5 ? y1 : y0;
                        Put(ref used, x / period - baseU - su, y / period - baseV - sv, x / wasPeriod - wasU, y / wasPeriod - wasV, 0f, 0f);
                    }
                }
        }

        private static void Resize(Set set, int level, int size, float coarser, float square)
        {
            Device device = _device;
            Sheet sheet = set.Sheets[level];
            Texture2D old = sheet.Maps;
            RenderTargetView[] oldTargets = sheet.Targets;
            ShaderResourceView oldView = sheet.View;
            float scale = sheet.Scale, wasSquare = sheet.Square, wasPeriod = set.Period * sheet.Wide, wasHalf = sheet.HalfSide;
            var slices = new ShaderResourceView[3];
            try
            {
                MakeMaps(device, set, sheet, size, coarser, square);
                int kept = 0;
                var first = new int[4];
                if (square != wasSquare)
                {
                    for (int axis = 0; axis < 3; axis++)
                    {
                        Plane plane = set.Planes[level * 3 + axis];
                        if (plane != null && plane.Placed)
                            Kept(ref kept, new Vector2(plane.LastX, plane.LastY) * scale, Math.Min(wasHalf, sheet.HalfSide), wasPeriod, set.Period * sheet.Wide);
                        first[axis + 1] = kept;
                    }

                    if (square > wasSquare) sheet.Widened = true;
                    fixed (Vertex* vertices = Flat)
                        Upload(Flats[_glassSlot], vertices, kept * sizeof(Vertex), null, 0, "flat", _glassSlot);
                }

                _context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                _context.InputAssembler.InputLayout = null;
                _context.Rasterizer.State = _raster;
                _context.Rasterizer.SetViewport(0, 0, sheet.Resolution, sheet.Resolution);
                _context.OutputMerger.SetBlendState(null);
                _context.VertexShader.Set(_vsAll);
                _context.PixelShader.Set(_psCarry);
                _context.PixelShader.SetSampler(0, _sampler);
                for (int axis = 0; axis < 3; axis++)
                {
                    int map = level * 3 + axis;
                    if (sheet.Targets[axis] == null)
                        continue;
                    if ((sheet.Scale != scale || square != wasSquare) && set.Planes[map].Placed)
                    {
                        set.Jobs[map].Recut(set.Planes[map], sheet, scale / sheet.Scale);
                        if (square > wasSquare && set.Planes[map].Filled <= 0f) set.Planes[map].Filled = wasHalf / sheet.Scale;
                    }

                    // (One that nothing reads, or that is to be cleared anyway, begins clear.)
                    if (!set.Planes[map].Placed || set.Wipe[map])
                    {
                        _context.ClearRenderTargetView(sheet.Targets[axis], new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                        continue;
                    }

                    var one = new ShaderResourceViewDescription { Format = Format.R8G8B8A8_UNorm, Dimension = ShaderResourceViewDimension.Texture2DArray };
                    one.Texture2DArray.MipLevels = 1;
                    one.Texture2DArray.FirstArraySlice = set.SliceOf(map);
                    one.Texture2DArray.ArraySize = 1;
                    slices[axis] = new ShaderResourceView(device, old, one);
                    if (square != wasSquare)
                        _context.ClearRenderTargetView(sheet.Targets[axis], new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                    _context.OutputMerger.SetRenderTargets(sheet.Targets[axis]);
                    _context.PixelShader.SetShaderResource(0, slices[axis]);
                    if (square != wasSquare)
                    {
                        _context.InputAssembler.InputLayout = _flatLayout;
                        _context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(Flats[_glassSlot], sizeof(Vertex), 0));
                        _context.VertexShader.Set(_vsFlat);
                        _context.Draw(first[axis + 1] - first[axis], first[axis]);
                    }
                    else
                        _context.Draw(3, 0);
                    set.Anew[map] = true;
                    set.Sharpens = Sharpest;
                }

                using (CommandList commands = _context.FinishCommandList(false))
                    device.ImmediateContext.ExecuteCommandList(commands, true);
            }
            finally
            {
                for (int axis = 0; axis < slices.Length; axis++)
                    Dispose(ref slices[axis]);
                Dispose(ref oldView);
                foreach (RenderTargetView target in oldTargets)
                    target?.Dispose();
                Dispose(ref old);
            }
        }

        internal sealed partial class MapStep
        {
            private Instance[] _gone;
            private int _goneCount;

            /// <summary>
            /// A sitting drop that a running one has taken up, or that runs itself from now on. On the finer maps the running one, drawn, rubs it out as it goes. Where drops are drawn larger than they are and many running ones
            /// not at all, that would leave it standing with nothing there until it had faded, six seconds: so it is rubbed out by itself.
            /// </summary>
            private void Gone(ref Bead bead, float grip)
            {
                float half = bead.R * _drawSize * _sheet.InversePeriod, height = 1f;
                if (!_sheet.Shaped.Rubs(half, grip))
                    return;
                if (_gone == null) _gone = new Instance[256];
                if (_goneCount == _gone.Length) Array.Resize(ref _gone, _goneCount * 2);
                _sheet.Shaped.Sit(ref half, ref height);
                float u = bead.X * _sheet.InversePeriod, v = bead.Y * _sheet.InversePeriod;
                // (Below nothing: no water of its own, as the lanes in DropSim.Soak.cs. So little that it rubs, and hardly clears the mist.)
                _gone[_goneCount++] = new Instance { U = u - FloorCell(u), V = v - FloorCell(v), AX = 1f, Long = half * 1.15f, Wide = half * 1.15f, LocX = 1.15f, LocY = 1.15f, Height = -0.045f, BackRatio = 1f, Pad = Shaped.AsItIs };
            }

            /// <summary>
            /// The glass that a map takes in all at once when its square is made wider: given what so much rain leaves on glass (Reckon), like the strips that come in as the camera moves, but all round.
            /// </summary>
            private void SeedRound(Plane plane)
            {
                float inner = plane.Filled, reach = _sheet.Reach;
                plane.Filled = 0f;
                if (inner >= reach)
                    return;
                Reckon(plane, true);
                float area = 4f * (reach * reach - inner * inner);
                if (plane.SizesKnown == 0)
                    return;
                int seed = (int)(plane.Dense * area), runs = (int)(plane.DenseRuns * area);
                for (int n = 0; n < seed && (plane.FreeCount > 0 || plane.Used < MaxSitting); n++)
                    if (Round(inner, reach, out float x, out float y))
                        AddSitting(plane, x, y, plane.Sizes[Rng.Next(plane.SizesKnown)], 0.6f + 0.8f * (float)Rng.NextDouble());
                for (int n = 0, had = plane.MovingCount; n < runs && had > 0 && plane.MovingCount < _movingLimit; n++)
                    if (Round(inner, reach, out float x, out float y))
                    {
                        Drop drop = plane.Moving[Rng.Next(had)];
                        drop.X = x;
                        drop.Y = y;
                        drop.Phase = (float)Rng.NextDouble();
                        drop.KinkLeft = 0f;
                        plane.Moving[plane.MovingCount++] = drop;
                    }
            }

            // Somewhere between the two squares. False: the rain has not got there.
            private bool Round(float inner, float outer, out float x, out float y)
            {
                do
                {
                    x = ((float)Rng.NextDouble() * 2f - 1f) * outer;
                    y = ((float)Rng.NextDouble() * 2f - 1f) * outer;
                }
                while (Math.Abs(x) < inner && Math.Abs(y) < inner);
                x += _centre.X;
                y += _centre.Y;
                return _shadeLate == null || Rng.NextDouble() < Shade(_shadeLate, x, y);
            }

            /// <summary>
            /// The drops of a map whose level goes over to larger and fewer ones, or back: `by` is what a length on the glass is to be multiplied with. Those that stay are where they were on the glass. Of so many in each hand's breadth
            /// some are let go; or others come in beside them, of sizes that are there already.
            /// </summary>
            internal void Recut(Plane plane, Sheet sheet, float by)
            {
                _sheet = sheet;
                float keeps = by * by, x0 = plane.LastX * by, y0 = plane.LastY * by, reach = sheet.Reach;
                plane.Filled *= by;
                if (plane.Filled > 0f) reach = Math.Min(reach, plane.Filled);
                int count = 0;
                for (int i = 0; i < plane.Used; i++)
                {
                    Bead bead = plane.Sitting[i];
                    if (bead.R <= 0f || by < 1f && Rng.NextDouble() >= keeps) continue;
                    float x = bead.X * by, y = bead.Y * by;
                    if (Math.Abs(x - x0) > sheet.Reach || Math.Abs(y - y0) > sheet.Reach) continue;
                    plane.Sitting[count] = new Bead { X = x, Y = y, R = bead.R };
                    plane.Grip[count++] = plane.Grip[i];
                }

                int moving = 0;
                for (int i = 0; i < plane.MovingCount; i++)
                {
                    Drop drop = plane.Moving[i];
                    if (by < 1f && Rng.NextDouble() >= keeps) continue;
                    drop.X *= by;
                    drop.Y *= by;
                    plane.Moving[moving++] = drop;
                }

                // (Beside one that is there, so that glass under a roof stays dry.)
                const float beside = 0.12f;
                int had = count, most = by > 1f ? (int)Math.Min(had * keeps, MaxSitting * 0.98f) : 0;
                while (count < most)
                {
                    int from = Rng.Next(had);
                    float x = plane.Sitting[from].X + ((float)Rng.NextDouble() * 2f - 1f) * beside, y = plane.Sitting[from].Y + ((float)Rng.NextDouble() * 2f - 1f) * beside;
                    x = MathHelper.Clamp(x, x0 - reach, x0 + reach);
                    y = MathHelper.Clamp(y, y0 - reach, y0 + reach);
                    plane.Sitting[count] = new Bead { X = x, Y = y, R = plane.Sitting[Rng.Next(had)].R };
                    plane.Grip[count++] = 0.6f + 0.8f * (float)Rng.NextDouble();
                }

                int ran = moving;
                most = by > 1f ? (int)Math.Min(ran * keeps, MaxMoving * 0.95f) : 0;
                while (moving < most)
                {
                    Drop drop = plane.Moving[Rng.Next(ran)];
                    drop.X = MathHelper.Clamp(drop.X + ((float)Rng.NextDouble() * 2f - 1f) * beside, x0 - reach, x0 + reach);
                    drop.Y = MathHelper.Clamp(drop.Y + ((float)Rng.NextDouble() * 2f - 1f) * beside, y0 - reach, y0 + reach);
                    drop.Phase = (float)Rng.NextDouble();
                    drop.KinkLeft = 0f;
                    plane.Moving[moving++] = drop;
                }

                plane.MovingCount = moving;
                plane.Used = plane.Count = count;
                plane.FreeCount = plane.Cursor = 0;
                plane.LastX = x0;
                plane.LastY = y0;
                plane.ShortX *= by;
                plane.ShortY *= by;
                plane.Landing *= keeps;
                Array.Clear(plane.Buckets, 0, plane.Buckets.Length);
                for (int i = 0; i < count; i++)
                {
                    int bucket = Bucket(plane.Sitting[i].X, plane.Sitting[i].Y);
                    plane.Sitting[i].Next = plane.Buckets[bucket];
                    plane.Buckets[bucket] = i + 1;
                }
            }
        }

        private const string CarrySource = @"
Texture2DArray Was : register(t0);
SamplerState Between : register(s0);
struct Whole { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
Whole VSAll(uint id : SV_VertexID)
{
    Whole o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv.x * 2.0 - 1.0, 1.0 - o.uv.y * 2.0, 0.0, 1.0);
    return o;
}
float4 PSCarry(Whole i) : SV_Target
{
    return Was.SampleLevel(Between, float3(i.uv, 0.0), 0);
}";

        private static VertexShader _vsAll, _vsDropSmall;
        private static PixelShader _psCarry, _psMovingSmall, _psRubSmall;

        // ---- a drop in a smaller map --------------------------------------------------------------------------------------------

        // Added to the text of the drops' shaders. `fit`: x how wide the drop is drawn against its true width, y the same of its trail (half of it, in the drop's own half-widths), z how much higher.
        // What is wiped and rubbed out goes by the true drop, or by the drawn one where that is wider.
        private const string SmallSource = @"
struct SmallOut { float4 pos : SV_Position; float2 loc : TEXCOORD0; float3 par : TEXCOORD1; float3 fit : TEXCOORD2; };
SmallOut VSDropSmall(DropIn i)
{
    DropOut d = VSDrop(i);
    uint three = (uint)(i.c.w + 0.5);
    SmallOut o;
    o.pos = d.pos;
    o.loc = d.loc;
    o.par = d.par;
    o.fit = float3(three & 255, (three >> 8) & 255, three >> 16) * 0.01;
    return o;
}
float ShapeSmall(SmallOut i, float wider)
{
    DropOut d;
    d.pos = i.pos;
    d.loc = i.loc / wider;
    d.par = i.par;
    return Shape(d);
}
float4 PSMovingSmall(SmallOut i) : SV_Target
{
    float wiped = ShapeSmall(i, max(i.fit.x, 1.0)), narrow = i.loc.y / i.fit.y;
    float along = i.loc.x < 0.0 ? i.loc.x / i.par.y : i.loc.x;
    return float4(saturate(1.0 - ShapeSmall(i, i.fit.x)) * max(i.par.x, 0.0) * i.fit.z, step(wiped, 1.25) * saturate(abs(i.par.x) * 8.0),
        saturate(1.0 - narrow * narrow) * step(along * along, 0.9) * i.par.z, 0.0);
}
float4 PSRubSmall(SmallOut i) : SV_Target
{
    clip(min(1.25 - ShapeSmall(i, max(i.fit.x, 1.0)), abs(i.par.x) * 8.0 - 0.3));
    return float4(0.0, 0.0, 0.0, 0.0);
}";

        /// <summary>
        /// How drops are drawn into maps of one of the smaller sizes. The numbers were found by drawing single drops and single trails, of every size and at every place between the pixels, into
        /// a map of today's size and into the smaller one, reading both as the glass does, and looking for the width and height which give the same extent, the same sum of slopes and
        /// the same share of drops that are seen at all (tools\drop-size-fit.js). They go by how many pixels of the map the drop is from its middle to its edge.
        /// </summary>
        internal sealed class Shaped
        {
            private const float Finest = 16f, Least = 0.58f, LeastTrail = 0.5f;
            private const int Places = 97;
            private static readonly float[] SitAt = { 0f, 0.3f, 0.45f, 0.6f, 0.9f, 1.3f, 1.7f, 2.7f, 6f }, RunAt = { 0f, 0.2f, 0.35f, 0.5f, 0.7f, 0.9f, 1.1f, 1.4f, 2.5f, 6f };
            private static readonly float[][] SitHigh =
            {
                new[] { 0.85f, 0.85f, 0.95f, 1.15f, 1.5f, 1.35f, 1.2f, 1.1f, 1f },
                new[] { 0.8f, 0.8f, 0.95f, 1.3f, 1.95f, 1.7f, 1.4f, 1.2f, 1f },
                new[] { 0.7f, 0.7f, 0.95f, 1.8f, 2.2f, 2.1f, 1.6f, 1.25f, 1f },
            };
            private static readonly float[][] RunHigh =
            {
                new[] { 0.8f, 0.8f, 0.9f, 1.1f, 1.2f, 1.2f, 1.15f, 1.1f, 1f, 1f },
                new[] { 0.8f, 0.8f, 1f, 1.3f, 1.6f, 1.45f, 1.3f, 1.2f, 1.05f, 1f },
                new[] { 0.8f, 0.8f, 1.1f, 1.6f, 1.85f, 1.95f, 1.7f, 1.4f, 1.15f, 1f },
            };
            private static readonly float[] Narrower = { 0.11f, 0.21f, 0.30f };
            // What a trail gets of that. It takes seconds to fade, so what is higher is also longer there: measured with overlay-check.ps1 -Only drop-sizes, so that trails cover what they do at full.
            private static readonly float[] TrailHigh = { 0.91f, 0.79f, 0.76f };
            // The rows above are for a pixel so many times as wide, against the drops, as on the full maps. What lies between two of them gets something between the two.
            private static readonly float[] Wider = { 1.2f, 1.5f, 2f };

            // Wider pixels yet: nearly every drop would be smaller than one, and there is no height at which it would be seen as what it is. Drawn small it blinks as it goes from pixel to pixel, drawn large enough to be
            // seen it covers many times the glass it should. So every drop is given a round of two pixels at least, and only as many are drawn as leave as much of the glass under water: the larger ones first, and each
            // for as long as it lives (its grip says which). The overlay reads such a map more softly (WS_SOFT_PIXEL), so that a drop is round and slides from pixel to pixel without a step.
            internal const float Soft = 2.2f;
            internal const float Finer = 1.1f;      // (and pixels hardly wider than on the full maps, or finer, need nothing done)
            private const float LeastSoft = 1f, LowestSoft = 0.55f, LineSoft = 0.9f;
            private const float ShareSits = 0.75f, ShareRuns = 0.5f, Lifts = 1.8f;     // (of the drops as large as a pixel, how many: tools\drop-soft-fit.js for the sitting ones; the running ones by overlay-check.ps1 -Only drop-rows)
            private const float LeastRuns = 0.5f, MoreRuns = 1.2f;       // (the narrowest running ones, most of what light rain has, fewer still: at a sixth they had 2.3 times the glass under water that there is at full)
            private readonly bool _soft;

            private readonly float _pixels, _less, _trail;
            private readonly float[] _sits = new float[Places], _runs = new float[Places];

            internal Shaped(float wider, int pixels)
            {
                _soft = wider > Soft;
                int row = 1;
                while (row < Wider.Length - 1 && wider > Wider[row] + 0.01f) row++;
                float part = MathHelper.Clamp((wider - Wider[row - 1]) / (Wider[row] - Wider[row - 1]), 0f, 1f);
                if (part < 0.02f) part = 0f;
                if (part > 0.98f) part = 1f;
                _pixels = pixels;
                _less = Mixed(Narrower[row - 1], Narrower[row], part);
                _trail = Mixed(TrailHigh[row - 1], TrailHigh[row], part);
                for (int n = 0; n < Places; n++)
                {
                    _sits[n] = Mixed(Between(SitAt, SitHigh[row - 1], n / Finest), Between(SitAt, SitHigh[row], n / Finest), part);
                    _runs[n] = Mixed(Between(RunAt, RunHigh[row - 1], n / Finest), Between(RunAt, RunHigh[row], n / Finest), part);
                }
            }

            private static float Mixed(float one, float other, float part) => part <= 0f ? one : part >= 1f ? other : MathHelper.Lerp(one, other, part);

            private static float Between(float[] at, float[] value, float x)
            {
                int n = 1;
                while (n < at.Length - 1 && x > at[n]) n++;
                return MathHelper.Lerp(value[n - 1], value[n], MathHelper.Clamp((x - at[n - 1]) / (at[n] - at[n - 1]), 0f, 1f));
            }

            private static float Read(float[] table, float across)
            {
                float at = across * Finest;
                int n = (int)at;
                return n >= Places - 1 ? table[Places - 1] : table[n] + (table[n + 1] - table[n]) * (at - n);
            }

            // The same number for a drop from first to last, spread evenly from 0 to 1.
            private static float Own(float grip)
            {
                float many = grip * 8191.7f;
                return many - (int)many;
            }

            /// <summary>Whether a sitting drop of this half-width, in the map's own units, is among those that are drawn.</summary>
            internal bool Shows(float half, float grip)
            {
                float across = half * _pixels;
                return !_soft || Own(grip) < ShareSits * across * across;
            }

            /// <summary>Whether it has to be rubbed out by itself when it goes (MapStep.Gone).</summary>
            internal bool Rubs(float half, float grip) => _soft && Shows(half, grip);

            internal static readonly float AsItIs = Hundredths(1f) + 256f * Hundredths(0.42f) + 65536f * Hundredths(1f);

            /// <summary>A sitting drop: its half-width in the map's own units, and its height.</summary>
            internal void Sit(ref float half, ref float height)
            {
                float across = half * _pixels;
                if (_soft)
                {
                    half = Math.Max(across - 0.25f, LeastSoft) / _pixels;
                    height = Math.Min(Math.Max(height * 1.3f, LowestSoft), 1f);
                    return;
                }

                half = Math.Max(across - _less, Least) / _pixels;
                height = Math.Min(height * Read(_sits, across), 1f);
            }

            /// <summary>A moving drop, or a piece of the path behind one.</summary>
            internal void Run(ref Instance o)
            {
                float across = Math.Max(o.Wide / o.LocY * _pixels, 0.05f), trail = across * 0.42f;
                if (_soft)
                {
                    if (Own(o.Pad) >= Math.Max(ShareRuns * across * Math.Min(LeastRuns + MoreRuns * across, 1f), ShareSits * across * across))
                    {
                        o = new Instance { AX = 1f, LocX = 1f, LocY = 1f, BackRatio = 1f };      // (nothing)
                        return;
                    }

                    float drawnAcross = Math.Max(across - 0.25f, LeastSoft), larger = drawnAcross / across;
                    o.Wide *= larger;
                    // (A drop that the wind of a flight has pressed flat is all streak. So much wider than it is, that hardly bent the view: it is laid higher by as much as there is room for.)
                    if (o.Trail > 0f && o.Height >= 0f)
                        o.Trail = Math.Min(o.Trail * MathHelper.Lerp(1f, Lifts, MathHelper.Clamp((o.Trail / Math.Max(o.Height, 0.01f) - 0.8f) / 1.2f, 0f, 1f)), 1f);
                    if (o.Height > 0f)
                    {
                        o.Long = Math.Max(o.Long, 1.2f * drawnAcross / _pixels);
                        o.Height = Math.Min(o.Height * MathHelper.Clamp(LowestSoft / o.Height, 1.3f, 5f), 1f);
                    }

                    o.Pad = Hundredths(1f) + 256f * Hundredths(Math.Max(LineSoft / drawnAcross, 0.42f)) + 65536f * Hundredths(1f);
                    return;
                }

                float wide = Math.Min(Math.Max(across - _less, Least) / across, 2.5f), line = Math.Min(Math.Max(trail - _less, LeastTrail) / across, 2.5f);
                float room = Math.Max(1f, Math.Max(wide, line / o.LocY));
                o.Trail *= Read(_runs, trail) * _trail;
                o.Pad = Hundredths(wide) + 256f * Hundredths(line) + 65536f * Hundredths(Read(_runs, across));
                o.Long *= room;
                o.Wide *= room;
                o.LocX *= room;
                o.LocY *= room;
            }

            private static float Hundredths(float value) => (int)(value * 100f + 0.5f);
        }
    }
}
