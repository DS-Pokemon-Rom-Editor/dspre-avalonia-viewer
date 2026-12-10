using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia.Media.Imaging;

namespace Dspre.Viewer.Renderer
{
    /// <summary>Fills views from dummy-data/dummy-data.json. See dummy-data/README.md.</summary>
    internal sealed class DummyData
    {
        private readonly JsonObject _root;
        private readonly string _dir;

        private DummyData(JsonObject root, string dir)
        {
            _root = root;
            _dir = dir;
        }

        private static DummyData _loaded;
        private static string _loadedFrom;
        private static DateTime _loadedTime;

        /// <summary>Reads the file again next time, and writes its archive members back out.</summary>
        public static void Forget() => _loadedFrom = null;

        /// <summary>The file in this folder, read again when it changes.</summary>
        public static DummyData For(string dir)
        {
            string file = dir == null ? null : Path.Combine(dir, "dummy-data.json");
            if (file == null || !File.Exists(file)) return null;
            DateTime time = File.GetLastWriteTimeUtc(file);
            if (_loadedFrom != dir || _loadedTime != time)
            {
                _loaded = new DummyData(JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject(), dir);
                _loaded.FillIconCaches();
                _loaded.WriteFiles();
                Reads.Set((_loaded._root["reads"] as JsonObject)?.ToList() ?? new List<KeyValuePair<string, JsonNode>>(),
                    (spec, type) => _loaded.Value(spec, type, _loaded.ReadProblems), _loaded.ReadProblems);
                _loadedFrom = dir;
                _loadedTime = time;
            }
            return _loaded;
        }

