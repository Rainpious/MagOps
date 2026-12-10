using MagOps.Desktop.WpfRouting;
using System.Windows.Forms.Integration;

namespace MagOps.Desktop;

internal sealed partial class RouteWorkspaceControl
{
    private ElementHost? _routeTieHost;
    private TieLineDesigner? _presentedTieEditor;

    internal void ShowTieLineDesigner(TieLineDesigner editor)
    {
        _routeReturnFocus = ActiveControl;
        _presentedTieEditor = editor;
        editor.ConfigureWpfFallback();
        editor.ShowWpfPresentationRequested += OnShowWpfTie;
        editor.Visible = false;
        Controls.Add(editor);
        _routeTieHost = new ElementHost
        {
            Child = new TieWorkspaceView(editor, editor.ReturnToWpfRoute, () =>
            {
                ShowLegacyTie(editor);
                editor.OpenWpfAdvanced();
            }, detail =>
            {
                ShowLegacyTie(editor);
                editor.OpenWpfDetail(detail);
            }),
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            AccessibleName = "切割线工作台"
        };
        Controls.Add(_routeTieHost);
        ShowWpfTie();
    }

    private void ShowLegacyTie(TieLineDesigner editor)
    {
        if (!ReferenceEquals(editor, _presentedTieEditor))
            return;

        _routeTieHost!.Visible = false;
        editor.ConfigureWpfFallback();
        editor.Visible = true;
        editor.BringToFront();
        editor.SelectNextControl(null, true, true, true, false);
    }

    private void OnShowWpfTie(object? sender, EventArgs e) => ShowWpfTie();

    private void ShowWpfTie()
    {
        _presentedTieEditor!.Visible = false;
        _routeLayoutRoot.Visible = false;
        _routeTieHost!.Visible = true;
        _routeTieHost.BringToFront();
        _routeTieHost.Select();
    }

    internal void CloseTieLineDesigner(TieLineDesigner editor)
    {
        ReleaseTiePresentation();
        editor.Dispose();
        _routeLayoutRoot.Visible = true;
        _routeReturnFocus?.Select();
        _routeReturnFocus = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            ReleaseTiePresentation();
        base.Dispose(disposing);
    }

    private void ReleaseTiePresentation()
    {
        if (_presentedTieEditor is { } editor)
            editor.ShowWpfPresentationRequested -= OnShowWpfTie;
        _presentedTieEditor = null;

        if (_routeTieHost is not { } host)
            return;

        _routeTieHost = null;
        var content = host.Child;
        host.Child = null;
        if (content is IDisposable disposable)
            disposable.Dispose();
        host.Dispose();
    }
}
