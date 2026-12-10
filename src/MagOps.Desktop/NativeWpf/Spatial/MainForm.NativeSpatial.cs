using MagOps.Desktop.NativeWpf;

namespace MagOps.Desktop;

public sealed partial class MainForm
{
    internal NativePage CreateNativeRoutePage() => _routeWorkspace.CreateNativePage();

    internal NativePage CreateNativeCoordinatesPage()
    {
        var view = new NativeSpatialProjection(_coordinateWorkspace);
        return new NativePage(view, view.Refresh, view.Pause);
    }
}
