using System;
using System.ComponentModel.Design;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Task = System.Threading.Tasks.Task;

namespace Dspre.Viewer.VisualStudio
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(PackageGuid)]
    [ProvideMenuResource("Menus.ctmenu", 3)]
    // Docked to the right of the editors, so the .axaml file stays in view beside it.
    [ProvideToolWindow(typeof(PreviewWindow), Style = VsDockStyle.Linked, Window = "DocumentWell", Orientation = ToolWindowOrientation.Right)]
    // Loads with a solution, so the preview can open when an .axaml file does.
    [ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExists_string, PackageAutoLoadFlags.BackgroundLoad)]
    public sealed class DspreViewerPackage : AsyncPackage
    {
        public const string PackageGuid = "6f6b1c2e-3d4a-4b8e-9c1f-2a7d5e8b4c30";
        private static readonly Guid CommandSet = new Guid("8e2f4a61-7b3c-4d9e-a5f0-1c6b9d2e7a48");
        private const int OpenCommand = 0x0100;
        private const int RebuildCommand = 0x0101;
        private static readonly Guid OutputPane = new Guid("3c9a7e15-2b4d-4f6a-8e1c-5d7b9a2f4e63");

        private Preview _preview;
        private IVsOutputWindowPane _pane;
        // Closing the preview keeps it closed until it is opened from the menu again.
        private bool _closedByUser;

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (await GetServiceAsync(typeof(SVsOutputWindow)) is IVsOutputWindow output)
            {
                Guid pane = OutputPane;
                output.CreatePane(ref pane, "DSPRE XAML Preview", 1, 1);
                output.GetPane(ref pane, out _pane);
            }
            if (!(await GetServiceAsync(typeof(SComponentModel)) is IComponentModel model)) return;
            RendererHost host = new RendererHost(Path.GetDirectoryName(typeof(DspreViewerPackage).Assembly.Location), Log);
            _preview = new Preview(this, host, Log, model.GetService<IVsEditorAdaptersFactoryService>(), model.GetService<ITextDocumentFactoryService>());
            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
            {
                commands.AddCommand(new MenuCommand((s, e) =>
                {
                    _closedByUser = false;
                    JoinableTaskFactory.RunAsync(ShowAsync).FileAndForget("dspre/open");
                }, new CommandID(CommandSet, OpenCommand)));
                commands.AddCommand(new MenuCommand((s, e) => _preview.Rebuild(), new CommandID(CommandSet, RebuildCommand)));
            }
            _preview.AxamlOpened += () => JoinableTaskFactory.StartOnIdle(OpenBesideAsync).FileAndForget("dspre/auto-open");
            // Nothing heavy while Visual Studio starts: windows and the page wait until it is idle.
            JoinableTaskFactory.StartOnIdle(() => _preview.FollowActiveEditor()).FileAndForget("dspre/follow");
        }

        // Shows the preview without taking focus from the editor.
        private async Task OpenBesideAsync()
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
            if (_closedByUser) return;
            // Reuse a window restored with the layout before making one.
            ToolWindowPane window = await FindToolWindowAsync(typeof(PreviewWindow), 0, false, DisposalToken)
                ?? await FindToolWindowAsync(typeof(PreviewWindow), 0, true, DisposalToken);
            if (!(window?.Frame is IVsWindowFrame frame)) return;
            if (frame.IsVisible() != VSConstants.S_OK) frame.ShowNoActivate();
            if (window.Content is PreviewControl control) await _preview.AttachAsync(control);
        }

        internal void Closed()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _closedByUser = true;
            _preview?.Pause();
        }

        private async Task ShowAsync()
        {
            ToolWindowPane window = await ShowToolWindowAsync(typeof(PreviewWindow), 0, true, DisposalToken);
            if (window?.Content is PreviewControl control) await _preview.AttachAsync(control);
        }

        internal void Attach(PreviewControl control) =>
            JoinableTaskFactory.StartOnIdle(async () => { if (_preview != null) await _preview.AttachAsync(control); }).FileAndForget("dspre/attach");

        private void Log(string line)
        {
            IVsOutputWindowPane pane = _pane;
            if (pane == null) return;
            JoinableTaskFactory.RunAsync(async () =>
            {
                await JoinableTaskFactory.SwitchToMainThreadAsync();
                pane.OutputStringThreadSafe(line + Environment.NewLine);
            }).FileAndForget("dspre/log");
        }

        protected override void Dispose(bool disposing)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (disposing) _preview?.Dispose();
            base.Dispose(disposing);
        }
    }

    [Guid("b4d2e8a1-6c3f-4a7e-9d5b-2e8f1a6c3d94")]
    public sealed class PreviewWindow : ToolWindowPane
    {
        public PreviewWindow() : base(null)
        {
            Caption = "DSPRE XAML Preview";
            Content = new PreviewControl();
        }

        // A window restored with the solution layout starts here, without the open command.
        public override void OnToolWindowCreated()
        {
            base.OnToolWindowCreated();
            if (Package is DspreViewerPackage package && Content is PreviewControl control) package.Attach(control);
        }

        protected override void OnClose()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            (Package as DspreViewerPackage)?.Closed();
            base.OnClose();
        }
    }
}
