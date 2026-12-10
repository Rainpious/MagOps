using MagOps.Desktop.NativeWpf;
using MagOps.Desktop.WpfRouting;
using System.Windows;
using Wpf = System.Windows.Controls;

namespace MagOps.Desktop;

internal sealed partial class RouteWorkspaceControl
{
    private NativeRouteScreen? _nativeRouteScreen;
    private bool _nativeRouteActive;

    internal NativePage CreateNativePage()
    {
        var screen = _nativeRouteScreen ??= new NativeRouteScreen(this);
        return new NativePage(screen, () =>
        {
            _nativeRouteActive = true;
            screen.Refresh();
        }, () =>
        {
            _nativeRouteActive = false;
            screen.Pause();
        });
    }

    internal bool ShowNativeTie(TieLineDesigner editor, TieFrontendActions? frontend)
    {
        if (_nativeRouteScreen is null)
            return false;
        _nativeRouteScreen.ShowTie(editor, frontend);
        return true;
    }

    internal bool CloseNativeTie(TieLineDesigner editor) => _nativeRouteScreen?.CloseTie(editor) == true;

    private sealed class NativeRouteScreen : Wpf.ContentControl
    {
        private readonly RouteWorkspaceControl owner;
        private readonly RouteToolbar toolbar;
        private readonly Wpf.DockPanel workflow = new();
        private readonly Wpf.ContentControl terrainBanner = new() { Margin = new Thickness(8, 4, 8, 0), Visibility = Visibility.Collapsed };
        private readonly Wpf.ContentControl stage = new() { Margin = new Thickness(8, 6, 8, 8) };
        private readonly Dictionary<Control, NativeSpatialProjection> sections = [];
        private NativeSpatialProjection? section;
        private TieLineDesigner? editor;
        private TieWorkspaceView? tie;
        private NativeSpatialProjection? advanced;

        internal NativeRouteScreen(RouteWorkspaceControl owner)
        {
            this.owner = owner;
            toolbar = new RouteToolbar();
            toolbar.LayoutRequested += index =>
            {
                owner.ShowLayout((RouteLayout)index);
                Refresh();
            };
            toolbar.ProjectRequested += path => { owner._actions.LoadProject(path); Refresh(); };
            toolbar.GenerateRequested += () => { owner._actions.GenerateFromSelectedSource(); Refresh(); };
            toolbar.ChecksRequested += () => owner.CheckLinesRequested?.Invoke();
            Wpf.DockPanel.SetDock(toolbar, Wpf.Dock.Top);
            workflow.Children.Add(toolbar);
            Wpf.DockPanel.SetDock(terrainBanner, Wpf.Dock.Top);
            workflow.Children.Add(terrainBanner);
            workflow.Children.Add(stage);
            Content = workflow;
            SizeChanged += (_, args) => ArrangeInputs(args.NewSize.Width);
        }

        private void ArrangeInputs(double width)
        {
            // Hidden layout controls do not receive the visible WPF window resize.
            if (owner._routeSetupLayout is not { } setup || width <= 0) return;
            bool stacked = width < 1050;
            int columns = stacked ? 1 : 2;
            if (setup.ColumnCount != columns)
            {
                var groups = setup.Controls.Cast<Control>().ToArray();
                setup.SuspendLayout();
                try
                {
                    setup.ColumnCount = columns;
                    setup.RowCount = stacked ? 2 : 1;
                    for (int index = 0; index < groups.Length; index++)
                        setup.SetCellPosition(groups[index], new TableLayoutPanelCellPosition(stacked ? 0 : index, stacked ? index : 0));
                    setup.RowStyles.Clear();
                    setup.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    if (stacked) setup.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    setup.ColumnStyles.Clear();
                    setup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, stacked ? 100 : 52));
                    setup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, stacked ? 0 : 48));
                }
                finally { setup.ResumeLayout(false); }
            }
            section?.Refresh();
        }

        internal void Refresh()
        {
            if (editor is not null)
            {
                advanced?.Refresh();
                tie?.RefreshFrontend();
                return;
            }
            if (terrainBanner.Content is NativeSpatialProjection terrain)
                terrain.Refresh();
            toolbar.ShowLayout((int)owner._routeLayout);
            Control? recipe = owner._routeLayout switch
            {
                RouteLayout.Inputs => owner._routeSetupLayout,
                RouteLayout.Output => owner._routeOutputSection,
                _ => owner._routeEditSection
            };
            if (recipe is null)
                return;
            if (!sections.TryGetValue(recipe, out var projection))
            {
                projection = new NativeSpatialProjection(recipe, scroll: true);
                sections.Add(recipe, projection);
            }
            if (!ReferenceEquals(section, projection))
            {
                section?.Pause();
                section = projection;
                stage.Content = section;
            }
            ArrangeInputs(ActualWidth);
            section.Refresh();
        }

        internal void Pause()
        {
            section?.Pause();
            advanced?.Pause();
            if (terrainBanner.Content is NativeSpatialProjection terrain)
                terrain.Pause();
        }

        internal void ShowTerrainRequest(Control panel)
        {
            var notice = new NativeSpatialProjection(panel);
            terrainBanner.Content = notice;
            terrainBanner.Visibility = Visibility.Visible;
            toolbar.IsEnabled = stage.IsEnabled = false;
            panel.Disposed += (_, _) =>
            {
                notice.Pause();
                if (!ReferenceEquals(terrainBanner.Content, notice)) return;
                terrainBanner.Content = null;
                terrainBanner.Visibility = Visibility.Collapsed;
                toolbar.IsEnabled = stage.IsEnabled = true;
            };
        }

        internal void ShowTie(TieLineDesigner design, TieFrontendActions? frontend)
        {
            Pause();
            editor = design;
            tie = new TieWorkspaceView(design, design.ReturnToWpfRoute,
                () => ShowAdvanced(design, null), page => ShowAdvanced(design, page), frontend);
            design.ShowWpfPresentationRequested += ReturnToTiePresentation;
            Content = tie;
        }

        internal bool CloseTie(TieLineDesigner design)
        {
            if (!ReferenceEquals(editor, design))
                return false;
            design.ShowWpfPresentationRequested -= ReturnToTiePresentation;
            advanced?.Pause();
            Content = workflow;
            advanced = null;
            tie = null;
            editor = null;
            Refresh();
            return true;
        }

        private void ReturnToTiePresentation(object? sender, EventArgs args)
        {
            if (tie is null) return;
            advanced?.Pause();
            Content = tie;
        }

        private void ShowAdvanced(TieLineDesigner design, string? page)
        {
            design.ConfigureWpfFallback();
            advanced ??= new NativeSpatialProjection(design, scroll: true);
            Content = advanced;
            if (page is null) design.OpenWpfAdvanced();
            else design.OpenWpfDetail(page);
            if (ReferenceEquals(Content, advanced))
                advanced.Refresh();
        }
    }
}
