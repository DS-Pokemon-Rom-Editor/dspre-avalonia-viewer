using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;

namespace Dspre.Viewer.Renderer
{
    /// <summary>
    /// The resources of a file with nothing to draw, such as App.axaml, with swatches.
    /// </summary>
    internal static class ResourceSheet
    {
        public const string Note = "Nothing to draw here, so its resources are listed.";

        /// <summary>Null when the loaded root holds no resources.</summary>
        public static Control For(object loaded)
        {
            StackPanel sheet = new StackPanel { Margin = new Thickness(12), Spacing = 4 };
            IResourceDictionary resources;
            if (loaded is Application app)
            {
                // A dictionary has one owner, so it leaves the loaded app for the sheet.
                resources = app.Resources;
                app.Resources = new ResourceDictionary();
                sheet.Resources.MergedDictionaries.Add(resources);
            }
            else if (loaded is Styles styles)
            {
                resources = styles.Resources;
                sheet.Styles.Add(styles);
            }
            else if (loaded is ResourceDictionary dictionary)
            {
                resources = dictionary;
                sheet.Resources.MergedDictionaries.Add(dictionary);
            }
            else return null;

            ThemeVariant variant = Application.Current?.ActualThemeVariant ?? ThemeVariant.Default;
            List<object> found = new List<object>();
            Collect(resources, variant, found);
            if (found.Count == 0) return null;

            UniformGrid grid = new UniformGrid { Columns = 3 };
            foreach (object key in found.Distinct())
            {
                resources.TryGetResource(key, variant, out object value);
                grid.Children.Add(Row(key, value));
            }
            sheet.Children.Add(grid);
            return sheet;
        }

        // Merged files come in as plain dictionaries, so their keys join the file's own.
        private static void Collect(IResourceProvider provider, ThemeVariant variant, List<object> found)
        {
            if (provider is ResourceInclude include) provider = include.Loaded;
            if (provider is not ResourceDictionary dictionary) return;
            found.AddRange(dictionary.Keys);
            foreach (ThemeVariant theme in new[] { ThemeVariant.Default, variant })
                if (dictionary.ThemeDictionaries.TryGetValue(theme, out IThemeVariantProvider themed) && themed is ResourceDictionary inner)
                    found.AddRange(inner.Keys);
            foreach (IResourceProvider merged in dictionary.MergedDictionaries) Collect(merged, variant, found);
        }

        private static Control Row(object key, object value)
        {
            string name = key is Type type ? type.Name : key.ToString();
            DockPanel row = new DockPanel { Margin = new Thickness(0, 2, 12, 2) };
            Control sample = Sample(key, value, ref name);
            if (sample != null)
            {
                DockPanel.SetDock(sample, Dock.Left);
                row.Children.Add(sample);
            }
            row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            return row;
        }

        private static Control Sample(object key, object value, ref string name)
        {
            Border swatch = new Border { Width = 28, Height = 16, Margin = new Thickness(0, 0, 8, 0), BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray };
            switch (value)
            {
                case IBrush:
                    // Found through the sheet, so a colour the brush takes from elsewhere resolves.
                    swatch.Bind(Border.BackgroundProperty, swatch.GetResourceObservable(key));
                    return swatch;
                case Color color:
                    swatch.Background = new SolidColorBrush(color);
                    name += "  " + color;
                    return swatch;
                case ControlTheme theme:
                    return ThemeSample(key, theme);
                case null:
                    return null;
                default:
                    name += "  " + value;
                    return null;
            }
        }

        private static Control ThemeSample(object key, ControlTheme theme)
        {
            Type target = theme.TargetType;
            if (target == null || target.IsAbstract || typeof(TopLevel).IsAssignableFrom(target) || target.GetConstructor(Type.EmptyTypes) == null)
                return null;
            Control sample;
            try { sample = Activator.CreateInstance(target) as Control; }
            catch { return null; }
            if (sample == null) return null;
            sample.Bind(StyledElement.ThemeProperty, sample.GetResourceObservable(key));
            if (sample is ContentControl content) content.Content = target.Name;
            if (sample is TextBox box) box.Text = target.Name;
            if (sample is ItemsControl items) items.ItemsSource = new[] { "One", "Two" };
            sample.MaxHeight = 60;
            return new Border { Width = 160, Margin = new Thickness(0, 0, 8, 0), ClipToBounds = true, Child = sample };
        }
    }
}
