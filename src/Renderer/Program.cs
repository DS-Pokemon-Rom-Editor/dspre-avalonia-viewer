using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dspre.Viewer.Renderer
{
    /// <summary>
    /// --serve answers the editor extensions, one JSON line per request. --once writes PNGs.
    /// </summary>
    internal static class Program
    {
        private sealed class Request
        {
            public long Id { get; set; }
            public string Path { get; set; }
            public string ProjectDir { get; set; }
            public string Xaml { get; set; }
            public List<string> Dumps { get; set; }
            public double Width { get; set; }
            public double Height { get; set; }
            public bool Dark { get; set; } = true;
            public bool Beta { get; set; }
            public bool HgEngine { get; set; }
            /// <summary>The folder holding dummy-data.json and its icons.</summary>
            public string DummyData { get; set; }
            public List<InputEvent> Input { get; set; }
            /// <summary>Null to draw, or "describe", "edits" or "position".</summary>
            public string Type { get; set; }
            public int Line { get; set; }
            public int Col { get; set; }
            public XamlChanges Changes { get; set; }
            /// <summary>The attribute a "position" request looks for.</summary>
            public string Name { get; set; }
        }

        private sealed class Reply
        {
            public string Type { get; set; } = "result";
            public long Id { get; set; }
            public List<XamlError> Errors { get; set; } = new List<XamlError>();
            public List<RenderResult> Renders { get; set; } = new List<RenderResult>();
            /// <summary>The renderer stops after this reply because a drawing threw.</summary>
            public bool Restart { get; set; }
            /// <summary>The view's class name, when DSPRE's build doesn't have it yet.</summary>
            public string NotBuilt { get; set; }
        }

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        [STAThread]
        public static int Main(string[] args)
        {
            // Replies use stdout, everything else goes to stderr.
            Stream stdout = Console.OpenStandardOutput();
            Console.SetOut(Console.Error);
            if (args.Length > 2 && args[0] == "--describe")
                return Describe.Run(args[1], args.Skip(2));
            try
            {
                Host.Start();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("The renderer could not start: " + e);
                return 3;
            }
            return args.Contains("--once") ? Once(args, new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true }) : Serve(stdout);
        }

        private static int Serve(Stream stdout)
        {
            List<DumpSwitches.Dump> known = DumpSwitches.Known();
            StreamWriter writer = new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                type = "ready",
                dumps = known.Select(d => new { key = d.Key, id = d.Id, revision = d.Revision, version = d.Version, language = d.Language, name = d.Name }),
                dspre = typeof(DSPRE.AvaloniaApp).Assembly.Location,
            }, Json));

            using StreamReader reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0) continue;
                Request request;
                try
                {
                    request = JsonSerializer.Deserialize<Request>(line, Json);
                }
                catch (JsonException e)
                {
                    writer.WriteLine(JsonSerializer.Serialize(new { type = "error", message = "Bad request: " + e.Message }, Json));
                    continue;
                }
                if (request.Type != null)
                {
                    writer.WriteLine(JsonSerializer.Serialize(Xaml(request), Json));
                    continue;
                }
                Reply reply = Handle(request, known);
                reply.Restart = ViewRenderer.Tainted;
                writer.WriteLine(JsonSerializer.Serialize(reply, Json));
                if (reply.Restart) return 0;
            }
            return 0;
        }

        // Size panel requests: they read and edit the text only, so they never draw.
        private static object Xaml(Request r)
        {
            string text = r.Xaml ?? "";
            switch (r.Type)
            {
                case "describe":
                    return new { type = "xaml", id = r.Id, found = XamlEdit.Describe(text, r.Line, r.Col) };
                case "edits":
                    List<TextEdit> edits = XamlEdit.EditsFor(text, r.Line, r.Col, r.Changes);
                    return new { type = "xaml", id = r.Id, edits, text = edits == null ? null : XamlEdit.Apply(text, edits) };
                case "position":
                    return new { type = "xaml", id = r.Id, at = XamlEdit.AttributePosition(text, r.Line, r.Col, r.Name) };
                default:
                    return new { type = "error", id = r.Id, message = "Unknown request type " + r.Type };
            }
        }

        private static Reply Handle(Request request, List<DumpSwitches.Dump> known)
        {
            Reply reply = new Reply { Id = request.Id, NotBuilt = ViewRenderer.NotBuilt(request.Xaml) };
            List<string> dumps = request.Dumps ?? new List<string>();
            DumpSwitches.Dump only = dumps.Count == 1 ? known.FirstOrDefault(d => d.Key == dumps[0] || d.Id == dumps[0]) : null;
            if (only != null && request.Input?.Count > 0 && ViewRenderer.CanTakeInput(KeyOf(request, only)))
            {
                RenderResult used = ViewRenderer.Input(request.Input);
                if (used != null)
                {
                    used.Dump = only.Key;
                    reply.Renders.Add(used);
                    return reply;
                }
            }
            Host.SetBeta(request.Beta);
            Host.SetDark(request.Dark);
            DumpSwitches.SetHgEngine(request.HgEngine);
            // A dump is "IPKE:0", game code and revision.
            foreach (string id in dumps)
            {
                DumpSwitches.Dump dump = known.FirstOrDefault(d => d.Key == id || d.Id == id);
                if (dump == null)
                {
                    reply.Renders.Add(new RenderResult { Dump = id, Error = $"DSPRE doesn't list the dump {id}." });
                    continue;
                }
                DumpSwitches.Set(dump.Id, dump.Revision);
                // A new session clears DSPRE's caches, including the dummy icons.
                if (DumpSwitches.LoadAs(dump.Key, request.HgEngine)) DummyData.Forget();
                RenderResult result = ViewRenderer.Render(request.Xaml ?? "", request.Path, request.ProjectDir, request.Width, request.Height, reply.Errors,
                    request.DummyData, KeyOf(request, dump));
                if (result == null) break;
                result.Dump = dump.Key;
                reply.Renders.Add(result);
            }
            if (reply.NotBuilt != null && reply.Renders.Count == 0 && reply.Errors.Count > 0)
            {
                int at = request.Xaml.IndexOf("x:Class", StringComparison.Ordinal);
                string before = request.Xaml.Substring(0, at);
                reply.Errors.Insert(0, new XamlError
                {
                    Line = before.Count(c => c == '\n') + 1, Col = at - before.LastIndexOf('\n'),
                    Message = $"{reply.NotBuilt} isn't in the last build. Rebuild to draw it.",
                });
            }
            return reply;
        }

        // Input reuses the last drawing only while this key matches.
        private static string KeyOf(Request r, DumpSwitches.Dump dump) =>
            string.Join("|", r.Path, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(r.Xaml ?? ""))),
                dump.Key, r.Width, r.Height, r.Dark, r.Beta, r.HgEngine, r.DummyData);

        private static int Once(string[] args, StreamWriter stdout)
        {
            string dspre = null, outDir = null;
            List<string> dumps = new List<string> { "IPKE:0" };
            bool beta = false, hgEngine = false;
            string dummyData = null;
            List<string> views = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--once") continue;
                if (args[i] == "--dspre") dspre = args[++i];
                else if (args[i] == "--out") outDir = args[++i];
                else if (args[i] == "--dumps") dumps = args[++i].Split(',').ToList();
                else if (args[i] == "--beta") beta = true;
                else if (args[i] == "--hg-engine") hgEngine = true;
                else if (args[i] == "--dummy-data") dummyData = args[++i];
                else views.Add(args[i]);
            }
            if (dspre == null || outDir == null || views.Count == 0)
            {
                Console.Error.WriteLine("Usage: dspre-viewer-renderer --once --dspre <checkout> --out <folder> [--dumps IPKE:0,CPUE:1] [--beta] [--hg-engine] <view.axaml> [more views]");
                return 2;
            }
            Directory.CreateDirectory(outDir);
            string project = Path.Combine(dspre, "DSPRE.Avalonia");
            List<DumpSwitches.Dump> known = DumpSwitches.Known();
            int failures = 0;
            foreach (string view in views)
            {
                string path = Path.GetFullPath(Path.Combine(project, "Avalonia", view));
                Reply reply = Handle(new Request { Path = path, ProjectDir = project, Xaml = File.ReadAllText(path), Dumps = dumps, Beta = beta, HgEngine = hgEngine, DummyData = dummyData }, known);
                Console.Error.WriteLine($"== {view}");
                foreach (XamlError e in reply.Errors) { failures++; Console.Error.WriteLine($"  XAML line {e.Line}:{e.Col}: {e.Message}"); }
                foreach (RenderResult r in reply.Renders)
                {
                    if (r.Error != null)
                    {
                        failures++;
                        Console.Error.WriteLine($"  {r.Dump}: {r.Error}");
                        foreach (string problem in r.DummyProblems ?? new List<string>()) Console.Error.WriteLine("    dummy data: " + problem);
                        continue;
                    }
                    string tag = r.Dump.Replace(':', '-') + (beta ? "-beta" : "") + (hgEngine ? "-hge" : "");
                    File.WriteAllBytes(Path.Combine(outDir, $"{Path.GetFileNameWithoutExtension(path)}-{tag}.png"), Convert.FromBase64String(r.Png));
                    Console.Error.WriteLine($"  {r.Dump}: {r.Ms} ms, {r.Elements.Count(e => e.V)} of {r.Elements.Count} elements shown"
                        + (r.DummyData ? ", dummy data" : r.Generic ? ", generic data" : ""));
                    if (r.Note != null) Console.Error.WriteLine("    note: " + r.Note);
                    if (r.Closed != null) Console.Error.WriteLine("    closed in DSPRE: " + r.Closed);
                    if (r.Depends?.Count > 0) Console.Error.WriteLine("    opening depends on: " + string.Join(", ", r.Depends));
                    foreach (GatedPart g in r.Gates ?? new List<GatedPart>())
                        Console.Error.WriteLine($"    {(g.Shown ? "shown" : "hidden")} {g.L}:{g.C} {g.Name} ({g.Toggle ?? "other"}): {g.Why}");
                    foreach (string problem in r.DummyProblems ?? new List<string>()) Console.Error.WriteLine("    dummy data: " + problem);
                    foreach (Element e in r.Elements.Where(e => e.V)) stdout.WriteLine($"{view}\t{tag}\t{e.L}:{e.C}\t{e.T}");
                }
            }
            return failures == 0 ? 0 : 1;
        }
    }
}
