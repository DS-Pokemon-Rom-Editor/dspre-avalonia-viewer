using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.Settings;
using Microsoft.VisualStudio.Settings;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Newtonsoft.Json.Linq;
using Task = System.Threading.Tasks.Task;

namespace Dspre.Viewer.VisualStudio
{
    /// <summary>Follows the open .axaml editor and draws it in the panel.</summary>
    internal sealed class Preview : IVsSelectionEvents, IDisposable
    {
        private const int TypingDelayMs = 250;
        private const string SettingsCollection = "DSPRE XAML Preview";
        private static readonly Dictionary<string, int[]> Sizes = new Dictionary<string, int[]>
        {
            ["view"] = new[] { 0, 0 }, ["small"] = new[] { 1100, 760 }, ["laptop"] = new[] { 1366, 768 }, ["full"] = new[] { 1920, 1080 },
        };

        private readonly AsyncPackage _package;
        private readonly RendererHost _host;
        private readonly Action<string> _log;
        private readonly DispatcherTimer _timer;
        private readonly WritableSettingsStore _store;
        private readonly IVsEditorAdaptersFactoryService _adapters;
        private readonly ITextDocumentFactoryService _documents;
        private readonly List<JToken> _inputs = new List<JToken>();
        private PreviewControl _control;
        private JObject _settings;
        private IWpfTextView _view;
        private string _file;
        private bool _busy;
        private bool _again;
        private bool _pageReady;
        private bool _paused;
        private string _dragged;
        private int _dragSeq;
        private (int Line, int Col)? _selected;
        private FileSystemWatcher _watcher;
        private string _watched;
        private uint _selectionCookie;

        /// <summary>An .axaml editor became the active document.</summary>
        public event Action AxamlOpened;

