using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace Dspre.Viewer.Renderer
{
    /// <summary>A click, wheel turn or key press on the drawn view, in picture pixels.</summary>
    internal sealed class InputEvent
    {
        public string Kind { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Dx { get; set; }
        public double Dy { get; set; }
        /// <summary>The browser's key name, like "a", "Enter" or "ArrowLeft".</summary>
        public string Key { get; set; }
        public bool Ctrl { get; set; }
        public bool Shift { get; set; }
        public bool Alt { get; set; }
    }

    /// <summary>
    /// Passes input to the drawn window, and keeps tabs, expanders and scrolling across redraws.
    /// </summary>
    internal static class Interaction
    {
        public static void Apply(TopLevel window, InputEvent e)
        {
            RawInputModifiers mods = (e.Ctrl ? RawInputModifiers.Control : 0) | (e.Shift ? RawInputModifiers.Shift : 0)
                | (e.Alt ? RawInputModifiers.Alt : 0);
            Point at = new Point(e.X, e.Y);
            switch (e.Kind)
            {
                case "click":
                    window.MouseMove(at, mods);
                    window.MouseDown(at, MouseButton.Left, mods);
                    window.MouseUp(at, MouseButton.Left, mods);
                    break;
                case "wheel":
                    window.MouseMove(at, mods);
                    window.MouseWheel(at, new Vector(e.Dx, e.Dy), mods);
                    break;
                case "key":
                    Key key = KeyOf(e.Key);
                    if (key != Key.None)
                    {
                        window.KeyPress(key, mods, PhysicalKey.None, e.Key);
                        window.KeyRelease(key, mods, PhysicalKey.None, e.Key);
                    }
                    // Typed characters reach text boxes as text input, not as keys.
                    if (e.Key?.Length == 1 && !e.Ctrl && !e.Alt) window.KeyTextInput(e.Key);
                    break;
            }
        }

        private static Key KeyOf(string name)
        {
            if (string.IsNullOrEmpty(name)) return Key.None;
            if (name.Length == 1)
            {
                char c = char.ToUpperInvariant(name[0]);
                if (c >= 'A' && c <= 'Z') return Key.A + (c - 'A');
                if (c >= '0' && c <= '9') return Key.D0 + (c - '0');
                return c == ' ' ? Key.Space : Key.None;
            }
            return name switch
            {
                "Enter" => Key.Enter,
                "Backspace" => Key.Back,
                "Tab" => Key.Tab,
                "Escape" => Key.Escape,
                "Delete" => Key.Delete,
                "Home" => Key.Home,
                "End" => Key.End,
                "PageUp" => Key.PageUp,
                "PageDown" => Key.PageDown,
                "ArrowUp" => Key.Up,
                "ArrowDown" => Key.Down,
                "ArrowLeft" => Key.Left,
                "ArrowRight" => Key.Right,
                _ => Key.None,
            };
        }

        /// <summary>Chosen tabs, open expanders and scroll positions, by order in the view.</summary>
        internal sealed class State
        {
            private readonly Dictionary<string, int> _tabs = new Dictionary<string, int>();
            private readonly Dictionary<string, bool> _expanders = new Dictionary<string, bool>();
            private readonly Dictionary<string, Vector> _scrolls = new Dictionary<string, Vector>();

            public static State Take(Window window)
            {
                State state = new State();
                // The logical tree holds every tab's content, whichever tab is chosen.
                List<ILogical> logical = window.GetLogicalDescendants().ToList();
                int i = 0;
                foreach (TabControl t in logical.OfType<TabControl>()) state._tabs["tab" + i++] = t.SelectedIndex;
                i = 0;
                foreach (Expander x in logical.OfType<Expander>()) state._expanders["exp" + i++] = x.IsExpanded;
                i = 0;
                foreach (ScrollViewer s in window.GetVisualDescendants().OfType<ScrollViewer>()) state._scrolls["scroll" + i++] = s.Offset;
                return state;
            }

            public void Apply(Window window, Action flush)
            {
                // Twice, for tabs inside tabs.
                for (int pass = 0; pass < 2; pass++)
                {
                    int i = 0;
                    foreach (TabControl t in window.GetLogicalDescendants().OfType<TabControl>().ToList())
                        if (_tabs.TryGetValue("tab" + i++, out int index) && index >= 0 && index < t.ItemCount) t.SelectedIndex = index;
                    i = 0;
                    foreach (Expander x in window.GetLogicalDescendants().OfType<Expander>().ToList())
                        if (_expanders.TryGetValue("exp" + i++, out bool open)) x.IsExpanded = open;
                    flush();
                }
                int n = 0;
                foreach (ScrollViewer s in window.GetVisualDescendants().OfType<ScrollViewer>().ToList())
                    if (_scrolls.TryGetValue("scroll" + n++, out Vector offset)) s.Offset = offset;
                flush();
            }
        }
    }
}
