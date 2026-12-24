using System.Collections.Generic;
using System.Reflection;
using Sandbox.Graphics;
using Sandbox.Graphics.GUI;
using VRage.Utils;
using VRageMath;

namespace WeatherSurfaces
{
    internal sealed partial class WsMenu
    {
        /// <summary>
        /// The game's drop-down list, with a colour of its own for each name. The game draws all names in one colour, so with colours given they are taken
        /// out while it draws the box, the list and the bar, and are drawn here in the same places (MyGuiControlCombobox.DrawOpenedAreaItems, DrawSelectedItemText).
        /// Without colours, or where the game has changed and a field is missing, it is the game's own list.
        /// </summary>
        private sealed class TintedCombobox : MyGuiControlCombobox
        {
            private static readonly FieldInfo SelectedArea = Field("m_selectedItemArea"), OpenedArea = Field("m_openedItemArea"), First = Field("m_displayItemsStartIndex"),
                Last = Field("m_displayItemsEndIndex"), Bar = Field("m_showScrollBar"), Scale = Field("m_textScaleWithLanguage"),
                Over = Field("m_preselectedMouseOver"), Key = Field("m_preselectedKeyboardIndex");
            private const float ItemHeight = 0.03f;     // (what the game moves down for each name)
            private readonly Color[] _tints;
            private readonly List<string> _texts = new List<string>();

            public TintedCombobox(Color[] tints, Vector2 position, Vector2 size, int openAreaItemsCount, string toolTip, MyGuiDrawAlignEnum originAlign)
                : base(position: position, size: size, openAreaItemsCount: openAreaItemsCount, toolTip: toolTip, originAlign: originAlign)
            {
                _tints = SelectedArea != null && OpenedArea != null && First != null && Last != null && Bar != null && Scale != null && Over != null && Key != null ? tints : null;
            }

            private static FieldInfo Field(string name) => typeof(MyGuiControlCombobox).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

            public override void Draw(float transitionAlpha, float backgroundTransitionAlpha)
            {
                int count = GetItemsCount();
                if (_tints == null || count != _tints.Length)
                {
                    base.Draw(transitionAlpha, backgroundTransitionAlpha);
                    return;
                }

                _texts.Clear();
                for (int i = 0; i < count; i++)
                    _texts.Add(GetItemByIndex(i).Value.ToString());
                try
                {
                    for (int i = 0; i < count; i++)
                        GetItemByIndex(i).Value.Clear();
                    base.Draw(transitionAlpha, backgroundTransitionAlpha);
                }
                finally
                {
                    for (int i = 0; i < count; i++)
                        GetItemByIndex(i).Value.Clear().Append(_texts[i]);
                }

                Vector2 corner = GetPositionAbsoluteTopLeft();
                float scale = (float)Scale.GetValue(this);
                const string font = "White";     // (the game's own fonts for lists are blue in themselves, and would colour every tint)
                int chosen = GetSelectedIndex();
                if (chosen >= 0 && chosen < count)
                {
                    var area = (RectangleF)SelectedArea.GetValue(this);
                    area.Position += corner;
                    using (MyGuiManager.UsingScissorRectangle(ref area))
                        MyGuiManager.DrawString(font, _texts[chosen], area.Position + new Vector2(0f, area.Size.Y * 0.5f), scale,
                            ApplyColorMaskModifiers(_tints[chosen].ToVector4(), Enabled, transitionAlpha), MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
                }

                if (!IsOpen)
                    return;

                bool bar = (bool)Bar.GetValue(this);
                int from = bar ? (int)First.GetValue(this) : 0, to = bar ? (int)Last.GetValue(this) : count;
                object over = Over.GetValue(this);
                var key = (int?)Key.GetValue(this);
                var list = (RectangleF)OpenedArea.GetValue(this);
                list.Position += corner;
                Vector2 at = list.Position + new Vector2(0f, 0.0035f);
                using (MyGuiManager.UsingScissorRectangle(ref list))
                {
                    for (int i = from; i < to && i < count; i++, at.Y += ItemHeight)
                    {
                        // (The one under the mouse a little lighter: the game shows it by a lighter ground as well.)
                        Vector4 tint = _tints[i].ToVector4();
                        if (ReferenceEquals(over, GetItemByIndex(i)) || key == i)
                            tint = Vector4.Lerp(tint, Vector4.One, 0.35f);
                        MyGuiManager.DrawString(font, _texts[i], at, scale, ApplyColorMaskModifiers(tint, Enabled, transitionAlpha));
                    }
                }
            }
        }
    }
}
