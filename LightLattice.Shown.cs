using System.Collections.Generic;

namespace WeatherSurfaces
{
    // "Grids with own light" on the PERFORMANCE page (PerfPage.Grids): which grids' lattices the game's lighting asks. Which are left out is said with the grids
    // (FallShadow.Grid.Beyond, RainStops.Rank). A grid that is left out goes over the same time as one that has just been worked out comes in, and is out of the shaders' list
    // when it is gone, which is what saves. What is known of it is kept up all the same: it is a small part of the cost, and so it is there at once when it is wanted again.
    internal static partial class LightLattice
    {
        private struct Showing
        {
            public float Part;      // 1: all of it is shown, 0: none
            public long Frame;      // the call of Lay it was last moved in (each grid is asked for several times in one)
        }

        private static readonly Dictionary<long, Showing> Shows = new Dictionary<long, Showing>();
        private static long _showFrame;

        // How far the grid of this number is shown in this frame, 0 to 1. (The land always is.)
        private static float Shown(Told told, int n)
        {
            if (n == Land || n >= told.Count)
                return 1f;
            FallShadow.Grid grid = told.Grids[n];
            bool known = Shows.TryGetValue(grid.Id, out Showing its);
            if (!known && !grid.Beyond)
                return 1f;
            if (!known)
                its = new Showing { Part = Now[n]?.Of[0]?.Ready > 0f || Now[n]?.Of[1]?.Ready > 0f ? 1f : 0f, Frame = -1 };
            if (its.Frame != _showFrame)
            {
                if (Shows.Count > 64)
                    Forget();
                float step = told.Seconds / FadeIn;
                its.Part = grid.Beyond ? System.Math.Max(its.Part - step, 0f) : System.Math.Min(its.Part + step, 1f);
                its.Frame = _showFrame;
                if (its.Part >= 1f && !grid.Beyond)
                {
                    Shows.Remove(grid.Id);
                    return 1f;
                }
                Shows[grid.Id] = its;
            }

            return its.Part * its.Part * (3f - 2f * its.Part);
        }

        // Grids that went while they were left out. (Not those of now: one of them forgotten would count as shown in full, and flash up.)
        private static void Forget()
        {
            var gone = new List<long>();
            foreach (KeyValuePair<long, Showing> one in Shows)
                if (one.Value.Frame < _showFrame - 1)
                    gone.Add(one.Key);
            foreach (long id in gone)
                Shows.Remove(id);
        }

        // When all else of the frame is worked out, the last word to the shaders that read: of the blocks of a grid that is not shown nobody need look out for near the others
        // either. (That looking is most of what a grid beside another costs. The points themselves have asked with all of them: the ship's shade on the deck stays.)
        private static void TellReaders(Told told)
        {
            uint gone = 0;
            for (int n = 0; n < told.Count && n < Land; n++)
                gone |= Now[n] != null && Shown(told, n) <= 0f ? 1u << n : 0u;
            if (gone == 0)
                return;
            for (int n = 0; n < Grids; n++)
                if (Now[n] != null)
                    Numbers[SizeAt + n].W = Now[n].Near & ~gone;
            _context.UpdateSubresource(Numbers, _numbers);
        }
    }
}
