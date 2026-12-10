using MagOps.Desktop.NativeWpf;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    private NativePage CreateNativeOperationsPage(string featureId)
    {
        var page = _featureHost.ActivePage;
        if (page is null || !_featureHost.IsActive(featureId))
            throw new InvalidOperationException($"工作区尚未激活：{NavigationModel.Require(featureId).Title}。");

        var view = new NativeSpatialProjection(page);
        return new NativePage(view, view.Refresh, view.Pause);
    }
}
