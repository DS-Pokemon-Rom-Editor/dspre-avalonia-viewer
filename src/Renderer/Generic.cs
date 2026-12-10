using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia.Media;

namespace Dspre.Viewer.Renderer
{
    /// <summary>Fills a view model by type when its view has no dummy-data entry.</summary>
    internal static class Generic
    {
        private const int Rows = 3;
        private const int Depth = 2;

        /// <summary>Fills vm, or a new x:DataType instance when vm is null.</summary>
        public static object Fill(object vm, string xaml, Func<IImage> icon)
        {
            if (vm == null)
            {
                Type type = DataType(xaml);
                if (type == null || type.IsAbstract) return null;
                // Run the constructor so getters don't throw and hide parts of the view.
                try { vm = Activator.CreateInstance(type, nonPublic: true); }
                catch { return null; }
            }
            Fill(vm, icon, 0);
            return vm;
        }

        // The root element's x:DataType, with its xmlns prefix resolved.
        private static Type DataType(string xaml)
        {
            Match root = Regex.Match(xaml ?? "", @"<[\w.:]+(\s[^>]*)>");
            Match type = Regex.Match(root.Groups[1].Value, @"\sx:DataType=""(?:(\w+):)?([\w.]+)""");
            if (!type.Success) return null;
            Match ns = Regex.Match(root.Groups[1].Value, $@"\sxmlns:{type.Groups[1].Value}=""(?:clr-namespace:|using:)([\w.]+)");
            string name = ns.Success ? ns.Groups[1].Value + "." + type.Groups[2].Value : type.Groups[2].Value;
            return typeof(DSPRE.AvaloniaApp).Assembly.GetType(name) ?? typeof(DSPRE.RomInfo).Assembly.GetType(name);
        }

        private static bool Ours(Type t) => t.Assembly == typeof(DSPRE.AvaloniaApp).Assembly || t.Assembly == typeof(DSPRE.RomInfo).Assembly;

        private static void Fill(object target, Func<IImage> icon, int depth)
        {
            foreach (PropertyInfo p in target.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (p.GetIndexParameters().Length > 0 || !Ours(p.DeclaringType) || p.GetGetMethod() == null) continue;
                try
                {
                    object value = p.GetValue(target);
                    if (value is IList list && !list.IsFixedSize && list.Count == 0)
                    {
                        AddRows(list, ItemType(p.PropertyType), p.Name, icon, depth);
                        continue;
                    }
                    if (value != null && !(value is string s && s.Length == 0)) continue;
                    // Top-level text is often a search, which would filter every list empty.
                    if (depth == 0 && p.PropertyType == typeof(string)) continue;
                    object made = Make(p.PropertyType, p.Name, icon, depth);
                    if (made != null) Set(target, p, made);
                }
                catch
                {
                    // Best effort: a getter or setter that needs a ROM keeps its value.
                }
            }
        }

        private static object Make(Type type, string name, Func<IImage> icon, int depth)
        {
            if (type == typeof(string)) return name;
            if (typeof(IImage).IsAssignableFrom(type)) return icon?.Invoke() is IImage i && type.IsInstanceOfType(i) ? i : null;
            if (type.IsArray || (typeof(IEnumerable).IsAssignableFrom(type) && type.IsGenericType))
            {
                Type item = ItemType(type);
                List<object> rows = Enumerable.Range(1, Rows).Select(n => Row(item, name, n, icon, depth)).Where(r => r != null).ToList();
                if (rows.Count == 0) return null;
                if (type.IsArray || (type.IsInterface && type.IsAssignableFrom(item.MakeArrayType())))
                {
                    Array array = Array.CreateInstance(item, rows.Count);
                    for (int n = 0; n < rows.Count; n++) array.SetValue(rows[n], n);
                    return array;
                }
                Type concrete = type.IsInterface || type.IsAbstract ? typeof(List<>).MakeGenericType(item) : type;
                if (!type.IsAssignableFrom(concrete)) return null;
                IList made = (IList)Activator.CreateInstance(concrete);
                foreach (object r in rows) made.Add(r);
                return made;
            }
            if (depth < Depth && type.IsClass && !type.IsAbstract && Ours(type) && type.GetConstructor(Type.EmptyTypes) != null)
            {
                object made = Activator.CreateInstance(type);
                Fill(made, icon, depth + 1);
                return made;
            }
            return null;
        }

        private static void AddRows(IList list, Type item, string name, Func<IImage> icon, int depth)
        {
            for (int n = 1; n <= Rows; n++)
            {
                object row = Row(item, name, n, icon, depth);
                if (row == null) return;
                list.Add(row);
            }
        }

        private static object Row(Type item, string name, int n, Func<IImage> icon, int depth)
        {
            Type t = Nullable.GetUnderlyingType(item) ?? item;
            if (t == typeof(string) || t == typeof(object)) return $"{name} {n}";
            if (t.IsEnum)
            {
                Array values = Enum.GetValues(t);
                return values.Length == 0 ? null : values.GetValue((n - 1) % values.Length);
            }
            if (t.IsPrimitive && t != typeof(bool) && t != typeof(char)) return Convert.ChangeType(n, t);
            if (t == typeof(decimal)) return (decimal)n;
            return Make(t, name, icon, depth + 1);
        }

        private static void Set(object target, PropertyInfo p, object value)
        {
            if (p.GetSetMethod(true) != null) p.SetValue(target, value);
        }

        private static Type ItemType(Type t)
        {
            if (t.IsArray) return t.GetElementType();
            Type e = t.GetInterfaces().Append(t).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
            return e?.GetGenericArguments()[0] ?? typeof(object);
        }
    }
}
