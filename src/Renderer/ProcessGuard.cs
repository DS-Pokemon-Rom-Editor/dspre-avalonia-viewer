using System;
using System.Diagnostics;
using HarmonyLib;

namespace Dspre.Viewer.Renderer
{
    /// <summary>
    /// Keeps DSPRE from running programs, such as its text converter, while a view draws.
    /// </summary>
    internal static class ProcessGuard
    {
        public static void Install()
        {
            Harmony harmony = new Harmony("dspre-viewer-processes");
            harmony.Patch(typeof(Process).GetMethod(nameof(Process.Start), Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(ProcessGuard).GetMethod(nameof(Refuse), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)));
        }

        private static bool Refuse(Process __instance)
        {
            DspreLog.Note($"Kept DSPRE from running {System.IO.Path.GetFileName(__instance.StartInfo.FileName)}");
            throw new InvalidOperationException("The preview doesn't run programs.");
        }
    }
}
