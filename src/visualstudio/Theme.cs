using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;

namespace Dspre.Viewer.VisualStudio
{
    /// <summary>VS Code theme colours for the panel, from Visual Studio's theme.</summary>
    internal static class Theme
    {
        private static readonly (string Name, ThemeResourceKey Key)[] Colours =
        {
            ("foreground", EnvironmentColors.ToolWindowTextColorKey),
            ("editor-background", EnvironmentColors.ToolWindowBackgroundColorKey),
            ("descriptionForeground", EnvironmentColors.SystemGrayTextColorKey),
            ("focusBorder", EnvironmentColors.SystemHighlightColorKey),
            ("panel-border", EnvironmentColors.ToolWindowBorderColorKey),
            ("textLink-foreground", EnvironmentColors.ControlLinkTextColorKey),
            ("editorLink-activeForeground", EnvironmentColors.ControlLinkTextColorKey),
            ("progressBar-background", EnvironmentColors.SystemHighlightColorKey),
            ("list-hoverBackground", EnvironmentColors.CommandBarMouseOverBackgroundBeginColorKey),
            ("input-background", CommonControlsColors.TextBoxBackgroundColorKey),
            ("input-foreground", CommonControlsColors.TextBoxTextColorKey),
            ("input-border", CommonControlsColors.TextBoxBorderColorKey),
            ("input-placeholderForeground", EnvironmentColors.SystemGrayTextColorKey),
            ("dropdown-background", CommonControlsColors.ComboBoxBackgroundColorKey),
            ("dropdown-foreground", CommonControlsColors.ComboBoxTextColorKey),
            ("dropdown-border", CommonControlsColors.ComboBoxBorderColorKey),
            ("editorHoverWidget-background", EnvironmentColors.ToolTipColorKey),
            ("editorHoverWidget-border", EnvironmentColors.ToolTipBorderColorKey),
        };

        // Visual Studio has no theme colour for these, so they follow VS Code's defaults.
        private static readonly Dictionary<string, (string Dark, string Light)> Fixed = new Dictionary<string, (string, string)>
        {
            ["errorForeground"] = ("#f48771", "#a1260d"),
            ["editorWarning-foreground"] = ("#cca700", "#bf8803"),
            ["inputValidation-errorBorder"] = ("#be1100", "#be1100"),
            ["inputValidation-warningBackground"] = ("#352a05", "#f6f5d2"),
        };

        /// <summary>A :root rule with every colour, plus the fonts.</summary>
        public static string Css()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Color background = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey);
            bool dark = background.GetBrightness() < 0.5;
            StringBuilder css = new StringBuilder(":root {");
            foreach ((string name, ThemeResourceKey key) in Colours)
                css.Append($" --vscode-{name}: {Hex(VSColorTheme.GetThemedColor(key))};");
            foreach (KeyValuePair<string, (string Dark, string Light)> c in Fixed)
                css.Append($" --vscode-{c.Key}: {(dark ? c.Value.Dark : c.Value.Light)};");
            css.Append(" --vscode-font-family: 'Segoe UI', sans-serif; --vscode-font-size: 12px;");
            css.Append(" --vscode-editor-font-family: 'Cascadia Mono', Consolas, monospace; }");
            return css.ToString();
        }

        private static string Hex(Color c) => c.A == 255
            ? $"#{c.R:x2}{c.G:x2}{c.B:x2}"
            : $"rgba({c.R},{c.G},{c.B},{(c.A / 255.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)})";
    }
}