        public Preview(AsyncPackage package, RendererHost host, Action<string> log, IVsEditorAdaptersFactoryService adapters,
            ITextDocumentFactoryService documents)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _package = package;
            _host = host;
            _log = log;
            _adapters = adapters;
            _documents = documents;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TypingDelayMs) };
            _timer.Tick += (s, e) =>
            {
                _timer.Stop();
                _package.JoinableTaskFactory.RunAsync(RenderAsync).FileAndForget("dspre/preview/render");
            };
            _store = new ShellSettingsManager(package).GetWritableSettingsStore(SettingsScope.UserSettings);
            _settings = LoadSettings();
            _host.Exited += code => Status($"The preview stopped (exit code {code}). Details are in Output > DSPRE XAML Preview.", error: true);
            if (Package.GetGlobalService(typeof(SVsShellMonitorSelection)) is IVsMonitorSelection selection)
                selection.AdviseSelectionEvents(this, out _selectionCookie);
        }

        /// <summary>Starts the page in the tool window and follows the active editor.</summary>
        public async Task AttachAsync(PreviewControl control)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (_paused)
            {
                _paused = false;
                Schedule(0);
            }
            if (_control == control) return;
            _control = control;
            _pageReady = false;
            control.Received += m => _package.JoinableTaskFactory.RunAsync(() => ReceiveAsync(m)).FileAndForget("dspre/preview/receive");
            Microsoft.VisualStudio.PlatformUI.VSColorTheme.ThemeChanged += e => Post(new JObject { ["type"] = "theme", ["css"] = Theme.Css() });
            await control.StartAsync(Path.Combine(Path.GetDirectoryName(typeof(Preview).Assembly.Location), "media"), Theme.Css());
            FollowActiveEditor();
        }

        private JObject LoadSettings()
        {
            JObject defaults = new JObject
            {
                ["version"] = "HeartGold", ["language"] = "US", ["revision"] = null, ["hgEngine"] = false, ["beta"] = false,
                ["dark"] = true, ["size"] = "view", ["zoom"] = "fit", ["mouse"] = "pick",
            };
            try
            {
                if (_store.PropertyExists(SettingsCollection, "Settings"))
                    defaults.Merge(JObject.Parse(_store.GetString(SettingsCollection, "Settings")));
            }
            catch (Newtonsoft.Json.JsonException e) { _log("Saved preview settings couldn't be read: " + e.Message); }
            return defaults;
        }

        private void SaveSettings()
        {
            if (!_store.CollectionExists(SettingsCollection)) _store.CreateCollection(SettingsCollection);
            _store.SetString(SettingsCollection, "Settings", _settings.ToString(Newtonsoft.Json.Formatting.None));
        }

        private void Post(JObject message)
        {
            _package.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                _control?.Post(message);
            }).FileAndForget("dspre/preview/post");
        }

        private void Status(string text, bool busy = false, bool error = false) =>
            Post(new JObject { ["type"] = "status", ["text"] = text, ["busy"] = busy, ["error"] = error });

        // The DSPRE checkout a file belongs to: the folder holding DSPRE.Avalonia.
        private static string RootFor(string file)
        {
            for (string dir = Path.GetDirectoryName(file); dir != null; dir = Path.GetDirectoryName(dir))
                if (File.Exists(Path.Combine(dir, "DSPRE.Avalonia", "DSPRE.Avalonia.csproj"))) return dir;
            return null;
        }

        public void FollowActiveEditor()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (Package.GetGlobalService(typeof(SVsTextManager)) is IVsTextManager manager && manager.GetActiveView(1, null, out IVsTextView active) == 0)
                Follow(_adapters.GetWpfTextView(active));
        }

        private void Follow(IWpfTextView view)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (view == null || !_documents.TryGetTextDocument(view.TextBuffer, out ITextDocument doc)) return;
            if (!doc.FilePath.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase)) return;
            AxamlOpened?.Invoke();
            if (view == _view) return;
            if (_view != null)
            {
                _view.TextBuffer.Changed -= OnTextChanged;
                _view.Caret.PositionChanged -= OnCaretMoved;
                GateNotes.Set(_file, null);
            }
            _view = view;
            _file = doc.FilePath;
            _selected = null;
            _dragged = null;
            _inputs.Clear();
            view.TextBuffer.Changed += OnTextChanged;
            view.Caret.PositionChanged += OnCaretMoved;
            view.Closed += (s, e) => { if (_view == view) _view = null; };
            Schedule(0);
        }

        private void OnTextChanged(object sender, TextContentChangedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Schedule(TypingDelayMs);
        }

        private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e)
        {
            SnapshotPoint at = e.NewPosition.BufferPosition;
            ITextSnapshotLine line = at.GetContainingLine();
            Post(new JObject { ["type"] = "cursor", ["line"] = line.LineNumber + 1, ["col"] = at.Position - line.Start.Position + 1 });
        }

        private void Schedule(int delay)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_control == null || _view == null || _paused) return;
            _timer.Stop();
            _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, delay));
            _timer.Start();
        }

        private string Text => _view?.TextBuffer.CurrentSnapshot.GetText();

        private async Task RenderAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (_busy)
            {
                _again = true;
                return;
            }
            if (_view == null || _file == null || !_pageReady) return;
            string file = _file;
            string root = RootFor(file);
            if (root == null)
            {
                Status("This file isn't in a DSPRE checkout.", error: true);
                return;
            }
            _busy = true;
            try
            {
                if (!_host.Running || !string.Equals(_host.Root, root, StringComparison.OrdinalIgnoreCase))
                {
                    Status(_host.HasBuild(root) ? "Starting the preview" : "Building the preview for this DSPRE checkout. The first build takes about a minute.", busy: true);
                    JObject ready = await _host.EnsureAsync(root, line => Status(line, busy: true));
                    Post(new JObject { ["type"] = "dumps", ["dumps"] = ready["dumps"] });
                    // Catch changes made while Visual Studio was closed.
                    if (_host.SourceNewer(root)) Post(new JObject { ["type"] = "stale", ["stale"] = true });
                }
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                Watch(root);
                int[] size = Sizes.TryGetValue((string)_settings["size"] ?? "view", out int[] s) ? s : Sizes["view"];
                JArray input = new JArray(_inputs);
                _inputs.Clear();
                JObject request = new JObject
                {
                    ["path"] = file,
                    ["projectDir"] = Path.Combine(root, "DSPRE.Avalonia"),
                    ["xaml"] = _dragged ?? Text,
                    ["dumps"] = new JArray(DumpId()),
                    ["width"] = size[0], ["height"] = size[1],
                    ["dark"] = _settings["dark"], ["beta"] = _settings["beta"],
                    ["hgEngine"] = (bool)_settings["hgEngine"] && (string)_settings["version"] == "HeartGold",
                    ["dummyData"] = _host.DummyDataDir,
                };
                if (input.Count > 0) request["input"] = input;
                JObject reply = await _host.AskAsync(request);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (!string.IsNullOrEmpty((string)reply["notBuilt"])) Post(new JObject { ["type"] = "stale", ["stale"] = true });
                if (file == _file)
                {
                    Post(new JObject { ["type"] = "result", ["reply"] = reply, ["file"] = Path.GetFileName(file) });
                    if (reply["renders"] is JArray renders && renders.Count > 0) ShowNotes(renders[0]["gates"] as JArray);
                    await SendAttributesAsync();
                }
                Status("");
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                Status(e.Message, error: true);
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                _busy = false;
                if (_again)
                {
                    _again = false;
                    Schedule(0);
                }
            }
        }

        // Key of the dump matching the chosen game, language and revision, like "IPKE:0".
        private string DumpId()
        {
            string version = (string)_settings["version"], language = (string)_settings["language"];
            int? revision = (int?)_settings["revision"];
            List<JToken> same = _host.Dumps.Where(d => (string)d["version"] == version && (string)d["language"] == language).ToList();
            JToken match = same.FirstOrDefault(d => (int?)d["revision"] == revision) ?? same.LastOrDefault()
                ?? _host.Dumps.FirstOrDefault(d => (string)d["version"] == version && (string)d["language"] == "US")
                ?? _host.Dumps.FirstOrDefault(d => (string)d["version"] == version);
            return (string)match?["key"] ?? "IPKE:0";
        }

        /// <summary>Stops drawing and clears line notes while closed.</summary>
        public void Pause()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _paused = true;
            _timer.Stop();
            GateNotes.Set(_file, null);
        }

        private void ShowNotes(JArray gates)
        {
            List<GateNote> notes = new List<GateNote>();
            HashSet<int> lines = new HashSet<int>();
            foreach (JToken g in gates ?? new JArray())
            {
                int line = (int?)g["l"] ?? 0;
                if (line < 1 || !lines.Add(line)) continue;
                string name = (string)g["name"], when = (string)g["when"], show = (string)g["show"];
                notes.Add(new GateNote
                {
                    Line = line,
                    Text = (bool?)g["shown"] == true ? $"{name}: shown {when}." : $"{name}: hidden here, shown {when}. {show}".Trim(),
                    Tip = (string)g["why"] == null ? null : "DSPRE: " + (string)g["why"],
                });
            }
            GateNotes.Set(_file, notes);
        }

        private async Task RebuildAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            string root = _file == null ? null : RootFor(_file);
            if (root == null)
            {
                Status("Open a DSPRE .axaml file first.", error: true);
                return;
            }
            Status("Building the preview", busy: true);
            try
            {
                JObject ready = await _host.RestartAsync(root, line => Status(line, busy: true));
                Post(new JObject { ["type"] = "dumps", ["dumps"] = ready["dumps"] });
                Post(new JObject { ["type"] = "stale", ["stale"] = false });
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                Schedule(0);
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                Status(e.Message, error: true);
            }
        }

        public void Rebuild() => _package.JoinableTaskFactory.RunAsync(RebuildAsync).FileAndForget("dspre/preview/rebuild");

        private async Task ReceiveAsync(JObject m)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            switch ((string)m["type"])
            {
                case "ready":
                    _pageReady = true;
                    Post(new JObject { ["type"] = "settings", ["settings"] = _settings });
                    if (_host.Dumps.Count > 0) Post(new JObject { ["type"] = "dumps", ["dumps"] = _host.Dumps });
                    Schedule(0);
                    break;
                case "settings":
                    JObject changes = m["settings"] as JObject ?? new JObject();
                    _settings.Merge(changes);
                    SaveSettings();
                    Post(new JObject { ["type"] = "settings", ["settings"] = _settings });
                    // Zoom and click mode don't change the drawing.
                    if (changes.Properties().Any(p => p.Name != "zoom" && p.Name != "mouse")) Schedule(0);
                    break;
                case "reveal":
                    Reveal((int)m["line"], (int)m["col"]);
                    break;
                case "rebuild":
                    await RebuildAsync();
                    break;
                case "select":
                    int line = (int?)m["line"] ?? 0;
                    _selected = line > 0 ? (line, (int)m["col"]) : ((int, int)?)null;
                    await SendAttributesAsync();
                    break;
                case "drag":
                    await DragAsync((int)m["line"], (int)m["col"], m["changes"]);
                    break;
                case "change":
                    _dragged = null;
                    _dragSeq++;
                    await WriteAsync((int)m["line"], (int)m["col"], m["changes"]);
                    break;
                case "goto":
                    await GotoAsync((int)m["line"], (int)m["col"], (string)m["name"]);
                    break;
                case "input":
                    if (m["events"] is JArray events) _inputs.AddRange(events);
                    Schedule(0);
                    break;
                case "resource":
                    RevealResource((string)m["key"]);
                    break;
            }
        }

        // In the renderer so VS Code and Visual Studio share one copy.
        private Task<JObject> AskXamlAsync(string type, string text, JObject fields)
        {
            fields["type"] = type;
            fields["xaml"] = text;
            return _host.AskAsync(fields);
        }

        private async Task SendAttributesAsync()
        {
            if (_view == null || _selected == null) return;
            (int line, int col) = _selected.Value;
            try
            {
                JObject reply = await AskXamlAsync("describe", Text, new JObject { ["line"] = line, ["col"] = col });
                Post(new JObject { ["type"] = "attributes", ["line"] = line, ["col"] = col, ["found"] = reply["found"] });
            }
            catch (InvalidOperationException) { /* the renderer restarts, and the next drawing sends them again */ }
        }

        // Draws a dragged size before it is written. Replies after the drop are ignored.
        private async Task DragAsync(int line, int col, JToken changes)
        {
            if (_view == null) return;
            int seq = ++_dragSeq;
            try
            {
                JObject reply = await AskXamlAsync("edits", Text, new JObject { ["line"] = line, ["col"] = col, ["changes"] = changes });
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (seq != _dragSeq || reply["text"] == null || reply["text"].Type == JTokenType.Null) return;
                _dragged = (string)reply["text"];
                Schedule(0);
            }
            catch (InvalidOperationException) { /* the drop writes the file anyway */ }
        }

        private async Task GotoAsync(int line, int col, string name)
        {
            JToken at = null;
            if (!string.IsNullOrEmpty(name) && _view != null)
            {
                try { at = (await AskXamlAsync("position", Text, new JObject { ["line"] = line, ["col"] = col, ["name"] = name }))["at"]; }
                catch (InvalidOperationException) { /* go to the element instead */ }
            }
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            bool found = at != null && at.Type == JTokenType.Object;
            Reveal(found ? (int)at["line"] : line, found ? (int)at["col"] : col);
        }

        // One undoable edit of the file, touching only the changed attributes.
        private async Task WriteAsync(int line, int col, JToken changes)
        {
            IWpfTextView view = _view;
            if (view == null) return;
            // Typing during the round trip moves the offsets, so ask again.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ITextSnapshot snapshot = view.TextBuffer.CurrentSnapshot;
                JObject reply;
                try { reply = await AskXamlAsync("edits", snapshot.GetText(), new JObject { ["line"] = line, ["col"] = col, ["changes"] = changes }); }
                catch (InvalidOperationException e)
                {
                    Status(e.Message, error: true);
                    return;
                }
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (view.TextBuffer.CurrentSnapshot != snapshot) continue;
                if (!(reply["edits"] is JArray edits))
                {
                    Status("That element moved in the file. Click it again.", error: true);
                    return;
                }
                if (edits.Count == 0)
                {
                    Schedule(0);
                    return;
                }
                using (ITextEdit edit = view.TextBuffer.CreateEdit())
                {
                    foreach (JToken e in edits)
                    {
                        int start = (int)e["start"], end = (int)e["end"];
                        edit.Replace(new Span(start, end - start), (string)e["text"] ?? "");
                    }
                    edit.Apply();
                }
                return;
            }
            Status("The file kept changing. Drag again.", error: true);
        }

        private void Reveal(int line, int col)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            IWpfTextView view = _view;
            if (view == null) return;
            ITextSnapshot snapshot = view.TextSnapshot;
            ITextSnapshotLine at = snapshot.GetLineFromLineNumber(Math.Min(Math.Max(0, line - 1), snapshot.LineCount - 1));
            SnapshotPoint point = at.Start + Math.Min(Math.Max(0, col - 1), at.Length);
            VsShellUtilities.OpenDocument(_package, _file, Guid.Empty, out _, out _, out IVsWindowFrame frame);
            frame?.Show();
            view.Caret.MoveTo(point);
            view.ViewScroller.EnsureSpanVisible(new SnapshotSpan(point, 0), EnsureSpanVisibleOptions.AlwaysCenter);
            view.VisualElement.Focus();
        }

        // Opens where a resource key is defined, in any XAML file of the checkout.
        private void RevealResource(string key)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string root = _file == null ? null : RootFor(_file);
            if (root == null || string.IsNullOrEmpty(key)) return;
            Regex pattern = new Regex($"x:Key=\"{Regex.Escape(key)}\"");
            foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "DSPRE.Avalonia"), "*.axaml", SearchOption.AllDirectories))
            {
                if (Regex.IsMatch(file, @"[\\/](bin|obj)[\\/]")) continue;
                Match m = pattern.Match(File.ReadAllText(file));
                if (!m.Success) continue;
                VsShellUtilities.OpenDocument(_package, file, Guid.Empty, out _, out _, out IVsWindowFrame frame, out IVsTextView textView);
                frame?.Show();
                IWpfTextView view = textView == null ? null : _adapters.GetWpfTextView(textView);
                if (view != null)
                {
                    SnapshotPoint point = new SnapshotPoint(view.TextSnapshot, Math.Min(m.Index, view.TextSnapshot.Length));
                    view.Caret.MoveTo(point);
                    view.ViewScroller.EnsureSpanVisible(new SnapshotSpan(point, 0), EnsureSpanVisibleOptions.AlwaysCenter);
                }
                return;
            }
            Status($"No XAML file defines {key}.", error: true);
        }

        // Offers a rebuild when DSPRE's C# changes, from any editor, git or tool.
        private void Watch(string root)
        {
            if (string.Equals(_watched, root, StringComparison.OrdinalIgnoreCase)) return;
            _watcher?.Dispose();
            _watched = root;
            _watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName };
            void Changed(string full)
            {
                string rel = full.Substring(root.Length).TrimStart('\\', '/');
                if (!Regex.IsMatch(rel, @"^(DSPRE\.Avalonia|DSPRE\.Core)[\\/]", RegexOptions.IgnoreCase)) return;
                if (!Regex.IsMatch(rel, @"\.(cs|csproj)$", RegexOptions.IgnoreCase) || Regex.IsMatch(rel, @"[\\/](bin|obj)[\\/]", RegexOptions.IgnoreCase)) return;
                Post(new JObject { ["type"] = "stale", ["stale"] = true });
            }
            _watcher.Changed += (s, e) => Changed(e.FullPath);
            _watcher.Created += (s, e) => Changed(e.FullPath);
            _watcher.Deleted += (s, e) => Changed(e.FullPath);
            _watcher.Renamed += (s, e) => Changed(e.FullPath);
            _watcher.EnableRaisingEvents = true;
        }

        public int OnSelectionChanged(IVsHierarchy pHierOld, uint itemidOld, IVsMultiItemSelect pMISOld, ISelectionContainer pSCOld,
            IVsHierarchy pHierNew, uint itemidNew, IVsMultiItemSelect pMISNew, ISelectionContainer pSCNew) => VSConstants.S_OK;

        public int OnElementValueChanged(uint elementid, object varValueOld, object varValueNew)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (elementid == (uint)VSConstants.VSSELELEMID.SEID_DocumentFrame && varValueNew is IVsWindowFrame frame)
            {
                IVsTextView text = VsShellUtilities.GetTextView(frame);
                if (text != null) Follow(_adapters.GetWpfTextView(text));
            }
            return VSConstants.S_OK;
        }

        public int OnCmdUIContextChanged(uint dwCmdUICookie, int fActive) => VSConstants.S_OK;

        public void Dispose()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_selectionCookie != 0 && Package.GetGlobalService(typeof(SVsShellMonitorSelection)) is IVsMonitorSelection selection)
                selection.UnadviseSelectionEvents(_selectionCookie);
            _watcher?.Dispose();
            GateNotes.Clear();
            _host.Dispose();
        }
    }
}
