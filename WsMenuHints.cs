using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.Graphics;
using Sandbox.Graphics.GUI;
using VRageMath;

namespace WeatherSurfaces
{
    // The hints (tool tips) of every row and button of the menu, wrapped onto several lines. The game draws a hint as one line
    // as long as its text, and only moves it back from the screen's right edge: a long hint ran out of the screen on both sides,
    // at any resolution (the menu's measures follow the screen's height, so a 4K screen fits no more of it than a 1080p one).
    // So every hint is broken at spaces to a readable width, measured with the game's own font, and never wider or taller than
    // the screen it is drawn on (MyToolTips.Draw: what is still too large there runs off it).
    internal sealed partial class WsMenu
    {
        // How wide a hint's lines are at the most, in the menu's own measure (the 4:3 middle of the screen is 1 wide): about
        // sixty letters, a comfortable line to read, and a third of a 16:9 screen.
        internal const float HintWide = 0.40f;

        // The game's own size and font for a hint's text (MyToolTips.AddToolTip), and the room its box takes round the text and
        // keeps from the screen's edge (MyToolTips.Draw, MyGuiConstants.TOOLTIP_DISTANCE_FROM_BORDER).
        private const float HintScale = 0.7f, HintSmallest = 0.5f;
        private const string HintFont = "Blue";
        private static readonly Vector2 HintPad = new Vector2(0.005f, 0.002f);
        private const float HintBorder = 0.003f;

        // The screen the hints were last wrapped for (see HintScreen). When the screen changes while the menu is open the page
        // is laid out again, and its hints with it.
        private static Vector4 _hintRoomUsed;

        // What a hint's wrapping goes by: the room it has (both ways, in the menu's measure) and how large its letters are in that
        // measure. Two screens with the same room can still have letters of different sizes in it: 1024 x 768 and 1280 x 1024.
        internal static Vector4 HintScreen()
        {
            Vector2 room = HintRoom(), letters = Measure("abcdefghijklmnopqrstuvwxyz", Language());
            return new Vector4(room.X, room.Y, letters.X, letters.Y);
        }

        // (The game's letters are larger in some languages. Before a language is loaded it says 0: then as in English.)
        private static float Language()
        {
            float language = new MyColoredText(string.Empty, null, null, HintFont, 1f).ScaleWithLanguage;
            return language > 0f ? language : 1f;
        }

        // The room a hint's text has: the smaller of the two rectangles the game keeps a hint in (which one it uses depends on
        // a switch of its own), less the box's border and its distance from the screen's edge. Zero where the game has no
        // screen yet.
        internal static Vector2 HintRoom()
        {
            Rectangle full = MyGuiManager.GetFullscreenRectangle(), safe = MyGuiManager.GetSafeFullscreenRectangle();
            Vector2 a = Room(full), b = Room(safe);
            Vector2 room = Vector2.Min(a.X > 0f && a.Y > 0f ? a : b, b.X > 0f && b.Y > 0f ? b : a);
            room -= 2f * HintPad + new Vector2(2f * HintBorder);
            return room.X > 0f && room.Y > 0f ? room : Vector2.Zero;
        }

        private static Vector2 Room(Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0)
                return Vector2.Zero;
            Vector2 lt = MyGuiManager.GetNormalizedCoordinateFromScreenCoordinate(new Vector2(r.Left, r.Top));
            Vector2 rb = MyGuiManager.GetNormalizedCoordinateFromScreenCoordinate(new Vector2(r.Right, r.Bottom));
            return rb - lt;
        }

        // A hint for a control: the text wrapped to fit, at the game's own size, or smaller if it is still too tall for the screen
        // at the screen's full width.
        internal static MyToolTips WrappedHint(string text)
        {
            Vector2 room = HintRoom();
            float language = Language();
            Vector4 screen = HintScreen();
            _hintRoomUsed = screen;
            // (A page is laid out anew at every change of page: what was wrapped for this screen and language is kept.)
            if (screen != _wrappedFor)
            {
                Wrapped.Clear();
                _wrappedFor = screen;
            }
            KeyValuePair<string, float> kept;
            if (!Wrapped.TryGetValue(text, out kept))
            {
                kept = Fit(text, room, language);
                Wrapped[text] = kept;
            }
            var tips = new MyToolTips();
            tips.AddToolTip(kept.Key, kept.Value, HintFont);
            return tips;
        }

        private static readonly Dictionary<string, KeyValuePair<string, float>> Wrapped = new Dictionary<string, KeyValuePair<string, float>>();
        private static Vector4 _wrappedFor;

        // The text wrapped for the room, and the size of its letters.
        private static KeyValuePair<string, float> Fit(string text, Vector2 room, float language)
        {
            string wrapped = text;
            float scale = HintScale;
            for (; ; scale -= 0.05f)
            {
                float size = scale * language;
                // (No screen: wrapped to the usual width all the same.)
                float wide = room.X > 0f ? Math.Min(HintWide, room.X) : HintWide;
                wrapped = Wrap(text, size, wide);
                if (room.Y <= 0f)
                    break;
                // Too tall: wider lines, up to the screen's width, and only then smaller letters.
                while (Measure(wrapped, size).Y > room.Y && wide < room.X)
                {
                    wide = Math.Min(room.X, wide * 1.25f);
                    wrapped = Wrap(text, size, wide);
                }
                if (Measure(wrapped, size).Y <= room.Y || scale - 0.05f < HintSmallest - 1e-4f)
                    break;
            }
            return new KeyValuePair<string, float>(wrapped, scale);
        }

        // The text broken at spaces into lines no wider than `wide`, each paragraph (a line of its own in the text) by itself. A
        // single word wider than that stands on a line of its own.
        internal static string Wrap(string text, float size, float wide)
        {
            var all = new StringBuilder(text.Length + 16);
            string[] paragraphs = text.Replace("\r\n", "\n").Split('\n');
            var line = new StringBuilder();
            for (int p = 0; p < paragraphs.Length; p++)
            {
                if (p > 0)
                    all.Append('\n');
                line.Clear();
                foreach (string word in paragraphs[p].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.Length > 0)
                    {
                        int before = line.Length;
                        line.Append(' ').Append(word);
                        if (Measure(line.ToString(), size).X <= wide)
                            continue;
                        line.Length = before;
                        all.Append(line).Append('\n');
                        line.Clear();
                    }
                    line.Append(word);
                }
                all.Append(line);
            }
            return all.ToString();
        }

        private static Vector2 Measure(string text, float size) => MyGuiManager.MeasureString(HintFont, text, size);
    }
}
