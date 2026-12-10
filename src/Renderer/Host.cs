using System;
using System.IO;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Styling;
using DSPRE;

namespace Dspre.Viewer.Renderer
{
    /// <summary>
    /// Sets Avalonia up with DSPRE's app class, without any of DSPRE's own startup.
    /// </summary>
    internal static class Host
    {
        public static void Start()
        {
            // Settings go in the viewer's folder, not the user's DSPRE settings.
            Environment.SetEnvironmentVariable("DSPRE_DATA_DIR", Path.Combine(Path.GetTempPath(), "dspre-viewer", "data"));
            SettingsManager.Load();
            DumpSwitches.SetDesignMode(true);
            DspreLog.Watch();
            ProcessGuard.Install();
            // Keep popups inside the window so drop-downs show in the capture.
            new HarmonyLib.Harmony("dspre-viewer-popups").Patch(
                typeof(AvaloniaHeadlessPlatform).Assembly.GetType("Avalonia.Headless.HeadlessWindowImpl", true).GetMethod("CreatePopup"),
                prefix: new HarmonyLib.HarmonyMethod(typeof(Host).GetMethod(nameof(NoPopupWindow), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)));
            SetBeta(false);
            // With no lifetime, DSPRE skips its startup and only App.axaml's styles load.
            AppBuilder.Configure<AvaloniaApp>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .WithInterFont()
                .SetupWithoutStarting();
            // Handlers that fail without a ROM are reported, and drawing goes on.
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                HandlerErrors.Add("DSPRE code: " + ViewRenderer.Describe(e.Exception));
                e.Handled = true;
            };
        }

        private static bool NoPopupWindow(ref object __result)
        {
            __result = null;
            return false;
        }

        public static System.Collections.Generic.List<string> HandlerErrors { get; } = new System.Collections.Generic.List<string>();

        public static void SetBeta(bool beta) =>
            DSPRE.Avalonia.Gating.Gates.ReadSwitches(beta ? new[] { "--beta" } : Array.Empty<string>());

        /// <summary>Skips ThemeManager, which saves the choice to settings.</summary>
        public static void SetDark(bool dark) =>
            Application.Current.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
    }
}
