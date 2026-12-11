using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dspre.Viewer.Renderer
{
    /// <summary>One replacement, by UTF-16 offsets as both editors count them.</summary>
    internal sealed class TextEdit
    {
        public int Start { get; set; }
        public int End { get; set; }
        public string Text { get; set; }
    }

    /// <summary>Attribute values and grid sizes for one element.</summary>
    internal sealed class XamlChanges
    {
        public Dictionary<string, string> Attrs { get; set; }
        public List<string> Cols { get; set; }
        public List<string> Rows { get; set; }
    }

    /// <summary>Changes one element's attributes. Every other character stays as written.</summary>
    internal static class XamlEdit
    {
        private sealed class Attr
        {
            public string Name;
            public int Start;
            public int Before;
            public int ValueStart;
            public int ValueEnd;
            public string Value;
        }

        private sealed class Tag
        {
            public string Name;
            public int Start;
            public int Close;
            public int LastEnd;
            public bool SelfClosing;
            public List<Attr> Attrs = new List<Attr>();
        }

        private static readonly Regex TagName = new Regex(@"\G[\w.:-]+", RegexOptions.ECMAScript);
        private static readonly Regex AttrStart = new Regex(@"\G([\w.:-]+)\s*=\s*([""'])", RegexOptions.ECMAScript);

        /// <summary>Offset of a line and column, both counted from 1.</summary>
        public static int OffsetOf(string text, int line, int col)
        {
            // A byte order mark isn't a column.
            int at = text.Length > 0 && text[0] == '﻿' ? 1 : 0;
            for (int l = 1; l < line; l++)
            {
                at = text.IndexOf('\n', at) + 1;
                if (at == 0) return -1;
            }
            return at + col - 1;
        }

        // Renderer positions point at the tag name, not the <.
        private static Tag TagAt(string text, int nameAt)
        {
            if (nameAt < 1 || nameAt > text.Length || text[nameAt - 1] != '<') return null;
            Match name = TagName.Match(text, nameAt);
            if (!name.Success) return null;
            Tag tag = new Tag { Name = name.Value, Start = nameAt - 1 };
            int i = nameAt + tag.Name.Length;
            int lastEnd = i;
            while (true)
            {
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i >= text.Length) return null;
                if (string.CompareOrdinal(text, i, "/>", 0, 2) == 0 || text[i] == '>')
                {
                    tag.SelfClosing = text[i] == '/';
                    tag.Close = i + (tag.SelfClosing ? 2 : 1);
                    tag.LastEnd = lastEnd;
                    return tag;
                }
                Match m = AttrStart.Match(text, i);
                if (!m.Success) return null;
                int valueStart = m.Index + m.Length;
                int valueEnd = text.IndexOf(m.Groups[2].Value[0], valueStart);
                if (valueEnd < 0) return null;
                tag.Attrs.Add(new Attr
                {
                    Name = m.Groups[1].Value, Start = i, Before = lastEnd, ValueStart = valueStart, ValueEnd = valueEnd,
                    Value = Unescape(text.Substring(valueStart, valueEnd - valueStart)),
                });
                i = lastEnd = valueEnd + 1;
            }
        }

        private static string Unescape(string s) =>
            s.Replace("&quot;", "\"").Replace("&apos;", "'").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&");

        private static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace("\"", "&quot;");

        private static List<Tag> ChildrenOf(string text, Tag tag)
        {
            List<Tag> found = new List<Tag>();
            if (tag.SelfClosing) return found;
            int depth = 0;
            int i = tag.Close;
            while (i < text.Length)
            {
                int lt = text.IndexOf('<', i);
                if (lt < 0) break;
                if (string.CompareOrdinal(text, lt, "<!--", 0, 4) == 0)
                {
                    i = text.IndexOf("-->", lt, StringComparison.Ordinal) + 3;
                    if (i < 3) break;
                    continue;
                }
                if (string.CompareOrdinal(text, lt, "<![CDATA[", 0, 9) == 0)
                {
                    i = text.IndexOf("]]>", lt, StringComparison.Ordinal) + 3;
                    if (i < 3) break;
                    continue;
                }
                if (lt + 1 < text.Length && text[lt + 1] == '/')
                {
                    if (depth == 0) break;
                    depth--;
                    i = text.IndexOf('>', lt) + 1;
                    if (i == 0) break;
                    continue;
                }
                Tag child = TagAt(text, lt + 1);
                if (child == null)
                {
                    i = lt + 1;
                    continue;
                }
                if (depth == 0) found.Add(child);
                if (!child.SelfClosing) depth++;
                i = child.Close;
            }
            return found;
        }

        private sealed class Definitions
        {
            public Attr Attr;
            public List<Tag> Items;
            public string Size;
            public List<string> Sizes;
        }

        // Grid sizes as written: in the attribute, or as definition elements.
        private static Definitions DefinitionsOf(string text, Tag tag, string kind)
        {
            Attr attr = tag.Attrs.FirstOrDefault(a => a.Name == kind + "Definitions");
            if (attr != null) return new Definitions { Attr = attr, Sizes = attr.Value.Split(',').Select(s => s.Trim()).ToList() };
            Tag holder = ChildrenOf(text, tag).FirstOrDefault(c => c.Name == tag.Name + "." + kind + "Definitions");
            if (holder == null) return null;
            string size = kind == "Column" ? "Width" : "Height";
            List<Tag> items = ChildrenOf(text, holder).Where(c => c.Name == kind + "Definition").ToList();
            return new Definitions
            {
                Items = items, Size = size,
                Sizes = items.Select(c => c.Attrs.FirstOrDefault(a => a.Name == size)?.Value ?? "*").ToList(),
            };
        }

        /// <summary>The element's attributes and grid sizes as written.</summary>
        public static object Describe(string text, int line, int col)
        {
            Tag tag = TagAt(text, OffsetOf(text, line, col));
            if (tag == null) return null;
            Dictionary<string, string> attrs = new Dictionary<string, string>();
            foreach (Attr a in tag.Attrs) attrs[a.Name] = a.Value;
            return new
            {
                name = tag.Name, attrs,
                cols = DefinitionsOf(text, tag, "Column")?.Sizes,
                rows = DefinitionsOf(text, tag, "Row")?.Sizes,
            };
        }

        // One attribute set to a value, or removed when the value is empty.
        private static TextEdit AttributeEdit(string text, Tag tag, string name, string value)
        {
            Attr attr = tag.Attrs.FirstOrDefault(a => a.Name == name);
            if (attr != null)
            {
                if (string.IsNullOrEmpty(value)) return new TextEdit { Start = attr.Before, End = attr.ValueEnd + 1, Text = "" };
                return new TextEdit { Start = attr.ValueStart, End = attr.ValueEnd, Text = Escape(value) };
            }
            if (string.IsNullOrEmpty(value)) return null;
            string written = $"{name}=\"{Escape(value)}\"";
            Attr last = tag.Attrs.LastOrDefault();
            // Attributes written one per line get the new one on its own line too.
            int lineStart = last != null ? text.LastIndexOf('\n', last.Start) + 1 : 0;
            if (last != null && lineStart > tag.Start && text.Substring(lineStart, last.Start - lineStart).All(c => c == ' ' || c == '\t'))
            {
                string eol = text.Contains("\r\n") ? "\r\n" : "\n";
                return new TextEdit { Start = tag.LastEnd, End = tag.LastEnd, Text = eol + text.Substring(lineStart, last.Start - lineStart) + written };
            }
            return new TextEdit { Start = tag.LastEnd, End = tag.LastEnd, Text = " " + written };
        }

        private static IEnumerable<TextEdit> DefinitionEdits(string text, Tag tag, string kind, List<string> sizes)
        {
            Definitions defs = DefinitionsOf(text, tag, kind);
            if (defs == null) return Enumerable.Empty<TextEdit>();
            if (defs.Attr != null) return new[] { AttributeEdit(text, tag, kind + "Definitions", string.Join(",", sizes)) };
            return defs.Items.Select((item, i) =>
            {
                string size = i < sizes.Count ? sizes[i] : null;
                return size == defs.Sizes[i] ? null : AttributeEdit(text, item, defs.Size, size);
            });
        }

        /// <summary>Edits for the element at a line and column. Null when it isn't found.</summary>
        public static List<TextEdit> EditsFor(string text, int line, int col, XamlChanges changes)
        {
            Tag tag = TagAt(text, OffsetOf(text, line, col));
            if (tag == null) return null;
            List<TextEdit> edits = new List<TextEdit>();
            foreach (KeyValuePair<string, string> a in changes?.Attrs ?? new Dictionary<string, string>())
                edits.Add(AttributeEdit(text, tag, a.Key, a.Value));
            if (changes?.Cols != null) edits.AddRange(DefinitionEdits(text, tag, "Column", changes.Cols));
            if (changes?.Rows != null) edits.AddRange(DefinitionEdits(text, tag, "Row", changes.Rows));
            return edits.Where(e => e != null).ToList();
        }

        public static string Apply(string text, IEnumerable<TextEdit> edits)
        {
            foreach (TextEdit e in edits.OrderByDescending(e => e.Start)) text = text.Substring(0, e.Start) + e.Text + text.Substring(e.End);
            return text;
        }

        /// <summary>Where an attribute starts, as line and column from 1, or null.</summary>
        public static object AttributePosition(string text, int line, int col, string name)
        {
            Tag tag = TagAt(text, OffsetOf(text, line, col));
            Attr attr = tag?.Attrs.FirstOrDefault(a => a.Name == name);
            if (attr == null) return null;
            string before = text.Substring(0, attr.Start);
            return new { line = before.Count(c => c == '\n') + 1, col = attr.Start - before.LastIndexOf('\n') };
        }
    }
}
