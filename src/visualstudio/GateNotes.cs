using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Utilities;

namespace Dspre.Viewer.VisualStudio
{
    /// <summary>A note shown after the end of a line, with DSPRE's reason as its tooltip.</summary>
    internal sealed class GateNote
    {
        public int Line { get; set; }
        public string Text { get; set; }
        public string Tip { get; set; }
    }

    /// <summary>Line notes for gated parts, by file, set after each drawing.</summary>
    internal static class GateNotes
    {
        private static readonly Dictionary<string, List<GateNote>> ByFile = new Dictionary<string, List<GateNote>>(StringComparer.OrdinalIgnoreCase);

        public static event Action<string> Changed;

        public static void Set(string file, List<GateNote> notes)
        {
            if (file == null) return;
            if (notes == null || notes.Count == 0) ByFile.Remove(file);
            else ByFile[file] = notes;
            Changed?.Invoke(file);
        }

        public static void Clear()
        {
            List<string> files = new List<string>(ByFile.Keys);
            ByFile.Clear();
            foreach (string f in files) Changed?.Invoke(f);
        }

        public static List<GateNote> For(string file) => file != null && ByFile.TryGetValue(file, out List<GateNote> n) ? n : null;
    }

    [Export(typeof(IWpfTextViewCreationListener))]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class GateNotesListener : IWpfTextViewCreationListener
    {
        [Export(typeof(AdornmentLayerDefinition))]
        [Name("DspreGateNotes")]
        [Order(After = PredefinedAdornmentLayers.Text)]
        public AdornmentLayerDefinition Layer = null;

        [Import]
        internal ITextDocumentFactoryService Documents = null;

        public void TextViewCreated(IWpfTextView view)
        {
            if (!Documents.TryGetTextDocument(view.TextBuffer, out ITextDocument doc)) return;
            if (!doc.FilePath.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase)) return;
            GateNotesAdornment adornment = new GateNotesAdornment(view, doc);
            view.Closed += (s, e) => adornment.Detach();
        }
    }

    internal sealed class GateNotesAdornment
    {
        private readonly IWpfTextView _view;
        private readonly ITextDocument _doc;
        private readonly IAdornmentLayer _layer;

        public GateNotesAdornment(IWpfTextView view, ITextDocument doc)
        {
            _view = view;
            _doc = doc;
            _layer = view.GetAdornmentLayer("DspreGateNotes");
            _view.LayoutChanged += OnLayoutChanged;
            GateNotes.Changed += OnNotesChanged;
            Draw();
        }

        public void Detach()
        {
            _view.LayoutChanged -= OnLayoutChanged;
            GateNotes.Changed -= OnNotesChanged;
        }

        private void OnLayoutChanged(object sender, TextViewLayoutChangedEventArgs e) => Draw();

        private void OnNotesChanged(string file)
        {
            if (string.Equals(file, _doc.FilePath, StringComparison.OrdinalIgnoreCase)) Draw();
        }

        private void Draw()
        {
            _layer.RemoveAllAdornments();
            List<GateNote> notes = GateNotes.For(_doc.FilePath);
            if (notes == null || _view.IsClosed) return;
            ITextSnapshot snapshot = _view.TextSnapshot;
            Brush brush = (Brush)_view.FormattedLineSource?.DefaultTextProperties.ForegroundBrush ?? Brushes.Gray;
            foreach (GateNote note in notes)
            {
                if (note.Line < 1 || note.Line > snapshot.LineCount) continue;
                ITextSnapshotLine line = snapshot.GetLineFromLineNumber(note.Line - 1);
                IWpfTextViewLine shown = _view.TextViewLines.GetTextViewLineContainingBufferPosition(line.End);
                if (shown == null || shown.VisibilityState == VisibilityState.Unattached) continue;
                TextBlock text = new TextBlock
                {
                    Text = note.Text, FontStyle = System.Windows.FontStyles.Italic, Foreground = brush, Opacity = 0.6,
                    ToolTip = note.Tip,
                };
                Canvas.SetLeft(text, shown.TextRight + 24);
                Canvas.SetTop(text, shown.TextTop);
                _layer.AddAdornment(AdornmentPositioningBehavior.TextRelative, new SnapshotSpan(line.End, 0), null, text, null);
            }
        }
    }
}
