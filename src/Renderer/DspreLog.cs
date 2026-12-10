using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DSPRE;

namespace Dspre.Viewer.Renderer
{
    /// <summary>
    /// What DSPRE warned about while a view drew, such as a read the dummy data doesn't answer.
    /// </summary>
    internal static class DspreLog
    {
        private static readonly ConcurrentQueue<string> Buffer = (ConcurrentQueue<string>)typeof(AppLogger)
            .GetField("RecentLogBuffer", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

        private static readonly List<string> Thrown = new List<string>();
        private static bool _watching;

        // DSPRE logs a caught exception as its message alone, so where it was thrown is kept here.
        public static void Watch()
        {
            if (_watching) return;
            _watching = true;
            System.AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
            {
                List<string> frames = System.Environment.StackTrace.Split('\n').Select(l => l.Trim())
                    .Where(l => l.StartsWith("at DSPRE", System.StringComparison.Ordinal)).Take(3)
                    .Select(l => l.IndexOf(" in ", System.StringComparison.Ordinal) is int i and >= 0 ? l.Substring(3, i - 3) : l.Substring(3)).ToList();
                if (frames.Count == 0) return;
                lock (Thrown) Thrown.Add($"DSPRE threw {e.Exception.GetType().Name}: {e.Exception.Message} ({string.Join(" < ", frames)})");
            };
        }

        public static void Note(string line)
        {
            lock (Thrown) Thrown.Add(line);
        }

        /// <summary>Empties DSPRE's recent log and returns its warnings and errors.</summary>
        public static List<string> Take()
        {
            List<string> found = new List<string>();
            lock (Thrown) { found.AddRange(Thrown); Thrown.Clear(); }
            while (Buffer.TryDequeue(out string line))
                if (line.Contains("[ERROR]") || line.Contains("[WARN"))
                    found.Add("DSPRE log: " + Shorten(line));
            return found.Distinct().ToList();
        }

        private static string Shorten(string line)
        {
            string first = line.Split('\n')[0].Trim();
            int at = first.IndexOf("] [", System.StringComparison.Ordinal);
            if (at >= 0) first = first.Substring(at + 2);
            return first.Length > 240 ? first.Substring(0, 240) : first;
        }
    }
}
