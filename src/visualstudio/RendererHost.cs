using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Dspre.Viewer.VisualStudio
{
    /// <summary>Builds the renderer for a checkout and talks to it in JSON lines.</summary>
    internal sealed class RendererHost : IDisposable
    {
        private const string Exe = "dspre-viewer-renderer.exe";
        // Builds rewrite these, so they'd always look newer.
        private static readonly HashSet<string> SkipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bin", "obj" };

        private readonly string _extensionDir;
        private readonly string _storeDir;
        private readonly Action<string> _log;
        private readonly ConcurrentDictionary<long, TaskCompletionSource<JObject>> _pending = new ConcurrentDictionary<long, TaskCompletionSource<JObject>>();
        private Process _proc;
        private StreamWriter _input;
        private JObject _ready;
        private Task<string> _building;
        private readonly object _buildGate = new object();
        private readonly SemaphoreSlim _writing = new SemaphoreSlim(1, 1);
        private long _nextId;

        public RendererHost(string extensionDir, Action<string> log)
        {
            _extensionDir = extensionDir;
            _log = log;
            _storeDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSPRE XAML Preview");
        }

        public string Root { get; private set; }
        public string ExePath { get; private set; }
        public JArray Dumps { get; private set; } = new JArray();
        public bool Running => _proc != null && !_proc.HasExited;
        public event Action<int> Exited;

        public string DummyDataDir => Path.Combine(_extensionDir, "dummy-data");

        private string Project => Path.Combine(_extensionDir, "renderer", "Dspre.Viewer.Renderer.csproj");

        private string BuildsDir(string root)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(root).TrimEnd('\\').ToLowerInvariant()));
                return Path.Combine(_storeDir, "renderer", string.Concat(hash.Take(6).Select(b => b.ToString("x2"))));
            }
        }

        private string LastGoodFile(string root) => Path.Combine(BuildsDir(root), "last-good.txt");

        /// <summary>Last build for this checkout, unless the renderer source is newer.</summary>
        public string LastGood(string root)
        {
            string file = LastGoodFile(root);
            if (!File.Exists(file)) return null;
            string exe = File.ReadAllText(file).Trim();
            if (!File.Exists(exe)) return null;
            DateTime newest = Directory.GetFiles(Path.GetDirectoryName(Project))
                .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
            // The compiled dll keeps its compile time when copied into the build folder.
            string dll = Path.Combine(Path.GetDirectoryName(exe), "dspre-viewer-renderer.dll");
            return File.Exists(dll) && newest <= File.GetLastWriteTimeUtc(dll) ? exe : null;
        }

        public bool HasBuild(string root) => LastGood(root) != null;

        /// <summary>True when DSPRE source is newer than the running build.</summary>
        public bool SourceNewer(string root)
        {
            string dll = ExePath == null ? null : Path.Combine(Path.GetDirectoryName(ExePath), "DSPRE.Avalonia.dll");
            if (dll == null || !File.Exists(dll)) return false;
            DateTime built = File.GetLastWriteTimeUtc(dll);
            bool Newer(string dir)
            {
                try
                {
                    foreach (string f in Directory.EnumerateFiles(dir))
                        if ((f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                            && File.GetLastWriteTimeUtc(f) > built) return true;
                    return Directory.EnumerateDirectories(dir).Any(d => !SkipDirs.Contains(Path.GetFileName(d)) && Newer(d));
                }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
            return Newer(Path.Combine(root, "DSPRE.Avalonia")) || Newer(Path.Combine(root, "DSPRE.Core"));
        }

        /// <summary>Builds into a new folder, so a running renderer keeps its files.</summary>
        public Task<string> BuildAsync(string root, Action<string> onLine)
        {
            lock (_buildGate)
            {
                if (_building == null || _building.IsCompleted) _building = Task.Run(() => Build(root, onLine));
                return _building;
            }
        }

        private string Build(string root, Action<string> onLine)
        {
            if (!File.Exists(Project)) throw new InvalidOperationException("The preview's renderer is missing from the extension.");
            string outDir = Path.Combine(BuildsDir(root), DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
            string args = $"build \"{Project}\" -c Release -nologo -v q \"-p:DspreRoot={root}\" -o \"{outDir}\"";
            _log("> dotnet " + args);
            ProcessStartInfo start = new ProcessStartInfo("dotnet", args)
            {
                WorkingDirectory = Path.GetDirectoryName(Project), UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            List<string> tail = new List<string>();
            void Take(string line)
            {
                if (string.IsNullOrEmpty(line)) return;
                _log(line);
                lock (tail)
                {
                    tail.Add(line);
                    if (tail.Count > 40) tail.RemoveAt(0);
                }
                onLine?.Invoke(line);
            }
            Process build;
            try { build = Process.Start(start); }
            catch (System.ComponentModel.Win32Exception e) { throw new InvalidOperationException("Couldn't run dotnet: " + e.Message); }
            build.OutputDataReceived += (s, e) => Take(e.Data);
            build.ErrorDataReceived += (s, e) => Take(e.Data);
            build.BeginOutputReadLine();
            build.BeginErrorReadLine();
            build.WaitForExit();
            string exe = Path.Combine(outDir, Exe);
            if (build.ExitCode != 0 || !File.Exists(exe))
            {
                List<string> errors;
                lock (tail) errors = tail.Where(l => l.Contains(" error ")).Take(5).ToList();
                throw new InvalidOperationException("The build failed." + (errors.Count > 0 ? "\n" + string.Join("\n", errors) : ""));
            }
            File.WriteAllText(LastGoodFile(root), exe);
            Prune(root, outDir);
            return exe;
        }

        // Keeps the newest build and the running one.
        private void Prune(string root, string keep)
        {
            string running = ExePath == null ? null : Path.GetDirectoryName(ExePath);
            foreach (string dir in Directory.GetDirectories(BuildsDir(root)))
            {
                if (string.Equals(dir, keep, StringComparison.OrdinalIgnoreCase) || string.Equals(dir, running, StringComparison.OrdinalIgnoreCase)) continue;
                try { Directory.Delete(dir, true); }
                catch (IOException) { /* an older renderer still runs from it, so the next build removes it */ }
                catch (UnauthorizedAccessException) { /* same: still in use */ }
            }
        }

        /// <summary>Starts the renderer, building it first when there is no build.</summary>
        public async Task<JObject> EnsureAsync(string root, Action<string> onLine)
        {
            if (Running && _ready != null && string.Equals(Root, root, StringComparison.OrdinalIgnoreCase)) return _ready;
            Stop();
            string exe = LastGood(root) ?? await BuildAsync(root, onLine);
            return await StartAsync(root, exe);
        }

        public async Task<JObject> RestartAsync(string root, Action<string> onLine)
        {
            string exe = await BuildAsync(root, onLine);
            Stop();
            return await StartAsync(root, exe);
        }

        private Task<JObject> StartAsync(string root, string exe)
        {
            Root = root;
            ExePath = exe;
            string cwd = Path.Combine(Path.GetTempPath(), "dspre-viewer", "cwd");
            Directory.CreateDirectory(cwd);
            Process proc = new Process
            {
                StartInfo = new ProcessStartInfo(exe, "--serve")
                {
                    WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = new UTF8Encoding(false),
                },
                EnableRaisingEvents = true,
            };
            TaskCompletionSource<JObject> ready = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            proc.OutputDataReceived += (s, e) => OnLine(proc, e.Data, ready);
            proc.ErrorDataReceived += (s, e) => { if (e.Data != null) _log(e.Data); };
            proc.Exited += (s, e) =>
            {
                bool unexpected = _proc == proc;
                if (unexpected) _proc = null;
                InvalidOperationException failure = new InvalidOperationException(
                    $"The preview stopped (exit code {proc.ExitCode}). Details are in Output > DSPRE XAML Preview.");
                ready.TrySetException(failure);
                foreach (long id in _pending.Keys.ToList())
                    if (_pending.TryRemove(id, out TaskCompletionSource<JObject> w)) w.TrySetException(failure);
                if (unexpected) Exited?.Invoke(proc.ExitCode);
            };
            proc.Start();
            // The default input encoding is the console code page, which breaks names like Pokémon.
            _input = new StreamWriter(proc.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _proc = proc;
            return ready.Task;
        }

        private void OnLine(Process proc, string line, TaskCompletionSource<JObject> ready)
        {
            if (string.IsNullOrEmpty(line)) return;
            JObject msg;
            try { msg = JObject.Parse(line); }
            catch (Newtonsoft.Json.JsonException)
            {
                _log("renderer: " + line);
                return;
            }
            if ((string)msg["type"] == "ready")
            {
                Dumps = msg["dumps"] as JArray ?? new JArray();
                if (_proc == proc) _ready = msg;
                ready.TrySetResult(msg);
                return;
            }
            // A renderer exits after a failed drawing, so the next request starts a new one.
            if ((bool?)msg["restart"] == true && _proc == proc) _proc = null;
            long id = (long?)msg["id"] ?? 0;
            if (_pending.TryRemove(id, out TaskCompletionSource<JObject> waiting)) waiting.TrySetResult(msg);
            else if ((string)msg["type"] == "error") _log("renderer: " + (string)msg["message"]);
        }

        /// <summary>Sends one request: a drawing, or a size panel request with a "type".</summary>
        public async Task<JObject> AskAsync(JObject request)
        {
            Process proc = _proc;
            StreamWriter input = _input;
            if (proc == null || proc.HasExited || input == null) throw new InvalidOperationException("The preview isn't running.");
            long id = Interlocked.Increment(ref _nextId);
            TaskCompletionSource<JObject> waiting = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = waiting;
            request["id"] = id;
            await _writing.WaitAsync();
            try { await input.WriteLineAsync(request.ToString(Newtonsoft.Json.Formatting.None)); }
            catch (IOException e)
            {
                _pending.TryRemove(id, out _);
                throw new InvalidOperationException("The preview stopped: " + e.Message);
            }
            finally { _writing.Release(); }
            return await waiting.Task;
        }

        public void Stop()
        {
            Process proc = _proc;
            StreamWriter input = _input;
            _proc = null;
            _input = null;
            _ready = null;
            if (proc == null) return;
            try
            {
                input?.Close();
                if (!proc.WaitForExit(2000)) proc.Kill();
            }
            catch (InvalidOperationException) { /* it had already exited */ }
            catch (IOException) { /* its input was already closed */ }
        }

        public void Dispose() => Stop();
    }
}
