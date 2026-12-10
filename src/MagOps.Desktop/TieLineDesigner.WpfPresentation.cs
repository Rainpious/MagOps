using System.Diagnostics;
using System.Drawing.Imaging;

namespace MagOps.Desktop;

internal sealed record TieFlightDisplay(string Id, string Pair, string Length, string ExportLength,
    IReadOnlyList<string> Steps);

internal sealed record TiePresentation(
    string Workarea, string SpatialReference, int MainCount, decimal Groups, decimal IntervalM,
    string Status, string Coverage, string Guide, string SaveText, bool CanSave, bool CanExport,
    bool CanOpenExport, int ActiveFlight, int ActiveLine, int ActiveMain,
    IReadOnlyList<TieFlightDisplay> Flights, IReadOnlyList<string> Lines, IReadOnlyList<string> CoverageRows);

internal sealed partial class TieLineDesigner
{
    private readonly string workareaName;
    private readonly Action returnToRoute;
    private readonly Action showFlightExport;
    private readonly Button returnToWpf = new() { Text = "返回切割线工作台", AutoSize = true, Visible = false };
    private float? wpfMapUnit;
    private bool returnToWpfAfterDetail;
    private Action? revealAdvanced;
    private List<MagOps.Core.Routes.TieSortie>? lastPresentationFlights;
    private IReadOnlyList<TieFlightDisplay> presentationFlights = [];

    internal bool WpfMapPlacementPending => pick != Pick.None;
    internal event EventHandler? PresentationChanged;
    internal event EventHandler? ShowWpfPresentationRequested;

    private void NotifyPresentationChanged() => PresentationChanged?.Invoke(this, EventArgs.Empty);

    internal TiePresentation GetPresentation()
    {
        if (!ReferenceEquals(lastPresentationFlights, flights))
        {
            presentationFlights = flights.Select(flight =>
            {
                var distance = context.MeasureWorkFlight(flight);
                string pair = string.Join(" / ", flight.Legs.Select(leg => leg.MotherName).Distinct());
                return new TieFlightDisplay(flight.Name, pair, $"{distance.FlightM / 1000:F2}",
                    $"{distance.WorkM / 1000:F2}", FlightSteps(flight));
            }).ToArray();
            lastPresentationFlights = flights;
        }

        string spatial = $"{context.Datum} · 中央经线 {context.Meridian}°";
        if (context.PendingPartitions > 0)
            spatial += $" · 待生成子区 {context.PendingPartitions}";
        return new(workareaName, spatial, mainCoverage.Count, groupCount.Value, pairDistance.Value,
            actionStatus.Text, coverageLabel.Text, info.Text, saveDesign.Text, Changed && !detailsChanged,
            flights.Count > 0 && !detailsChanged, exportDirectory is not null, flightChoice.SelectedIndex,
            list.SelectedIndex, net.SelectedIndex, presentationFlights,
            list.Items.Cast<string>().ToArray(), net.Items.Cast<string>().ToArray());
    }

    internal void SelectWpfFlight(int index)
    {
        if (index >= 0 && index < flightChoice.Items.Count && flightChoice.SelectedIndex != index)
            flightChoice.SelectedIndex = index;
    }

    internal void SelectWpfLine(int index)
    {
        if (index >= 0 && index < list.Items.Count && list.SelectedIndex != index)
            list.SelectedIndex = index;
    }

    internal void SelectWpfMain(int index)
    {
        if (index >= -1 && index < net.Items.Count && net.SelectedIndex != index)
        {
            net.SelectedIndex = index;
            NotifyPresentationChanged();
        }
    }

    internal void ApplyWpfLayout(decimal groups, decimal interval, bool clickMap) =>
        RunPresentationCommand(clickMap ? "点图布设" : "居中布设", () =>
        {
            if (groups != decimal.Truncate(groups) || groups < groupCount.Minimum || groups > groupCount.Maximum)
                throw new ArgumentException($"组数须为 {groupCount.Minimum}～{groupCount.Maximum} 的整数。");
            if (interval < pairDistance.Minimum || interval > pairDistance.Maximum)
                throw new ArgumentException($"组内线距须在 {pairDistance.Minimum}～{pairDistance.Maximum} m 之间。");

            groupCount.Value = groups;
            pairDistance.Value = interval;
            if (clickMap)
                Arm(Pick.Create);
            else
                CreateGroups(null);
        });

    internal void SaveFromWpf() => RunPresentationCommand(saveDesign.Text, SaveChanges);

    internal void ExportFromWpf() => RunPresentationCommand(exportFlight.Text, () =>
    {
        if (detailsChanged)
            throw new InvalidOperationException("请先完成切割线详情中的修改。");
        if (flights.Count == 0)
            throw new InvalidOperationException("当前没有可导出的架次。");
        showFlightExport();
    });

    internal void OpenExportFromWpf() => RunPresentationCommand(openExport.Text, OpenExportDirectory);

    private void OpenExportDirectory()
    {
        if (exportDirectory is not null)
            Process.Start(new ProcessStartInfo(exportDirectory) { UseShellExecute = true });
    }

    private void ShowExport(string directory)
    {
        exportDirectory = directory;
        openExport.Visible = true;
        openExport.AccessibleDescription = directory;
        actionStatus.Text = $"已导出 · {Path.GetFileName(directory)}";
    }

    internal void ReturnToWpfRoute() => returnToRoute();

    internal void ConfigureWpfFallback()
    {
        wpfMapUnit = null;
        returnToWpf.Visible = true;
        map.Invalidate();
    }

    internal void OpenWpfAdvanced() => revealAdvanced?.Invoke();

    internal void OpenWpfDetail(string detail) => RunPresentationCommand("打开详情", () =>
    {
        try
        {
            if (detail == "flight")
                FlightDetails();
            else if (detail == "cuts")
                EditMotherCuts();
            else
                throw new ArgumentOutOfRangeException(nameof(detail));

            returnToWpfAfterDetail = true;
        }
        finally
        {
            if (details is null)
                ShowWpfPresentationRequested?.Invoke(this, EventArgs.Empty);
        }
    });

    private void RunPresentationCommand(string action, Action command)
    {
        try { command(); }
        catch (OperationCanceledException) { actionStatus.Text = "已取消操作。"; }
        catch (Exception ex) { actionStatus.Text = $"{action}失败 · {ex.Message}"; }
        finally { NotifyPresentationChanged(); }
    }

    internal Bitmap RenderForWpf(int width, int height, float dpi)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        try
        {
            dpi = Math.Clamp(dpi, 96, 480);
            bitmap.SetResolution(dpi, dpi);
            wpfMapUnit = dpi / 96;
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.FromArgb(243, 247, 242));
            RenderMap(graphics, width, height, wpfMapUnit.Value, true);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal void ForwardWpfMapMouse(string phase, int x, int y)
    {
        if (wpfMapUnit is null || scale <= 0) return;
        var args = new MouseEventArgs(MouseButtons.Left, 1, x, y, 0);
        switch (phase)
        {
            case "down": HandleMapMouseDown(args, false); break;
            case "move":
                if (dragOrigin is null) return;
                HandleMapMouseMove(args);
                break;
            case "up":
                if (dragOrigin is null) return;
                EndPairDrag(args);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(phase));
        }
        NotifyPresentationChanged();
    }

    internal void CancelWpfMapGesture()
    {
        if (pick == Pick.None && dragOrigin is null) return;
        pick = Pick.None;
        anchorId = null;
        dragOrigin = dragPoint = null;
        if (wpfMapUnit is null) map.Capture = false;
        map.Cursor = Cursors.Default;
        UpdatePreview();
    }
}
