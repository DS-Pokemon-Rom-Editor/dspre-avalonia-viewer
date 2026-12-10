using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Diagnostics;
using DSPRE;
using DSPRE.Avalonia.Gating;

namespace Dspre.Viewer.Renderer
{
    /// <summary>A part of the view that DSPRE shows or hides by a gate key.</summary>
    internal sealed class GatedPart
    {
        public int L { get; set; }
        public int C { get; set; }
        public string Name { get; set; }
        /// <summary>DSPRE's text for why the part is hidden.</summary>
        public string Why { get; set; }
        /// <summary>"beta", "hgEngine", or null for a switch the preview doesn't have.</summary>
        public string Toggle { get; set; }
        public bool Shown { get; set; }
        /// <summary>When DSPRE shows it, like "only on hg-engine folder projects".</summary>
        public string When { get; set; }
        /// <summary>What shows it in the preview while it is hidden.</summary>
        public string Show { get; set; }
    }

    /// <summary>
    /// Whether DSPRE opens the editor for the chosen dump, and which of its parts it hides.
    /// </summary>
    internal static class Availability
    {
        // Read the private Gates.All so lists added later are covered.
        private static readonly HiddenElement[] Lists = ReadLists();

        private static HiddenElement[] ReadLists()
        {
            if (typeof(Gates).GetField("All", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is HiddenElement[] lists) return lists;
            Console.Error.WriteLine("Gates.All not found, so gated parts aren't listed.");
            return Array.Empty<HiddenElement>();
        }

        // Editors whose check reads project files (and when), which the preview lacks.
        private static readonly Dictionary<string, Func<bool>> ReadsRom = new Dictionary<string, Func<bool>>
        {
            ["HpBarLayoutEditorView"] = () => true,
            ["FollowerTalkEditorView"] = () => RomInfo.GameFamily == RomInfo.GameFamilies.HGSS,
            ["MartEditorView"] = () => RomInfo.IsHGE,
        };

        public const string NeedsRom = "Opens only when the project has this editor's data. The preview has no ROM.";

        /// <summary>
        /// Why DSPRE doesn't open this editor here, or null when it does.
        /// <paramref name="depends"/> gets the switches that change whether it opens.
        /// </summary>
        public static string Closed(string viewClass, List<string> depends)
        {
            string key = viewClass?.Split('.').Last();
            if (string.IsNullOrEmpty(key)) return null;
            depends.AddRange(Lists.OfType<HiddenEditors>().Where(l => l.Entries.ContainsKey(key)).Select(l => ToggleOf(l.When))
                .Where(t => t != null));
            string rom = RomReason(key);
            // Check with hg-engine on and off, since it hides some editors and shows others.
            if (RomInfo.GameVersion == RomInfo.GameVersions.HeartGold)
            {
                bool on = RomInfo.IsHGE;
                DumpSwitches.SetHgEngine(!on);
                string other;
                try { other = RomReason(key); }
                finally { DumpSwitches.SetHgEngine(on); }
                if ((other == null) != (rom == null)) depends.Add("hgEngine");
            }
            HiddenElement hiding = Lists.OfType<HiddenEditors>().FirstOrDefault(l => l.Hides(key));
            if (hiding == null) return rom;
            string hidden = hiding.When == Condition.NoBeta
                ? "Beta editor, listed only when DSPRE starts with --beta."
                : ((HiddenEditors)hiding).WhyHidden(Gates.NameOf(key));
            return rom == null ? hidden : hidden + " " + rom;
        }

        private static string RomReason(string key)
        {
            string rom;
            try
            {
                rom = EditorAvailability.WhyNot(key);
            }
            catch (Exception e)
            {
                rom = "Availability check failed without a ROM: " + ViewRenderer.Describe(e);
            }
            return rom != null && ReadsRom.TryGetValue(key, out Func<bool> reads) && reads() ? NeedsRom : rom;
        }

        /// <summary>Every gated part, shown or hidden, including ones on unselected tabs.</summary>
        public static List<GatedPart> Parts(Control root)
        {
            List<GatedPart> parts = new List<GatedPart>();
            foreach (Control c in root.GetLogicalDescendants().OfType<Control>().Prepend(root))
            {
                string key = Gate.GetKey(c);
                if (string.IsNullOrEmpty(key)) continue;
                HiddenElement list = Lists.FirstOrDefault(l => l.Entries.ContainsKey(key));
                XamlSourceInfo info = XamlSourceInfo.GetXamlSourceInfo(c);
                parts.Add(new GatedPart
                {
                    L = info?.LineNumber ?? 0,
                    C = info?.LinePosition ?? 0,
                    Name = Gates.NameOf(key),
                    Why = list?.When.WhyHidden(Gates.NameOf(key)),
                    Toggle = list == null ? null : ToggleOf(list.When),
                    Shown = Gates.Shows(key),
                    When = list == null ? "always" : Phrases(list.When).When,
                    Show = list == null ? null : Phrases(list.When).Show,
                });
            }
            // Row templates repeat a part, so it is listed once, shown if any copy is.
            return parts.GroupBy(p => (p.L, p.C, p.Name))
                .Select(g => { GatedPart first = g.First(); first.Shown = g.Any(p => p.Shown); return first; }).ToList();
        }

        private static (string When, string Show) Phrases(Condition when) =>
            when == Condition.NoBeta ? ("only when DSPRE starts with --beta", "Tick Beta to show it.")
            : when == Condition.NoHgEngineFolder ? ("only on hg-engine folder projects", "Tick hg-engine to show it.")
            : when == Condition.HgEngineFolder ? ("only without hg-engine", "Untick hg-engine to show it.")
            : when == Condition.NotHgEngineBuild ? ("only on hg-engine ROMs", "Tick hg-engine to show it.")
            : when == Condition.NoHgeDev ? ("only when DSPRE starts with --hge-dev", null)
            : ("under another condition", null);

        private static string ToggleOf(Condition when) =>
            when == Condition.NoBeta ? "beta"
            : when == Condition.NoHgEngineFolder || when == Condition.HgEngineFolder || when == Condition.NotHgEngineBuild ? "hgEngine"
            : null;
    }
}
