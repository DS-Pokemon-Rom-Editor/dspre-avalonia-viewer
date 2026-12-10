using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DSPRE;

namespace Dspre.Viewer.Renderer
{
    internal sealed class XamlError
    {
        public int Line { get; set; }
        public int Col { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// One element of the XAML file as drawn. Short names keep the replies small.
    /// </summary>
    internal sealed class Element
    {
        public int L { get; set; }
        public int C { get; set; }
        public string T { get; set; }
        public string N { get; set; }
        public bool V { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        /// <summary>The parent element, as "line:column".</summary>
        public string P { get; set; }
        /// <summary>Layout values: name to [value, source].</summary>
        public Dictionary<string, string[]> S { get; set; }
        public GridLines G { get; set; }
    }

    internal sealed class RenderResult
    {
        public string Dump { get; set; }
        public string Png { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public long Ms { get; set; }
        public string Error { get; set; }
        public List<Element> Elements { get; set; }
        public bool DummyData { get; set; }
        /// <summary>No dummy-data entry, so values were filled by type.</summary>
        public bool Generic { get; set; }
        public List<string> DummyProblems { get; set; }
        public string Note { get; set; }
        /// <summary>Why DSPRE doesn't open this editor for the chosen dump and switches.</summary>
        public string Closed { get; set; }
        /// <summary>The switches that change whether DSPRE opens it: "beta", "hgEngine".</summary>
        public List<string> Depends { get; set; }
        public List<GatedPart> Gates { get; set; }
    }

    /// <summary>
    /// Compiles XAML text with Avalonia's runtime loader and draws it off screen.
    /// </summary>
    internal static class ViewRenderer
    {
        public const double DefaultWidth = 1100, DefaultHeight = 760;

        /// <summary>After a drawing throws, Avalonia may not draw again in this process.</summary>
        public static bool Tainted { get; private set; }

        // The last window drawn, kept open for input until the next drawing.
        private sealed class LiveView
        {
            public Window Window;
            public Control Control;
            public string Path;
            public string Key;
            public bool Running;
            public RenderResult Drawn;
        }

        private static LiveView _live;

        public static bool CanTakeInput(string key) => _live != null && _live.Key == key && _live.Window.IsVisible;

        /// <summary>Null when the XAML has errors, which go into <paramref name="errors"/>.</summary>
        public static RenderResult Render(string xaml, string path, string projectDir, double width, double height, List<XamlError> errors,
            string dummyDir = null, string key = null)
        {
            Stopwatch watch = Stopwatch.StartNew();
            // The answers to DSPRE's ROM reads are in place before its code runs while loading.
            DummyData dummy = DummyData.For(dummyDir);
            dummy?.WriteTexts();
            Host.HandlerErrors.Clear();
            DspreLog.Take();
            object loaded;
            string designNote = null;
            try
            {
                loaded = Load(xaml, path, projectDir, errors, designMode: true);
            }
            catch (Exception e)
            {
                List<XamlError> first = new List<XamlError>(errors);
                // The diagnostic handler and the exception can report the same error.
                foreach (XamlError found in ErrorsFrom(e))
                    if (!first.Any(x => x.Line == found.Line && x.Col == found.Col)) first.Add(found);
                if (first.Count == 0) first.Add(new XamlError { Message = Describe(e) });
                // Design data that can't be made only stops design mode. The dummy data still fills the view.
                errors.Clear();
                try
                {
                    loaded = Load(xaml, path, projectDir, new List<XamlError>(), designMode: false);
                    designNote = "Design data failed, drawn without it: " + first[0].Message;
                }
                catch
                {
                    // Last, without the view's own code, whose constructor can need a ROM.
                    string plain = WithoutCodeBehind(xaml, always: true);
                    try
                    {
                        if (plain == null) throw new InvalidOperationException();
                        loaded = Load(plain, path, projectDir, new List<XamlError>(), designMode: false);
                        designNote = "Code-behind and design data failed, drawn without them: " + first[0].Message;
                    }
                    catch
                    {
                        errors.AddRange(first);
                        return null;
                    }
                }
            }

            // Only after a good load, so a typo keeps the chosen tabs.
            Interaction.State state = null;
            if (_live != null && _live.Path == path && _live.Window.IsVisible)
            {
                try { state = Interaction.State.Take(_live.Window); }
                catch (Exception e) { Console.Error.WriteLine("Keeping tabs and scrolling failed: " + e.Message); }
            }
            CloseLive();

            Window window = null;
            bool keep = false;
            try
            {
                Control control = loaded as Control;
                if (control == null && !HasPreviewWith(loaded) && (control = ResourceSheet.For(loaded)) != null)
                    designNote = ResourceSheet.Note;
                control ??= PreviewWith(loaded) ?? throw new InvalidOperationException("The XAML root is not a control.");
                window = control as Window ?? new Window { Content = control };
                Size size = SizeFor(window, control, width, height);
                window.Width = size.Width;
                window.Height = size.Height;
                string missing = NotBuilt(xaml);
                if (missing != null) designNote = $"{missing} is drawn without its code. Rebuild to add it.";
                RenderResult result = new RenderResult { Note = designNote, DummyProblems = new List<string>() };
                // A view loaded without its code-behind is a plain control. Its x:Class still names its entry.
                string rootView = System.Text.RegularExpressions.Regex.Match(xaml, @"\sx:Class=""([^""]+)""").Groups[1].Value;
                if (control.GetType().FullName != rootView && rootView.Length > 0 && result.Note == null)
                    result.Note = "Drawn without the code-behind.";
                // Filled before the view shows, so every binding starts from the dummy data.
                object vm = Design.GetDataContext(control);
                if (dummy != null) result.DummyProblems.AddRange(dummy.ReadProblems);
                bool filled = dummy != null && dummy.Has(rootView);
                // A "live" entry runs the view as in DSPRE, so its tabs set themselves up on first show.
                bool running = filled && dummy.IsLive(rootView);
                if (running) DumpSwitches.SetDesignMode(false);
                result.Depends = new List<string>();
                result.Closed = Availability.Closed(rootView, result.Depends);
                if (filled) vm = dummy.Fill(rootView, vm, result.DummyProblems);
                result.DummyData = filled;
                if (!filled && rootView.Length > 0 && missing == null)
                {
                    vm = Generic.Fill(vm, xaml, dummy == null ? null : dummy.FirstIcon);
                    result.Generic = vm != null;
                }
                object context = filled ? dummy.Use(rootView, vm) : vm;
                try
                {
                    if (context != null) control.DataContext = context;
                }
                catch (Exception e) when (result.Generic)
                {
                    // Fall back to no data if generic values throw.
                    result.DummyProblems.Add("Generic data failed, drawn without it: " + Describe(e));
                    result.Generic = false;
                    vm = context = null;
                    control.DataContext = null;
                }
                if (filled) dummy.FillView(rootView, control, result.DummyProblems);
                window.Show();
                Flush();
                // At its own size, the resource list runs past the default height.
                if (designNote == ResourceSheet.Note && height <= 0)
                {
                    control.Measure(new Size(window.Width, double.PositiveInfinity));
                    window.Height = Math.Max(window.Height, control.DesiredSize.Height);
                    Flush();
                }
                if (filled && vm != null)
                {
                    // A drop-down writes "nothing chosen" back before its list arrives, so the values go in again.
                    dummy.Fill(rootView, vm, new List<string>(), make: false);
                    RaiseAllChanged(vm);
                    if (context != vm && context != null) RaiseAllChanged(context);
                    Flush();
                }
                else if (result.Generic)
                {
                    RaiseAllChanged(vm);
                    Flush();
                }
                state?.Apply(window, Flush);
                Capture(window, control, result);
                result.DummyProblems.AddRange(Host.HandlerErrors);
                result.DummyProblems.AddRange(DspreLog.Take());
                result.Ms = watch.ElapsedMilliseconds;
                _live = new LiveView { Window = window, Control = control, Path = path, Key = key, Running = running, Drawn = result };
                keep = true;
                return result;
            }
            catch (Exception e)
            {
                if (window?.IsVisible == true) Tainted = true;
                return new RenderResult { Error = Describe(e), Ms = watch.ElapsedMilliseconds, DummyProblems = DummyData.For(dummyDir)?.ReadProblems };
            }
            finally
            {
                if (!keep)
                {
                    window?.Close();
                    Flush();
                }
                DumpSwitches.SetDesignMode(true);
            }
        }

        /// <summary>
        /// Passes input to the last drawing and draws it again. Null when its window closed itself.
        /// </summary>
        public static RenderResult Input(List<InputEvent> events)
        {
            Stopwatch watch = Stopwatch.StartNew();
            LiveView live = _live;
            Host.HandlerErrors.Clear();
            DspreLog.Take();
            RenderResult result = new RenderResult
            {
                Note = live.Drawn.Note, DummyData = live.Drawn.DummyData, Generic = live.Drawn.Generic, Closed = live.Drawn.Closed, Depends = live.Drawn.Depends,
                DummyProblems = new List<string>(),
            };
            if (live.Running) DumpSwitches.SetDesignMode(false);
            try
            {
                foreach (InputEvent e in events)
                {
                    // A handler that throws is reported like one that fails while drawing.
                    try { Interaction.Apply(live.Window, e); }
                    catch (Exception x) { result.DummyProblems.Add("DSPRE code: " + Describe(x)); }
                    Flush();
                }
            }
            finally
            {
                DumpSwitches.SetDesignMode(true);
                // DSPRE may have saved into the dummy archive files.
                DummyData.Forget();
            }
            if (!live.Window.IsVisible)
            {
                _live = null;
                return null;
            }
            try
            {
                Capture(live.Window, live.Control, result);
            }
            catch (Exception e)
            {
                Tainted = true;
                CloseLive();
                return new RenderResult { Error = Describe(e), Ms = watch.ElapsedMilliseconds };
            }
            result.DummyProblems.AddRange(Host.HandlerErrors);
            result.DummyProblems.AddRange(DspreLog.Take());
            result.Ms = watch.ElapsedMilliseconds;
            return result;
        }

        private static void CloseLive()
        {
            if (_live == null) return;
            Window window = _live.Window;
            _live = null;
            try
            {
                window.Close();
                Flush();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Closing the last drawing failed: " + e.Message);
            }
        }

        private static void Capture(Window window, Control control, RenderResult result)
        {
            using (Bitmap frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No frame was drawn."))
            using (MemoryStream png = new MemoryStream())
            {
                frame.Save(png, PngBitmapEncoderOptions.Default);
                result.Png = Convert.ToBase64String(png.ToArray());
                result.Width = frame.PixelSize.Width;
                result.Height = frame.PixelSize.Height;
            }
            result.Elements = ElementsOf(window);
            result.Gates = Availability.Parts(control);
        }

        // A style or resource file is drawn inside its Design.PreviewWith control.
        private static Control PreviewWith(object loaded) =>
            typeof(Design).GetMethod("CreatePreviewWithControl", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Static)?.Invoke(null, new[] { loaded }) as Control;

        // Avalonia draws a placeholder text for a file without one.
        private static bool HasPreviewWith(object loaded) => loaded switch
        {
            ResourceDictionary dictionary => Design.GetPreviewWith(dictionary) != null,
            Avalonia.Styling.IStyle style => Design.GetPreviewWith(style) != null,
            AvaloniaObject other => Design.GetPreviewWith(other) != null,
            _ => false,
        };

        // PropertyChanged with no name: every binding on the object reads again.
        private static void RaiseAllChanged(object vm)
        {
            for (Type t = vm.GetType(); t != null; t = t.BaseType)
            {
                System.Reflection.FieldInfo handler = t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly)
                    .FirstOrDefault(f => f.FieldType == typeof(System.ComponentModel.PropertyChangedEventHandler));
                if (handler?.GetValue(vm) is System.ComponentModel.PropertyChangedEventHandler h)
                {
                    h(vm, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));
                    return;
                }
            }
        }

        /// <summary>The x:Class name when DSPRE's build has no such class, or null.</summary>
        public static string NotBuilt(string xaml)
        {
            System.Text.RegularExpressions.Match cls = System.Text.RegularExpressions.Regex.Match(xaml ?? "", @"\sx:Class=""([^""]+)""");
            return cls.Success && typeof(AvaloniaApp).Assembly.GetType(cls.Groups[1].Value) == null
                ? cls.Groups[1].Value.Split('.').Last() : null;
        }

        /// <summary>
        /// Turns the view into its base control, without x:Class or handlers. Null if not needed.
        /// </summary>

        public static string WithoutCodeBehind(string xaml, bool always = false)
        {
            System.Text.RegularExpressions.Match cls = System.Text.RegularExpressions.Regex.Match(xaml, @"\sx:Class=""([^""]+)""");
            if (!cls.Success) return null;
            Type type = typeof(AvaloniaApp).Assembly.GetType(cls.Groups[1].Value);
            // A view added since the last build has no handlers to drop yet.
            if (type != null && !always && type.GetConstructor(Type.EmptyTypes) != null) return null;
            // Handlers can sit in a DSPRE base view too.
            HashSet<string> handlers = new HashSet<string>();
            for (Type t = type; t != null && t.Assembly == type.Assembly; t = t.BaseType)
                handlers.UnionWith(t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly).Select(m => m.Name));
            string text = xaml.Remove(cls.Index, cls.Length).Insert(cls.Index, new string(' ', cls.Length));
            // Blanked, not removed, so lines and columns still match the editor.
            return System.Text.RegularExpressions.Regex.Replace(text, @"\s[\w.:]+=""([A-Za-z_][A-Za-z0-9_]*)""",
                m => handlers.Contains(m.Groups[1].Value) ? new string(' ', m.Length) : m.Value);
        }

        private static object Load(string xaml, string path, string projectDir, List<XamlError> errors, bool designMode)
        {
            // The app's own class would run DSPRE's start-up, so App.axaml loads as a plain Application.
            bool app = System.Text.RegularExpressions.Regex.IsMatch(xaml, @"<Application[\s>]");
            xaml = WithoutCodeBehind(xaml, always: app) ?? xaml;
            // The runtime loader can't merge files at build time. Padded, so columns still match.
            xaml = System.Text.RegularExpressions.Regex.Replace(xaml, @"<(/?)MergeResourceInclude\b", "<$1ResourceInclude     ");
            string relative = projectDir != null && path != null
                ? "/" + Path.GetRelativePath(projectDir, path).Replace('\\', '/')
                : "/" + Path.GetFileName(path ?? "View.axaml");
            using MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(xaml));
            RuntimeXamlLoaderDocument document = new RuntimeXamlLoaderDocument(new Uri("avares://DSPRE.Avalonia" + relative), stream) { Document = path };
            return AvaloniaRuntimeXamlLoader.Load(document, new RuntimeXamlLoaderConfiguration
            {
                LocalAssembly = typeof(AvaloniaApp).Assembly,
                DesignMode = designMode,
                UseCompiledBindingsByDefault = true,
                CreateSourceInfo = true,
                DiagnosticHandler = d =>
                {
                    if (d.Severity >= RuntimeXamlDiagnosticSeverity.Error)
                        errors.Add(new XamlError { Line = d.LineNumber ?? 0, Col = d.LinePosition ?? 0, Message = d.Title });
                    return d.Severity;
                },
            });
        }

        private static Size SizeFor(Window window, Control control, double width, double height)
        {
            if (width > 0 && height > 0) return new Size(width, height);
            double w = Design.GetWidth(control), h = Design.GetHeight(control);
            if (double.IsNaN(w) || w <= 0) w = window.Width;
            if (double.IsNaN(h) || h <= 0) h = window.Height;
            if (double.IsNaN(w) || w <= 0) w = DefaultWidth;
            if (double.IsNaN(h) || h <= 0) h = DefaultHeight;
            return new Size(w, h);
        }

        private static List<Element> ElementsOf(Window window)
        {
            List<Element> elements = new List<Element>();
            foreach (Control c in window.GetVisualDescendants().OfType<Control>().Prepend(window))
            {
                XamlSourceInfo info = XamlSourceInfo.GetXamlSourceInfo(c);
                if (info == null) continue;
                Element e = new Element
                {
                    L = info.LineNumber, C = info.LinePosition, T = c.GetType().Name, N = c.Name,
                    P = Layout.ParentKey(c), S = Layout.Values(c), G = Layout.Lines(c),
                };
                Point? origin = c.TranslatePoint(new Point(0, 0), window);
                e.V = c.IsEffectivelyVisible && origin != null && c.Bounds.Width > 0 && c.Bounds.Height > 0;
                if (origin is Point o)
                {
                    e.X = Math.Round(o.X, 1);
                    e.Y = Math.Round(o.Y, 1);
                    e.W = Math.Round(c.Bounds.Width, 1);
                    e.H = Math.Round(c.Bounds.Height, 1);
                }
                elements.Add(e);
            }
            return elements;
        }

        // Avalonia's XAML exceptions carry LineNumber and LinePosition, sometimes several in one.
        private static List<XamlError> ErrorsFrom(Exception e)
        {
            List<XamlError> found = new List<XamlError>();
            Stack<Exception> todo = new Stack<Exception>();
            todo.Push(e);
            while (todo.Count > 0)
            {
                Exception x = todo.Pop();
                if (x is AggregateException a) foreach (Exception inner in a.InnerExceptions) todo.Push(inner);
                else if (x is TargetInvocationException && x.InnerException != null) todo.Push(x.InnerException);
                int line = IntProperty(x, "LineNumber"), col = IntProperty(x, "LinePosition");
                if (line > 0) found.Add(new XamlError { Line = line, Col = col, Message = FirstLine(x.Message) });
            }
            return found;
        }

        private static int IntProperty(object o, string name) =>
            o.GetType().GetProperty(name)?.GetValue(o) is int n ? n : 0;

        /// <summary>The message and the first frame in DSPRE's own code.</summary>
        public static string Describe(Exception e)
        {
            Exception root = e is TargetInvocationException && e.InnerException != null ? e.GetBaseException() : e;
            List<string> frames = (root.StackTrace ?? "").Split('\n').Select(s => s.Trim())
                .Where(s => s.StartsWith("at DSPRE", StringComparison.Ordinal)).Take(3).Select(ShortFrame).ToList();
            return $"{root.GetType().Name}: {FirstLine(root.Message)}" + (frames.Count == 0 ? "" : $" ({string.Join(" < ", frames)})");
        }

        private static string ShortFrame(string frame)
        {
            int inAt = frame.IndexOf(" in ", StringComparison.Ordinal);
            string method = inAt < 0 ? frame : frame.Substring(0, inAt);
            int line = frame.LastIndexOf(":line ", StringComparison.Ordinal);
            string file = inAt < 0 ? "" : Path.GetFileName(frame.Substring(inAt + 4, (line < 0 ? frame.Length : line) - inAt - 4));
            return method.Substring(3) + (file.Length == 0 ? "" : $", {file}" + (line < 0 ? "" : " line " + frame.Substring(line + 6)));
        }

        private static string FirstLine(string text) => text?.Split('\n')[0].Trim();

        private static void Flush()
        {
            for (int i = 0; i < 6; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            Dispatcher.UIThread.RunJobs();
        }
    }
}
