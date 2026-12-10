using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Dspre.Viewer.Renderer
{
    /// <summary>
    /// --describe lists the properties each view binds, per data type, with types and constructors.
    /// </summary>
    internal static class Describe
    {
        private static readonly Regex DataType = new Regex(@"x:DataType=""(?:(\w+):)?(\w+)""");
        private static readonly Regex Binding = new Regex(@"\{(?:Binding|CompiledBinding)\s+(?:Path=)?([A-Za-z_][\w.]*)");
        private static readonly Regex Namespace = new Regex(@"xmlns:(\w+)=""clr-namespace:([\w.]+)");
        private static readonly Regex ParentBinding = new Regex(@"\(\((\w+):(\w+)\)DataContext\)\.([A-Za-z_]\w*)");

        public static int Run(string dspre, IEnumerable<string> views)
        {
            string root = Path.Combine(dspre, "DSPRE.Avalonia", "Avalonia");
            _ = typeof(DSPRE.AvaloniaApp).Assembly;
            _ = typeof(DSPRE.RomInfo).Assembly;
            foreach (string view in views)
            {
                string xaml = File.ReadAllText(Path.Combine(root, view));
                Dictionary<string, string> spaces = Namespace.Matches(xaml).GroupBy(m => m.Groups[1].Value)
                    .ToDictionary(g => g.Key, g => g.First().Groups[2].Value);
                Console.WriteLine($"== {view}");
                // Bindings are listed under the x:DataType before them in the text.
                List<Match> types = DataType.Matches(xaml).ToList();
                for (int i = 0; i < types.Count; i++)
                {
                    int end = i + 1 < types.Count ? types[i + 1].Index : xaml.Length;
                    string prefix = types[i].Groups[1].Value, name = types[i].Groups[2].Value;
                    Type type = Find(spaces.TryGetValue(prefix, out string ns) ? ns + "." + name : name);
                    List<string> bound = Binding.Matches(xaml.Substring(types[i].Index, end - types[i].Index))
                        .Select(m => m.Groups[1].Value.Split('.')[0]).Distinct().ToList();
                    Console.WriteLine($"  {name}: {Ctors(type)}");
                    List<Type> rows = ItemTypes(type);
                    HashSet<Type> shown = new HashSet<Type>();
                    foreach (string b in bound.Where(b => !b.StartsWith("$", StringComparison.Ordinal)))
                    {
                        // A name the type lacks usually belongs to the rows of one of its lists.
                        Type owner = Has(type, b) ? type : rows.FirstOrDefault(r => Has(r, b)) ?? type;
                        if (owner != type && shown.Add(owner)) Console.WriteLine($"  row {owner.Name}: {Ctors(owner)}");
                        Console.WriteLine((owner == type ? "    " : "      ") + Member(owner, b));
                    }
                }
                // Rows reaching back to their view model through $parent[...].((vm:X)DataContext).
                foreach (Match m in ParentBinding.Matches(xaml).GroupBy(m => m.Groups[2].Value + "." + m.Groups[3].Value).Select(g => g.First()))
                {
                    Type type = Find(spaces.TryGetValue(m.Groups[1].Value, out string ns) ? ns + "." + m.Groups[2].Value : m.Groups[2].Value);
                    Console.WriteLine($"  from rows, {m.Groups[2].Value}." + Member(type, m.Groups[3].Value));
                }
            }
            return 0;
        }

        private static bool Has(Type type, string name) =>
            type?.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static) != null;

        private static List<Type> ItemTypes(Type type) => type == null ? new List<Type>() : type
            .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(p => p.PropertyType == typeof(string) ? null : p.PropertyType.GetInterfaces().Append(p.PropertyType)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0])
            .Where(t => t != null && !t.IsPrimitive && t != typeof(string)).Distinct().ToList();

        private static Type Find(string fullName) =>
            AppDomain.CurrentDomain.GetAssemblies().Where(a => (a.GetName().Name ?? "").StartsWith("DSPRE", StringComparison.Ordinal))
                .Select(a => a.GetType(fullName)).FirstOrDefault(t => t != null);

        private static string Ctors(Type type) => type == null ? "type not found" : string.Join(" | ", type
            .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(c => "(" + string.Join(", ", c.GetParameters().Select(p => Short(p.ParameterType) + " " + p.Name)) + ")"));

        private static string Member(Type type, string name)
        {
            if (type == null) return name;
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            PropertyInfo p = type.GetProperty(name, all);
            if (p == null) return $"{name}: not found";
            string set = p.GetSetMethod(true) != null ? "set" : "get";
            Type item = p.PropertyType.GetInterfaces().Append(p.PropertyType)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
            string list = item != null && p.PropertyType != typeof(string) ? $" of {Short(item)}" : "";
            return $"{name}: {Short(p.PropertyType)}{list}, {set}";
        }

        private static string Short(Type t) => t.IsGenericType
            ? t.Name.Split('`')[0] + "<" + string.Join(", ", t.GetGenericArguments().Select(Short)) + ">"
            : t.Name;
    }
}
