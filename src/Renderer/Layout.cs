using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Diagnostics;
using Avalonia.Markup.Xaml.Diagnostics;

namespace Dspre.Viewer.Renderer
{
    /// <summary>A grid's rows and columns: each as written, and its drawn size.</summary>
    internal sealed class GridLines
    {
        public List<string> Cols { get; set; }
        public List<double> ColSizes { get; set; }
        public List<string> Rows { get; set; }
        public List<double> RowSizes { get; set; }
    }

    /// <summary>
    /// The layout values the size panel shows, each with where it comes from.
    /// </summary>
    internal static class Layout
    {
        private static readonly string[] Names =
        {
            "Width", "Height", "MinWidth", "MinHeight", "MaxWidth", "MaxHeight", "Margin", "Padding", "Spacing",
            "RowSpacing", "ColumnSpacing", "FontSize", "HorizontalAlignment", "VerticalAlignment",
            "HorizontalContentAlignment", "VerticalContentAlignment",
        };

        private static readonly AvaloniaProperty[] InGrid = { Grid.RowProperty, Grid.ColumnProperty, Grid.RowSpanProperty, Grid.ColumnSpanProperty };

        /// <summary>Name to [value, source]. Unset values have their default and "unset".</summary>
        public static Dictionary<string, string[]> Values(Control c)
        {
            Dictionary<string, string[]> found = new Dictionary<string, string[]>();
            foreach (string name in Names)
            {
                AvaloniaProperty property = AvaloniaPropertyRegistry.Instance.FindRegistered(c, name);
                if (property != null) Add(c, name, property, found);
            }
            if (c.Parent is Grid)
                foreach (AvaloniaProperty property in InGrid) Add(c, "Grid." + property.Name, property, found);
            if (c.Parent is DockPanel) Add(c, "DockPanel.Dock", DockPanel.DockProperty, found);
            return found;
        }

        /// <summary>The nearest XAML parent that has a line, as "line:column".</summary>
        public static string ParentKey(Control c)
        {
            for (StyledElement p = c.Parent; p != null; p = p.Parent)
                if (XamlSourceInfo.GetXamlSourceInfo(p) is XamlSourceInfo info) return info.LineNumber + ":" + info.LinePosition;
            return null;
        }

        public static GridLines Lines(Control c)
        {
            if (c is not Grid grid) return null;
            return new GridLines
            {
                Cols = grid.ColumnDefinitions.Select(d => Format(d.Width)).ToList(),
                ColSizes = grid.ColumnDefinitions.Select(d => System.Math.Round(d.ActualWidth, 1)).ToList(),
                Rows = grid.RowDefinitions.Select(d => Format(d.Height)).ToList(),
                RowSizes = grid.RowDefinitions.Select(d => System.Math.Round(d.ActualHeight, 1)).ToList(),
            };
        }

        private static void Add(Control c, string name, AvaloniaProperty property, Dictionary<string, string[]> found)
        {
            AvaloniaPropertyValue value = c.GetDiagnostic(property);
            found[name] = value.Priority == BindingPriority.Unset
                ? new[] { Format(c.GetValue(property)), "unset" }
                : new[] { Format(value.Value), Source(value.Priority) };
        }

        private static string Source(BindingPriority priority) => priority switch
        {
            BindingPriority.LocalValue => "local",
            BindingPriority.Style or BindingPriority.StyleTrigger => "style",
            BindingPriority.Template => "template",
            BindingPriority.Inherited => "inherited",
            BindingPriority.Animation => "animation",
            _ => priority.ToString(),
        };

        public static string Format(object value) => value switch
        {
            null => "",
            double d => Number(d),
            Thickness t when t.Left == t.Top && t.Top == t.Right && t.Right == t.Bottom => Number(t.Left),
            Thickness t when t.Left == t.Right && t.Top == t.Bottom => Number(t.Left) + "," + Number(t.Top),
            Thickness t => string.Join(",", Number(t.Left), Number(t.Top), Number(t.Right), Number(t.Bottom)),
            GridLength g when g.IsAuto => "Auto",
            GridLength g when g.IsStar => g.Value == 1 ? "*" : Number(g.Value) + "*",
            GridLength g => Number(g.Value),
            _ => System.Convert.ToString(value, CultureInfo.InvariantCulture),
        };

        private static string Number(double d) => double.IsNaN(d) ? "Auto" : d.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
