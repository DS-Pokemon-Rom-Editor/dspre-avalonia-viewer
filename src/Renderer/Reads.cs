using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Nodes;
using HarmonyLib;

namespace Dspre.Viewer.Renderer
{
    /// <summary>
    /// Answers DSPRE methods that read the ROM while a view draws, from the dummy data's "reads".
    /// </summary>
    internal static class Reads
    {
        private static readonly Harmony Patcher = new Harmony("dspre-viewer");
        private static readonly Dictionary<MethodBase, object> Answers = new Dictionary<MethodBase, object>();
        private static readonly Dictionary<MethodBase, (int Index, object Value)[]> Outs = new Dictionary<MethodBase, (int Index, object Value)[]>();
        private static readonly List<MethodBase> Ids = new List<MethodBase>();

        public static void Set(IEnumerable<KeyValuePair<string, JsonNode>> entries, Func<JsonNode, Type, object> answer, List<string> problems)
        {
            Answers.Clear();
            Outs.Clear();
            HashSet<MethodBase> listed = new HashSet<MethodBase>();
            foreach (KeyValuePair<string, JsonNode> entry in entries)
            {
                List<MethodInfo> methods = Find(entry.Key);
                if (methods.Count == 0) { problems.Add($"reads: no DSPRE method {entry.Key}"); continue; }
                foreach (MethodInfo m in methods)
                {
                    try
                    {
                        // A method with out parameters takes {"returns": value, "out": {"name": value}}.
                        ParameterInfo[] outs = m.GetParameters().Where(p => p.IsOut).ToArray();
                        JsonNode returns = entry.Value;
                        if (entry.Value is JsonObject o && o.ContainsKey("returns"))
                        {
                            returns = o["returns"];
                            if (outs.Length > 0)
                                Outs[m] = outs.Select(p => (p.Position, o["out"]?[p.Name!] is JsonNode v ? answer(v, p.ParameterType.GetElementType()!) : null)).ToArray();
                        }
                        if (m.ReturnType != typeof(void)) Answers[m] = answer(returns, m.ReturnType);
                        Patch(m);
                        listed.Add(m);
                    }
                    catch (Exception e) { problems.Add($"reads: {entry.Key}: {e.GetBaseException().Message}"); }
                }
            }
            // A read taken out of the file gets DSPRE's own body back.
            foreach (MethodBase gone in Ids.Where(m => m != null && !listed.Contains(m)).ToList())
            {
                Patcher.Unpatch(gone, HarmonyPatchType.All, Patcher.Id);
                Ids[Ids.IndexOf(gone)] = null!;
            }
        }

        public static T Result<T>(int id) => Answers.TryGetValue(Ids[id], out object v) && v is T t ? t : default!;

        public static T Out<T>(int id, int position)
        {
            if (!Outs.TryGetValue(Ids[id], out (int Index, object Value)[] outs)) return default!;
            foreach ((int index, object v) in outs) if (index == position && v is T t) return t;
            return default!;
        }

        // Includes the getter when the name is a property.
        private static List<MethodInfo> Find(string key)
        {
            int dot = key.LastIndexOf('.');
            if (dot < 0) return new List<MethodInfo>();
            string typeName = key.Substring(0, dot), name = key.Substring(dot + 1);
            Type type = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => (a.GetName().Name ?? "").StartsWith("DSPRE", StringComparison.Ordinal))
                .Select(a => a.GetType(typeName)).FirstOrDefault(t => t != null);
            if (type == null) return new List<MethodInfo>();
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            return type.GetMethods(all).Where(m => (m.Name == name || m.Name == "get_" + name) && !m.IsGenericMethodDefinition).ToList();
        }

        // The whole body is swapped out. Harmony can't copy catch-when blocks, which DSPRE uses a lot.
        private static void Patch(MethodInfo m)
        {
            if (Ids.Contains(m)) return;
            Ids.Add(m);
            Patcher.Patch(m, transpiler: new HarmonyMethod(typeof(Reads).GetMethod(nameof(Answer), BindingFlags.NonPublic | BindingFlags.Static)));
        }

        private static IEnumerable<CodeInstruction> Answer(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            MethodInfo m = (MethodInfo)__originalMethod;
            int id = Ids.IndexOf(m);
            int shift = m.IsStatic ? 0 : 1;
            foreach (ParameterInfo p in m.GetParameters().Where(p => p.IsOut))
            {
                Type element = p.ParameterType.GetElementType()!;
                yield return new CodeInstruction(OpCodes.Ldarg, (short)(p.Position + shift));
                yield return new CodeInstruction(OpCodes.Ldc_I4, id);
                yield return new CodeInstruction(OpCodes.Ldc_I4, p.Position);
                yield return new CodeInstruction(OpCodes.Call, typeof(Reads).GetMethod(nameof(Out))!.MakeGenericMethod(element));
                yield return new CodeInstruction(OpCodes.Stobj, element);
            }
            if (m.ReturnType != typeof(void))
            {
                yield return new CodeInstruction(OpCodes.Ldc_I4, id);
                yield return new CodeInstruction(OpCodes.Call, typeof(Reads).GetMethod(nameof(Result))!.MakeGenericMethod(m.ReturnType));
            }
            yield return new CodeInstruction(OpCodes.Ret);
        }
    }
}