        // Archive members under "files", written to disk for DSPRE to read.
        private void WriteFiles()
        {
            JsonObject dirs = _root["files"] as JsonObject ?? new JsonObject();
            JsonObject texts = _root["texts"] as JsonObject;
            if (dirs.Count == 0 && texts == null) return;
            Type dirNames = FindType("DSPRE.RomInfo+DirNames");
            PropertyInfo gameDirs = FindType("DSPRE.RomInfo")?.GetProperty("GameDirs", BindingFlags.Public | BindingFlags.Static);
            if (dirNames == null || gameDirs == null) { ReadProblems.Add("files: DSPRE has no RomInfo.GameDirs"); return; }
            IDictionary map = gameDirs.GetValue(null) as IDictionary ?? (IDictionary)Activator.CreateInstance(gameDirs.PropertyType)!;
            string root = Path.Combine(Path.GetTempPath(), "dspre-viewer", "files",
                Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(dirs.ToJsonString() + texts?.ToJsonString())))[..12]);
            foreach (KeyValuePair<string, JsonNode> dir in dirs)
            {
                if (!Enum.TryParse(dirNames, dir.Key, out object key)) { ReadProblems.Add($"files: no DSPRE folder {dir.Key}"); continue; }
                string folder = Path.Combine(root, dir.Key);
                Directory.CreateDirectory(folder);
                foreach (KeyValuePair<string, JsonNode> member in dir.Value as JsonObject ?? new JsonObject())
                    if (int.TryParse(member.Key, out int id) && member.Value is JsonArray bytes)
                        File.WriteAllBytes(Path.Combine(folder, id.ToString("D4")), bytes.Select(b => (byte)(int)b!).ToArray());
                map[key] = Activator.CreateInstance(gameDirs.PropertyType.GetGenericArguments()[1], folder + ".narc", folder);
            }
            // Text archives under "texts" go where DSPRE keeps their editable copies, expanded/textArchives.
            if (texts != null && Enum.TryParse(dirNames, "TextArchives", out object textKey))
            {
                _textsDir = Path.Combine(root, "expanded", "textArchives");
                Directory.CreateDirectory(_textsDir);
                Directory.CreateDirectory(Path.Combine(root, "TextArchives"));
                map[textKey] = Activator.CreateInstance(gameDirs.PropertyType.GetGenericArguments()[1], Path.Combine(root, "TextArchives.narc"), Path.Combine(root, "TextArchives"));
                SetStaticProperty(FindType("DSPRE.RomInfo")!.GetProperty("DspreDir", BindingFlags.Public | BindingFlags.Static)!, root);
            }
            SetStaticProperty(gameDirs, map);
        }

        private string _textsDir;

        /// <summary>Writes the "texts" archives. A key can be a RomInfo member name.</summary>
        public void WriteTexts()
        {
            if (_textsDir == null || _root["texts"] is not JsonObject texts) return;
            foreach (KeyValuePair<string, JsonNode> text in texts)
            {
                int id = int.TryParse(text.Key, out int n) ? n : RomInfoNumber(text.Key);
                if (id < 0) { ReadProblems.Add($"texts: RomInfo has no archive number {text.Key}"); continue; }
                JsonArray messages = new JsonArray((text.Value as JsonArray ?? new JsonArray())
                    .Select(m => (JsonNode)new JsonObject { ["en_US"] = m?.DeepClone() }).ToArray());
                File.WriteAllText(Path.Combine(_textsDir, id.ToString("D4") + ".json"), new JsonObject { ["key"] = 0, ["messages"] = messages }.ToJsonString());
                // The archive's member, which the Text editor lists. DSPRE reads the JSON beside it.
                string member = Path.Combine(_textsDir, "..", "..", "TextArchives", id.ToString("D4"));
                if (!File.Exists(member)) File.WriteAllBytes(member, Array.Empty<byte>());
            }
        }

        private static int RomInfoNumber(string name)
        {
            Type romInfo = FindType("DSPRE.RomInfo")!;
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            object v = romInfo.GetProperty(name, any)?.GetValue(null) ?? romInfo.GetField(name, any)?.GetValue(null);
            return v == null ? -1 : Convert.ToInt32(v, CultureInfo.InvariantCulture);
        }

        private static void SetStaticProperty(PropertyInfo p, object value) =>
            (p.GetSetMethod(true) ?? throw new MissingMethodException(p.Name)).Invoke(null, new[] { value });

        public bool Has(string view) => _root["views"]?[view] is JsonObject;

        public Bitmap FirstIcon() => Icon("@pokemon-icon:1");

        public bool IsLive(string view) => _root["views"]?[view]?["live"] is JsonValue v && v.TryGetValue(out bool live) && live;

        /// <summary>Entries under "reads" that matched no DSPRE method or couldn't be made.</summary>
        public List<string> ReadProblems { get; } = new List<string>();

        /// <summary>Returns the view model to draw with, filled from the view's entry.</summary>
        /// <param name="make">False to fill the view model made the first time again.</param>
        public object Fill(string view, object vm, List<string> problems, bool make = true)
        {
            if (_root["views"]?[view] is not JsonObject spec) return vm;
            if (make && spec["new"] != null) vm = Make(spec, null, problems) ?? vm;
            if (vm == null && spec.Any(p => p.Key is not ("view" or "live"))) problems.Add($"{view}: no view model to fill. Give the entry \"new\".");
            if (vm == null) return null;
            _filling = vm;
            foreach (KeyValuePair<string, JsonNode> pair in spec)
                if (pair.Key is not ("new" or "args" or "view" or "live" or "use" or "calls" or "blank")) SetPath(vm, pair.Key, pair.Value, problems);
            if (make) Call(vm, spec["calls"], problems);
            return vm;
        }

        /// <summary>The part of the view model named in "use", such as GrassVM.</summary>
        public object Use(string view, object vm)
        {
            if (_root["views"]?[view]?["use"] is not JsonValue use) return vm;
            _filling = vm;
            return Ref((string)use!);
        }

        /// <summary>Sets the view's own fields and runs its methods, from "view".</summary>
        public void FillView(string view, object control, List<string> problems)
        {
            if (_root["views"]?[view]?["view"] is not JsonObject spec) return;
            object vm = _filling;
            _filling = control;
            if (spec["set"] is JsonObject set)
                foreach (KeyValuePair<string, JsonNode> pair in set) SetPath(control, pair.Key, pair.Value, problems);
            Call(control, spec["calls"], problems);
            _filling = vm;
        }

        // Where "ref" paths start.
        private object _filling;

        private void SetPath(object target, string path, JsonNode spec, List<string> problems)
        {
            string[] parts = path.Split('.');
            for (int i = 0; i < parts.Length - 1 && target != null; i++)
                target = Property(target.GetType(), parts[i])?.GetValue(target);
            PropertyInfo property = target == null ? null : Property(target.GetType(), parts[^1]);
            if (property == null)
            {
                // A getter over a private field is set through the field.
                FieldInfo field = target == null ? null : Field(target.GetType(), parts[^1]);
                if (field == null) { problems.Add($"{path}: no such property or field"); return; }
                try { field.SetValue(target, Value(spec, field.FieldType, problems)); }
                catch (Exception e) { problems.Add($"{path}: {ViewRenderer.Describe(e)}"); }
                return;
            }
            try
            {
                object value = Value(spec, property.PropertyType, problems);
                MethodInfo setter = property.GetSetMethod(true);
                if (setter != null) { setter.Invoke(target, new[] { value }); return; }
                if (property.GetValue(target) is IList list && value is IEnumerable items)
                {
                    list.Clear();
                    foreach (object o in items) list.Add(o);
                    return;
                }
                problems.Add($"{path}: can't be set");
            }
            catch (Exception e) { problems.Add($"{path}: {ViewRenderer.Describe(e)}"); }
        }

        private static PropertyInfo Property(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (p != null) return p;
            }
            return null;
        }

        private static FieldInfo Field(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }

        private object Value(JsonNode spec, Type type, List<string> problems)
        {
            if (spec == null) return null;
            if (spec is JsonValue v && v.TryGetValue(out string text) && text.StartsWith("@", StringComparison.Ordinal))
                return text.Contains("-icon:", StringComparison.Ordinal) ? Icon(text) : Collection(Names(text), type, problems);
            if (spec is JsonValue scalar) return Scalar(scalar, type);
            if (spec is JsonArray array)
            {
                Type item = ItemType(type);
                return Collection(array.Select(a => Value(a, item, problems)).ToList(), type, problems);
            }
            if (spec is JsonObject obj && obj["new"] != null) return Make(obj, type, problems);
            if (spec is JsonObject func && func.ContainsKey("func") && typeof(Delegate).IsAssignableFrom(type)) return Function(func["func"], type, problems);
            if (spec is JsonObject reference && reference["ref"] != null) return Ref((string)reference["ref"]);
            if (spec is JsonObject file && file["file"] is JsonArray bytes) return TempFile(bytes);
            if (spec is JsonObject call && call["call"] is JsonValue method) return CallStatic((string)method!, call["args"] as JsonArray ?? new JsonArray(), problems);
            return null;
        }

        // An object a static method makes, as {"call": "Type.Method", "args": [...]}.
        private object CallStatic(string name, JsonArray args, List<string> problems)
        {
            int dot = name.LastIndexOf('.');
            Type type = dot < 0 ? null : FindType(name.Substring(0, dot));
            MethodInfo m = type?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .FirstOrDefault(x => x.Name == name.Substring(dot + 1) && x.GetParameters().Length == args.Count);
            if (m == null) { problems.Add($"call: no static {name} with {args.Count} arguments"); return null; }
            try { return m.Invoke(null, m.GetParameters().Select((p, i) => Value(args[i], p.ParameterType, problems)).ToArray()); }
            catch (Exception e) { problems.Add($"call: {name}: {ViewRenderer.Describe(e)}"); return null; }
        }

        // DSPRE reads some files by path, so their bytes are written to a file and the path is the answer.
        private static string TempFile(JsonArray bytes)
        {
            byte[] data = bytes.Select(b => (byte)(int)b!).ToArray();
            string dir = Path.Combine(Path.GetTempPath(), "dspre-viewer", "files");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(data)) + ".bin");
            if (!File.Exists(path)) File.WriteAllBytes(path, data);
            return path;
        }

        private object Function(JsonNode value, Type type, List<string> problems)
        {
            MethodInfo invoke = type.GetMethod("Invoke");
            System.Linq.Expressions.ParameterExpression[] ps = invoke.GetParameters()
                .Select(p => System.Linq.Expressions.Expression.Parameter(p.ParameterType, p.Name)).ToArray();
            System.Linq.Expressions.Expression body = invoke.ReturnType == typeof(void)
                ? System.Linq.Expressions.Expression.Empty()
                : System.Linq.Expressions.Expression.Constant(Value(value, invoke.ReturnType, problems), invoke.ReturnType);
            return System.Linq.Expressions.Expression.Lambda(type, body, ps).Compile();
        }

        private object Ref(string path)
        {
            object at = _filling;
            foreach (string part in path.Split('.'))
            {
                if (at == null) return null;
                at = int.TryParse(part, out int i) && at is IList list ? (i < list.Count ? list[i] : null) : Property(at.GetType(), part)?.GetValue(at);
            }
            return at;
        }

        private object Make(JsonObject spec, Type fallback, List<string> problems)
        {
            // An empty name, or the expected type's own name, means the type the property or argument expects.
            string name = (string)spec["new"];
            Type type = string.IsNullOrEmpty(name) || fallback?.Name == name || fallback?.FullName == name ? fallback : FindType(name) ?? fallback;
            if (type == null) { problems.Add($"no type {name}"); return null; }
            // "blank": made without its constructor, for a dialog whose constructor needs a live editor.
            if (spec["blank"] is JsonValue b && b.TryGetValue(out bool blank) && blank)
            {
                object empty = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
                if (spec["set"] is JsonObject fields)
                    foreach (KeyValuePair<string, JsonNode> pair in fields) SetPath(empty, pair.Key, pair.Value, problems);
                return empty;
            }
            JsonArray args = spec["args"] as JsonArray ?? new JsonArray();
            ConstructorInfo ctor = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(c => c.GetParameters().Length == args.Count);
            if (ctor == null) { problems.Add($"{type.Name} has no constructor with {args.Count} arguments"); return null; }
            ParameterInfo[] ps = ctor.GetParameters();
            object made = ctor.Invoke(ps.Select((p, i) => Value(args[i], p.ParameterType, problems)).ToArray());
            if (spec["set"] is JsonObject set)
                foreach (KeyValuePair<string, JsonNode> pair in set) SetPath(made, pair.Key, pair.Value, problems);
            Call(made, spec["calls"], problems);
            return made;
        }

        // "calls" runs methods after the values are set, as [["Restore", [1, 2], [3]]].
        private void Call(object target, JsonNode calls, List<string> problems)
        {
            if (calls is not JsonArray list || target == null) return;
            foreach (JsonArray call in list.OfType<JsonArray>())
            {
                string name = (string)call[0]!;
                MethodInfo m = target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(x => x.Name == name && x.GetParameters().Length == call.Count - 1);
                if (m == null) { problems.Add($"calls: {target.GetType().Name} has no {name} with {call.Count - 1} arguments"); continue; }
                try { m.Invoke(target, m.GetParameters().Select((p, i) => Value(call[i + 1], p.ParameterType, problems)).ToArray()); }
                catch (Exception e) { problems.Add($"calls: {name}: {ViewRenderer.Describe(e)}"); }
            }
        }

        private static object Scalar(JsonValue v, Type type)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            string raw = v.ToJsonString();
            if (t == typeof(string)) return v.TryGetValue(out string s) ? s : raw;
            if (typeof(global::Avalonia.Media.IBrush).IsAssignableFrom(t) && v.TryGetValue(out string colour)) return global::Avalonia.Media.Brush.Parse(colour);
            if (t == typeof(global::Avalonia.Media.Color) && v.TryGetValue(out string c)) return global::Avalonia.Media.Color.Parse(c);
            if (t == typeof(System.Drawing.Color) && v.TryGetValue(out string d))
            {
                global::Avalonia.Media.Color a = global::Avalonia.Media.Color.Parse(d);
                return System.Drawing.Color.FromArgb(a.A, a.R, a.G, a.B);
            }
            if (t == typeof(bool)) return v.GetValue<bool>();
            if (t.IsEnum) return v.TryGetValue(out string e) ? Enum.Parse(t, e) : Enum.ToObject(t, long.Parse(raw, CultureInfo.InvariantCulture));
            if (t == typeof(object)) return v.TryGetValue(out string o) ? o : decimal.Parse(raw, CultureInfo.InvariantCulture);
            return Convert.ChangeType(decimal.Parse(raw, CultureInfo.InvariantCulture), t, CultureInfo.InvariantCulture);
        }

        private static object Collection(IList<object> values, Type type, List<string> problems)
        {
            Type item = ItemType(type);
            if (type.IsArray || type.IsInterface)
            {
                Array array = Array.CreateInstance(item, values.Count);
                for (int i = 0; i < values.Count; i++) array.SetValue(values[i], i);
                if (type.IsArray || type.IsAssignableFrom(array.GetType())) return array;
            }
            Type concrete = type.IsInterface || type.IsAbstract ? typeof(List<>).MakeGenericType(item) : type;
            object list = Activator.CreateInstance(concrete);
            MethodInfo add = concrete.GetMethod("Add", new[] { item }) ?? concrete.GetMethod("Add");
            foreach (object o in values) add.Invoke(list, new[] { o });
            return list;
        }

        private static Type ItemType(Type t)
        {
            if (t.IsArray) return t.GetElementType();
            Type e = t.GetInterfaces().Append(t).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
            return e?.GetGenericArguments()[0] ?? typeof(object);
        }

        private static Type FindType(string name) =>
            typeof(DSPRE.AvaloniaApp).Assembly.GetType(name)
            ?? typeof(DSPRE.AvaloniaApp).Assembly.GetTypes().FirstOrDefault(t => t.Name == name)
            ?? typeof(DSPRE.RomInfo).Assembly.GetTypes().FirstOrDefault(t => t.Name == name || t.FullName == name);

        // Pokémon, items and moves start with DSPRE's "none" entry, so entry 1 is the first of the 10.
        private List<object> Names(string key)
        {
            string list = key.TrimStart('@');
            if (_root[list] is not JsonArray entries) return new List<object>();
            IEnumerable<string> names = entries.Select(n => n is JsonObject o ? (string)o["name"] : (string)n);
            string none = list switch { "pokemon" => "-----", "items" => "None", "moves" => "-", _ => null };
            return (none == null ? names : names.Prepend(none)).Cast<object>().ToList();
        }

        private Bitmap Icon(string key)
        {
            string[] parts = key.TrimStart('@').Split("-icon:");
            JsonArray entries = _root[parts[0] == "item" ? "items" : "pokemon"] as JsonArray;
            if (entries == null || !int.TryParse(parts[1], out int at) || at < 1 || at > entries.Count) return null;
            string path = Path.Combine(_dir, "icons", (string)entries[at - 1]["icon"] ?? "");
            return File.Exists(path) ? new Bitmap(path) : null;
        }

        // DSPRE's icon converter reads its cache first, filled here at numbers 1 to 10.
        private void FillIconCaches()
        {
            Type converter = typeof(DSPRE.AvaloniaApp).Assembly.GetType("DSPRE.Avalonia.Controls.GameIconConverter");
            if (converter == null) return;
            Fill(converter, "Pokemon", _root["pokemon"] as JsonArray);
            Fill(converter, "Item", _root["items"] as JsonArray);
        }

        private void Fill(Type converter, string which, JsonArray entries)
        {
            object instance = converter.GetField(which, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            FieldInfo cache = converter.GetField("_cache", BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo cachedFor = converter.GetField("_cachedFor", BindingFlags.NonPublic | BindingFlags.Instance);
            if (instance == null || entries == null || cache?.GetValue(instance) is not Dictionary<int, Bitmap> icons) return;
            // Marked as current, or the converter clears it and looks for a ROM.
            cachedFor?.SetValue(instance, DSPRE.ProjectSession.LoadId);
            icons.Clear();
            for (int i = 0; i < entries.Count; i++)
            {
                string file = (string)entries[i]?["icon"];
                string path = file == null ? null : Path.Combine(_dir, "icons", file);
                if (path != null && File.Exists(path)) icons[i + 1] = new Bitmap(path);
            }
        }
    }
}
